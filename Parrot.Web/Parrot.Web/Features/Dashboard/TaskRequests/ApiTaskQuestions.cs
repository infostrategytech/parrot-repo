using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Application.Tasks;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Services;
using Parrot.Web.Services.Realtime;

namespace Parrot.Web.Features.Dashboard.TaskRequests;

/// <summary>
/// Questions about tasks between teammates, as the API keeps them for the session's workspace. The API enforces who
/// may read and change each one. What it refuses (a second question to the same person, a stale screen, a teammate who
/// can't open the chat) comes back as an InvalidOperationException with its words, which the screens show as they
/// are; anything else is the ApiException the screens treat as "try again". Every change that saves, here or by a
/// teammate (pushed live), tells the screens to read again; a teammate's question or answer for you also pops up.
/// </summary>
public sealed class ApiTaskQuestions : ITaskQuestions, IDisposable
{
    private const string Prefix = "T-";

    private static readonly JsonSerializerOptions WriteOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly AuthState _auth;
    private readonly RealtimeClient _realtime;
    private readonly NotificationPopups _popups;
    private readonly INotificationFeed? _feed;

    public ApiTaskQuestions(HttpClient http, AuthState auth, RealtimeClient realtime, NotificationPopups popups, INotificationFeed? feed = null)
    {
        (_http, _auth, _realtime, _popups, _feed) = (http, auth, realtime, popups, feed);
        realtime.TaskQuestionChanged += OnPushedAsync;
        realtime.Reconnected += OnReconnectedAsync;
    }

    public bool Available => true;

    public event Action? Changed;

    // A teammate's change: read again, and pop up what is now this person's move. With the bell live, the API's
    // notification pops up from there instead, so it isn't said twice.
    private Task OnPushedAsync(TaskQuestionChangedEvent change)
    {
        if (_feed is not { Available: true } && Alert(change, _auth.CurrentUser?.UserId) is { } alert) _popups.Alert(alert);
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    // Whatever was pushed while the connection was down was missed live.
    private Task OnReconnectedAsync()
    {
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    /// <summary>What pops up for <paramref name="me"/>: a question asked of them, or an answer to theirs, by someone else.</summary>
    public static NotificationAlert? Alert(TaskQuestionChangedEvent change, string? me)
    {
        if (me is null || change.By.Id == me) return null;
        string task = Prefix + change.TaskNumber.ToString(CultureInfo.InvariantCulture);
        string who = change.By.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? change.By.Name;
        string? title = change.Change switch
        {
            TaskQuestionService.Asked when change.AskedOf.Id == me => $"{who} asked you a question about {task}",
            TaskQuestionService.Answered when change.AskedBy.Id == me => $"{who} answered your question about {task}",
            _ => null,
        };
        return title is null ? null : new NotificationAlert($"task-question:{change.QuestionId}:{change.Change}", title, "Teammate question", $"/dashboard/tasks/{task}");
    }

    public void Dispose()
    {
        _realtime.TaskQuestionChanged -= OnPushedAsync;
        _realtime.Reconnected -= OnReconnectedAsync;
    }

    public async Task<IReadOnlyList<TaskQuestion>> ListAsync(CancellationToken ct = default)
    {
        try
        {
            List<TaskQuestionResponse> questions = await RequestAsync<List<TaskQuestionResponse>>(HttpMethod.Get, "api/tasks/questions", null, ct) ?? [];
            return [.. questions.Select(ToQuestion)];
        }
        catch (ApiException e) when (e.StatusCode == HttpStatusCode.Forbidden)
        {
            // Reading task reports only (the Analyst): there are no questions to work.
            return [];
        }
    }

    public async Task<IReadOnlyList<QuestionPerson>> PeopleAsync(string taskId, CancellationToken ct = default)
    {
        List<TaskTeammateResponse> people = await RequestAsync<List<TaskTeammateResponse>>(HttpMethod.Get, $"{Path(taskId)}/teammates", null, ct) ?? [];
        return [.. people.Select(p => new QuestionPerson(new TaskPerson(p.Id, p.Name), p.Role, p.CanReply))];
    }

    public async Task<TaskQuestion> ApplyAsync(QuestionCommand command, CancellationToken ct = default)
    {
        string task = Path(command.TaskId);
        (string path, object body) = command.Action switch
        {
            QuestionAction.Ask => ($"{task}/questions", (object)new AskTaskQuestionRequest(command.RequestId, command.PersonId, command.Text)),
            QuestionAction.Answer => ($"{task}/questions/{QuestionId(command)}/answer", new AnswerTaskQuestionRequest(command.RequestId, command.Revision, command.Text)),
            QuestionAction.Close => ($"{task}/questions/{QuestionId(command)}/close", new CloseTaskQuestionRequest(command.RequestId, command.Revision)),
            _ => throw new InvalidOperationException("This action isn't available."),
        };

        TaskQuestionResponse saved;
        try
        {
            saved = await RequestAsync<TaskQuestionResponse>(HttpMethod.Post, path, body, ct)
                ?? throw new HttpRequestException("The server returned an empty response.");
        }
        catch (ApiException e) when (e.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            throw new InvalidOperationException(e.UserMessage, e);
        }

        Changed?.Invoke();
        return ToQuestion(saved);
    }

    private static TaskQuestion ToQuestion(TaskQuestionResponse q) => new(
        q.Id.ToString(),
        Prefix + q.TaskNumber.ToString(CultureInfo.InvariantCulture),
        // The Inbox names a conversation "{connection}:{sender}"; a task with no conversation has none.
        q.ConnectionId is { } connection && q.Sender is { } sender ? $"{connection}:{sender}" : "",
        q.Text,
        new TaskPerson(q.AskedBy.Id, q.AskedBy.Name),
        new TaskPerson(q.AskedOf.Id, q.AskedOf.Name),
        q.Revision,
        q.UpdatedAt,
        q.Answer,
        q.Closed);

    private static string QuestionId(QuestionCommand command) =>
        Guid.TryParse(command.QuestionId, out Guid id) ? id.ToString() : throw new InvalidOperationException("Refresh and try again.");

    private static string Path(string id) =>
        id.StartsWith(Prefix, StringComparison.Ordinal) && int.TryParse(id[Prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? $"api/tasks/{number}"
            : throw new InvalidOperationException("Open the task again.");

    private async Task<T?> RequestAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        string token = _auth.IsAuthenticated ? _auth.CurrentUser!.Token : throw new InvalidOperationException("Sign in to work on tasks.");
        using HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: WriteOptions);
        using HttpResponseMessage response = await _http.SendAsync(request, ct);
        await response.EnsureApiSuccessAsync();
        if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0) return default;
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
    }
}
