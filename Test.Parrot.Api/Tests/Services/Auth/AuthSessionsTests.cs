using Parrot.Application.Auth;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Services.Payments;

namespace Test.Parrot.Api.Tests.Services.Auth;

// Refresh tokens: one per signed-in device, kept as a hash, replaced each time it's used, and a replaced one used
// again gives a copy away and ends the session.
public sealed class AuthSessionsTests
{
    private readonly FakeAuthSessionRepository _repository = new();
    private readonly TestClock _clock = new();
    private readonly AuthSessions _sessions;

    public AuthSessionsTests() => _sessions = AuthSessionFixture.Sessions(_repository, _clock, new FixedAuthClient("mobile", "Pixel 8", "198.51.100.4"));

    [Fact]
    public async Task A_sign_in_starts_a_session_for_the_device_with_only_the_hash_of_its_token_kept()
    {
        (AuthSession session, string token) = await _sessions.StartAsync("user-1", "ws-1");

        AuthSession saved = Assert.Single(_repository.Sessions);
        Assert.Equal((session.Id, "user-1", "ws-1", "mobile", "Pixel 8", "198.51.100.4"),
            (saved.Id, saved.UserId, saved.WorkspaceId, saved.Client, saved.DeviceName, saved.IpAddress));
        Assert.Equal(AuthSessions.Hash(token), saved.RefreshTokenHash);
        Assert.DoesNotContain(token, saved.RefreshTokenHash);
        Assert.Equal(_clock.Now.UtcDateTime.AddDays(30), saved.ExpiresAt);
        Assert.True(token.Length >= 43);
    }

    [Fact]
    public async Task A_refresh_replaces_the_token_and_moves_the_end_on()
    {
        (AuthSession session, string first) = await _sessions.StartAsync("user-1", "ws-1");
        _clock.Advance(TimeSpan.FromDays(20));

        (AuthSession refreshed, string second) = await _sessions.RotateAsync(first);

        Assert.Equal(session.Id, refreshed.Id);
        Assert.NotEqual(first, second);
        Assert.Equal(_clock.Now.UtcDateTime.AddDays(30), _repository.Sessions[0].ExpiresAt);
        // And the new one works in turn.
        _clock.Advance(TimeSpan.FromMinutes(15));
        await _sessions.RotateAsync(second);
    }

    [Fact]
    public async Task A_replaced_token_used_again_after_the_grace_ends_the_session_for_whoever_holds_it()
    {
        (_, string first) = await _sessions.StartAsync("user-1", "ws-1");
        (_, string second) = await _sessions.RotateAsync(first);
        _clock.Advance(TimeSpan.FromMinutes(5));

        await Assert.ThrowsAsync<UnauthorizedException>(() => _sessions.RotateAsync(first));

        Assert.Equal("reused", _repository.Sessions[0].RevokedReason);
        await Assert.ThrowsAsync<UnauthorizedException>(() => _sessions.RotateAsync(second));
    }

    [Fact]
    public async Task Two_refreshes_at_the_same_moment_refuse_the_loser_but_keep_the_session()
    {
        (_, string first) = await _sessions.StartAsync("user-1", "ws-1");
        (_, string second) = await _sessions.RotateAsync(first);
        _clock.Advance(TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<UnauthorizedException>(() => _sessions.RotateAsync(first));

        Assert.Null(_repository.Sessions[0].RevokedAt);
        await _sessions.RotateAsync(second);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token-we-issued")]
    public async Task An_unknown_token_is_refused(string? token) =>
        await Assert.ThrowsAsync<UnauthorizedException>(() => _sessions.RotateAsync(token));

    [Fact]
    public async Task A_session_left_unused_past_its_end_is_over()
    {
        (_, string token) = await _sessions.StartAsync("user-1", "ws-1");
        _clock.Advance(TimeSpan.FromDays(31));

        await Assert.ThrowsAsync<UnauthorizedException>(() => _sessions.RotateAsync(token));
    }

    [Fact]
    public async Task A_handed_over_token_works_briefly_and_its_first_refresh_gives_a_full_session()
    {
        (_, string handoff) = await _sessions.StartAsync("user-1", "ws-1", handoff: true);
        Assert.Equal(_clock.Now.UtcDateTime + AuthSessions.HandoffLifetime, _repository.Sessions[0].ExpiresAt);

        (_, string full) = await _sessions.RotateAsync(handoff);

        Assert.Equal(_clock.Now.UtcDateTime.AddDays(30), _repository.Sessions[0].ExpiresAt);
        (_, string late) = await _sessions.StartAsync("user-1", "ws-1", handoff: true);
        _clock.Advance(TimeSpan.FromMinutes(3));
        await Assert.ThrowsAsync<UnauthorizedException>(() => _sessions.RotateAsync(late));
        await _sessions.RotateAsync(full);
    }

    [Fact]
    public async Task Signing_out_a_device_stops_its_refresh_token_and_its_access_token_at_once()
    {
        (AuthSession session, string token) = await _sessions.StartAsync("user-1", "ws-1");
        Assert.True(await _sessions.IsActiveAsync(session.Id));

        Assert.True(await _sessions.RevokeAsync("user-1", session.Id, "signed_out"));

        Assert.False(await _sessions.IsActiveAsync(session.Id));
        await Assert.ThrowsAsync<UnauthorizedException>(() => _sessions.RotateAsync(token));
    }

    [Fact]
    public async Task No_one_can_sign_out_someone_elses_device()
    {
        (AuthSession session, _) = await _sessions.StartAsync("user-1", "ws-1");

        Assert.False(await _sessions.RevokeAsync("user-2", session.Id, "revoked"));
        Assert.True(await _sessions.IsActiveAsync(session.Id));
    }

    [Fact]
    public async Task Signing_out_everywhere_else_keeps_this_device_and_lists_only_whats_left()
    {
        (AuthSession phone, _) = await _sessions.StartAsync("user-1", "ws-1");
        (AuthSession laptop, _) = await _sessions.StartAsync("user-1", "ws-1");
        (AuthSession tablet, _) = await _sessions.StartAsync("user-1", "ws-1");
        (AuthSession someoneElse, _) = await _sessions.StartAsync("user-2", "ws-9");
        Assert.True(await _sessions.IsActiveAsync(laptop.Id));

        Assert.Equal(2, await _sessions.RevokeAllAsync("user-1", phone.Id, "others_revoked"));

        Assert.Equal([phone.Id], (await _sessions.ListAsync("user-1")).Select(s => s.Id));
        Assert.False(await _sessions.IsActiveAsync(laptop.Id));
        Assert.False(await _sessions.IsActiveAsync(tablet.Id));
        Assert.True(await _sessions.IsActiveAsync(someoneElse.Id));
    }

    [Fact]
    public async Task A_workspace_switch_moves_the_session()
    {
        (AuthSession session, string token) = await _sessions.StartAsync("user-1", "ws-1");

        await _sessions.MoveAsync(session.Id, "ws-2");

        Assert.Equal("ws-2", (await _sessions.RotateAsync(token)).Session.WorkspaceId);
    }
}
