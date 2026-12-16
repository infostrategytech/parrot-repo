using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Web.Features.Auth.Models;
using Parrot.Application.Tasks;
using Parrot.Domain.Entities;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Dashboard.TaskRequests;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Services.Realtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test.Parrot.Api.Tests.Web.TaskRequests;

// The web's task questions over a scripted API: the routes and bodies it sends for each action, how it reads the
// answers back into what the screens use, and that the API's refusals reach the screens in its own words.
public sealed class ApiTaskQuestionsTests
{
    private static readonly Guid Connection = Guid.Parse("5f1b7c1e-2c66-4d7a-9a52-0c2c4a5d1e11");
    private static readonly Guid QuestionId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Api _api = new();
    private readonly RealtimeClient _realtime;
    private readonly NotificationPopups _popups = new();
    private readonly List<NotificationAlert> _alerts = [];
    private readonly ApiTaskQuestions _questions;

    public ApiTaskQuestionsTests()
    {
        AuthState auth = new();
        auth.SetUser(new AuthResponse { UserId = "me", WorkspaceId = "ws", Token = "token", ExpiresAt = DateTime.UtcNow.AddHours(1) });
        _realtime = new RealtimeClient(auth, new ConfigurationBuilder().Build(), NullLogger<RealtimeClient>.Instance);
        _popups.AlertRequested += _alerts.Add;
        _questions = new ApiTaskQuestions(new HttpClient(_api) { BaseAddress = new Uri("http://api/") }, auth, _realtime, _popups);
    }

    // What the hub's "taskQuestionChanged" does, without a hub.
    private async Task PushAsync(TaskQuestionChangedEvent change)
    {
        Func<TaskQuestionChangedEvent, Task>? handler = (Func<TaskQuestionChangedEvent, Task>?)typeof(RealtimeClient)
            .GetField(nameof(RealtimeClient.TaskQuestionChanged), BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_realtime);
        await handler!(change);
    }

    private static TaskQuestionChangedEvent Pushed(string change, string by, string askedBy = "me", string askedOf = "mo") =>
        new(QuestionId, 12, change, new TaskPersonResponse(by, by == "me" ? "Ngozi Eze" : "Mo Demo"),
            new TaskPersonResponse(askedBy, "Ngozi Eze"), new TaskPersonResponse(askedOf, "Mo Demo"));

    private static TaskQuestionResponse Response(int revision = 1, string? answer = null, bool closed = false, Guid? connection = null) =>
        new(QuestionId, 12, connection ?? Connection, "234801", "Is the red velvet still available?",
            new TaskPersonResponse("me", "Ngozi Eze"), new TaskPersonResponse("mo", "Mo Demo"), revision,
            DateTime.UtcNow, DateTime.UtcNow, answer, answer is null ? null : DateTime.UtcNow, closed, closed ? DateTime.UtcNow : null);

    [Fact]
    public async Task List_ReadsTheQuestions_AsTheScreensNameTasksAndChats()
    {
        _api.Reply(HttpStatusCode.OK, new List<TaskQuestionResponse> { Response(2, "Yes, two left.") });

        TaskQuestion question = Assert.Single(await _questions.ListAsync());

        Assert.Equal(("GET", "/api/tasks/questions"), _api.Last);
        Assert.Equal((QuestionId.ToString(), "T-12", $"{Connection}:234801", 2, "Yes, two left."),
            (question.Id, question.TaskId, question.ConversationId, question.Revision, question.Answer));
        Assert.Equal(new TaskPerson("mo", "Mo Demo"), question.AskedOf);
        Assert.True(question.Waits("me"));
    }

    [Fact]
    public async Task List_ForSomeoneWhoOnlyReadsTaskReports_IsEmpty()
    {
        _api.Reply(HttpStatusCode.Forbidden, new { errorCode = "FORBIDDEN", message = "You don't have access." });

        Assert.Empty(await _questions.ListAsync());
    }

    [Fact]
    public async Task People_AreTheTasksTeammates_WithTheirRoles()
    {
        _api.Reply(HttpStatusCode.OK, new List<TaskTeammateResponse> { new("mo", "Mo Demo", "Conversation Manager", true) });

        QuestionPerson person = Assert.Single(await _questions.PeopleAsync("T-12"));

        Assert.Equal(("GET", "/api/tasks/12/teammates"), _api.Last);
        Assert.Equal(new QuestionPerson(new TaskPerson("mo", "Mo Demo"), "Conversation Manager", true), person);
    }

