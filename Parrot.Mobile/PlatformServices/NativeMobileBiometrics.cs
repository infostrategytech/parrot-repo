using Parrot.Mobile.AppHost;

namespace Parrot.Mobile.PlatformServices;

/// <summary>Android's own fingerprint prompt (BiometricPrompt): strong biometrics only, with "Use password" as its way out.
/// iPhone (Face ID / Touch ID) comes with the iPhone app.</summary>
public sealed class NativeMobileBiometrics : IMobileBiometrics
{
    public Task<MobileBiometricState> StateAsync()
    {
#if ANDROID
        var manager = AndroidX.Biometric.BiometricManager.From(Platform.AppContext);
        return Task.FromResult(manager.CanAuthenticate(AndroidX.Biometric.BiometricManager.Authenticators.BiometricStrong) switch
        {
            AndroidX.Biometric.BiometricManager.BiometricSuccess => MobileBiometricState.Ready,
            AndroidX.Biometric.BiometricManager.BiometricErrorNoneEnrolled => MobileBiometricState.NotEnrolled,
            _ => MobileBiometricState.Unavailable,
        });
#else
        return Task.FromResult(MobileBiometricState.Unavailable);
#endif
    }

    public Task<MobileBiometricResult> AuthenticateAsync(string title, string subtitle, CancellationToken cancellationToken)
    {
#if ANDROID
        var done = new TaskCompletionSource<MobileBiometricResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (Platform.CurrentActivity is not AndroidX.Fragment.App.FragmentActivity activity) { done.TrySetResult(MobileBiometricResult.Failed); return; }
            var prompt = new AndroidX.Biometric.BiometricPrompt(activity, AndroidX.Core.Content.ContextCompat.GetMainExecutor(activity)!, new Callback(done));
            var info = new AndroidX.Biometric.BiometricPrompt.PromptInfo.Builder()
                .SetTitle(title)
                .SetSubtitle(subtitle)
                .SetNegativeButtonText("Use password")
                .SetAllowedAuthenticators(AndroidX.Biometric.BiometricManager.Authenticators.BiometricStrong)
                .Build();
            cancellationToken.Register(() => MainThread.BeginInvokeOnMainThread(prompt.CancelAuthentication));
            prompt.Authenticate(info);
        });
        return done.Task;
#else
        return Task.FromResult(MobileBiometricResult.Failed);
#endif
    }

#if ANDROID
    private sealed class Callback(TaskCompletionSource<MobileBiometricResult> done) : AndroidX.Biometric.BiometricPrompt.AuthenticationCallback
    {
        public override void OnAuthenticationSucceeded(AndroidX.Biometric.BiometricPrompt.AuthenticationResult result) => done.TrySetResult(MobileBiometricResult.Passed);

        public override void OnAuthenticationError(int errorCode, Java.Lang.ICharSequence errString) => done.TrySetResult(errorCode switch
        {
            AndroidX.Biometric.BiometricPrompt.ErrorNegativeButton => MobileBiometricResult.UsePassword,
            AndroidX.Biometric.BiometricPrompt.ErrorUserCanceled or AndroidX.Biometric.BiometricPrompt.ErrorCanceled => MobileBiometricResult.Cancelled,
            AndroidX.Biometric.BiometricPrompt.ErrorLockout or AndroidX.Biometric.BiometricPrompt.ErrorLockoutPermanent => MobileBiometricResult.Locked,
            _ => MobileBiometricResult.Failed,
        });

        // One touch that didn't match: the prompt says so itself and waits for another.
        public override void OnAuthenticationFailed() { }
    }
#endif
}

/// <summary>The phone's preferences, kept between launches.</summary>
public sealed class NativeDeviceMemory : IMobileDeviceMemory
{
    public string? Get(string key) => Preferences.Default.Get<string?>(key, null);
    public void Set(string key, string? value) { if (value is null) Preferences.Default.Remove(key); else Preferences.Default.Set(key, value); }
}
