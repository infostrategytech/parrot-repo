using Microsoft.Maui.ApplicationModel;
using Parrot.Mobile.AppHost;

namespace Parrot.Mobile.PlatformServices;

/// <summary>Android: the email app chosen on the phone, at its inbox. iPhone: Mail.</summary>
public sealed class NativeEmailApp : IMobileEmailApp
{
    public Task OpenAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
#if ANDROID
        var activity = Platform.CurrentActivity;
        if (activity is null) return;
        if (Android.Content.Intent.MakeMainSelectorActivity(Android.Content.Intent.ActionMain, Android.Content.Intent.CategoryAppEmail) is not { } intent) return;
        intent.AddFlags(Android.Content.ActivityFlags.NewTask);
        try { activity.StartActivity(intent); }
        catch (Android.Content.ActivityNotFoundException) { }
        await Task.CompletedTask;
#elif IOS
        try { await Launcher.Default.OpenAsync(new Uri("message://")); }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException) { }
#else
        await Task.CompletedTask;
#endif
    });
}
