using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.Features.Inbox;

const string workspace = "workspace-test";
var transport = new FakeInbox();
using var http = new HttpClient(transport) { BaseAddress = new Uri("https://test.invalid/") };
var session = new MobileApiSession(http);
var inbox = new ApiInboxData(session);
var key = new InboxConversationKey(transport.Connection, "customer@example");
var ct = CancellationToken.None;

Task UseRole(string role, params string[] permissions) => session.KeepAsync(new MobileApiSessionData
{ Token = "test-token", WorkspaceId = workspace, UserId = "member", Role = role, Permissions = permissions.ToList() });
static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
static async Task Blocked(Func<Task> request, string message)
{
    try { await request(); }
    catch (InvalidOperationException) { return; }
    throw new Exception(message);
}

await UseRole("Member", "conversations.view");
var readOnly = await inbox.ReadAsync(workspace, key, null, ct);
Check(!readOnly.CanReply && readOnly.AgentControl?.Question is null && !inbox.CanAddNote, "A viewer can’t act on private questions or send.");
Check(!inbox.CanDeleteNote, "A viewer was offered note deletion.");
await Blocked(() => inbox.DeleteAsync(workspace, key, "note-1", ct), "A viewer could delete a note.");
Check(transport.LastWrite is null, "A viewer's blocked deletion reached the API.");
await Blocked(() => inbox.SendAsync(workspace, key, new InboxTextReply(Guid.NewGuid(), "Test reply"), ct), "View-only user could send.");
await Blocked(() => inbox.ListAsync("other-workspace", 0, ct), "Mismatched workspace reached the API.");

await UseRole("Member", "conversations.view", "conversations.reply", "conversations.take-over");
var list = await inbox.ListAsync(workspace, 0, ct);
Check(list.Items.Single().AgentHint?.State == InboxAgentQueueState.NeedsAnswer, "The API's pending question should appear in Needs you.");
var thread = await inbox.ReadAsync(workspace, key, null, ct);
Check(thread.Messages.Count == 2 && thread.Messages[0].AgentsInvolved.Select(agent => agent.Id).SequenceEqual(["one", "two"]),
    "Only the customer-facing reply and its confirmed contributors should be shown.");
Check(thread.Messages[0].ReplyAgents is [{ Question: "Has it been paid?", Answer: "Yes, in full." }, { Question: "Where is the order?", Answer: "In transit." }],
    "Each agent's question and answer for the reply should be kept, answered agents only.");
Check(thread.Messages[1].Identity is { Name: "Kora", Kind: InboxAuthorKind.Agent } && thread.Messages[0].Identity?.Name == "Kora",
    "An AI reply without an author should be the conversation's agent, and one with agents the first that answered.");
Check(thread.Messages[0].ReplyAgents[1].Agent is { AvatarStyle: "dash", AvatarTone: "Sky" } && thread.Messages[0].ReplyAgents[0].Agent.AvatarStyle is { Length: > 0 },
    "Agents should wear the look the AI service named, else one picked from their name.");
Check(thread.AgentControl is { Question.Id: "question-1", CanSaveAnswer: false, CanCorrectMessages: false, MaxAnswerLength: 1000 },
    "Question or permission was not mapped.");
await Blocked(() => inbox.SendAsync(workspace, key, new InboxTextReply(Guid.NewGuid(), "Test reply"), ct), "A human reply was allowed while the agent owned replies.");
await Blocked(() => inbox.ExecuteAsync(workspace, key,
    new(Guid.NewGuid(), thread.AgentControl!.Revision, InboxAgentAction.Answer, ItemId: "question-1", Answer: "Answer", SaveForNextTime: true), ct),
    "A reply-only role could persist the answer into shared knowledge.");

transport.AgentReplies = true;
var answer = await inbox.ExecuteAsync(workspace, key, new(Guid.NewGuid(), thread.AgentControl!.Revision,
    InboxAgentAction.Answer, ItemId: "question-1", Answer: "Answer"), ct);
Check(answer is { AgentWillReply: true, CustomerReply: null, SuggestedReply: null, Control.Question: null }, "Agent reply was misrepresented.");
Check(transport.LastBody?.GetProperty("saveForNextTime").GetBoolean() == false && transport.LastBody?.GetProperty("answer").GetString() == "Answer",
    "Wrong answer contract.");
await UseRole("Owner");
transport.Question = true; transport.AgentReplies = false;
var owner = await inbox.ReadAsync(workspace, key, ct);
var saved = await inbox.ExecuteAsync(workspace, key, new(Guid.NewGuid(), owner!.Revision, InboxAgentAction.Answer,
    ItemId: "question-1", Answer: "Approved business detail", SaveForNextTime: true), ct);
Check(saved is { AgentWillReply: false, SuggestedReply: null, CustomerReply: null } &&
    transport.LastBody?.GetProperty("saveForNextTime").GetBoolean() == true, "Human reply outcome or optional learning was changed.");
