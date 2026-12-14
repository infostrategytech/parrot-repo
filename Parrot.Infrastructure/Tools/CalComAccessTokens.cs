using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Logging;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Access tokens held in this instance's memory until five minutes before they expire, keyed by connection and
/// revision, so signing in again starts fresh. While one is being fetched, others asking for the same connection wait
/// for it instead of asking Cal.com again: Cal.com rotates the refresh token on each refresh, and two refreshes at once
/// could leave the one saved already spent. Single-flight is per instance; the API runs as one.
/// </summary>
public sealed class CalComAccessTokens(
    ICalComOAuthClient oauth,
    IToolCredentialProtector protector,
    IToolConnectionRepository connections,
    IMemoryCache cache,
    IAppLogger<CalComAccessTokens> logger) : ICalComAccessTokens
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1);

    private static readonly ConcurrentDictionary<string, Lazy<Task<CalComGrant>>> Fetching = new();

    public async Task<string> GetAsync(ToolConnection connection, CancellationToken ct)
    {
        string key = Key(connection);
        if (cache.TryGetValue(key, out string? held) && held is not null)
        {
            return held;
        }

        Lazy<Task<CalComGrant>> fetch = Fetching.GetOrAdd(key, _ => new Lazy<Task<CalComGrant>>(() => RefreshAsync(connection, key)));
        CalComGrant grant = await fetch.Value.WaitAsync(ct);
        return grant.AccessToken;
    }

    public void Forget(ToolConnection connection) => cache.Remove(Key(connection));

    private static string Key(ToolConnection connection) => $"tools:cal-com-access:{connection.Id:N}:{connection.Revision}";

    // Not the caller's token: a refresh that has started finishes and saves the rotated token even if the caller left.
    private async Task<CalComGrant> RefreshAsync(ToolConnection connection, string key)
    {
        try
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

            TimeSpan keep = grant.Lifetime - Margin;
            cache.Set(key, grant.AccessToken, keep < Shortest ? Shortest : keep);
            return grant;
        }
        finally
        {
            Fetching.TryRemove(key, out _);
        }
    }
}
