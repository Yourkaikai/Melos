namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 从用户粘贴的完整分享口令（含中文推广文案、全角标点与多段文字）中安全提取候选 HTTPS 链接。
/// Safely extracts candidate HTTPS URLs from pasted share text containing Chinese promotional copy,
/// full-width punctuation, and multi-line paragraphs.
/// </summary>
internal static class ShareLinkExtractor
{
    internal const int MaxShareInputLength = 4096;
    internal const int MaxUrlLength = 2048;

    private static readonly char[] LeadingWrapperChars = ['(', '[', '{', '<', '"', '\'', '`' ];
    private static readonly char[] TrailingPunctuationChars = ['.', ',', '!', '?', ';', ':', ')', ']', '}', '>', '"', '\'', '`'];

    /// <summary>
    /// 按出现顺序提取输入文本中的所有候选 HTTPS 链接；若输入本身为单个 URL，则保留原文供严格校验而不从中截断。
    /// Extracts candidate HTTPS URLs in order of appearance; when the input itself is a single URL, preserves it intact
    /// for strict validation instead of slicing embedded sub-URLs out of query parameters or userinfo.
    /// </summary>
    internal static IReadOnlyList<string> ExtractHttpsCandidates(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > MaxShareInputLength)
            return [];

        var trimmed = input.Trim();
        if (IsSingleRawUrlToken(trimmed))
        {
            return trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && trimmed.Length is > 8 and <= MaxUrlLength
                ? [TrimTrailingUrlPunctuation(trimmed)]
                : [];
        }

        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;

        while (index < trimmed.Length)
        {
            while (index < trimmed.Length && IsTokenDelimiter(trimmed[index]))
                index++;

            int start = index;
            while (index < trimmed.Length && !IsTokenDelimiter(trimmed[index]))
                index++;

            if (index <= start)
                continue;

            var token = trimmed[start..index].TrimStart(LeadingWrapperChars);
            if (token.Length == 0)
                continue;

            if (token.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                // Preserve insecure URL tokens as a unit so embedded https:// query params are never extracted out of them.
                continue;
            }

            string? candidate = null;
            if (token.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                candidate = TrimTrailingUrlPunctuation(token);
            }
            else
            {
                int httpsPos = token.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
                if (httpsPos > 0)
                {
                    // Reject embedded URLs inside another URL's query, path, or userinfo (e.g. "foo=https://..." or "a@https://...").
                    var prefix = token[..httpsPos];
                    if (!ContainsDisallowedPrefixChars(prefix))
                    {
                        candidate = TrimTrailingUrlPunctuation(token[httpsPos..]);
                    }
                }
            }

            if (candidate is { Length: > 8 and <= MaxUrlLength } && seen.Add(candidate))
            {
                results.Add(candidate);
            }
        }

        return results;
    }

    private static bool IsSingleRawUrlToken(string text)
    {
        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;

        bool query = false;
        foreach (var ch in text)
        {
            if (ch == '?') query = true;
            if (query && ch > 127 && char.IsLetterOrDigit(ch)) continue;
            if (IsTokenDelimiter(ch))
                return false;
        }

        return true;
    }

    private static bool IsTokenDelimiter(char ch)
    {
        if (char.IsWhiteSpace(ch) || char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
            return true;

        // CJK unified ideographs and common full-width / Chinese punctuation act as natural URL boundaries in share copy.
        if (ch is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF' or >= '\u3000' and <= '\u303F' or >= '\uFF00' and <= '\uFFEF')
            return true;

        if (char.IsSurrogate(ch) || ch is '·' or '\uFE0F' or >= '\u3040' and <= '\u30FF' or
            >= '\uAC00' and <= '\uD7AF' or >= '\u1100' and <= '\u11FF' or >= '\u3130' and <= '\u318F' or
            >= '\u2600' and <= '\u27BF')
            return true;

        return ch is '<' or '>' or '"' or '\'' or '“' or '”' or '‘' or '’' or '—' or '…';
    }

    private static bool ContainsDisallowedPrefixChars(string prefix)
    {
        foreach (var ch in prefix)
        {
            if (ch is '=' or '&' or '?' or '/' or '@' or '%' or '#')
                return true;
        }

        return false;
    }

    private static string TrimTrailingUrlPunctuation(string value)
    {
        var end = value.Length;
        while (end > 0 && Array.IndexOf(TrailingPunctuationChars, value[end - 1]) >= 0)
            end--;
        return end == value.Length ? value : value[..end];
    }
}
