using Parrot.Application.Audit;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Customers;

public sealed class CustomerService(ICustomerRepository repository, IAuditTrail? audit = null)
{
    /// <summary>
    /// Records or refreshes a customer from an inbound message. Safe to call on
    /// every message: a repeat for the same sender updates their last-seen time
    /// and name; it does not create a second customer row.
    /// </summary>
    public Task UpsertFromMessageAsync(
        string ownerUserId,
        MessagingPlatform platform,
        Guid connectionId,
        string sender,
        string? name,
        string? username,
        DateTime seenAt,
        CancellationToken ct) =>
        repository.UpsertAsync(
            ownerUserId,
            connectionId,
            platform.ToString().ToLowerInvariant(),
            sender,
            name is { Length: > 0 } ? name : sender,
            username,
            seenAt,
            ct);

    public async Task<CustomerPageResponse> ListAsync(
        string ownerUserId,
        string? search,
        string? stage,
        string? channel,
        int skip,
        int take,
        CancellationToken ct,
        CustomerReach? reach = null)
    {
        (List<Customer> items, int total) = await repository.ListAsync(ownerUserId, search, stage, channel, skip, take, reach, ct);
        return new CustomerPageResponse([.. items.Select(c => ToListItem(c, reach))], total);
    }

    /// <param name="reach">
    /// For a team member limited to some channels: a customer outside it is not found. Null is every channel.
    /// </param>
    public async Task<CustomerDetailResponse> GetAsync(string ownerUserId, Guid id, CancellationToken ct, CustomerReach? reach = null) =>
        ToDetail(await FindReachableAsync(ownerUserId, id, reach, ct), reach);

    // Outside the caller's reach looks exactly like missing.
    private async Task<Customer> FindReachableAsync(string ownerUserId, Guid id, CustomerReach? reach, CancellationToken ct)
    {
        Customer? customer = await repository.FindAsync(ownerUserId, id, ct);
        if (customer is null || reach is not null && !reach.Reaches(customer))
            throw new NotFoundException("Customer not found.");
        return customer;
    }

    // The same as the largest import the apps allow.
    private const int MaxImportCheck = 1000;

    private static readonly string[] ValidStages = ["New Lead", "Interested", "Customer", "Vip"];
    public static readonly string[] ValidTags = ["Business", "Consumer", "New client", "Returning client", "VIP", "VVIP"];

    public async Task<CustomerDetailResponse> CreateAsync(string ownerUserId, CreateCustomerRequest request, CancellationToken ct)
    {
        List<string> errors = [];
        if (string.IsNullOrWhiteSpace(request.Name)) errors.Add("Name is required.");
        else if (request.Name.Length > 256) errors.Add("Name must be 256 characters or fewer.");

        string stage = string.IsNullOrWhiteSpace(request.Stage) ? "Customer" : request.Stage;
        if (!ValidStages.Contains(stage)) errors.Add("Stage is not valid.");

        List<string> tags = NormalizeTags(request.Tags, errors);

        if (errors.Count > 0) throw new ValidationException(errors);

        string? phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        string? email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();

        List<string> checkPhones = phone is not null ? [phone.Replace("+", "")] : [];
        List<string> checkEmails = email is not null ? [email.ToLowerInvariant()] : [];
        if (checkPhones.Count > 0 || checkEmails.Count > 0)
        {
            (IReadOnlySet<string> matchedPhones, IReadOnlySet<string> matchedEmails) =
                await repository.FindMatchingContactsAsync(ownerUserId, checkPhones, checkEmails, ct);
            if (matchedPhones.Count > 0)
                throw new ConflictException("A customer with this phone number is already in your list.");
            if (matchedEmails.Count > 0)
                throw new ConflictException("A customer with this email is already in your list.");
        }

        Customer customer = new()
        {
            WorkspaceId = ownerUserId,
            Name = request.Name.Trim(),
            Email = email,
            Phone = phone,
            ChannelPlatform = string.IsNullOrWhiteSpace(request.ChannelPlatform) ? null : request.ChannelPlatform.Trim(),
            ChannelIdentifier = string.IsNullOrWhiteSpace(request.ChannelIdentifier) ? null : request.ChannelIdentifier.Trim(),
            Stage = stage,
            Tags = tags,
            CreatedAt = DateTime.UtcNow,
        };
        await repository.CreateAsync(customer, ct);
        await AuditAsync(ownerUserId, AuditActions.CustomerAdded, customer.Name, ct);
        return ToDetail(customer);
    }

