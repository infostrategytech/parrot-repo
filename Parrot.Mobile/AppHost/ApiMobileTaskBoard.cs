using System.Globalization;
using System.Text.Json;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;

namespace Parrot.Mobile.AppHost;

/// <summary>The authenticated task list and mutations used by the web. The Inbox and Tasks tab read the same records.</summary>
public sealed class ApiMobileTaskBoard(MobileApiSession api) : ITaskBoard, IInboxCustomerTasks
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _nonRepeatable = new(1, 1);
    private readonly Dictionary<(string User, string Workspace, string Operation, Guid Request), TaskBoardItem?> _writes = [];
    private MobileApiSessionData? _stageSession;
    public event Action<string>? Changed;
    public bool Available => CanCreate || Allows("analytics.tasks");
    public bool CanCreate => Allows("conversations.view") || Allows("conversations.take-over");
    public bool CanOpenConversation => Allows("conversations.view");
    public bool HasNewStates => _stageSession is not null && ReferenceEquals(api.Current, _stageSession);

    public async Task<IReadOnlyList<TaskBoardItem>> ListAsync(string workspace, CancellationToken token)
    {
        var session = Scope(workspace);
        var peopleRead = PeopleAsync(session, workspace, token);
        var tasks = await ReadWithDeadlineAsync(readToken => RequestAsync<List<TaskDto>>(session, HttpMethod.Get, "api/tasks", null, readToken), token);
        await peopleRead;
        // Older deployments return only the broad state. Don't expose extended status edits on those servers.
        if (tasks.Any(task => !string.IsNullOrWhiteSpace(task.Stage))) _stageSession = session;
        var items = tasks.Select(Map).ToArray();
        if (ReferenceEquals(api.Current, session)) { _kept = (session, workspace, DateTimeOffset.UtcNow, items); _lines = ChatLines(tasks); }
        return items;
    }

    // What was done to a conversation's tasks, as lines in its chat (designer, 7 December 2026: "Cunha raised a task",
    // as the demo shows). The API keeps these only in each task's history, so the phone words them, for the task's
    // exact conversation. Status and owner only, as the demo: urgency, dates and notes stay in the task.
    private IReadOnlyList<InboxChatEvent> _lines = [];
    public IReadOnlyList<InboxChatEvent> ChatLines(string workspace) => Kept(workspace) is null ? [] : _lines;

    private IReadOnlyList<InboxChatEvent> ChatLines(IEnumerable<TaskDto> tasks)
    {
        var lines = new List<InboxChatEvent>();
        var me = api.Current?.Email;
        foreach (var task in tasks)
        {
            if (task.Customer is not { ConnectionId: { } connection, Sender: { Length: > 0 } sender } || connection == Guid.Empty) continue;
            var key = new InboxConversationKey(connection, sender);
            var (thing, aThing) = task.Kind switch
            {
                "Order" => ("the order", "an order"), "Quote" => ("the quote", "a quote"), "Booking" => ("the booking", "a booking"),
                "Issue" => ("the issue", "an issue"), "CallBack" => ("the call-back", "a call-back"), _ => ("the task", "a task"),
            };
            string? was = null;
            var history = task.History ?? [];
            for (var index = 0; index < history.Count; index++)
            {
                var entry = history[index];
                // The API gives a person with no name as their email: never shown in the chat. "You" for the person reading.
                var who = string.IsNullOrWhiteSpace(entry.Who) ? "A team member" : Person(entry.Who)!;
                if (who.Contains('@')) who = string.Equals(who, me, StringComparison.OrdinalIgnoreCase) ? "You" : "A team member";
                string? text = entry.Action switch
                {
                    "raised" => $"{who} raised {aThing} from this conversation.",
                    "added" => $"{who} added {aThing}.",
                    "assigned" when entry.Value is { Length: > 0 } name => string.Equals(name.Trim(), entry.Who?.Trim(), StringComparison.OrdinalIgnoreCase)
                        ? $"{who} took on {thing}." : $"{who} passed {thing} to {(Person(name)!.Contains('@') ? string.Equals(name.Trim(), me, StringComparison.OrdinalIgnoreCase) ? "you" : "a teammate" : Person(name))}.",
                    "unassigned" => $"{who} left {thing} for anyone.",
                    "state" when entry.Value is { Length: > 0 } code => State(code) switch
                    {
                        "Done" => $"{who} marked {thing} as done.",
                        "Cancelled" => $"{who} cancelled {thing}.",
                        "Open" when was is "Done" or "Cancelled" => $"{who} reopened {thing}.",
                        var state => TaskBoardWords.State(task.Kind, state) is var label && label != "Status unavailable" ? $"{who} moved {thing} to {label}." : null,
                    },
                    _ => null,
                };
                if (entry.Action == "state" && entry.Value is { Length: > 0 } now) was = State(now);
                if (text is not null) lines.Add(new($"task:{task.Number}:{entry.At.Ticks}:{index}", key, text, Utc(entry.At)));
            }
        }
        return lines;
    }

    // The tasks as last read (designer, 7 December 2026: a task opens at once, as WhatsApp opens a chat). Only for the
    // same session and workspace, so a switch or a sign-out never shows another's tasks.
    private (MobileApiSessionData Session, string Workspace, DateTimeOffset At, IReadOnlyList<TaskBoardItem> Items)? _kept;
    private static readonly TimeSpan RecentFor = TimeSpan.FromMinutes(1);
    public IReadOnlyList<TaskBoardItem>? Kept(string workspace) =>
        _kept is { } kept && api.Current?.Account == kept.Session.Account && kept.Workspace == workspace ? kept.Items : null;

    /// <summary>The tasks, read again only when the last read is over a minute old.</summary>
    public async Task<IReadOnlyList<TaskBoardItem>> RecentAsync(string workspace, CancellationToken token) =>
        _kept is { } kept && api.Current?.Account == kept.Session.Account && kept.Workspace == workspace && DateTimeOffset.UtcNow - kept.At < RecentFor
            ? kept.Items : await ListAsync(workspace, token);

    public async Task<bool?> ChatPaymentsAsync(string workspace, CancellationToken token)
    {
        var session = Scope(workspace);
        var setup = await ReadWithDeadlineAsync(readToken => RequestAsync<TaskSetupDto>(session, HttpMethod.Get, "api/tasks/setup", null, readToken), token);
        return setup.ChatPayments;
    }

    public async Task<IReadOnlyList<InboxTaskPerson>> TeamAsync(string workspace, CancellationToken token)
    {
        var session = Scope(workspace);
        var team = await ReadWithDeadlineAsync(readToken => RequestAsync<TeamDto>(session, HttpMethod.Get, "api/tasks/team", null, readToken), token);
        await PeopleAsync(session, workspace, token);
        return (team.People ?? []).Select(person => person with { Name = Person(person.Name, person.Id) ?? person.Name }).ToArray();
    }

    public async Task<IReadOnlyList<TaskCustomerRef>> CustomersAsync(string workspace, CancellationToken token)
    {
        var session = Scope(workspace, write: true);
        if (!CanOpenConversation) return [];
        // Use the channel-scoped conversation list. Do not expose customer identities outside the user's Inbox.
        var rows = await RequestAsync<List<ConversationDto>>(session, HttpMethod.Get, "api/conversations?skip=0&take=100", null, token);
        return rows.Where(row => row.ConnectionId != Guid.Empty && !string.IsNullOrWhiteSpace(row.Sender))
            .Select(row => new TaskCustomerRef(CustomerName.Shown(row.Name, row.Sender, row.Channel), row.Channel ?? "", Conversation: new(row.ConnectionId, row.Sender))).ToArray();
    }

    public Task<IReadOnlyList<TaskCatalogItem>> ItemsAsync(string workspace, CancellationToken token)
    {
        Scope(workspace);
        return Task.FromResult<IReadOnlyList<TaskCatalogItem>>([]);
    }

    public Task<TaskBoardItem> CreateAsync(string workspace, Guid requestId, TaskDraft draft, CancellationToken token)
    {
        var session = Scope(workspace, write: true);
        var payload = Payload(draft);
        return OnceAsync(session, "create", requestId, HttpMethod.Post, "api/tasks", payload,
            "Couldn't confirm the task was added. Check Tasks before adding it again.", token);
    }

    public async Task<TaskBoardItem> EditAsync(string workspace, string taskId, int revision, TaskDraft draft, CancellationToken token)
    {
        var session = Scope(workspace, write: true);
        var path = Path(taskId);
        var payload = Payload(draft);
        var current = await FindAsync(workspace, taskId, token);
        if (current.Task.Revision != revision) throw Conflict();
        return await WriteAsync(session, HttpMethod.Put, path, payload, token);
    }

    public async Task<TaskBoardItem> ChangeAsync(string workspace, string taskId, TaskChange change, CancellationToken token)
    {
        var session = Scope(workspace, write: true);
        var path = Path(taskId);
        var current = await FindAsync(workspace, taskId, token);
        var original = change.Original ?? TaskChange.From(current.Task);
        var task = current.Task;
        var state = change.Status != original.Status;
        var urgent = change.Urgent != original.Urgent;
        var due = change.DueDate != original.DueDate || change.DueTime != original.DueTime;
        var assignee = change.AssigneeId != original.AssigneeId;
        // Send only fields the person intended to change. If another teammate has already changed that same field, stop.
        if ((state && task.Status != original.Status && task.Status != change.Status)
            || (urgent && task.Urgent != original.Urgent && task.Urgent != change.Urgent)
            || (due && (task.DueDate, task.DueTime) != (original.DueDate, original.DueTime)
                && (task.DueDate, task.DueTime) != (change.DueDate, change.DueTime))
            || (assignee && task.AssigneeId != original.AssigneeId && task.AssigneeId != change.AssigneeId))
            throw Conflict();
        if (state && task.Status != change.Status)
            current = await WriteAsync(session, HttpMethod.Put, path + "/state", new { State = ApiState(task.Kind, change.Status) }, token);
        if (urgent && task.Urgent != change.Urgent)
            current = await WriteAsync(session, HttpMethod.Put, path + "/urgent", new { change.Urgent }, token);
        if (due && (task.DueDate, task.DueTime) != (change.DueDate, change.DueTime))
            current = await WriteAsync(session, HttpMethod.Put, path + "/due",
                new Dictionary<string, object?> { ["dueAt"] = DueMoment(change.DueDate, change.DueTime), ["hasTime"] = change.DueDate is not null && change.DueTime is not null }, token);
        if (assignee && task.AssigneeId != change.AssigneeId)
            current = await WriteAsync(session, HttpMethod.Put, path + "/assignee", new Dictionary<string, object?> { ["assigneeId"] = change.AssigneeId }, token);
        return current;
    }

    public async Task<TaskBoardItem> SetPaymentAsync(string workspace, string taskId, InboxTaskPayment? payment, CancellationToken token)
    {
        var session = Scope(workspace, write: true);
        var desired = payment?.State;
        if (desired is not (null or InboxTaskPayment.PayOnDelivery or InboxTaskPayment.Collected))
            throw new InvalidOperationException("Payments confirmed by your wallet can't be changed here.");

        var current = await FindAsync(workspace, taskId, token);
        if (current.Task.Kind != "Order") throw new InvalidOperationException("Only orders can be paid on delivery.");
        var previous = current.Task.Payment?.State;
        if (previous == desired) return current;
        if (previous is not (null or InboxTaskPayment.PayOnDelivery) ||
            (desired == InboxTaskPayment.Collected && previous != InboxTaskPayment.PayOnDelivery))
            throw Conflict();

        // The server owns the amount, currency, collection time and collector; only send the requested state.
        return await WriteAsync(session, HttpMethod.Put, Path(taskId) + "/payment",
            new Dictionary<string, object?> { ["state"] = desired }, token);
    }

    public async Task<TaskBoardItem> SetValidUntilAsync(string workspace, string taskId, DateOnly? validUntil, CancellationToken token)
    {
        var session = Scope(workspace, write: true);
        var current = await FindAsync(workspace, taskId, token);
        if (current.Task.Kind != "Quote") throw new InvalidOperationException("Only quotes have an expiry date.");
        var end = validUntil?.ToDateTime(new TimeOnly(23, 59), DateTimeKind.Local).ToUniversalTime();
        return await WriteAsync(session, HttpMethod.Put, Path(taskId) + "/valid-until",
            new Dictionary<string, object?> { ["validUntil"] = end }, token);
    }

    public Task<TaskBoardItem> AddNoteAsync(string workspace, string taskId, Guid requestId, string text, CancellationToken token)
    {
        var session = Scope(workspace, write: true);
        text = text.Trim();
        if (text.Length is 0 or > 1000) throw new InvalidOperationException("Write a note of up to 1,000 characters.");
        var path = Path(taskId) + "/notes";
        return OnceAsync(session, path, requestId, HttpMethod.Post, path, new { Text = text },
            "Couldn't confirm the note was saved. Check Updates before adding it again.", token);
    }

    async Task<InboxCustomerTask> IInboxCustomerTasks.CreateAsync(string workspace, InboxConversationKey customer, InboxCreateTask request, CancellationToken token)
    {
        if (request.Validate() is { } error) throw new InvalidOperationException(error);
        var person = (await CustomersAsync(workspace, token)).FirstOrDefault(row => row.Conversation == customer)
            ?? throw new InvalidOperationException("Open the conversation again before adding a task.");
        return (await CreateAsync(workspace, request.RequestId,
            new TaskDraft(request.Kind, request.Title, request.Description, person, request.Address, Urgent: request.Urgent,
                DueDate: request.DueDate, AssigneeId: request.AssigneeId), token)).Task;
    }

    async Task<InboxCustomerTask> IInboxCustomerTasks.UpdateAsync(string workspace, InboxConversationKey customer, string taskId, InboxTaskProperties properties, CancellationToken token)
    {
        var item = await FindAsync(workspace, taskId, token, customer);
        return (await ChangeAsync(workspace, taskId, TaskChange.From(item.Task) with
        {
            Status = properties.Status, AssigneeId = properties.AssigneeId, Urgent = properties.Urgent,
            DueDate = properties.DueDate, DueTime = properties.DueDate is null ? null : item.Task.DueTime,
        }, token)).Task;
    }

    async Task<InboxCustomerTask> IInboxCustomerTasks.AddUpdateAsync(string workspace, InboxConversationKey customer, string taskId, Guid requestId, string text, CancellationToken token)
    {
        await FindAsync(workspace, taskId, token, customer);
        return (await AddNoteAsync(workspace, taskId, requestId, text, token)).Task;
    }

    private async Task<TaskBoardItem> FindAsync(string workspace, string taskId, CancellationToken token, InboxConversationKey? customer = null) =>
        (await ListAsync(workspace, token)).FirstOrDefault(item => item.Task.Id == taskId &&
            (customer is null || item.Customer?.Conversation == customer))
            ?? throw new InvalidOperationException("This task isn't available in your workspace.");

    private bool Allows(string permission) => api.Current is { } current &&
        (string.Equals(current.Role, "Owner", StringComparison.OrdinalIgnoreCase) || current.Permissions.Contains(permission, StringComparer.Ordinal));

    private MobileApiSessionData Scope(string workspace, bool write = false)
    {
        if (api.Current is not { } session || !string.Equals(session.CurrentWorkspaceId, workspace, StringComparison.Ordinal))
            throw new InvalidOperationException("Refresh to load the current workspace.");
        if (write ? !CanCreate : !Available) throw new InvalidOperationException(write ? "Your role can’t change tasks." : "Your role can’t view tasks.");
        return session;
    }

    private async Task<T> RequestAsync<T>(MobileApiSessionData session, HttpMethod method, string path, object? body, CancellationToken token)
    {
        CheckSession(session);
        try
        {
            var result = await api.RequestAsync<T>(method, path, body, token);
            CheckSession(session);
            return result;
        }
        catch (Exception error) when (error is JsonException or UnauthorizedAccessException)
        { throw new HttpRequestException("The server couldn't confirm this task operation.", error); }
    }

    private void CheckSession(MobileApiSessionData session)
    {
        if (!ReferenceEquals(api.Current, session)) throw new InvalidOperationException("Refresh to load the current workspace.");
    }

    private static async Task<T> ReadWithDeadlineAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(ReadTimeout);
        try { return await read(deadline.Token); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        { throw new HttpRequestException("The service took too long to load your tasks.", error); }
    }

    private async Task<TaskBoardItem> WriteAsync(MobileApiSessionData session, HttpMethod method, string path, object payload, CancellationToken token)
    {
        var saved = Map(await RequestAsync<TaskDto>(session, method, path, payload, token));
        Changed?.Invoke(session.CurrentWorkspaceId);
        return saved;
    }

    // The server does not accept request IDs for these POSTs. Coalesce matching retries in this app session
    // and never re-submit after an ambiguous result; the person checks the task list/history first.
    private async Task<TaskBoardItem> OnceAsync(MobileApiSessionData session, string operation, Guid requestId, HttpMethod method,
        string path, object payload, string unconfirmed, CancellationToken token)
    {
        if (requestId == Guid.Empty) throw new InvalidOperationException("Open the form again before saving.");
        var key = (session.UserId, session.CurrentWorkspaceId, operation, requestId);
        await _nonRepeatable.WaitAsync(token);
        try
        {
            CheckSession(session);
            if (_writes.TryGetValue(key, out var known)) return known ?? throw new TaskWriteUnconfirmedException(unconfirmed);
            try
            {
                var saved = await WriteAsync(session, method, path, payload, token);
                _writes[key] = saved;
                return saved;
            }
            catch (Exception error) when (error is OperationCanceledException ||
                error is HttpRequestException http && (http.StatusCode is null || (int)http.StatusCode.Value >= 500))
            {
                _writes[key] = null;
                if (token.IsCancellationRequested) throw;
                throw new TaskWriteUnconfirmedException(unconfirmed);
            }
        }
        finally { _nonRepeatable.Release(); }
    }

    private static InvalidOperationException Conflict() => new("Someone changed this task. Refresh it and try again.");
    private static string Path(string id) => id.StartsWith("T-", StringComparison.Ordinal) &&
        int.TryParse(id.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
        ? $"api/tasks/{number.ToString(CultureInfo.InvariantCulture)}" : throw new InvalidOperationException("This task number isn’t valid.");
    private string ApiState(string kind, string state) => state switch
    {
        "In progress" => "InProgress", "Open" or "Waiting" or "Done" or "Cancelled" => state,
        _ when HasNewStates && TaskBoardWords.OffersState(kind, state, extended: true) && TaskBoardWords.NewStates.Contains(state) => state,
        _ => throw new InvalidOperationException("Choose a task status."),
    };
    private static string State(string state) => state == "InProgress" ? "In progress" : state;
    private static DateTimeOffset Utc(DateTime time) => new(time.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : time.ToUniversalTime());
    private static DateTime? DueMoment(DateOnly? day, TimeOnly? time) => day?.ToDateTime(time ?? new TimeOnly(18, 0), DateTimeKind.Local).ToUniversalTime();
    private static object Payload(TaskDraft draft)
    {
        if (draft.Validate() is { } error) throw new InvalidOperationException(error);
        if ((draft.Total is not null || draft.Lines?.Any(line => line.Price is not null) == true)
            && CurrencyAmount.Code(draft.CurrencyCode) != CurrencyAmount.LegacyCode)
            throw new InvalidOperationException("Saving this currency isn’t supported yet. Your task hasn’t been saved.");
        var customer = draft.Customer;
        return new
        {
            draft.Kind, Title = draft.Title.Trim(), draft.Summary, draft.Address, draft.Lines, draft.Total, draft.Urgent,
            DueAt = DueMoment(draft.DueDate, draft.DueTime), DueHasTime = draft.DueDate is not null && draft.DueTime is not null, draft.AssigneeId,
            Customer = customer is null ? null : new CustomerDto(customer.Name, customer.Channel, customer.Contact,
                customer.Conversation?.ConnectionId, customer.Conversation?.Sender)
        };
    }

    // Teammates by their first and last names (designer, 13 December 2026: "we ought to see the first and last name
    // instead of the email"). A task keeps the name a person had when they acted, which is their email for anyone who
    // hadn't set a name yet; the team list has their name today. Read alongside the tasks, kept for the session and
    // workspace; without access to the team, the task's own words stay.
    private (MobileApiSessionData Session, string Workspace, IReadOnlyDictionary<string, string> Names)? _people;
    private async Task PeopleAsync(MobileApiSessionData session, string workspace, CancellationToken token)
    {
        if (_people is { } kept && ReferenceEquals(kept.Session, session) && kept.Workspace == workspace) return;
        try
        {
            var team = await ReadWithDeadlineAsync(readToken => RequestAsync<TeamListDto>(session, HttpMethod.Get, "api/team", null, readToken), token);
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in team.Members ?? [])
            {
                if (member.FullName?.Trim() is not { Length: > 0 } full || full.Contains('@')) continue;
                if (member.UserId is { Length: > 0 } user) names[user] = full;
                if (member.Email is { Length: > 0 } email) names[email.Trim()] = full;
            }
            if (ReferenceEquals(api.Current, session)) _people = (session, workspace, names);
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or JsonException or UnauthorizedAccessException) { }
    }
    private string? Person(string? shown, string? id = null)
    {
        if (string.IsNullOrWhiteSpace(shown) || _people is not { } people || !ReferenceEquals(people.Session, api.Current)) return shown?.Trim();
        if (id is { Length: > 0 } && people.Names.TryGetValue(id, out var byId)) return byId;
        return shown.Contains('@') && people.Names.TryGetValue(shown.Trim(), out var byEmail) ? byEmail : shown.Trim();
    }

    private TaskBoardItem Map(TaskDto task)
    {
        var id = $"T-{task.Number.ToString(CultureInfo.InvariantCulture)}";
        var due = task.DueAt is { } at ? Utc(at).LocalDateTime : (DateTime?)null;
        var customer = task.Customer is { } person ? new TaskCustomerRef(CustomerName.Shown(person.Name, person.Sender ?? person.Contact, person.Channel), person.Channel ?? "", person.Contact,
            person.ConnectionId is { } connection && connection != Guid.Empty && !string.IsNullOrWhiteSpace(person.Sender)
                ? new InboxConversationKey(connection, person.Sender) : null) : null;
        var stage = task.Stage is { Length: > 0 } code && (TaskBoardWords.States.Contains(State(code)) || TaskBoardWords.NewStates.Contains(code))
            ? code : task.State;
        var validUntil = task.ValidUntil is { } valid ? Utc(valid) : (DateTimeOffset?)null;
        var work = new InboxCustomerTask(id, task.Title, task.Summary, State(stage), Person(task.Assignee?.Name, task.Assignee?.Id))
        {
            Kind = task.Kind, Address = task.Address, Lines = task.Lines ?? [], Total = task.Total,
            CurrencyCode = task.Total is not null || task.Lines?.Any(line => line.Price is not null) == true ? CurrencyAmount.LegacyCode : null,
            AssigneeId = task.Assignee?.Id, RaisedAt = Utc(task.RaisedAt), Urgent = task.Urgent,
            RaisedBy = string.IsNullOrWhiteSpace(task.RaisedBy) ? null :
                new(task.RaisedById ?? "", task.RaisedByAgent ? task.RaisedBy : Person(task.RaisedBy, task.RaisedById)!, task.RaisedByAgent ? InboxAuthorKind.Agent : InboxAuthorKind.Human),
            DueDate = due is { } d ? DateOnly.FromDateTime(d) : null, DueTime = due is { } t && task.DueHasTime ? TimeOnly.FromDateTime(t) : null,
            Updates = (task.History ?? []).Select((entry, index) => new InboxTaskUpdate($"{id}:{entry.At.Ticks}:{index}",
                History(task.Kind, entry), Person(entry.Who) ?? entry.Who, Utc(entry.At), entry.Action == "note")).ToArray(),
            CanManage = CanCreate, Revision = Utc(task.LastActivityAt).UtcTicks.GetHashCode() & int.MaxValue,
            Payment = task.Payment is { } p ? new(p.State, p.Amount, p.PaidAt is { } paidAt ? Utc(paidAt) : null,
                p.Reference, p.TransactionId, p.Problem, CollectedBy: p.CollectedBy, CurrencyCode: p.Currency, OrderId: p.OrderId,
                Rest: p.Rest, RestDueAt: p.RestDueAt is { } restDue ? Utc(restDue) : null, RestRequestedAt: p.RestRequestedAt is { } asked ? Utc(asked) : null,
                CollectRemindedAt: p.CollectRemindedAt is { } reminded ? Utc(reminded) : null) : null,
            ValidUntilAt = validUntil,
            ValidUntil = validUntil is { } atExpiry ? DateOnly.FromDateTime(atExpiry.LocalDateTime) : null,
        };
        return new(work, customer);
    }

    private string History(string kind, TaskEventDto entry) => entry.Action switch
    {
        "added" => "Added this task.", "raised" => "Raised this task from the conversation.", "edited" => "Edited the details.",
        "booked" => "Added it to Google Calendar and confirmed it.",
        "state" => TaskBoardWords.HistoryMoved(kind, State(entry.Value ?? "")),
        "assigned" => entry.Value is { Length: > 0 } name ? $"Assigned the task to {Person(name)}." : "Assigned the task.",
        "unassigned" => "Unassigned the task.", "due" => entry.Value == "cleared" ? "Cleared the due date." : "Changed the due date.",
        "urgent" => entry.Value == "off" ? "Removed the urgent flag." : "Marked the task urgent.",
        "payment" => entry.Value switch
        {
            InboxTaskPayment.PayOnDelivery => "Set it to pay on delivery.",
            InboxTaskPayment.Collected => "Marked it paid on delivery.",
            "RestRequested" => "Asked the customer for the rest.",
            "RestPaid" => "The rest was paid.",
            "CollectReminder" => "Reminded the team the appointment had passed unpaid.",
            "cleared" => "Removed pay on delivery.",
            _ => "Updated the payment.",
        },
        "valid" => entry.Value == "cleared" ? "Removed the quote's expiry date." : "Changed the quote's expiry date.",
        "note" => entry.Note ?? "", _ => "Updated the task.",
    };

    private sealed record TeamDto(List<InboxTaskPerson>? People);
    private sealed record TeamListDto(List<TeamMemberDto>? Members);
    private sealed record TeamMemberDto(string? UserId, string? FullName, string? Email);
    private sealed record TaskSetupDto(bool? ChatPayments);
    private sealed record ConversationDto(Guid ConnectionId, string Sender, string Name, string? Channel);
    private sealed record CustomerDto(string Name, string? Channel, string? Contact, Guid? ConnectionId, string? Sender);
    private sealed record TaskEventDto(DateTime At, string Action, string Who, string? Value, string? Note);
    private sealed record PaymentDto(string State, decimal Amount, string? Currency, DateTime? PaidAt, string? Reference,
        string? TransactionId, Guid? OrderId, string? Problem, string? CollectedBy, decimal? Rest = null, DateTime? RestDueAt = null, DateTime? RestRequestedAt = null, DateTime? CollectRemindedAt = null);
    private sealed record TaskDto(int Number, string Kind, string Title, string? Summary, CustomerDto? Customer, string? Address,
        string? RaisedBy, string? RaisedById, bool RaisedByAgent, DateTime RaisedAt, InboxTaskPerson? Assignee, string State,
        bool Urgent, DateTime? DueAt, bool DueHasTime, List<InboxTaskLine>? Lines, decimal? Total, List<TaskEventDto>? History, DateTime LastActivityAt,
        string? Stage, PaymentDto? Payment, DateTime? ValidUntil);
}
