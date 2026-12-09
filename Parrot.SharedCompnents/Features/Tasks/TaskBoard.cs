using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.SharedComponents.Features.Tasks;

/// <summary>
/// Who a task is for (designer, 19 November 2026, the phone's Tasks matching the web): a customer from the Inbox
/// (their conversation opens from the task), someone the Inbox doesn't know (a walk-in or a phone call, with a name
/// and a number), or nobody. The same three cases as the web's TaskCustomer.
/// </summary>
public sealed record TaskCustomerRef(string Name, string Channel, string? Contact = null, InboxConversationKey? Conversation = null);

/// <summary>One task on the Tasks tab: the same record the Inbox shows in a chat, with who it's for.</summary>
public sealed record TaskBoardItem(InboxCustomerTask Task, TaskCustomerRef? Customer);

/// <summary>Something the business sells, with its price, to add to a task: from Products.</summary>
public sealed record TaskCatalogItem(string Name, decimal? Price, string? CurrencyCode = null);

/// <summary>
/// What a person enters for a task, when adding one and when editing one: one shape for both, so editing offers
/// exactly what adding does (as the web's TaskDraft). The due day and time are the person's own (device) time.
/// </summary>
public sealed record TaskDraft(
    string Kind,
    string Title,
    string? Summary = null,
    TaskCustomerRef? Customer = null,
    string? Address = null,
    IReadOnlyList<InboxTaskLine>? Lines = null,
    decimal? Total = null,
    bool Urgent = false,
    DateOnly? DueDate = null,
    TimeOnly? DueTime = null,
    string? AssigneeId = null,
    string? CurrencyCode = null)
{
    public string? Validate() => string.IsNullOrWhiteSpace(Title) ? "Say what needs doing."
        : Title.Trim().Length > 180 ? "Keep the first sentence under 180 characters."
        : Summary?.Length > 2000 ? "Keep the details under 2,000 characters."
        : Address?.Length > 160 ? "Keep the address under 160 characters."
        : Customer is { Conversation: null } walkIn && string.IsNullOrWhiteSpace(walkIn.Name) ? "Add their name."
        : !TaskBoardWords.Kinds.Contains(Kind) ? "Choose a task type."
        : (Lines ?? []).Any(line => line.Price < 0) || Total < 0 ? "Amounts can't be below zero." : null;
}

/// <summary>A change made on the task itself: its status, who's on it, when it's due, urgent. Never the details.</summary>
public sealed record TaskChange(string Status, string? AssigneeId, DateOnly? DueDate, TimeOnly? DueTime, bool Urgent)
{
    public TaskChange? Original { get; init; }
    public static TaskChange From(InboxCustomerTask task)
    {
        var original = new TaskChange(task.Status, task.AssigneeId, task.DueDate, task.DueTime, task.Urgent);
        return original with { Original = original };
    }
}

/// <summary>The network failed after a non-idempotent write began. Check the server before repeating it.</summary>
public sealed class TaskWriteUnconfirmedException(string message) : InvalidOperationException(message);

/// <summary>
/// Where the Tasks tab keeps its tasks: the phone's side of the web's ITaskStore. Agents raise tasks, people add and
/// work them. Implementations must authorise the workspace and viewer and keep the SAME records the Inbox reads, never
/// a second store. Pass on and teammate questions stay on <see cref="IInboxTaskWork"/>.
/// </summary>
public interface ITaskBoard
{
    bool Available { get; }
    bool CanCreate => Available;
    bool CanOpenConversation => Available;
    event Action<string>? Changed;
    Task<IReadOnlyList<TaskBoardItem>> ListAsync(string workspace, CancellationToken token);
    /// <summary>The tasks as last read in this workspace, for showing at once while they're read again; null before.</summary>
    IReadOnlyList<TaskBoardItem>? Kept(string workspace) => null;
    /// <summary>The customers a new task can be for: the business's conversations.</summary>
    Task<IReadOnlyList<TaskCustomerRef>> CustomersAsync(string workspace, CancellationToken token);
    /// <summary>The business's items with their price, for "From Products".</summary>
    Task<IReadOnlyList<TaskCatalogItem>> ItemsAsync(string workspace, CancellationToken token);
    /// <summary>Retried with the same request id, it returns the task it already made.</summary>
    Task<TaskBoardItem> CreateAsync(string workspace, Guid requestId, TaskDraft draft, CancellationToken token);
    /// <summary>What a person entered (title, type, what's needed, customer, where, items, total); refused if the task changed since.</summary>
    Task<TaskBoardItem> EditAsync(string workspace, string taskId, int revision, TaskDraft draft, CancellationToken token);
    Task<TaskBoardItem> ChangeAsync(string workspace, string taskId, TaskChange change, CancellationToken token);
    /// <summary>An internal note for the team, never sent to the customer. Retried with the same id, it is kept once.</summary>
    Task<TaskBoardItem> AddNoteAsync(string workspace, string taskId, Guid requestId, string text, CancellationToken token);

    /// <summary>
    /// On its way, Ready for pickup (an order) and Confirmed (a booking), pay on delivery and a quote's last day
    /// (designer, 2 December 2026, as the web): only the demo keeps them until the API does (tasks-backend 26 to 28).
    /// </summary>
    bool HasNewStates => false;
    /// <summary>Null when the server's payment and quote settings aren't available.</summary>
    Task<bool?> ChatPaymentsAsync(string workspace, CancellationToken token) => Task.FromResult<bool?>(null);
    /// <summary>Pay on delivery, and its collection; null clears it.</summary>
    Task<TaskBoardItem> SetPaymentAsync(string workspace, string taskId, InboxTaskPayment? payment, CancellationToken token) => throw new NotSupportedException();
    /// <summary>A quote's last day; null for no end.</summary>
    Task<TaskBoardItem> SetValidUntilAsync(string workspace, string taskId, DateOnly? validUntil, CancellationToken token) => throw new NotSupportedException();
}

public sealed class UnavailableTaskBoard : ITaskBoard
{
    private static InvalidOperationException Missing() => new("Tasks aren't connected on this device yet.");
    public bool Available => false;
    public event Action<string>? Changed { add { } remove { } }
    public Task<IReadOnlyList<TaskBoardItem>> ListAsync(string workspace, CancellationToken token) => Task.FromResult<IReadOnlyList<TaskBoardItem>>([]);
    public Task<IReadOnlyList<TaskCustomerRef>> CustomersAsync(string workspace, CancellationToken token) => Task.FromResult<IReadOnlyList<TaskCustomerRef>>([]);
    public Task<IReadOnlyList<TaskCatalogItem>> ItemsAsync(string workspace, CancellationToken token) => Task.FromResult<IReadOnlyList<TaskCatalogItem>>([]);
    public Task<TaskBoardItem> CreateAsync(string workspace, Guid requestId, TaskDraft draft, CancellationToken token) => throw Missing();
    public Task<TaskBoardItem> EditAsync(string workspace, string taskId, int revision, TaskDraft draft, CancellationToken token) => throw Missing();
    public Task<TaskBoardItem> ChangeAsync(string workspace, string taskId, TaskChange change, CancellationToken token) => throw Missing();
    public Task<TaskBoardItem> AddNoteAsync(string workspace, string taskId, Guid requestId, string text, CancellationToken token) => throw Missing();
}