    public async Task<CheckImportDuplicatesResponse> CheckImportDuplicatesAsync(
        string ownerUserId, CheckImportDuplicatesRequest request, CancellationToken ct)
    {
        List<string> phones = [.. (request.Phones ?? []).Select(p => p.Replace("+", "").Trim()).Where(p => p.Length > 0).Distinct()];
        List<string> emails = [.. (request.Emails ?? []).Select(e => e.ToLowerInvariant().Trim()).Where(e => e.Length > 0).Distinct()];
        if (phones.Count > MaxImportCheck || emails.Count > MaxImportCheck)
            throw new ValidationException($"Check up to {MaxImportCheck:N0} phone numbers and {MaxImportCheck:N0} emails at a time.");

        if (phones.Count == 0 && emails.Count == 0)
            return new CheckImportDuplicatesResponse(new HashSet<string>(), new HashSet<string>());

        (IReadOnlySet<string> matchedPhones, IReadOnlySet<string> matchedEmails) =
            await repository.FindMatchingContactsAsync(ownerUserId, phones, emails, ct);
        return new CheckImportDuplicatesResponse(matchedPhones, matchedEmails);
    }

    public async Task<CustomerDetailResponse> UpdateStageAsync(
        string ownerUserId, Guid id, string stage, CancellationToken ct, CustomerReach? reach = null)
    {
        if (!ValidStages.Contains(stage)) throw new ValidationException("Stage is not valid.");
        if (reach is not null) await FindReachableAsync(ownerUserId, id, reach, ct);
        Customer? customer = await repository.UpdateStageAsync(ownerUserId, id, stage, ct);
        if (customer is null) throw new NotFoundException("Customer not found.");
        return ToDetail(customer, reach);
    }

    public async Task<CustomerDetailResponse> UpdateTagsAsync(
        string ownerUserId, Guid id, List<string> tags, CancellationToken ct, CustomerReach? reach = null)
    {
        List<string> errors = [];
        List<string> normalized = NormalizeTags(tags, errors);
        if (errors.Count > 0) throw new ValidationException(errors);
        if (reach is not null) await FindReachableAsync(ownerUserId, id, reach, ct);
        Customer? customer = await repository.UpdateTagsAsync(ownerUserId, id, normalized, ct);
        if (customer is null) throw new NotFoundException("Customer not found.");
        return ToDetail(customer, reach);
    }

