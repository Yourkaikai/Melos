using System.Text.RegularExpressions;

namespace AFMediaBar.Classes.Services;

internal static partial class TrackText
{
    // Keep joining marks in grapheme clusters and right-to-left scripts.
    [GeneratedRegex(@"[\p{Cc}\u200B\u200E\u200F\u202A-\u202E\u2060\u2066-\u2069\uFEFF]+", RegexOptions.CultureInvariant)]
    private static partial Regex Invisible();

    internal static string Clean(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var text = Invisible().Replace(value, m => m.ValueSpan.IndexOfAny('\n', '\r', '\t') >= 0 ? " " : "");
        return text.Trim();
    }
}
