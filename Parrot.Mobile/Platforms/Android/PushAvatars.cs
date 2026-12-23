using Android.Content;
using Android.Graphics;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Color = Android.Graphics.Color;
using Paint = Android.Graphics.Paint;
using Path = Android.Graphics.Path;

namespace Parrot.Mobile.PlatformServices;

/// <summary>
/// The faces on yára's notifications, drawn on the phone (designer, 21 December 2026). An agent wears its own character
/// and colour, as in the chat, instead of a letter; a customer has the Inbox's initials avatar in the same colour.
/// Colours come from the shared token export, in the phone's light or dark mode.
/// </summary>
internal static class PushAvatars
{
    // Pixels; Android scales the picture to its avatar slot, which it crops to a circle.
    private const int Size = 192;

    // PetalAvatar's ten tints, in Petal's order.
    private static readonly string[] Petals = ["red", "orange", "amber", "green", "teal", "cyan", "sky", "violet", "fuchsia", "pink"];

    // A number with no name: the person mark, as PetalAvatar shows it.
    private const string PersonMark = "M20 22H4V20C4 17.2386 6.23858 15 9 15H15C17.7614 15 20 17.2386 20 20V22ZM12 13C8.68629 13 6 10.3137 6 7C6 3.68629 8.68629 1 12 1C15.3137 1 18 3.68629 18 7C18 10.3137 15.3137 13 12 13Z";

    /// <summary>The agent's character on its tint, as a round avatar: body, white eyes and pupils, as PresenceAvatar.</summary>
    public static Bitmap Agent(Context context, string? styleId, string? toneName)
    {
        var dark = Dark(context);
        var style = AvatarStyles.Of(styleId);
        var tone = Enum.TryParse<PresenceAvatarTone>(toneName, true, out var parsed) ? parsed : style.SuggestedTone;
        var name = tone.ToString().ToLowerInvariant();
        var (fill, tint) = tone == PresenceAvatarTone.Coral
            ? ("--colors-brand-secondary", "--colors-accent-secondary-muted")
            : ($"--colors-accent-{name}-solid", $"--colors-accent-{name}-muted");

        var (bitmap, canvas, paint) = Start();
        paint.Color = Token(tint, dark);
        canvas.DrawCircle(Size / 2f, Size / 2f, Size / 2f, paint);

        // The character's 128 box, centred, small enough that the round crop never clips it.
        var scale = Size * 0.7f / 128f;
        canvas.Translate(Size / 2f - 64 * scale, Size / 2f - 64 * scale);
        canvas.Scale(scale, scale);
        paint.Color = Token(fill, dark);
        canvas.DrawPath(Path(style.BodyPath), paint);
        var (x, y) = Offset(style.FacePosition);
        canvas.Translate(x, y);
        paint.Color = Token("--colors-text-on-primary", dark);
        canvas.DrawCircle(49, 61, 13, paint);
        canvas.DrawCircle(79, 61, 13, paint);
        paint.Color = Token("--colors-accent-yellow-on-solid", dark);
        canvas.DrawCircle(49, 61, 7, paint);
        canvas.DrawCircle(79, 61, 7, paint);
        canvas.Dispose();
        return bitmap;
    }

    /// <summary>The customer's initials on their Inbox tint, filling the circle. Where they wrote is said in words, as
    /// Android puts yára's own badge on the avatar (designer, 21 December 2026).</summary>
    public static Bitmap Customer(Context context, string name, string seed)
    {
        var dark = Dark(context);
        var petal = Petals[Petal.IndexFor(seed)];
        var (bitmap, canvas, paint) = Start();
        float centre = Size / 2f, radius = Size / 2f;
        paint.Color = Token($"--colors-accent-{petal}-muted", dark);
        canvas.DrawCircle(centre, centre, radius, paint);

        var ink = Token($"--colors-accent-{petal}-text", dark);
        var initials = Initials.From(name);
        if (initials.Length > 0)
        {
            using var text = new Paint(PaintFlags.AntiAlias) { Color = ink, TextSize = radius * 0.66f, TextAlign = Paint.Align.Center };
            text.SetTypeface(Typeface.Create("sans-serif-medium", TypefaceStyle.Normal));
            var metrics = text.GetFontMetrics()!;
            canvas.DrawText(initials, centre, centre - (metrics.Ascent + metrics.Descent) / 2f, text);
        }
        else
        {
            paint.Color = ink;
            Mark(canvas, paint, PersonMark, centre, centre, radius * 0.9f);
        }

        canvas.Dispose();
        return bitmap;
    }

    /// <summary>A face as Android's adaptive pictures want it: the visible circle is the middle two-thirds.</summary>
    public static Bitmap Adaptive(Bitmap face)
    {
        var full = Bitmap.CreateBitmap(Size * 3 / 2, Size * 3 / 2, Bitmap.Config.Argb8888!)!;
        using var canvas = new Canvas(full);
        canvas.DrawBitmap(face, Size / 4f, Size / 4f, null);
        return full;
    }

    private static (Bitmap, Canvas, Paint) Start()
    {
        var bitmap = Bitmap.CreateBitmap(Size, Size, Bitmap.Config.Argb8888!)!;
        return (bitmap, new Canvas(bitmap), new Paint(PaintFlags.AntiAlias));
    }

    // A 24 × 24 icon, drawn at a given size around a point.
    private static void Mark(Canvas canvas, Paint paint, string data, float x, float y, float size)
    {
        canvas.Save();
        canvas.Translate(x - size / 2f, y - size / 2f);
        canvas.Scale(size / 24f, size / 24f);
        canvas.DrawPath(Path(data), paint);
        canvas.Restore();
    }

    private static Android.Graphics.Path Path(string data) => AndroidX.Core.Graphics.PathParser.CreatePathFromPathData(data)!;

    // "translate(-3 -4)", as AvatarStyles writes a face's place.
    private static (float X, float Y) Offset(string transform)
    {
        var inner = transform.Replace("translate(", "").TrimEnd(')');
        var parts = inner.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && float.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var x)
            && float.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var y) ? (x, y) : (0, 0);
    }

    private static bool Dark(Context context) =>
        (context.Resources?.Configuration?.UiMode & Android.Content.Res.UiMode.NightMask) == Android.Content.Res.UiMode.NightYes;

    private static Color Token(string name, bool dark) =>
        new(Microsoft.Maui.Platform.ColorExtensions.ToPlatform(NativeThemePalette.Token(name, dark)).ToArgb());
}
