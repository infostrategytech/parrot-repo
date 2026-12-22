using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;

namespace Parrot.Mobile
{
    // SingleTop: a tapped notification comes back to this same screen (OnNewIntent) instead of starting a second app.
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
        ScreenOrientation = ScreenOrientation.Portrait, WindowSoftInputMode = SoftInput.AdjustResize,
        ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.FontScale)]
    public class MainActivity : MauiAppCompatActivity
    {
        private MobileBackCallback? _mobileBack;
        private AppHost.MobileHostState? _host;

        // BlazorWebView registers its own browser-history Back callback. Add
        // the phone shell's callback after WebView setup so sheets get first
        // refusal instead of dismissing AND navigating the page behind them.
        public void InstallMobileBackHandler(AppHost.MobileHostState host)
        {
            _host = host;
            _mobileBack?.Remove();
            _mobileBack?.Dispose();
            _mobileBack = new MobileBackCallback(this, host);
            OnBackPressedDispatcher.AddCallback(this, _mobileBack);
        }

        // A tapped notification: the page it's about. From a closed app (OnCreate) the shell opens it once it's ready.
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            OpenFromNotification(Intent);
        }

        // Whether yára is on screen: any of its screens started. A relaunch can stop an older one after the new one shows,
        // so a count, not the last event.
        private static int _visible;
        protected override void OnStart()
        {
            base.OnStart();
            _visible++;
            Host()?.SetForeground(true);
            // Notifications may have been allowed or turned off in the phone's settings meanwhile: the API is told.
            AppHost.MobilePushDevice.Nudge();
        }

        protected override void OnStop()
        {
            base.OnStop();
            _visible = Math.Max(0, _visible - 1);
            if (_visible == 0) Host()?.SetForeground(false);
        }

        private static AppHost.MobileHostState? Host() =>
            IPlatformApplication.Current?.Services.GetService(typeof(AppHost.MobileHostState)) as AppHost.MobileHostState;

        protected override void OnNewIntent(Android.Content.Intent? intent)
        {
            base.OnNewIntent(intent);
            OpenFromNotification(intent);
        }

        private static void OpenFromNotification(Android.Content.Intent? intent)
        {
            if (intent?.GetStringExtra(PlatformServices.NativeMobilePush.RouteExtra) is not { Length: > 0 } route) return;
            intent.RemoveExtra(PlatformServices.NativeMobilePush.RouteExtra);
            // Opened from a notification's button (Open chat, Review): off the tray, as tapping the notification does.
            if (intent.GetStringExtra(PlatformServices.NativeMobilePush.DismissExtra) is { Length: > 0 } shown)
            {
                intent.RemoveExtra(PlatformServices.NativeMobilePush.DismissExtra);
                PlatformServices.NativeMobilePush.Dismiss(Android.App.Application.Context, shown);
            }
            Host()?.RequestRoute(route);
        }

        protected override void OnPostResume()
        {
            base.OnPostResume();
            if (_host is not null) InstallMobileBackHandler(_host);
        }

        protected override void OnDestroy()
        {
            _mobileBack?.Remove();
            _mobileBack?.Dispose();
            _mobileBack = null; _host = null;
            base.OnDestroy();
        }

        private sealed class MobileBackCallback(MainActivity activity, AppHost.MobileHostState host)
            : AndroidX.Activity.OnBackPressedCallback(true)
        {
            public override void HandleOnBackPressed()
            {
                if (host.TryHandleBack()) return;
                // The first screen: close the app as Android does for every app's home (kept in memory, so it reopens
                // at once). The web view's history would step back into old pages instead (designer, 13 December 2026).
                if (host.ExitsOnBack) { activity.MoveTaskToBack(true); return; }
                // Fall through to the framework only when the shell has no
                // action. Temporarily disable ourselves to avoid recursion.
                Enabled = false;
                try { activity.OnBackPressedDispatcher.OnBackPressed(); }
                finally { Enabled = true; }
            }
        }

        public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
        {
            base.OnConfigurationChanged(newConfig);
            if (Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()?.Page is MainPage page)
                page.ApplyTextScale();
        }
    }
}
