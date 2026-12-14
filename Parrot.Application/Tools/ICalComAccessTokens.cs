using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>
/// Access tokens for a connection's Cal.com account, held for most of their 30 minutes so each booking isn't a trip
/// to Cal.com's token endpoint. Cal.com rotates the refresh token on every refresh; the new one is saved straight away.
/// </summary>
public interface ICalComAccessTokens
{
    /// <summary>Throws CalComAccessRevokedException when Cal.com no longer accepts the connection,
    /// CryptographicException when its stored token can't be read, and CalComOAuthException when Cal.com couldn't answer.</summary>
    Task<string> GetAsync(ToolConnection connection, CancellationToken ct);

    /// <summary>Drops the token held for this connection, after Cal.com refused it.</summary>
    void Forget(ToolConnection connection);
}
