namespace Parrot.Web.Features.Dashboard.Catalog;

/// <summary>
/// A product photo, stored the moment it's picked (designer, 23 November 2026: on the phone, each photo uploads as
/// it's chosen, with progress, so saving is quick and a refused one says why at once). Returns the photo's address to
/// keep in the item's photos. A refusal throws <see cref="CatalogPhotoException"/> with the reason in the owner's
/// words. The real catalog already takes uploads (POST api/catalog/items/photos); the phone connects it with sign-in.
/// </summary>
public interface ICatalogPhotos
{
    Task<string> UploadAsync(byte[] content, string contentType, IProgress<double>? progress, CancellationToken token);
}

/// <summary>The demo: the photo is kept for the session, after the moment an upload takes on a phone network.</summary>
public sealed class DemoCatalogPhotos : ICatalogPhotos
{
    public async Task<string> UploadAsync(byte[] content, string contentType, IProgress<double>? progress, CancellationToken token)
    {
        if (contentType is not ("image/jpeg" or "image/png" or "image/webp"))
            throw new CatalogPhotoException("", 0, "Use a JPEG, PNG or WebP photo.");
        if (content.Length > 5 * 1024 * 1024)
            throw new CatalogPhotoException("", 0, "Photos can be up to 5 MB. Choose a smaller one.");
        for (var step = 1; step <= 5; step++)
        {
            await Task.Delay(180, token);
            progress?.Report(step / 5d);
        }
        return $"data:{contentType};base64,{Convert.ToBase64String(content)}";
    }
}

/// <summary>Until the phone signs in to the catalog: nothing is uploaded.</summary>
public sealed class UnavailableCatalogPhotos : ICatalogPhotos
{
    public Task<string> UploadAsync(byte[] content, string contentType, IProgress<double>? progress, CancellationToken token) =>
        throw new NotSupportedException("Photos can't be saved on this device yet.");
}

/// <summary>
/// Until the phone signs in to the catalog: Products says it's on the way rather than showing made-up items. Every
/// call throws <see cref="NotSupportedException"/>.
/// </summary>
public sealed class UnavailableCatalogStore : ICatalogStore
{
    private static NotSupportedException Off() => new("Products aren't connected on this device yet.");
    public Task<IReadOnlyList<CatalogEntry>> ListAsync(CancellationToken cancellationToken = default) => throw Off();
    public Task<CatalogEntry> CreateAsync(CatalogEntry entry, CancellationToken cancellationToken = default) => throw Off();
    public Task SaveAsync(CatalogEntry entry, CancellationToken cancellationToken = default) => throw Off();
    public Task SetAvailableAsync(string id, bool available, CancellationToken cancellationToken = default) => throw Off();
    public Task DeleteAsync(string id, CancellationToken cancellationToken = default) => throw Off();
    public Task<IReadOnlyList<string>> ListCategoriesAsync(CancellationToken cancellationToken = default) => throw Off();
    public Task SaveCategoriesAsync(IReadOnlyList<string> categories, CancellationToken cancellationToken = default) => throw Off();
}
