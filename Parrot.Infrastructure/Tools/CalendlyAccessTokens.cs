using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Parrot.Infrastructure.Tools;

/// <summary>Calendly access tokens, held for most of Calendly's two hours (AccessTokenCache).</summary>
public sealed class CalendlyAccessTokens(ICalendlyOAuthClient oauth, IToolCredentialProtector protector, IMemoryCache cache) : ICalendlyAccessTokens
{
    private readonly AccessTokenCache _held = new(cache, "calendly");

    public Task<string> GetAsync(ToolConnection connection, CancellationToken ct) => _held.GetAsync(connection, () => RefreshAsync(connection), ct);

    public void Forget(ToolConnection connection) => _held.Forget(connection);

    private async Task<(string, TimeSpan)> RefreshAsync(ToolConnection connection)
    {
        CalendlyAccessToken token = await oauth.RefreshAsync(protector.Unprotect(connection.RefreshTokenEncrypted!), CancellationToken.None);
        return (token.Token, token.Lifetime);
    }
}
