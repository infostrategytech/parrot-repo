namespace Parrot.SharedComponents.DesignSystem.Mobile;

/// <summary>Presentation data only. The host supplies authorised destinations and real counts.</summary>
public sealed record MobileNavigationItem(string Key, string Label, string Href, IconName Glyph, int? Count = null);

/// <summary>
/// A screen's one main action ("Add product"), shown as a round + above the tab bar's right end. The label is read out,
/// not shown. The host decides it per screen; null shows nothing (designer, 12 November 2026, style F).
/// </summary>
public sealed record MobileScreenAction(string Label, IconName Glyph = IconName.RiAddFill);
