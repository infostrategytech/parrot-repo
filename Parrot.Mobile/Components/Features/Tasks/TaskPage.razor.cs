using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Services;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;

namespace Parrot.Mobile.Components.Features.Tasks;

/// <summary>One task on the phone (designer, 19 November 2026), the web's TaskPanel, PassOnDialog and TaskQuestions.
/// Nothing on screen changes until the change is saved; a change that doesn't save says so, with Try again.</summary>
public partial class TaskPage
{
    [Inject] private ITaskBoard Board { get; set; } = default!;
    [Inject] private IInboxTaskWork TaskWork { get; set; } = default!;
    [Inject] private IInboxCustomerTasks CustomerTasks { get; set; } = default!;
    [Inject] private InboxSession Session { get; set; } = default!;
    [Inject] private IMobileShellData ShellData { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;
    [Inject] private ITaskDirections Directions { get; set; } = default!;
    [Inject] private Microsoft.JSInterop.IJSRuntime JS { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "id")] public string? TaskId { get; set; }

    private enum PageSheet { None, Status, Due, Note, Pass, Answer, Valid, Collect }

    private readonly CancellationTokenSource _life = new();
    private TaskBoardItem? _item;
    private IReadOnlyList<InboxTaskQuestion> _questions = [];
    private IReadOnlyList<InboxTaskPerson> _team = [];
    private bool? _chatPayments;
    private string _workspace = "", _viewer = "", _note = "", _answer = "", _passText = "";
    private string? _error, _for, _passPerson, _passError, _answerError, _closing, _postedNote, _expectedAssignee;
    private bool _missing, _disposed, _allHistory, _editing, _posting, _passAsk, _passBusy, _peopleLoading, _answering;
    private PageSheet _sheet;
    private Guid _noteRequest = Guid.NewGuid();
    private Guid _passNoteRequest;
    private Guid? _questionRequest;
    private InboxTaskQuestion? _question;
    private IReadOnlyList<InboxTaskColleague> _people = [];
    private readonly HashSet<string> _saving = [];

    private bool Saving(string key) => _saving.Contains(key);
    private bool Closed => _item is { } item && TaskBoardWords.IsClosed(item.Task.Status);
    private bool HasTeam => _team.Count > 1;
    private bool CanPass => _item is { Task.CanManage: true } item && !TaskBoardWords.IsClosed(item.Task.Status) && HasTeam;
    // Asking needs the questions service and a customer chat for the answer to go to (as the web).
    private bool CanAsk => TaskWork.Available && _item is { Customer.Conversation: not null } item && !TaskBoardWords.IsClosed(item.Task.Status);
    private (string Text, StatusTone? Tone) Due => TaskBoardWords.Due(_item?.Task.DueDate, _item?.Task.DueTime, DateTime.Now);
    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
    private static string StateTone(string kind, string state) => "is-" + TaskBoardWords.Tone(kind, state).ToString().ToLowerInvariant();

    // A quote with something in it says what the reply is for (as the web); either way the chat opens. Just "Reply" on
    // the phone: the customer is named on the page, and the bar has room for one word beside Mark done.
    private string ReplyLabel => _item is { Task: { Kind: "Quote" } task } && (task.Lines.Count > 0 || task.Total is not null) ? "Send quote" : "Reply";

    private IEnumerable<InboxTaskQuestion> Questions => _questions.Where(q => q.TaskId == _item?.Task.Id)
        .OrderByDescending(q => q.Waits(_viewer)).ThenBy(q => q.Closed).ThenByDescending(q => q.UpdatedAt);
    private string Headline(InboxTaskQuestion q) => (q.AskedBy.Id == _viewer, q.AskedOf.Id == _viewer, q.Answer is not null) switch
    {
        (_, true, false) => $"{TaskBoardWords.First(q.AskedBy.Name)} asked you",
        (_, true, true) => $"You answered {TaskBoardWords.First(q.AskedBy.Name)}",
        (true, _, false) => $"Waiting for {TaskBoardWords.First(q.AskedOf.Name)}",
        (true, _, true) => $"{TaskBoardWords.First(q.AskedOf.Name)} answered",
        (_, _, false) => $"{TaskBoardWords.First(q.AskedBy.Name)} asked {TaskBoardWords.First(q.AskedOf.Name)}",
        _ => $"{TaskBoardWords.First(q.AskedOf.Name)} answered {TaskBoardWords.First(q.AskedBy.Name)}",
    };

