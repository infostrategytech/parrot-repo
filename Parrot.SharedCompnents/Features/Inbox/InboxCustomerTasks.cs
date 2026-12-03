namespace Parrot.SharedComponents.Features.Inbox;

public sealed record InboxTaskPerson(string Id, string Name);
/// <summary>An item, with the customer's note for it; or a charge on top (a delivery fee, packaging), as on the web.</summary>
public sealed record InboxTaskLine(string Name, int Quantity, decimal? Price = null, string? Note = null, bool Charge = false);
/// <summary>Something that happened to a task, or (Note) an internal note a person wrote for the team.</summary>
public sealed record InboxTaskUpdate(string Id, string Text, string Author, DateTimeOffset At, bool Note = false);
public sealed record InboxCreateTask(Guid RequestId, string Title, string Kind, string? Description,
    string? AssigneeId, DateOnly? DueDate, bool Urgent, string? Address)
{
    public string? Validate() => string.IsNullOrWhiteSpace(Title) ? "Say what needs doing."
        : Title.Trim().Length > 180 ? "Keep the task name under 180 characters."
        : Description?.Length > 2000 ? "Keep the details under 2,000 characters."
        : Address?.Length > 160 ? "Keep the address under 160 characters."
        : !InboxTaskWords.Kinds.Contains(Kind) ? "Choose a task type." : null;
}
/// <summary>Only the editable task properties; never overwrites lines, money, creator or conversation.</summary>
public sealed record InboxTaskProperties(string Status, string? AssigneeId, DateOnly? DueDate, bool Urgent);
/// <summary>Adapter maps the existing Tasks API; context and permission are explicit.</summary>
public interface IInboxCustomerTasks
{
    Task<IReadOnlyList<InboxTaskPerson>> TeamAsync(string workspace, CancellationToken token);
    Task<InboxCustomerTask> CreateAsync(string workspace, InboxConversationKey customer, InboxCreateTask request, CancellationToken token);
    Task<InboxCustomerTask> UpdateAsync(string workspace, InboxConversationKey customer, string taskId, InboxTaskProperties properties, CancellationToken token);
    Task<InboxCustomerTask> AddUpdateAsync(string workspace, InboxConversationKey customer, string taskId, Guid requestId, string text, CancellationToken token);
}
public sealed class UnavailableInboxCustomerTasks : IInboxCustomerTasks
{
    private static InvalidOperationException Missing() => new("Tasks aren't connected on this device yet.");
    public Task<IReadOnlyList<InboxTaskPerson>> TeamAsync(string workspace, CancellationToken token) => throw Missing();
    public Task<InboxCustomerTask> CreateAsync(string workspace, InboxConversationKey customer, InboxCreateTask request, CancellationToken token) => throw Missing();
    public Task<InboxCustomerTask> UpdateAsync(string workspace, InboxConversationKey customer, string id, InboxTaskProperties properties, CancellationToken token) => throw Missing();
    public Task<InboxCustomerTask> AddUpdateAsync(string workspace, InboxConversationKey customer, string id, Guid requestId, string text, CancellationToken token) => throw Missing();
}
public static class InboxTaskWords
{
    // Agent-generated Question tasks are read/settled separately, not manually created here.
    public static readonly string[] Kinds = ["Order", "Quote", "Booking", "Issue", "CallBack", "Other"];
    public static readonly string[] States = ["Open", "In progress", "Waiting", "Done", "Cancelled"];
    public static string Kind(string kind) => kind == "CallBack" ? "Call back" : kind;
}
