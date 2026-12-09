using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Email two-factor on the real app. At sign-in: the code emailed when the password (or Google or Facebook) checked
/// out finishes it (POST /api/auth/two-factor/verify), and can be sent again. In Settings: turning it on (the password,
/// then a code to the account's address) and off (the password). Codes come by email only: there's no authenticator
/// app and no recovery codes.
/// </summary>
public sealed class ApiMobileTwoFactor(MobileApiSession api) : IMobileTwoFactorSignIn, IMobileEmailChallenge, IMobileEmailFactor
{
    private const string AppUnavailable = "Authenticator apps aren’t available yet. Use email codes.";
    private string? _setupId, _disableId;
    private bool? _hasPassword;

    // ---------------------------------------------------------------- Sign-in

    public bool Available => true;
    public bool HasOwnerChallenge => false;
    public bool IsEmailChallenge => true;
    public bool CanSwitchMethod => false;

    public async Task<MobileSignInResult> ConfirmAsync(string code, CancellationToken cancellationToken)
    {
        if (api.PendingTwoFactor is not { } challenge) return Problem(MobileSignInProblem.ExpiredCode);
        try
        {
            using var response = await api.Http.PostAsJsonAsync("api/auth/two-factor/verify", new { challengeId = challenge.Id, code }, cancellationToken);
            if (!response.IsSuccessStatusCode) return Problem(await SignInProblemAsync(response, cancellationToken));
            var result = await api.AcceptSignInAsync(response, cancellationToken);
            api.ClearPendingTwoFactor();
            return result;
        }
        catch (HttpRequestException) { return Problem(MobileSignInProblem.Offline); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return Problem(MobileSignInProblem.Offline); }
        catch (JsonException) { return Problem(MobileSignInProblem.Unexpected); }
    }

    public Task<string?> SwitchMethodAsync(CancellationToken token) => Task.FromResult<string?>("Codes only come by email.");

    public async Task<string?> ResendLoginAsync(CancellationToken token)
    {
        if (api.PendingTwoFactor is not { } challenge) return "Log in again to get a new code.";
        using var response = await api.Http.PostAsJsonAsync("api/auth/two-factor/resend", new { challengeId = challenge.Id }, token);
        if (response.IsSuccessStatusCode)
        {
            // The new challenge gives the sign-in another 10 minutes; codes already emailed still work with it.
            try
            {
                if (await response.Content.ReadFromJsonAsync<Resent>(token) is { Id.Length: > 0 } resent)
                    api.RenewPendingTwoFactor(challenge.Id, resent.Id);
            }
            catch (JsonException) { }
            return null;
        }
        return response.StatusCode == HttpStatusCode.TooManyRequests
            ? "Too many codes requested. Wait a few minutes, then try again."
            : await MobileApiSession.ProblemAsync(response, token);
    }

