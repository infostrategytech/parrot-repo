using System.Net;
using System.Net.Http.Json;


namespace Parrot.Mobile.AppHost;

/// <summary>
/// The devices signed in to the account, from the API (since 4 December 2026): GET api/auth/sessions, DELETE
/// api/auth/sessions/{id} and POST api/auth/sessions/sign-out-others. Each answer is read again from the server, so
/// the list only ever shows what it confirmed. The phone signs itself out from the account menu, never from here.
/// </summary>
public sealed class ApiMobileSessions(MobileApiSession api) : IMobileSessions
{
    public bool Available => api.Current is not null;

    public async Task<IReadOnlyList<MobileAccountSession>> ReadAsync(CancellationToken token)
    {
        using var response = await SendAsync(HttpMethod.Get, "api/auth/sessions", token);
        var rows = await response.Content.ReadFromJsonAsync<List<SessionRow>>(token) ?? throw new HttpRequestException("No sessions came back.");
        return rows.Select(ToSession).ToList();
    }

    public async Task<IReadOnlyList<MobileAccountSession>> RevokeAsync(string sessionId, CancellationToken token)
    {
        if (!Guid.TryParse(sessionId, out var id)) throw new InvalidOperationException("That device couldn't be found.");
        // Already ended (404) is the outcome asked for: the list read next shows it gone.
        using (var _ = await SendAsync(HttpMethod.Delete, $"api/auth/sessions/{id:D}", token, allowNotFound: true)) { }
        return await ReadAsync(token);
    }

    public async Task<IReadOnlyList<MobileAccountSession>> RevokeOthersAsync(CancellationToken token)
    {
        using (var _ = await SendAsync(HttpMethod.Post, "api/auth/sessions/sign-out-others", token)) { }
        return await ReadAsync(token);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, CancellationToken token, bool allowNotFound = false)
    {
        var session = api.Current ?? throw new UnauthorizedAccessException("Sign in first.");
        using var request = api.Authorized(method, path);
        var response = await api.SendAsync(request, token, session);
        if (response.StatusCode == HttpStatusCode.Unauthorized) { response.Dispose(); throw new UnauthorizedAccessException("Sign in again."); }
        if (response.IsSuccessStatusCode || allowNotFound && response.StatusCode == HttpStatusCode.NotFound) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw new HttpRequestException($"Sessions answered {(int)status}.", null, status);
    }

    // "mobile" is this app on a phone, named by the phone ("Google Pixel 8"); a browser is named from its user agent
    // ("Chrome on Windows"), or as the web names itself ("Web browser"); anything else by what it called itself. An empty
    // Device means the name stands alone. This phone is in use now, whatever its last refresh says.
    private static MobileAccountSession ToSession(SessionRow row)
    {
        var name = row.DeviceName?.Trim() ?? "";
        var agent = name.Contains("Mozilla/", StringComparison.Ordinal);
        var (browser, device, mobile) = row.Client switch
        {
            "mobile" => ("yára app", name.Length > 0 ? name : "a phone", true),
            // The app before it named itself (4 December 2026): Android's own agent, "Dalvik/2.1.0 (Linux; U; Android 17;
            // Pixel 7 Build/…)"; the phone's model is in it.
            _ when name.StartsWith("Dalvik/", StringComparison.Ordinal) => ("yára app",
                System.Text.RegularExpressions.Regex.Match(name, @";s*([^;()]+?)s+Build/") is { Success: true } model ? model.Groups[1].Value : "an Android phone", true),
            _ when agent => (BrowserOf(name), DeviceOf(name), IsPhone(name)),
            "web" => (name.Length > 0 ? name : "Web browser", "", false),
            _ => (name.Length > 0 ? name : "Unknown device", "", false),
        };
        var lastActive = row.Current ? DateTimeOffset.UtcNow : new DateTimeOffset(DateTime.SpecifyKind(row.LastUsedAt, DateTimeKind.Utc));
        return new(row.Id.ToString("D"), browser, device, mobile, row.Current, lastActive);
    }

    private static string BrowserOf(string agent) =>
        agent.Contains("Edg/", StringComparison.Ordinal) ? "Edge"
        : agent.Contains("OPR/", StringComparison.Ordinal) ? "Opera"
        : agent.Contains("Firefox/", StringComparison.Ordinal) ? "Firefox"
        : agent.Contains("Chrome/", StringComparison.Ordinal) || agent.Contains("CriOS/", StringComparison.Ordinal) ? "Chrome"
        : agent.Contains("Safari/", StringComparison.Ordinal) ? "Safari"
        : "A browser";

    private static string DeviceOf(string agent) =>
        agent.Contains("iPhone", StringComparison.Ordinal) ? "iPhone"
        : agent.Contains("iPad", StringComparison.Ordinal) ? "iPad"
        : agent.Contains("Android", StringComparison.Ordinal) ? "Android"
        : agent.Contains("Windows", StringComparison.Ordinal) ? "Windows"
        : agent.Contains("Mac OS", StringComparison.Ordinal) ? "Mac"
        : agent.Contains("CrOS", StringComparison.Ordinal) ? "Chromebook"
        : agent.Contains("Linux", StringComparison.Ordinal) ? "Linux"
        : "a computer";

    private static bool IsPhone(string agent) => agent.Contains("iPhone", StringComparison.Ordinal) || agent.Contains("Android", StringComparison.Ordinal) && agent.Contains("Mobile", StringComparison.Ordinal);

    private sealed record SessionRow(Guid Id, string? Client, string? DeviceName, string? IpAddress, DateTime SignedInAt, DateTime LastUsedAt, DateTime ExpiresAt, bool Current);
}
