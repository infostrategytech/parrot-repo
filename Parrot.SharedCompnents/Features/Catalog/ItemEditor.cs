using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Parrot.SharedComponents.DesignSystem;
using Parrot.Web.Features.Dashboard.Catalog.ConceptE;

namespace Parrot.Web.Features.Dashboard.Catalog;

/// <summary>
/// One item being added or changed (designer, 23 November 2026: the phone's item page, with the web form's rules).
/// It holds what the person has typed, as typed, and turns it into a <see cref="CatalogEntry"/> the way the web's
/// ItemForm does: three ways to price (one price, variants written the owner's way, or price on request), availability
/// as one of three, a count only where it's one number, and the same checks with the same words. The web form keeps its
/// own copy for now; it can move onto this one without changing what it does.
/// </summary>
public sealed class ItemEditor
{
    public const string PriceSingle = "single", PriceVariants = "variants", PriceAsk = "ask";
    public const int MaxVersions = 60, MaxPhotos = 4;
    private static readonly Regex PerWord = new(@"^per\s+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public sealed class VersionRow
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string? Price { get; set; }
        public bool SoldOut { get; set; }
    }

    private readonly CatalogEntry? _original;
    private readonly string _initial;

    public ItemEditor(CatalogEntry? item, string? currencyCode = null)
    {
        _original = item;
        var source = item ?? new CatalogEntry();
        Currency = CurrencyAmount.Code(item?.CurrencyCode ?? currencyCode);
        Photos = [.. source.Photos];
        Name = source.Name;
        Kind = source.Kind;
        Description = source.Description;
        Category = source.Group;
        // A starting price ("from ₦15,000") has no choice of its own: it reads as the single price.
        PriceType = source.PriceType == Catalog.PriceType.OnRequest ? "ask" : source.PriceType == Catalog.PriceType.From ? "from" : "fixed";
        Price = source.Price is { } price ? Grouped(Amount(price)) : null;
        Unit = PerWord.Replace(source.PriceUnit, string.Empty);
        // A new item starts available: a vendor adds what they have (as the web's posts default).
        Now = item is null ? "now" : source.AvailabilityIsUnconfirmed ? string.Empty : !source.IsAvailable ? "out" : source.MadeToOrder ? "order" : "now";
        Time = source.Kind == CatalogKind.Service ? source.Duration : source.LeadTime;
        Stock = source.TracksStock && !source.HasOptions && source.Stock is { } stock ? stock.ToString(CultureInfo.InvariantCulture) : null;

        // The variants it's sold in, one row each. An older item's combinations ("M / Indigo") read as one name each;
        // one counted to 0 reads as sold out.
        if (source.HasOptions)
        {
            HasVersions = true;
            Versions = [.. source.Variants.Select(variant => new VersionRow
            {
                Name = variant.Key.Replace(" / ", " "),
                Price = (variant.Price ?? source.Price) is { } amount ? Grouped(Amount(amount)) : null,
                SoldOut = !variant.IsAvailable || source.TracksStock && variant.Stock is not > 0,
            })];
            Price = null;
        }
        if (source.Status == CatalogStatus.Draft && source.EditorDraft is { } draft)
        {
            PriceType = draft.Pricing == PriceAsk ? "ask" : source.PriceType == Catalog.PriceType.From ? "from" : "fixed";
            HasVersions = draft.Pricing == PriceVariants;
            Price = draft.Price; Stock = draft.Stock; Unit = draft.Unit;
            Versions = [.. draft.Variants.Select(row => new VersionRow { Name = row.Name, Price = row.Price, SoldOut = row.SoldOut })];
        }
        _initial = Stamp();
    }

    public string Currency { get; }
    public List<string> Photos { get; set; }
    public string Name { get; set; }
    public CatalogKind Kind { get; private set; }
    public string Description { get; set; }
    public string Category { get; set; }
    public string PriceType { get; private set; }
    public string? Price { get; set; }
    public string Unit { get; set; }
    /// <summary>"now", "order" (made to order) or "out"; empty when an older item never said.</summary>
    public string Now { get; set; }
    public string Time { get; set; }
    public string? Stock { get; set; }
    public bool HasVersions { get; private set; }
    public List<VersionRow> Versions { get; private set; } = [];

