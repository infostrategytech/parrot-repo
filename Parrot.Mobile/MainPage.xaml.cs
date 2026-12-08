namespace Parrot.Mobile
{
    public partial class MainPage : ContentPage
    {
        private readonly AppHost.MobileHostState _host;
        private bool _dark;
#if IOS
        private Foundation.NSObject? _textObserver;
#endif
        public MainPage(AppHost.MobileHostState host)
        {
            InitializeComponent();
            // XAML explicitly allows the top edge and keeps SoftInput only at
            // the bottom. Uniform SoftInput still reserves the top in MAUI
            // (dotnet/maui#36770). CSS protects controls using real bar insets.
            _host = host;
            _dark = Application.Current?.RequestedTheme == AppTheme.Dark;
#if ANDROID
            // Android: the page follows the keyboard itself, frame by frame (KeyboardFollower), so the page is not
            // also padded for it here; that padding only arrived once the keyboard had stopped, and the message bar
            // then jumped. The navigation bar stays the CSS safe-bottom inset. iOS keeps XAML's SoftInput bottom.
            SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container, SafeAreaRegions.None, SafeAreaRegions.Container, SafeAreaRegions.None);
#endif
            blazorWebView.BlazorWebViewInitialized += (_, _) =>
            {
                ApplyAppearance(); ApplyTextScale();
#if ANDROID
                Dispatcher.Dispatch(() =>
                {
                    if (Platform.CurrentActivity is MainActivity activity) activity.InstallMobileBackHandler(_host);
                });
                // At the top of the window: MAUI's own keyboard listener (MauiWindowInsetListener) sits on the page's views
                // and stops the keyboard's frames from reaching anything below it.
                if (blazorWebView.Handler?.PlatformView is Android.Webkit.WebView web && Platform.CurrentActivity?.Window?.DecorView is { } decor)
                    AndroidX.Core.View.ViewCompat.SetWindowInsetsAnimationCallback(decor, new KeyboardFollower(web));
                // The live voice call with the AI needs the microphone in the page; everything else stays the web view's.
                if (blazorWebView.Handler?.PlatformView is Android.Webkit.WebView view && view.WebChromeClient is { } chrome && chrome is not MicrophoneWebChromeClient)
                    view.SetWebChromeClient(new MicrophoneWebChromeClient(chrome));
#endif
            };
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();
            _host.ThemeChanged += OnThemeChanged;
#if IOS
            _textObserver = UIKit.UIApplication.Notifications.ObserveContentSizeCategoryChanged(
                (_, _) => ApplyTextScale());
#endif
            ApplyAppearance();
        }
        protected override void OnDisappearing()
        {
            _host.ThemeChanged -= OnThemeChanged;
#if IOS
            _textObserver?.Dispose();
            _textObserver = null;
#endif
            base.OnDisappearing();
        }
        private void OnThemeChanged(bool dark) => MainThread.BeginInvokeOnMainThread(() =>
        {
            _dark = dark;
            ApplyAppearance();
            ApplyTextScale();
        });
        protected override bool OnBackButtonPressed() => _host.TryHandleBack() || base.OnBackButtonPressed();
        private void ApplyAppearance()
        {
            var background = AppHost.NativeThemePalette.Background(_dark);
            BackgroundColor = background;
            blazorWebView.BackgroundColor = background;
#if ANDROID
            var window = Platform.CurrentActivity?.Window;
            if (window is not null)
            {
                AndroidX.Core.View.WindowCompat.SetDecorFitsSystemWindows(window, false);
                window.SetBackgroundDrawable(new Android.Graphics.Drawables.ColorDrawable(
                    Microsoft.Maui.Platform.ColorExtensions.ToPlatform(background)));
                var controller = AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView);
                if (controller is not null)
                {
                    controller.AppearanceLightStatusBars = !_dark;
                    controller.AppearanceLightNavigationBars = !_dark;
                }
            }
#elif IOS
            if (blazorWebView.Handler?.PlatformView is WebKit.WKWebView web)
                web.OverrideUserInterfaceStyle = _dark ? UIKit.UIUserInterfaceStyle.Dark : UIKit.UIUserInterfaceStyle.Light;
            if (Window?.Handler?.PlatformView is UIKit.UIWindow window)
            {
                window.OverrideUserInterfaceStyle = _dark ? UIKit.UIUserInterfaceStyle.Dark : UIKit.UIUserInterfaceStyle.Light;
                window.RootViewController?.SetNeedsStatusBarAppearanceUpdate();
            }
#endif
        }
        public void ApplyTextScale()
        {
#if ANDROID
            // Scale shared text AND leading; don't change the viewport width.
            if (blazorWebView.Handler?.PlatformView is Android.Webkit.WebView web)
            {
                web.Settings.TextZoom = 100;
                var value = ResourcesFontScale().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var resolver = Platform.CurrentActivity?.ContentResolver;
                var reduced = resolver is not null && Android.Provider.Settings.Global.GetFloat(resolver, Android.Provider.Settings.Global.AnimatorDurationScale, 1f) == 0;
                web.EvaluateJavascript($"document.documentElement.style.setProperty('--ds-mobile-system-text-scale', '{value}'); document.documentElement.dataset.mobileReducedMotion = '{reduced.ToString().ToLowerInvariant()}'; document.documentElement.style.setProperty('--ds-mobile-safe-top', '{SystemBarInset(top: true)}px'); document.documentElement.style.setProperty('--ds-mobile-safe-bottom', '{SystemBarInset(top: false)}px')", null);
            }
#elif IOS
            if (blazorWebView.Handler?.PlatformView is WebKit.WKWebView web)
            {
                web.AllowsBackForwardNavigationGestures = true;
                // 17 is Apple's default body point size, not a new design token.
                var scale = (double)UIKit.UIFont.PreferredBody.PointSize / 17d;
                var value = scale.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var reduced = UIKit.UIAccessibility.IsReduceMotionEnabled;
                var transparent = UIKit.UIAccessibility.IsReduceTransparencyEnabled;
                // Native status/home insets, in points (page pixels).
                var safe = (Window?.Handler?.PlatformView as UIKit.UIWindow)?.SafeAreaInsets;
                var statusBar = safe?.Top ?? 0;
                var homeBar = safe?.Bottom ?? 0;
                var top = ((double)statusBar).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                var bottom = ((double)homeBar).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                web.EvaluateJavaScript($"document.documentElement.style.setProperty('--ds-mobile-system-text-scale', '{value}'); document.documentElement.dataset.mobileReducedMotion = '{reduced.ToString().ToLowerInvariant()}'; document.documentElement.dataset.mobileReducedTransparency = '{transparent.ToString().ToLowerInvariant()}'; document.documentElement.style.setProperty('--ds-mobile-safe-top', '{top}px'); document.documentElement.style.setProperty('--ds-mobile-safe-bottom', '{bottom}px')",
                    (_, error) => { if (error is not null) System.Diagnostics.Debug.WriteLine("Mobile text scale awaits the WebView document."); });
            }
#endif
        }
#if ANDROID
        private static float ResourcesFontScale() => Platform.CurrentActivity?.Resources?.Configuration?.FontScale ?? 1f;

        // Real system/cutout insets, never hard-coded phone dimensions.
        private static string SystemBarInset(bool top)
        {
            var decor = Platform.CurrentActivity?.Window?.DecorView;
            var insets = decor is null ? null : AndroidX.Core.View.ViewCompat.GetRootWindowInsets(decor);
            var type = top
                ? AndroidX.Core.View.WindowInsetsCompat.Type.StatusBars() | AndroidX.Core.View.WindowInsetsCompat.Type.DisplayCutout()
                : AndroidX.Core.View.WindowInsetsCompat.Type.NavigationBars();
            var edge = insets?.GetInsets(type);
            var pixels = top ? edge?.Top ?? 0 : edge?.Bottom ?? 0;
            var density = decor?.Resources?.DisplayMetrics?.Density ?? 1f;
            return (pixels / density).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }
#endif
    }
}
