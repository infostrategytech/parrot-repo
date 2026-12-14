using Microsoft.JSInterop;

namespace Parrot.SharedComponents.Features.Inbox;

/// <summary>Same honest chat/profile/inbox fallback policy as web ChannelLinks. Never guesses an Instagram ID as a handle.</summary>
public sealed record InboxPlatformLink(string Url, string Platform, string Kind)
{
    public string Label => Kind switch { "chat" => $"Open chat in {Platform}", "profile" => $"Open profile on {Platform}", _ => $"Open {Platform} inbox" };
    public string ActionLabel => Kind switch { "chat" => "Open chat", "profile" => "View profile", _ => "Open inbox" };
    /// <summary>What to do there when it doesn't open the chat itself (the web's ChannelLinks words); none when it does.</summary>
    public string? Hint(string customerName) => Kind switch
    {
        "chat" => null,
        "profile" => $"Opens {customerName}'s {Platform} profile. Tap Message there.",
        _ => $"Opens your {Platform} inbox. Find {customerName} there.",
    };
    public bool IsSafe => Uri.TryCreate(Url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && string.IsNullOrEmpty(uri.UserInfo)
        && uri.IsDefaultPort && uri.Host is "wa.me" or "www.instagram.com" or "www.facebook.com" or "business.facebook.com" or "www.tiktok.com";
    public static InboxPlatformLink? For(string? channel, string sender, string? username = null, string? accountId = null)
    {
        switch (channel)
        {
            case "whatsapp":
                // Do not strip letters from an opaque sender ID and mistake the remaining digits for a phone.
                var phone = sender.Trim();
                if (phone.Any(c => !char.IsAsciiDigit(c) && c is not '+' and not ' ' and not '-' and not '(' and not ')')) return null;
                var digits = new string(phone.Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
                return digits.Length is >= 7 and <= 15 ? new($"https://wa.me/{digits}", "WhatsApp", "chat") : null;
            case "instagram":
                var handle = username?.TrimStart('@');
                return handle is { Length: > 0 } && handle.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_')
                    ? new($"https://www.instagram.com/{handle}/", "Instagram", "profile") : new("https://www.instagram.com/direct/inbox/", "Instagram", "inbox");
            case "facebook":
                return sender.Length > 0 && sender.All(char.IsAsciiDigit) ? new($"https://www.facebook.com/{sender}", "Messenger", "profile")
                    : new("https://business.facebook.com/latest/inbox/messenger" + (accountId is { Length: > 0 } && accountId.All(char.IsAsciiDigit) ? $"?asset_id={accountId}" : ""), "Messenger", "inbox");
            case "tiktok":
                var tiktok = username?.TrimStart('@');
                return tiktok is { Length: > 0 } && tiktok.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_')
                    ? new($"https://www.tiktok.com/@{tiktok}", "TikTok", "profile") : new("https://www.tiktok.com/messages", "TikTok", "inbox");
            default: return null;
        }
    }
}
public interface IInboxPlatformNavigation { Task<bool> OpenAsync(InboxPlatformLink link, CancellationToken token); }
public sealed class BrowserInboxPlatformNavigation(IJSRuntime js) : IInboxPlatformNavigation
{
    public async Task<bool> OpenAsync(InboxPlatformLink link, CancellationToken token)
    {
        if (!link.IsSafe) throw new InvalidOperationException("This platform link isn't available.");
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", token, "./_content/Parrot.SharedComponents/js/mobile-inbox.js");
        return await module.InvokeAsync<bool>("openPlatform", token, link.Url);
    }
}
