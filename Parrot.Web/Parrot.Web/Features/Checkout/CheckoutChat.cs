namespace Parrot.Web.Features.Checkout;

/// <summary>
/// The chat a checkout came from, read from its ChatUrl, so the way back says where it goes ("Message Adire Lagos on
/// WhatsApp") with that app's own mark in its own colour.
/// </summary>
public static class CheckoutChat
{
    /// <summary>The ChannelIcon key: whatsapp, instagram or facebook; null for a chat link the page doesn't know.</summary>
    public static string? Channel(string? url) =>
        url is null ? null
        : url.StartsWith("https://wa.me/", StringComparison.OrdinalIgnoreCase) ? "whatsapp"
        : url.StartsWith("https://ig.me/", StringComparison.OrdinalIgnoreCase) ? "instagram"
        : url.StartsWith("https://m.me/", StringComparison.OrdinalIgnoreCase) ? "facebook"
        : null;

    /// <summary>"Message Adire Lagos on WhatsApp", or without the app when it isn't known.</summary>
    public static string Label(string business, string? url) => Channel(url) switch
    {
        "whatsapp" => $"Message {business} on WhatsApp",
        "instagram" => $"Message {business} on Instagram",
        "facebook" => $"Message {business} on Messenger",
        _ => $"Message {business}",
    };
}
