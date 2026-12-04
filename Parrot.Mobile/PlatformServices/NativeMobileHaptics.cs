using Parrot.Mobile.AppHost;

namespace Parrot.Mobile.PlatformServices;

/// <summary>
/// The phone's own haptics, through the window's view, as Android's switches and confirmations feel: toggle on/off
/// and confirm where the phone has them (Android 14 and 11), a clock tick before that. The system setting for touch
/// feedback decides whether anything is felt, so turning vibration off in the phone's settings turns this off too.
/// </summary>
public sealed class NativeMobileHaptics : IMobileHaptics
{
    public void Play(MobileHaptic haptic)
    {
#if ANDROID
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var view = Platform.CurrentActivity?.Window?.DecorView;
            if (view is null) return;
            view.PerformHapticFeedback(Constant(haptic));
        });
#endif
    }

#if ANDROID
    private static Android.Views.FeedbackConstants Constant(MobileHaptic haptic)
    {
        if (haptic == MobileHaptic.On && OperatingSystem.IsAndroidVersionAtLeast(34)) return Android.Views.FeedbackConstants.ToggleOn;
        if (haptic == MobileHaptic.Off && OperatingSystem.IsAndroidVersionAtLeast(34)) return Android.Views.FeedbackConstants.ToggleOff;
        if (haptic == MobileHaptic.Success && OperatingSystem.IsAndroidVersionAtLeast(30)) return Android.Views.FeedbackConstants.Confirm;
        return haptic == MobileHaptic.Success ? Android.Views.FeedbackConstants.LongPress : Android.Views.FeedbackConstants.ClockTick;
    }
#endif
}
