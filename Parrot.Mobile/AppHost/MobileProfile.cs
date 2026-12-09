namespace Parrot.Mobile.AppHost;

public sealed record MobileProfile(string FirstName, string LastName, string Phone, string? ImageUrl = null, string? Email = null)
{
    public string DisplayName => $"{FirstName} {LastName}".Trim();
}

public sealed class MobilePhoneInUseException : Exception { }
public sealed class MobileProfilePhoneException : Exception { }
public sealed record MobileProfilePhone(string CountryCode, string Number)
{
    public string Display => $"+{CountryCode}{Number}";
}

/// <summary>Only fields the person edited. Null means leave the existing value alone.</summary>
public sealed record MobileProfileUpdate(string? FirstName, string? LastName, MobileProfilePhone? Phone);

/// <summary>The signed-in person's details, independent of which business they have open.</summary>
public interface IMobileProfile
{
    bool CanChangePhoto => false;
    Task<MobileProfile?> ReadAsync(CancellationToken token = default);
    Task<MobileProfile> SaveAsync(MobileProfileUpdate changes, CancellationToken token = default);
    Task<MobileProfile> SetPhotoAsync(byte[]? bytes, string? contentType, CancellationToken token);
    event Action<MobileProfile>? Saved;
}

public sealed class UnavailableMobileProfile : IMobileProfile
{
    public event Action<MobileProfile>? Saved { add { } remove { } }
    public Task<MobileProfile?> ReadAsync(CancellationToken token = default) => Task.FromResult<MobileProfile?>(null);
    public Task<MobileProfile> SaveAsync(MobileProfileUpdate changes, CancellationToken token = default) => throw new NotSupportedException();
    public Task<MobileProfile> SetPhotoAsync(byte[]? bytes, string? contentType, CancellationToken token) => throw new NotSupportedException();
}
