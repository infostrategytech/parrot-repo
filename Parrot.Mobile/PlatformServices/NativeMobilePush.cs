using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using Parrot.Mobile.AppHost;
using Parrot.Web.Features.Notifications;

namespace Parrot.Mobile.PlatformServices;

/// <summary>
/// Android: yára's notifications in the phone's own tray and lock screen, on one channel per group (so each can have
/// its own sound, or be silenced, in Android's settings), opening the page they're about when tapped. The permission is
/// asked only when the person chooses to, and once Android stops showing its prompt, Settings sends them to the
/// phone's own page for yára instead. Pushes from the API (YaraMessagingService) are shown the same way. iPhone comes
/// with the Mac: until then it says it isn't available.
/// </summary>
public sealed class NativeMobilePush : IMobilePush
{
    public const string RouteExtra = "yara.route";
    private const string AskedKey = "yara.notifications.asked", EnabledKey = "yara.notifications.on";

    public bool Available => OperatingSystem.IsAndroid();

    // Kept on this phone, and on to start: turning push on in Android is the person's yes. Sounds are Android's own, per channel.
    public bool Enabled => Preferences.Default.Get(EnabledKey, true);
    public void SetEnabled(bool on)
    {
        Preferences.Default.Set(EnabledKey, on);
        // The API starts or stops sending to this phone.
        MobilePushDevice.Nudge();
    }

    public Task<MobilePushPermission> PermissionAsync() => MainThread.InvokeOnMainThreadAsync(State);

    public Task<MobilePushPermission> RequestAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
#if ANDROID
        if (State() != MobilePushPermission.NotAsked) return State();
        Preferences.Default.Set(AskedKey, true);
        try { await Permissions.RequestAsync<Permissions.PostNotifications>(); }
        catch (Exception error) when (error is PermissionException or InvalidOperationException) { }
        MobilePushDevice.Nudge();
        return State();
#else
        await Task.CompletedTask;
        return MobilePushPermission.Unsupported;
#endif
    });

    public void OpenSettings() => MainThread.BeginInvokeOnMainThread(() =>
    {
#if ANDROID
        var context = Platform.AppContext;
        var intent = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Android.Content.Intent(Android.Provider.Settings.ActionAppNotificationSettings).PutExtra(Android.Provider.Settings.ExtraAppPackage, context.PackageName)
            : new Android.Content.Intent(Android.Provider.Settings.ActionApplicationDetailsSettings, Android.Net.Uri.Parse("package:" + context.PackageName));
        intent.AddFlags(Android.Content.ActivityFlags.NewTask);
        try { context.StartActivity(intent); }
        catch (Android.Content.ActivityNotFoundException) { AppInfo.Current.ShowSettingsUI(); }
#endif
    });

    public Task ShowAsync(MobilePushMessage message) => MainThread.InvokeOnMainThreadAsync(() =>
    {
#if ANDROID
        if (!Enabled || State() != MobilePushPermission.Allowed) return;
        var context = Platform.AppContext;
        EnsureChannels(context);
        var channel = NotificationPush.Channel(message.Channel);
        var open = new Android.Content.Intent(context, typeof(MainActivity));
        open.SetAction("yara.notification." + message.GroupKey);
        open.PutExtra(RouteExtra, message.Route);
        open.AddFlags(Android.Content.ActivityFlags.SingleTop | Android.Content.ActivityFlags.ClearTop);
        var pending = Android.App.PendingIntent.GetActivity(context, message.GroupKey.GetHashCode(), open,
            Android.App.PendingIntentFlags.UpdateCurrent | Android.App.PendingIntentFlags.Immutable);
        var color = Microsoft.Maui.Platform.ColorExtensions.ToPlatform(NativeThemePalette.Brand()).ToArgb();
        // What a lock screen set to hide sensitive content shows instead: the headline alone.
        var headlineOnly = new AndroidX.Core.App.NotificationCompat.Builder(context, channel.Id)
            .SetSmallIcon(Resource.Drawable.yara_notification)!
            .SetContentTitle(message.Title)!
            .SetColor(color)!
            .Build();
        var builder = new AndroidX.Core.App.NotificationCompat.Builder(context, channel.Id)
            .SetSmallIcon(Resource.Drawable.yara_notification)!
            .SetContentTitle(message.Title)!
            .SetAutoCancel(true)!
            .SetContentIntent(pending)!
            .SetColor(color)!
            .SetCategory(channel.Interrupts ? AndroidX.Core.App.NotificationCompat.CategoryReminder : AndroidX.Core.App.NotificationCompat.CategoryStatus)!
            .SetPriority(channel.Interrupts ? AndroidX.Core.App.NotificationCompat.PriorityHigh : AndroidX.Core.App.NotificationCompat.PriorityDefault)!
            // The detail shows wherever the phone shows notification content; the phone's own privacy setting decides
            // the lock screen, as for messaging apps.
            .SetVisibility(AndroidX.Core.App.NotificationCompat.VisibilityPrivate)!
            .SetPublicVersion(headlineOnly)!
            .SetNumber(message.Count)!;
        if (!string.IsNullOrWhiteSpace(message.Detail))
        {
            builder.SetContentText(message.Detail);
            // Long details open to their full text when the notification is expanded.
            builder.SetStyle(new AndroidX.Core.App.NotificationCompat.BigTextStyle().BigText(message.Detail));
        }
        AndroidX.Core.App.NotificationManagerCompat.From(context)!.Notify(message.GroupKey, 1, builder.Build());
#endif
    });

    public Task ClearAsync(string groupKey) => MainThread.InvokeOnMainThreadAsync(() =>
    {
#if ANDROID
        AndroidX.Core.App.NotificationManagerCompat.From(Platform.AppContext)!.Cancel(groupKey, 1);
#endif
    });

#if ANDROID
    private static MobilePushPermission State()
    {
        var context = Platform.AppContext;
        if (AndroidX.Core.App.NotificationManagerCompat.From(context)!.AreNotificationsEnabled()) return MobilePushPermission.Allowed;
        // Before Android 13 there's no prompt: off means it was turned off in the phone's settings.
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return MobilePushPermission.Blocked;
        if (!Preferences.Default.Get(AskedKey, false)) return MobilePushPermission.NotAsked;
        // Refused once, Android still asks again; refused twice, only the phone's settings can turn it on.
        return Permissions.ShouldShowRationale<Permissions.PostNotifications>() ? MobilePushPermission.NotAsked : MobilePushPermission.Blocked;
    }

    private static bool _channels;
    private static void EnsureChannels(Android.Content.Context context)
    {
        if (_channels || !OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        if (context.GetSystemService(Android.Content.Context.NotificationService) is not Android.App.NotificationManager manager) return;
        foreach (var info in NotificationPush.Channels)
        {
            var channel = new Android.App.NotificationChannel(info.Id, info.Name,
                info.Interrupts ? Android.App.NotificationImportance.High : Android.App.NotificationImportance.Default) { Description = info.Description };
            // No lock-screen override on the channel: each notification's own (private, with a headline-only public
            // version) and the phone's privacy setting decide.
            manager.CreateNotificationChannel(channel);
        }
        _channels = true;
    }
#else
    private static MobilePushPermission State() => MobilePushPermission.Unsupported;
#endif
}