    public bool IsNew => _original is null || string.IsNullOrEmpty(_original.Id);
    public bool IsDraft => IsNew || CatalogReadiness.IsDraft(_original!);
    public CatalogEntry? Original => _original;
    public bool HasChanges => Stamp() != _initial;

    /// <summary>Saved as a draft is offered while it isn't on the list yet.</summary>
    public bool CanSaveDraft => IsDraft;
    public string PrimaryLabel => IsDraft ? "Add item" : "Save changes";

    // ── Type ──────────────────────────────────────────────────────────────────────────────────────────────────
    public static readonly CatalogKind[] Kinds = [CatalogKind.Product, CatalogKind.Food, CatalogKind.Service, CatalogKind.Digital];

    public void ChooseKind(CatalogKind kind)
    {
        Kind = kind;
        if (kind is CatalogKind.Service or CatalogKind.Digital && Now == "order") Now = "now";
    }

    // ── Price ─────────────────────────────────────────────────────────────────────────────────────────────────
    public static readonly IReadOnlyList<SegmentedOption<string>> PricingChoices =
        [new(PriceSingle, "Single price"), new(PriceVariants, "Variants"), new(PriceAsk, "Price on request")];

    public string Pricing => PriceType == "ask" ? PriceAsk : HasVersions ? PriceVariants : PriceSingle;
    public string PriceLabel => PriceType == "from" ? "Starting price" : "Price";
    public string Symbol => CurrencyAmount.Symbol(Currency);

    public void SetPricing(string value)
    {
        if (value == Pricing) return;
        // Variants to a single price: the price they all share carries over.
        if (value == PriceSingle && HasVersions && UsableVersions.Select(row => Money(row.Price)).Distinct().ToList() is [decimal same]) Price = Grouped(Amount(same));
        // A single price to variants: two to fill in, at the price already there.
        if (value == PriceVariants && Versions.Count == 0) Versions = [new VersionRow { Price = Price }, new VersionRow { Price = Price }];
        PriceType = value == PriceAsk ? "ask" : "fixed";
        if (value != PriceAsk) HasVersions = value == PriceVariants;
    }

    public bool PriceInvalid => Pricing == PriceSingle && (Price ?? string.Empty).Trim().Length > 0 && Money(Price) is not > 0;
    public bool PriceMissing => Pricing == PriceSingle && Money(Price) is not > 0;

