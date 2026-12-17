using Android.App;
using Firebase.Messaging;
using Parrot.Mobile.AppHost;
using Parrot.Web.Features.Notifications;

namespace Parrot.Mobile;

/// <summary>
/// Firebase's way into the app: a new push token, and each push the API sends. The API sends data-only messages, so
/// this runs whether yára is open, in the background or closed, and the push is shown as every yára notification is
/// (NativeMobilePush): on its channel, stacked by group, opening the page it's about. Push turned off here, or not
/// allowed by the phone, or no one signed in here, shows nothing; with yára on screen the in-app banner says it.
/// </summary>
[Service(Exported = false)]
[IntentFilter(["com.google.firebase.MESSAGING_EVENT"])]
public sealed class YaraMessagingService : FirebaseMessagingService
{
    public override void OnNewToken(string token) => MobilePushDevice.SetToken(token);

    public override void OnMessageReceived(RemoteMessage message)
    {
        // Signed out on this phone: nothing is shown, even if the API didn't hear of it (signed out offline, so its
        // session, and the token on it, lasted).
        if (IPlatformApplication.Current?.Services.GetService(typeof(MobileApiSession)) is not MobileApiSession { Current: not null }) return;
        // yára on screen: the bell slides it down as a banner instead (designer, 25 November 2026), so it isn't said twice.
        // Android says so itself: the app's own state starts as on screen even when Firebase woke it in the background.
        if (OnScreen()) return;
        if (NotificationPush.Read(message.Data is { } data ? new Dictionary<string, string>(data) : null) is not { } push) return;
        var shown = new PlatformServices.NativeMobilePush().ShowAsync(new MobilePushMessage(
            push.Channel, push.GroupKey, push.Title, MobileNotificationLinks.Route(push.Link), push.Count, push.Detail));
        // Called off the main thread; Android may stop the app once this returns, so the notification is posted first.
        try { shown.Wait(TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { }
    }

    private static bool OnScreen()
    {
        var state = new ActivityManager.RunningAppProcessInfo();
        ActivityManager.GetMyMemoryState(state);
        return state.Importance == Importance.Foreground;
    }
}