transport.Question = true;
var pending = await inbox.ReadAsync(workspace, key, ct);
var done = await inbox.ExecuteAsync(workspace, key, new(Guid.NewGuid(), pending!.Revision, InboxAgentAction.MarkDone, ItemId: "question-1"), ct);
Check(done.Control.Question is null && transport.LastWrite?.EndsWith("/questions/question-1/done") == true, "Done didn't use the existing resolution action.");
transport.Approval = true;
var approval = await inbox.ReadAsync(workspace, key, ct);
var denied = await inbox.ExecuteAsync(workspace, key, new(Guid.NewGuid(), approval!.Revision, InboxAgentAction.Deny, ItemId: "approval-1"), ct);
Check(denied.Control.Approval is null && transport.LastBody?.GetProperty("decision").GetString() == "denied", "Wrong approval contract.");
transport.Approval = transport.AlreadyDecided = true;
var racedApproval = await inbox.ReadAsync(workspace, key, ct);
await Blocked(() => inbox.ExecuteAsync(workspace, key, new(Guid.NewGuid(), racedApproval!.Revision, InboxAgentAction.Approve,
    ItemId: "approval-1"), ct), "An already-decided approval was reported as a new decision.");

transport.AiState = "handoff"; transport.Channel = "tiktok";
await inbox.ListAsync(workspace, 0, ct);
thread = await inbox.ReadAsync(workspace, key, null, ct);
Check(thread is { CanReply: true, CanQuote: false, CanAttach: false, CanRecordVoice: false }, "Wrong TikTok capabilities.");
await Blocked(() => inbox.SendAsync(workspace, key, new InboxTextReply(Guid.NewGuid(), "Quoted reply") { ReplyToMessageId = "message-1" }, ct),
    "An unsupported quote was submitted.");
transport.Expired = true;
// A send trusts the conversation as read in the last 30 seconds (live updates keep it current); once the phone has read
// that the window closed, the send is refused before it reaches the API.
await inbox.ListAsync(workspace, 0, ct);
await Blocked(() => inbox.SendAsync(workspace, key, new InboxTextReply(Guid.NewGuid(), "Test reply"), ct), "An expired reply window was ignored.");
transport.Expired = false;
await inbox.ListAsync(workspace, 0, ct); // the customer wrote again: the next read opens the window
var sent = await inbox.SendAsync(workspace, key, new InboxTextReply(Guid.NewGuid(), "Approved reply"), ct);
Check(sent.Id == "message-1" && transport.LastBody?.GetProperty("requestId").GetGuid() != Guid.Empty,
    "A permitted reply was not submitted through the existing message route.");

var notes = (IInboxNotes)inbox;
Check((await notes.ListAsync(workspace, key, ct)).Single().Author == "Team member", "Notes don't read from the private route.");
var note = await notes.AddAsync(workspace, key, "  Private to the team  ", null, ct);
Check(note.Text == "Private to the team" && transport.LastWrite?.EndsWith("/notes") == true, "A note did not use the private route.");
Check(notes.CanDeleteNote, "Note deletion was not enabled for an owner.");
await Blocked(() => notes.DeleteAsync("other-workspace", key, note.Id, ct), "Deletion ignored the workspace boundary.");
Check(transport.LastWriteMethod == HttpMethod.Post, "A mismatched workspace reached the delete route.");
await notes.DeleteAsync(workspace, key, note.Id, ct);
Check(transport.LastWriteMethod == HttpMethod.Delete && transport.LastWrite == $"/api/conversations/{transport.Connection}/notes/{note.Id}" &&
    transport.LastWriteQuery == "?sender=customer%40example" && transport.LastBody is null,
    "Deletion did not target the exact private note with an empty request body.");
Check((await notes.ListAsync(workspace, key, ct)).Count == 0, "The deleted note still appears in the private note list.");
try { await notes.DeleteAsync(workspace, key, note.Id, ct); throw new Exception("Expected a missing-note response."); }
catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
transport.DenyDelete = true;
try { await notes.DeleteAsync(workspace, key, note.Id, ct); throw new Exception("Expected a forbidden response."); }
catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden) { }
var customer = (IInboxCustomerData)inbox;
var contact = await customer.ReadAsync(workspace, key, ct);
Check(contact.Email == "customer@example.test" && contact.Profiles.Single().Conversation == key && !contact.TasksAvailable,
    "Customer details didn't respect confirmed identity or expose unavailable task actions.");
var media = await customer.MediaAsync(workspace, key, null, ct);
Check(media.Items.Single().File.CanPreview && media.NextBefore == "older", "Shared media was not mapped.");
await Blocked(() => inbox.DownloadAsync(workspace, key with { Sender = "someone else" }, media.Items.Single().File.Id, ct),
    "Cached media crossed a conversation boundary.");
Console.WriteLine("Passed: permissions, workspace/media isolation, questions, approval, channel limits, reply-window checks, private note deletion and customer details.");
await LinkedTaskChecks.RunAsync();
await TaskQuestionChecks.RunAsync();
await RealtimeChecks.RunAsync();
await ChannelConnectionChecks.RunAsync();
await MobileAiActivityChecks.RunAsync();
await MobileAiOperationsFeedChecks.RunAsync();
await MobileOrientationChecks.RunAsync();
await MobileAgentQuestionChecks.RunAsync();
await MobileAgentDirectoryChecks.RunAsync();
await MobileAgentManagementChecks.RunAsync();

