using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>
/// Access tokens for a connection's Google account, reused for most of their hour so each event isn't a trip to
/// Google's token endpoint. A connection signed in again (a new revision) gets a new one.
/// </summary>
public interface IGoogleAccessTokens
{
    /// <summary>Throws GoogleAccessRevokedException when Google no longer accepts the connection, CryptographicException
    /// when its stored token can't be read, and GoogleOAuthException when Google couldn't answer.</summary>
    Task<string> GetAsync(ToolConnection connection, CancellationToken ct);

    /// <summary>Drops the one held for this connection, after Google refused it.</summary>
    void Forget(ToolConnection connection);
}
