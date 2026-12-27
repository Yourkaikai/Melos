namespace AFMediaBar.Classes.Services;

internal static class MusicCookieFields
{
    internal static bool Valid(string? value) => !string.IsNullOrEmpty(value)
        && value.All(ch => ch is >= '!' and <= '~' and not '"' and not ',' and not ';' and not '\\');

    internal static Dictionary<string, string> Parse(string raw, HashSet<string> allowed)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in raw.Split(';'))
        {
            var split = field.IndexOf('=');
            if (split <= 0) continue;
            var key = field[..split].Trim();
            var value = field[(split + 1)..].Trim(' ');
            if (allowed.TryGetValue(key, out var canonical) && Valid(value))
                result[canonical] = value;
        }
        return result;
    }
}
