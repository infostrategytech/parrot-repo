using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Mobile.AppHost;

/// <summary>A signed-in session, as POST /api/auth/login and a workspace switch return it (the web's AuthResponse).</summary>
public sealed class MobileApiSessionData
{
    public string Token { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    /// <summary>Traded at api/auth/refresh for a new pair before ExpiresAt; it changes each time. Null in a session saved
    /// before refresh tokens, and in a workspace switch's answer (which keeps the session's own).</summary>
    public string? RefreshToken { get; set; }
    public DateTime? RefreshTokenExpiresAt { get; set; }
    public Guid? SessionId { get; set; }
    public string UserId { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>The workspace the session works in; switching workspaces issues a new session.</summary>
    public string WorkspaceId { get; set; } = "";
    public string? BusinessName { get; set; }
    public string? LogoUrl { get; set; }
    public string Role { get; set; } = "Owner";
    public List<string> Permissions { get; set; } = [];
    /// <summary>Sent instead of a session when the account has two-factor on: { id, email, … }, the code emailed.</summary>
    public JsonElement? TwoFactor { get; set; }
    /// <summary>Whether signing in asks for an emailed code, as when the session was issued (kept in step by Settings).</summary>
    public bool TwoFactorEnabled { get; set; }

    /// <summary>A session from before workspaces has none: the user's own id is their first workspace (as the web reads it).</summary>
    [JsonIgnore] public string CurrentWorkspaceId => string.IsNullOrEmpty(WorkspaceId) ? UserId : WorkspaceId;
    [JsonIgnore] public bool NeedsWorkspaceSetup => !string.IsNullOrWhiteSpace(WorkspaceId) &&
        string.IsNullOrWhiteSpace(BusinessName) && string.Equals(Role, "Owner", StringComparison.OrdinalIgnoreCase);

    /// <summary>The API's time is UTC, with or without a zone.</summary>
    [JsonIgnore] public DateTimeOffset Expiry => new(ExpiresAt.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(ExpiresAt, DateTimeKind.Utc) : ExpiresAt.ToUniversalTime());

    /// <summary>Until when the person stays signed in: while the refresh token works, or else until the token runs out.</summary>
    [JsonIgnore] public DateTimeOffset SignedInUntil => RefreshTokenExpiresAt is { } refresh && !string.IsNullOrEmpty(RefreshToken)
        ? new(refresh.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(refresh, DateTimeKind.Utc) : refresh.ToUniversalTime())
        : Expiry;

    /// <summary>Who is signed in, and to which workspace. The same across sign-in renewals (every few minutes since the short
    /// sign-ins), unlike the session itself: what was read for this person and workspace stays good (designer, 7 December 2026).</summary>
    [JsonIgnore] public string Account => $"{UserId}|{CurrentWorkspaceId}";
    [JsonIgnore] public bool CanRenew => !string.IsNullOrEmpty(RefreshToken) && SignedInUntil > DateTimeOffset.UtcNow;

    public MobileSignInResult ToSignInResult() => new(SignedInUntil, Email: Email, NeedsWorkspaceSetup: NeedsWorkspaceSetup);
}

/// <summary>
/// The real app's line to the backend (1 December 2026): the signed-in session, kept in the phone's secure storage so
/// the app opens signed in until it expires (as the web keeps its own in the browser), and the requests that carry it.
/// </summary>
public sealed class MobileApiSession
{
    private const string StorageKey = "yara.session";
    private readonly object _gate = new();
    private MobileApiSessionData? _current;

    public MobileApiSession() : this(new HttpClient { BaseAddress = MobileBackend.Address, Timeout = TimeSpan.FromSeconds(30) }, load: true) { }

    public MobileApiSession(HttpClient http, bool load = false)
    {
        Http = http;
        // Every call says it's the phone app and which phone, for the person's list of signed-in devices.
        if (!http.DefaultRequestHeaders.Contains("X-Yara-Client"))
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation("X-Yara-Client", "mobile");
            http.DefaultRequestHeaders.TryAddWithoutValidation("X-Yara-Device", DeviceName());
        }
        if (load) _current = Load();
    }

    public HttpClient Http { get; }
    public MobileApiSessionData? Current { get { lock (_gate) return _current; } }

    /// <summary>The API refused the session (401): it has ended, and the person logs in again.</summary>
    public event Action? Refused;
    public event Action? Changed;

    /// <summary>
    /// A sign-in waiting for its emailed code: the challenge to finish it with, where the code went, and why: the
    /// account has two-factor on, or this phone is new to it (<see cref="NewDevice"/>).
    /// </summary>
    public sealed record TwoFactorChallenge(string Id, string Email, string Reason = "two_factor")
    {
        public bool NewDevice => Reason == "new_device";
    }

    private TwoFactorChallenge? _pendingTwoFactor;

    /// <summary>The last sign-in that answered with a two-factor challenge, until it's finished or another starts.</summary>
    public TwoFactorChallenge? PendingTwoFactor { get { lock (_gate) return _pendingTwoFactor; } }

    public void ClearPendingTwoFactor() { lock (_gate) _pendingTwoFactor = null; }

    /// <summary>A resend answers with a new challenge (more time): finish with that one, if it's still this sign-in.</summary>
    public void RenewPendingTwoFactor(string previousId, string id)
    {
        lock (_gate)
        {
            if (_pendingTwoFactor is { } pending && pending.Id == previousId) _pendingTwoFactor = pending with { Id = id };
        }
    }

    internal async Task<MobileSignInResult> AcceptSignInAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var session = await response.Content.ReadFromJsonAsync<MobileApiSessionData>(cancellationToken);
        if (session?.TwoFactor is { ValueKind: JsonValueKind.Object } challenge)
        {
            var id = challenge.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String ? idValue.GetString() : null;
            var email = challenge.TryGetProperty("email", out var emailValue) && emailValue.ValueKind == JsonValueKind.String ? emailValue.GetString() : null;
            var reason = challenge.TryGetProperty("reason", out var reasonValue) && reasonValue.ValueKind == JsonValueKind.String ? reasonValue.GetString() : null;
            if (string.IsNullOrEmpty(id)) return new(null, MobileSignInProblem.Unexpected);
            lock (_gate) _pendingTwoFactor = new(id, email ?? "", reason ?? "two_factor");
            return new(null, MobileSignInProblem.TwoFactorRequired, Email: email);
        }
        if (session?.TwoFactor is { ValueKind: not JsonValueKind.Null })
            return new(null, MobileSignInProblem.Unexpected);
        lock (_gate) _pendingTwoFactor = null;
        if (session is not { Token.Length: > 0, UserId.Length: > 0, Email.Length: > 0 } || session.SignedInUntil <= DateTimeOffset.UtcNow)
            return new(null, MobileSignInProblem.Unexpected);
        cancellationToken.ThrowIfCancellationRequested();
        await KeepAsync(session);
        return session.ToSignInResult();
    }

