using AndroidX.Core.View;

namespace Parrot.Mobile;

/// <summary>
/// Tells the page where the keyboard is on every frame while it slides, so the message bar can ride on top of it as
/// it does in WhatsApp, instead of waiting under it and jumping once it stops (designer, 13 November 2026).
/// Heights are in page pixels from the screen's bottom edge (the keyboard plus the navigation bar under it).
/// The page (mobile-host.js, window.yaraKeyboard) moves the bar with transforms and resizes its layout once.
/// </summary>
internal sealed class KeyboardFollower(Android.Webkit.WebView web)
    : WindowInsetsAnimationCompat.Callback(DispatchModeContinueOnSubtree)
{
    private float _from, _to;

    private static bool IsKeyboard(WindowInsetsAnimationCompat? animation) => animation is not null &&
        (animation.TypeMask & WindowInsetsCompat.Type.Ime()) != 0;

    private float Height(WindowInsetsCompat? insets)
    {
        var pixels = insets?.GetInsets(WindowInsetsCompat.Type.Ime())?.Bottom ?? 0;
        var density = web.Resources?.DisplayMetrics?.Density ?? 1f;
        return pixels / density;
    }

    private void Send(string phase, float height, float target)
    {
        web.EvaluateJavascript(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"window.yaraKeyboard && window.yaraKeyboard('{phase}', {height:0.##}, {target:0.##})"), null);
    }

    // Before the slide: where the keyboard is now.
    public override void OnPrepare(WindowInsetsAnimationCompat? animation)
    {
        if (IsKeyboard(animation)) _from = Height(ViewCompat.GetRootWindowInsets(web));
        base.OnPrepare(animation);
    }

    // The slide starts: by now the window reports where it will end.
    public override WindowInsetsAnimationCompat.BoundsCompat? OnStart(WindowInsetsAnimationCompat? animation, WindowInsetsAnimationCompat.BoundsCompat? bounds)
    {
        if (IsKeyboard(animation))
        {
            _to = Height(ViewCompat.GetRootWindowInsets(web));
            Send("start", _from, _to);
        }
        return bounds;
    }

    public override WindowInsetsCompat? OnProgress(WindowInsetsCompat? insets, IList<WindowInsetsAnimationCompat>? runningAnimations)
    {
        if (runningAnimations?.Any(IsKeyboard) == true) Send("move", Height(insets), _to);
        return insets;
    }

    public override void OnEnd(WindowInsetsAnimationCompat? animation)
    {
        if (IsKeyboard(animation))
        {
            var settled = Height(ViewCompat.GetRootWindowInsets(web));
            Send("end", settled, settled);
        }
        base.OnEnd(animation);
    }
}
