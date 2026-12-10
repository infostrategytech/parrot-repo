using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.Features.Inbox;

/// <summary>Teammates' questions about tasks on the phone, against the API's api/tasks/questions routes.</summary>
internal static class TaskQuestionChecks
{
    private const string Workspace = "questions-workspace";
    private static readonly Guid Connection = Guid.Parse("5e0c8f43-6d2b-4b8e-9a51-1f2f3c4d5e6f");
    private static readonly Guid Asked = Guid.Parse("0f6b8d1e-0000-4000-8000-000000000001");
    private static readonly Guid Walkin = Guid.Parse("0f6b8d1e-0000-4000-8000-000000000002");

    public static async Task RunAsync()
    {
        CancellationToken token = CancellationToken.None;
        QuestionTransport transport = new();
        using HttpClient http = new(transport) { BaseAddress = new Uri("https://test.invalid/") };
        MobileApiSession session = new(http);
        Task Role(string role, params string[] permissions) => session.KeepAsync(new MobileApiSessionData
        { UserId = "mo", Token = "test-token", WorkspaceId = Workspace, Role = role, Permissions = [.. permissions] });
        ApiMobileTaskBoard board = new(session);
        Signals signals = new();
        ApiInboxData inbox = new(session, board, signals);
        InboxConversationKey chat = new(Connection, "ada");

        await Role("Analyst", "analytics.tasks");
        Check(!inbox.Available, "Reading task reports only doesn't make questions available.");
        Check((await inbox.ReadWorkAsync(Workspace, token)).Questions.Count == 0 && transport.Reads == 0, "A task-report reader's work read reached the questions API.");
        Check(!new ApiInboxData(session).Available, "Questions need the task board.");

        await Role("Member", "conversations.view");
        Check(inbox.Available, "Whoever works conversations can ask and answer.");
        InboxWorkSnapshot work = await inbox.ReadWorkAsync(Workspace, token);
        InboxTaskQuestion question = work.Questions.Single(q => q.Id == Asked.ToString());
        Check(question is { TaskId: "T-12", Revision: 3, Answer: null, Closed: false } && question.Conversation == chat
            && question.AskedBy.Name == "Owner Person" && question.AskedOf.Id == "mo", "The API's question didn't map to the phone's.");
        Check(question.Waits("mo") && work.Needs("mo", chat) && !work.Needs("owner", chat), "A question asked of you belongs in Needs you, and only yours.");
        InboxTaskQuestion walkIn = work.Questions.Single(q => q.Id == Walkin.ToString());
        Check(walkIn.Conversation == default && walkIn.TaskId == "T-13", "A task with no conversation gives its question no chat.");
        Check(work.Tasks.Count == 0, "Ordinary tasks must stay out of the work, and so out of Needs you.");

        transport.ForbidList = true;
        Check((await inbox.ReadWorkAsync(Workspace, token)).Questions.Count == 0, "A refused list means no questions to work, not an error.");
        transport.ForbidList = false;

        IReadOnlyList<InboxTaskColleague> people = await inbox.PeopleAsync(Workspace, "T-12", token);
        Check(transport.LastPath == "/api/tasks/12/teammates" && people.Count == 2 && people[1] is { Person.Name: "Fola", Role: "Viewer", CanReply: false },
            "Teammates for a task come from the API with whether they can reply.");

        int changes = 0;
        void Count(string workspace) { if (workspace == Workspace) changes++; }
        inbox.Changed += Count;

        Guid request = Guid.NewGuid();
        InboxTaskQuestion asked = await inbox.QuestionAsync(Workspace, new(request, InboxQuestionAction.Ask, "T-12", Text: "  Is the cake ready?  ", PersonId: "fola"), token);
        (string path, JsonElement body) = transport.Writes[^1];
        Check(path == "/api/tasks/12/questions" && body.GetProperty("requestId").GetGuid() == request && body.GetProperty("personId").GetString() == "fola"
            && body.GetProperty("text").GetString() == "Is the cake ready?" && asked.Id == Asked.ToString(), "Asking must send the request id, the person and the trimmed text.");
        Check(changes == 1, "A saved question must tell the other screens to read again.");

        await inbox.QuestionAsync(Workspace, new(Guid.NewGuid(), InboxQuestionAction.Answer, "T-12", Asked.ToString(), 3, "Yes, at 4."), token);
        (path, body) = transport.Writes[^1];
        Check(path == $"/api/tasks/12/questions/{Asked}/answer" && body.GetProperty("revision").GetInt32() == 3 && body.GetProperty("text").GetString() == "Yes, at 4.",
            "Answering must name the question and the revision it was read at.");
        await inbox.QuestionAsync(Workspace, new(Guid.NewGuid(), InboxQuestionAction.Close, "T-12", Asked.ToString(), 4), token);
        (path, body) = transport.Writes[^1];
        Check(path == $"/api/tasks/12/questions/{Asked}/close" && body.GetProperty("revision").GetInt32() == 4 && !body.TryGetProperty("text", out _),
            "Closing must send only the request id and revision.");

        // The API's refusals come back in its own words.
        foreach (HttpStatusCode refused in new[] { HttpStatusCode.BadRequest, HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.Conflict })
        {
            transport.Refuse = refused;
            await MustFail(() => inbox.QuestionAsync(Workspace, new(Guid.NewGuid(), InboxQuestionAction.Ask, "T-12", Text: "Again?", PersonId: "fola"), token),
                "You've already asked Fola about this task.");
        }
        transport.Refuse = HttpStatusCode.ServiceUnavailable;
        try
        {
            await inbox.QuestionAsync(Workspace, new(Guid.NewGuid(), InboxQuestionAction.Ask, "T-12", Text: "Again?", PersonId: "fola"), token);
            throw new Exception("Expected a retryable error.");
        }
        catch (HttpRequestException) { }
        transport.Refuse = null;
        Check(changes == 3, "A refused question must not tell the screens it changed.");

        // Nothing invalid reaches the API.
        int writes = transport.Writes.Count;
        await MustFail(() => inbox.QuestionAsync(Workspace, new(Guid.NewGuid(), InboxQuestionAction.Ask, "T-12", Text: "Hi"), token), "Choose who to ask.");
        await MustFail(() => inbox.QuestionAsync(Workspace, new(Guid.NewGuid(), InboxQuestionAction.Ask, "T-12", Text: new string('a', 1001), PersonId: "fola"), token), "1,000");
        await MustFail(() => inbox.QuestionAsync(Workspace, new(Guid.NewGuid(), InboxQuestionAction.Ask, "12", Text: "Hi", PersonId: "fola"), token), "Open the task again.");
        await MustFail(() => inbox.QuestionAsync(Workspace, new(Guid.NewGuid(), InboxQuestionAction.Answer, "T-12", "not-a-question", 1, "Yes"), token), "Refresh before trying again.");
        await MustFail(() => inbox.QuestionAsync("other-workspace", new(Guid.NewGuid(), InboxQuestionAction.Ask, "T-12", Text: "Hi", PersonId: "fola"), token), "current workspace");
        await MustFail(() => inbox.ReadWorkAsync("other-workspace", token), "current workspace");
        Check(transport.Writes.Count == writes, "An invalid question reached the API.");

        // A teammate's push (or a reconnect) reaches every screen reading the work, and stops when they leave.
        signals.Push(Workspace);
        Check(changes == 4, "A pushed question change must tell the screens to read again.");
        inbox.Changed -= Count;
        signals.Push(Workspace);
        Check(changes == 4, "A screen that left still heard pushes.");

        Console.WriteLine("Passed: teammate questions (who can ask, mapping, Needs you, ask/answer/close, the API's words, validation, live pushes).");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task MustFail(Func<Task> request, string text)
    {
        try { await request(); }
        catch (InvalidOperationException error) when (error.Message.Contains(text, StringComparison.Ordinal)) { return; }
        throw new Exception($"Expected an error saying: {text}");
    }

    private sealed class Signals : IMobileInboxRealtime
    {
        public bool Foreground => true;
        public bool Connected(string workspace) => true;
        public event Action<MobileInboxSignal>? Signal { add { } remove { } }
        public event Action<string>? QueueChanged { add { } remove { } }
        public event Action<string>? TasksChanged;
        public void Push(string workspace) => TasksChanged?.Invoke(workspace);
    }

    private sealed class QuestionTransport : HttpMessageHandler
    {
        public int Reads { get; private set; }
        public string? LastPath { get; private set; }
        public bool ForbidList { get; set; }
        public HttpStatusCode? Refuse { get; set; }
        public List<(string Path, JsonElement Body)> Writes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            LastPath = path;
            if (request.Method == HttpMethod.Get)
            {
                Reads++;
                return path switch
                {
                    "/api/tasks/questions" => ForbidList ? Problem(HttpStatusCode.Forbidden, "You don't have access to this.")
                        : Reply(new[] { Question(Asked, 12, Connection, "ada"), Question(Walkin, 13, null, null) }),
                    "/api/tasks/12/teammates" => Reply(new[]
                    {
                        new { id = "mo", name = "Mo", role = "Manager", canReply = true },
                        new { id = "fola", name = "Fola", role = "Viewer", canReply = false },
                    }),
                    _ => throw new Exception($"Unexpected route: {path}"),
                };
            }
            JsonElement body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            Writes.Add((path, body));
            if (Refuse is { } status) return Problem(status, "You've already asked Fola about this task. Wait for their answer, or close that question first.");
            return Reply(Question(Asked, 12, Connection, "ada"));
        }

        private static object Question(Guid id, int number, Guid? connection, string? sender) => new
        {
            id, taskNumber = number, connectionId = connection, sender, text = "Is the cake ready?",
            askedBy = new { id = "owner", name = "Owner Person" }, askedOf = new { id = "mo", name = "Mo" },
            revision = 3, askedAt = DateTime.UtcNow, updatedAt = DateTime.UtcNow, answer = (string?)null, answeredAt = (DateTime?)null,
            closed = false, closedAt = (DateTime?)null,
        };
        private static HttpResponseMessage Reply(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
        private static HttpResponseMessage Problem(HttpStatusCode status, string message) => new(status) { Content = JsonContent.Create(new { message }) };
    }
}