    public async Task KeepAsync(MobileApiSessionData session)
    {
        session.TwoFactor = null;
        lock (_gate)
        {
            // A workspace switch answers without a refresh token: the session keeps its own.
            if (string.IsNullOrEmpty(session.RefreshToken) && _current is { RefreshToken.Length: > 0 } before && before.UserId == session.UserId)
            {
                session.RefreshToken = before.RefreshToken;
                session.RefreshTokenExpiresAt = before.RefreshTokenExpiresAt;
                session.SessionId ??= before.SessionId;
            }
            _current = session;
        }
        Changed?.Invoke();
        // If the phone can't keep it, the session still works until the app is closed.
        try { await SecureStorage.Default.SetAsync(StorageKey, JsonSerializer.Serialize(session)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    public void Clear()
    {
        bool hadSession;
        lock (_gate) { hadSession = _current is not null; _current = null; }
        if (hadSession) Changed?.Invoke();
        try { SecureStorage.Default.Remove(StorageKey); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    public HttpRequestMessage Authorized(HttpMethod method, string path)
    {
        var token = Current?.Token ?? throw new UnauthorizedAccessException("Log in first.");
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    /// <summary>Renewed this long before the token would run out.</summary>
    public static readonly TimeSpan RenewAhead = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _renewing = new(1, 1);

    /// <summary>
    /// Trades the refresh token for a new token (api/auth/refresh), one trade at a time. False when the session has
    /// ended (the API refused it); the caller's request then goes ahead and its 401 signs the person out.
    /// </summary>
    public async Task<bool> RenewAsync(CancellationToken cancellationToken)
    {
        var before = Current;
        if (before is not { CanRenew: true }) return false;
        await _renewing.WaitAsync(cancellationToken);
        try
        {
            if (Current is { } now && !ReferenceEquals(now, before) && now.Expiry - DateTimeOffset.UtcNow > RenewAhead) return true;
            using var response = await Http.PostAsJsonAsync("api/auth/refresh", new { refreshToken = before.RefreshToken }, cancellationToken);
            if (!response.IsSuccessStatusCode) return false;
            var renewed = await response.Content.ReadFromJsonAsync<MobileApiSessionData>(cancellationToken);
            if (renewed is not { Token.Length: > 0, UserId.Length: > 0 }) return false;
            await KeepAsync(renewed);
            Renewed?.Invoke(renewed.SignedInUntil);
            return true;
        }
        catch (HttpRequestException) { return false; }
        finally { _renewing.Release(); }
    }

    /// <summary>The session was renewed: it now lasts until the given time.</summary>
    public event Action<DateTimeOffset>? Renewed;

    /// <summary>Signs this phone's session out on the API (best effort: the phone forgets it either way).</summary>
    public async Task SignOutAsync(MobileApiSessionData? session, CancellationToken cancellationToken)
    {
        if (session is not { Token.Length: > 0 }) return;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/logout");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            using var _ = await Http.SafeSendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken, MobileApiSessionData? expectedSession = null)
    {
        // A token about to run out is renewed first, and the request goes with the new one.
        if (Current is { CanRenew: true } current && current.Expiry - DateTimeOffset.UtcNow <= RenewAhead
            && request.Headers.Authorization is { Scheme: "Bearer" } bearer && bearer.Parameter == current.Token
            && await RenewAsync(cancellationToken) && Current is { } fresh)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", fresh.Token);
        }

        var response = await Http.SafeSendAsync(request, cancellationToken);
        var ours = expectedSession is null || ReferenceEquals(Current, expectedSession);
        if (response.StatusCode == HttpStatusCode.Unauthorized && ours) Refused?.Invoke();
        else if (ours && await TokenTurnedAwayAsync(request, response, cancellationToken))
        {
            // The API no longer takes this token (it ran out, or the session was renewed or ended elsewhere): renew it
            // and ask again; only a session that can't be renewed signs the person out, as a 401 does.
            // A request with a body isn't sent twice: it fails once, and the next one goes with the new token.
            if (!await RenewAsync(cancellationToken)) Refused?.Invoke();
            else if (request.Content is null && Current is { } renewed)
            {
                using var again = new HttpRequestMessage(request.Method, request.RequestUri);
                foreach (var header in request.Headers) again.Headers.TryAddWithoutValidation(header.Key, header.Value);
                again.Headers.Authorization = new AuthenticationHeaderValue("Bearer", renewed.Token);
                var retried = await Http.SafeSendAsync(again, cancellationToken);
                if (!await TokenTurnedAwayAsync(again, retried, cancellationToken)) { response.Dispose(); return retried; }
                retried.Dispose();
                Refused?.Invoke();
            }
        }
        return response;
    }

    /// <summary>
    /// The API answers a signed-in request whose token it doesn't accept with 404 {"message":"Not found."} rather than
    /// 401, so an endpoint's existence isn't revealed (Parrot.Api Program.cs, OnChallenge). Only that exact answer to a
    /// request that carried a token counts; a real "not found" says what wasn't found.
    /// </summary>
    private static async Task<bool> TokenTurnedAwayAsync(HttpRequestMessage request, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.StatusCode != HttpStatusCode.NotFound || request.Headers.Authorization is not { Scheme: "Bearer" }) return false;
        try
        {
            await response.Content.LoadIntoBufferAsync(cancellationToken);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.EnumerateObject().Count() == 1
                && json.RootElement.TryGetProperty("message", out var message) && message.GetString() == "Not found.";
        }
        catch (JsonException) { return false; }
    }

    private static readonly JsonSerializerOptions WriteOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>A signed-in request whose answer is read as T. A failure throws an HttpRequestException carrying the API's message and status.</summary>
    public async Task<T> RequestAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendCheckedAsync(method, path, body is null ? null : System.Net.Http.Json.JsonContent.Create(body, options: WriteOptions), cancellationToken);
        return await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<T>(response.Content, cancellationToken)
            ?? throw new HttpRequestException("The server returned an empty response.");
    }

    /// <summary>A signed-in request with nothing to read back.</summary>
    public async Task SendOkAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendCheckedAsync(method, path, body is null ? null : System.Net.Http.Json.JsonContent.Create(body, options: WriteOptions), cancellationToken);
    }

    public async Task<HttpResponseMessage> SendCheckedAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = Authorized(method, path);
        request.Content = content;
        var response = await SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode) return response;
        using (response) throw new HttpRequestException(await ProblemAsync(response, cancellationToken), null, response.StatusCode);
    }

    /// <summary>What the API said went wrong (its { message } or { errors }), or a plain fallback.</summary>
    public static async Task<string> ProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = "Something went wrong. Check your connection and try again.";
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return text;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0 && errors[0].ValueKind == JsonValueKind.String)
                return errors[0].GetString() ?? text;
            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String) return message.GetString() ?? text;
        }
        catch (JsonException) { }
        return text;
    }

    /// <summary>A file address the API gave relative to itself, made whole so the phone can load it.</summary>
    public string? Absolute(string? url) =>
        url is null || Uri.IsWellFormedUriString(url, UriKind.Absolute) ? url : new Uri(Http.BaseAddress ?? MobileBackend.Address, url).ToString();

    /// <summary>The phone's name as the API shows it in the person's devices and the activity log ("Samsung SM-A515F").</summary>
    internal static string DeviceName()
    {
        try
        {
            var model = $"{DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}".Trim();
            return string.IsNullOrEmpty(model) ? $"{DeviceInfo.Current.Platform} phone" : model;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return "Phone"; }
    }

    // Read once as the app starts, before the first page decides whether to ask for a log-in. Off the main thread, so
    // waiting for the phone's keystore can't lock it.
    private static MobileApiSessionData? Load()
    {
        try
        {
            var json = Task.Run(() => SecureStorage.Default.GetAsync(StorageKey)).GetAwaiter().GetResult();
            var saved = json is null ? null : JsonSerializer.Deserialize<MobileApiSessionData>(json);
            // Kept while its refresh token works, though its token may have run out: the first request renews it.
            return saved is { Token.Length: > 0 } && saved.SignedInUntil > DateTimeOffset.UtcNow ? saved : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }
}

