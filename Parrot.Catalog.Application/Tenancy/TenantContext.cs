namespace Parrot.Catalog.Application.Tenancy;

/// <summary>
/// Who is acting and for which tenant, as read from the verified token. The only
/// writer is the authentication middleware; nothing downstream may change it, and
/// nothing may fill it from a request body or an LLM argument (ADR-003).
/// </summary>
public interface ITenantContext
{
    bool IsSet { get; }

    Guid TenantId { get; }

    /// <summary>The account that owns the workspace, from the token's owner_id claim. Null when the token has none.</summary>
    string? OwnerId { get; }

    string Actor { get; }

    string RequestId { get; }

    IReadOnlySet<string> Scopes { get; }

    bool HasScope(string scope);

    /// <summary>Where the request came from, as it says (X-Yara-Client): web, mobile or unknown. Only for the activity log; never trusted for access.</summary>
    string Client => "unknown";

    /// <summary>The device's name, as the request says (X-Yara-Device). Only for the activity log.</summary>
    string? Device => null;

    /// <summary>
    /// The import this save is part of (X-Yara-Import), with where its items came from (X-Yara-Import-Source), so the
    /// activity log can show the lot as one import. Null when it's a save of its own. Only for the activity log.
    /// </summary>
    (Guid Id, string Source)? Import => null;
}

public sealed class TenantContext : ITenantContext
{
    private Guid _tenantId;

    public bool IsSet { get; private set; }

    public Guid TenantId => IsSet ? _tenantId : throw new InvalidOperationException("Tenant context has not been established for this request.");

    public string? OwnerId { get; private set; }

    public string Actor { get; private set; } = string.Empty;

    public string RequestId { get; private set; } = string.Empty;

    public IReadOnlySet<string> Scopes { get; private set; } = new HashSet<string>(StringComparer.Ordinal);

    public bool HasScope(string scope) => Scopes.Contains(scope);

    public string Client { get; private set; } = "unknown";

    public string? Device { get; private set; }

    public (Guid Id, string Source)? Import { get; private set; }

    /// <summary>What the request says about the import it's part of; an id that isn't one is no import.</summary>
    public void DescribeImport(string? id, string? source)
    {
        if (!Guid.TryParse(id, out Guid parsed) || parsed == Guid.Empty)
        {
            Import = null;
            return;
        }

        string? said = source?.Trim();
        Import = (parsed, string.IsNullOrEmpty(said) ? "an import" : new string(said.Where(c => !char.IsControl(c)).Take(80).ToArray()));
    }

    /// <summary>What the request says about the app it came from. web and mobile are kept; anything else is unknown.</summary>
    public void DescribeOrigin(string? client, string? device)
    {
        Client = client is "web" or "mobile" ? client : "unknown";
        string? name = device?.Trim();
        Device = string.IsNullOrEmpty(name) ? null : new string(name.Where(c => !char.IsControl(c)).Take(120).ToArray());
    }

    public void Establish(Guid tenantId, string actor, IEnumerable<string> scopes, string requestId, string? ownerId = null)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        _tenantId = tenantId;
        OwnerId = string.IsNullOrWhiteSpace(ownerId) ? null : ownerId.Trim();
        Actor = actor;
        RequestId = requestId;
        Scopes = new HashSet<string>(scopes, StringComparer.Ordinal);
        IsSet = true;
    }
}
