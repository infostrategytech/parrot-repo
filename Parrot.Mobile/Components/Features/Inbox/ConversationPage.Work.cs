using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.Components.Features.Inbox;

public partial class ConversationPage
{
    private InboxWorkSnapshot _work = InboxWorkSnapshot.Empty;
    private string? _workError;
    private string _questionAnswer = "";
    private bool _workBusy;
    private int _attentionIndex, _workRead;
    private InboxTaskQuestion? _selectedQuestion;
    private InboxQuestionCommand? _questionCommand;
    private sealed record Attention(string Id, string Label, string Text, string Action, IconName Glyph,
        InboxCustomerTask? Task = null, InboxTaskQuestion? Question = null, string? AgentMode = null);
    private string AgentName => _agent?.Control?.AgentName ?? "your agent";
    private List<Attention> AttentionItems
    {
        get
        {
            var items = new List<Attention>();
            // The agent's question comes first, amber and pinned above the reply box until it's answered or done
            // (designer, 16 November 2026, as on the web). It isn't a task, and it isn't in the chat history.
            if (_agent?.Control is { Question: { } asked } asking)
                items.Add(new(asked.Id, $"{asking.AgentName} needs your answer", asked.Text, "Answer", IconName.RiQuestionAnswerFill, AgentMode: "answer"));
            if (_agent?.Control is { Approval: { } approval } approvalControl)
                items.Add(new(approval.Id, $"{approvalControl.AgentName} needs approval", approval.Description, "Review", IconName.RiShieldCheckFill, AgentMode: "approval"));
            foreach (var q in _work.Questions.Where(q => q.Conversation == _key && q.Waits(_userId)))
                items.Add(new(q.Id, q.Answer is null ? $"{q.AskedBy.Name} asked you" : $"{q.AskedOf.Name} answered", q.Answer ?? q.Text, q.Answer is null ? "Answer" : "View answer", IconName.RiQuestionAnswerFill, Question: q));
            // Of the tasks, only the hand-over of this customer needs you here (designer, 11 December 2026, as Needs you
            // counts it and the web shows it): to you, or to nobody yet when you can take over. Orders, bookings and
            // follow-ups stay in the customer's details and in Tasks.
            if (_thread?.Conversation is { } conversation && _work.Handover(_userId, conversation) is { } handover)
                items.Add(new(handover.Id, string.IsNullOrWhiteSpace(conversation.ResponsiblePersonId ?? handover.AssigneeId) ? "Task for anyone" : "Task for you",
                    handover.Title, "View task", IconName.RiClipboardFill, Task: handover));
            return items;
        }
    }
    private Attention? CurrentAttention => AttentionItems.ElementAtOrDefault(Math.Clamp(_attentionIndex, 0, Math.Max(0, AttentionItems.Count - 1)));
    private async Task OpenAttentionAsync()
    {
        var attention = CurrentAttention; if (attention is null || _workBusy || _draft?.Sending == true) return;
        if (attention.Task is { } task) { _panel = ThreadSheet.None; OpenCustomerTask(task); return; }
        if (attention.Question is { } question) { OpenTaskQuestion(question); return; }
        if (attention.AgentMode is { } mode) OpenAgentSheet(mode);
    }
    private void ResetWork()
    {
        _work = InboxWorkSnapshot.Empty; _workError = null; _workBusy = false;
        _attentionIndex = 0; _selectedQuestion = null; _questionCommand = null;
    }
    private void WorkChanged(string workspace)
    {
        if (!_disposed && workspace == _workspace) _ = InvokeAsync(async () => { await ReadWorkAsync(); StateHasChanged(); });
    }
    private async Task ReadWorkAsync()
    {
        if (_read is null || string.IsNullOrWhiteSpace(_workspace)) return;
        var generation = _generation; var read = ++_workRead;
        try
        {
            var snapshot = await TaskWork.ReadWorkAsync(_workspace, _read.Token);
            if (_disposed || generation != _generation || read != _workRead) return;
            // A chat's tasks come with the customer's details, not with the work.
            _work = snapshot; _workError = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        { if (!_disposed && generation == _generation) _workError = "Tasks couldn't refresh. Your messages and drafts are safe."; }
    }
    // Pass on and the task itself live on the task page (designer, 19 November 2026); the chat keeps teammates' questions.
    private void OpenTaskQuestion(InboxTaskQuestion question)
    {
        _selectedQuestion = question; _questionAnswer = Session.QuestionAnswer(_workspace, question.Id); _taskError = null;
        _panelFrom = ThreadSheet.None; _panel = ThreadSheet.TaskQuestion;
    }
    private void SetQuestionAnswer(string? text)
    { _questionAnswer = text ?? ""; if (_selectedQuestion is not null) Session.SetQuestionAnswer(_workspace, _selectedQuestion.Id, _questionAnswer); }
    private async Task ActOnQuestionAsync(bool useAnswer = false)
    {
        if (_workBusy || _selectedQuestion is not { } question || !question.Waits(_userId) || _draft?.Sending == true) return;
        var action = question.Answer is null ? InboxQuestionAction.Answer : InboxQuestionAction.Close;
        var command = new InboxQuestionCommand(Guid.NewGuid(), action, question.TaskId, question.Id, question.Revision, action == InboxQuestionAction.Answer ? _questionAnswer.Trim() : null);
        if (command.Validate() is { } validation) { _taskError = validation; return; }
        if (_questionCommand is { } old && old with { RequestId = command.RequestId } == command) command = old;
        command = Session.QuestionRequest(_workspace, command); _questionCommand = command;
        var generation = _generation; _workBusy = true; _taskError = null;
        try
        {
            var saved = await TaskWork.QuestionAsync(_workspace, command, _read!.Token);
            if (_disposed || generation != _generation) return;
            Session.ConfirmQuestionRequest(_workspace, command); _questionCommand = null; _selectedQuestion = saved;
            if (useAnswer && question.Answer is { } answer && _draft is not null)
            {
                _draft.Text = InboxWorkRules.AppendAnswer(_draft.Text, answer);
                _panel = _panelFrom = ThreadSheet.None; _focusReply = true; _waitingReplySheetClose = true;
                if (_agent?.Control is { HumanReplyAllowed: false }) { _takeoverOpen = true; _returnOpen = false; _composerGrows = true; }
                Toasts.Show("Answer added to your draft. Review before sending.", ToastStatus.Success);
            }
            else { _panel = _panelFrom; _panelFrom = ThreadSheet.None; Toasts.Show(action == InboxQuestionAction.Answer ? "Answer sent to your teammate." : "Question finished. The task is unchanged.", ToastStatus.Success); }
            await ReadWorkAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        { if (!_disposed && generation == _generation) _taskError = "That wasn't confirmed. Your answer is safe. Try again or refresh the task."; }
        finally { if (generation == _generation) _workBusy = false; }
    }
    private Task MarkQuestionDoneAsync() => RunAgentActionAsync(InboxAgentAction.MarkDone);
}
