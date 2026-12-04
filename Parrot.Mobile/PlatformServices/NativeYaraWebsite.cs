using Microsoft.Maui.ApplicationModel;
using Parrot.SharedComponents.Features;

namespace Parrot.Mobile.PlatformServices;

/// <summary>yarahq.com in the phone's browser, never inside the signed-in WebView.</summary>
public sealed class NativeYaraWebsite : IYaraWebsite
{
    public async Task<bool> OpenAsync(string path, CancellationToken token)
    {
        var url = new Uri(YaraWebsite.Url(path));
        token.ThrowIfCancellationRequested();
        return await MainThread.InvokeOnMainThreadAsync(() => Launcher.Default.OpenAsync(url));
    }
}
