using System.Globalization;
using Parrot.Catalog.Application.Contracts;
using Parrot.Catalog.Domain.Enums;

namespace Parrot.Catalog.Infrastructure.Services;

/// <summary>One field of an item that a save changed, in the Products &amp; Services screens' words.</summary>
public sealed record ItemActivityChange(string Field, string? From, string? To);

/// <summary>
/// What the activity log says about an item: its fields as the screens show them, so an edit can list what it
/// changed ("Price: NGN 4,000 → NGN 4,500"). Photos are counted rather than listed; long text is kept to its start.
/// </summary>
public static class ItemActivity
{
    public const string Added = "added";
    public const string Edited = "edited";
    public const string Published = "published";
    public const string Deleted = "deleted";

    /// <summary>Only the availability changed, from the list's quick switch.</summary>
    public const string AvailabilityChanged = "availability";

    private const int MaxValue = 300;

    public static IReadOnlyList<ItemActivityChange> Changes(ItemResponse before, ItemResponse after)
    {
        List<ItemActivityChange> changes = [];
        IReadOnlyList<(string Field, string? Value)> was = Facts(before);
        IReadOnlyList<(string Field, string? Value)> now = Facts(after);
        for (int i = 0; i < was.Count; i++)
        {
            if (!string.Equals(was[i].Value, now[i].Value, StringComparison.Ordinal))
            {
                changes.Add(new ItemActivityChange(was[i].Field, was[i].Value, now[i].Value));
            }
        }

        return changes;
    }

    private static IReadOnlyList<(string Field, string? Value)> Facts(ItemResponse item) =>
    [
        ("Name", item.Name),
        ("Category", item.Category?.Name),
        ("Description", Clip(item.Description)),
        ("Price", Price(item.Pricing)),
        ("Availability", Availability(item.Availability)),
        ("Duration", Text(item.Duration)),
        ("Lead time", Text(item.LeadTime)),
        ("Photos", item.Photos is { Count: > 0 } photos ? photos.Count == 1 ? "1 photo" : $"{photos.Count} photos" : null),
        ("Status", item.Status == ProductStatus.Published ? "Live" : item.Status == ProductStatus.Draft ? "Draft" : item.Status.ToString()),
    ];

    public static string? Price(ItemPricing pricing)
    {
        string Money(decimal amount) => $"{pricing.Currency} {amount.ToString("#,0.##", CultureInfo.InvariantCulture)}";
        string per = string.IsNullOrWhiteSpace(pricing.Per) ? "" : $" per {pricing.Per.Trim()}";
        return pricing.Mode switch
        {
            PricingMode.OnRequest => "On request",
            PricingMode.Variants when pricing.Variants.Count > 0 => pricing.MinAmount is { } min && pricing.MaxAmount is { } max
                ? $"{pricing.Variants.Count} options, {(min == max ? Money(min) : $"{Money(min)}–{Money(max)}")}"
                : $"{pricing.Variants.Count} options",
            _ when pricing.Amount is { } amount => Money(amount) + per,
            _ => null,
        };
    }

    public static string? Availability(ItemAvailability? availability) => availability switch
    {
        null => null,
        { Available: false } => "Not on offer",
        { Mode: AvailabilityMode.InStock, Quantity: { } quantity } => $"In stock ({quantity})",
        { Mode: AvailabilityMode.InStock } => "In stock",
        { Mode: AvailabilityMode.MadeToOrder, LeadTimeDays: { } days } => days == 1 ? "Made to order (1 day)" : $"Made to order ({days} days)",
        { Mode: AvailabilityMode.MadeToOrder } => "Made to order",
        { Mode: AvailabilityMode.Bookings } => "By booking",
        _ => null,
    };

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Clip(string? value) => Text(value) is { Length: > MaxValue } text ? text[..(MaxValue - 1)] + "…" : Text(value);
}
