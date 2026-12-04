using Microsoft.JSInterop;

namespace Parrot.SharedComponents.Features.Tasks;

/// <summary>
/// Directions to where a task happens (designer, 20 November 2026: a delivery address, a pick-up point, a fitting), in
/// the phone's maps. Google Maps' public directions link: it opens the Google Maps app where it's installed (Android,
/// iPhone) and Google Maps on the web where it isn't, with the route from where the person is. The address goes as it
/// was typed; nothing is looked up or stored here.
/// </summary>
public static class TaskDirections
{
    public static string Url(string address) =>
        "https://www.google.com/maps/dir/?api=1&destination=" + Uri.EscapeDataString(address.Trim());
}

public interface ITaskDirections { Task<bool> OpenAsync(string address, CancellationToken token); }

/// <summary>In a browser (the phone preview): a new tab, never this one.</summary>
public sealed class BrowserTaskDirections(IJSRuntime js) : ITaskDirections
{
    public async Task<bool> OpenAsync(string address, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(address)) return false;
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", token, "./_content/Parrot.SharedComponents/js/mobile-inbox.js");
        return await module.InvokeAsync<bool>("openMap", token, TaskDirections.Url(address));
    }
}
