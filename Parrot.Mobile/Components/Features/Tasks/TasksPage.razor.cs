using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Services;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;

namespace Parrot.Mobile.Components.Features.Tasks;

/// <summary>The phone's Tasks list (designer, 19 November 2026): the web's views, order, search, filters and quick
/// changes. Nothing on screen changes until the change is saved, and a failure says so with Try again, as on the web.</summary>
public partial class TasksPage
{
    [Inject] private ITaskBoard Board { get; set; } = default!;
    [Inject] private IInboxTaskWork TaskWork { get; set; } = default!;
    [Inject] private IInboxCustomerTasks CustomerTasks { get; set; } = default!;
    [Inject] private IMobileShellData ShellData { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private enum TaskView { Open, Mine, Unassigned, Waiting, Closed }

    private readonly CancellationTokenSource _life = new();
    private IReadOnlyList<TaskBoardItem>? _tasks;
    private IReadOnlyList<InboxTaskQuestion> _questions = [];
    private IReadOnlyList<InboxTaskPerson> _team = [];
    private string _workspace = "", _viewer = "", _search = "";
    private string? _error, _kind, _person, _held;
    private bool _disposed, _filtersOpen, _creating;
    private TaskView _view = TaskView.Open;
    private TaskBoardItem? _assigning;
    private readonly HashSet<string> _saving = [];

    // ── The list ────────────────────────────────────────────────────────────────────────────────────────────
    /// <summary>Two people or more: a team, so tasks can be given to someone.</summary>
    private bool HasTeam => _team.Count > 1;
    // These filters apply to the task list, regardless of when the teammate picker is ready.
    private static IReadOnlyList<TaskView> Views { get; } =
        [TaskView.Open, TaskView.Mine, TaskView.Unassigned, TaskView.Waiting, TaskView.Closed];
    private static string ViewLabel(TaskView view) => view switch
    {
        TaskView.Mine => "Mine", TaskView.Open => "All", TaskView.Unassigned => "Unassigned", TaskView.Waiting => "Waiting", _ => "Closed"
    };
    private bool QuestionForMe(InboxCustomerTask task) => _questions.Any(q => q.TaskId == task.Id && q.Waits(_viewer));
    // On a row: a teammate asked you something on it, or your question has its answer back (the web's words).
    private string? QuestionNote(InboxCustomerTask task) => _questions.Where(q => q.TaskId == task.Id && q.Waits(_viewer))
        .Select(q => q.Answer is null ? "Question for you" : "Answer is back").OrderBy(note => note).FirstOrDefault();
    private IEnumerable<TaskBoardItem> InView(TaskView view) => (_tasks ?? []).Where(item => view switch
    {
        TaskView.Mine => !TaskBoardWords.IsClosed(item.Task.Status) && item.Task.AssigneeId == _viewer || QuestionForMe(item.Task),
        TaskView.Open => !TaskBoardWords.IsClosed(item.Task.Status),
        TaskView.Unassigned => !TaskBoardWords.IsClosed(item.Task.Status) && item.Task.AssigneeId is null,
        TaskView.Waiting => item.Task.Status == "Waiting",
        _ => TaskBoardWords.IsClosed(item.Task.Status),
    });
    private bool PersonFilterShown => HasTeam && _view is not (TaskView.Mine or TaskView.Unassigned);
    private int FilterCount => (_kind is null ? 0 : 1) + (_person is not null && PersonFilterShown ? 1 : 0);
    private bool Filtering => _search.Trim().Length > 0 || FilterCount > 0;

    // Late first (designer, 13 December 2026: two paid orders 10 and 3 days late sat at the bottom, under new tasks),
    // then what needs acting on, then urgent, then what's due soonest, then the oldest: first come, first served, so a
    // task nobody has touched rises rather than sinks. Closed shows the latest first.
    private IEnumerable<TaskBoardItem> Shown
    {
        get
        {
            var query = _search.Trim();
            var tasks = InView(_view).Where(item => (_kind is null || item.Task.Kind == _kind)
                && (_person is null || !PersonFilterShown || item.Task.AssigneeId == _person)
                && (query.Length == 0 || $"{item.Task.Title} {item.Customer?.Name} {Digits(item.Customer?.Name)} {item.Task.AssignedTo} {item.Task.Id} {item.Task.Description}".Contains(query, StringComparison.CurrentCultureIgnoreCase)));
            return _view == TaskView.Closed
                ? tasks.OrderByDescending(item => LastActivity(item.Task))
                : tasks.OrderBy(item => Late(item.Task) ? 0 : 1).ThenBy(item => TaskBoardWords.NeedsAction(item.Task.Status) ? 0 : 1).ThenBy(item => item.Task.Urgent ? 0 : 1)
                    .ThenBy(item => item.Task.DueDate?.ToDateTime(item.Task.DueTime ?? new TimeOnly(23, 59)) ?? DateTime.MaxValue)
                    .ThenBy(item => item.Task.RaisedAt ?? DateTimeOffset.MaxValue);
        }
    }
    private static bool Late(InboxCustomerTask task) => TaskBoardWords.Due(task.DueDate, task.DueTime, DateTime.Now).Tone == StatusTone.Danger;
    // "+234 915 846 4937" is found by "2349158" too.
    private static string Digits(string? name) => CustomerName.IsNumber(name) ? new string(name!.Where(char.IsDigit).ToArray()) : "";
    private static DateTimeOffset LastActivity(InboxCustomerTask task) =>
        task.Updates.Select(update => update.At).DefaultIfEmpty(task.RaisedAt ?? DateTimeOffset.MinValue).Max();

    /// <summary>No tasks at all yet: the card says so and holds New task; no search, filters, tabs or round + (designer, 16 December 2026).</summary>
    private bool NoTasksYet => _tasks is { Count: 0 } && !Filtering;
    private TaskView EmptyView => NoTasksYet ? TaskView.Open : _view;
    private string EmptyTitle => Filtering ? "No tasks match" : EmptyView switch
    {
        TaskView.Mine => "Nothing on your list", TaskView.Open => "Nothing to do right now", TaskView.Unassigned => "Everything has someone on it",
        TaskView.Waiting => "Not waiting on anyone", _ => "Nothing closed yet"
    };
    private string EmptyText => Filtering ? "Try other words, or clear the filters." : EmptyView switch
    {
        TaskView.Mine => "Tasks given to you, and questions your team asked you, show here.",
        TaskView.Open => "When an agent needs you to act on a conversation, or someone adds a task, it shows here.",
        TaskView.Unassigned => "New tasks nobody has taken on show here.",
        TaskView.Waiting => "Tasks waiting for a customer or the next step, such as a sent quote, show here.",
        _ => "Done and cancelled tasks are kept here."
    };
    private void Show(TaskView view) { _view = view; _held = null; }
    private void ClearFilters() { _search = ""; _kind = null; _person = null; }

    protected override async Task OnInitializedAsync()
    {
        var context = await ShellData.ReadWorkspaceIdentityAsync(_life.Token); _workspace = context.WorkspaceId; _viewer = context.UserId;
        Board.Changed += Changed; TaskWork.Changed += Changed; Host.ScreenActionRequested += AddRequested; Host.BackRequested += BackRequested;
        await Task.WhenAll(ReadAsync(), LoadTeamAsync());
    }
    private void Changed(string workspace) { if (!_disposed && workspace == _workspace) _ = InvokeAsync(async () => { await ReadAsync(); StateHasChanged(); }); }

    // A list that can't be read says so, with Try again; one that can't be refreshed keeps what's showing.
    private async Task ReadAsync()
    {
        if (!Board.Available) return;
        if (_tasks is null) _error = null;
        try
        {
            var tasks = await Board.ListAsync(_workspace, _life.Token);
            var work = TaskWork.Available ? await TaskWork.ReadWorkAsync(_workspace, _life.Token) : InboxWorkSnapshot.Empty;
            if (_disposed) return;
            _tasks = tasks; _questions = work.Questions; _error = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        { if (!_disposed) _error = _tasks is null ? "Your tasks couldn't be loaded. Check your connection and try again." : "The list couldn't be refreshed. Check your connection and try again."; }
        if (!_disposed) StateHasChanged();
    }
    // Without the team, assigning stays hidden; the tasks still show.
    private async Task LoadTeamAsync()
    {
        try
        {
            var team = await CustomerTasks.TeamAsync(_workspace, _life.Token);
            if (_disposed) return;
            _team = team;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException) { if (!_disposed) _team = []; }
    }

    private void OpenTask(TaskBoardItem item) { _held = null; _statusFor = null; Nav.NavigateTo(MobileRoutes.TaskPage(item.Task.Id)); }

    // ── The status on each row (designer, 13 December 2026) ────────────────────────────────────────────────
    // A tap on a row's status opens its statuses under it; a pick saves at once, with Undo (as the long-press).
    private string? _statusFor;
    private TaskBoardItem? StatusTask => _statusFor is { } id ? _tasks?.FirstOrDefault(item => item.Task.Id == id) : null;
    private static string StatusAnchor(string id) => "mobile-task-status-" + string.Concat(id.Where(char.IsLetterOrDigit));
    private void OpenStatus(TaskBoardItem item) { _held = null; _statusFor = item.Task.Id; }
    private Task PickStatusAsync(string state) { var item = StatusTask; _statusFor = null; return item is null ? Task.CompletedTask : SetStateAsync(item, state); }

    // ── Long-press: the web's Status and Assignee columns ───────────────────────────────────────────────────
    private ElementReference _section;
    private IJSObjectReference? _module, _binding;
    private DotNetObjectReference<TasksPage>? _self;
    private TaskBoardItem? HeldTask => _held is { } id ? _tasks?.FirstOrDefault(item => item.Task.Id == id) : null;
    private static string AnchorFor(string id) => "mobile-task-" + string.Concat(id.Where(char.IsLetterOrDigit));
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        Host.SetActionInCard(MobileRoutes.Tasks, NoTasksYet && Board.CanCreate);
        if (!firstRender) return;
        try
        {
            _module = await JS.InvokeAsync<IJSObjectReference>("import", _life.Token, "./_content/Parrot.SharedComponents/js/mobile-inbox.js");
            _self = DotNetObjectReference.Create(this);
            _binding = await _module.InvokeAsync<IJSObjectReference>("bindQueue", _life.Token, _section, _self, nameof(TaskHeld));
        }
        catch (Exception error) when (error is JSException or OperationCanceledException or JSDisconnectedException or ObjectDisposedException) { }
    }
    [JSInvokable]
    public Task TaskHeld(string id) => InvokeAsync(() => { _statusFor = null; _held = _tasks?.Any(item => item.Task.Id == id) == true ? id : null; StateHasChanged(); });

    private async Task<bool> SaveAsync(string key, Func<Task> change, string failed, Func<Task> retry)
    {
        if (!_saving.Add(key)) return false;
        try { await change(); return true; }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        {
            if (!_disposed && error is InvalidOperationException && error.Message.StartsWith("Someone changed", StringComparison.Ordinal))
            { Toasts.ShowError(error.Message); await ReadAsync(); }
            else if (!_disposed) Toasts.Show(new ToastMessage(failed, "Check your connection and try again.", ToastStatus.Error, "Try again", () => _ = InvokeAsync(retry)));
            return false;
        }
        finally { _saving.Remove(key); }
    }

    private Task SetStateFromMenuAsync(string state) { var item = HeldTask; _held = null; return item is null ? Task.CompletedTask : SetStateAsync(item, state); }
    // A task that moves to another view says where it went, with Undo (as the web).
    private async Task SetStateAsync(TaskBoardItem item, string state)
    {
        var before = item.Task.Status;
        if (before == state) return;
        if (!await SaveAsync("state-" + item.Task.Id, () => Board.ChangeAsync(_workspace, item.Task.Id, TaskChange.From(item.Task) with { Status = state }, _life.Token),
                TaskBoardWords.StateFailed(item.Task.Kind, state, TaskBoardWords.IsClosed(before)), () => SetStateAsync(item, state))) return;
        var moved = TaskBoardWords.StateToast(item.Task.Kind, state, TaskBoardWords.IsClosed(before))
            ?? $"Moved to {TaskBoardWords.State(item.Task.Kind, state)}.";
        // Delivered and paying on delivery (designer, 2 December 2026): the toast asks, as the task page's sheet does.
        // Not answering leaves it owed, said on the task.
        if (state == "Done" && item.Task.Payment is { State: InboxTaskPayment.PayOnDelivery } owed)
        {
            var who = item.Customer?.Name is { } name ? TaskBoardWords.First(name) : "they";
            Toasts.Show(new ToastMessage($"{moved} Did {who} pay?", ActionLabel: "Yes, paid", OnAction: () => _ = InvokeAsync(() => CollectedAsync(item.Task.Id, owed))));
            return;
        }
        Toasts.Show(new ToastMessage(moved, ActionLabel: "Undo", OnAction: () => _ = InvokeAsync(() => UndoStateAsync(item.Task.Id, before))));
    }
    private async Task CollectedAsync(string id, InboxTaskPayment owed)
    {
        if (await SaveAsync("pay-" + id, () => Board.SetPaymentAsync(_workspace, id, owed with { State = InboxTaskPayment.Collected, PaidAt = DateTimeOffset.UtcNow, CollectedBy = "you" }, _life.Token),
                "Couldn't mark it paid.", () => CollectedAsync(id, owed)))
            Toasts.Show("Marked paid on delivery.");
        StateHasChanged();
    }
    private async Task UndoStateAsync(string id, string before)
    {
        if (_tasks?.FirstOrDefault(item => item.Task.Id == id) is not { } now) return;
        await SaveAsync("state-" + id, () => Board.ChangeAsync(_workspace, id, TaskChange.From(now.Task) with { Status = before }, _life.Token), "Couldn't undo that.", () => UndoStateAsync(id, before));
        StateHasChanged();
    }

    private Task TakeFromMenuAsync()
    {
        var item = HeldTask; _held = null;
        return item is null ? Task.CompletedTask : AssignAsync(item, _team.FirstOrDefault(person => person.Id == _viewer) ?? new(_viewer, "You"));
    }
    private void OpenAssign() { _assigning = HeldTask; _held = null; }
    // A pick saves at once, with Undo (as the web's column). A note or a question for the teammate is Pass on, in the task.
    private async Task AssignAsync(TaskBoardItem item, InboxTaskPerson? person)
    {
        _assigning = null;
        var before = item.Task.AssigneeId;
        if (before == person?.Id) return;
        if (!await SaveAsync("assign-" + item.Task.Id, () => Board.ChangeAsync(_workspace, item.Task.Id, TaskChange.From(item.Task) with { AssigneeId = person?.Id }, _life.Token),
                person is null ? "Couldn't unassign it." : person.Id == _viewer ? "Couldn't give it to you." : $"Couldn't give it to {person.Name}.",
                () => AssignAsync(item, person))) return;
        var said = person is null ? "Unassigned." : person.Id == _viewer ? "Assigned to you." : $"Assigned to {TaskBoardWords.First(person.Name)}.";
        Toasts.Show(new ToastMessage(said, ActionLabel: "Undo", OnAction: () => _ = InvokeAsync(() => UndoAssignAsync(item.Task.Id, before, person?.Id))));
    }
    // Undo only puts it back if nobody has moved it since.
    private async Task UndoAssignAsync(string id, string? before, string? expected)
    {
        if (_tasks?.FirstOrDefault(item => item.Task.Id == id) is not { } now) return;
        if (now.Task.AssigneeId != expected) { Toasts.ShowError("This task has changed. Open it to review the assignee."); return; }
        if (await SaveAsync("assign-" + id, () => Board.ChangeAsync(_workspace, id, TaskChange.From(now.Task) with { AssigneeId = before }, _life.Token), "Couldn't undo that.", () => UndoAssignAsync(id, before, expected)))
            Toasts.Show("Assignment undone.");
        StateHasChanged();
    }

    // ── Adding a task: the round + above the tab bar ────────────────────────────────────────────────────────
    private async Task CreatedAsync(TaskBoardItem task)
    {
        _creating = false;
        await ReadAsync();
        // The new task opens, so you can see it was added and carry on from there.
        Nav.NavigateTo(MobileRoutes.TaskPage(task.Task.Id));
    }
    private bool AddRequested()
    {
        if (!Board.CanCreate) return false;
        _ = InvokeAsync(() => { _filtersOpen = false; _held = null; _creating = true; StateHasChanged(); });
        return true;
    }
    // Android's back closes what's open before leaving the page. The editor handles its own.
    private bool BackRequested()
    {
        if (_creating) return false;
        if (_held is not null || _statusFor is not null || _filtersOpen || _assigning is not null)
        { _ = InvokeAsync(() => { _held = null; _statusFor = null; _filtersOpen = false; _assigning = null; StateHasChanged(); }); return true; }
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true; Host.SetActionInCard(MobileRoutes.Tasks, false); Board.Changed -= Changed; TaskWork.Changed -= Changed; Host.ScreenActionRequested -= AddRequested; Host.BackRequested -= BackRequested;
        _life.Cancel();
        try { if (_binding is not null) { await _binding.InvokeVoidAsync("dispose"); await _binding.DisposeAsync(); } if (_module is not null) await _module.DisposeAsync(); }
        catch (Exception error) when (error is JSDisconnectedException or JSException or ObjectDisposedException or TaskCanceledException) { }
        _self?.Dispose(); _life.Dispose();
    }
}
