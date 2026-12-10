using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Logging;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Tools;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Access tokens are reused for most of their hour, fetched once however many ask at the same time, started afresh when
// the connection signs in again or Google refuses one, and a failure is never kept.
public sealed class GoogleAccessTokensTests
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly SlowGoogle _google = new();
    private readonly RecordingLogger _logger = new();
    private readonly ToolConnection _connection = new()
    {
        WorkspaceId = "ws-1",
        ToolId = ToolCatalog.GoogleCalendar,
        Status = ToolConnectionStatus.Connected,
        RefreshTokenEncrypted = "enc:refresh-1",
        Revision = 3,
    };

    [Fact]
    public async Task GetAsync_TwiceInItsHour_AsksGoogleOnce()
    {
        string first = await Tokens().GetAsync(_connection, default);
        string second = await Tokens().GetAsync(_connection, default);

        Assert.Equal(first, second);
        Assert.Equal(1, _google.Refreshes);
    }

    [Fact]
    public async Task GetAsync_ManyAtOnce_ShareOneRefresh()
    {
        _google.Gate = new TaskCompletionSource();
        Task<string>[] asking = [.. Enumerable.Range(0, 20).Select(_ => Tokens().GetAsync(_connection, default))];

        _google.Gate.SetResult();
        string[] tokens = await Task.WhenAll(asking);

        Assert.Single(tokens.Distinct());
        Assert.Equal(1, _google.Refreshes);
    }

    [Fact]
    public async Task GetAsync_AfterSigningInAgain_GetsAFreshToken()
    {
        await Tokens().GetAsync(_connection, default);
        _connection.Revision++;

        await Tokens().GetAsync(_connection, default);

        Assert.Equal(2, _google.Refreshes);
    }

    [Fact]
    public async Task Forget_MakesTheNextAskRefresh()
    {
        await Tokens().GetAsync(_connection, default);

        Tokens().Forget(_connection);
        await Tokens().GetAsync(_connection, default);

        Assert.Equal(2, _google.Refreshes);
    }

    [Fact]
    public async Task GetAsync_WhenGoogleRefuses_KeepsNothingAndTriesAgainNextTime()
    {
        _google.Fails = true;
        await Assert.ThrowsAsync<GoogleAccessRevokedException>(() => Tokens().GetAsync(_connection, default));

        _google.Fails = false;
        string token = await Tokens().GetAsync(_connection, default);

        Assert.Equal("access-2", token);
    }

    [Fact]
    public async Task GetAsync_WhenRefreshed_LogsTheGrantedScopesAndWhatTheyAllow()
    {
        _google.Scopes = ["openid", "https://www.googleapis.com/auth/calendar.events"];

        await Tokens().GetAsync(_connection, default);

        (string level, string message, object?[] args) = Assert.Single(_logger.Entries);
        Assert.Equal("Information", level);
        Assert.Contains("Scopes={Scopes}", message);
        Assert.Contains("CanCheckAvailability={CanCheckAvailability}", message);
        Assert.Contains("openid https://www.googleapis.com/auth/calendar.events", args);
        Assert.Equal([true, true], args.OfType<bool>());
        Assert.DoesNotContain(args, a => a is string text && text.StartsWith("access-"));
    }

    [Fact]
    public async Task GetAsync_WhenTheScopesDontAllowCheckingAvailability_LogsAWarning()
    {
        _google.Scopes = ["openid", "email"];

        await Tokens().GetAsync(_connection, default);

        (string level, _, object?[] args) = Assert.Single(_logger.Entries);
        Assert.Equal("Warning", level);
        Assert.Equal([false, false], args.OfType<bool>());
    }

    [Fact]
    public async Task GetAsync_FromTheCache_LogsNothingMore()
    {
        await Tokens().GetAsync(_connection, default);
        await Tokens().GetAsync(_connection, default);

        Assert.Single(_logger.Entries);
    }

    private GoogleAccessTokens Tokens() => new(_google, new FakeToolCredentialProtector(), _cache, _logger);

    private sealed class RecordingLogger : IAppLogger<GoogleAccessTokens>
    {
        public List<(string Level, string Message, object?[] Args)> Entries { get; } = [];

        public void LogDebug(string message, params object?[] args) { }

        public void LogInformation(string message, params object?[] args) => Entries.Add(("Information", message, args));

        public void LogWarning(string message, params object?[] args) => Entries.Add(("Warning", message, args));

        public void LogWarning(Exception exception, string message, params object?[] args) => Entries.Add(("Warning", message, args));

        public void LogError(string message, params object?[] args) => Entries.Add(("Error", message, args));

        public void LogError(Exception exception, string message, params object?[] args) => Entries.Add(("Error", message, args));

        public IDisposable BeginEntityScope(string entityType, string entityId) => new Scope();

        private sealed class Scope : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class SlowGoogle : IGoogleOAuthClient
    {
        private int _refreshes;

        public TaskCompletionSource? Gate { get; set; }

        public bool Fails { get; set; }

        public IReadOnlyList<string> Scopes { get; set; } = ["https://www.googleapis.com/auth/calendar.events"];

        public int Refreshes => _refreshes;

        public async Task<GoogleAccessToken> RefreshAsync(string refreshToken, CancellationToken ct)
        {
            int n = Interlocked.Increment(ref _refreshes);
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return Fails ? throw new GoogleAccessRevokedException("invalid_grant") : new GoogleAccessToken($"access-{n}", TimeSpan.FromHours(1), Scopes);
        }

        public Task<GoogleGrant> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken ct) => throw new NotSupportedException();
    }
}
