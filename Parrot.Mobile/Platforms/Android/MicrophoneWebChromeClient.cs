using Android.Webkit;
using AndroidWebView = Android.Webkit.WebView;

namespace Parrot.Mobile;

/// <summary>
/// Lets the app's page use the microphone for a live voice call with the AI (the AI service's ElevenLabs call, as the
/// web's): Android asks the person once (the phone's own prompt), and the page is given the microphone only, never the
/// camera, and only for the app's own page. Everything else goes to the web view's own client, as before, so picking
/// files and opening links work as they did.
/// </summary>
internal sealed class MicrophoneWebChromeClient(WebChromeClient inner) : WebChromeClient
{
    public override void OnPermissionRequest(PermissionRequest? request)
    {
        if (request is null) return;
        string[] wanted = request.GetResources() ?? [];
        bool microphoneOnly = wanted.Length > 0 && wanted.All(resource => resource == PermissionRequest.ResourceAudioCapture);
        // Only the app's own page (served from the app, not a site it opened).
        bool ours = request.Origin?.Host is "0.0.0.0" or "0.0.0.1" or "localhost";
        if (!microphoneOnly || !ours)
        {
            request.Deny();
            return;
        }
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            PermissionStatus status;
            try { status = await Permissions.RequestAsync<Permissions.Microphone>(); }
            catch (Exception ex) when (ex is PermissionException or InvalidOperationException) { status = PermissionStatus.Denied; }
            if (status == PermissionStatus.Granted) request.Grant([PermissionRequest.ResourceAudioCapture]);
            else request.Deny();
        });
    }

    public override bool OnShowFileChooser(AndroidWebView? webView, IValueCallback? filePathCallback, FileChooserParams? fileChooserParams) =>
        inner.OnShowFileChooser(webView, filePathCallback, fileChooserParams);

    public override bool OnCreateWindow(AndroidWebView? view, bool isDialog, bool isUserGesture, Android.OS.Message? resultMsg) =>
        inner.OnCreateWindow(view, isDialog, isUserGesture, resultMsg);

    public override void OnCloseWindow(AndroidWebView? window) => inner.OnCloseWindow(window);

    public override void OnProgressChanged(AndroidWebView? view, int newProgress) => inner.OnProgressChanged(view, newProgress);

    public override bool OnConsoleMessage(ConsoleMessage? consoleMessage) => inner.OnConsoleMessage(consoleMessage);

    public override bool OnJsAlert(AndroidWebView? view, string? url, string? message, JsResult? result) => inner.OnJsAlert(view, url, message, result);

    public override bool OnJsConfirm(AndroidWebView? view, string? url, string? message, JsResult? result) => inner.OnJsConfirm(view, url, message, result);
}
