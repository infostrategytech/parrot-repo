using Parrot.SharedComponents.Services;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Reads a voice note's audio so its bars can show the real shape of what was said (designer, 7 December 2026). The
/// API's signed media links play in the page but the page isn't allowed to read them, so the app reads them instead:
/// only links on the API's own address, and only voice-note sized files.
/// </summary>
public sealed class MobileVoiceNoteAudio(MobileApiSession api) : IVoiceNoteAudio
{
    private const long MaxBytes = 16 * 1024 * 1024;

    public async Task<byte[]?> ReadAsync(string url, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps
            || api.Http.BaseAddress is not { } home || !string.Equals(address.Host, home.Host, StringComparison.OrdinalIgnoreCase)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        using var response = await api.Http.SafeSendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync(token);
        return bytes.Length > MaxBytes ? null : bytes;
    }
}
