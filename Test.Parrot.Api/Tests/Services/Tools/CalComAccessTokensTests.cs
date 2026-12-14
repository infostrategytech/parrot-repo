using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Cal.com spends a refresh token each time it's used and hands back the next one. Losing the new one would leave the
// connection unusable, so it's saved straight away; and a request holding an older copy of the connection retries
// with the token saved since, rather than calling the connection revoked.
public sealed class CalComAccessTokensTests
{
    private const string Workspace = "ws-mine";

    private readonly FakeCalComOAuthClient _oauth = new();
    private readonly FakeToolCredentialProtector _protector = new();
    private readonly FakeToolConnectionRepository _connections = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly ToolConnection _stored;

    public CalComAccessTokensTests()
    {
        _stored = CalComBookingServiceTests.Connection(Workspace);
        _connections.Connections.Add(_stored);
    }

    [Fact]
    public async Task GetAsync_SavesTheRotatedRefreshTokenAndHoldsTheAccessToken()
    {
        string first = await Tokens().GetAsync(Read(), default);
        string second = await Tokens().GetAsync(Read(), default);

        Assert.Equal(("access-1", "access-1"), (first, second));
        Assert.Equal(["refresh-1"], _oauth.Refreshed);
        Assert.Equal("enc:refresh-2", _stored.RefreshTokenEncrypted);
    }

    [Fact]
    public async Task GetAsync_WithAnOlderCopyOfTheConnection_RetriesWithTheTokenSavedSince()
    {
        ToolConnection stale = Read();
        await Tokens().GetAsync(Read(), default);
        Tokens().Forget(stale);

        string token = await Tokens().GetAsync(stale, default);

        Assert.Equal(["refresh-1", "refresh-1", "refresh-2"], _oauth.Refreshed);
        Assert.Equal("access-3", token);
        Assert.Equal("enc:refresh-4", _stored.RefreshTokenEncrypted);
    }

    [Fact]
    public async Task GetAsync_WhenCalComRevokedTheSavedTokenToo_SaysSo()
    {
        _oauth.Spent.Add("refresh-1");

        await Assert.ThrowsAsync<CalComAccessRevokedException>(() => Tokens().GetAsync(Read(), default));
        Assert.Equal("enc:refresh-1", _stored.RefreshTokenEncrypted);
    }

    [Fact]
    public async Task GetAsync_WhenCalComCantAnswer_KeepsTheStoredTokenAndHoldsNothing()
    {
        _oauth.RefreshFails = new CalComOAuthException("Cal.com answered 503.");

        await Assert.ThrowsAsync<CalComOAuthException>(() => Tokens().GetAsync(Read(), default));
        string token = await Tokens().GetAsync(Read(), default);

        Assert.Equal("access-2", token);
        Assert.Equal("enc:refresh-3", _stored.RefreshTokenEncrypted);
    }

    // What a request reads from the database: its own copy of the row as it was then.
    private ToolConnection Read() => new()
    {
        Id = _stored.Id,
        WorkspaceId = _stored.WorkspaceId,
        ToolId = _stored.ToolId,
        Status = _stored.Status,
        Revision = _stored.Revision,
        RefreshTokenEncrypted = _stored.RefreshTokenEncrypted,
        SettingsJson = _stored.SettingsJson,
    };

    private CalComAccessTokens Tokens() => new(_oauth, _protector, _connections, _cache, new NullAppLogger<CalComAccessTokens>());
}
