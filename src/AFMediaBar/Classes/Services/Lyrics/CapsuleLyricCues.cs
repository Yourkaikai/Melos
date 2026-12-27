using System.Globalization;
using System.Text;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

internal readonly record struct CapsuleLyricPose(double LiftEm, double DriftEm, double Expansion, double Fill);

internal readonly record struct CapsuleLyricCue(int Start, int Length, double Onset, double End,
    double Pickup, double Release, double RestAt, double Accent)
{
    internal CapsuleLyricPose At(double time)
    {
        if (time < Onset - Pickup) return default;
        if (time >= RestAt || End <= Onset) return new(0, 0, 0, 1);

        double age = time - Onset;
        double duration = End - Onset;
        double u = Math.Clamp(age / duration, 0, 1);
        double held = Smooth((duration - 0.12) / 0.65);
        double rise = Math.Min(0.50, duration * (0.50 - 0.10 * held));
        double attack = Smooth((age + Pickup) / (rise + Pickup));
        double release = Math.Max(0.001, Math.Min(RestAt - Onset - rise, Release + 0.30 * duration));
        double voice = attack * (1 - Smooth(1 + (time - RestAt) / release));

        // Joined notes share a little lift at the boundary. Their ink still starts
        // exactly on the word clock. Short notes barely shift; held notes open
        // gradually even after reaching their highest point.
        double soften = 1 - 0.18 * Smooth((age - rise) / (duration - rise));
        double lift = voice * soften * (0.015 + 0.009 * Accent + held * (0.070 + 0.040 * Accent));
        double expansion = voice * (0.10 + 0.62 * held) * (0.45 + 0.55 * Smooth(u / 0.78));
        double drift = 0.014 * voice * held * Smooth(u);
        double fill = 0.82 * u + 0.18 * Smooth(u);
        return new(lift, drift, expansion, fill);
    }

    private static double Smooth(double progress)
    {
        double t = Math.Clamp(progress, 0, 1);
        return t * t * (3 - 2 * t);
    }
}

internal sealed record CapsuleLyricCues(CapsuleLyricCue[] Groups, bool Timed)
{
    private readonly bool _isMonotonic = CheckMonotonic(Groups);

    internal double SettledAt { get; } = ComputeSettledAt(Groups);

    // All coordinates, including those used by the follow marquee, belong to the
    // displayed UTF-16 string. Preserve grapheme clusters, provider syllables and ligatures.
    private sealed class Group(int offset, int word)
    {
        internal readonly int Offset = offset;
        internal readonly int Word = word;
        internal int Length;
        internal double Weight;
        internal double Rest;
        internal double Onset;
        internal double End;
    }

    internal double SourceProgress(double position, int textLength)
    {
        if (textLength == 0) return 0;
        var groups = Groups;
        int count = groups.Length;
        if (count == 0 || double.IsNaN(position)) return 1;

        if (_isMonotonic)
        {
            // Upper-bound binary search for the last cue whose Onset <= position.
            int lo = 0, hi = count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (groups[mid].Onset <= position)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            int index = lo - 1;
            if (index < 0) return 0;

            ref readonly var cue = ref groups[index];
            if (position < cue.End)
                return (cue.Start + cue.Length * (position - cue.Onset) / (cue.End - cue.Onset)) / textLength;

            return index + 1 < count
                ? (double)(cue.Start + cue.Length) / textLength
                : 1;
        }

        // Use the weighted contribution of every active group during an overlap.
        double sung = 0;
        foreach (ref readonly var cue in groups.AsSpan())
        {
            if (position < cue.Onset) continue;
            sung += cue.Length * (position >= cue.End ? 1 : (position - cue.Onset) / (cue.End - cue.Onset));
        }
        return Math.Clamp(sung / textLength, 0, 1);
    }

    private static double ComputeSettledAt(CapsuleLyricCue[] groups)
    {
        if (groups.Length == 0) return 0;
        double max = groups[0].RestAt;
        for (int i = 1; i < groups.Length; i++)
        {
            if (groups[i].RestAt > max)
                max = groups[i].RestAt;
        }
        return max;
    }