    // Deduplicates case-insensitively, normalises to canonical casing, and
    // validates that every tag is one of the fixed ValidTags options.
    private static List<string> NormalizeTags(List<string>? raw, List<string> errors)
    {
        List<string> deduped = [.. (raw ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (deduped.Any(t => !ValidTags.Contains(t, StringComparer.OrdinalIgnoreCase)))
        {
            errors.Add("One or more tags are not valid.");
            return deduped;
        }
        return [.. deduped.Select(t => ValidTags.First(v => v.Equals(t, StringComparison.OrdinalIgnoreCase)))];
    }

    private static CustomerListItemResponse ToListItem(Customer c, CustomerReach? reach)
    {
        bool seesActivity = reach is null || reach.SeesLatestActivity(c);
        return new(c.Id, c.Name, c.Stage, c.Tags, VisibleIdentities(c, reach),
            seesActivity ? c.LastSeenAt : null, seesActivity ? c.LastSeenChannel : null, c.CreatedAt);
    }

    public async Task<CustomerDetailResponse> UpdateChannelIdentifierAsync(
        string ownerUserId, Guid id, string? channelPlatform, string? channelIdentifier, CancellationToken ct, CustomerReach? reach = null)
    {
        // The platform decides who sees a customer who hasn't written yet, so it is checked before it changes.
        if (reach is not null) await FindReachableAsync(ownerUserId, id, reach, ct);
        Customer? customer = await repository.UpdateChannelIdentifierAsync(ownerUserId, id, channelPlatform, channelIdentifier, ct);
        if (customer is null) throw new NotFoundException("Customer not found.");
        return ToDetail(customer, reach);
    }

    // A channel-limited person sees only the identities and activity on their channels.
    private static CustomerDetailResponse ToDetail(Customer c, CustomerReach? reach = null)
    {
        bool seesActivity = reach is null || reach.SeesLatestActivity(c);
        return new(c.Id, c.Name, c.Email, c.Stage, c.Tags, VisibleIdentities(c, reach),
            seesActivity ? c.LastSeenAt : null, seesActivity ? c.LastSeenChannel : null, c.CreatedAt,
            c.Phone, c.ChannelPlatform, c.ChannelIdentifier);
    }

    private static List<CustomerIdentityResponse> VisibleIdentities(Customer c, CustomerReach? reach) =>
        [.. c.Identities.Where(i => reach is null || reach.Reaches(i)).Select(ToIdentityResponse)];

    // ── Profile links ────────────────────────────────────────────────────

    public async Task<LinkedCustomerProfileResponse> GetLinksAsync(
        string ownerUserId, Guid id, CancellationToken ct, CustomerReach? reach = null)
    {
        (Customer Primary, List<CustomerLink> Links)? result = await repository.GetLinksAsync(ownerUserId, id, ct);
        if (result is null || reach is not null && !reach.Reaches(result.Value.Primary))
            throw new NotFoundException("Customer not found.");
        List<CustomerLink> links = reach is null
            ? result.Value.Links
            : [.. result.Value.Links.Where(l => reach.Reaches(l.LinkedCustomer))];
        return ToLinkedProfile(result.Value.Primary, links, reach);
    }

    public async Task<CustomerLinkLookupResponse> FindByIdentityAsync(
        string ownerUserId, Guid connectionId, string sender, CancellationToken ct, CustomerReach? reach = null)
    {
        // A conversation on a connection outside reach answers like one with no customer yet.
        if (reach is not null && !reach.Connections.Contains(connectionId)) return new CustomerLinkLookupResponse(null);
        (Customer Primary, List<CustomerLink> Links)? result = await repository.FindByIdentityAsync(ownerUserId, connectionId, sender, ct);
        if (result is null) return new CustomerLinkLookupResponse(null);
        List<CustomerLink> links = reach is null
            ? result.Value.Links
            : [.. result.Value.Links.Where(l => reach.Reaches(l.LinkedCustomer))];
        return new CustomerLinkLookupResponse(ToLinkedProfile(result.Value.Primary, links, reach));
    }

    public async Task<LinkedCustomerProfileResponse> LinkAsync(
        string ownerUserId, Guid primaryId, Guid linkedId, CancellationToken ct, CustomerReach? reach = null)
    {
        if (primaryId == linkedId) throw new ValidationException("A customer cannot be linked to itself.");

        if (reach is not null)
        {
            await FindReachableAsync(ownerUserId, primaryId, reach, ct);
            await FindReachableAsync(ownerUserId, linkedId, reach, ct);
        }

        (Customer Primary, List<CustomerLink> Links) result = await repository.LinkAsync(ownerUserId, primaryId, linkedId, ct);
        if (result.Links.FirstOrDefault(l => l.LinkedCustomerId == linkedId)?.LinkedCustomer is { } linked)
        {
            await AuditAsync(ownerUserId, AuditActions.CustomersMerged, $"{linked.Name} into {result.Primary.Name}", ct);
        }

        return ToLinkedProfile(result.Primary, result.Links, reach);
    }

    public async Task<LinkedCustomerProfileResponse> UnlinkAsync(
        string ownerUserId, Guid primaryId, Guid linkId, CancellationToken ct, CustomerReach? reach = null)
    {
        // Loaded for the reach check and to name who is separated before the link goes.
        string? separated = null;
        (Customer Primary, List<CustomerLink> Links)? before = reach is not null || audit is not null
            ? await repository.GetLinksAsync(ownerUserId, primaryId, ct)
            : null;

        if (reach is not null)
        {
            if (!before.HasValue || !reach.Reaches(before.Value.Primary))
                throw new NotFoundException("Customer not found.");
            CustomerLink? targetLink = before.Value.Links.FirstOrDefault(l => l.Id == linkId);
            if (targetLink is not null && !reach.Reaches(targetLink.LinkedCustomer))
                throw new NotFoundException("Customer not found.");
        }

        if (audit is not null && before.HasValue)
            separated = before.Value.Links.FirstOrDefault(l => l.Id == linkId)?.LinkedCustomer?.Name;

        (Customer Primary, List<CustomerLink> Links) result = await repository.UnlinkAsync(ownerUserId, primaryId, linkId, ct);
        if (separated is not null)
            await AuditAsync(ownerUserId, AuditActions.CustomersSeparated, $"{separated} from {result.Primary.Name}", ct);

        return ToLinkedProfile(result.Primary, result.Links, reach);
    }

    // By whoever is signed in, in the workspace the customers belong to (what callers pass as ownerUserId).
    private Task AuditAsync(string workspaceId, string action, string subject, CancellationToken ct) =>
        audit?.RecordWorkspaceChangeAsync(workspaceId, action, subject, ct: ct) ?? Task.CompletedTask;

    private static LinkedCustomerProfileResponse ToLinkedProfile(Customer primary, List<CustomerLink> links, CustomerReach? reach)
    {
        // The primary's Identities already include the linked customers' identities (merged by the repository).
        CustomerDetailResponse primaryDetail = ToDetail(primary, reach);
        List<CustomerLinkResponse> linkResponses = [.. links.Select(l =>
            new CustomerLinkResponse(l.Id, ToDetail(l.LinkedCustomer, reach), l.LinkedAt))];
        return new LinkedCustomerProfileResponse(primaryDetail, linkResponses);
    }

    private static CustomerIdentityResponse ToIdentityResponse(CustomerIdentity i) =>
        new(i.Id, i.ConnectionId, i.Platform, i.Sender, i.Username, i.LinkedAt);
}
