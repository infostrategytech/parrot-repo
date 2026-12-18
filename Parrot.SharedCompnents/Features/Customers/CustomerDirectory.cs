using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.SharedComponents.Features.Customers;

/// <summary>
/// Where a customer messages the business: the channel, how they appear there (a number or a username), and their
/// conversation when they've written. Someone added by hand has a channel with no conversation yet.
/// </summary>
public sealed record DirectoryChannel(string Platform, string? Handle, InboxConversationKey? Conversation = null, DateTimeOffset? LastMessageAt = null);

/// <summary>
/// One customer as the Customers list shows them (the web's customers API: name, identities, last seen, created).
/// Email and phone are their details; AddedByHand marks someone added or imported rather than someone who wrote first.
/// </summary>
public sealed record DirectoryCustomer(string Id, string Name, IReadOnlyList<DirectoryChannel> Channels, DateTimeOffset? LastMessageAt, DateTimeOffset AddedAt)
{
    public string? Email { get; init; }
    public string? Phone { get; init; }
    public bool AddedByHand { get; init; }
    /// <summary>Some profiles have several confirmed conversations but no unique most recent one.</summary>
    public bool ChooseConversation { get; init; }

    /// <summary>Where they wrote last: the conversation that opens first.</summary>
    public DirectoryChannel? Primary => ChooseConversation ? null : Channels.Where(channel => channel.Conversation is not null)
        .OrderByDescending(channel => channel.LastMessageAt ?? DateTimeOffset.MinValue).FirstOrDefault();

    /// <summary>The same colour as their Inbox avatar: keyed by their conversation, or by the customer for someone without one.</summary>
    public string Seed => Primary?.Conversation is { } key ? $"{key.ConnectionId}:{key.Sender}" : Id;

    /// <summary>How to tell two people with one name apart (the web's row): where they wrote last, as that channel shows them.</summary>
    public string? Handle => (Primary ?? Channels.FirstOrDefault())?.Handle is { Length: > 0 } handle && handle != Name ? handle : null;

    /// <summary>Each channel once, where they wrote last first.</summary>
    public IReadOnlyList<string> Platforms => Channels.OrderByDescending(channel => channel.LastMessageAt ?? DateTimeOffset.MinValue)
        .Select(channel => channel.Platform).Distinct().ToArray();
}

public sealed record DirectoryPage(IReadOnlyList<DirectoryCustomer> Items, int Total, int? NextSkip);

/// <summary>
/// Someone added by hand (the web's Add customer): their name, where they message you, their number (WhatsApp, saved
/// with the country code) or username, and an optional email.
/// </summary>
public sealed record NewCustomer(string Name, string Platform, string? Handle, string? Email);

public sealed class CustomerAlreadyExistsException(DirectoryCustomer customer) : InvalidOperationException("This is already a customer.")
{
    public DirectoryCustomer Customer { get; } = customer;
}

public sealed class CustomerWriteUnconfirmedException() : InvalidOperationException("We couldn’t confirm whether this customer was added. Check Customers before adding them again.");

/// <summary>
/// The phone's Customers directory: the web's customers API (list with search and channel, one customer, add, and the
/// "already messages you" check), behind one boundary for real and demo data.
/// </summary>
public interface ICustomerDirectory
{
    bool Available { get; }
    bool ProfilesReadOnly => !Available;
    bool CanAdd => Available && !ProfilesReadOnly;
    bool CanImport => CanAdd;
    bool CanImportDeviceContacts => CanImport;
    int? ImportRowLimit => null;
    bool ImportRequiresContactDetails => false;
    /// <summary>A customer was added, or someone wrote again (the list moves them up).</summary>
    event Action<string>? Changed;
    Task<DirectoryPage> ListAsync(string workspace, string? search, string? channel, int skip, int take, CancellationToken token);
    /// <summary>Null when they're not in this workspace (any more).</summary>
    Task<DirectoryCustomer?> ReadAsync(string workspace, string id, CancellationToken token);
    /// <summary>Someone who already messages the business from this number or username on this channel.</summary>
    Task<DirectoryCustomer?> FindAsync(string workspace, string platform, string handle, CancellationToken token);
    /// <summary>A request ID identifies one attempt in this app session; an uncertain outcome must not be replayed.</summary>
    Task<DirectoryCustomer> AddAsync(string workspace, Guid requestId, NewCustomer customer, CancellationToken token);
    Task<DirectoryCustomer> AddImportRowAsync(string workspace, Guid requestId, NewCustomer customer, CancellationToken token) =>
        AddAsync(workspace, requestId, customer, token);