sealed class FakeInbox : HttpMessageHandler
{
    public Guid Connection { get; } = Guid.NewGuid();
    public bool Question { get; set; } = true;
    public bool AgentReplies { get; set; }
    public bool Approval { get; set; }
    public bool AlreadyDecided { get; set; }
    public bool Expired { get; set; }
    public string AiState { get; set; } = "active";
    public string Channel { get; set; } = "whatsapp";
    public JsonElement? LastBody { get; private set; }
    public string? LastWrite { get; private set; }
    public HttpMethod? LastWriteMethod { get; private set; }
    public string? LastWriteQuery { get; private set; }
    public bool DenyDelete { get; set; }
    private bool _noteDeleted;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Headers.Authorization?.Parameter != "test-token") throw new Exception("Missing authentication.");
        var path = request.RequestUri!.AbsolutePath;
        var now = DateTime.UtcNow;
        var message = new { id = "message-1", text = "Reply", outgoing = true, status = "sent", receivedAt = now, kind = "ai",
            agents = new[] { new { id = "one", name = "Kora", status = "answered", avatar = (string?)null, question = "Has it been paid?", answer = "Yes, in full." },
                new { id = "two", name = "Tobi", status = "answered", avatar = (string?)"look-dash-sky", question = "Where is the order?", answer = "In transit." },
                new { id = "three", name = "Nia", status = "skipped", avatar = (string?)null, question = "How was it packed?", answer = "" } } };
        if (request.Method != HttpMethod.Get)
        {
            LastWrite = path;
            LastWriteMethod = request.Method;
            LastWriteQuery = request.RequestUri.Query;
            LastBody = request.Content is null ? null : await request.Content.ReadFromJsonAsync<JsonElement>(token);
        }
        if (path == "/api/conversations")
            return Reply(new[] { new { connectionId = Connection, sender = "customer@example", name = "Customer", preview = "Hello", updatedAt = now,
                channel = Channel, lastCustomerMessageAt = Expired ? now.AddDays(-5) : now.AddMinutes(-1), replyWindowHours = Channel == "tiktok" ? 48 : 24,
                aiState = AiState, aiAgent = new { id = "one", name = "Kora" }, needsAnswer = Question,
                pendingApproval = Approval ? new { approvalId = "approval-1", tool = "Calendar", reason = "Confirm this booking" } : null } });
        if (path.EndsWith("/messages"))
        {
            if (request.Method == HttpMethod.Post) return Reply(message);
            var entries = new List<object> { message, new { id = "event-1", text = "Agent asked", kind = "system", receivedAt = now },
                // As the live API sends an AI reply from before its agents were kept: kind "ai", no author, no agents.
                new { id = "legacy-1", text = "Earlier reply", outgoing = true, status = "read", receivedAt = now.AddMinutes(-5), kind = "ai" } };
            if (Question) entries.Add(new { id = "question-1", text = "Is it available?", kind = "ai_question", status = "open", receivedAt = now });
            return Reply(new { messages = entries });
        }
        if (path.EndsWith("/questions/question-1/answer")) { Question = false; return Reply(new { agentReplies = AgentReplies }); }
        if (path.EndsWith("/questions/question-1/done")) { Question = false; return Reply(new { }); }
        if (path == "/api/ai-operations/approvals/approval-1") { Approval = false; return Reply(new { status = AlreadyDecided ? "already_decided" : "no_turn" }); }
        if (path.EndsWith("/notes/note-1") && request.Method == HttpMethod.Delete)
        {
            if (DenyDelete) return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (_noteDeleted) return new HttpResponseMessage(HttpStatusCode.NotFound);
            _noteDeleted = true;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
        if (path.EndsWith("/notes"))
        {
            var note = new { id = "note-1", text = LastBody?.TryGetProperty("text", out var text) == true ? text.GetString() : "Private", authorName = "Team member", createdAt = now };
            return request.Method == HttpMethod.Get ? Reply(_noteDeleted ? [] : new[] { note }) : Reply(note);
        }
        if (path == "/api/customers/resolve") return Reply(new { profile = new { customer = new {
            email = "customer@example.test", identities = new[] { new { connectionId = Connection, platform = Channel, sender = "customer@example" } }
        } } });
        if (path.EndsWith("/media")) return Reply(new { nextBefore = "older", items = new[] { new { messageId = "message-1", receivedAt = now,
            media = new { kind = "image", url = "https://test.invalid/signed-media" } } } });
        throw new Exception($"Unexpected request: {request.Method} {path}");
    }
    private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}

static class SecureStorage
{
    public static SecureStorageStub Default { get; } = new();
    public sealed class SecureStorageStub
    {
        public Task SetAsync(string key, string value) => Task.CompletedTask;
        public Task<string?> GetAsync(string key) => Task.FromResult<string?>(null);
        public bool Remove(string key) => true;
    }
}

