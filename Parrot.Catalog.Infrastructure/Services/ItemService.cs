using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Parrot.Catalog.Application.Audit;
using Parrot.Catalog.Application.Contracts;
using Parrot.Catalog.Application.Events;
using Parrot.Catalog.Application.Pagination;
using Parrot.Catalog.Application.Security;
using Parrot.Catalog.Application.Services;
using Parrot.Catalog.Application.Tenancy;
using Parrot.Catalog.Application.Validation;
using Parrot.Catalog.Domain.Entities;
using Parrot.Catalog.Domain.Enums;
using Parrot.Catalog.Infrastructure.Data;
using Parrot.Domain.Exceptions;

namespace Parrot.Catalog.Infrastructure.Services;

/// <summary>
/// The dashboard's items. Each write runs the existing admin services inside one
/// transaction, so an item is saved whole or not at all, and keeps their validation,
/// audit, derived data and events. The workspace's catalog and its plain product
/// types (one per kind) are created the first time they are needed. Photos' files are
/// in a bucket: one taken off an item, or on a deleted item, is removed once the change
/// is saved.
/// </summary>
public sealed class ItemService : AdminServiceBase, IItemService
{
    public const string CatalogKey = "main";
    public const string ProductTypeKey = "general_product";
    public const string ServiceTypeKey = "general_service";
    public const string FoodTypeKey = "general_food";
    public const string DigitalTypeKey = "general_digital";
    public const string DefaultCurrency = "NGN";
    public const int MaxPhotos = 10;
    public const long MaxPhotoBytes = 5 * 1024 * 1024;

    // The region an item's own availability row covers; rows for other regions are left alone.
    private const string AllRegions = "*";
    private const string OfferName = "Standard";
    private const int MaxVariants = 50;
    private const int MaxWordsLength = 64;
    private const int MaxFormDraftLength = 20000;

    private static readonly JsonElement NoAttributes = JsonDocument.Parse("{}").RootElement.Clone();

    // The photo types a browser shows, by the extension their key ends in.
    private static readonly Dictionary<string, string> PhotoTypes = new(StringComparer.Ordinal)
    {
        ["image/jpeg"] = "jpg",
        ["image/png"] = "png",
        ["image/webp"] = "webp",
    };

    private readonly ICatalogAdminService _catalogs;
    private readonly IProductTypeAdminService _types;
    private readonly ICategoryAdminService _categories;
    private readonly IProductAdminService _products;
    private readonly IOfferAdminService _offers;
    private readonly IAvailabilityAdminService _availability;
    private readonly IMediaAdminService _media;
    private readonly IItemPhotoStorage _photos;
    private readonly ILogger<ItemService> _log;

    public ItemService(
        CatalogDbContext db,
        ITenantContext tenant,
        TimeProvider clock,
        CatalogMetrics metrics, ItemEventWriter itemEvents,
        ICatalogAdminService catalogs,
        IProductTypeAdminService types,
        ICategoryAdminService categories,
        IProductAdminService products,
        IOfferAdminService offers,
        IAvailabilityAdminService availability,
        IMediaAdminService media,
        IItemPhotoStorage photos,
        ILogger<ItemService> log)
        : base(db, tenant, clock, metrics, itemEvents)
    {
        _catalogs = catalogs;
        _types = types;
        _categories = categories;
        _products = products;
        _offers = offers;
        _availability = availability;
        _media = media;
        _photos = photos;
        _log = log;
    }

    /// <summary>
    /// One <see cref="CatalogEventTypes.ItemActivity"/> for the person's action, in the same transaction as the write,
    /// for the business's activity log: who (the message's user), what, and from which app.
    /// </summary>
    private void Activity(Guid productId, string action, string name, IReadOnlyList<ItemActivityChange>? changes = null) =>
        Enqueue(AggregateTypes.Product, productId, CatalogEventTypes.ItemActivity, new
        {
            product_id = productId,
            action,
            name,
            changes = (changes ?? []).Select(c => new { field = c.Field, from = c.From, to = c.To }),
            client = Tenant.Client,
            device = Tenant.Device,
            import_id = Tenant.Import?.Id,
            import_source = Tenant.Import?.Source,
        });

    // An item's photos live under the workspace's own prefix, which the media table also requires.
    private string PhotoPrefix => $"tenants/{TenantId:D}/items/";

    public async Task<ItemListResponse> ListAsync(ItemListQuery query, CancellationToken ct)
    {
        int pageSize = PageSize.Clamp(query.PageSize, Limits.MaxPageSize, Limits.DefaultPageSize);
        int page = Math.Max(query.Page ?? 1, 1);

        IQueryable<Product> scope = Db.Products.AsNoTracking().Where(p => p.DeletedAt == null && p.Status != ProductStatus.Retired);
        if (query.CategoryId is { } categoryId)
        {
            scope = scope.Where(p => p.CategoryId == categoryId);
        }

        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            string text = Guards.RequireText(query.Query, "q", Limits.MaxQueryLength);
            string pattern = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            scope = scope.Where(p => EF.Functions.ILike(p.Name, pattern));
        }

        Expression<Func<Product, bool>> available = IsAvailable();
        IQueryable<Product> live = scope.Where(p => p.Status == ProductStatus.Published);
        ItemCounts counts = new ItemCounts(
            await scope.CountAsync(ct),
            await live.Where(available).CountAsync(ct),
            await live.Where(Not(available)).CountAsync(ct),
            await scope.CountAsync(p => p.Status == ProductStatus.Draft || p.Status == ProductStatus.Review, ct));

