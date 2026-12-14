using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Logging;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Cal.com access tokens, held for most of their 30 minutes (AccessTokenCache). Cal.com rotates the refresh token on
/// each refresh, so the new one is saved at once; one refresh at a time per connection keeps two from spending the
/// same token. A request holding an older copy of the connection retries with the token saved since.
/// </summary>
public sealed class CalComAccessTokens(
    ICalComOAuthClient oauth,
    IToolCredentialProtector protector,
    IToolConnectionRepository connections,
    IMemoryCache cache,
    IAppLogger<CalComAccessTokens> logger) : ICalComAccessTokens
{
    private readonly AccessTokenCache _held = new(cache, "cal-com");

    public Task<string> GetAsync(ToolConnection connection, CancellationToken ct) => _held.GetAsync(connection, () => RefreshAsync(connection), ct);

    public void Forget(ToolConnection connection) => _held.Forget(connection);

    // Not the caller's token: a refresh that has started finishes and saves the rotated token even if the caller left.
    private async Task<(string, TimeSpan)> RefreshAsync(ToolConnection connection)
    {
        string used = connection.RefreshTokenEncrypted!;
        CalComGrant grant;
        try
        {
            grant = await oauth.RefreshAsync(protector.Unprotect(used), CancellationToken.None);
        }
        catch (CalComAccessRevokedException)
        {
            // The token read with this connection may already be spent by a refresh that saved its successor.
            ToolConnection? latest = await connections.FindAsync(connection.WorkspaceId, connection.Id, CancellationToken.None);
            if (latest?.RefreshTokenEncrypted is not { } stored || stored == used)
            {
                throw;
            }

            used = stored;
            grant = await oauth.RefreshAsync(protector.Unprotect(stored), CancellationToken.None);
        }

        if (grant.RefreshToken != protector.Unprotect(used)
            && !await connections.TryReplaceRefreshTokenAsync(connection.WorkspaceId, connection.Id, used, protector.Protect(grant.RefreshToken), DateTime.UtcNow, CancellationToken.None))
        {
            // Removed or signed in again meanwhile: that newer state wins, and this access token is still good to use.
            logger.LogWarning("Cal.com refresh token rotated but not saved: the connection changed meanwhile. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}",
                connection.WorkspaceId, connection.Id);
        }

        return (grant.AccessToken, grant.Lifetime);
    }
}
