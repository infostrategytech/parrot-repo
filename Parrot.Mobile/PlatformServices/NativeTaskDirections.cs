using Microsoft.Maui.ApplicationModel;
using Parrot.SharedComponents.Features.Tasks;

namespace Parrot.Mobile.PlatformServices;

/// <summary>Directions in the phone's own maps app, through the operating system, never inside the signed-in WebView.</summary>
public sealed class NativeTaskDirections : ITaskDirections
{
    public async Task<bool> OpenAsync(string address, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        token.ThrowIfCancellationRequested();
        return await MainThread.InvokeOnMainThreadAsync(() => Launcher.Default.OpenAsync(new Uri(TaskDirections.Url(address))));
    }
}
