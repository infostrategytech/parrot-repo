using System.Net;
using System.Text.Json;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Customers;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.AppHost;

/// <summary>Read and add customers through the same workspace directory as web.</summary>
public sealed class ApiMobileCustomerDirectory(MobileApiSession api) : ICustomerDirectory
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _creating = new(1, 1);
    // Confirmed successes and ambiguous attempts are kept only as short-lived, per-session write guards.
    // The server does not yet support idempotent creation or phone/email lookup for manually added customers.
    private readonly Dictionary<Guid, DirectoryCustomer?> _attempts = [];
    private readonly Dictionary<(string Platform, string Value), DirectoryCustomer?> _contacts = [];
    private MobileApiSessionData? _forSession;
    public bool Available => api.Current is { } session && CanView(session);
    public bool ProfilesReadOnly => true;
    // Channel-limited teammates can pass the create permission check but cannot re-open a manual contact
    // with no conversation identity. Keep this slice to owners until the API makes visibility consistent.
    public bool CanAdd => api.Current is { } session && IsOwner(session);
    public bool CanImport => CanAdd;
    public bool CanImportDeviceContacts => false;
    public int? ImportRowLimit => 100;
    public bool ImportRequiresContactDetails => true;
    public event Action<string>? Changed { add { } remove { } }

    public Task<DirectoryPage> ListAsync(string workspace, string? search, string? channel, int skip, int take, CancellationToken token) =>
        ReadWithDeadlineAsync(readToken => ListCoreAsync(workspace, search, channel, skip, take, readToken), token);

    private async Task<DirectoryPage> ListCoreAsync(string workspace, string? search, string? channel, int skip, int take, CancellationToken token)
    {
        var session = Scope(workspace);
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, 100);
        var path = $"api/customers?skip={skip}&take={take}";
        if (!string.IsNullOrWhiteSpace(search)) path += $"&search={Uri.EscapeDataString(search.Trim())}";
        if (!string.IsNullOrWhiteSpace(channel)) path += $"&channel={Uri.EscapeDataString(channel)}";
        var page = await GetAsync<CustomerPageDto>(session, path, token);
        var items = page.Items ?? [];
        var reachable = await ReachAsync(session, items.Any(HasIdentities), token);
        // The server's offset counts source rows, not the locally mapped rows.
        var next = (long)skip + items.Count;
        return new([.. items.Where(item => item.Id != Guid.Empty && MatchesVisibleFields(item, reachable, search?.Trim(), channel)).Select(item => Map(item, reachable))],
            Math.Max(0, page.Total), items.Count > 0 && next < page.Total ? (int)next : null);
    }

    public Task<DirectoryCustomer?> ReadAsync(string workspace, string id, CancellationToken token) =>
        ReadWithDeadlineAsync(readToken => ReadCoreAsync(workspace, id, readToken), token);

    private async Task<DirectoryCustomer?> ReadCoreAsync(string workspace, string id, CancellationToken token)
    {
        var session = Scope(workspace);
        if (!Guid.TryParse(id, out var key) || key == Guid.Empty) return null;
        CustomerDto customer;
        try { customer = await GetAsync<CustomerDto>(session, $"api/customers/{key:D}", token); }
        catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        { return null; }
        if (customer.Id != key) throw new HttpRequestException("The service returned a different customer.");
        var reachable = await ReachAsync(session, HasIdentities(customer), token);
        return Map(customer, reachable);
    }

    public Task<DirectoryCustomer?> FindAsync(string workspace, string platform, string handle, CancellationToken token) =>
        FindByIdentityAsync(Scope(workspace), platform, handle, token);

    private async Task<DirectoryCustomer?> FindByIdentityAsync(MobileApiSessionData session, string platform, string handle, CancellationToken token)
    {
        // Web search is only a way to get candidates. An exact, permitted identity is required for the match.
        if (platform == "facebook" || !CustomerWords.Channels.Contains(platform, StringComparer.Ordinal) || MatchKey(platform, handle) is not { } key) return null;
        HashSet<Guid>? reachable = null;
        DirectoryCustomer? found = null;
        for (var skip = 0; ;)
        {
            var page = await GetAsync<CustomerPageDto>(session,
                $"api/customers?skip={skip}&take=50&search={Uri.EscapeDataString(key)}&channel={Uri.EscapeDataString(platform)}", token);
            var items = page.Items ?? [];
            foreach (var item in items.Where(item => item.Id != Guid.Empty && HasIdentities(item)))
            {
                reachable ??= await ReachAsync(session, true, token);
                if (!item.Identities!.Any(identity => identity.Platform == platform && reachable.Contains(identity.ConnectionId)
                    && MatchKey(platform, platform == "whatsapp" ? identity.Sender : identity.Username) == key)) continue;
                if (found is not null && found.Id != item.Id.ToString("D"))
                    throw new InvalidOperationException("More than one customer matches. Check Customers before adding another.");
                found = Map(item, reachable);
            }
            if (items.Count == 0 || (long)skip + items.Count >= page.Total) return found;
            skip += items.Count;
            if (skip >= 250) throw new InvalidOperationException("There are too many matches to check. Search Customers before adding another.");
        }
    }

    public Task<DirectoryCustomer> AddAsync(string workspace, Guid requestId, NewCustomer customer, CancellationToken token) =>
        AddCoreAsync(workspace, requestId, customer, importing: false, token);

    public Task<DirectoryCustomer> AddImportRowAsync(string workspace, Guid requestId, NewCustomer customer, CancellationToken token) =>
        AddCoreAsync(workspace, requestId, customer, importing: true, token);

    public async Task<(IReadOnlySet<string> MatchedPhones, IReadOnlySet<string> MatchedEmails)> CheckImportDuplicatesAsync(
        string workspace, IReadOnlyList<string> phones, IReadOnlyList<string> emails, CancellationToken token)
    {
        if (phones.Count == 0 && emails.Count == 0)
            return (new HashSet<string>(), new HashSet<string>());
        var session = Scope(workspace);
        try
        {
            var response = await api.RequestAsync<CheckDuplicatesResponseDto>(HttpMethod.Post, "api/customers/import-duplicates",
                new { Phones = phones, Emails = emails }, token);
            return (new HashSet<string>(response.MatchedPhones ?? []), new HashSet<string>(response.MatchedEmails ?? []));
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or OperationCanceledException)
        {
            // The check is advisory: if it fails, return empty sets and let save-time backend dedup catch it.
            return (new HashSet<string>(), new HashSet<string>());
        }
    }

    private async Task<DirectoryCustomer> AddCoreAsync(string workspace, Guid requestId, NewCustomer customer, bool importing, CancellationToken token)
    {
        var session = Scope(workspace);
        if (!IsOwner(session)) throw new InvalidOperationException("Only the workspace owner can add customers on mobile right now.");
        if (requestId == Guid.Empty) throw new InvalidOperationException("Open the form again before saving.");
        var name = Clean(customer.Name);
        var email = Clean(customer.Email);
        var handle = Clean(customer.Handle);
        if (name is null || name.Length > 120) throw new InvalidOperationException("Add a name of up to 120 characters.");
        if (email is not null && (email.Length > 200 || !ContactText.IsEmail(email))) throw new InvalidOperationException(ContactText.EmailAdvice);
        if (!CustomerWords.Channels.Contains(customer.Platform, StringComparer.Ordinal) || handle is { Length: > 120 })
            throw new InvalidOperationException("Check the customer’s channel details.");
        var phone = customer.Platform == "whatsapp" ? ContactText.Phone(handle) : null;
        if (phone?.Problem is not null) throw new InvalidOperationException(phone.Advice ?? phone.Problem);
        if (importing && (customer.Platform != "whatsapp" || phone?.Number is null && email is null))
            throw new InvalidOperationException("Add a phone number or email before importing this customer.");
        var providerHandle = phone is null ? handle : null;
        var match = MatchKey(customer.Platform, phone?.Number ?? providerHandle);
        var contact = match is not null ? (customer.Platform, match) : ("manual", $"{name.ToLowerInvariant()}\n{email?.ToLowerInvariant()}");

        await _creating.WaitAsync(token);
        try
        {
            CheckSession(session, token);
            if (!ReferenceEquals(_forSession, session)) { _forSession = session; _attempts.Clear(); _contacts.Clear(); }
            if (_attempts.TryGetValue(requestId, out var known)) return known ?? throw new CustomerWriteUnconfirmedException();
            if (_contacts.TryGetValue(contact, out known))
            {
                if (known is null) throw new CustomerWriteUnconfirmedException();
                if (match is not null || importing) throw new CustomerAlreadyExistsException(known);
            }
            var existing = importing
                ? await ReadWithDeadlineAsync(async readToken =>
                    (match is null ? null : await FindByIdentityAsync(session, customer.Platform, match, readToken))
                    ?? await FindSameNameContactAsync(session, name, phone?.Number, email, readToken), token)
                : match is null ? null : await FindByIdentityAsync(session, customer.Platform, match, token);
            if (existing is not null)
                throw new CustomerAlreadyExistsException(existing);
            CheckSession(session, token);
            CustomerDto result;
            try
            {
                result = await api.RequestAsync<CustomerDto>(HttpMethod.Post, "api/customers", new
                {
                    Name = name, Email = email, Phone = phone?.Number,
                    ChannelPlatform = phone?.Number is not null || providerHandle is not null ? customer.Platform : null,
                    ChannelIdentifier = providerHandle
                }, token);
                if (result.Id == Guid.Empty) throw new HttpRequestException("Customer ID missing from the response.");
            }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("Sign in again before adding a customer."); }
            catch (Exception error) when (error is JsonException or OperationCanceledException ||
                error is HttpRequestException http && (http.StatusCode is null || http.StatusCode == HttpStatusCode.RequestTimeout || (int)http.StatusCode.Value >= 500))
            {
                _attempts[requestId] = null;
                _contacts[contact] = null;
                if (token.IsCancellationRequested) throw;
                throw new CustomerWriteUnconfirmedException();
            }
            var saved = Map(result, new HashSet<Guid>());
            _attempts[requestId] = saved;
            _contacts[contact] = saved;
            CheckSession(session, token);
            return saved;
        }
        finally { _creating.Release(); }
    }

    private async Task<DirectoryCustomer?> FindSameNameContactAsync(MobileApiSessionData session, string name, string? phone, string? email, CancellationToken token)
    {
        // The API cannot search manually saved contact fields. Narrow candidates by name, but never skip on name alone.
        var page = await GetAsync<CustomerPageDto>(session, $"api/customers?skip=0&take=25&search={Uri.EscapeDataString(name)}", token);
        foreach (var item in (page.Items ?? []).Where(item => item.Id != Guid.Empty && string.Equals(Clean(item.Name), name, StringComparison.OrdinalIgnoreCase)))
        {
            CustomerDto detail;
            try { detail = await GetAsync<CustomerDto>(session, $"api/customers/{item.Id:D}", token); }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound) { continue; }
            if (detail.Id != item.Id) throw new HttpRequestException("The service returned a different customer.");
            if ((phone is not null && ContactText.Phone(detail.Phone).Number == phone)
                || (email is not null && string.Equals(Clean(detail.Email), email, StringComparison.OrdinalIgnoreCase)))
                return Map(detail, new HashSet<Guid>());
        }
        return null;
    }

    private static string? MatchKey(string platform, string? value) => Clean(value) is not { } handle ? null
        : platform == "whatsapp" ? ContactText.Phone(handle).Number?.TrimStart('+')
        : Clean(handle.TrimStart('@'))?.ToLowerInvariant();

    private async Task<HashSet<Guid>> ReachAsync(MobileApiSessionData session, bool hasIdentities, CancellationToken token) =>
        hasIdentities
            ? (await GetAsync<List<ConnectionDto>>(session, "api/connections", token)).Select(connection => connection.Id).ToHashSet()
            : [];

    private static bool HasIdentities(CustomerDto customer) => customer.Identities is { Count: > 0 };

    private static bool MatchesVisibleFields(CustomerDto customer, IReadOnlySet<Guid> reachable, string? search, string? channel)
    {
        // The server searches linked identities even when not all of those channels are visible to this member.
        // Do not show a result solely because it matched an inaccessible identifier or channel.
        var identities = (customer.Identities ?? []).Where(identity => reachable.Contains(identity.ConnectionId));
        return (string.IsNullOrWhiteSpace(channel) || identities.Any(identity => identity.Platform == channel))
            && (string.IsNullOrWhiteSpace(search) || (customer.Name?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                || identities.Any(identity => identity.Sender.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (identity.Username?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)));
    }

    private static DirectoryCustomer Map(CustomerDto customer, IReadOnlySet<Guid> reachable)
    {
        var identities = customer.Identities ?? [];
        // GetCustomer can include identities merged from linked profiles on other channels. Only the
        // existing workspace connections endpoint scopes the connection IDs to the signed-in person's access.
        var visible = identities.Where(identity => identity.ConnectionId != Guid.Empty && reachable.Contains(identity.ConnectionId)
            && !string.IsNullOrWhiteSpace(identity.Sender)).ToArray();
        var last = identities.Count == visible.Length ? customer.LastSeenAt : null;
        var latestPlatform = last is not null ? customer.LastSeenChannel : null;
        var channels = visible.OrderByDescending(identity => identity.Platform == customer.LastSeenChannel)
            .Select(identity => new DirectoryChannel(identity.Platform,
                Clean(identity.Username) ?? (identity.Platform == "whatsapp" ? identity.Sender : null),
                new InboxConversationKey(identity.ConnectionId, identity.Sender),
                identity.Platform == latestPlatform ? last : null))
            .DistinctBy(channel => channel.Conversation).ToList();
        // A contact channel entered manually is display-only. It isn't a verified conversation ID.
        if (identities.Count == 0 && Clean(customer.ChannelPlatform) is { } platform)
            channels.Add(new DirectoryChannel(platform, Clean(customer.ChannelIdentifier) ?? (platform == "whatsapp" ? Clean(customer.Phone) : null)));
        return new(customer.Id.ToString("D"), Clean(customer.Name) ?? "Customer", channels, last, customer.CreatedAt)
        {
            Email = Clean(customer.Email), Phone = Clean(customer.Phone),
            ChooseConversation = channels.Count > 1 && channels.Count(channel => channel.LastMessageAt is not null) != 1
        };
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static bool CanView(MobileApiSessionData session) => Allows(session, "conversations.view");
    private static bool IsOwner(MobileApiSessionData session) => string.Equals(session.Role, "Owner", StringComparison.OrdinalIgnoreCase);
    private static bool Allows(MobileApiSessionData session, string permission) => IsOwner(session)
        || session.Permissions.Contains(permission, StringComparer.Ordinal);

    private MobileApiSessionData Scope(string workspace) => api.Current is { } session && session.CurrentWorkspaceId == workspace && CanView(session)
        ? session : throw new InvalidOperationException("You don't have access to customers in this workspace.");

    private async Task<T> GetAsync<T>(MobileApiSessionData session, string path, CancellationToken token)
    {
        CheckSession(session, token);
        try
        {
            var value = await api.RequestAsync<T>(HttpMethod.Get, path, null, token);
            CheckSession(session, token);
            return value;
        }
        catch (Exception error) when (error is JsonException or UnauthorizedAccessException || error is OperationCanceledException && !token.IsCancellationRequested)
        { throw new HttpRequestException("The service couldn't load your customers.", error); }
    }

    private static async Task<T> ReadWithDeadlineAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(ReadTimeout);
        try { return await read(deadline.Token); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            // Slow reads show the existing Try again state; navigating away stays a silent cancellation.
            throw new HttpRequestException("The service took too long to load your customers.", error);
        }
    }

    private void CheckSession(MobileApiSessionData session, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(api.Current, session)) throw new InvalidOperationException("Refresh to load the current workspace.");
    }

    private sealed record CustomerPageDto(List<CustomerDto>? Items, int Total);
    private sealed record CustomerDto(Guid Id, string? Name, List<IdentityDto>? Identities, DateTimeOffset? LastSeenAt,
        string? LastSeenChannel, DateTimeOffset CreatedAt, string? Email, string? Phone, string? ChannelPlatform, string? ChannelIdentifier);
    private sealed record IdentityDto(Guid ConnectionId, string Platform, string Sender, string? Username);
    private sealed record ConnectionDto(Guid Id);
    private sealed record CheckDuplicatesResponseDto(List<string>? MatchedPhones, List<string>? MatchedEmails);
}
