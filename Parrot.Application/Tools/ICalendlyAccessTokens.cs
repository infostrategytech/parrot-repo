using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>
/// Access tokens for a connection's Calendly account, cached for most of their lifetime so each booking link
/// request isn't a trip to Calendly's token endpoint. A connection signed in again (new revision) gets a new one.
/// </summary>
public interface ICalendlyAccessTokens
{
    /// <summary>Throws CalendlyAccessRevokedException when Calendly no longer accepts the connection,
    /// CryptographicException when its stored token can't be read, and CalendlyOAuthException when Calendly
    /// couldn't answer.</summary>
    Task<string> GetAsync(ToolConnection connection, CancellationToken ct);

    /// <summary>Drops the token held for this connection, after Calendly refused it.</summary>
    void Forget(ToolConnection connection);
}