    [Fact]
    public async Task Ask_PostsTheQuestion_AndTellsTheScreens()
    {
        int changed = 0;
        _questions.Changed += () => changed++;
        Guid request = Guid.NewGuid();
        _api.Reply(HttpStatusCode.Created, Response());

        await _questions.ApplyAsync(new QuestionCommand(request, QuestionAction.Ask, "T-12", Text: "Is the red velvet still available?", PersonId: "mo"));

        Assert.Equal(("POST", "/api/tasks/12/questions"), _api.Last);
        AskTaskQuestionRequest sent = _api.Body<AskTaskQuestionRequest>();
        Assert.Equal(new AskTaskQuestionRequest(request, "mo", "Is the red velvet still available?"), sent);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task AnswerAndClose_GoToTheQuestion_WithTheRevisionTheScreenRead()
    {
        Guid answerRequest = Guid.NewGuid();
        Guid closeRequest = Guid.NewGuid();
        _api.Reply(HttpStatusCode.OK, Response(2, "Yes"));

        await _questions.ApplyAsync(new QuestionCommand(answerRequest, QuestionAction.Answer, "T-12", QuestionId.ToString(), 1, "Yes"));
        Assert.Equal(("POST", $"/api/tasks/12/questions/{QuestionId}/answer"), _api.Last);
        Assert.Equal(new AnswerTaskQuestionRequest(answerRequest, 1, "Yes"), _api.Body<AnswerTaskQuestionRequest>());

        _api.Reply(HttpStatusCode.OK, Response(3, "Yes", closed: true));
        TaskQuestion closed = await _questions.ApplyAsync(new QuestionCommand(closeRequest, QuestionAction.Close, "T-12", QuestionId.ToString(), 2));
        Assert.Equal(("POST", $"/api/tasks/12/questions/{QuestionId}/close"), _api.Last);
        Assert.Equal(new CloseTaskQuestionRequest(closeRequest, 2), _api.Body<CloseTaskQuestionRequest>());
        Assert.True(closed.Closed);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "You've already asked Mo Demo about this task. Wait for their answer, or close that question first.")]
    [InlineData(HttpStatusCode.BadRequest, "That person can't be asked about this task.")]
    [InlineData(HttpStatusCode.NotFound, "Task not found.")]
    [InlineData(HttpStatusCode.Forbidden, "Only the person asked can answer this question.")]
    public async Task ARefusal_ReachesTheScreenInTheApisWords_AndNothingIsReread(HttpStatusCode status, string message)
    {
        int changed = 0;
        _questions.Changed += () => changed++;
        _api.Reply(status, new { errorCode = "X", message });

        InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _questions.ApplyAsync(new QuestionCommand(Guid.NewGuid(), QuestionAction.Ask, "T-12", Text: "Hi", PersonId: "mo")));

