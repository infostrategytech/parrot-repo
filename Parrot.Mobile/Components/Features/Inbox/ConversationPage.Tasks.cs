using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;

namespace Parrot.Mobile.Components.Features.Inbox;

/// <summary>
/// A chat's tasks (designer, 19 November 2026): the Tasks tab's own task page and New task form, not a second version
/// in the chat. A task opens as its page (Back returns to the chat); adding one opens the same form, for this customer.
/// </summary>
public partial class ConversationPage
{
    private bool _creatingTask;
    /// <summary>The teammate-question sheet's error (the chat's one remaining task sheet).</summary>
    private string? _taskError;
    private void ResetTasks() { _creatingTask = false; _taskError = null; }

    private TaskCustomerRef? ChatCustomer => _thread is { } thread ? new(thread.Conversation.Name, thread.Conversation.Channel ?? "unknown", null, _key) : null;

    private void OpenCustomerTask(InboxCustomerTask task)
    {
        _panel = _panelFrom = ThreadSheet.None;
        Nav.NavigateTo(MobileRoutes.TaskPage(task.Id));
    }
    private Task OpenNewTaskAsync()
    {
        if (_customer?.CanCreateTask != true) return Task.CompletedTask;
        _panel = _panelFrom = ThreadSheet.None; _creatingTask = true;
        return Task.CompletedTask;
    }
    // Demo keeps the work card; in the live app, open the actual saved task so the person can assign or update it.
    private async Task TaskCreatedAsync(TaskBoardItem saved)
    {
        _creatingTask = false;
        if (!TaskWork.Available) { OpenCustomerTask(saved.Task); return; }
        await ReadWorkAsync();
    }
}
