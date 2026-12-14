using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Caching.Memory;
using Parrot.Domain.Entities;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// A tool's access tokens, held in this instance's memory until five minutes before they expire, keyed by connection
/// and revision, so signing in again starts fresh. While one is being fetched, others asking for the same connection
/// wait for it instead of asking the provider again: providers that rotate refresh tokens need that, and the rest
/// are spared the extra calls. Each API instance keeps its own; the token never leaves the process. Each tool's class
/// supplies only how to refresh.
/// </summary>
public sealed class AccessTokenCache(IMemoryCache cache, string tool, Counter<long>? sources = null)
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1);

    // Shared by every request in this instance (the tools' token classes are per request). Keys carry the tool.
    private static readonly ConcurrentDictionary<string, Lazy<Task<string>>> Fetching = new();

    /// <summary>The held token, or a fresh one from refresh. Refresh is given no cancellation token: once started it
    /// finishes (and keeps what it got) even if the caller leaves, since others may be waiting on it.</summary>
    public async Task<string> GetAsync(ToolConnection connection, Func<Task<(string Token, TimeSpan Lifetime)>> refresh, CancellationToken ct)
    {
        string key = Key(connection);
        if (cache.TryGetValue(key, out string? held) && held is not null)
        {
            sources?.Add(1, new KeyValuePair<string, object?>("source", "cache"));
            return held;
        }

        Lazy<Task<string>> fetch = Fetching.GetOrAdd(key, _ => new Lazy<Task<string>>(() => RefreshAsync(key, refresh)));

        // The caller's token only stops this caller waiting: others may be waiting on the same fetch.
        return await fetch.Value.WaitAsync(ct);
    }

    public void Forget(ToolConnection connection) => cache.Remove(Key(connection));

    private string Key(ToolConnection connection) => $"tools:{tool}-access:{connection.Id:N}:{connection.Revision}";

    // Leaves the table when done, whether it worked or not, so a failure is tried afresh next time.
    private async Task<string> RefreshAsync(string key, Func<Task<(string Token, TimeSpan Lifetime)>> refresh)
    {
        try
        {
            (string token, TimeSpan lifetime) = await refresh();
            TimeSpan keep = lifetime - Margin;
            cache.Set(key, token, keep < Shortest ? Shortest : keep);
            sources?.Add(1, new KeyValuePair<string, object?>("source", "refreshed"));
            return token;
        }
        finally
        {
            Fetching.TryRemove(key, out _);
        }
    }
}
