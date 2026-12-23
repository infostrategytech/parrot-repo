namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>Portable frontend read model for the useful web customer panel. An adapter must authorise workspace and confirmed links.</summary>
public sealed record InboxCustomerDetails(string? Email, string? Phone, string? Location,
    IReadOnlyList<InboxCustomerTask> Tasks, IReadOnlyList<InboxCustomerProfile> Profiles,
    InboxPlatformLink? PlatformLink = null, bool CanCreateTask = false)
{
    public bool TasksAvailable { get; init; } = true;
    public string? TasksError { get; init; }
}
public sealed record InboxCustomerTask(string Id, string Title, string? Description, string Status, string? AssignedTo)
{
    public string Kind { get; init; } = "Other";
    public InboxAuthorIdentity? RaisedBy { get; init; }
    public DateTimeOffset? RaisedAt { get; init; }
    public string? AssigneeId { get; init; }
    public DateOnly? DueDate { get; init; }
    /// <summary>Due at this time on the due day (the person's own time); without one, by the end of the day.</summary>
    public TimeOnly? DueTime { get; init; }
    public bool Urgent { get; init; }
    public string? Address { get; init; }
    public IReadOnlyList<InboxTaskLine> Lines { get; init; } = [];
    public decimal? Total { get; init; }
    public string? CurrencyCode { get; init; }
    public IReadOnlyList<InboxTaskUpdate> Updates { get; init; } = [];
    public bool CanManage { get; init; }
    public int Revision { get; init; } = 1;

    /// <summary>The payment on it, as the web shows it (designer, 2 December 2026); null when nothing's known.</summary>
    public InboxTaskPayment? Payment { get; init; }

    /// <summary>A quote's last day, optional; a sent quote past it reads Expired.</summary>
    public DateOnly? ValidUntil { get; init; }

    /// <summary>The exact end of a live quote's validity, as stored by the server.</summary>
    public DateTimeOffset? ValidUntilAt { get; init; }
}

/// <summary>
/// A task's payment, as the web's TaskPayment: Paid or ToCheck (confirmed by the wallet through a yára checkout, with
/// what identifies it there), PayOnDelivery (owed until a person says it was paid) or Collected (paid on delivery).
/// </summary>
/// After a deposit, Rest is what's still to pay (0 once it's paid), due by RestDueAt, and RestRequestedAt is when the
/// customer was asked for it.
public sealed record InboxTaskPayment(string State, decimal Amount, DateTimeOffset? PaidAt = null, string? Reference = null,
    string? TransactionId = null, string? Problem = null, string? TransactionUrl = null, string? CollectedBy = null,
    string? CurrencyCode = null, Guid? OrderId = null, decimal? Rest = null, DateTimeOffset? RestDueAt = null, DateTimeOffset? RestRequestedAt = null,
    DateTimeOffset? CollectRemindedAt = null)
{
    public const string Paid = "Paid", ToCheck = "ToCheck", PayOnDelivery = "PayOnDelivery", Collected = "Collected";

    /// <summary>A deposit paid, with the rest still to come.</summary>
    public bool IsDeposit => State == Paid && Rest is > 0;

    /// <summary>A deposit whose rest was due before now.</summary>
    public bool RestLate(DateTimeOffset now) => IsDeposit && RestDueAt < now;

    /// <summary>The deposit's word, as the web's task row says it.</summary>
    public string DepositWord(DateTimeOffset now) => RestLate(now) ? "Rest overdue" : RestRequestedAt is null ? "Deposit paid" : "Rest requested";
}
/// <summary>Only server-confirmed profiles for THIS customer, not the business's connected accounts or a name match.</summary>
public sealed record InboxCustomerProfile(InboxConversationKey Conversation, string Channel, string Label);
public sealed record InboxCustomerMedia(InboxChatMessage Message, InboxMediaAttachment File);
public sealed record InboxCustomerMediaPage(IReadOnlyList<InboxCustomerMedia> Items, string? NextBefore);
public interface IInboxCustomerData
{
    Task<InboxCustomerDetails> ReadAsync(string workspace, InboxConversationKey key, CancellationToken token);
    Task<InboxCustomerMediaPage> MediaAsync(string workspace, InboxConversationKey key, string? before, CancellationToken token);
}
public sealed class UnavailableInboxCustomerData : IInboxCustomerData
{
    public Task<InboxCustomerDetails> ReadAsync(string workspace, InboxConversationKey key, CancellationToken token) =>
        throw new InvalidOperationException("Customer details aren't connected on this device yet.");
    public Task<InboxCustomerMediaPage> MediaAsync(string workspace, InboxConversationKey key, string? before, CancellationToken token) =>
        throw new InvalidOperationException("Customer media isn't connected on this device yet.");
}