    /// <summary>
    /// Returns which of the supplied phones (digit-only, no <c>+</c>) and emails (lowercase) are already
    /// held by a customer in this workspace. Used during import review to flag rows before saving.
    /// Returns empty sets when the check is unavailable.
    /// </summary>
    Task<(IReadOnlySet<string> MatchedPhones, IReadOnlySet<string> MatchedEmails)> CheckImportDuplicatesAsync(
        string workspace, IReadOnlyList<string> phones, IReadOnlyList<string> emails, CancellationToken token) =>
        Task.FromResult<(IReadOnlySet<string>, IReadOnlySet<string>)>((new HashSet<string>(), new HashSet<string>()));
}

public sealed class UnavailableCustomerDirectory : ICustomerDirectory
{
    private static InvalidOperationException Missing() => new("Customers aren't connected on this device yet.");
    public bool Available => false;
    public event Action<string>? Changed { add { } remove { } }
    public Task<DirectoryPage> ListAsync(string workspace, string? search, string? channel, int skip, int take, CancellationToken token) => throw Missing();
    public Task<DirectoryCustomer?> ReadAsync(string workspace, string id, CancellationToken token) => throw Missing();
    public Task<DirectoryCustomer?> FindAsync(string workspace, string platform, string handle, CancellationToken token) => Task.FromResult<DirectoryCustomer?>(null);
    public Task<DirectoryCustomer> AddAsync(string workspace, Guid requestId, NewCustomer customer, CancellationToken token) => throw Missing();
}

/// <summary>The words Customers uses, kept in one place for the list, the customer's page and Add customer.</summary>
public static class CustomerWords
{
    public static readonly IReadOnlyList<string> Channels = ["whatsapp", "instagram", "facebook", "tiktok"];

    /// <summary>The web's Customers calls Facebook "Messenger".</summary>
    public static string Channel(string? platform) => platform switch
    {
        "whatsapp" => "WhatsApp", "instagram" => "Instagram", "facebook" => "Messenger", "tiktok" => "TikTok", _ => "Messages"
    };

    public static string HandleLabel(string platform) => platform switch
    {
        "instagram" => "Instagram username (optional)",
        "facebook" => "Facebook profile link (optional)",
        "tiktok" => "TikTok username (optional)",
        _ => "How they appear there (optional)",
    };

    public static string? HandleHint(string platform) => platform switch
    {
        "instagram" or "tiktok" => "Such as @adireLagos.",
        "facebook" => "Such as facebook.com/adire.lagos.",
        _ => null,
    };

    /// <summary>
    /// When they last wrote, in plain words (designer, 23 November 2026: "9m ago" alone wasn't clear): the row says
    /// "Last message 9 min ago", as the web's Last message column with its heading.
    /// </summary>
    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var gap = now - at;
        if (gap < TimeSpan.FromMinutes(1)) return "just now";
        if (gap < TimeSpan.FromHours(1)) return $"{(int)gap.TotalMinutes} min ago";
        if (gap < TimeSpan.FromHours(24)) return (int)gap.TotalHours == 1 ? "1 hour ago" : $"{(int)gap.TotalHours} hours ago";
        var days = (now.ToLocalTime().Date - at.ToLocalTime().Date).Days;
        if (days <= 1) return "yesterday";
        if (days < 7) return $"{days} days ago";
        return "on " + at.ToLocalTime().ToString(at.ToLocalTime().Year == now.ToLocalTime().Year ? "d MMM" : "d MMM yyyy");
    }

    public static string LastMessage(DateTimeOffset? at, DateTimeOffset now) => at is { } when ? $"Last message {Ago(when, now)}" : "No messages yet";
}
