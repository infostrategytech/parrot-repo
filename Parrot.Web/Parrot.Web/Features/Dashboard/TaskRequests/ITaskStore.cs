namespace Parrot.Web.Features.Dashboard.TaskRequests;

/// <summary>
/// Where tasks are kept: agents raise them, people add and work them. The screens only talk to this, so the
/// demo's tasks and the API's (ApiTaskStore) sit behind the same calls.
/// </summary>
public interface ITaskStore
{
    /// <summary>False when there is nowhere to keep tasks: the page says they are on the way.</summary>
    bool Available { get; }

    /// <summary>Whether tasks can pay on delivery (an order) and have a last day (a quote) (designer, 2 December 2026).</summary>
    bool HasNewStates => false;

    /// <summary>
    /// Pay on delivery and its collection (designer, 2 December 2026): set by a person on an order, paid once they
    /// say so. Null clears it. A payment the wallet recorded can't be set.
    /// </summary>
    Task SetPaymentAsync(string id, TaskPayment? payment, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>A quote's last day; null for no end.</summary>
    Task SetValidUntilAsync(string id, DateTime? validUntil, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>
    /// Whether agents take payments in the chat (checkout links the wallet confirms). When they do, a task with no
    /// payment was paid some other way, so it isn't told to create a wallet.
    /// </summary>
    Task<bool> ChatPaymentsAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>The person using the app, for the record and for "Mine".</summary>
    TaskPerson Me { get; }

    event Action? Changed;

    Task<IReadOnlyList<TaskRequest>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>The team tasks can be assigned to. One person means no team: assignment stays hidden.</summary>
    Task<IReadOnlyList<TaskPerson>> TeamAsync(CancellationToken cancellationToken = default);

    /// <summary>The customers a new task can be for: the business's conversations.</summary>
    Task<IReadOnlyList<TaskCustomer>> CustomersAsync(CancellationToken cancellationToken = default);

    /// <summary>The business's items with their price, for "From Products & Services" (its own list).</summary>
    Task<IReadOnlyList<TaskItem>> ItemsAsync(CancellationToken cancellationToken = default);

    Task<TaskRequest> CreateAsync(TaskDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Changes what a person entered (title, type, what's needed, customer, where, items, total).</summary>
    Task EditAsync(string id, TaskDraft draft, CancellationToken cancellationToken = default);

    /// <summary>Moves it to one of its type's statuses, by code (TaskWords.Menu).</summary>
    Task SetStateAsync(string id, string stage, CancellationToken cancellationToken = default);
    Task SetUrgentAsync(string id, bool urgent, CancellationToken cancellationToken = default);
    Task SetDueAsync(string id, DateTime? dueAt, bool hasTime, CancellationToken cancellationToken = default);
    Task AssignAsync(string id, TaskPerson? assignee, CancellationToken cancellationToken = default);

    /// <summary>An internal note for the team ("Called her, she'll pay on Friday"), kept in the task's history.</summary>
    Task PostUpdateAsync(string id, string text, CancellationToken cancellationToken = default);
}