    // Notes and what happened, as one list, newest first (designer, 20 November 2026: one place to look).
    private IEnumerable<InboxTaskUpdate> Updates => (_item?.Task.Updates ?? []).OrderByDescending(update => update.At);
    // "Adaeze marked it done", "Kora raised this task from the conversation".
    private static string Sentence(InboxTaskUpdate entry) =>
        entry.Text.Length == 0 || entry.Text.StartsWith(entry.Author, StringComparison.OrdinalIgnoreCase) ? entry.Text.TrimEnd('.')
        : $"{entry.Author} {char.ToLowerInvariant(entry.Text[0])}{entry.Text[1..].TrimEnd('.')}";

    // ── Reading ────────────────────────────────────────────────────────────────────────────────────────────
    protected override async Task OnInitializedAsync()
    {
        var context = await ShellData.ReadWorkspaceIdentityAsync(_life.Token); _workspace = context.WorkspaceId; _viewer = context.UserId;
        Board.Changed += Changed; TaskWork.Changed += Changed; Host.BackRequested += BackRequested;
    }
    protected override async Task OnParametersSetAsync()
    {
        if (TaskId == _for) return;
        // A different task: nothing of the last one carries over.
        _for = TaskId; _item = null; _missing = false; _error = null; _sheet = PageSheet.None; _note = ""; _allHistory = false; _editing = false;
        // The task as last read shows at once; the fresh read replaces it a moment later (designer, 7 December 2026).
        _item = Board.Kept(_workspace)?.FirstOrDefault(item => item.Task.Id == TaskId);
        await Task.WhenAll(ReadAsync(), LoadTeamAsync(), LoadPaymentSetupAsync());
    }
    private void Changed(string workspace) { if (!_disposed && workspace == _workspace) _ = InvokeAsync(async () => { await ReadAsync(); StateHasChanged(); }); }
    private async Task ReadAsync()
    {
        if (!Board.Available || TaskId is not { } id) { _missing = true; return; }
        if (_item is null) { _error = null; _missing = false; }
        try
        {
            var tasks = await Board.ListAsync(_workspace, _life.Token);
            var work = TaskWork.Available ? await TaskWork.ReadWorkAsync(_workspace, _life.Token) : InboxWorkSnapshot.Empty;
            if (_disposed || TaskId != id) return;
            _item = tasks.FirstOrDefault(item => item.Task.Id == id); _missing = _item is null;
            _questions = work.Questions; _error = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        { if (!_disposed && TaskId == id) _error = "This task couldn't be refreshed. Check your connection and try again."; }
        if (!_disposed && TaskId == id) StateHasChanged();
    }

    private async Task LoadTeamAsync()
    {
        if (!Board.Available) return;
        try
        {
            var team = await CustomerTasks.TeamAsync(_workspace, _life.Token);
            if (!_disposed) _team = team;
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException) { if (!_disposed) _team = []; }
        catch (OperationCanceledException) { }
    }

    private async Task LoadPaymentSetupAsync()
    {
        if (!Board.Available || _chatPayments is not null) return;
        try
        {
            var enabled = await Board.ChatPaymentsAsync(_workspace, _life.Token);
            if (!_disposed) _chatPayments = enabled;
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or OperationCanceledException) { }
    }

    // ── Changes on the task itself ─────────────────────────────────────────────────────────────────────────
    private async Task<bool> SaveAsync(string key, Func<Task<TaskBoardItem>> change, string failed, Func<Task> retry)
    {
        if (!_saving.Add(key)) return false;
        try { var saved = await change(); if (!_disposed) _item = saved; return true; }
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
    private Task<TaskBoardItem> Change(Func<TaskChange, TaskChange> edit) =>
        Board.ChangeAsync(_workspace, _item!.Task.Id, edit(TaskChange.From(_item.Task)), _life.Token);

    private async Task PickStateAsync(string state) { _sheet = PageSheet.None; await SetStateAsync(state); }
    private async Task SetStateAsync(string state)
    {
        if (_item is null) return;
        var kind = _item.Task.Kind;
        var before = _item.Task.Status;
        if (before == state) return;
        if (!await SaveAsync("state", () => Change(change => change with { Status = state }), TaskBoardWords.StateFailed(kind, state, TaskBoardWords.IsClosed(before)), () => SetStateAsync(state))) return;
        var said = TaskBoardWords.StateToast(kind, state, TaskBoardWords.IsClosed(before));
        if (said is not null) Toasts.Show(new ToastMessage(said, ActionLabel: "Undo", OnAction: () => _ = InvokeAsync(() => UndoStateAsync(before))));
        // Delivered, and paying on delivery: did they pay the rider? (designer, 2 December 2026)
        if (state == "Done" && _item?.Task.Payment?.State == InboxTaskPayment.PayOnDelivery) _sheet = PageSheet.Collect;
    }
    private async Task UndoStateAsync(string before)
    {
        await SaveAsync("state", () => Change(change => change with { Status = before }), "Couldn't undo that.", () => UndoStateAsync(before));
        StateHasChanged();
    }

    // ── Payment and a quote's last day (designer, 2 December 2026, as the web) ──────────────────────────────
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private bool Expired => _item is { } item && TaskBoardWords.IsExpired(item.Task, Today);
    private static string Day(DateOnly day) => day.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
    private string? ValidWords => _item?.Task.ValidUntil is { } until ? (Expired ? $"Expired {Day(until)}" : Day(until)) : null;
    private static string ValidDay(int days) => $"Until {Day(Today.AddDays(days))}";

    private async Task SetValidUntilAsync(int? days)
    {
        _sheet = PageSheet.None;
        DateOnly? until = days is { } count ? Today.AddDays(count) : null;
        await SaveAsync("valid", () => Board.SetValidUntilAsync(_workspace, _item!.Task.Id, until, _life.Token), "Couldn't change how long it's valid.", () => SetValidUntilAsync(days));
    }

    private Task PayOnDeliveryAsync() => _item is not { } item ? Task.CompletedTask
        : SaveAsync("payment", () => Board.SetPaymentAsync(_workspace, item.Task.Id, new(InboxTaskPayment.PayOnDelivery, item.Task.Total ?? 0), _life.Token),
            "Couldn't set it to pay on delivery.", PayOnDeliveryAsync);

    private async Task MarkCollectedAsync()
    {
        if (_item?.Task.Payment is not { } owed) return;
        var collected = owed with { State = InboxTaskPayment.Collected, PaidAt = DateTimeOffset.UtcNow, CollectedBy = "you" };
        if (await SaveAsync("payment", () => Board.SetPaymentAsync(_workspace, _item.Task.Id, collected, _life.Token), "Couldn't mark it paid.", MarkCollectedAsync))
        { _sheet = PageSheet.None; Toasts.Show("Marked paid on delivery."); }
    }

    // A day keeps the time it had; no day takes the time off too.
    private Task SetDueAsync(DateOnly? day, TimeOnly? time) =>
        SaveAsync("due", () => Change(change => change with { DueDate = day, DueTime = day is null ? null : time }), "Couldn't change the due date.", () => SetDueAsync(day, time));

    private Task SetUrgentAsync(bool urgent) =>
        SaveAsync("urgent", () => Change(change => change with { Urgent = urgent }), urgent ? "Couldn't mark it urgent." : "Couldn't take Urgent off.", () => SetUrgentAsync(urgent));

    private async Task TakeAsync()
    {
        if (_item is null) return;
        var before = _item.Task.AssigneeId;
        if (await SaveAsync("assign", () => Change(change => change with { AssigneeId = _viewer }), "Couldn't give it to you.", TakeAsync))
            Toasts.Show(new ToastMessage("Assigned to you.", ActionLabel: "Undo", OnAction: () => _ = InvokeAsync(() => UndoTakeAsync(before))));
    }
    // Undo only puts it back if it's still yours.
    private async Task UndoTakeAsync(string? before)
    {
        if (_item?.Task.AssigneeId != _viewer) { Toasts.ShowError("This task has changed. Check who's on it."); return; }
        if (await SaveAsync("assign", () => Change(change => change with { AssigneeId = before }), "Couldn't undo that.", () => UndoTakeAsync(before))) Toasts.Show("Assignment undone.");
        StateHasChanged();
    }

    // A note that doesn't save stays in the box, so nothing typed is lost.
    private async Task PostNoteAsync()
    {
        if (_item is null || _posting || string.IsNullOrWhiteSpace(_note)) return;
        _posting = true;
        try
        {
            _item = await Board.AddNoteAsync(_workspace, _item.Task.Id, _noteRequest, _note.Trim(), _life.Token);
            _note = ""; _noteRequest = Guid.NewGuid(); _sheet = PageSheet.None;
            Toasts.Show("Note added.");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        {
            if (!_disposed) Toasts.Show(new ToastMessage("Couldn't add the note.",
                error is TaskWriteUnconfirmedException ? error.Message : "Your words are still in the box. Try again.", ToastStatus.Error));
        }
        finally { _posting = false; }
    }

    // ── Sheets ─────────────────────────────────────────────────────────────────────────────────────────────
    private string SheetTitle => _sheet switch
    {
        PageSheet.Status => "Status", PageSheet.Due => "Due", PageSheet.Note => "Add a note",
        PageSheet.Pass => "Pass on", PageSheet.Answer => "Answer", PageSheet.Valid => "Valid until",
        PageSheet.Collect => $"Did {_item?.Customer?.Name ?? "they"} pay?", _ => "Task",
    };
    private void Open(PageSheet sheet) { if (_item is not null) { _sheet = sheet; _focusComposer = sheet == PageSheet.Note; } }
    // A sheet you open to write in puts the caret in its box, so the keyboard comes up with it (Pixel review).
    private TextArea? _composer;
    private bool _focusComposer;
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_focusComposer || _composer is null) return;
        _focusComposer = false;
        // After the sheet has risen, so the keyboard doesn't push it mid-motion.
        await Task.Delay(320);
        try { if (!_disposed && _composer is not null) await _composer.FocusAsync(); }
        catch (Exception error) when (error is Microsoft.JSInterop.JSException or Microsoft.JSInterop.JSDisconnectedException or TaskCanceledException) { }
    }
    private void CloseSheet() { if (_passBusy || _posting || _answering) return; _sheet = PageSheet.None; }
    private void OpenEdit() { _sheet = PageSheet.None; _editing = true; }
    private async Task EditedAsync(TaskBoardItem saved) { _editing = false; _item = saved; await ReadAsync(); }

    // ── Where it happens ───────────────────────────────────────────────────────────────────────────────────
    // Directions in the phone's maps, from wherever the person is; the address goes as it was typed.
    private async Task DirectionsAsync()
    {
        if (_item?.Task.Address is not { Length: > 0 } address) return;
        try { if (!await Directions.OpenAsync(address, _life.Token)) Toasts.ShowError("Couldn't open your maps. Try again."); }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_disposed) Toasts.ShowError("Couldn't open your maps. Try again."); }
    }
    // For the rider: copied as it is, to paste into a chat.
    private Microsoft.JSInterop.IJSObjectReference? _module;
    private async Task CopyAddressAsync()
    {
        if (_item?.Task.Address is not { Length: > 0 } address) return;
        try
        {
            _module ??= await JS.InvokeAsync<Microsoft.JSInterop.IJSObjectReference>("import", _life.Token, ["./_content/Parrot.SharedComponents/js/mobile-inbox.js"]);
            var copied = await _module.InvokeAsync<bool>("copyText", _life.Token, [address]);
            if (!copied) Toasts.ShowError("Couldn't copy the address. Try again.");
            else if (!await _module.InvokeAsync<bool>("systemConfirmsCopy", _life.Token, [])) Toasts.Show("Address copied.", ToastStatus.Info);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is Microsoft.JSInterop.JSException or Microsoft.JSInterop.JSDisconnectedException or InvalidOperationException)
        { if (!_disposed) Toasts.ShowError("Couldn't copy the address. Try again."); }
    }

    // The customer's conversation, where the task came from.
    private void OpenChat()
    {
        if (Board.CanOpenConversation && _item?.Customer?.Conversation is { } key) Nav.NavigateTo(MobileRoutes.Thread(key.ConnectionId, key.Sender));
    }

    // ── Pass on (designer, 15 November 2026, as the web): the whole task, or a question while you keep it ──────
    private static readonly IReadOnlyList<SegmentedOption<bool>> PassModes = [new(false, "Pass the task"), new(true, "Ask a question")];
    // Never yourself; for the whole task, never whoever already has it.
    private IReadOnlyList<InboxTaskColleague> Candidates => _people
        .Where(person => person.Person.Id != _viewer && (_passAsk || person.Person.Id != _item?.Task.AssigneeId)).ToArray();
    private string? PassFirst => Candidates.FirstOrDefault(person => person.Person.Id == _passPerson) is { } chosen ? TaskBoardWords.First(chosen.Person.Name) : null;
    private string PassHelper => (_passAsk, PassFirst) switch
    {
        (true, { } name) => $"You keep the task. {name}'s answer comes back to you here and in the chat, ready to send.",
        (true, null) => "You keep the task. Their answer comes back to you here and in the chat, ready to send.",
        (_, { } name) => $"It moves to {name}'s tasks, with your note.",
        _ => "It moves to their tasks, with your note.",
    };
    private bool CanTakeInstead => !_passAsk && _item?.Task.AssigneeId is { } who && who != _viewer && _people.Count > 0;
    private async Task TakeInsteadAsync() { _sheet = PageSheet.None; await TakeAsync(); }
    private async Task OpenPassAsync()
    {
        if (!CanPass || _item is null) return;
        _sheet = PageSheet.Pass;
        // Pass on always means ownership first; asking is an explicit choice that keeps the task with you.
        _passAsk = false; _passPerson = null; _passText = ""; _passError = null; _postedNote = null; _questionRequest = null;
        _passNoteRequest = Guid.NewGuid();
        _expectedAssignee = _item.Task.AssigneeId; _peopleLoading = true; _people = [];
        try
        {
            // With roles where the questions service knows them (a chat's task); otherwise the people Tasks can assign to.
            _people = _item.Customer?.Conversation is not null && TaskWork.Available
                ? await TaskWork.PeopleAsync(_workspace, _item.Task.Id, _life.Token)
                : _team.Select(person => new InboxTaskColleague(person, "", true)).ToArray();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        { _people = _team.Select(person => new InboxTaskColleague(person, "", true)).ToArray(); }
        finally { _peopleLoading = false; }
    }
    private void ChoosePassMode(bool ask)
    {
        _passAsk = ask; _passError = null; _questionRequest = null;
        if (!Candidates.Any(person => person.Person.Id == _passPerson)) _passPerson = null;
    }
    private async Task SavePassAsync()
    {
        if (_passBusy || _item is not { } item) return;
        var person = Candidates.FirstOrDefault(candidate => candidate.Person.Id == _passPerson)?.Person;
        if (person is null) { _passError = _passAsk ? "Choose who to ask." : "Choose who to pass it to."; return; }
        var first = TaskBoardWords.First(person.Name);
        _passBusy = true; _passError = null;
        try
        {
            if (_passAsk)
            {
                _questionRequest ??= Guid.NewGuid();
                var command = new InboxQuestionCommand(_questionRequest.Value, InboxQuestionAction.Ask, item.Task.Id, Text: _passText.Trim(), PersonId: person.Id);
                if (command.Validate() is { } invalid) { _passError = invalid; return; }
                command = Session.QuestionRequest(_workspace, command);
                await TaskWork.QuestionAsync(_workspace, command, _life.Token);
                Session.ConfirmQuestionRequest(_workspace, command);
                _questionRequest = null; _sheet = PageSheet.None;
                Toasts.Show($"Asked {first}. You'll see the answer here and in the chat.");
                await ReadAsync();
                return;
            }
            var current = (await Board.ListAsync(_workspace, _life.Token)).FirstOrDefault(entry => entry.Task.Id == item.Task.Id);
            if (current is null || TaskBoardWords.IsClosed(current.Task.Status) || current.Task.AssigneeId != _expectedAssignee)
            { _passError = "This task changed. Close this and check it before passing it on."; return; }
            // The note first, so it's there when they open it; a note that fails stops before the task moves.
            var note = _passText.Trim();
            if (note.Length > 0 && note != _postedNote) { current = await Board.AddNoteAsync(_workspace, item.Task.Id, _passNoteRequest, note, _life.Token); _postedNote = note; }
            if (current.Task.AssigneeId != _expectedAssignee || TaskBoardWords.IsClosed(current.Task.Status))
            { _passError = "The note was saved, but the task changed. Check it before passing it on."; return; }
            var before = current.Task.AssigneeId;
            await Board.ChangeAsync(_workspace, item.Task.Id, TaskChange.From(current.Task) with { AssigneeId = person.Id }, _life.Token);
            // It isn't yours any more: back to where you came from, with a way back (as the web).
            _sheet = PageSheet.None;
            var id = item.Task.Id;
            Toasts.Show(new ToastMessage($"Passed to {first}.", ActionLabel: "Undo", OnAction: () => _ = UndoPassAsync(id, person.Id, before)));
            Host.TryHandleBack();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        {
            if (!_disposed) _passError = error is TaskWriteUnconfirmedException ? $"{error.Message} The task wasn't passed on."
                : error is InvalidOperationException && error.Message.StartsWith("Someone changed", StringComparison.Ordinal) ? error.Message
                : !_passAsk && _postedNote is not null ? "Your note was saved, but the handoff wasn’t confirmed. Check who’s on the task before trying again."
                : "That didn’t save. Check your connection and try again.";
        }
        finally { _passBusy = false; }
    }
    // Undo only puts it back if nobody has moved it since. The page may have gone, so it reads the task afresh.
    private async Task UndoPassAsync(string id, string expected, string? before)
    {
        try
        {
            var now = (await Board.ListAsync(_workspace, CancellationToken.None)).FirstOrDefault(entry => entry.Task.Id == id);
            if (now is null || now.Task.AssigneeId != expected) { Toasts.ShowError("This task has changed. Open it to review the assignee."); return; }
            await Board.ChangeAsync(_workspace, id, TaskChange.From(now.Task) with { AssigneeId = before }, CancellationToken.None);
            Toasts.Show("Assignment undone.");
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        { Toasts.ShowError("Couldn't undo the handover. Open the task and try again."); }
    }

    // ── Teammates' questions ───────────────────────────────────────────────────────────────────────────────
    private void StartAnswer(InboxTaskQuestion question)
    {
        _question = question; _answer = Session.QuestionAnswer(_workspace, question.Id); _answerError = null; _questionRequest = null;
        _sheet = PageSheet.Answer; _focusComposer = true;
    }
    private async Task SendAnswerAsync()
    {
        if (_answering || _question is not { } question) return;
        _questionRequest ??= Guid.NewGuid();
        var command = new InboxQuestionCommand(_questionRequest.Value, InboxQuestionAction.Answer, question.TaskId, question.Id, question.Revision, _answer.Trim());
        if (command.Validate() is { } invalid) { _answerError = invalid; return; }
        _answering = true; _answerError = null;
        try
        {
            command = Session.QuestionRequest(_workspace, command);
            await TaskWork.QuestionAsync(_workspace, command, _life.Token);
            Session.ConfirmQuestionRequest(_workspace, command); Session.SetQuestionAnswer(_workspace, question.Id, "");
            _questionRequest = null; _answer = ""; _sheet = PageSheet.None;
            Toasts.Show($"Sent your answer to {TaskBoardWords.First(question.AskedBy.Name)}.");
            await ReadAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        {
            Session.SetQuestionAnswer(_workspace, question.Id, _answer);
            if (!_disposed) _answerError = error is InvalidOperationException { Message: var message } ? message : "That didn't save. Check your connection and try again.";
        }
        finally { _answering = false; }
    }
    private async Task<bool> CloseQuestionAsync(InboxTaskQuestion question)
    {
        if (_closing is not null) return false;
        _closing = question.Id;
        try
        {
            await TaskWork.QuestionAsync(_workspace, new InboxQuestionCommand(Guid.NewGuid(), InboxQuestionAction.Close, question.TaskId, question.Id, question.Revision), _life.Token);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        { if (!_disposed) Toasts.ShowError("That didn't save. Check your connection and try again."); return false; }
        finally { _closing = null; }
    }
    private async Task FinishQuestionAsync(InboxTaskQuestion question) { if (await CloseQuestionAsync(question)) await ReadAsync(); }
    // The answer waits in that conversation's reply box, for you to check before sending, and the question is done.
    private async Task UseAnswerAsync(InboxTaskQuestion question)
    {
        if (question.Answer is not { } answer || !await CloseQuestionAsync(question)) return;
        var draft = Session.Draft(_workspace, question.Conversation);
        draft.Text = InboxWorkRules.AppendAnswer(draft.Text, answer);
        Toasts.Show("Answer added to your reply. Check it before sending.", ToastStatus.Success);
        Nav.NavigateTo(MobileRoutes.Thread(question.Conversation.ConnectionId, question.Conversation.Sender));
    }

    // Android's back closes a sheet before leaving the page; the editor handles its own.
    private bool BackRequested()
    {
        if (_editing || _sheet == PageSheet.None) return false;
        _ = InvokeAsync(() => { CloseSheet(); StateHasChanged(); });
        return true;
    }

    public void Dispose()
    {
        _disposed = true; Board.Changed -= Changed; TaskWork.Changed -= Changed; Host.BackRequested -= BackRequested;
        _life.Cancel(); _life.Dispose();
        if (_module is not null) _ = _module.DisposeAsync().AsTask().ContinueWith(_ => { }, TaskScheduler.Default);
    }
}
