using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Calendly access tokens are reused for most of their two hours, fetched once however many ask at the same time,
// started afresh when the connection signs in again or Calendly refuses one, and a failure is never kept.
public sealed class CalendlyAccessTokensTests
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly SlowCalendly _calendly = new();
    private readonly ToolConnection _connection = new()
    {
        WorkspaceId = "ws-1",
        ToolId = ToolCatalog.Calendly,
        Status = ToolConnectionStatus.Connected,
        RefreshTokenEncrypted = "enc:refresh-1",
        Revision = 3,
    };

    [Fact]
    public async Task GetAsync_TwiceInItsWindow_AsksCalendlyOnceWithTheStoredRefreshToken()
    {
        string first = await Tokens().GetAsync(_connection, default);
        string second = await Tokens().GetAsync(_connection, default);

        Assert.Equal(("access-1", "access-1"), (first, second));
        Assert.Equal(["refresh-1"], _calendly.Refreshed);
    }

    [Fact]
    public async Task GetAsync_ManyAtOnce_ShareOneRefresh()
    {
        _calendly.Gate = new TaskCompletionSource();
        Task<string>[] asking = [.. Enumerable.Range(0, 20).Select(_ => Tokens().GetAsync(_connection, default))];

        _calendly.Gate.SetResult();
        string[] tokens = await Task.WhenAll(asking);

        Assert.Single(tokens.Distinct());
        Assert.Single(_calendly.Refreshed);
    }

    [Fact]
    public async Task GetAsync_AfterSigningInAgain_GetsAFreshToken()
    {
        await Tokens().GetAsync(_connection, default);
        _connection.Revision++;

        string token = await Tokens().GetAsync(_connection, default);

        Assert.Equal("access-2", token);
    }

    [Fact]
    public async Task Forget_MakesTheNextAskRefresh()
    {
        await Tokens().GetAsync(_connection, default);
        Tokens().Forget(_connection);

        string token = await Tokens().GetAsync(_connection, default);

        Assert.Equal("access-2", token);
    }

    [Fact]
    public async Task GetAsync_WhenCalendlyRefuses_KeepsNothingAndTriesAgainNextTime()
    {
        _calendly.Fails = true;
        await Assert.ThrowsAsync<CalendlyAccessRevokedException>(() => Tokens().GetAsync(_connection, default));

        _calendly.Fails = false;
        string token = await Tokens().GetAsync(_connection, default);

        Assert.Equal("access-2", token);
    }

    [Fact]
    public async Task GetAsync_WithAStoredTokenThatCantBeRead_ThrowsWithoutAskingCalendly()
    {
        _connection.RefreshTokenEncrypted = "not-ours";

        await Assert.ThrowsAsync<System.Security.Cryptography.CryptographicException>(() => Tokens().GetAsync(_connection, default));

        Assert.Empty(_calendly.Refreshed);
    }

    private CalendlyAccessTokens Tokens() => new(_calendly, new FakeToolCredentialProtector(), _cache);

    private sealed class SlowCalendly : ICalendlyOAuthClient
    {
        private readonly List<string> _refreshed = [];

        public TaskCompletionSource? Gate { get; set; }

        public bool Fails { get; set; }

        public IReadOnlyList<string> Refreshed
        {
            get
            {
                lock (_refreshed)
                {
                    return [.. _refreshed];
                }
            }
        }

        public async Task<CalendlyAccessToken> RefreshAsync(string refreshToken, CancellationToken ct)
        {
            int n;
            lock (_refreshed)
            {
                _refreshed.Add(refreshToken);
                n = _refreshed.Count;
            }

            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return Fails ? throw new CalendlyAccessRevokedException("invalid_grant") : new CalendlyAccessToken($"access-{n}", TimeSpan.FromHours(2));
        }

        public Task<CalendlyGrant> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct) => throw new NotSupportedException();
    }
}
