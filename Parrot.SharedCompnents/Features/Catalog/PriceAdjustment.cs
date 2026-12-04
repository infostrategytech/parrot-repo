using System.Globalization;
using Parrot.SharedComponents.DesignSystem;
using Parrot.Web.Features.Dashboard.Catalog.ConceptE;

namespace Parrot.Web.Features.Dashboard.Catalog;

/// <summary>
/// Raising or lowering the prices of chosen items together (designer, 23 November 2026: the web's Change prices, on the
/// phone): by a percentage, rounded to the nearest ₦100 for naira, or by an amount; never to zero or below; items priced
/// on request stay as they are and items without a price are left out. The same rules and words as the web's
/// ChangePrices, which can move onto this class without changing what it does.
/// </summary>
public sealed class PriceAdjustment(IReadOnlyList<CatalogEntry> items)
{
    public sealed record Change(CatalogEntry Before, CatalogEntry After, string Was, string Now);

    public static readonly IReadOnlyList<SegmentedOption<string>> Directions = [new("up", "Raise"), new("down", "Lower")];

    public string Direction { get; set; } = "up";
    public string Unit { get; set; } = "percent";
    public string? Amount { get; set; }

    public IReadOnlyList<CatalogEntry> Items { get; } = items;
    public List<CatalogEntry> Priced => [.. Items.Where(item => item.PriceType != PriceType.OnRequest && PriceWords.Prices(item).Count > 0)];
    private string Currency => Priced.Select(item => CurrencyAmount.Code(item.CurrencyCode)).FirstOrDefault() ?? CurrencyAmount.LegacyCode;
    public IReadOnlyList<SegmentedOption<string>> Units => [new("percent", "%"), new("naira", CurrencyAmount.Symbol(Currency))];

    public decimal? By => NumberText.Decimal(Amount) is { } value && value > 0 && (Unit == "naira" || value < 100 || Direction == "up") ? value : null;
    public string AmountHelp => Unit == "percent" ? "Enter a positive percentage. Reductions must be below 100%." : "Enter a positive amount, such as 2,000.";

    public string? Issue
    {
        get
        {
            if (By is null) return null;
            if (Unit == "naira" && Priced.Select(item => CurrencyAmount.Code(item.CurrencyCode)).Distinct().Count() > 1)
                return "For an amount adjustment, select items in the same currency. A percentage can change different currencies.";
            try
            {
                return Priced.Any(item => PriceWords.Prices(item).Any(price => Move(price, item.CurrencyCode) <= 0))
                    ? "That would reduce a price to zero or below. Use a smaller reduction." : null;
            }
            catch (OverflowException) { return "That change is too large. Enter a smaller amount."; }
        }
    }

    public List<Change> Changes => By is null || Issue is not null ? []
        : [.. Priced.Select(item => (Before: item, After: Changed(item)))
            .Where(pair => !PriceWords.Prices(pair.Before).SequenceEqual(PriceWords.Prices(pair.After)))
            .Select(pair => new Change(pair.Before, pair.After, PriceWords.For(pair.Before).Main, PriceWords.For(pair.After).Main))];

    /// <summary>What's left out or rounded, said once under the preview.</summary>
    public string Note
    {
        get
        {
            var parts = new List<string>();
            if (Unit == "percent") parts.Add(Priced.All(item => CurrencyAmount.Code(item.CurrencyCode) == "NGN")
                ? "Rounded to the nearest ₦100." : "Rounded to 2 decimal places; naira prices keep their ₦100 rounding.");
            var asked = Items.Count(item => item.PriceType == PriceType.OnRequest);
            if (asked > 0) parts.Add($"{Plural(asked)} where customers ask for the price {(asked == 1 ? "stays" : "stay")} as {(asked == 1 ? "it is" : "they are")}.");
            var missing = Items.Count(item => item.PriceType != PriceType.OnRequest && PriceWords.Prices(item).Count == 0);
            if (missing > 0) parts.Add($"{Plural(missing)} without a price {(missing == 1 ? "is" : "are")} left out.");
            return string.Join(" ", parts);
        }
    }

    private CatalogEntry Changed(CatalogEntry item)
    {
        var changed = item.Copy();
        if (changed.Price is { } price) changed.Price = Move(price, item.CurrencyCode);
        foreach (var variant in changed.Variants)
            if (variant.Price is { } own) variant.Price = Move(own, item.CurrencyCode);
        return changed;
    }

    private decimal Move(decimal price, string? currency = null)
    {
        var by = By ?? 0;
        var sign = Direction == "up" ? 1 : -1;
        var step = CurrencyAmount.Code(currency) == "NGN" ? 100m : 0.01m;
        return Unit == "percent"
            ? Math.Round(price * (1 + sign * by / 100) / step, MidpointRounding.AwayFromZero) * step
            : price + sign * by;
    }

    public static string Plural(int count) => count == 1 ? "1 item" : $"{count.ToString(CultureInfo.InvariantCulture)} items";
}
