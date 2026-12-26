using System.Windows.Markup;
using System.Windows.Media;
using AFMediaBar.Classes.Services.Localization;

namespace AFMediaBar.Classes.Services;

// Keep one stable family name in preferences. Only names returned by the
// system font collection may reach a WPF family list or the Focus CSS stack.
internal static class InstalledPlayerFonts
{
    private static Lazy<Dictionary<string, string>> _families = new(ReadFamilies);
    private static Lazy<Dictionary<string, string>> Families => Volatile.Read(ref _families);

    internal static void Invalidate() => Interlocked.Exchange(ref _families, new(ReadFamilies));

    internal static bool IsSymbolFamily(string name) =>
        name.StartsWith("Wingdings", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Webdings", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Font Awesome", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Material Icons", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Material Symbols", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Symbol", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Segoe MDL2 Assets", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase);

    private static bool IsBadFont(Exception ex) => ex is FormatException or System.IO.IOException or
        ArgumentException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or
        System.Runtime.InteropServices.COMException;

    private static Dictionary<string, string> ReadFamilies()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var simplified = XmlLanguage.GetLanguage("zh-cn");
        var traditional = XmlLanguage.GetLanguage("zh-tw");
        try
        {
            foreach (var family in Fonts.SystemFontFamilies)
            {
                try
                {
                    var name = family.Source;
                    if (string.IsNullOrWhiteSpace(name) || IsSymbolFamily(name) || name.Any(char.IsControl) ||
                        name.IndexOfAny([',', '#', '"', '\\', '/', ':', ';', '{', '}']) >= 0) continue;
                    var local = family.FamilyNames;
                    names[name] = local.TryGetValue(simplified, out var zh) || local.TryGetValue(traditional, out zh)
                        ? zh : name;
                }
                catch (Exception ex) when (IsBadFont(ex)) { }
            }
        }
        catch (Exception ex) when (IsBadFont(ex)) { }
        return names;
    }

    internal static string Resolve(string? name) =>
        !string.IsNullOrWhiteSpace(name) && Families.Value.ContainsKey(name) ? name : string.Empty;

    internal static IEnumerable<KeyValuePair<string, string>> Choices(LocalizationLanguage language, string defaultLabel)
    {
        yield return new(string.Empty, defaultLabel);
        var english = language == LocalizationLanguage.English;
        foreach (var pair in Families.Value.OrderBy(p => english ? p.Key : p.Value, StringComparer.CurrentCultureIgnoreCase))
            yield return new(pair.Key, english ? pair.Key : pair.Value);
    }
}
