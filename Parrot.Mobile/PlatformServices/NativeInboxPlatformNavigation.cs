using Microsoft.Maui.ApplicationModel;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.PlatformServices;

/// <summary>HTTPS only, in the operating system's handler, never inside the signed-in WebView.</summary>
public sealed class NativeInboxPlatformNavigation : IInboxPlatformNavigation
{
    public async Task<bool> OpenAsync(InboxPlatformLink link, CancellationToken token)
    {
        if (!link.IsSafe) throw new InvalidOperationException("This platform link isn't available.");
        token.ThrowIfCancellationRequested();
        return await MainThread.InvokeOnMainThreadAsync(() => Launcher.Default.OpenAsync(new Uri(link.Url)));
    }
}
