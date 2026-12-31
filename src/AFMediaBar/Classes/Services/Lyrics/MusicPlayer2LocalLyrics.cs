using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Models;
using TagLib.Id3v2;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>只读取已验证的当前本地录音，不遍历用户曲库。 / Reads the verified active local recording on a worker thread.</summary>
internal sealed partial class MusicPlayer2LocalLyrics(Func<CancellationToken, string?>? locate = null)
{
    internal Func<string?> MusicBeePath { get; init; } = MusicBeeCurrentFile.Read;

    internal static bool Supports(string? source) =>
        MusicPlayer2ClientControls.IsMusicPlayer2Source(source) || MediaSourceKindPolicy.TryResolveCanonicalFamily(source) == "musicbee";

    private const int MaxTextBytes = 512 * 1024;
    private static readonly Encoding StrictUnicode = new UnicodeEncoding(false, false, true);
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly Encoding? StrictGbk = CodePagesEncodingProvider.Instance.GetEncoding(54936,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    internal async Task<LyricsResult?> FindAsync(LyricsRequest request, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(2));
        var limited = budget.Token;
        try
        {
            // The player publishes PLAY before replacing recent_list.dat. Retry a mismatch or a short read,
            // never a verified file without lyrics. No file operation runs on the Explorer-attached UI thread.
            return await Task.Run(async () =>
            {
                if (MediaSourceKindPolicy.TryResolveCanonicalFamily(request.SourceAppId) == "musicbee")
                {
                    if (MusicBeePath() is not { } recording) return null;
                    var lyrics = ReadEmbeddedRecording(recording, request, limited);
                    limited.ThrowIfCancellationRequested();
                    return lyrics is not null && recording == MusicBeePath() ? lyrics : null;
                }

                var recent = locate is null ? LocateRecentList(request, limited) : locate(limited);
                if (recent is null) return null;
                foreach (int delay in new[] { 0, 100, 200, 400 })
                {
                    if (delay > 0) await Task.Delay(delay, limited).ConfigureAwait(false);
                    limited.ThrowIfCancellationRequested();
                    try
                    {
                        if (ReadCurrentPath(recent) is not { } path) continue;
                        using var file = OpenTags(path);
                        if (!Matches(file?.Tag, path, request)) continue;
                        limited.ThrowIfCancellationRequested();
                        var result = ReadLyrics(file, path, request);
                        limited.ThrowIfCancellationRequested();
                        if (ReadCurrentPath(recent) == path) return result;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException)
                    {
                        // A concurrent list rewrite can temporarily truncate or lock the file.
                    }
                }
                return null;
            }, limited).WaitAsync(limited);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Unknown tag formats, offline drives and a stalled disk must not block other sources.
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static string? LocateRecentList(LyricsRequest request, CancellationToken token)
    {
        // With more than one instance, require exactly one title/artist match.
        var player = MusicPlayer2ClientControls.FindMainWindow(
            MediaSnapshot.Disconnected with { Title = request.Title, Artist = request.Artist }, token);
        if (player is null) return null;
        var directory = MusicPlayer2ClientControls.ResolveConfigDirectory(player.ExecutableDirectory);
        return directory is null ? null : Path.Combine(directory, "recent_list.dat");
    }

    // MusicPlayer2 V2.78 CRecentList::Save (version 0). The front entry is the active list,
    // and only its second CString contains the absolute path. Never guess from favorites or history.
    internal static string? ReadCurrentPath(string recent)
    {
        if (!MusicBeeCurrentFile.IsSafeLocalFile(recent)) return null;
        using var reader = new BinaryReader(File.Open(recent, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        if (reader.ReadInt32() != 0 || reader.ReadInt32() <= 0 || reader.ReadInt32() is < 0 or > 2) return null;
        ReadCString(reader);
        reader.ReadInt32(); // sort order
        var path = ReadCString(reader);
        if (reader.ReadInt32() != 0 || reader.BaseStream.Length - reader.BaseStream.Position < 36) return null; // CUE or partial write
        if (!MusicBeeCurrentFile.IsLocalRecording(path)) return null;
        return Path.GetFullPath(path);
    }

    private static string ReadCString(BinaryReader reader)
    {
        // MFC CArchive UTF-16 marker, then the character count in one, two or four bytes.
        if (reader.ReadByte() != 0xff || reader.ReadUInt16() != 0xfffe) throw new InvalidDataException();
        int length = reader.ReadByte();
        if (length == 0xff) length = reader.ReadUInt16();
        if (length == 0xffff) length = reader.ReadInt32();
        if (length is < 0 or > 32767) throw new InvalidDataException();
        var data = reader.ReadBytes(length * 2);
        if (data.Length != length * 2) throw new EndOfStreamException();
        return StrictUnicode.GetString(data);
    }

    private sealed class SharedRecording(string path) : TagLib.File.IFileAbstraction
    {
        public string Name => path;
        public Stream ReadStream => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        public Stream WriteStream => throw new NotSupportedException();
        public void CloseStream(Stream stream) => stream.Dispose();
    }

    private static TagLib.File? OpenTags(string path)
    {
        try { return TagLib.File.Create(new SharedRecording(path), TagLib.ReadStyle.None); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            // MusicPlayer2 can decode formats unavailable to TagLib. Only a matching local
            // filename may supply an adjacent LRC in that case, never a missing recording.
            if (!File.Exists(path)) throw;
            return null;
        }
    }

    internal static bool MatchesRecording(string path, MediaSnapshot track)
    {
        using var file = OpenTags(path);
        if (string.IsNullOrWhiteSpace(file?.Tag.Title))
            return MusicPlayer2ClientControls.MatchesPlaylistEntry(path, track.Title, track.Artist);
        return Matches(file.Tag, path, new LyricsRequest(track.Title, track.Artist,
            track.LyricsAlbum ?? "", track.Duration, null, SourceAppId: track.SourceId));
    }

    internal static LyricsResult? ReadEmbeddedRecording(string path, LyricsRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!MusicBeeCurrentFile.IsLocalRecording(path)) return null;
        using var audio = OpenTags(path);
        if (audio is null || string.IsNullOrWhiteSpace(audio.Tag.Title) ||
            (!string.IsNullOrWhiteSpace(request.Artist) && TrackMetadataNormalizer.IsPlaceholderArtist(audio.Tag.FirstPerformer ?? "")) ||
            !Matches(audio.Tag, path, request)) return null;
        token.ThrowIfCancellationRequested();
        var lyrics = ReadLyrics(audio, path, request, embeddedOnly: true);
        return lyrics is { TimingKey: null } ? lyrics with { TimingKey = FileTimingKey("LocalEmbedded", path) } : lyrics;
    }

    private static bool Matches(TagLib.Tag? tag, string path, LyricsRequest request)
    {
        var title = string.IsNullOrWhiteSpace(tag?.Title) ? Path.GetFileNameWithoutExtension(path) : tag.Title;
        var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(title, tag?.FirstPerformer ?? "", request.SourceAppId, tag?.Album);
        static bool Same(string? a, string? b) =>
            string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(DecodeLyrics(a, TagLib.StringType.Latin1)?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!Same(normalized.Title, request.Title) && !Same(title, request.Title)) return false;
        if (!string.IsNullOrWhiteSpace(request.Album) && !string.IsNullOrWhiteSpace(tag?.Album) && !Same(tag.Album, request.Album))
            return false;
        if (string.IsNullOrWhiteSpace(request.Artist) || string.IsNullOrWhiteSpace(normalized.Artist) ||
            Same(normalized.Artist, request.Artist) || Same(tag?.JoinedPerformers, request.Artist)) return true;

        // TagLib may split performers into several values, or retain a single joined value.
        if (tag?.Performers is not { Length: > 0 } performers) return false;
        var separators = request.ArtistSeparators ?? ["/", ";", ",", "、", "&"];
        return QQMusicDesktopCatalog.MatchArtists(ArtistSeparatorPolicy.Split(request.Artist, separators),
            performers.SelectMany(name => ArtistSeparatorPolicy.Split(name, separators)).ToArray(), Same);
    }

    private static LyricsResult? ReadLyrics(TagLib.File? file, string path, LyricsRequest request, bool embeddedOnly = false)
    {
        // Use the verified recording, never a transient title or duration. A user can
        // save an adjustment without putting their library path in the settings file.
        LyricsResult Synchronized(string source, LyricDocument document) =>
            new(source, document) { TimingKey = FileTimingKey(source, path) };

        var id3 = file?.GetTag(TagLib.TagTypes.Id3v2) as TagLib.Id3v2.Tag;
        if (file is not null && id3 is not null)
        {
            foreach (var frame in id3.GetFrames<SynchronisedLyricsFrame>())
            {
                if (frame.Type != SynchedTextType.Lyrics || frame.Text.Length is 0 or > 20000) continue;
                double unitsPerSecond = frame.Format switch
                {
                    TimestampFormat.AbsoluteMilliseconds => 1000,
                    TimestampFormat.AbsoluteMpegFrames => MpegFramesPerSecond(file),
                    _ => 0
                };
                if (unitsPerSecond <= 0) continue;
                var drafts = new List<LyricLineDraft>();
                foreach (var part in frame.Text)
                {
                    var value = DecodeLyrics(part.Text, frame.TextEncoding) ?? "";
                    if (part.Time >= 0 && (value.Length == 0 || !LyricPlaceholderPolicy.IsPlaceholder(value)))
                        drafts.Add(new(part.Time / unitsPerSecond, null, value));
                }
                var lines = LyricTimingPolicy.Resolve(drafts, request.DurationSeconds ?? 0).ToList();
                if (request.FilterInfoLines) LyricsTextParser.FilterSharedLines(lines, request);
                if (lines.Count > 0 && (request.DurationSeconds is not > 0 || lines[0].Start < request.DurationSeconds))
                    return Synchronized("LocalEmbedded", MergeBilingualRows(new(lines, LyricsSyncType.LineSynced, "SYLT")));
            }
        }

        string? plain = null;
        if (file is not null)
        {
            foreach (var text in EmbeddedText(file, id3).Distinct(StringComparer.Ordinal))
                if (Parse(text, request, ref plain) is { } embedded)
                    return Synchronized("LocalEmbedded", embedded);
        }

        // Only the adjacent, same-basename file is eligible. Never search the music folder by song name.
        if (!embeddedOnly && ReadSidecar(Path.ChangeExtension(path, ".lrc")) is { } lrc &&
            Parse(lrc, request, ref plain) is { } sidecar)
            return Synchronized("LocalSidecar", sidecar);

        return PlainText(plain, request);
    }

    // mpv publishes text tags, not a filesystem path. Retain the player's line breaks and prefer
    // synchronized tags even when an untimed translation is returned first.
    internal static LyricsResult? ReadPlayerTags(IEnumerable<string> values, LyricsRequest request)
    {
        string? plain = null;
        foreach (string text in values)
        {
            if (Parse(text, request, ref plain) is not { } doc) continue;
            var key = SongLyricsChoice.Key(request);
            return new("LocalEmbedded", doc) { TimingKey = key is null ? null : "LocalEmbedded:track:" + key };
        }
        return PlainText(plain, request);
    }

    internal static LyricsResult? PlainText(string? plain, LyricsRequest request)
    {
        // Plain local words take precedence over a different online recording. Spread the text for
        // reading, explicitly marking it as unsynced so it is not used as vocal or seek evidence.
        if (plain is null) return null;
        var rows = plain.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(row => !LyricPlaceholderPolicy.IsPlaceholder(row)).ToArray();
        if (rows.Length == 0) return null;
        double step = request.DurationSeconds is > 0 and < double.PositiveInfinity
            ? request.DurationSeconds.Value / rows.Length : 5;
        var untimed = rows.Select((row, i) => new LyricLine(i * step, (i + 1) * step, LyricTextEncoding.DecodePlain(row)) { HasExplicitEnd = false }).ToArray();
        return new("LocalText", new(untimed, LyricsSyncType.Unsynced, "Text"));
    }

    private static double MpegFramesPerSecond(TagLib.File file)
    {
        // In SYLT frame mode a timestamp counts encoded frames, not PCM samples or milliseconds.
        if (file is not TagLib.Mpeg.AudioFile || file.InvariantStartPosition < 0 ||
            !TagLib.Mpeg.AudioHeader.Find(out var header, file, file.InvariantStartPosition, 4096) ||
            header.AudioLayer != 3) return 0;
        return header.AudioSampleRate / (header.Version == TagLib.Mpeg.Version.Version1 ? 1152d : 576d);
    }

    private static IEnumerable<string?> EmbeddedText(TagLib.File file, TagLib.Id3v2.Tag? id3)
    {
        // MusicPlayer2 uses an iTunes freeform field in addition to the standard ©lyr atom.
        string[] fields = ["LYRICS", "SYNCEDLYRICS", "UNSYNCEDLYRICS", "SYNCED LYRICS", "UNSYNCED LYRICS",
            "LRC", "LYRICS-ENG", "LYRICS-CHI", "LYRICS-ZHO", "LYRICS-UND"];
        if (file.GetTag(TagLib.TagTypes.Apple) is TagLib.Mpeg4.AppleTag apple)
        {
            yield return apple.GetDashBox("com.apple.iTunes", "Lyrics");
            foreach (var field in fields) yield return apple.GetDashBox("com.apple.iTunes", field);
        }
        if (file.GetTag(TagLib.TagTypes.Ape) is TagLib.Ape.Tag ape)
            foreach (var field in fields)
                if (ape.GetItem(field) is { Type: TagLib.Ape.ItemType.Text } item)
                    yield return item.ToString();
        var genericLyrics = file.Tag.Lyrics;
        if (id3 is not null)
        {
            foreach (var frame in id3.GetFrames<UnsynchronisedLyricsFrame>())
            {
                // Do not retry the uncorrected version of the same USLT as generic lyrics.
                if (genericLyrics == frame.Text) genericLyrics = null;
                yield return DecodeLyrics(frame.Text, frame.TextEncoding);
            }
            foreach (var user in id3.GetFrames<UserTextInformationFrame>())
                if (IsLyricsField(user.Description))
                    yield return DecodeLyrics(string.Join("\n", user.Text), user.TextEncoding);
        }
        yield return genericLyrics;
        if (file.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
            foreach (string field in fields)
                yield return xiph.GetFirstField(field);
        if (file.GetTag(TagLib.TagTypes.Asf) is TagLib.Asf.Tag asf)
            yield return asf.GetDescriptorStrings("LYRICS").FirstOrDefault();
    }

    internal static bool IsLyricsField(string? field) => field?.Trim().ToUpperInvariant() is
        "LYRICS" or "LRC" or "SYNCEDLYRICS" or "UNSYNCEDLYRICS" or "SYNCED LYRICS" or "UNSYNCED LYRICS" or
        "LYRICS-ENG" or "LYRICS-CHI" or "LYRICS-ZHO" or "LYRICS-UND";

    private static string? DecodeLyrics(string? text, TagLib.StringType encoding)
    {
        // Legacy tag writers sometimes mark GBK/UTF-8 bytes as Latin-1. Require a run of at
        // least four high bytes and a valid Chinese decoding before changing the original text.
        if (encoding != TagLib.StringType.Latin1 || text is not { Length: > 0 and <= MaxTextBytes }) return text;
        int run = 0;
        bool suspect = false;
        foreach (char c in text)
        {
            if (c > 255) return text;
            run = c < 128 ? 0 : run + 1;
            suspect |= run >= 4;
        }
        var bytes = Encoding.Latin1.GetBytes(text);
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { }
        if (!suspect && !text.Any(c => c is >= '\u0080' and <= '\u009f')) return text;
        try
        {
            var decoded = DecodeLocalBytes(bytes);
            if (decoded is null) return text;
            run = 0;
            foreach (char c in decoded)
            {
                run = c is >= '\u3040' and <= '\u9fff' or >= '\uac00' and <= '\ud7a3' ? run + 1 : 0;
                if (run >= 2) return decoded;
            }
        }
        catch (DecoderFallbackException) { }
        return text;
    }

    private static string? DecodeLocalBytes(byte[] bytes)
    {
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { }

        static string? Candidate(byte[] value, int page)
        {
            try
            {
                var enc = page == 54936 ? StrictGbk : CodePagesEncodingProvider.Instance.GetEncoding(page,
                    EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                return enc?.GetString(value);
            }
            catch (DecoderFallbackException) { return null; }
        }

        // Prefer GB18030 for ambiguous short texts. A run of kana, Hangul or common
        // traditional characters is stronger evidence than successful decoding alone.
        var chinese = Candidate(bytes, 54936);
        var japanese = Candidate(bytes, 932);
        if (japanese is not null && japanese.Count(c => c is >= '\u3041' and <= '\u30fa') >= 2)
            return japanese;
        const string common = "的一是我你他她在有和了不人天上边邊星地世界爱愛好中歌詞词这這们們时時月夜无無心风風如就想要到里裡还還對对來来何也去再见見未暂暫繁體臺灣";
        int confidence = chinese?.Count(common.Contains) ?? 0;
        var traditional = Candidate(bytes, 950);
        if (traditional is not null && traditional.Count(common.Contains) > confidence)
            return traditional;
        if (confidence == 0 && Candidate(bytes, 949) is { } korean &&
            korean.Count(c => c is >= '\uac00' and <= '\ud7a3') >= 2 &&
            korean.Any(c => "안녕하세요사랑합니다우리의그너나이을는에아다가고지하로".Contains(c)))
            return korean;
        return chinese ?? Candidate(bytes, 1252);
    }

    private static LyricDocument? Parse(string? raw, LyricsRequest request, ref string? plain)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxTextBytes) return null;
        var text = raw.Trim('\uFEFF', '\0').Trim();
        // Some MP3 tag editors flatten an entire LRC into one USLT line. Keep consecutive
        // leading stamps ([00:01][00:05]chorus) together so repeats still work.
        if (text.StartsWith('[') && text.AsSpan().IndexOfAny('\r', '\n') < 0 && text.LastIndexOf('[') > 0)
            text = JoinedLineStamp().Replace(text, "\n");
        var doc = LyricsTextParser.Parse(text, request: request, filterInfoLines: request.FilterInfoLines);
        if (doc.Lines.Count > 0)
        {
            if (request.DurationSeconds is > 0 && doc.Lines[0].Start >= request.DurationSeconds.Value) return null;
            return MergeBilingualRows(doc);
        }
        // Untimed USLT may still have an LRC metadata header. Strip only recognised headers,
        // after the timed parser has had the opportunity to apply [offset:...].
        if (text.StartsWith('[')) text = StripLrcHeaders(text);
        if (plain is null && text.Length > 0 && !text.StartsWith('[') && !text.StartsWith('<') &&
            !text.StartsWith('{') && !text.Contains('\0') && !LyricPlaceholderPolicy.IsPlaceholder(text))
            plain = text;
        return null;
    }

    [GeneratedRegex(@"(?<=[^\]\s])[ \t]*(?=\[[0-9]{1,3}:[0-5][0-9](?:\.[0-9]{1,3})?\])")]
    private static partial Regex JoinedLineStamp();

    private static string StripLrcHeaders(ReadOnlySpan<char> text)
    {
        while (text.StartsWith("["))
        {
            int end = text.IndexOfAny(']', '\r', '\n');
            if (end < 0 || text[end] != ']') break;
            int colon = text[..end].IndexOf(':');
            if (colon is < 2 or > 7) break;
            var key = text[1..colon].ToString().ToLowerInvariant();
            if (key is not ("ti" or "ar" or "al" or "by" or "offset" or "length" or "re" or "ve")) break;
            text = text[(end + 1)..].TrimStart();
        }
        return text.ToString();
    }

    // Some local LRCs store the original and its Chinese translation on two identical time stamps.
    private static LyricDocument MergeBilingualRows(LyricDocument doc)
    {
        static bool Chinese(string text) => text.Any(c => c is >= '\u3400' and <= '\u9fff') &&
            !text.Any(c => c is >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7af');
        bool japaneseRows = doc.Lines.Any(line => line.Text.Any(c => c is >= '\u3040' and <= '\u30ff'));
        List<LyricLine>? merged = null;
        for (int i = 0; i < doc.Lines.Count; i++)
        {
            var row = doc.Lines[i];
            int end = i + 1;
            while (end < doc.Lines.Count && row.Start == doc.Lines[end].Start) end++;
            int count = end - i;
            // Preserve file order: local authors put the original first, including for Chinese originals.
            // Japanese/Korean followed by romanization and Chinese is also common.
            if (count is 2 or 3 && row.Translation is null && !row.IsBackground &&
                doc.Lines[i + 1] is { Translation: null, IsBackground: false } second &&
                (count == 2 || doc.Lines[i + 2] is { Translation: null, IsBackground: false }))
            {
                var third = count == 3 ? doc.Lines[i + 2] : null;
                static bool Latin(string text) => text.Any(char.IsAsciiLetter) &&
                    !text.Any(c => c is >= '\u3040' and <= '\u9fff' or >= '\uac00' and <= '\ud7af');
                static bool Pinyin(string text) => text.Any(c => "āáǎàēéěèīíǐìōóǒòūúǔùüǖǘǚǜ".Contains(char.ToLowerInvariant(c)));
                bool alternateOrder = third != null && Latin(second.Text) && (Chinese(third.Text) ||
                    Chinese(row.Text) && Latin(third.Text) && (Pinyin(second.Text) || !Pinyin(third.Text)));
                var translation = alternateOrder ? third! : second;
                if (alternateOrder || Chinese(row.Text) != Chinese(translation.Text) || (Chinese(translation.Text) && (japaneseRows || third is not null)))
                {
                    merged ??= doc.Lines.Take(i).ToList();
                    merged.Add(new LyricLine(row.Start, row.End, row.Text)
                    {
                        Words = row.Words, HasExplicitEnd = row.HasExplicitEnd, Translation = translation.Text,
                        Romanization = row.Romanization ?? (alternateOrder ? second : third)?.Text
                    });
                    i = end - 1;
                    continue;
                }
            }
            merged?.Add(row);
        }
        return merged is null ? doc : doc with { Lines = merged };
    }

    private static string FileTimingKey(string source, string path)
    {
        var id = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));
        return $"{source}:file:{Convert.ToHexString(id)}";
    }

    internal static LyricsResult? ReadFolderEntry(string path, string raw, LyricsRequest request)
    {
        string? unused = null;
        if (Parse(raw, request, ref unused) is not { } doc) return null;
        return new("LocalSidecar", doc) { TimingKey = FileTimingKey("LocalSidecar", path) };
    }

    internal static string? ReadSidecar(string path)
    {
        try
        {
            if (!MusicBeeCurrentFile.IsSafeLocalFile(path)) return null;
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length is <= 0 or > MaxTextBytes) return null;
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            // UTF-32LE shares its first two bytes with UTF-16LE.
            if (bytes.AsSpan().StartsWith(Encoding.UTF32.Preamble)) return new UTF32Encoding(false, true, true).GetString(bytes, 4, bytes.Length - 4);
            if (bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0xFE, 0xFF })) return new UTF32Encoding(true, true, true).GetString(bytes, 4, bytes.Length - 4);
            if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble)) return StrictUnicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble)) return new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2);
            if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) return StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
            return DecodeLocalBytes(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }
}
