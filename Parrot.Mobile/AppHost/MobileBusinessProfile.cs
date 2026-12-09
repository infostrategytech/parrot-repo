using Parrot.Web.Features.Settings;

namespace Parrot.Mobile.AppHost;

/// <summary>The business as Settings › Business profile shows it: its name and logo (the workspace), its kind, and the
/// details customers and agents rely on (the same <see cref="BusinessDetails"/> as the web).</summary>
public sealed record MobileBusiness(string Name, string? LogoUrl, string? Industry, BusinessDetails Details,
    string? WorkspaceId = null, bool CanEdit = true);

/// <summary>
/// The open business's profile on the phone (designer, 26 November 2026: the web's Business profile, brought over).
/// The name and logo belong to the workspace; the details beyond them need the API's business-details endpoint
/// (settings-backend-requests), so <see cref="DetailsAvailable"/> says whether they can be kept.
/// </summary>
public interface IMobileBusinessProfile
{
    bool Available { get; }
    bool DetailsAvailable { get; }
    Task<MobileBusiness> ReadAsync(CancellationToken cancellationToken);
    Task<MobileBusiness> SaveAsync(MobileBusiness business, CancellationToken cancellationToken);
    /// <summary>Kept straight away, as a profile photo is. Null removes it.</summary>
    Task<MobileBusiness> SetLogoAsync(string workspaceId, byte[]? bytes, string? contentType, CancellationToken cancellationToken);
    event Action<MobileBusiness>? Saved;
}

public sealed class UnavailableMobileBusinessProfile : IMobileBusinessProfile
{
    public bool Available => false;
    public bool DetailsAvailable => false;
    public event Action<MobileBusiness>? Saved { add { } remove { } }
    public Task<MobileBusiness> ReadAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<MobileBusiness> SaveAsync(MobileBusiness business, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<MobileBusiness> SetLogoAsync(string workspaceId, byte[]? bytes, string? contentType, CancellationToken cancellationToken) => throw new NotSupportedException();
}
