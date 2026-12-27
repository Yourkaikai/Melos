using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AFMediaBar.Classes.Services.Credits;

// This list contains only approved Melos aliases. It
// never reads the local supporter draft, payer identity or payment history.
internal static class SupporterRoll
{
    private static readonly Regex Alias = new(
        @"\A[\p{L}\p{Nd}][\p{L}\p{Nd} _·-]{0,15}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Number = new(@"\p{Nd}{5}", RegexOptions.CultureInvariant);
    private static readonly Lazy<IReadOnlyList<string>> Approved = new(ReadNames);
    internal static IReadOnlyList<string> Names => Approved.Value;

    internal static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 64 || raw.Any(char.IsControl)) return null;
        string name;
        try { name = raw.Trim().Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return null; }
        if (!Alias.IsMatch(name) || Number.IsMatch(name) || !name.Any(char.IsLetter)) return null;
        return name;
    }

    internal static string? Draft(string? raw, bool consent, string format)
    {
        if (!consent || Normalize(raw) is not { } name) return null;
        return string.Format(System.Globalization.CultureInfo.CurrentCulture, format, name);
    }

    internal const int MaxEntries = 2_000;

    internal static IReadOnlyList<string> Parse(string json)
    {
        var entries = JsonSerializer.Deserialize<string?[]>(json) ?? [];
        return entries.Select(Normalize).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool TryParseRemote(string json, out IReadOnlyList<string> names, int maxEntries = MaxEntries)
    {
        names = [];
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
                return false;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            int limit = Math.Max(0, maxEntries);

            foreach (var element in root.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String)
                    return false;

                if (list.Count >= limit)
                    continue;

                var normalized = Normalize(element.GetString());
                if (normalized is not null && seen.Add(normalized))
                    list.Add(normalized);
            }

            // Only an explicit empty array withdraws every name. A corrupt list
            // of invalid aliases must not replace a previously verified roll.
            if (list.Count == 0 && root.GetArrayLength() > 0)
                return false;

            list.Sort(StringComparer.Ordinal);
            names = list.ToArray();
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static IReadOnlyList<string> ReadNames()
    {
        using var stream = typeof(SupporterRoll).Assembly.GetManifestResourceStream("Melos.Supporters.json");
        if (stream is null) return [];
        using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);
        try { return Parse(reader.ReadToEnd()); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return []; }
    }
}
