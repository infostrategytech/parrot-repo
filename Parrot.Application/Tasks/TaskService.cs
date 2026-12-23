using Microsoft.AspNetCore.Identity;
using Parrot.Application.Agents;
using Parrot.Application.Audit;
using Parrot.Application.Models;
using Parrot.Application.Teams;
using Parrot.Application.Workspaces;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tasks;

/// <summary>
/// The workspace's tasks: what needs doing for customers, raised by agents or
/// added by the team, and worked by the people whose role covers
/// conversations. Every change is written to the task's history here, by who
/// made it, so the trail is the server's account rather than a screen's.
/// </summary>
public sealed class TaskService(
    IWorkTaskRepository tasks,
    ITaskQuestionRepository questions,
    IWorkspaceRepository workspaces,
    ITeamRepository team,
    IWorkspaceAccessService access,
    IWorkspaceConnectionDirectory connections,
    UserManager<ApplicationUser> users,
    TimeProvider clock,
    ITaskAgentDirectory? agents = null,
    IAuditTrail? audit = null)
{
    /// <summary>How many closed tasks the list carries: the latest, for the Closed view.</summary>
    public const int ClosedShown = 200;

    /// <summary>Who raised a task, when the agent that raised it didn't give its name.</summary>
    public const string AgentFallbackName = "AI agent";

    public const int MaxTitle = 200;
    public const int MaxSummary = 2000;
    public const int MaxAddress = 160;
    public const int MaxCustomerName = 120;
    public const int MaxContact = 64;
    public const int MaxLines = 50;
    public const int MaxLineName = 120;
    public const int MaxLineNote = 300;
    public const int MaxQuantity = 9999;
    public const int MaxNote = 1000;
    public const decimal MaxAmount = 1_000_000_000_000m;

    /// <summary>
    /// Working tasks (adding, changing, being given one) is for whoever works
    /// conversations. The Analyst's task reports open the list to read only.
    /// </summary>
    public static bool CanWork(WorkspaceAccess access) =>
        access.Can(WorkspacePermissions.ConversationsView) || access.Can(WorkspacePermissions.ConversationsTakeOver);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<List<TaskResponse>> ListAsync(string workspaceId, IReadOnlySet<Guid>? reach, CancellationToken ct)
    {
        List<WorkTask> found = await tasks.ListAsync(workspaceId, reach, ClosedShown, ct);
        return [.. found.Select(ToResponse)];
    }

    /// <summary>
    /// The tasks of the customer in a conversation, as the agent answering them may know them. Scoped by the workspace,
    /// so another business's conversation finds nothing.
    /// </summary>
    /// <param name="orderId">
    /// A checkout's order id (a UUID) or its prt_ reference: only the task that checkout's payment raised, however long
    /// ago it closed. Still only this customer's: another customer's order finds nothing.
    /// </param>
    public async Task<CustomerTasksView> ForCustomerAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct, string? orderId = null)
    {
        string who = sender?.Trim() ?? "";
        if (who.Length is 0 or > 256) throw new ValidationException("Say which customer: the sender id in this conversation.");
        if (Trimmed(orderId) is not { } order)
            return CustomerTasks.View(await tasks.ListForCustomerAsync(workspaceId, connectionId, who, Now - CustomerTasks.ClosedFor, CustomerTasks.Limit, ct), Now);

        Guid? id = Guid.TryParse(order, out Guid parsed) ? parsed : null;
        if (id is null && !order.StartsWith("prt_", StringComparison.Ordinal))
            throw new ValidationException("That isn't an order id: pass the order_id create_cart returned, or its prt_ reference.");

        // Every task of theirs, closed or not: an order asked about by id may be months old.
        List<WorkTask> theirs = await tasks.ListForCustomerAsync(workspaceId, connectionId, who, DateTime.MinValue, CustomerTasks.ByOrderSearched, ct);
        List<WorkTask> found = [.. theirs.Where(t => t.Payment is { } p && (id is { } g ? p.OrderId == g : p.Reference == order))];
        return found.Count > 0 ? CustomerTasks.View(found, Now) : CustomerTasks.NoTaskForOrder(Now);
    }

    /// <summary>
    /// The checkout changed a deposit's payment: the rest was asked for, or paid. The task the deposit raised (found by
    /// its order) gets <paramref name="change"/> and a history entry with <paramref name="what"/>. False when there's no such task.
    /// </summary>
    public async Task<bool> ChangeDepositAsync(string workspaceId, Guid connectionId, string sender, Guid depositOrderId, string what,
        Func<WorkTaskPayment, WorkTaskPayment> change, CancellationToken ct)
    {
        List<WorkTask> theirs = await tasks.ListForCustomerAsync(workspaceId, connectionId, sender, DateTime.MinValue, CustomerTasks.ByOrderSearched, ct);
        if (theirs.FirstOrDefault(t => t.Payment?.OrderId == depositOrderId) is not { } found)
        {
            return false;
        }

        WorkTask? changed = await tasks.ChangeAsync(workspaceId, found.Number, task =>
        {
            if (task.Payment is not { } payment) return null;
            task.Payment = change(payment);
            task.LastActivityAt = Now;
            return new WorkTaskEvent { Action = WorkTaskActions.Payment, Who = "Checkout", At = Now, Value = what };
        }, ct);
        return changed is not null;
    }

    /// <summary>How long after a pay-on-the-day booking's time the team is reminded to mark it paid: the appointment's had time to end.</summary>
    public static readonly TimeSpan CollectReminderAfter = TimeSpan.FromHours(2);

    /// <summary>
    /// Bookings paid on the day whose appointment has passed and that nobody has marked paid: each gets a reminder, once.
    /// The task's payment says so (the screens read "Payment not collected") and its history records it. The wallet
    /// isn't touched; marking it Collected answers it.
    /// </summary>
    public async Task<int> RemindUncollectedAsync(CancellationToken ct)
    {
        int reminded = 0;
        foreach ((string workspaceId, int number) in await tasks.ListUncollectedAsync(Now - CollectReminderAfter, 100, ct))
        {
            WorkTask? changed = await tasks.ChangeAsync(workspaceId, number, task =>
            {
                if (task.Payment is not { State: WorkTaskPaymentState.PayOnDelivery, CollectRemindedAt: null } payment) return null;
                task.Payment = payment with { CollectRemindedAt = Now };
                task.LastActivityAt = Now;
                reminded++;
                return new WorkTaskEvent { Action = WorkTaskActions.Payment, Who = "Reminder", At = Now, Value = WorkTaskActions.CollectReminder };
            }, ct);
        }

        return reminded;
    }

    /// <summary>One task, if the person's channels reach it; null otherwise, as for one that doesn't exist.</summary>
    public async Task<TaskResponse?> FindAsync(string workspaceId, IReadOnlySet<Guid>? reach, int number, CancellationToken ct) =>
        await tasks.FindAsync(workspaceId, number, ct) is { } task && Reaches(task, reach) ? ToResponse(task) : null;

    /// <summary>The owner, then the team members whose access to this workspace lets them work tasks.</summary>
    public async Task<TaskTeamResponse> TeamAsync(string workspaceId, string userId, CancellationToken ct)
    {
        List<TaskPersonResponse> people = await PeopleAsync(workspaceId);
        TaskPersonResponse me = people.FirstOrDefault(p => p.Id == userId) ?? await PersonAsync(userId);
        return new TaskTeamResponse(me, people);
    }

    public async Task<TaskResponse> CreateAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, SaveTaskRequest request, CancellationToken ct)
    {
        TaskPersonResponse me = await PersonAsync(userId);
        WorkTask task = new()
        {
            WorkspaceId = workspaceId,
            Title = "",
            RaisedBy = me.Name,
            RaisedById = me.Id,
            RaisedAt = Now,
            LastActivityAt = Now,
        };
        await ApplyEnteredAsync(task, request, workspaceId, reach);
        MoveTo(task, WorkTaskStages.Default(task.Kind, WorkTaskState.Open));

        if (request.DueAt is { } due) (task.DueAt, task.DueHasTime) = (Utc(due), request.DueHasTime);
        task.Urgent = request.Urgent;
        if (!string.IsNullOrWhiteSpace(request.AssigneeId))
        {
            TaskPersonResponse assignee = await AssigneeAsync(workspaceId, request.AssigneeId);
            (task.AssigneeId, task.AssigneeName) = (assignee.Id, assignee.Name);
        }

        WorkTaskEvent added = Event(WorkTaskActions.Added, me);
        task.History.Add(added);
        await tasks.AddAsync(task, ct);
        await LogAsync(task, added, before: null, byAgent: false, ct);
        return ToResponse(task);
    }

    /// <summary>
    /// A task an agent raised from a conversation in the workspace. <paramref name="payment"/> is the wallet's record
    /// when a payment raised it; the agent's own requests never carry one.
    /// </summary>
    public async Task<TaskResponse> RaiseAsync(string workspaceId, RaiseTaskRequest request, CancellationToken ct, WorkTaskPayment? payment = null)
    {
        // Agents live in Omni, so the agent is taken as named; the service token already names the workspace,
        // and the conversation is checked to be the workspace's below.
        (string? agentId, string agentName) = await AgentAsync(workspaceId, request.AgentId, request.AgentName, request.ConnectionId, ct);

        TaskCustomerDto customer = new(
            string.IsNullOrWhiteSpace(request.CustomerName) ? request.Sender : request.CustomerName,
            null,
            request.CustomerContact,
            request.ConnectionId,
            request.Sender);

        WorkTask task = new()
        {
            WorkspaceId = workspaceId,
            Title = "",
            RaisedBy = agentName,
            RaisedById = agentId,
            RaisedByAgent = true,
            RaisedAt = Now,
            RaisedInMessageId = Trimmed(request.RaisedInMessageId),
            LastActivityAt = Now,
            Urgent = request.Urgent,
        };
        SaveTaskRequest entered = new(request.Kind, request.Title, request.Summary, customer, request.Address, request.Lines, request.Total);
        await ApplyEnteredAsync(task, entered, workspaceId, reach: null);
        if (request.DueAt is { } due) (task.DueAt, task.DueHasTime) = (Utc(due), request.DueHasTime);
        task.Payment = payment;

        // Where the agent says it starts, if that's one of the type's and still open: an agent never raises one closed.
        // Anything else starts at the first, so a task is raised whatever the agent sent.
        MoveTo(task, WorkTaskStages.Find(task.Kind, request.Stage) is { State: not (WorkTaskState.Done or WorkTaskState.Cancelled) } start
            ? start
            : WorkTaskStages.Default(task.Kind, WorkTaskState.Open));

        WorkTaskEvent raised = new()
        {
            Action = WorkTaskActions.Raised,
            Who = agentName,
            WhoId = agentId,
            At = Now,
            Value = task.CustomerName,
        };
        task.History.Add(raised);
        // A booking the agent put in the business's calendar starts Confirmed, and says so (designer, 2 December 2026).
        if (task.Kind == WorkTaskKind.Booking && task.Stage == WorkTaskStages.Confirmed)
            task.History.Add(new WorkTaskEvent { Action = WorkTaskActions.Booked, Who = agentName, WhoId = agentId, At = Now, Value = WorkTaskStages.Confirmed });

        await tasks.AddAsync(task, ct);
        await LogAsync(task, raised, before: null, byAgent: true, ct);
        return ToResponse(task);
    }

    // The agent as named. Not named (a payment's task carries only the id the agent gave its cart; an agent may send
    // neither): the AI service names it by id, or else the one agent answering on the conversation's connection.
    // An id that names no agent stays as it is: nothing is ever put down to some other agent instead.
    private async Task<(string? Id, string Name)> AgentAsync(string workspaceId, string? givenId, string? givenName, Guid connectionId, CancellationToken ct)
    {
        string? agentName = Trimmed(givenName) is { } name ? name[..Math.Min(name.Length, 256)] : null;
        string? agentId = Trimmed(givenId) is { } id ? id[..Math.Min(id.Length, 64)] : null;
        if (agentName is null && agents is not null
            && await agents.FindAsync(workspaceId, agentId, connectionId, ct) is { } found
            && Trimmed(found.Name) is { } foundName)
        {
            agentId ??= Trimmed(found.Id) is { } foundId ? foundId[..Math.Min(foundId.Length, 64)] : null;
            agentName = foundName[..Math.Min(foundName.Length, 256)];
        }

        return (agentId, agentName ?? AgentFallbackName);
    }

    /// <summary>
    /// A note an agent leaves on a task of the customer it's talking to: what they said that the team should know
    /// ("Call after 3pm", "Says they paid the rider", "Asked about the late order"). A task of anyone else's is not found.
    /// </summary>
    public async Task<TaskResponse> AgentNoteAsync(string workspaceId, Guid connectionId, string sender, int number, string text,
        string? agentId, string? agentName, CancellationToken ct)
    {
        string note = text?.Trim() ?? "";
        if (note.Length == 0) throw new ValidationException("Write the note first.");
        if (note.Length > MaxNote) throw new ValidationException($"A note can be up to {MaxNote} characters.");
        string who = sender?.Trim() ?? "";
        (string? id, string name) = await AgentAsync(workspaceId, agentId, agentName, connectionId, ct);

        WorkTaskEvent? made = null;
        WorkTask? task = await tasks.ChangeAsync(workspaceId, number, found =>
        {
            if (found.ConnectionId != connectionId || found.CustomerSender != who) throw new NotFoundException("Task not found.");
            WorkTaskEvent entry = new() { Action = WorkTaskActions.Note, Who = name, WhoId = id, At = Now, Note = note };
            found.LastActivityAt = entry.At;
            made = entry;
            return entry;
        }, ct);
        if (task is null) throw new NotFoundException("Task not found.");
        await LogAsync(task, made, before: null, byAgent: true, ct);
        return ToResponse(task);
    }

    public async Task<TaskResponse> EditAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, int number, SaveTaskRequest request, CancellationToken ct)
    {
        TaskPersonResponse me = await PersonAsync(userId);
        // Checked before the change, as it reads the workspace's connections.
        WorkTask draft = new() { WorkspaceId = workspaceId, Title = "", RaisedBy = "" };
        await ApplyEnteredAsync(draft, request, workspaceId, reach);

        return await ChangeAsync(workspaceId, reach, number, task =>
        {
            // A new type keeps the status if it has one of that name (Confirmed, Cancelled), else takes its first in the same state.
            WorkTaskStage was = WorkTaskStages.Of(task);
            MoveTo(task, WorkTaskStages.Find(draft.Kind, was.Code) ?? WorkTaskStages.Default(draft.Kind, was.State));
            task.Kind = draft.Kind;
            if (draft.Kind != WorkTaskKind.Quote) task.ValidUntil = null;
            task.Title = draft.Title;
            task.Summary = draft.Summary;
            task.Address = draft.Address;
            task.Lines = draft.Lines;
            task.Total = draft.Total;
            task.CustomerName = draft.CustomerName;
            task.CustomerChannel = draft.CustomerChannel;
            task.CustomerContact = draft.CustomerContact;
            task.ConnectionId = draft.ConnectionId;
            task.CustomerSender = draft.CustomerSender;
            return Event(WorkTaskActions.Edited, me);
        }, ct);
    }

    public async Task<TaskResponse> SetStateAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, int number, string state, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(state)) throw new ValidationException("That isn't a status a task can have.");
        TaskPersonResponse me = await PersonAsync(userId);

        TaskResponse changed = await ChangeAsync(workspaceId, reach, number, task =>
        {
            // The type's own status by code first (Confirmed is a status and not a state), then one of the five states.
            WorkTaskStage target = WorkTaskStages.Find(task.Kind, state)
                ?? (Enum.TryParse(state.Trim(), ignoreCase: true, out WorkTaskState parsed) && Enum.IsDefined(parsed)
                    && WorkTaskStages.For(task.Kind).Any(s => s.State == parsed)
                    ? WorkTaskStages.Default(task.Kind, parsed)
                    : throw new ValidationException(string.Equals(state.Trim(), WorkTaskStages.Expired.Code, StringComparison.OrdinalIgnoreCase)
                        ? "Expired comes from the quote's last day: change Valid until instead."
                        : $"A {Words(task.Kind)} can't be {state.Trim()}."));
            if (WorkTaskStages.Of(task).Code == target.Code) return null;
            MoveTo(task, target);
            return Event(WorkTaskActions.State, me, target.Code);
        }, ct);

        // A closed task has nothing left to ask about. Run on every close, so a retry finishes what a failure left.
        if (changed.State is nameof(WorkTaskState.Done) or nameof(WorkTaskState.Cancelled))
            await questions.CloseOpenForTaskAsync(changed.Id, Now, ct);
        return changed;
    }

    public async Task<TaskResponse> SetUrgentAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, int number, bool urgent, CancellationToken ct)
    {
        TaskPersonResponse me = await PersonAsync(userId);
        return await ChangeAsync(workspaceId, reach, number, task =>
        {
            if (task.Urgent == urgent) return null;
            task.Urgent = urgent;
            return Event(WorkTaskActions.Urgent, me, urgent ? "on" : "off");
        }, ct);
    }

    /// <summary>A quote's last day, to the end of the day the team picked; null for no end.</summary>
    public async Task<TaskResponse> SetValidUntilAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, int number, DateTime? validUntil, CancellationToken ct)
    {
        TaskPersonResponse me = await PersonAsync(userId);
        DateTime? until = validUntil is { } at ? Utc(at) : null;
        return await ChangeAsync(workspaceId, reach, number, task =>
        {
            if (task.Kind != WorkTaskKind.Quote) throw new ValidationException("Only a quote has a last day.");
            if (task.ValidUntil == until) return null;
            task.ValidUntil = until;
            return Event(WorkTaskActions.ValidUntil, me, until is { } day ? day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "cleared");
        }, ct);
    }

    /// <summary>
    /// Pay on delivery on an order: PayOnDelivery, Collected once the customer paid the rider, or null to take it
    /// off. Only the team sets it; a payment the wallet recorded can't be changed.
    /// </summary>
    public async Task<TaskResponse> SetPaymentAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, int number, string? state, CancellationToken ct)
    {
        WorkTaskPaymentState? wanted = string.IsNullOrWhiteSpace(state) ? null
            : Enum.TryParse(state.Trim(), ignoreCase: true, out WorkTaskPaymentState parsed) && parsed is WorkTaskPaymentState.PayOnDelivery or WorkTaskPaymentState.Collected
                ? parsed
                : throw new ValidationException("A payment can be set to pay on delivery, or collected.");
        TaskPersonResponse me = await PersonAsync(userId);

        return await ChangeAsync(workspaceId, reach, number, task =>
        {
            if (task.Payment is { FromWallet: true }) throw new ValidationException("This was paid through the wallet, so it can't be changed here.");
            // A booking paid on the day is the same thing in a booking's words (payment rules: pay later).
            if (task.Kind is not (WorkTaskKind.Order or WorkTaskKind.Booking)) throw new ValidationException("Only an order can be paid on delivery, or a booking on the day.");
            if (task.Payment?.State == wanted) return null;

            task.Payment = wanted switch
            {
                null => null,
                WorkTaskPaymentState.PayOnDelivery => new WorkTaskPayment(WorkTaskPaymentState.PayOnDelivery, task.Total ?? 0, "NGN", null, null, null, null),
                _ when task.Payment is null => throw new ValidationException("Set it to pay on delivery first."),
                _ => task.Payment with { State = WorkTaskPaymentState.Collected, Amount = task.Total ?? task.Payment.Amount, PaidAt = Now, CollectedBy = me.Name },
            };
            return Event(WorkTaskActions.Payment, me, wanted?.ToString() ?? "cleared");
        }, ct);
    }

    public async Task<TaskResponse> SetDueAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, int number, DateTime? dueAt, bool hasTime, CancellationToken ct)
    {
        TaskPersonResponse me = await PersonAsync(userId);
        DateTime? due = dueAt is { } at ? Utc(at) : null;
        bool withTime = due is not null && hasTime;
        return await ChangeAsync(workspaceId, reach, number, task =>
        {
            if (task.DueAt == due && task.DueHasTime == withTime) return null;
            (task.DueAt, task.DueHasTime) = (due, withTime);
            return Event(WorkTaskActions.Due, me, due is null ? "cleared" : "set");
        }, ct);
    }

    public async Task<TaskResponse> AssignAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, int number, string? assigneeId, CancellationToken ct)
    {
        TaskPersonResponse me = await PersonAsync(userId);
        TaskPersonResponse? assignee = string.IsNullOrWhiteSpace(assigneeId) ? null : await AssigneeAsync(workspaceId, assigneeId);

        return await ChangeAsync(workspaceId, reach, number, task =>
        {
            if (task.AssigneeId == assignee?.Id) return null;
            (task.AssigneeId, task.AssigneeName) = (assignee?.Id, assignee?.Name);
            return assignee is null
                ? Event(WorkTaskActions.Unassigned, me)
                : Event(WorkTaskActions.Assigned, me, assignee.Name, assignee.Id);
        }, ct);
    }

    public async Task<TaskResponse> PostNoteAsync(string workspaceId, string userId, IReadOnlySet<Guid>? reach, int number, string text, CancellationToken ct)
    {
        string note = text?.Trim() ?? "";
        if (note.Length == 0) throw new ValidationException("Write the note first.");
        if (note.Length > MaxNote) throw new ValidationException($"A note can be up to {MaxNote} characters.");
        TaskPersonResponse me = await PersonAsync(userId);

        return await ChangeAsync(workspaceId, reach, number, _ =>
        {
            WorkTaskEvent entry = Event(WorkTaskActions.Note, me);
            entry.Note = note;
            return entry;
        }, ct);
    }

    // Loads, checks the person's channels reach it, changes and saves. A task
    // out of reach is not found, as one that does not exist.
    private async Task<TaskResponse> ChangeAsync(string workspaceId, IReadOnlySet<Guid>? reach, int number, Func<WorkTask, WorkTaskEvent?> change, CancellationToken ct)
    {
        TaskActivity.Snapshot? before = null;
        WorkTaskEvent? made = null;
        WorkTask? task = await tasks.ChangeAsync(workspaceId, number, found =>
        {
            if (!Reaches(found, reach)) throw new NotFoundException("Task not found.");
            before = TaskActivity.Snap(found);
            WorkTaskEvent? entry = change(found);
            if (entry is not null) found.LastActivityAt = entry.At;
            made = entry;
            return entry;
        }, ct);
        if (task is null) throw new NotFoundException("Task not found.");
        await LogAsync(task, made, before, byAgent: false, ct);
        return ToResponse(task);
    }

    // The history entry just saved, in the business's activity log: as the person who made it, or the agent.
    private async Task LogAsync(WorkTask task, WorkTaskEvent? entry, TaskActivity.Snapshot? before, bool byAgent, CancellationToken ct)
    {
        if (audit is null || entry is null || TaskActivity.Describe(entry, before, task) is not { } logged)
        {
            return;
        }

        string subject = TaskActivity.Subject(task);
        if (byAgent)
        {
            await audit.RecordByAgentAsync(task.WorkspaceId, entry.WhoId, entry.Who, logged.Action, subject, logged.Detail, logged.Changes, ct);
        }
        else
        {
            await audit.RecordInWorkspaceAsync(task.WorkspaceId, entry.WhoId, logged.Action, subject, logged.Detail, logged.Changes, ct);
        }
    }

    /// <summary>Every type and its statuses, in menu order, for the screens and the agent.</summary>
    public static List<TaskKindStagesResponse> Stages() =>
    [
        .. new[] { WorkTaskKind.Order, WorkTaskKind.Quote, WorkTaskKind.Booking, WorkTaskKind.Issue, WorkTaskKind.CallBack, WorkTaskKind.Other }
            .Select(kind => new TaskKindStagesResponse(kind.ToString(), [.. WorkTaskStages.For(kind).Select(s =>
                new TaskStageResponse(s.Code, s.Label, s.State.ToString(), s.Under, s.Meaning, s.ForCustomer, s.HandOver))])),
    ];

    // Sets the status and the state it sits in. Closing stamps when; moving between closed statuses (Cancelled to
    // Failed) keeps the first stamp; opening clears it.
    private void MoveTo(WorkTask task, WorkTaskStage stage)
    {
        bool wasClosed = task.IsClosed;
        task.Stage = stage.Code;
        task.State = stage.State;
        if (!task.IsClosed) task.ClosedAt = null;
        else if (!wasClosed || task.ClosedAt is null) task.ClosedAt = Now;
    }

    private static string Words(WorkTaskKind kind) => kind switch
    {
        WorkTaskKind.Issue => "refund or complaint",
        WorkTaskKind.CallBack => "call back",
        _ => kind.ToString().ToLowerInvariant(),
    };

    private static bool Reaches(WorkTask task, IReadOnlySet<Guid>? reach) =>
        reach is null || task.ConnectionId is not { } connection || reach.Contains(connection);

    // What a person enters, checked and tidied onto the task.
    private async Task ApplyEnteredAsync(WorkTask task, SaveTaskRequest request, string workspaceId, IReadOnlySet<Guid>? reach)
    {
        if (!Enum.TryParse(request.Kind, ignoreCase: true, out WorkTaskKind kind) || !Enum.IsDefined(kind))
            throw new ValidationException("That isn't a type a task can have.");

        string title = request.Title?.Trim() ?? "";
        if (title.Length == 0) throw new ValidationException("Say what needs doing.");
        if (title.Length > MaxTitle) throw new ValidationException($"Keep what needs doing to {MaxTitle} characters; put the rest in the details.");

        string? summary = Trimmed(request.Summary);
        if (summary?.Length > MaxSummary) throw new ValidationException($"The details can be up to {MaxSummary} characters.");

        string? address = Trimmed(request.Address);
        if (address?.Length > MaxAddress) throw new ValidationException($"The address can be up to {MaxAddress} characters.");

        List<WorkTaskLine> lines = Lines(request.Lines);
        decimal? total = lines.Any(l => l.Price is not null) ? lines.Sum(l => (l.Price ?? 0) * l.Quantity) : request.Total;
        if (total is < 0 or > MaxAmount) throw new ValidationException("The total isn't an amount a task can have.");

        task.Kind = kind;
        task.Title = title;
        task.Summary = summary;
        task.Address = address;
        task.Lines = lines;
        task.Total = total;
        (task.CustomerName, task.CustomerChannel, task.CustomerContact, task.ConnectionId, task.CustomerSender) =
            (null, null, null, null, null);

        if (request.Customer is not { } customer) return;

        string name = customer.Name?.Trim() ?? "";
        if (name.Length == 0) throw new ValidationException("Give the customer's name.");
        if (name.Length > MaxCustomerName) throw new ValidationException($"The customer's name can be up to {MaxCustomerName} characters.");
        string? contact = Trimmed(customer.Contact);
        if (contact?.Length > MaxContact) throw new ValidationException($"The customer's number can be up to {MaxContact} characters.");

        task.CustomerName = name;
        task.CustomerContact = contact;
        task.CustomerChannel = "";

        if (customer.ConnectionId is not { } connectionId) return;
        string? sender = Trimmed(customer.Sender);
        if (sender is null || sender.Length > 256) throw new ValidationException("Say which conversation the task is for.");

        // The conversation has to be the workspace's, and on a channel the person reaches.
        IReadOnlyList<(Guid Id, MessagingPlatform Platform)> workspaceConnections = await connections.ListAsync(workspaceId);
        if (!workspaceConnections.Any(c => c.Id == connectionId) || reach is not null && !reach.Contains(connectionId))
            throw new NotFoundException("Conversation not found.");

        task.ConnectionId = connectionId;
        task.CustomerSender = sender;
        task.CustomerChannel = WorkspaceChannels.KeyOf(workspaceConnections.First(c => c.Id == connectionId).Platform);
    }

    private static List<WorkTaskLine> Lines(List<WorkTaskLine>? raw)
    {
        List<WorkTaskLine> lines = [];
        foreach (WorkTaskLine line in raw ?? [])
        {
            string name = line.Name?.Trim() ?? "";
            if (name.Length == 0) continue;
            if (name.Length > MaxLineName) throw new ValidationException($"An item's name can be up to {MaxLineName} characters.");
            if (line.Quantity is < 1 or > MaxQuantity) throw new ValidationException($"A quantity is from 1 to {MaxQuantity}.");
            if (line.Price is < 0 or > MaxAmount) throw new ValidationException("A price can't be below zero.");
            string? note = Trimmed(line.Note);
            if (note?.Length > MaxLineNote) throw new ValidationException($"An item's note can be up to {MaxLineNote} characters.");
            lines.Add(new WorkTaskLine(name, line.Charge ? 1 : line.Quantity, line.Price, note, line.Charge));
        }

        return lines.Count > MaxLines ? throw new ValidationException($"A task can list up to {MaxLines} items.") : lines;
    }

    private async Task<TaskPersonResponse> AssigneeAsync(string workspaceId, string assigneeId) =>
        (await PeopleAsync(workspaceId)).FirstOrDefault(p => p.Id == assigneeId)
        ?? throw new ValidationException("That person can't be given tasks in this workspace.");

    private async Task<List<TaskPersonResponse>> PeopleAsync(string workspaceId) =>
        [.. (await TeammatesAsync(workspaceId)).Select(t => t.Person)];

    /// <summary>The owner, then the team members whose access to this workspace lets them work tasks, each with that access.</summary>
    public async Task<List<TaskTeammate>> TeammatesAsync(string workspaceId)
    {
        Workspace workspace = await workspaces.GetByIdAsync(workspaceId)
            ?? throw new NotFoundException("Workspace not found.");

        List<(string Id, WorkspaceAccess Access)> found = [(workspace.OwnerId, WorkspaceAccess.ForOwner(workspace))];
        foreach (WorkspaceGrant grant in await team.ListTeamGrantsAsync(workspace.OwnerId))
        {
            if (grant.WorkspaceId is not null && grant.WorkspaceId != workspaceId || found.Any(f => f.Id == grant.UserId)) continue;
            // Their access here, as every request reads it: their workspace grant or the all-workspaces one, and its role now.
            if (await access.GetAsync(grant.UserId, workspaceId) is { } granted && CanWork(granted)) found.Add((grant.UserId, granted));
        }

        List<TaskTeammate> teammates = [];
        foreach ((string id, WorkspaceAccess granted) in found)
        {
            // An account deleted since it joined can't be given anything.
            if (await users.FindByIdAsync(id) is { } user) teammates.Add(new TaskTeammate(new TaskPersonResponse(user.Id, NameOf(user)), granted));
        }

        return teammates;
    }

    private async Task<TaskPersonResponse> PersonAsync(string userId) =>
        await users.FindByIdAsync(userId) is { } user
            ? new TaskPersonResponse(user.Id, NameOf(user))
            : throw new UnauthorizedException("Sign in to continue.");

    private static string NameOf(ApplicationUser user)
    {
        string name = $"{user.FirstName} {user.LastName}".Trim();
        return name.Length > 0 ? name : user.Email ?? user.UserName ?? "Someone";
    }

    private WorkTaskEvent Event(string action, TaskPersonResponse who, string? value = null, string? targetId = null) =>
        new() { Action = action, Who = who.Name, WhoId = who.Id, At = Now, Value = value, TargetId = targetId };

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    public static TaskResponse ToResponse(WorkTask t)
    {
        WorkTaskStage stage = WorkTaskStages.Of(t);
        return new(
        t.Id,
        t.Number,
        t.Kind.ToString(),
        t.Title,
        t.Summary,
        t.CustomerName is null ? null : new TaskCustomerDto(t.CustomerName, t.CustomerChannel, t.CustomerContact, t.ConnectionId, t.CustomerSender),
        t.Address,
        t.RaisedBy,
        t.RaisedById,
        t.RaisedByAgent,
        t.RaisedAt,
        t.RaisedInMessageId,
        t.AssigneeId is null ? null : new TaskPersonResponse(t.AssigneeId, t.AssigneeName ?? ""),
        t.State.ToString(),
        t.Urgent,
        t.DueAt,
        t.DueHasTime,
        t.Lines,
        t.Total,
        [.. t.History.OrderByDescending(e => e.At).Select(e => new TaskEventResponse(e.At, e.Action, e.Who, e.WhoId, e.Value, e.TargetId, e.Note))],
        t.LastActivityAt,
        stage.Code,
        stage.Label,
        t.Payment is { } p ? new TaskPaymentResponse(p.State.ToString(), p.Amount, p.Currency, p.PaidAt, p.Reference, p.TransactionId, p.OrderId, p.Problem, p.CollectedBy, p.Rest, p.RestDueAt, p.RestRequestedAt, p.CollectRemindedAt) : null,
        t.ValidUntil);
    }
}