    private static bool CheckMonotonic(CapsuleLyricCue[] groups)
    {
        for (int i = 0; i < groups.Length; i++)
        {
            ref readonly var cue = ref groups[i];
            if (!double.IsFinite(cue.Onset) || !double.IsFinite(cue.End) || cue.End < cue.Onset)
                return false;
            if (i > 0 && cue.Onset < groups[i - 1].End)
                return false;
        }
        return true;
    }

    // Timing comes from the provider. UTF-16 ranges must address the text actually
    // shaped by WPF, after whitespace and language selection but before the preview.
    internal static CapsuleLyricCues ForDisplay(LyricLine line, string primary) =>
        From(line.Text == primary ? line : new LyricLine(line.Start, line.End, primary) { Words = line.Words });

    internal static CapsuleLyricCues From(LyricLine line)
    {
        var words = MatchWords(line);
        var groups = SplitGroups(line.Text, words);
        bool hasSource = false;
        for (int i = 0; i < groups.Count; i++)
        {
            if (groups[i].Word >= 0)
            {
                hasSource = true;
                break;
            }
        }
        for (int first = 0; first < groups.Count;)
        {
            int word = groups[first].Word;
            int end = first + 1;
            while (end < groups.Count && groups[end].Word == word) end++;
            if (word >= 0)
            {
                var timing = words[word].Timing;
                SetTiming(groups, first, end, timing.Start, timing.End, estimated: false);
            }
            else
            {
                double from = first == 0 ? line.Start : groups[first - 1].End;
                double to = end < groups.Count ? words[groups[end].Word].Timing.Start : line.End;
                SetTiming(groups, first, end, from, to, estimated: true);
            }
            first = end;
        }

        var cues = new CapsuleLyricCue[groups.Count];
        for (int first = 0; first < groups.Count;)
        {
            int end = first + 1;
            while (end < groups.Count && groups[end - 1].Rest == 0 &&
                   groups[end].Onset - groups[end - 1].End < 0.24) end++;

            for (int i = first; i < end; i++)
            {
                var group = groups[i];
                double duration = group.End - group.Onset;
                double held = Math.Clamp((duration - 0.13) / 0.62, 0, 1);
                // Across a breath the first syllable picks up, the middle opens,
                // and the cadence has space to land. Fast intervening syllables stay low.
                double phase = (i - first + 0.36) / (end - first);
                double contour = Math.Pow(Math.Sin(Math.PI * Math.Pow(phase, 1.24)), 1.25);
                double accent = Math.Clamp(0.06 + 0.55 * contour + 0.47 * held, 0, 1);
                double gap = i == first ? double.PositiveInfinity : group.Onset - groups[i - 1].End;
                double pickup = gap < 0.12
                    ? Math.Min(Math.Min(duration * 0.45, 0.12 - Math.Max(0, gap)),
                        (groups[i - 1].End - groups[i - 1].Onset) * 0.55)
                    : 0;
                double release = i == end - 1 ? 0.15 + 0.085 * held :
                    Math.Clamp(0.085 + 0.22 * duration, 0.095, 0.20);
                // Some providers carry the final vowel right up to the next line.
                // Let that vowel land under its last stroke of ink before the text changes.
                double restAt = Math.Min(group.End + release, line.End);
                release = Math.Min(release, Math.Max(0.001, restAt - group.End + duration * 0.55));
                cues[i] = new(group.Offset, group.Length, group.Onset, group.End, pickup, release, restAt, accent);
            }
            first = end;
        }
        return new(cues, hasSource);
    }

