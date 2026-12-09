using Parrot.Application.Auth;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Services.Payments;

namespace Test.Parrot.Api.Tests.Services.Auth;

/// <summary>Phones trusted for fingerprint log-in, kept in memory as EfTrustedDeviceRepository keeps them in the database.</summary>
public sealed class FakeTrustedDeviceRepository : ITrustedDeviceRepository
{
    public List<TrustedDevice> Devices { get; } = [];

    public Task AddAsync(TrustedDevice device, CancellationToken ct = default) { Devices.Add(device); return Task.CompletedTask; }

    public Task<TrustedDevice?> FindAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Devices.FirstOrDefault(d => d.Id == id));

    public Task<bool> TouchAsync(Guid id, DateTime now, DateTime expiresAt, CancellationToken ct = default)
    {
        TrustedDevice? device = Devices.FirstOrDefault(d => d.Id == id && d.IsActive(now));
        if (device is null) return Task.FromResult(false);
        (device.LastUsedAt, device.ExpiresAt) = (now, expiresAt);
        return Task.FromResult(true);
    }

    public Task<bool> RevokeAsync(Guid id, string reason, DateTime now, CancellationToken ct = default)
    {
        TrustedDevice? device = Devices.FirstOrDefault(d => d.Id == id && d.RevokedAt == null);
        if (device is null) return Task.FromResult(false);
        (device.RevokedAt, device.RevokedReason) = (now, reason);
        return Task.FromResult(true);
    }

    public Task<int> RevokeAllAsync(string userId, string reason, DateTime now, string? deviceName = null, CancellationToken ct = default)
    {
        List<TrustedDevice> open = [.. Devices.Where(d => d.UserId == userId && d.RevokedAt == null && (deviceName == null || d.DeviceName == deviceName))];
        foreach (TrustedDevice device in open) (device.RevokedAt, device.RevokedReason) = (now, reason);
        return Task.FromResult(open.Count);
    }
}

// Fingerprint log-in: a phone set up while signed in gets a device token, kept here only as a hash, that signs its
// person in until it's turned off, replaced, or left unused for 90 days.
public sealed class TrustedDevicesTests
{
    private readonly FakeTrustedDeviceRepository _repository = new();
    private readonly TestClock _clock = new();
    private readonly TrustedDevices _devices;

    public TrustedDevicesTests() => _devices = new TrustedDevices(_repository, new FixedAuthClient("mobile", "Pixel 8"), _clock);

    [Fact]
    public async Task Setting_up_a_phone_keeps_only_the_hash_of_its_token()
    {
        (Guid id, string token) = await _devices.RegisterAsync("user-1");

        TrustedDevice saved = Assert.Single(_repository.Devices);
        Assert.Equal((id, "user-1", "Pixel 8"), (saved.Id, saved.UserId, saved.DeviceName));
        Assert.StartsWith($"{id:N}.", token);
        Assert.Equal(AuthSessions.Hash(token[(token.IndexOf('.') + 1)..]), saved.SecretHash);
        Assert.DoesNotContain(token[(token.IndexOf('.') + 1)..], saved.SecretHash);
        Assert.Equal(_clock.Now.UtcDateTime + TrustedDevices.IdleLifetime, saved.ExpiresAt);
    }

    [Fact]
    public async Task The_token_names_its_person_and_using_it_keeps_it_for_another_90_days()
    {
        (_, string token) = await _devices.RegisterAsync("user-1");
        _clock.Advance(TimeSpan.FromDays(80));

        TrustedDevice device = await _devices.UseAsync(token);

        Assert.Equal("user-1", device.UserId);
        Assert.Equal(_clock.Now.UtcDateTime + TrustedDevices.IdleLifetime, _repository.Devices[0].ExpiresAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("00000000000000000000000000000000.secret")]
    public async Task Anything_but_a_real_token_is_refused(string? token)
    {
        await _devices.RegisterAsync("user-1");
        await Assert.ThrowsAsync<UnauthorizedException>(() => _devices.UseAsync(token));
    }

    [Fact]
    public async Task The_right_id_with_the_wrong_secret_is_refused()
    {
        (Guid id, _) = await _devices.RegisterAsync("user-1");
        await Assert.ThrowsAsync<UnauthorizedException>(() => _devices.UseAsync($"{id:N}.guessed"));
    }

    [Fact]
    public async Task Left_unused_for_90_days_it_ends()
    {
        (_, string token) = await _devices.RegisterAsync("user-1");
        _clock.Advance(TrustedDevices.IdleLifetime + TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<UnauthorizedException>(() => _devices.UseAsync(token));
    }

    [Fact]
    public async Task Turned_off_it_no_longer_logs_in()
    {
        (_, string token) = await _devices.RegisterAsync("user-1");

        await _devices.ForgetAsync(token, "turned_off");

        Assert.Equal("turned_off", _repository.Devices[0].RevokedReason);
        await Assert.ThrowsAsync<UnauthorizedException>(() => _devices.UseAsync(token));
    }

    [Fact]
    public async Task Forgetting_a_bad_token_says_nothing_and_ends_nothing()
    {
        await _devices.RegisterAsync("user-1");
        await _devices.ForgetAsync("nonsense", "turned_off");
        Assert.Null(_repository.Devices[0].RevokedAt);
    }

    [Fact]
    public async Task Setting_up_the_same_phone_again_replaces_its_earlier_token()
    {
        (_, string first) = await _devices.RegisterAsync("user-1");
        (_, string second) = await _devices.RegisterAsync("user-1");

        await Assert.ThrowsAsync<UnauthorizedException>(() => _devices.UseAsync(first));
        Assert.Equal("user-1", (await _devices.UseAsync(second)).UserId);
        Assert.Equal("replaced", _repository.Devices[0].RevokedReason);
    }

    [Fact]
    public async Task Another_phone_keeps_its_own()
    {
        (_, string pixel) = await _devices.RegisterAsync("user-1");
        TrustedDevices other = new(_repository, new FixedAuthClient("mobile", "Galaxy S24"), _clock);
        await other.RegisterAsync("user-1");

        Assert.Equal("user-1", (await _devices.UseAsync(pixel)).UserId);
    }
}