        Assert.Equal(message, refused.Message);
        Assert.Equal(0, changed);
    }

    [Fact]
    public async Task AServerFailure_StaysAFailureTheScreensRetry()
    {
        _api.Reply(HttpStatusCode.InternalServerError, new { errorCode = "X", message = "Boom" });

        await Assert.ThrowsAsync<global::Parrot.Web.Services.ApiException>(() =>
            _questions.ApplyAsync(new QuestionCommand(Guid.NewGuid(), QuestionAction.Ask, "T-12", Text: "Hi", PersonId: "mo")));
    }

    [Fact]
    public async Task ATaskIdTheApiDoesntUse_IsRefusedBeforeAnythingIsSent()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _questions.PeopleAsync("local-7"));

        Assert.Null(_api.Last.Method);
    }

    [Fact]
    public async Task AQuestionOnATaskWithNoConversation_HasNoChat()
    {
        _api.Reply(HttpStatusCode.OK, new List<TaskQuestionResponse> { Response() with { ConnectionId = null, Sender = null } });

        Assert.Equal("", Assert.Single(await _questions.ListAsync()).ConversationId);
    }

    [Theory]
    [InlineData(WorkTaskActions.Asked, "Mo Demo", "Asked Mo Demo a question")]
    [InlineData(WorkTaskActions.Answered, "Ngozi Eze", "Answered Ngozi Eze's question")]
    public void History_SaysWhoAskedWhom_WithoutTheWords(string action, string other, string expected)
    {
        TaskEventResponse entry = new(DateTime.UtcNow, action, "Someone", "id", other, "target", null);

        Assert.Equal(expected, TaskWords.What(entry, TaskKind.Order));
    }

    [Fact]
    public async Task ATeammatesAnswerToMyQuestion_PopsUp_AndTheScreensReadAgain()
    {
        int changed = 0;
        _questions.Changed += () => changed++;

        await PushAsync(Pushed(TaskQuestionService.Answered, by: "mo"));

        NotificationAlert alert = Assert.Single(_alerts);
        Assert.Equal(("Mo answered your question about T-12", "/dashboard/tasks/T-12"), (alert.Title, alert.Href));
        Assert.Equal(1, changed);
    }

    [Fact]
    public void AQuestionAskedOfMe_PopsUp_WithoutTheCustomerOrTheWords()
    {
        NotificationAlert? alert = ApiTaskQuestions.Alert(Pushed(TaskQuestionService.Asked, by: "mo", askedBy: "mo", askedOf: "me"), "me");

        Assert.Equal("Mo asked you a question about T-12", alert?.Title);
    }

    [Theory]
    [InlineData(TaskQuestionService.Asked, "me", "me", "mo")] // My own question: nothing to tell me.
    [InlineData(TaskQuestionService.Answered, "me", "mo", "me")] // My own answer.
    [InlineData(TaskQuestionService.Closed, "mo", "mo", "me")] // Closing is never my move.
    [InlineData(TaskQuestionService.Asked, "mo", "mo", "eve")] // The owner reads it, but it isn't theirs.
    public void AChangeThatIsntMyMove_DoesntPopUp(string change, string by, string askedBy, string askedOf)
    {
        Assert.Null(ApiTaskQuestions.Alert(Pushed(change, by, askedBy, askedOf), "me"));
    }

    [Fact]
    public async Task MyOwnChange_PushedBack_RereadsWithoutAPopUp()
    {
        int changed = 0;
        _questions.Changed += () => changed++;

        await PushAsync(Pushed(TaskQuestionService.Asked, by: "me"));

        Assert.Empty(_alerts);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task WithTheBellLive_ItsNotificationPopsUpInstead_SoTheQuestionIsntSaidTwice()
    {
        AuthState auth = new();
        auth.SetUser(new AuthResponse { UserId = "me", WorkspaceId = "ws", Token = "token", ExpiresAt = DateTime.UtcNow.AddHours(1) });
        RealtimeClient realtime = new(auth, new ConfigurationBuilder().Build(), NullLogger<RealtimeClient>.Instance);
        using ApiNotificationFeed bell = new(new HttpClient(_api) { BaseAddress = new Uri("http://api/") }, auth, realtime);
        using ApiTaskQuestions questions = new(new HttpClient(_api) { BaseAddress = new Uri("http://api/") }, auth, realtime, _popups, bell);
        int changed = 0;
        questions.Changed += () => changed++;

        Func<TaskQuestionChangedEvent, Task> handler = (Func<TaskQuestionChangedEvent, Task>)typeof(RealtimeClient)
            .GetField(nameof(RealtimeClient.TaskQuestionChanged), BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(realtime)!;
        await handler(Pushed(TaskQuestionService.Asked, by: "mo", askedBy: "mo", askedOf: "me"));

        Assert.Empty(_alerts);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void AfterDisposing_PushesAreNoLongerHeard()
    {
        _questions.Dispose();

        Assert.Null(typeof(RealtimeClient).GetField(nameof(RealtimeClient.TaskQuestionChanged), BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(_realtime));
    }

    private sealed class Api : HttpMessageHandler
    {
        private HttpStatusCode _status = HttpStatusCode.OK;
        private string _body = "";
        private string? _sent;

        public (string? Method, string? Path) Last { get; private set; }

        public void Reply(HttpStatusCode status, object body) => (_status, _body) = (status, JsonSerializer.Serialize(body, Json));

        public T Body<T>() => JsonSerializer.Deserialize<T>(_sent!, Json)!;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("Bearer token", request.Headers.Authorization?.ToString());
            Last = (request.Method.Method, request.RequestUri!.AbsolutePath);
            _sent = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, "application/json") };
        }
    }
}
