using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Access tokens held in this instance's memory until five minutes before Google's hour is up, keyed by connection and
/// revision, so signing in again starts fresh. While one is being fetched, others asking for the same connection wait
/// for it instead of asking Google again. Each API instance keeps its own: a few extra refreshes across instances cost
/// nothing, and the token never leaves the process.
/// </summary>
public sealed class GoogleAccessTokens(IGoogleOAuthClient oauth, IToolCredentialProtector protector, IMemoryCache cache) : IGoogleAccessTokens
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1);

    // Shared by every request in this instance (the service itself is per request, so its Google client isn't held).
    private static readonly ConcurrentDictionary<string, Lazy<Task<GoogleAccessToken>>> Fetching = new();

    public async Task<string> GetAsync(ToolConnection connection, CancellationToken ct)
    {
        string key = Key(connection);
        if (cache.TryGetValue(key, out string? held) && held is not null)
        {
            ToolMetrics.AccessTokens.Add(1, new KeyValuePair<string, object?>("source", "cache"));
            return held;
        }

        Lazy<Task<GoogleAccessToken>> fetch = Fetching.GetOrAdd(key, _ => new Lazy<Task<GoogleAccessToken>>(() => RefreshAsync(connection, key)));

        // The caller's token only stops this caller waiting: others may be waiting on the same fetch.
        GoogleAccessToken token = await fetch.Value.WaitAsync(ct);
        return token.Token;
    }

    public void Forget(ToolConnection connection) => cache.Remove(Key(connection));

    private static string Key(ToolConnection connection) => $"tools:google-access:{connection.Id:N}:{connection.Revision}";

    // Bounded by the Google client's timeout, so it needs no token of its own. Leaves the table when done, whether it
    // worked or not, so a failure is tried afresh next time.
    private async Task<GoogleAccessToken> RefreshAsync(ToolConnection connection, string key)
    {
        try
        {
            GoogleAccessToken token = await oauth.RefreshAsync(protector.Unprotect(connection.RefreshTokenEncrypted!), CancellationToken.None);
            TimeSpan keep = token.Lifetime - Margin;
            cache.Set(key, token.Token, keep < Shortest ? Shortest : keep);
            ToolMetrics.AccessTokens.Add(1, new KeyValuePair<string, object?>("source", "refreshed"));
            return token;
        }
        finally
        {
            Fetching.TryRemove(key, out _);
        }
    }
}
