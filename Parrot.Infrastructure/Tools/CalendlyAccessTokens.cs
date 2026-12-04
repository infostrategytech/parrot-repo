using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Access tokens held in this instance's memory until five minutes before Calendly's two-hour window is up, keyed by
/// connection and revision, so signing in again starts fresh. While one is being fetched, others asking for the same
/// connection wait for it instead of asking Calendly again.
/// </summary>
public sealed class CalendlyAccessTokens(ICalendlyOAuthClient oauth, IToolCredentialProtector protector, IMemoryCache cache) : ICalendlyAccessTokens
{
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(1);

    private static readonly ConcurrentDictionary<string, Lazy<Task<CalendlyAccessToken>>> Fetching = new();

    public async Task<string> GetAsync(ToolConnection connection, CancellationToken ct)
    {
        string key = Key(connection);
        if (cache.TryGetValue(key, out string? held) && held is not null)
        {
            return held;
        }

        Lazy<Task<CalendlyAccessToken>> fetch = Fetching.GetOrAdd(key, _ => new Lazy<Task<CalendlyAccessToken>>(() => RefreshAsync(connection, key)));
        CalendlyAccessToken token = await fetch.Value.WaitAsync(ct);
        return token.Token;
    }

    public void Forget(ToolConnection connection) => cache.Remove(Key(connection));

    private static string Key(ToolConnection connection) => $"tools:calendly-access:{connection.Id:N}:{connection.Revision}";

    private async Task<CalendlyAccessToken> RefreshAsync(ToolConnection connection, string key)
    {
        try
        {
            CalendlyAccessToken token = await oauth.RefreshAsync(protector.Unprotect(connection.RefreshTokenEncrypted!), CancellationToken.None);
            TimeSpan keep = token.Lifetime - Margin;
            cache.Set(key, token.Token, keep < Shortest ? Shortest : keep);
            return token;
        }
        finally
        {
            Fetching.TryRemove(key, out _);
        }
    }
}
