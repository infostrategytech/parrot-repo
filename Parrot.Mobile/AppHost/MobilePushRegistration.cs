using Microsoft.Maui.Storage;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The phone's push token, as Firebase gives it (at first start, and again whenever Firebase replaces it), kept on the
/// phone so the API can be told after a restart. <see cref="Changed"/> also fires when push is turned on or off here,
/// or allowed in the phone's settings, so <see cref="MobilePushRegistration"/> tells the API.
/// </summary>
public static class MobilePushDevice
{
    private const string TokenKey = "yara.push.token";

    public static event Action? Changed;

    public static string? Token => Preferences.Default.Get(TokenKey, (string?)null);

    public static void SetToken(string? token)
    {
        token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        if (token == Token) return;
        if (token is null) Preferences.Default.Remove(TokenKey);
        else Preferences.Default.Set(TokenKey, token);
        Changed?.Invoke();
    }

    /// <summary>Push was turned on or off, or the app came back to the screen (the phone's settings may have changed).</summary>
    public static void Nudge() => Changed?.Invoke();
}

/// <summary>
/// Tells the API where this phone's push goes: PUT api/auth/push-token while someone is signed in and push is on here
/// (switched on in yára and allowed by the phone), DELETE api/auth/push-token when it's turned off. Signing out needs
/// nothing more: the API ends the session, and its token with it. Each change is sent once; one that fails (offline)
/// goes again at the next change, as the session renews every few minutes.
/// </summary>
public sealed class MobilePushRegistration(MobileApiSession api, IMobilePush push)
{
    private const string Path = "api/auth/push-token";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _sent;

    public void Start()
    {
        if (!push.Available) return;
        api.Changed += Sync;
        MobilePushDevice.Changed += Sync;
        Sync();
        _ = FetchTokenAsync();
    }

    private void Sync() => _ = SyncAsync();

    private async Task SyncAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (api.Current is not { SessionId: { } session })
            {
                _sent = null;
                return;
            }

            var on = push.Enabled && await push.PermissionAsync() == MobilePushPermission.Allowed;
            var token = on ? MobilePushDevice.Token : null;
            // On, but Firebase hasn't given a token yet: the API keeps the one it has until it comes.
            if (on && token is null) return;
            var state = $"{session:N}|{token}";
            if (state == _sent) return;
            if (token is null) await api.SendOkAsync(HttpMethod.Delete, Path, null, CancellationToken.None);
            else await api.SendOkAsync(HttpMethod.Put, Path, new { token }, CancellationToken.None);
            _sent = state;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UnauthorizedAccessException) { }
        finally
        {
            _gate.Release();
        }
    }

    // Firebase gives a token once at first start (OnNewToken); this reads the current one at every start, in case that
    // was missed. With no Google Play services, or offline, there's none yet: OnNewToken brings it when there is.
    private static async Task FetchTokenAsync()
    {
#if ANDROID
        try
        {
            var token = await Android.Gms.Extensions.TasksExtensions.AsAsync<Java.Lang.String>(Firebase.Messaging.FirebaseMessaging.Instance.GetToken());
            MobilePushDevice.SetToken(token?.ToString());
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or InvalidOperationException or TaskCanceledException) { }
#else
        await Task.CompletedTask;
#endif
    }
}