    // The API's errorCode decides whether trying again can work.
    private static async Task<MobileSignInProblem> SignInProblemAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return MobileSignInProblem.TooManyAttempts;
        return await ErrorCodeAsync(response, token) switch
        {
            "TWO_FACTOR_WRONG_CODE" => MobileSignInProblem.InvalidCode,
            "TWO_FACTOR_LOCKED" => MobileSignInProblem.TooManyAttempts,
            "TWO_FACTOR_EXPIRED" => MobileSignInProblem.ExpiredCode,
            _ => MobileSignInProblem.Unexpected,
        };
    }

    // ---------------------------------------------------------------- Settings

    public bool CanManage => api.Current is not null;
    public bool NeedsPassword => _hasPassword != false;

    public async Task LoadAsync(CancellationToken token)
    {
        try { _hasPassword = (await api.RequestAsync<Security>(HttpMethod.Get, "api/auth/security", null, token)).HasPassword; }
        // Not known: ask for the password, as before.
        catch (HttpRequestException) { _hasPassword = null; }
    }

    public async Task<string?> BeginDisableAsync(CancellationToken token)
    {
        try
        {
            var start = await api.RequestAsync<Setup>(HttpMethod.Post, "api/auth/two-factor/disable/start", null, token);
            _disableId = start.Id;
            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests) { return "Too many codes requested. Wait a few minutes, then try again."; }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) { return ex.Message; }
    }

    public async Task<string?> DisableWithCodeAsync(string code, CancellationToken token)
    {
        if (_disableId is not { } id) return "Start again.";
        try
        {
            var security = await api.RequestAsync<Security>(HttpMethod.Post, "api/auth/two-factor/disable", new { disableId = id, code }, token);
            _disableId = null;
            await KeepAsync(security.TwoFactorEnabled);
            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) { return ex.Message; }
    }
    public bool Enabled => api.Current?.TwoFactorEnabled == true;
    public bool AppEnabled => false;
    public int RecoveryCodesRemaining => 0;

    public async Task<string?> BeginAsync(string password, CancellationToken token)
    {
        try
        {
            var setup = await api.RequestAsync<Setup>(HttpMethod.Post, "api/auth/two-factor/setup", new { currentPassword = password }, token);
            _setupId = setup.Id;
            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) { return ex.Message; }
    }

    public async Task<string?> ResendSetupAsync(CancellationToken token)
    {
        if (_setupId is not { } id) return "Start setup again.";
        try
        {
            await api.RequestAsync<Setup>(HttpMethod.Post, "api/auth/two-factor/setup/resend", new { setupId = id }, token);
            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests) { return "Too many codes requested. Wait a few minutes, then try again."; }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) { return ex.Message; }
    }

    public async Task<(string? Error, IReadOnlyList<string> Codes)> EnableAsync(string code, CancellationToken token)
    {
        if (_setupId is not { } id) return ("Start setup again.", []);
        try
        {
            var security = await api.RequestAsync<Security>(HttpMethod.Post, "api/auth/two-factor/setup/confirm", new { setupId = id, code }, token);
            _setupId = null;
            await KeepAsync(security.TwoFactorEnabled);
            // No recovery codes: the page goes straight back to Security.
            return (null, []);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) { return (ex.Message, []); }
    }

    public async Task<string?> DisableAsync(string password, CancellationToken token)
    {
        try
        {
            var security = await api.RequestAsync<Security>(HttpMethod.Post, "api/auth/two-factor/disable", new { currentPassword = password }, token);
            await KeepAsync(security.TwoFactorEnabled);
            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is not null) { return ex.Message; }
    }

    public void CancelSetup() => _setupId = _disableId = null;

    public Task<MobileRecoveryCodesResult> ReplaceRecoveryCodesAsync(string password, string proof, CancellationToken token) =>
        Task.FromResult(new MobileRecoveryCodesResult([], "Recovery codes aren’t available."));

    public Task<(string? Error, MobileAuthenticatorSetup? Setup)> BeginAppAsync(string password, CancellationToken token) =>
        Task.FromResult<(string?, MobileAuthenticatorSetup?)>((AppUnavailable, null));

    public Task<(string? Error, IReadOnlyList<string> Codes)> EnableAppAsync(string code, CancellationToken token) =>
        Task.FromResult<(string?, IReadOnlyList<string>)>((AppUnavailable, []));

    public Task<string?> RemoveAppAsync(string password, string proof, CancellationToken token) => Task.FromResult<string?>(AppUnavailable);

    // The kept session says whether two-factor is on, so Security shows it without asking the API each time.
    private async Task KeepAsync(bool enabled)
    {
        if (api.Current is not { } current || current.TwoFactorEnabled == enabled) return;
        current.TwoFactorEnabled = enabled;
        await api.KeepAsync(current);
    }

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("errorCode", out var code)
                   && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static MobileSignInResult Problem(MobileSignInProblem problem) => new(null, problem);

    private sealed record Setup(string Id, string Email);
    private sealed record Resent(string Id);
    private sealed record Security(bool TwoFactorEnabled, bool HasPassword = true);
}
