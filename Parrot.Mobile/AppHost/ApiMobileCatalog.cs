using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Parrot.Web.Features.Dashboard.Catalog;
using Parrot.Web.Features.Dashboard.Catalog.ConceptE;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Products &amp; Services on the real app (designer, 7 December 2026): the catalog service the web uses
/// (catalogue-api, /api/catalog/items), called as the signed-in person with the phone's own session, the web's
/// ApiCatalogStore in the phone's terms. Photos upload the moment they're picked (ICatalogPhotos) and go with the save
/// by the key the service gave them. Only against the production API: a test server's session never goes here.
/// <para>The list is kept for this person and workspace, so Products opens with what was there while it's read
/// again; every change made here updates it.</para>
/// </summary>
public sealed class ApiMobileCatalog(MobileApiSession api, HttpClient catalog) : ICatalogStore, ICatalogPhotos
{
    private static readonly Uri Address = new("https://catalogue-api.irechargetech.com/");
    private static readonly HttpClient LiveClient = Live();

    // Says it's the phone app and which phone, as the API's calls do, so the activity log can show where an item was changed from.
    private static HttpClient Live()
    {
        HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = Address };
        http.DefaultRequestHeaders.TryAddWithoutValidation("X-Yara-Client", "mobile");
        http.DefaultRequestHeaders.TryAddWithoutValidation("X-Yara-Device", MobileApiSession.DeviceName());
        return http;
    }

    public ApiMobileCatalog(MobileApiSession api) : this(api, LiveClient) { }

    /// <summary>Connected only against the production API (its session is the one the catalog accepts).</summary>
    public static bool Available => MobileBackend.Address == new Uri(MobileBackend.DefaultUrl);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    // The draft is the screens' own shape, kept as they write it.
    private static readonly JsonSerializerOptions DraftJson = new(JsonSerializerDefaults.Web);

    // The service's largest page.
    private const int PageSize = 100;

    // What the screens don't carry but the service needs back: a photo's key by its address, each item's variants'
    // ids by name (so saving keeps them), and the categories' ids by name. All for one person and workspace.
    private readonly Dictionary<string, string> _photoKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Guid>> _variantIds = new(StringComparer.Ordinal);
    private Dictionary<string, Guid>? _categoryIds;
    private string? _account;

    // The last list read (or changed here), for this account; shown at once, always read again.
    private List<CatalogEntry>? _kept;

    public (IReadOnlyList<CatalogEntry> Items, IReadOnlyList<string> Categories)? Kept() =>
        _kept is { } kept && _categoryIds is { } categories && _account is { } account && api.Current?.Account == account
            ? ([.. kept.Select(Copy)], [.. categories.Keys]) : null;

    /// <summary>Read ahead in the background (the app opening), so Products opens with the items there.</summary>
    public async Task WarmAsync()
    {
        try
        {
            Task<IReadOnlyList<CatalogEntry>> items = ListAsync(CancellationToken.None);
            await CategoriesAsync(CancellationToken.None);
            await items;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or NotSupportedException or JsonException or OperationCanceledException) { }
    }

    public async Task<IReadOnlyList<CatalogEntry>> ListAsync(CancellationToken cancellationToken = default)
    {
        string account = Account();

        List<CatalogEntry> items = [];
        for (int page = 1; ; page++)
        {
            ItemList list = await SendAsync<ItemList>(HttpMethod.Get, $"api/catalog/items?page={page}&page_size={PageSize}", null, cancellationToken);
            items.AddRange(list.Items.Select(ToEntry));
            if (list.Items.Count == 0 || page * Math.Max(1, list.PageSize) >= list.Total) break;
        }

        // The screens want oldest first, as they were added.
        items.Reverse();
        if (_account == account) _kept = items;
        return [.. items.Select(Copy)];
    }

    public async Task<CatalogEntry> CreateAsync(CatalogEntry entry, CancellationToken cancellationToken = default)
    {
        SaveItem request = await ToRequestAsync(entry, cancellationToken);
        CatalogEntry saved = ToEntry(await SendAsync<Item>(HttpMethod.Post, "api/catalog/items", request, cancellationToken, entry.Import));
        Keep(saved);
        return saved;
    }

    public async Task SaveAsync(CatalogEntry entry, CancellationToken cancellationToken = default)
    {
        SaveItem request = await ToRequestAsync(entry, cancellationToken);
        Keep(ToEntry(await SendAsync<Item>(HttpMethod.Put, $"api/catalog/items/{Uri.EscapeDataString(entry.Id)}", request, cancellationToken, entry.Import)));
    }

    public async Task SetAvailableAsync(string id, bool available, CancellationToken cancellationToken = default)
    {
        Item item = await SendAsync<Item>(HttpMethod.Get, $"api/catalog/items/{Uri.EscapeDataString(id)}", null, cancellationToken);
        AvailabilityInput change = item.Availability is { } now
            ? new AvailabilityInput(now.Mode, available, now.Mode == "in_stock" ? now.Quantity : null, now.Mode == "made_to_order" ? now.LeadTimeDays : null)
            : new AvailabilityInput(ModeOf(ToEntry(item)), available, null, null);
        Keep(ToEntry(await SendAsync<Item>(HttpMethod.Patch, $"api/catalog/items/{Uri.EscapeDataString(id)}/availability", change, cancellationToken)));
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await SendRawAsync(HttpMethod.Delete, $"api/catalog/items/{Uri.EscapeDataString(id)}", null, cancellationToken);
        _variantIds.Remove(id);
        _kept?.RemoveAll(item => item.Id == id);
    }

    public async Task<IReadOnlyList<string>> ListCategoriesAsync(CancellationToken cancellationToken = default)
        => [.. (await CategoriesAsync(cancellationToken)).Keys];

    public async Task SaveCategoriesAsync(IReadOnlyList<string> categories, CancellationToken cancellationToken = default)
    {
        foreach (string category in categories.Select(c => c.Trim()).Where(c => c.Length > 0))
            await CategoryIdAsync(category, cancellationToken);
    }

    /// <summary>A photo, uploaded as it's picked: its address goes in the item's photos, its key with the save.</summary>
    public async Task<string> UploadAsync(byte[] content, string contentType, IProgress<double>? progress, CancellationToken token)
    {
        if (contentType is not ("image/jpeg" or "image/png" or "image/webp"))
            throw new CatalogPhotoException("", 0, "Use a JPEG, PNG or WebP photo.");
        if (content.Length > 5 * 1024 * 1024)
            throw new CatalogPhotoException("", 0, "Photos can be up to 5 MB. Choose a smaller one.");
        progress?.Report(0.1);
        using ByteArrayContent file = new(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using MultipartFormDataContent form = new() { { file, "file", "photo" } };
        Photo uploaded;
        try { uploaded = await SendAsync<Photo>(HttpMethod.Post, "api/catalog/items/photos", form, token); }
        catch (HttpRequestException refused) when (PhotoRefusal(refused) is { } reason) { throw new CatalogPhotoException("", 0, reason, refused); }
        _photoKeys[uploaded.Url] = uploaded.Key;
        progress?.Report(1);
        return uploaded.Url;
    }

    // ---- the kept list ------------------------------------------------------

    // The person and workspace: a different one starts again (a renewed sign-in is the same one).
    private string Account()
    {
        string account = api.Current?.Account ?? throw new InvalidOperationException("Sign in to continue.");
        if (_account != account)
        {
            _account = account;
            _kept = null;
            _photoKeys.Clear();
            _variantIds.Clear();
            _categoryIds = null;
        }
        return account;
    }

    private void Keep(CatalogEntry saved)
    {
        if (_kept is null) return;
        int at = _kept.FindIndex(item => item.Id == saved.Id);
        if (at >= 0) _kept[at] = saved; else _kept.Add(saved);
    }

    // Each screen gets its own copy: an edit in progress never changes what's kept.
    private static CatalogEntry Copy(CatalogEntry entry) => entry.Copy();

    // ---- reading ------------------------------------------------------------

    private CatalogEntry ToEntry(Item item)
    {
        string id = item.Id.ToString();
        if (item.Category is { } category && _categoryIds is not null) _categoryIds.TryAdd(category.Name, category.Id);
        foreach (Photo photo in item.Photos ?? []) _photoKeys[photo.Url] = photo.Key;
        _variantIds[id] = item.Pricing.Variants.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);

        CatalogEntry entry = new()
        {
            Id = id,
            Kind = item.Kind switch { "service" => CatalogKind.Service, "food" => CatalogKind.Food, "digital" => CatalogKind.Digital, _ => CatalogKind.Product },
            Status = item.Status == "published" ? CatalogStatus.Live : CatalogStatus.Draft,
            Name = item.Name,
            Description = item.Description ?? string.Empty,
            Group = item.Category?.Name ?? string.Empty,
            Photos = [.. (item.Photos ?? []).Select(p => p.Url)],
            Duration = item.Duration ?? string.Empty,
            LeadTime = item.LeadTime ?? (item.Availability?.LeadTimeDays is { } days ? $"{days} {(days == 1 ? "day" : "days")}" : string.Empty),
            IsHidden = item.Hidden,
            // Its own payment rule; null follows the business's default. Carried back on save, so an edit keeps it.
            Payment = item.Payment?.ToRule(),
            Ai = item.Ai?.State switch
            {
                "updating" => AiProgress.Updating,
                "ready" => AiProgress.Ready,
                "needs_attention" => AiProgress.NeedsAttention,
                "failed" => AiProgress.Failed,
                "not_listed" => AiProgress.NotListed,
                null => null,
                _ => AiProgress.NeedsAttention,
            },
            AiPhotos = [.. (item.Ai?.Photos ?? []).Select(p => new AiPhoto(
                (item.Photos ?? []).FirstOrDefault(own => own.Key == p.PhotoKey)?.Url, p.Status, p.Caption, p.Reason))],
            AiTextReason = item.Ai?.TextReason,
            AiReportedAt = item.Ai?.ReportedAt is { } reportedAt ? new DateTimeOffset(DateTime.SpecifyKind(reportedAt, DateTimeKind.Utc)) : null,
            UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(item.UpdatedAt, DateTimeKind.Utc)),
        };

        Pricing pricing = item.Pricing;
        entry.CurrencyCode = pricing.Currency;
        string unit = pricing.Per is { Length: > 0 } per ? $"per {per}" : string.Empty;
        switch (pricing.Mode)
        {
            case "on_request":
                entry.PriceType = PriceType.OnRequest;
                break;
            case "variants":
                entry.PriceUnit = unit;
                entry.Options = [new ItemOption { Name = PriceWords.VariantList, Values = [.. pricing.Variants.Select(v => v.Name)] }];
                entry.Variants = [.. pricing.Variants.Select(v => new ItemVariant { Key = v.Name, Price = v.Amount, IsAvailable = v.Available })];
                break;
            default:
                entry.Price = pricing.Amount;
                entry.PriceUnit = unit;
                break;
        }

        if (item.Availability is { } availability)
        {
            // Hidden is off while hidden; shown again, it's on sale.
            entry.IsAvailable = item.Hidden || availability.Available;
            entry.MadeToOrder = availability.Mode == "made_to_order";
            entry.TracksStock = availability.Mode == "in_stock" && availability.Quantity is not null && !entry.HasOptions;
            entry.Stock = entry.TracksStock ? availability.Quantity : null;
        }
        else
        {
            entry.AvailabilityIsUnconfirmed = true;
        }

        if (entry.Status == CatalogStatus.Draft && item.FormDraft is { ValueKind: JsonValueKind.Object } draft)
        {
            try { entry.EditorDraft = draft.Deserialize<CatalogEditorDraft>(DraftJson); }
            catch (JsonException) { }
        }

        return entry;
    }

    // ---- writing ------------------------------------------------------------

    private async Task<SaveItem> ToRequestAsync(CatalogEntry entry, CancellationToken ct)
    {
        bool live = entry.Status == CatalogStatus.Live;
        string? per = Per(entry.PriceUnit);
        PricingInput pricing;
        if (entry.PriceType == PriceType.OnRequest)
        {
            pricing = new PricingInput("on_request", null, null, null);
        }
        else if (entry.HasOptions)
        {
            Dictionary<string, Guid> known = _variantIds.GetValueOrDefault(entry.Id) ?? [];
            pricing = new PricingInput("variants", null, per, [.. entry.Variants.Select(v => new VariantInput(
                v.Key,
                v.Price ?? entry.Price,
                known.TryGetValue(v.Key, out Guid variantId) ? variantId : null,
                v.IsAvailable && (!entry.TracksStock || v.Stock is not 0)))]);
        }
        else
        {
            pricing = new PricingInput("single", entry.Price, per, null);
        }
        pricing = pricing with { Currency = Parrot.SharedComponents.DesignSystem.CurrencyAmount.Code(entry.CurrencyCode) };

        AvailabilityInput? availability = entry.AvailabilityIsUnconfirmed && !live
            ? null
            : new AvailabilityInput(
                ModeOf(entry),
                entry.IsAvailable,
                ModeOf(entry) == "in_stock" && entry.TracksStock && !entry.HasOptions ? entry.Stock : null,
                null);

        // Every photo goes with the save, or the save stops and says which one: a photo is never left out quietly.
        List<string> photos = [];
        for (int index = 0; index < entry.Photos.Count; index++)
        {
            string photo = entry.Photos[index];
            string? key;
            try { key = await PhotoKeyAsync(photo, ct); }
            catch (HttpRequestException refused) when (PhotoRefusal(refused) is { } reason)
            {
                throw new CatalogPhotoException(photo, index + 1, reason, refused);
            }
            if (key is null) throw new CatalogPhotoException(photo, index + 1, "Remove it, then add it again from your phone.");
            photos.Add(key);
        }

        return new SaveItem(
            entry.Name.Trim(),
            KindOf(entry.Kind),
            pricing,
            availability,
            entry.Group.Trim().Length > 0 ? await CategoryIdAsync(entry.Group.Trim(), ct) : null,
            entry.Description.Trim().Length > 0 ? entry.Description.Trim() : null,
            live ? "published" : "draft",
            entry.Kind == CatalogKind.Service && entry.Duration.Trim().Length > 0 ? entry.Duration.Trim() : null,
            entry.MadeToOrder && entry.LeadTime.Trim().Length > 0 ? entry.LeadTime.Trim() : null,
            photos,
            !live && entry.EditorDraft is { } draft ? JsonSerializer.SerializeToElement(draft, DraftJson) : null,
            entry.IsHidden,
            Parrot.Web.Features.Dashboard.Paying.PayRuleBody.For(entry));
    }

    private static string KindOf(CatalogKind kind) => kind switch
    {
        CatalogKind.Service => "service",
        CatalogKind.Food => "food",
        CatalogKind.Digital => "digital",
        _ => "product",
    };

    private static string ModeOf(CatalogEntry entry) => entry.Kind == CatalogKind.Service ? "bookings" : entry.MadeToOrder ? "made_to_order" : "in_stock";

    // "per yard" as the screens write it; the service keeps "yard".
    private static string? Per(string unit)
    {
        string word = unit.Trim();
        if (word.StartsWith("per ", StringComparison.OrdinalIgnoreCase)) word = word[4..].Trim();
        return word.Length > 0 ? word : null;
    }

    // Why the catalog didn't take a photo, for the owner; null when it wasn't the photo (a dropped connection).
    private static string? PhotoRefusal(HttpRequestException refused) => refused.StatusCode switch
    {
        HttpStatusCode.RequestEntityTooLarge => "Photos can be up to 5 MB. Remove it, or choose a smaller one.",
        HttpStatusCode.UnsupportedMediaType => "Use a JPEG, PNG or WebP photo. Remove it, or choose another.",
        HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => refused.Data["said"] is string said ? said
            : "Use a JPEG, PNG or WebP photo up to 5 MB. Remove it, or choose another.",
        HttpStatusCode.ServiceUnavailable => "Photos can't be saved right now. Remove it to save the item without it, or try again later.",
        _ => null,
    };

    /// <summary>A photo as the service keeps it: one picked before it was uploaded (a data: address) is uploaded now.</summary>
    private async Task<string?> PhotoKeyAsync(string photo, CancellationToken ct)
    {
        if (_photoKeys.TryGetValue(photo, out string? key)) return key;
        if (!photo.StartsWith("data:", StringComparison.Ordinal)) return null;
        int comma = photo.IndexOf(',');
        string header = comma > 5 ? photo[5..comma] : string.Empty;
        if (comma < 0 || !header.EndsWith(";base64", StringComparison.Ordinal)) return null;
        string url = await UploadAsync(Convert.FromBase64String(photo[(comma + 1)..]), header[..^";base64".Length], null, ct);
        _photoKeys[photo] = _photoKeys[url];
        return _photoKeys[url];
    }

    private async Task<Dictionary<string, Guid>> CategoriesAsync(CancellationToken ct)
    {
        List<Category> categories = await SendAsync<List<Category>>(HttpMethod.Get, "api/catalog/categories", null, ct);
        _categoryIds = categories.GroupBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.CurrentCultureIgnoreCase);
        return _categoryIds;
    }

    private async Task<Guid> CategoryIdAsync(string name, CancellationToken ct)
    {
        Dictionary<string, Guid> known = _categoryIds ?? await CategoriesAsync(ct);
        if (known.TryGetValue(name, out Guid id)) return id;
        try
        {
            Category created = await SendAsync<Category>(HttpMethod.Post, "api/catalog/categories", new { name }, ct);
            known[created.Name] = created.Id;
            return created.Id;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            // Made meanwhile (on the web, by a teammate): use that one.
            if ((await CategoriesAsync(ct)).TryGetValue(name, out Guid existing)) return existing;
            throw;
        }
    }

    // ---- calls --------------------------------------------------------------

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct, CatalogImportTag? import = null)
    {
        using HttpResponseMessage response = await SendRawAsync(method, path, body, ct, import);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
            ?? throw new HttpRequestException("The catalog returned an empty response.");
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object? body, CancellationToken ct, CatalogImportTag? import = null)
    {
        if (!Available) throw new NotSupportedException("Products aren't connected on this device yet.");
        Account();
        // A sign-in about to run out is renewed first (the catalog takes the same one).
        if (api.Current is { CanRenew: true } now && now.Expiry - DateTimeOffset.UtcNow <= MobileApiSession.RenewAhead)
            await api.RenewAsync(ct);
        string token = api.Current?.Token is { Length: > 0 } current ? current : throw new InvalidOperationException("Sign in to continue.");
        using HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        import?.Stamp(request);
        request.Content = body switch
        {
            null => null,
            HttpContent content => content,
            _ => JsonContent.Create(body, body.GetType(), options: Json),
        };
        HttpResponseMessage response = await catalog.SafeSendAsync(request, ct);
        if (response.IsSuccessStatusCode) return response;
        string? said = await SaidAsync(response, ct);
        HttpStatusCode status = response.StatusCode;
        response.Dispose();
        HttpRequestException failed = new(said ?? $"The catalog didn't take that ({(int)status}). Try again.", null, status);
        if (said is not null) failed.Data["said"] = said;
        throw failed;
    }

    // The service's own words ({ code, message, errors }), when it gave some.
    private static async Task<string?> SaidAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (body.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (body.RootElement.TryGetProperty("errors", out JsonElement errors) && errors.ValueKind == JsonValueKind.Array
                && errors.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : null).FirstOrDefault(e => !string.IsNullOrWhiteSpace(e)) is { } first)
                return first;
            return body.RootElement.TryGetProperty("message", out JsonElement message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or OperationCanceledException) { return null; }
    }

    // ---- the service's shapes ----------------------------------------------

    private sealed record ItemList(List<Item> Items, int Total, int Page, int PageSize);

    private sealed record Item(
        Guid Id, string Name, string Kind, Category? Category, string? Description, string Status, Pricing Pricing,
        Availability? Availability, DateTime UpdatedAt, string? Duration, string? LeadTime, List<Photo>? Photos,
        JsonElement? FormDraft, bool Hidden, Ai? Ai = null,
        Parrot.Web.Features.Dashboard.Paying.PayRuleBody? Payment = null);

    private sealed record Ai(string State, DateTime? ReportedAt, string? TextReason, List<AiPhotoBody>? Photos);
    private sealed record AiPhotoBody(string? PhotoKey, string Status, string? Caption, string? Reason);
    private sealed record Category(Guid Id, string Name);
    private sealed record Pricing(string? Mode, decimal? Amount, string? Per, List<Variant> Variants, string? Currency = null);
    private sealed record Variant(Guid Id, string Name, decimal? Amount, bool Available = true);
    private sealed record Availability(string Mode, bool Available, int? Quantity, int? LeadTimeDays);
    private sealed record Photo(string Key, string Url);

    private sealed record SaveItem(
        string Name, string Kind, PricingInput Pricing, AvailabilityInput? Availability, Guid? CategoryId, string? Description,
        string Status, string? Duration, string? LeadTime, List<string> Photos, JsonElement? FormDraft, bool Hidden,
        Parrot.Web.Features.Dashboard.Paying.PayRuleBody? Payment);

    private sealed record PricingInput(string Mode, decimal? Amount, string? Per, List<VariantInput>? Variants, string? Currency = null);
    private sealed record VariantInput(string Name, decimal? Amount, Guid? Id, bool Available);
    private sealed record AvailabilityInput(string Mode, bool Available, int? Quantity, int? LeadTimeDays);
}
