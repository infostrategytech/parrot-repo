using System.Text.RegularExpressions;

namespace Parrot.Mobile.AppHost;

/// <summary>Read-only native adapter for the shared export, not a second palette.</summary>
internal static class NativeThemePalette
{
    private static readonly string Source = ReadSource();
    public static Color Background(bool dark) => Token("--colors-surface-background", dark);
    /// <summary>The brand colour, for what the phone draws itself (a notification's accent).</summary>
    public static Color Brand(bool dark = false) => Token("--colors-icon-brand", dark);
    /// <summary>Any colour from the export, for what the phone draws itself (a notification's avatar).</summary>
    public static Color Token(string name, bool dark)
    {
        var darkStart = Source.IndexOf(":root[data-theme=\"aurora-dark\"]", StringComparison.Ordinal);
        if (darkStart < 0) throw new InvalidOperationException("The shared theme export is missing its dark mode.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var source = dark ? Source : Source[..darkStart];
        foreach (Match match in Regex.Matches(source, @"(--[\w-]+)\s*:\s*([^;]+);"))
            values[match.Groups[1].Value] = match.Groups[2].Value.Trim();
        var value = values[name];
        for (var depth = 0; depth < 8 && value.StartsWith("var(", StringComparison.Ordinal); depth++)
            value = values[value[4..^1].Trim()];
        return Color.FromArgb(value);
    }
    private static string ReadSource()
    {
        using var stream = typeof(NativeThemePalette).Assembly.GetManifestResourceStream("MobileTheme.tokens.css")
            ?? throw new InvalidOperationException("The shared colour export was not embedded in the mobile app.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