    private static List<Group> SplitGroups(string text, List<(int Start, int End, LyricWord Timing)> words)
    {
        var groups = new List<Group>();
        int word = 0;
        bool separated = true;
        foreach (int i in StringInfo.ParseCombiningCharacters(text))
        {
            while (word < words.Count && i >= words[word].End) word++;
            if (!Rune.TryGetRuneAt(text, i, out var rune)) rune = Rune.ReplacementChar;
            var category = Rune.GetUnicodeCategory(rune);
            bool symbol = category is UnicodeCategory.OtherSymbol or UnicodeCategory.MathSymbol;
            if (!Rune.IsLetterOrDigit(rune) && !symbol)
            {
                if (rune.Value is not (0x27 or 0x2019)) separated = true;
                continue;
            }

            int owner = word < words.Count && i >= words[word].Start ? word : -1;
            bool separateGlyph = symbol || IsEastAsianGlyph(rune.Value);
            if (separated || separateGlyph || groups.Count == 0 || groups[^1].Word != owner)
                groups.Add(new Group(groups.Count == 0 ? 0 : i, owner));
            // English words carry several letters on one breath. CJK clusters usually carry one syllable.
            groups[^1].Weight += 1;
            separated = separateGlyph;
        }
        for (int i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            int next = i + 1 < groups.Count ? groups[i + 1].Offset : text.Length;
            group.Length = next - group.Offset;
            var segment = text.AsSpan(group.Offset, group.Length).TrimEnd();
            group.Rest = segment[^1] switch
            {
                '。' or '.' or '!' or '！' or '?' or '？' or '…' or '—' => 0.8,
                '，' or ',' or '、' or ';' or '；' or ':' or '：' => 0.5,
                _ => 0
            };
            group.Weight = Math.Clamp(0.6 + 0.4 * Math.Sqrt(group.Weight), 1, 2.45);
        }
        return groups;
    }

    private static void SetTiming(List<Group> groups, int first, int end, double from, double to, bool estimated)
    {
        double beats = 0;
        for (int i = first; i < end; i++)
        {
            var group = groups[i];
            bool cadence = i + 1 == end || group.Rest > 0;
            if (estimated && cadence) group.Weight *= 1.4;
            beats += group.Weight + (i + 1 < end ? group.Rest : 0);
        }
        double window = Math.Max(0, to - from);
        if (estimated)
        {
            // A long instrumental gap after a short line is silence. Leave it at rest
            // instead of stretching a couple of guessed words all the way to the next line.
            window = Math.Min(window, beats * 0.70 + 0.30);
            window -= Math.Min(window * 0.18, 0.42);
        }
        double beat = window / beats;
        double cursor = from;
        for (int i = first; i < end; i++)
        {
            var group = groups[i];
            group.Onset = cursor;
            group.End = cursor + beat * group.Weight;
            cursor = group.End + beat * group.Rest;
        }
    }

    private static List<(int Start, int End, LyricWord Timing)> MatchWords(LyricLine line)
    {
        var sourceWords = line.Words;
        var result = new List<(int, int, LyricWord)>(sourceWords.Count);
        var lineSpan = line.Text.AsSpan();
        int cursor = 0;
        for (int i = 0; i < sourceWords.Count; i++)
        {
            var word = sourceWords[i];
            if (!double.IsFinite(word.Start) || !double.IsFinite(word.End) || word.End <= word.Start ||
                string.IsNullOrWhiteSpace(word.Text)) continue;
            var trimmed = word.Text.AsSpan().Trim();
            int rel = word.TextStart is int known && known >= cursor && known <= lineSpan.Length - trimmed.Length &&
                lineSpan.Slice(known, trimmed.Length).SequenceEqual(trimmed)
                ? known - cursor : lineSpan[cursor..].IndexOf(trimmed, StringComparison.Ordinal);
            if (rel < 0) continue;
            int start = cursor + rel;
            if (word.TextStart is null && rel > 0 && char.IsAsciiLetterOrDigit(trimmed[0]) && char.IsAsciiLetterOrDigit(lineSpan[start - 1]))
            {
                int whole = start;
                while (whole > 0 && char.IsAsciiLetterOrDigit(lineSpan[whole - 1]))
                {
                    int next = lineSpan[(whole + 1)..].IndexOf(trimmed, StringComparison.Ordinal);
                    if (next < 0) break;
                    whole += next + 1;
                }
                start = whole;
            }
            cursor = start + trimmed.Length;
            result.Add((start, cursor, word));
        }
        return result;
    }

    private static bool IsEastAsianGlyph(int scalar) => scalar is
        >= 0x1100 and <= 0x11FF or >= 0x2E80 and <= 0xA4CF or
        >= 0xA960 and <= 0xA97F or >= 0xAC00 and <= 0xD7FF or
        >= 0xF900 and <= 0xFAFF or >= 0xFF66 and <= 0xFFDC or
        >= 0x1B000 and <= 0x1B16F or >= 0x20000 and <= 0x323AF;
}
