using Microsoft.JSInterop;

namespace Parrot.SharedComponents.Features;

/// <summary>The yára website, opened outside the app for what's set up there, not on the phone yet (Accelerate, from
/// the phone's Overview; designer, 23 November 2026). Only yarahq.com, and only a path on it.</summary>
public static class YaraWebsite
{
    public const string Root = "https://yarahq.com";
    /// <summary>Where Accelerate (getting paid in the chat) is set up: the web's Tools.</summary>
    public const string Tools = "/dashboard/tools";

    public static string Url(string path) =>
        path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains("://", StringComparison.Ordinal)
            ? Root + path
            : throw new ArgumentException("Only a path on yarahq.com can be opened.", nameof(path));
}

public interface IYaraWebsite
{
    /// <summary>Opens the page in the browser, never inside the app. False when it couldn't be opened.</summary>
    Task<bool> OpenAsync(string path, CancellationToken token);
}

/// <summary>The phone preview in a browser: a new tab.</summary>
public sealed class BrowserYaraWebsite(IJSRuntime js) : IYaraWebsite
{
    public async Task<bool> OpenAsync(string path, CancellationToken token)
    {
        await js.InvokeVoidAsync("open", token, YaraWebsite.Url(path), "_blank", "noopener,noreferrer");
        return true;
    }
}
