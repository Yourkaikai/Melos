using System.Buffers;
using System.Text;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

// Some catalog entries contain UTF-8 bytes that were saved as Latin-1 or
// Windows-1252 characters. Repair complete scalars only, never recode a whole
// line: correct Chinese, accents and punctuation often occur on that same line.
internal static class LyricTextEncoding
{
    private const string WindowsControls =
        "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ";

    internal static string DecodePlain(string text) =>
        Repair(text.Contains('&') ? System.Net.WebUtility.HtmlDecode(text) : text);

    internal static string Repair(string text)
    {
        // Some French imports have also flattened the curly quote byte of œ.
        // Do not reinterpret an arbitrary quote after a Scandinavian Å.
        if (text.Contains("Å\"u", StringComparison.Ordinal))
            text = text.Replace("Å\"u", "œu", StringComparison.Ordinal);
        var once = RepairPass(text);
        return ReferenceEquals(once, text) ? text : RepairPass(once);
    }

    // A multibyte letter can be split between individually timed fragments.
    // Merge only a sequence that actually decodes to the displayed text, and
    // retain the time from the start of its first part to the end of its last.
    internal static void RepairWordBoundaries(List<LyricWord> words, string line)
    {
        if (words.Count < 2) return;
        int offset = 0;
        for (int i = 0; i < words.Count; i++)
        {
            var part = words[i];
            if (!line.AsSpan(offset).StartsWith(part.Text, StringComparison.Ordinal))
            {
                string joined = part.Text;
                for (int j = i + 1; j < words.Count && j <= i + 3; j++)
                {
                    joined += words[j].Text;
                    var value = Repair(joined);
                    if (value == joined || !line.AsSpan(offset).StartsWith(value, StringComparison.Ordinal)) continue;
                    part = words[i] = new LyricWord(part.Start, words[j].End, value);
                    words.RemoveRange(i + 1, j - i);
                    break;
                }
                if (!line.AsSpan(offset).StartsWith(part.Text, StringComparison.Ordinal)) return;
            }
            offset += part.Text.Length;
        }
    }

    // In damaged LRC imports, the NBSP byte of à can have been collapsed
    // to an ordinary space or stripped from line ends. Require corroborating
    // damage in this document, then restrict the inference to French words.
    internal static string RestoreFrenchSpacing(string body)
    {
        if (body.Contains("Ã©", StringComparison.Ordinal) &&
            (body.Contains("Å\"u", StringComparison.Ordinal) || body.Contains("Å“u", StringComparison.Ordinal)))
        {
            body = body.Replace(" Ã ", " à ", StringComparison.Ordinal)
                .Replace(" lÃ\n", " là\n", StringComparison.Ordinal)
                .Replace(" lÃ\r", " là\r", StringComparison.Ordinal)
                .Replace(" lÃ ", " là ", StringComparison.Ordinal);
            if (body.EndsWith(" lÃ", StringComparison.Ordinal)) body = body[..^1] + "à";
        }
        // Preserve 0xA0 before Lyricify trims line endings and syllables.
        return body.Contains("Ã\u00a0", StringComparison.Ordinal) ? Repair(body) : body;
    }

    private static string RepairPass(string text)
    {
        StringBuilder? output = null;
        int start = 0;
        Span<byte> bytes = stackalloc byte[4];
        for (int i = 0; i + 1 < text.Length; i++)
        {
            char lead = text[i];
            if (lead is < '\u00c2' or > '\u00f4') continue;
            if (lead == 'Ã' && i > 0 && char.IsUpper(text[i - 1]) &&
                text[i + 1] is '\u00a0' or '…' or '’' or '”') continue;
            if (text[i + 1] is '»' or '«' or '·' or '°' or '¡' or '¿' or '…' or '”' or '’' or '—' &&
                (output is null || start != i && lead != 'Â') && (lead is not ('Ã' or 'Â') || i == 0 ||
                 i + 2 == text.Length || !char.IsLetter(text[i + 2]))) continue;
            int count = lead < 0xe0 ? 2 : lead < 0xf0 ? 3 : 4;
            if (i + count > text.Length) continue;
            bytes[0] = (byte)lead;
            int n = 1;
            for (; n < count; n++)
            {
                char c = text[i + n];
                if (c is >= '\u0080' and <= '\u00bf') bytes[n] = (byte)c;
                else
                {
                    int index = WindowsControls.IndexOf(c);
                    if (index < 0) break;
                    bytes[n] = (byte)(0x80 + index);
                }
            }
            // A normal accented letter can be followed by real typographic
            // punctuation (e.g. café…”). Don't invent a new script from it.
            if (n != count) continue;
            if (text[i + 1] == '\u00a0' && lead != 'Ã' && char.IsLetter(lead)) continue;
            if (lead is not ('Ã' or 'Â' or 'Å' or 'Ä' or 'â' or 'ð') &&
                text[i + 1] > 255 && (output == null || start != i) && (i + count == text.Length || text[i + count] is < 'Â' or > 'ô'))
                continue;
            if (Rune.DecodeFromUtf8(bytes[..count], out var rune, out _) != OperationStatus.Done ||
                Rune.IsControl(rune) || rune == Rune.ReplacementChar)
                continue;

            output ??= new StringBuilder(text.Length);
            output.Append(text, start, i - start);
            output.Append(rune.ToString());
            i += count - 1;
            start = i + 1;
        }
        return output?.Append(text, start, text.Length - start).ToString() ?? text;
    }
}
