namespace Parrot.Mobile.AppHost;

public sealed record MobileProfile(string FirstName, string LastName, string Phone, string? ImageUrl = null, string? Email = null)
{
    public string DisplayName => $"{FirstName} {LastName}".Trim();
}

public sealed class MobilePhoneInUseException : Exception { }

/// <summary>The signed-in person's details, independent of which business they have open.</summary>
public interface IMobileProfile
{
    Task<MobileProfile?> ReadAsync();
    Task<MobileProfile> SaveAsync(MobileProfile details);
    Task<MobileProfile> SetPhotoAsync(byte[]? bytes, string? contentType, CancellationToken token);
    event Action<MobileProfile>? Saved;
}

public sealed class UnavailableMobileProfile : IMobileProfile
{
    public event Action<MobileProfile>? Saved { add { } remove { } }
    public Task<MobileProfile?> ReadAsync() => Task.FromResult<MobileProfile?>(null);
    public Task<MobileProfile> SaveAsync(MobileProfile details) => throw new NotSupportedException();
    public Task<MobileProfile> SetPhotoAsync(byte[]? bytes, string? contentType, CancellationToken token) => throw new NotSupportedException();
}