    public static string NameOf(VersionRow row) => string.Join(' ', row.Name.Replace(" / ", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
    public static bool RowStarted(VersionRow row) => row.Name.Trim().Length > 0 || (row.Price ?? string.Empty).Trim().Length > 0;
    public List<VersionRow> UsableVersions => [.. Versions.Where(RowStarted)];
    public bool Twice(VersionRow row) => NameOf(row).Length > 0
        && Versions.Any(other => other != row && string.Equals(NameOf(other), NameOf(row), StringComparison.OrdinalIgnoreCase));
    // A sold-out variant can wait for its price; one customers can buy needs it.
    public static bool RowPriceWrong(VersionRow row) =>
        (row.Price ?? string.Empty).Trim().Length > 0 ? Money(row.Price) is not > 0 : !row.SoldOut;

    public void AddVersion() { if (Versions.Count < MaxVersions) Versions.Add(new VersionRow()); }

    // A copy just under it: the quickest way to the next variant (UK 14 blue after UK 14 red).
    public void Duplicate(VersionRow row)
    {
        if (Versions.Count >= MaxVersions) return;
        Versions.Insert(Versions.IndexOf(row) + 1, new VersionRow { Name = row.Name, Price = row.Price, SoldOut = row.SoldOut });
    }

    public void Remove(VersionRow row) { if (Versions.Count > 1) Versions.Remove(row); }

    public string? VersionsIssue()
    {
        if (Pricing != PriceVariants) return null;
        var rows = UsableVersions;
        if (rows.Count == 0) return "Add at least one variant, or choose Single price.";
        if (rows.Any(row => NameOf(row).Length == 0)) return "Name each variant, such as UK 6 blue, or remove the ones you don't need.";
        if (rows.FirstOrDefault(Twice) is { } twice) return $"{NameOf(twice)} is listed twice. Change or remove one.";
        if (rows.Any(row => (row.Price ?? string.Empty).Trim().Length > 0 && Money(row.Price) is not > 0)) return "Enter positive prices with up to 2 decimal places.";
        if (rows.Any(row => !row.SoldOut && Money(row.Price) is not > 0)) return "Add a price for every available variant.";
        if (!rows.Any(row => Money(row.Price) is > 0)) return "Add at least one variant price, even if all variants are sold out.";
        return null;
    }

    // ── Availability ──────────────────────────────────────────────────────────────────────────────────────────
    public IReadOnlyList<SegmentedOption<string>> NowOptions => Kind switch
    {
        CatalogKind.Service => [new("now", "Taking bookings"), new("out", "Not for now")],
        CatalogKind.Digital => [new("now", "Available"), new("out", "Not for now")],
        _ => [new("now", "Available now"), new("order", "Made to order"), new("out", "Sold out for now")],
    };

    // Counted as one number: a product or food sold at one price.
    public bool CountsStock => Kind is CatalogKind.Product or CatalogKind.Food && Pricing != PriceVariants;
    public bool StockInvalid => !string.IsNullOrWhiteSpace(Stock) && NumberText.Integer(Stock, 999999) is null;

    // ── Checks, in the web form's order and words ─────────────────────────────────────────────────────────────
    public enum Field { Name, Price, Stock, Variants, Availability, Other }

    /// <summary>What stops adding it (Add item / Save changes), and where; null when nothing does.</summary>
    public (string Message, Field Where)? Issue()
    {
        if (Name.Trim().Length == 0) return ("Give it a name.", Field.Name);
        if (Pricing == PriceSingle && (PriceInvalid || PriceMissing))
            return (PriceInvalid ? "Enter a positive price with up to 2 decimal places." : "Add a price, or choose Price on request.", Field.Price);
        if (Now == "now" && CountsStock && StockInvalid) return ("Use a whole number for how many you have.", Field.Stock);
        if (VersionsIssue() is { } versions) return (versions, Field.Variants);
        if (string.IsNullOrEmpty(Now)) return ("Choose whether customers can have it now.", Field.Availability);
        if (CatalogReadiness.Issue(Capture()) is { } issue) return (issue, Field.Other);
        return null;
    }

    /// <summary>What stops saving it as a draft; null when nothing does.</summary>
    public string? DraftIssue() => Name.Trim().Length is 0 or > 80 ? "Give your draft a name of 80 characters or fewer." : null;

    /// <summary>The item to add or save live.</summary>
    public CatalogEntry Live()
    {
        var entry = Capture();
        entry.Status = CatalogStatus.Live;
        entry.EditorDraft = null;
        return entry;
    }

    /// <summary>The item as a draft, keeping what was typed exactly so it comes back as it was.</summary>
    public CatalogEntry Draft()
    {
        var entry = Capture();
        entry.Status = CatalogStatus.Draft;
        entry.EditorDraft = new CatalogEditorDraft
        {
            Pricing = Pricing, Price = Price, Stock = Stock, Unit = Unit,
            Variants = [.. Versions.Select(row => new CatalogVariantDraft(row.Name, row.Price, row.SoldOut))],
        };
        return entry;
    }

    // As ItemForm.CaptureDraft: only what the chosen pricing shows is kept, and an older item's shape is kept when
    // only its words changed.
    private CatalogEntry Capture()
    {
        var ask = Pricing == PriceAsk;
        var rows = Pricing == PriceVariants ? UsableVersions : [];
        var entry = _original?.Copy() ?? new CatalogEntry();
        entry.CurrencyCode = Currency;
        entry.Name = Name.Trim();
        entry.Kind = Kind;
        entry.Group = Category.Trim();
        entry.Description = Description.Trim();
        entry.Photos = [.. Photos];

        entry.PriceType = ask ? Catalog.PriceType.OnRequest : PriceType == "from" ? Catalog.PriceType.From : Catalog.PriceType.Fixed;
        entry.Price = Pricing == PriceSingle ? Money(Price) : null;
        entry.PriceUnit = Pricing != PriceSingle || Unit.Trim().Length == 0 ? string.Empty : $"per {PerWord.Replace(Unit.Trim(), string.Empty)}";
        if (Pricing == PriceVariants && _original is { HasOptions: true }) entry.PriceUnit = _original.PriceUnit;

        var versions = rows.DistinctBy(NameOf, StringComparer.OrdinalIgnoreCase).ToList();
        entry.Options = versions.Count == 0 ? [] : [new ItemOption { Name = PriceWords.VariantList, Values = [.. versions.Select(NameOf)] }];
        entry.Variants = [.. versions.Select(row => new ItemVariant { Key = NameOf(row), Price = Money(row.Price), IsAvailable = !row.SoldOut })];
        if (Pricing == PriceVariants && _original is { HasOptions: true }
            && _original.Variants.Select(variant => string.Join(' ', variant.Key.Replace(" / ", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries)))
                .SequenceEqual(versions.Select(NameOf)))
        {
            entry.Options = [.. _original.Options.Select(option => option.Copy())];
            entry.Price = _original.Price;
            entry.Variants = [.. versions.Select((row, index) =>
            {
                var before = _original.Variants[index];
                var variant = before.Copy();
                if (Money(row.Price) != (before.Price ?? _original.Price)) variant.Price = Money(row.Price);
                variant.IsAvailable = !row.SoldOut;
                variant.Stock = null;
                return variant;
            })];
        }

        entry.IsAvailable = Now != "out";
        entry.AvailabilityIsUnconfirmed = string.IsNullOrEmpty(Now);
        if (entry.Kind is CatalogKind.Product or CatalogKind.Food) entry.MadeToOrder = Now == "order";
        if (entry.Kind == CatalogKind.Service) entry.Duration = Time.Trim();
        else if (entry.MadeToOrder) entry.LeadTime = Time.Trim();
        if (CountsStock && Now == "now" && !entry.HasOptions)
        {
            var counted = int.TryParse(Stock, NumberStyles.None, CultureInfo.InvariantCulture, out var stock);
            entry.TracksStock = counted;
            entry.Stock = counted ? stock : entry.Stock;
        }
        else if (entry.HasOptions)
        {
            entry.TracksStock = false;
            entry.Stock = null;
            foreach (var variant in entry.Variants) variant.Stock = null;
        }
        entry.Status = CatalogStatus.Draft;
        entry.EditorDraft = null;
        return entry;
    }

    private string Stamp() => JsonSerializer.Serialize(new
    {
        Photos, Name, Kind, Description, Category, PriceType, Price, Unit, Now, Time, Stock, HasVersions,
        Versions = Versions.Select(row => new { row.Name, row.Price, row.SoldOut }),
    });

    // Naira as people type it (12000, 12,000, 12k, ₦1.2m): null when it isn't an amount above zero.
    public static decimal? Money(string? text) => NumberText.Decimal(text) is { } amount && amount > 0 ? amount : null;
    // An amount as it reads best once typed: 58k becomes 58,000. Anything else stays as typed, to be corrected.
    public static string? Grouped(string? text) => Money(text) is { } amount ? amount.ToString("#,0.##", CultureInfo.InvariantCulture) : text;
    private static string Amount(decimal amount) => amount.ToString("0.############################", CultureInfo.InvariantCulture);
}
