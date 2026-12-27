using System.Globalization;
using System.Windows.Markup;
using System.Windows.Media;
using AFMediaBar.Classes.Services.Localization;

namespace AFMediaBar.Classes.Services;

// Keep one stable family name in preferences. Only names returned by the
// system font collection may reach a WPF family list or the Focus CSS stack.
internal static class InstalledPlayerFonts
{
    internal readonly record struct Labels(string? Simplified, string? Traditional)
    {
        internal string Name(string key, LocalizationLanguage language) => language switch
        {
            LocalizationLanguage.SimplifiedChinese => Simplified ?? Traditional ?? key,
            LocalizationLanguage.TraditionalChinese => Traditional ?? Simplified ?? key,
            _ => key
        };
    }

    private static Lazy<Dictionary<string, Labels>> _families = new(ReadFamilies);
    private static Lazy<Dictionary<string, Labels>> Families => Volatile.Read(ref _families);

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

    private static Dictionary<string, Labels> ReadFamilies()
    {
        var names = new Dictionary<string, Labels>(StringComparer.OrdinalIgnoreCase);
        var simplified = XmlLanguage.GetLanguage("zh-cn");
        var traditional = XmlLanguage.GetLanguage("zh-tw");
        var hans = XmlLanguage.GetLanguage("zh-hans");
        var hant = XmlLanguage.GetLanguage("zh-hant");
        var hongKong = XmlLanguage.GetLanguage("zh-hk");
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
                    names[name] = new Labels(
                        local.TryGetValue(simplified, out var cn) || local.TryGetValue(hans, out cn) ? cn : null,
                        local.TryGetValue(traditional, out var tw) || local.TryGetValue(hant, out tw) ||
                        local.TryGetValue(hongKong, out tw) ? tw : null);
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
        var comparer = StringComparer.Create(CultureInfo.GetCultureInfo(InterfaceLanguagePolicy.ToCultureName(language)), true);
        foreach (var pair in Families.Value.Select(p =>
                     new KeyValuePair<string, string>(p.Key, p.Value.Name(p.Key, language)))
                 .OrderBy(p => p.Value, comparer).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            yield return pair;
    }
}