/// <summary>
/// Every network call, said the .NET way (designer, 7 December 2026: one crashed the app). Android's network layer reports
/// a request cancelled by leaving a screen as its own "Canceled" error, and some dropped connections as Java errors, which
/// screens don't expect. Here a cancelled request is an OperationCanceledException and any other failure an
/// HttpRequestException, which every screen already handles.
/// </summary>
public static class MobileNetwork
{
    public static Task<HttpResponseMessage> SafeSendAsync(this HttpClient http, HttpRequestMessage request, CancellationToken cancellationToken) =>
        SafeSendAsync(http, request, HttpCompletionOption.ResponseContentRead, cancellationToken);

    public static async Task<HttpResponseMessage> SafeSendAsync(this HttpClient http, HttpRequestMessage request, HttpCompletionOption completion, CancellationToken cancellationToken)
    {
        try { return await http.SendAsync(request, completion, cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException and not HttpRequestException) { throw Said(ex, cancellationToken); }
    }

    public static async Task<byte[]> SafeGetBytesAsync(this HttpClient http, string url, CancellationToken cancellationToken)
    {
        try { return await http.GetByteArrayAsync(url, cancellationToken); }
        catch (Exception ex) when (ex is not OperationCanceledException and not HttpRequestException) { throw Said(ex, cancellationToken); }
    }

    public static Exception Said(Exception ex, CancellationToken cancellationToken) => cancellationToken.IsCancellationRequested
        ? new OperationCanceledException("The request was cancelled.", ex, cancellationToken)
        : new HttpRequestException("The connection failed. Check your connection and try again.", ex);
}