        IQueryable<Product> filtered = query.Filter switch
        {
            ItemFilter.Available => live.Where(available),
            ItemFilter.Unavailable => live.Where(Not(available)),
            ItemFilter.Draft => scope.Where(p => p.Status == ProductStatus.Draft || p.Status == ProductStatus.Review),
            _ => scope,
        };
        int total = query.Filter switch
        {
            ItemFilter.Available => counts.Available,
            ItemFilter.Unavailable => counts.Unavailable,
            ItemFilter.Draft => counts.Draft,
            _ => counts.All,
        };

        List<Product> rows = await filtered
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return new ItemListResponse(await ShapeAsync(rows, ct), total, page, pageSize, counts);
    }

    public async Task<ItemResponse> GetAsync(Guid id, CancellationToken ct)
    {
        Product product = await Db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.DeletedAt == null, ct)
            ?? throw new NotFoundException("Item", id);
        return (await ShapeAsync([product], ct))[0];
    }

    public async Task<ItemResponse> CreateAsync(SaveItemRequest request, CancellationToken ct)
    {
        ValidateSave(request);
        return await WriteAsync(async c =>
        {
            CatalogEntity catalog = await EnsureCatalogAsync(c);
            Guid typeId = await EnsureTypeAsync(request.Kind, c);
            string name = Guards.RequireText(request.Name, "name", Limits.MaxNameLength);
            ProductAdminResponse product = await _products.CreateAsync(
                new CreateProductRequest(catalog.Id, typeId, request.CategoryId, NewSku("ITM"), name, NoAttributes, await FreeSlugAsync(catalog.Id, name, c), request.Description),
                c);

            await ApplyFormFieldsAsync(product.Id, request, c);
            await ApplyPricingAsync(product.Id, catalog, request.Pricing, c);
            if (Offered(request) is { } availability)
            {
                await ApplyAvailabilityAsync(product.Id, availability, c);
            }

            await ApplyPhotosAsync(product.Id, request.Photos, c);
            if (request.Status == ProductStatus.Published)
            {
                await _products.PublishAsync(product.Id, c);
            }

            ItemResponse added = await GetAsync(product.Id, c);
            Activity(added.Id, ItemActivity.Added, added.Name);
            return added;
        }, ct);
    }

    public async Task<ItemResponse> UpdateAsync(Guid id, SaveItemRequest request, CancellationToken ct)
    {
        ValidateSave(request);
        List<string> removed = [];
        ItemResponse saved = await WriteAsync(async c =>
        {
            ProductAdminResponse product = await _products.GetAsync(id, c);
            if (KindOf(product.Type.Key) != request.Kind)
            {
                throw new ValidationException("kind cannot change once an item exists; add a new item instead.");
            }

            if (product.Status == ProductStatus.Published && request.Status == ProductStatus.Draft)
            {
                throw new ConflictException("A live item cannot go back to being a draft.");
            }

            ItemResponse before = await GetAsync(id, c);
            CatalogEntity catalog = await Db.Catalogs.AsNoTracking().FirstAsync(x => x.Id == product.CatalogId, c);
            await _products.UpdateAsync(id, new UpdateProductRequest(request.CategoryId, request.Name, product.Attributes, Description: request.Description), c);
            await ApplyFormFieldsAsync(id, request, c);
            await ApplyPricingAsync(id, catalog, request.Pricing, c);
            if (Offered(request) is { } availability)
            {
                await ApplyAvailabilityAsync(id, availability, c);
            }

            removed = await ApplyPhotosAsync(id, request.Photos, c);
            bool publishing = request.Status == ProductStatus.Published && product.Status != ProductStatus.Published;
            if (publishing)
            {
                await _products.PublishAsync(id, c);
            }

            ItemResponse after = await GetAsync(id, c);
            IReadOnlyList<ItemActivityChange> changes = ItemActivity.Changes(before, after);
            if (publishing || changes.Count > 0)
            {
                // Named as it was, so "Edited Quilted bag" reads right when the edit renamed it.
                Activity(id, publishing ? ItemActivity.Published : ItemActivity.Edited, before.Name, changes);
            }

            return after;
        }, ct);

        await DeleteFilesAsync(removed);
        return saved;
    }

    public Task<ItemResponse> SetAvailabilityAsync(Guid id, ItemAvailabilityInput request, CancellationToken ct) => WriteAsync(async c =>
    {
        ValidateAvailability(request);
        if (!await Db.Products.AnyAsync(p => p.Id == id && p.DeletedAt == null, c))
        {
            throw new NotFoundException("Item", id);
        }

        ItemResponse before = await GetAsync(id, c);
        await ApplyAvailabilityAsync(id, request, c);
        ItemResponse after = await GetAsync(id, c);
        string? was = ItemActivity.Availability(before.Availability);
        string? now = ItemActivity.Availability(after.Availability);
        if (!string.Equals(was, now, StringComparison.Ordinal))
        {
            Activity(id, ItemActivity.AvailabilityChanged, before.Name, [new ItemActivityChange("Availability", was, now)]);
        }

        return after;
    }, ct);

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        List<string> files = [];
        await WriteAsync(async c =>
        {
            List<MediaAsset> media = await Db.Media.AsNoTracking().Where(m => m.ProductId == id && m.DeletedAt == null).ToListAsync(c);
            string? name = await Db.Products.AsNoTracking().Where(p => p.Id == id && p.DeletedAt == null).Select(p => p.Name).FirstOrDefaultAsync(c);
            await _products.DeleteAsync(id, c);
            if (name is not null)
            {
                Activity(id, ItemActivity.Deleted, name);
            }

            foreach (MediaAsset photo in media)
            {
                await _media.DeleteAsync(photo.Id, c);
            }

            files = media.Select(m => m.S3Key).ToList();
        }, ct);

        await DeleteFilesAsync(files);
    }

    public async Task<ItemPhoto> UploadPhotoAsync(Stream content, string contentType, long length, CancellationToken ct)
    {
        if (!_photos.IsConfigured)
        {
            _log.LogWarning("Photo upload refused: no photo storage is set up. Tenant={Tenant}", TenantId);
            throw new ServiceUnavailableException("Photos can't be added yet: no photo storage is set up.", new InvalidOperationException("Catalog:Photos:Bucket is not set."));
        }

        string type = (contentType ?? string.Empty).Split(';')[0].Trim().ToLowerInvariant();
        if (!PhotoTypes.TryGetValue(type, out string? extension))
        {
            _log.LogInformation("Photo upload refused: not a JPEG, PNG or WebP. Tenant={Tenant} ContentType={ContentType} Bytes={Bytes}", TenantId, contentType, length);
            throw new ValidationException("A photo must be a JPEG, PNG or WebP image.");
        }

        if (length is <= 0 or > MaxPhotoBytes)
        {
            _log.LogInformation("Photo upload refused: size out of range. Tenant={Tenant} ContentType={ContentType} Bytes={Bytes}", TenantId, type, length);
            throw new ValidationException($"A photo must be at most {MaxPhotoBytes / (1024 * 1024)} MB.");
        }

        string key = $"{PhotoPrefix}{Guid.NewGuid():N}.{extension}";
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await _photos.PutAsync(key, content, type, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Photo upload failed while storing it. Tenant={Tenant} Key={Key} ContentType={ContentType} Bytes={Bytes}", TenantId, key, type, length);
            throw;
        }

        ItemPhoto photo = new (key, _photos.UrlFor(key));
        _log.LogInformation(
            "Photo uploaded. Tenant={Tenant} Key={Key} ContentType={ContentType} Bytes={Bytes} ElapsedMs={ElapsedMs} Url={Url}",
            TenantId, key, type, length, (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, photo.Url);
        return photo;
    }

    public async Task<IReadOnlyList<ItemCategory>> ListCategoriesAsync(CancellationToken ct)
    {
        CatalogEntity? catalog = await Db.Catalogs.AsNoTracking().FirstOrDefaultAsync(x => x.Key == CatalogKey && x.DeletedAt == null, ct);
        if (catalog is null)
        {
            return [];
        }

        return await Db.Categories.AsNoTracking()
            .Where(x => x.CatalogId == catalog.Id && x.DeletedAt == null)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name)
            .Select(x => new ItemCategory(x.Id, x.Name))
            .ToListAsync(ct);
    }

    public Task<ItemCategory> CreateCategoryAsync(CreateItemCategoryRequest request, CancellationToken ct) => WriteAsync(async c =>
    {
        string name = Guards.RequireText(request.Name, "name", Limits.MaxNameLength);
        CatalogEntity catalog = await EnsureCatalogAsync(c);
        if (await Db.Categories.AnyAsync(x => x.CatalogId == catalog.Id && x.DeletedAt == null && x.Name.ToLower() == name.ToLower(), c))
        {
            throw new ConflictException("A category with that name already exists.");
        }

        // Keys and slugs stay unique even against deleted categories, so look for a free one.
        string baseKey = Guards.Slugify(name).Replace('-', '_');
        baseKey = char.IsAsciiLetter(baseKey[0]) ? baseKey : "c_" + baseKey;
        baseKey = baseKey[..Math.Min(baseKey.Length, 56)];
        List<string> taken = await Db.Categories.AsNoTracking().Where(x => x.CatalogId == catalog.Id).Select(x => x.Key).ToListAsync(c);
        string key = baseKey;
        for (int n = 2; taken.Contains(key); n++)
        {
            key = $"{baseKey}_{n}";
        }

        CategoryResponse created = await _categories.CreateAsync(new CreateCategoryRequest(catalog.Id, null, key, name, key.Replace('_', '-')), c);
        return new ItemCategory(created.Id, created.Name);
    }, ct);

    // ---- writing an item's parts ----------------------------------------------

    private async Task ApplyPricingAsync(Guid productId, CatalogEntity catalog, ItemPricingInput pricing, CancellationToken ct)
    {
        string currency = pricing.Currency ?? catalog.DefaultCurrency;
        List<ProductVariant> variants = await Db.ProductVariants.AsNoTracking().Where(v => v.ProductId == productId && v.DeletedAt == null).ToListAsync(ct);
        List<Guid> variantIds = variants.Select(v => v.Id).ToList();
        List<Offer> offers = await Db.Offers.AsNoTracking()
            .Where(o => o.DeletedAt == null && (o.ProductId == productId || (o.VariantId != null && variantIds.Contains(o.VariantId.Value))))
            .ToListAsync(ct);
        List<Offer> productOffers = offers.Where(o => o.ProductId == productId).OrderBy(o => o.SortOrder).ThenBy(o => o.CreatedAt).ToList();

        if (pricing.Mode == PricingMode.Variants)
        {
            foreach (Offer offer in productOffers)
            {
                await _offers.DeleteAsync(offer.Id, ct);
            }

            HashSet<Guid> kept = pricing.Variants!.Where(v => v.Id is not null).Select(v => v.Id!.Value).ToHashSet();
            if (kept.Except(variantIds).FirstOrDefault() is { } unknown && unknown != Guid.Empty)
            {
                throw new ValidationException($"Variant {unknown} is not part of this item.");
            }

            foreach (ProductVariant gone in variants.Where(v => !kept.Contains(v.Id)))
            {
                await DeleteVariantAsync(productId, gone, offers, ct);
            }

            for (int i = 0; i < pricing.Variants!.Count; i++)
            {
                ItemVariantInput input = pricing.Variants[i];
                Guid variantId;
                if (input.Id is { } existingId)
                {
                    ProductVariant existing = variants.First(v => v.Id == existingId);
                    await _products.UpdateVariantAsync(productId, existingId, new UpdateVariantRequest(input.Name, Json.Element(existing.Attributes), VariantStatus.Active, i), ct);
                    variantId = existingId;
                }
                else
                {
                    variantId = (await _products.CreateVariantAsync(productId, new CreateVariantRequest(NewSku("VAR"), input.Name, NoAttributes, VariantStatus.Active, i), ct)).Id;
                }

                Offer? variantOffer = offers.FirstOrDefault(o => o.VariantId == variantId);
                Guid offerId = await UpsertOfferAsync(variantOffer, null, variantId, pricing.Per, priceOnRequest: false, ct);
                await SetPriceAsync(offerId, input.Amount, currency, ct);
                await ApplyVariantAvailabilityAsync(variantId, input.Available, ct);
            }

            return;
        }

        foreach (ProductVariant variant in variants)
        {
            await DeleteVariantAsync(productId, variant, offers, ct);
        }

        foreach (Offer extra in productOffers.Skip(1))
        {
            await _offers.DeleteAsync(extra.Id, ct);
        }

        Offer? current = productOffers.FirstOrDefault();
        if (pricing.Mode == PricingMode.OnRequest)
        {
            if (current is not null)
            {
                await ClearPricesAsync(current.Id, ct);
            }

            await UpsertOfferAsync(current, productId, null, null, priceOnRequest: true, ct);
            return;
        }

        Guid singleOffer = await UpsertOfferAsync(current, productId, null, pricing.Per, priceOnRequest: false, ct);
        await SetPriceAsync(singleOffer, pricing.Amount, currency, ct);
    }

    private async Task ClearPricesAsync(Guid offerId, CancellationToken ct)
    {
        foreach (Price price in await Db.Prices.AsNoTracking().Where(p => p.OfferId == offerId && p.DeletedAt == null).ToListAsync(ct))
        {
            await _offers.DeletePriceAsync(offerId, price.Id, ct);
        }
    }

    /// <summary>A sold-out variant has its own row saying so; one on sale again has it switched back on.</summary>
    private async Task ApplyVariantAvailabilityAsync(Guid variantId, bool available, CancellationToken ct)
    {
        Availability? row = await Db.Availability.AsNoTracking()
            .FirstOrDefaultAsync(a => a.VariantId == variantId && a.DeletedAt == null && a.Region == AllRegions, ct);
        AvailabilityStatus status = available ? AvailabilityStatus.Active : AvailabilityStatus.Inactive;
        if (row is null)
        {
            if (!available)
            {
                await _availability.CreateAsync(new CreateAvailabilityRequest(null, variantId, AllRegions, Now, Status: status), ct);
            }

            return;
        }

        if (row.Status != status)
        {
            await _availability.UpdateAsync(row.Id, new UpdateAvailabilityRequest(AllRegions, row.ValidFrom, row.ValidUntil, row.StockQty, row.Capacity, status, row.Mode, row.LeadTimeDays), ct);
        }
    }

    /// <summary>What only this form has: a service's length, a wait in words, and a draft's unfinished values.</summary>
    private async Task ApplyFormFieldsAsync(Guid productId, SaveItemRequest request, CancellationToken ct)
    {
        Product product = await Db.Products.FirstAsync(p => p.Id == productId, ct);
        product.Duration = Words(request.Duration);
        product.LeadTime = Words(request.LeadTime);
        product.Hidden = request.Hidden;
        product.FormDraft = request.Status == ProductStatus.Draft && request.FormDraft is { } draft ? draft.GetRawText() : null;
        string? payment = request.Payment is { } rule ? PaymentRule.Validate(rule).ToJson() : null;
        if (!string.Equals(product.PaymentRule, payment, StringComparison.Ordinal))
        {
            product.PaymentRule = payment;

            // A rule change alone writes no other row, so it says itself that the item changed.
            ItemEvents.Touch(productId);
        }

        await Db.SaveChangesAsync(ct);
    }

    /// <summary>Keeps the photos given, in their order; returns the files of those taken off, to remove once saved.</summary>
    private async Task<List<string>> ApplyPhotosAsync(Guid productId, IReadOnlyList<string>? keys, CancellationToken ct)
    {
        if (keys is null)
        {
            return [];
        }

        List<MediaAsset> current = await Db.Media.AsNoTracking()
            .Where(m => m.ProductId == productId && m.VariantId == null && m.Kind == MediaKind.Image && m.DeletedAt == null)
            .ToListAsync(ct);
        List<string> removed = [];
        foreach (MediaAsset gone in current.Where(m => !keys.Contains(m.S3Key, StringComparer.Ordinal)))
        {
            await _media.DeleteAsync(gone.Id, ct);
            removed.Add(gone.S3Key);
        }

        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            MediaAsset? existing = current.FirstOrDefault(m => m.S3Key == key);
            if (existing is null)
            {
                if (!key.StartsWith(PhotoPrefix, StringComparison.Ordinal) || PhotoType(key) is not { } type)
                {
                    throw new ValidationException("photos must be keys returned by POST /api/catalog/items/photos.");
                }

                await _media.CreateAsync(new CreateMediaRequest(productId, null, MediaKind.Image, key, type, SortOrder: i), ct);
            }
            else if (existing.SortOrder != i)
            {
                await _media.UpdateAsync(existing.Id, new UpdateMediaRequest(existing.AltText, existing.Title, i), ct);
            }
        }

        return removed;
    }

    /// <summary>Removes photos' files once the change that let them go is saved. A failure leaves an orphaned file, not a broken item.</summary>
    private async Task DeleteFilesAsync(IReadOnlyCollection<string> keys)
    {
        if (keys.Count == 0 || !_photos.IsConfigured)
        {
            return;
        }

        try
        {
            await _photos.DeleteAsync(keys, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Could not delete {Count} item photo file(s); they are no longer used.", keys.Count);
        }
    }

    // A hidden item is off, whatever its availability says, so nothing offers it.
    private static ItemAvailabilityInput? Offered(SaveItemRequest request)
        => request.Hidden && request.Availability is { } availability ? availability with { Available = false } : request.Availability;

    private static string? PhotoType(string key) => PhotoTypes.FirstOrDefault(t => key.EndsWith("." + t.Value, StringComparison.Ordinal)).Key;

    private static string? Words(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async Task DeleteVariantAsync(Guid productId, ProductVariant variant, List<Offer> offers, CancellationToken ct)
    {
        foreach (Offer offer in offers.Where(o => o.VariantId == variant.Id))
        {
            await _offers.DeleteAsync(offer.Id, ct);
        }

        await _products.DeleteVariantAsync(productId, variant.Id, ct);
    }

    private async Task<Guid> UpsertOfferAsync(Offer? offer, Guid? productId, Guid? variantId, string? unit, bool priceOnRequest, CancellationToken ct)
    {
        if (offer is null)
        {
            return (await _offers.CreateAsync(
                new CreateOfferRequest(productId, variantId, OfferName, BillingPeriod.OneTime, Now, Status: OfferStatus.Active, Unit: unit, PriceOnRequest: priceOnRequest),
                ct)).Id;
        }

        await _offers.UpdateAsync(
            offer.Id,
            new UpdateOfferRequest(offer.Name, offer.BillingPeriod, offer.ValidFrom, offer.ValidUntil, offer.Description, OfferStatus.Active, Json.Element(offer.Eligibility), offer.SortOrder, unit, priceOnRequest),
            ct);
        return offer.Id;
    }

    /// <summary>
    /// Keeps one current list price in the currency. Prices in other currencies and other price types are left alone.
    /// No amount (a draft not priced yet) removes the price.
    /// </summary>
    private async Task SetPriceAsync(Guid offerId, decimal? amount, string currency, CancellationToken ct)
    {
        Price? current = await Db.Prices.AsNoTracking()
            .Where(p => p.OfferId == offerId && p.DeletedAt == null && p.Status == PriceStatus.Active && p.Currency == currency && p.PriceType == PriceType.List)
            .OrderByDescending(p => p.ValidFrom)
            .FirstOrDefaultAsync(ct);
        if (amount is null)
        {
            if (current is not null)
            {
                await _offers.DeletePriceAsync(offerId, current.Id, ct);
            }

            return;
        }

        if (current is null)
        {
            await _offers.AddPriceAsync(offerId, new CreatePriceRequest(amount.Value, currency, PriceType.List, Now), ct);
        }
        else if (current.Amount != amount)
        {
            await _offers.UpdatePriceAsync(offerId, current.Id, new UpdatePriceRequest(amount.Value, currency, PriceType.List, current.ValidFrom, current.ValidUntil, PriceStatus.Active), ct);
        }
    }

    private async Task ApplyAvailabilityAsync(Guid productId, ItemAvailabilityInput input, CancellationToken ct)
    {
        Availability? row = await Db.Availability.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ProductId == productId && a.DeletedAt == null && a.Region == AllRegions, ct);
        AvailabilityStatus status = input.Available ? AvailabilityStatus.Active : AvailabilityStatus.Inactive;
        if (row is null)
        {
            await _availability.CreateAsync(
                new CreateAvailabilityRequest(productId, null, AllRegions, Now, StockQty: input.Quantity, Status: status, Mode: input.Mode, LeadTimeDays: input.LeadTimeDays),
                ct);
            return;
        }

        await _availability.UpdateAsync(
            row.Id,
            new UpdateAvailabilityRequest(AllRegions, row.ValidFrom, row.ValidUntil, input.Quantity, row.Capacity, status, input.Mode, input.LeadTimeDays),
            ct);
    }

    // ---- the default payment rule ---------------------------------------------

    public async Task<PaymentDefaultResponse> GetPaymentDefaultAsync(CancellationToken ct)
    {
        string? rule = await Db.Catalogs.AsNoTracking()
            .Where(x => x.Key == CatalogKey && x.DeletedAt == null)
            .Select(x => x.PaymentRule)
            .FirstOrDefaultAsync(ct);
        return new PaymentDefaultResponse(PaymentRule.FromJson(rule));
    }

    public async Task<PaymentDefaultResponse> SetPaymentDefaultAsync(PaymentRule rule, CancellationToken ct)
    {
        PaymentRule kept = PaymentRule.Validate(rule, "rule");
        return await WriteAsync(async c =>
        {
            CatalogEntity found = await EnsureCatalogAsync(c);
            CatalogEntity catalog = await Db.Catalogs.FirstAsync(x => x.Id == found.Id, c);
            string json = kept.ToJson();
            if (string.Equals(catalog.PaymentRule, json, StringComparison.Ordinal))
            {
                return new PaymentDefaultResponse(kept);
            }

            PaymentRule? before = PaymentRule.FromJson(catalog.PaymentRule);
            catalog.PaymentRule = json;
            Stamp(catalog, created: false);
            Audit(AuditActions.Update, "catalog_payment_rule", catalog.Id, before, kept);

            // The items that follow the default are paid by the new terms now: each is sent again, so the AI has them.
            foreach (Guid id in await FollowingDefaultAsync(catalog.Id, c))
            {
                ItemEvents.Touch(id);
            }

            return new PaymentDefaultResponse(kept);
        }, ct);
    }

    /// <summary>The catalog's live and draft services and made-to-order items without their own payment rule.</summary>
    private async Task<List<Guid>> FollowingDefaultAsync(Guid catalogId, CancellationToken ct)
    {
        Guid? serviceType = await Db.ProductTypes.AsNoTracking().Where(t => t.Key == ServiceTypeKey).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        return await Db.Products.AsNoTracking()
            .Where(p => p.CatalogId == catalogId && p.DeletedAt == null && p.Status != ProductStatus.Retired && p.PaymentRule == null)
            .Where(p => p.ProductTypeId == serviceType
                || Db.Availability.Any(a => a.ProductId == p.Id && a.VariantId == null && a.DeletedAt == null && a.Mode == AvailabilityMode.MadeToOrder))
            .Select(p => p.Id)
            .ToListAsync(ct);
    }

    // ---- defaults ------------------------------------------------------------

    private async Task<CatalogEntity> EnsureCatalogAsync(CancellationToken ct)
    {
        CatalogEntity? catalog = await Db.Catalogs.AsNoTracking().FirstOrDefaultAsync(x => x.Key == CatalogKey && x.DeletedAt == null, ct);
        if (catalog is not null)
        {
            return catalog;
        }

        CatalogResponse created = await _catalogs.CreateAsync(new CreateCatalogRequest(CatalogKey, "Products and services", DefaultCurrency), ct);
        return await Db.Catalogs.AsNoTracking().FirstAsync(x => x.Id == created.Id, ct);
    }

    private async Task<Guid> EnsureTypeAsync(ItemKind kind, CancellationToken ct)
    {
        string key = TypeKeyOf(kind);
        ProductType? type = await Db.ProductTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Key == key, ct);
        if (type is not null)
        {
            return type.Id;
        }

        CreateProductTypeRequest request = kind switch
        {
            ItemKind.Service => new CreateProductTypeRequest(key, "Service", ProductTypeKind.Service),
            ItemKind.Food => new CreateProductTypeRequest(key, "Food", ProductTypeKind.Good),
            ItemKind.Digital => new CreateProductTypeRequest(key, "Digital item", ProductTypeKind.Good),
            _ => new CreateProductTypeRequest(key, "Product", ProductTypeKind.Good),
        };
        return (await _types.CreateAsync(request, ct)).Id;
    }

    private static string TypeKeyOf(ItemKind kind) => kind switch
    {
        ItemKind.Service => ServiceTypeKey,
        ItemKind.Food => FoodTypeKey,
        ItemKind.Digital => DigitalTypeKey,
        _ => ProductTypeKey,
    };

    private async Task<string> FreeSlugAsync(Guid catalogId, string name, CancellationToken ct)
    {
        string baseSlug = Guards.Slugify(name);
        baseSlug = baseSlug[..Math.Min(baseSlug.Length, Limits.MaxSlugLength - 8)].TrimEnd('-');
        List<string> taken = await Db.Products.AsNoTracking()
            .Where(p => p.CatalogId == catalogId && p.DeletedAt == null && p.Slug.StartsWith(baseSlug))
            .Select(p => p.Slug)
            .ToListAsync(ct);
        string slug = baseSlug;
        for (int n = 2; taken.Contains(slug); n++)
        {
            slug = $"{baseSlug}-{n}";
        }

        return slug;
    }

    private static string NewSku(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 11)].ToUpperInvariant();

    // ---- validation ----------------------------------------------------------

    private void ValidateSave(SaveItemRequest request)
    {
        RequireSaveableStatus(request.Status);
        bool draft = request.Status == ProductStatus.Draft;
        ValidatePricing(request.Pricing, draft);
        if (request.Availability is null)
        {
            if (!draft)
            {
                throw new ValidationException("availability is required to make an item live.");
            }
        }
        else
        {
            ValidateAvailability(request.Availability);
        }

        Guards.OptionalText(request.Duration, "duration", MaxWordsLength);
        Guards.OptionalText(request.LeadTime, "lead_time", MaxWordsLength);
        if (request.Photos is { } photos)
        {
            if (photos.Count > MaxPhotos)
            {
                throw new ValidationException($"An item can have at most {MaxPhotos} photos.");
            }

            if (photos.Distinct(StringComparer.Ordinal).Count() != photos.Count)
            {
                throw new ValidationException("Each photo may appear once.");
            }
        }

        if (request.FormDraft is { } form && (form.ValueKind != JsonValueKind.Object || form.GetRawText().Length > MaxFormDraftLength))
        {
            throw new ValidationException($"form_draft must be a JSON object of at most {MaxFormDraftLength} characters.");
        }

        if (request.Payment is { } payment)
        {
            PaymentRule.Validate(payment);
            bool madeToOrder = request.Availability?.Mode == AvailabilityMode.MadeToOrder;
            if (request.Kind == ItemKind.Digital
                || (request.Kind is ItemKind.Product or ItemKind.Food && request.Availability is not null && !madeToOrder))
            {
                throw new ValidationException("payment is for services and made-to-order items; ready-made and digital items are paid in full.");
            }
        }
    }

    private void RequireSaveableStatus(ProductStatus status)
    {
        if (status is not (ProductStatus.Draft or ProductStatus.Published))
        {
            throw new ValidationException("status must be draft or published.");
        }

        if (status == ProductStatus.Published && !CatalogScopes.Grants(Tenant.Scopes, CatalogScopes.Publish))
        {
            throw new ForbiddenException("Making an item live needs permission to publish; save it as a draft instead.");
        }
    }

    /// <summary>A draft may leave amounts out; a live item is priced in full.</summary>
    private static void ValidatePricing(ItemPricingInput? pricing, bool draft)
    {
        if (pricing is null)
        {
            throw new ValidationException("pricing is required.");
        }

        int variantCount = pricing.Variants?.Count ?? 0;
        switch (pricing.Mode)
        {
            case PricingMode.Single:
                if (pricing.Amount is null && !draft)
                {
                    throw new ValidationException("pricing.amount is required for a single price.");
                }

                if (variantCount > 0)
                {
                    throw new ValidationException("pricing.variants is only for mode variants.");
                }

                break;
            case PricingMode.Variants:
                if (variantCount == 0)
                {
                    throw new ValidationException("pricing.variants needs at least one variant.");
                }

                if (variantCount > MaxVariants)
                {
                    throw new ValidationException($"An item can have at most {MaxVariants} variants.");
                }

                if (pricing.Amount is not null)
                {
                    throw new ValidationException("pricing.amount is not used with variants; give each variant its amount.");
                }

                if (pricing.Variants!.Where(v => v.Id is not null).GroupBy(v => v.Id).Any(g => g.Count() > 1))
                {
                    throw new ValidationException("Each variant id may appear once.");
                }

                foreach (ItemVariantInput variant in pricing.Variants!)
                {
                    Guards.RequireText(variant.Name, "pricing.variants.name", Limits.MaxNameLength);
                    if (variant.Amount is null && !draft)
                    {
                        throw new ValidationException("Each variant needs an amount to make the item live.");
                    }
                }

                break;
            case PricingMode.OnRequest:
                if (pricing.Amount is not null || variantCount > 0 || pricing.Per is not null)
                {
                    throw new ValidationException("A price on request has no amount, per or variants.");
                }

                break;
        }
    }

    private static void ValidateAvailability(ItemAvailabilityInput? availability)
    {
        if (availability is null)
        {
            throw new ValidationException("availability is required.");
        }

        if (availability.Quantity is not null && availability.Mode != AvailabilityMode.InStock)
        {
            throw new ValidationException("availability.quantity is only for mode in_stock.");
        }

        if (availability.Quantity is < 0)
        {
            throw new ValidationException("availability.quantity must not be negative.");
        }
    }

    // ---- reading -------------------------------------------------------------

    /// <summary>Live and on offer: no row of its own says it is off or sold out. Items with no availability recorded count as available.</summary>
    private Expression<Func<Product, bool>> IsAvailable()
        => p => !Db.Availability.Any(a => a.ProductId == p.Id && a.DeletedAt == null
            && (a.Status == AvailabilityStatus.Inactive || (a.Mode == AvailabilityMode.InStock && a.StockQty == 0)));

    private static Expression<Func<Product, bool>> Not(Expression<Func<Product, bool>> predicate)
        => Expression.Lambda<Func<Product, bool>>(Expression.Not(predicate.Body), predicate.Parameters);

    private static ItemKind KindOf(string typeKey) => typeKey switch
    {
        ServiceTypeKey => ItemKind.Service,
        FoodTypeKey => ItemKind.Food,
        DigitalTypeKey => ItemKind.Digital,
        _ => ItemKind.Product,
    };

    private async Task<IReadOnlyList<ItemResponse>> ShapeAsync(List<Product> products, CancellationToken ct)
    {
        if (products.Count == 0)
        {
            return [];
        }

        List<Guid> ids = products.Select(p => p.Id).ToList();
        List<Guid> typeIds = products.Select(p => p.ProductTypeId).Distinct().ToList();
        List<Guid> catalogIds = products.Select(p => p.CatalogId).Distinct().ToList();
        List<Guid> categoryIds = products.Where(p => p.CategoryId != null).Select(p => p.CategoryId!.Value).Distinct().ToList();

        Dictionary<Guid, string> typeKeys = await Db.ProductTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Key, ct);
        Dictionary<Guid, string> currencies = await Db.Catalogs.AsNoTracking().Where(x => catalogIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.DefaultCurrency, ct);
        Dictionary<Guid, string> categories = await Db.Categories.AsNoTracking().Where(x => categoryIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        List<ProductVariant> variants = await Db.ProductVariants.AsNoTracking().Where(v => ids.Contains(v.ProductId) && v.DeletedAt == null).ToListAsync(ct);
        List<Guid> variantIds = variants.Select(v => v.Id).ToList();
        List<Offer> offers = await Db.Offers.AsNoTracking()
            .Where(o => o.DeletedAt == null && ((o.ProductId != null && ids.Contains(o.ProductId.Value)) || (o.VariantId != null && variantIds.Contains(o.VariantId.Value))))
            .ToListAsync(ct);
        List<Guid> offerIds = offers.Select(o => o.Id).ToList();
        List<Price> prices = await Db.Prices.AsNoTracking()
            .Where(p => offerIds.Contains(p.OfferId) && p.DeletedAt == null && p.Status == PriceStatus.Active && p.PriceType == PriceType.List)
            .ToListAsync(ct);
        List<Availability> availability = await Db.Availability.AsNoTracking()
            .Where(a => a.ProductId != null && ids.Contains(a.ProductId.Value) && a.DeletedAt == null)
            .ToListAsync(ct);
        HashSet<Guid> soldOut = (await Db.Availability.AsNoTracking()
            .Where(a => a.VariantId != null && variantIds.Contains(a.VariantId.Value) && a.DeletedAt == null && a.Status == AvailabilityStatus.Inactive)
            .Select(a => a.VariantId!.Value)
            .ToListAsync(ct)).ToHashSet();
        List<MediaAsset> photos = await Db.Media.AsNoTracking()
            .Where(m => ids.Contains(m.ProductId) && m.VariantId == null && m.Kind == MediaKind.Image && m.DeletedAt == null)
            .ToListAsync(ct);
        Dictionary<Guid, ItemAiStatus> aiStatus = await Db.ItemAiStatus.AsNoTracking().Where(a => ids.Contains(a.ProductId)).ToDictionaryAsync(a => a.ProductId, ct);
        Dictionary<Guid, string> photoKeys = photos.ToDictionary(m => m.Id, m => m.S3Key);

        return products.Select(p =>
        {
            string currency = currencies.GetValueOrDefault(p.CatalogId, DefaultCurrency);
            decimal? AmountOf(Offer? offer)
            {
                if (offer is null)
                {
                    return null;
                }

                List<Price> own = prices.Where(x => x.OfferId == offer.Id).OrderByDescending(x => x.ValidFrom).ToList();
                return (own.FirstOrDefault(x => x.Currency == currency) ?? own.FirstOrDefault())?.Amount;
            }

            List<ProductVariant> ownVariants = variants.Where(v => v.ProductId == p.Id).OrderBy(v => v.SortOrder).ThenBy(v => v.Sku, StringComparer.Ordinal).ToList();
            Offer? productOffer = offers.Where(o => o.ProductId == p.Id).OrderBy(o => o.SortOrder).ThenBy(o => o.CreatedAt).FirstOrDefault();

            ItemPricing pricing;
            if (ownVariants.Count > 0)
            {
                List<ItemVariant> shaped = ownVariants.Select(v => new ItemVariant(v.Id, v.Name, AmountOf(offers.FirstOrDefault(o => o.VariantId == v.Id)), !soldOut.Contains(v.Id))).ToList();
                List<decimal> amounts = shaped.Where(v => v.Amount is not null).Select(v => v.Amount!.Value).ToList();
                string? per = offers.FirstOrDefault(o => o.VariantId != null && ownVariants.Any(v => v.Id == o.VariantId))?.Unit;
                pricing = new ItemPricing(PricingMode.Variants, currency, null, per, amounts.Count > 0 ? amounts.Min() : null, amounts.Count > 0 ? amounts.Max() : null, shaped);
            }
            else if (productOffer is { PriceOnRequest: true })
            {
                pricing = new ItemPricing(PricingMode.OnRequest, currency, null, null, null, null, []);
            }
            else if (AmountOf(productOffer) is { } amount)
            {
                pricing = new ItemPricing(PricingMode.Single, currency, amount, productOffer!.Unit, amount, amount, []);
            }
            else
            {
                pricing = new ItemPricing(null, currency, null, null, null, null, []);
            }

            Availability? row = availability.Where(a => a.ProductId == p.Id).OrderBy(a => a.Region == AllRegions ? 0 : 1).ThenBy(a => a.Region, StringComparer.Ordinal).FirstOrDefault();
            ItemAvailability? shapedAvailability = row is null
                ? null
                : new ItemAvailability(row.Mode, row.Status == AvailabilityStatus.Active, row.StockQty, row.LeadTimeDays);
            ItemCategory? category = p.CategoryId is { } cid && categories.TryGetValue(cid, out string? categoryName) ? new ItemCategory(cid, categoryName) : null;

            List<ItemPhoto> ownPhotos = photos.Where(m => m.ProductId == p.Id).OrderBy(m => m.SortOrder).ThenBy(m => m.CreatedAt)
                .Select(m => new ItemPhoto(m.S3Key, _photos.UrlFor(m.S3Key))).ToList();
            JsonElement? formDraft = p.FormDraft is { } draft ? JsonDocument.Parse(draft).RootElement.Clone() : null;

            return new ItemResponse(p.Id, p.Name, KindOf(typeKeys[p.ProductTypeId]), category, p.Description, p.Status, pricing, shapedAvailability, p.CreatedAt, p.UpdatedAt,
                p.Duration, p.LeadTime, ownPhotos, formDraft, p.Hidden, ItemAiView.Of(aiStatus.GetValueOrDefault(p.Id), photoKeys),
                PaymentRule.FromJson(p.PaymentRule));
        }).ToList();
    }
}
