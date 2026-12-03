namespace Parrot.Mobile.AppHost;

// Mirrors the web AccountSession fields; account access, never workspace activity history.
public sealed record MobileAccountSession(string Id, string Browser, string Device, bool Mobile,
    bool Current, DateTimeOffset LastActiveAt, string? ApproximateLocation = null);

public interface IMobileSessions
{
    bool Available { get; }
    Task<IReadOnlyList<MobileAccountSession>> ReadAsync(CancellationToken token);
    // Return confirmed server state. No optimistic removal or invented success.
    Task<IReadOnlyList<MobileAccountSession>> RevokeAsync(string sessionId, CancellationToken token);
    Task<IReadOnlyList<MobileAccountSession>> RevokeOthersAsync(CancellationToken token);
}

public sealed class UnavailableMobileSessions : IMobileSessions
{
    public bool Available => false;
    public Task<IReadOnlyList<MobileAccountSession>> ReadAsync(CancellationToken token) => throw new NotSupportedException();
    public Task<IReadOnlyList<MobileAccountSession>> RevokeAsync(string sessionId, CancellationToken token) => throw new NotSupportedException();
    public Task<IReadOnlyList<MobileAccountSession>> RevokeOthersAsync(CancellationToken token) => throw new NotSupportedException();
}
