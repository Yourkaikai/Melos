using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AFMediaBar.Classes.Services;

internal sealed record BodianTrackInfo(
    long SongId,
    string Title,
    string Artist,
    string Album,
    string AlbumPicUrl,
    double DurationSeconds,
    DateTimeOffset UpdatedAt);

internal sealed record BodianPreferences(
    bool HotkeyOpenMedium,
    int SongMode);

internal sealed record BodianLocalState(
    BodianTrackInfo? Track,
    bool? IsPlaying,
    double PositionSeconds,
    DateTimeOffset PositionSampledAt,
    BodianPreferences Preferences);

/// <summary>
/// 读取波点音乐（<c>bodian_pc.exe</c>）本机实时状态：增量尾随 <c>bdlog\log_0.log</c>、只读快照读取
/// <c>songDB.db</c>（<c>hist_song</c>），以及解析 <c>shared_preferences.json</c>。
/// 歌曲数据库只用一个短时、只读的 SQLite 查询；由 SQLite 协调正在写入的 WAL。
/// Reads Bodian Music (<c>bodian_pc.exe</c>) local runtime state by incrementally tailing <c>bdlog\log_0.log</c>,
/// querying <c>hist_song</c> in one short SQLite read transaction, and parsing
/// <c>shared_preferences.json</c>. Works identically across normal, minimized, and tray-hidden window states.
/// </summary>
internal sealed class BodianLocalStateReader
{
    private const int InitialLogTailBytes = 256 * 1024;
    private const int MaxReadChunkBytes = 512 * 1024;
    private const int SqliteOpenReadOnly = 0x00000001;
    private const int SqliteOk = 0;
    private const int SqliteRow = 100;
    private const int SqliteDone = 101;
    private static readonly TimeSpan DbProbeInterval = TimeSpan.FromSeconds(1);
    // NTFS can report unchanged times while the player keeps its handles open. The file stamp is only a hint.
    private static readonly TimeSpan DbRevalidateInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DbLastGoodLifetime = TimeSpan.FromSeconds(15);

    private readonly string _bdLogPath;
    private readonly string _songDbPath;
    private readonly string _sharedPrefsPath;

    private int _trackedProcessId;
    private DateTimeOffset _trackedProcessStartUtc;
    private DateTimeOffset _lastReadUtc;
    private DateTimeOffset _sessionFloor;
    private long _logOffset;
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private bool _skipOversizedLine;
    private string _partialLine = string.Empty;

    private BodianTrackInfo? _logTrack;
    private DateTimeOffset? _supersededLogBeforeUtc;
    private (long Ord, long SongId, DateTimeOffset Started)? _dbPlaybackAnchor;
    private bool? _logIsPlaying;
    private DateTimeOffset? _lastMpvEventUtc;
    private bool _clockRunning;
    private DateTimeOffset? _lastLogTimestamp;
    private bool _newLogTrack;
    private double? _lastObservedFraction;
    private double _anchorPositionSeconds;
    private DateTimeOffset _anchorTimestamp;

    private (long Length, DateTime LastWriteUtc, long WalLength, DateTime WalLastWriteUtc)? _dbStamp;
    private DateTimeOffset? _lastDbProbeUtc;
    private DateTimeOffset? _lastDbSuccessUtc;
    private (long Ord, BodianTrackInfo Track)? _cachedDbTrack;

    private (long Length, DateTime LastWriteUtc) _prefsStamp;
    private BodianPreferences _cachedPrefs = new(HotkeyOpenMedium: true, SongMode: 0);

    internal BodianLocalStateReader()
        : this(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "cn.wenyu.bodian", "bodian_pc", "bdlog", "log_0.log"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "cn.wenyu.bodian", "bodian_pc", "database", "songDB.db"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "cn.wenyu.bodian", "bodian_pc", "shared_preferences.json"))
    {
    }

    internal BodianLocalStateReader(string bdLogPath, string songDbPath, string sharedPrefsPath)
    {
        _bdLogPath = bdLogPath;
        _songDbPath = songDbPath;
        _sharedPrefsPath = sharedPrefsPath;
    }

    internal void Reset()
    {
        _trackedProcessId = 0;
        _trackedProcessStartUtc = default;
        _lastReadUtc = default;
        _sessionFloor = default;
        _logOffset = 0;
        _decoder.Reset();
        _skipOversizedLine = false;
        _partialLine = string.Empty;
        _logTrack = null;
        _supersededLogBeforeUtc = null;
        _logIsPlaying = null;
        _lastMpvEventUtc = null;
        _clockRunning = false;
        _anchorPositionSeconds = 0;
        _anchorTimestamp = default;
        _lastLogTimestamp = null;
        _lastObservedFraction = null;
        _newLogTrack = false;
        _lastDbProbeUtc = null;
        ClearDbResult();
    }

    internal BodianLocalState Read(int processId, DateTimeOffset processStartUtc, bool hasActiveAudio, DateTimeOffset nowUtc)
    {
        if (processId != _trackedProcessId || processStartUtc != _trackedProcessStartUtc)
        {
            Reset();
            _trackedProcessId = processId;
            _trackedProcessStartUtc = processStartUtc;
            _sessionFloor = processStartUtc;
        }

        if (nowUtc < _lastReadUtc)
        {
            if (_clockRunning && _anchorTimestamp != default && _lastReadUtc >= _anchorTimestamp)
                _anchorPositionSeconds += (_lastReadUtc - _anchorTimestamp).TotalSeconds;
            _anchorTimestamp = nowUtc;
            _lastLogTimestamp = _supersededLogBeforeUtc = _lastMpvEventUtc = null;
            _sessionFloor = nowUtc.AddSeconds(-2);
        }
        _lastReadUtc = nowUtc;
        processStartUtc = _sessionFloor;
        ReadLogIncremental(processStartUtc, nowUtc);
        var prefs = ReadPreferences();
        var dbSample = ReadLatestSongDbTrack(nowUtc);
        (long Ord, BodianTrackInfo Track)? selectedDb = null;

        BodianTrackInfo? activeTrack = _logTrack;
        if (dbSample.Entry is { } db)
        {
            // Older clients truncate hist_song.time to a whole local second.
            bool dbFromCurrentSession = (db.Track.UpdatedAt >= processStartUtc ||
                (db.Track.UpdatedAt.Ticks % TimeSpan.TicksPerSecond == 0 &&
                 processStartUtc - db.Track.UpdatedAt < TimeSpan.FromSeconds(1))) &&
                db.Track.UpdatedAt <= nowUtc.AddSeconds(1);
            if (activeTrack is null)
            {
                // Active audio identifies a process, not which history row it is playing.
                if (dbFromCurrentSession && (!dbSample.LastKnownOnly || _dbPlaybackAnchor == (db.Ord, db.Track.SongId, db.Track.UpdatedAt)))
                {
                    activeTrack = db.Track;
                    selectedDb = db;
                }
            }
            else if (!dbSample.LastKnownOnly && db.Track.SongId == activeTrack.SongId)
            {
                // Enrich with structured JSON fields if log line missed album/artwork/duration.
                activeTrack = activeTrack with
                {
                    Artist = string.IsNullOrWhiteSpace(activeTrack.Artist) ? db.Track.Artist : activeTrack.Artist,
                    Album = string.IsNullOrWhiteSpace(activeTrack.Album) ? db.Track.Album : activeTrack.Album,
                    AlbumPicUrl = string.IsNullOrWhiteSpace(activeTrack.AlbumPicUrl) ? db.Track.AlbumPicUrl : activeTrack.AlbumPicUrl,
                    DurationSeconds = activeTrack.DurationSeconds > 0 ? activeTrack.DurationSeconds : db.Track.DurationSeconds
                };
            }
            else if (!dbSample.LastKnownOnly && dbFromCurrentSession && db.Track.UpdatedAt > activeTrack.UpdatedAt.AddSeconds(1))
            {
                activeTrack = db.Track;
                // The older log was superseded, but the new row is not a log event. Otherwise
                // deleting the DB or expiring its last-good result would leave a phantom track.
                _logTrack = null;
                _supersededLogBeforeUtc = db.Track.UpdatedAt;
                selectedDb = db;
            }
        }

        bool? playing = _logIsPlaying;
        if (activeTrack is not null)
        {
            // A pause from the previous song is not evidence about a newly selected database row.
            var eventUtc = _lastMpvEventUtc;
            if (selectedDb is { } selected && (eventUtc is null || eventUtc.Value < selected.Track.UpdatedAt))
            {
                playing = null;
                eventUtc = null;
                if (!dbSample.LastKnownOnly) { _logIsPlaying = null; _lastMpvEventUtc = null; }
            }
            playing ??= hasActiveAudio; // If mpv is silent, the process's audio is an estimate.
            if (selectedDb is { } fresh && !dbSample.LastKnownOnly)
                AdoptDbPlayback(fresh, playing.Value, eventUtc, nowUtc);
            if (selectedDb is not null && dbSample.LastKnownOnly && !_clockRunning)
                playing = false; // A stale row cannot establish a new playing anchor.
            // An info-only log still supplies a useful start time on the first audio sample.
            var at = selectedDb is null && _newLogTrack && eventUtc is null && playing.Value
                ? InitialAnchor(activeTrack, activeTrack.UpdatedAt, nowUtc)
                : eventUtc ?? nowUtc;
            SetClockRunning(playing.Value, at);
            if (_newLogTrack && playing.Value && IsExpiredAnchor(activeTrack, _anchorTimestamp, nowUtc))
                _anchorTimestamp = nowUtc;
        }
        _newLogTrack = false;

        var position = ComputePositionSeconds(activeTrack, playing == true, nowUtc);
        return new BodianLocalState(activeTrack, playing, position, nowUtc, prefs);
    }

    // The history timestamp is not a live playhead. A cold attach may see a row many hours
    // older than the entire song. Start estimating at observation instead of pinning it to EOF.
    private static bool IsExpiredAnchor(BodianTrackInfo track, DateTimeOffset at, DateTimeOffset now) =>
        at > now || (track.DurationSeconds > 0 && (now - at).TotalSeconds >= track.DurationSeconds);

    private static DateTimeOffset InitialAnchor(BodianTrackInfo track, DateTimeOffset at, DateTimeOffset now) =>
        IsExpiredAnchor(track, at, now) ? now : at;

    private void AdoptDbPlayback((long Ord, BodianTrackInfo Track) db, bool playing, DateTimeOffset? eventUtc,
        DateTimeOffset nowUtc)
    {
        var identity = (db.Ord, db.Track.SongId, db.Track.UpdatedAt);
        if (_dbPlaybackAnchor == identity) return;
        _dbPlaybackAnchor = identity;
        _clockRunning = playing;
        _anchorPositionSeconds = 0;
        _lastObservedFraction = null;
        _anchorTimestamp = InitialAnchor(db.Track, eventUtc ?? db.Track.UpdatedAt, nowUtc);
    }

    internal BodianLocalState CorrectPosition(BodianLocalState state, BodianProgressReader.Reading sample)
    {
        // Discard delayed UIA results after another selection, process, pause or restart.
        if (sample.Player.ProcessId != _trackedProcessId || sample.Player.ProcessStartUtc != _trackedProcessStartUtc ||
            state.Track is not { DurationSeconds: > 0 } track || track != sample.Track ||
            sample.SampledAt < _anchorTimestamp || sample.SampledAt > state.PositionSampledAt ||
            (state.PositionSampledAt - sample.SampledAt).TotalSeconds > 4 ||
            !double.IsFinite(sample.Fraction) || sample.Fraction is < 0 or > 1 ||
            sample.Fraction == _lastObservedFraction) return state;

        _lastObservedFraction = sample.Fraction;
        double measured = sample.Fraction * track.DurationSeconds;
        double expected = ComputePositionSeconds(track, state.IsPlaying == true, sample.SampledAt);
        // Flutter rounds its slider to whole percentages. Let the smooth clock run inside
        // one reporting step, rather than making lyrics jump every time the label changes.
        if (Math.Abs(measured - expected) <= Math.Max(1, track.DurationSeconds * .01)) return state;
        _anchorPositionSeconds = measured;
        _anchorTimestamp = sample.SampledAt;
        return state with { PositionSeconds = ComputePositionSeconds(track, state.IsPlaying == true, state.PositionSampledAt) };
    }

    private void SetClockRunning(bool next, DateTimeOffset at)
    {
        if (_clockRunning == next || at < _anchorTimestamp) return;
        if (_clockRunning && _anchorTimestamp != default)
            _anchorPositionSeconds += (at - _anchorTimestamp).TotalSeconds;
        _anchorTimestamp = at;
        _clockRunning = next;
    }

    internal double ComputePositionSeconds(BodianTrackInfo? track, bool isPlaying, DateTimeOffset nowUtc)
    {
        if (track is null) return 0;
        double position = _anchorPositionSeconds;
        if (isPlaying && _anchorTimestamp != default)
        {
            var elapsed = (nowUtc - _anchorTimestamp).TotalSeconds;
            if (double.IsFinite(elapsed) && elapsed > 0)
            {
                position += elapsed;
            }
        }

        if (!double.IsFinite(position) || position < 0) return 0;
        return track.DurationSeconds > 0 ? Math.Min(position, track.DurationSeconds) : position;
    }

    private void ReadLogIncremental(DateTimeOffset processStartUtc, DateTimeOffset nowUtc)
    {
        try
        {
            if (!File.Exists(_bdLogPath)) return;
            using var stream = PlayerLocalFile.Open(_bdLogPath, long.MaxValue);
            var length = stream.Length;
            if (length < _logOffset)
            {
                // Log rotated or truncated by mixin_logger.
                _logOffset = 0;
                _decoder.Reset();
                _skipOversizedLine = false;
                _partialLine = string.Empty;
            }

            if (_logOffset == 0 && length > InitialLogTailBytes)
            {
                _logOffset = length - InitialLogTailBytes;
                stream.Seek(_logOffset, SeekOrigin.Begin);
                // Discard partial first line when seeking into the middle of an existing log.
                DiscardLine(stream);
                _logOffset = stream.Position;
            }
            else if (_logOffset > 0)
            {
                stream.Seek(_logOffset, SeekOrigin.Begin);
            }

            if (stream.Position >= length) return;

            var remaining = (int)Math.Min(length - stream.Position, MaxReadChunkBytes);
            var buffer = new byte[remaining];
            var read = stream.Read(buffer, 0, remaining);
            if (read <= 0) return;

            _logOffset = stream.Position;
            var chars = new char[Encoding.UTF8.GetMaxCharCount(read)];
            var count = _decoder.GetChars(buffer, 0, read, chars, 0, flush: false);
            var chunk = new string(chars, 0, count);
            if (_skipOversizedLine)
            {
                var newline = chunk.IndexOf('\n');
                if (newline < 0) return;
                chunk = chunk[(newline + 1)..];
                _skipOversizedLine = false;
            }
            var combined = _partialLine.Length > 0 ? _partialLine + chunk : chunk;
            var lines = combined.Split('\n');
            if (!combined.EndsWith('\n'))
            {
                _skipOversizedLine = lines[^1].Length > 64 * 1024;
                _partialLine = _skipOversizedLine ? string.Empty : lines[^1];
                ProcessLogLines(lines.AsSpan(0, lines.Length - 1), processStartUtc, nowUtc);
            }
            else
            {
                _partialLine = string.Empty;
                ProcessLogLines(lines, processStartUtc, nowUtc);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Transient file rotation/access races are tolerated; next poll retries cleanly.
        }
    }

    private static void DiscardLine(Stream stream)
    {
        int b;
        while ((b = stream.ReadByte()) != -1)
        {
            if (b == '\n') break;
        }
    }

    private void ProcessLogLines(ReadOnlySpan<string> lines, DateTimeOffset processStartUtc, DateTimeOffset nowUtc)
    {
        foreach (var raw in lines)
        {
            var line = raw.TrimStart('\uFEFF').TrimEnd('\r');
            if (line.Length < 24) continue;
            if (!TryParseLogTimestamp(line, out var timestamp)) continue;
            if (timestamp < processStartUtc || timestamp > nowUtc.AddSeconds(1) ||
                (_supersededLogBeforeUtc is { } cutoff && timestamp < cutoff) ||
                (_lastLogTimestamp is { } seen && timestamp < seen)) continue;
            _lastLogTimestamp = timestamp;

            // Bodian emits this selection marker even when the same recording is started
            // again. Its "position" belongs to the OLD item and is never a seek readback.
            if (TryParseSelection(line, out var nextId))
            {
                if (_logTrack is { } current && current.SongId == nextId && timestamp > current.UpdatedAt)
                {
                    _logTrack = current with { UpdatedAt = timestamp };
                    StartLogTrack(timestamp);
                }
                continue;
            }

            if (TryParseSongInfoLine(line, timestamp, out var track))
            {
                bool trackChanged = _logTrack is null ||
                                    _logTrack.SongId != track.SongId ||
                                    !string.Equals(_logTrack.Title, track.Title, StringComparison.Ordinal);
                _logTrack = track;
                if (trackChanged)
                {
                    var confirmsDb = _dbPlaybackAnchor is { } known && known.SongId == track.SongId;
                    _dbPlaybackAnchor = null;
                    if (!confirmsDb) StartLogTrack(timestamp);
                }
                continue;
            }

            if (TryParseMpvPlayingEvent(line, out var playing))
            {
                if (_lastMpvEventUtc is { } previous && timestamp < previous) continue;
                _lastMpvEventUtc = timestamp;
                _logIsPlaying = playing;
                SetClockRunning(playing, timestamp);
                continue;
            }

            if (line.Contains("mpv completed event=true", StringComparison.Ordinal))
            {
                if (_lastMpvEventUtc is { } previous && timestamp < previous) continue;
                _lastMpvEventUtc = timestamp;
                _clockRunning = false;
                _logIsPlaying = false;
                _lastObservedFraction = null;
                _anchorPositionSeconds = 0;
                _anchorTimestamp = timestamp;
            }
        }
    }

    private void StartLogTrack(DateTimeOffset timestamp)
    {
        _logIsPlaying = null;
        _lastMpvEventUtc = null;
        _clockRunning = false;
        _newLogTrack = true;
        _lastObservedFraction = null;
        _anchorPositionSeconds = 0;
        _anchorTimestamp = timestamp;
    }

    private static bool TryParseSelection(string line, out long id)
    {
        id = 0;
        if (!line.Contains("play old song info id:", StringComparison.Ordinal)) return false;
        var next = ExtractBetween(line, ", new song info id:", " name:");
        return long.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) && id > 0;
    }

    private BodianPreferences ReadPreferences()
    {
        try
        {
            var info = new FileInfo(_sharedPrefsPath);
            if (!info.Exists) return _cachedPrefs;
            var stamp = (info.Length, info.LastWriteTimeUtc);
            if (stamp == _prefsStamp) return _cachedPrefs;

            using var stream = PlayerLocalFile.Open(_sharedPrefsPath);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var json = reader.ReadToEnd();
            if (TryParseSharedPreferences(json, out var parsed))
            {
                _cachedPrefs = parsed;
                _prefsStamp = stamp;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return _cachedPrefs;
    }

    private void ClearDbResult()
    {
        _dbStamp = null;
        _lastDbSuccessUtc = null;
        _cachedDbTrack = null;
        _dbPlaybackAnchor = null;
    }

    private readonly record struct DbSample((long Ord, BodianTrackInfo Track)? Entry, bool LastKnownOnly);

    private static int _sqliteUnavailable;

    private DbSample ReadLatestSongDbTrack(DateTimeOffset nowUtc)
    {
        if (Volatile.Read(ref _sqliteUnavailable) != 0) return LastGood();
        if (_lastDbProbeUtc is { } previous)
        {
            if (nowUtc < previous) ClearDbResult(); // Wall-clock adjustment: never prolong a stale entry.
            else if (nowUtc - previous < DbProbeInterval) return LastGood();
        }
        _lastDbProbeUtc = nowUtc;

        try
        {
            if (!PlayerLocalFile.SafeDatabase(_songDbPath)) return LastGood();
            var db = new FileInfo(_songDbPath);
            var wal = new FileInfo(_songDbPath + "-wal");
            // Length throws for a missing source, unlike FileInfo.Exists which also hides access errors.
            var stamp = (db.Length, db.LastWriteTimeUtc, wal.Exists ? wal.Length : 0L,
                wal.Exists ? wal.LastWriteTimeUtc : DateTime.MinValue);
            if (_dbStamp == stamp && _lastDbSuccessUtc is { } ok && nowUtc - ok < DbRevalidateInterval)
                return new(_cachedDbTrack, LastKnownOnly: false);

            // A BUSY/error/invalid row is not a successful read of this stamp. Retry on a later poll,
            // even if the files have not changed. Never sleep or spin on the player's lock.
            _dbStamp = null;
            if (db.Length >= 100 && TryReadSongDbSnapshot(_songDbPath, out var entry))
            {
                _dbStamp = stamp;
                _lastDbSuccessUtc = nowUtc;
                _cachedDbTrack = entry; // A successful empty SELECT clears an old song.
                if (entry is null) _dbPlaybackAnchor = null;
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Do not carry a deleted/replaced database's song into another session.
            ClearDbResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            if (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException &&
                Interlocked.Exchange(ref _sqliteUnavailable, 1) == 0)
                AppLogService.Current?.Warn("BodianLocalStateReader", $"Optional SQLite reader disabled ({ex.GetType().Name}).");
            _dbStamp = null;
        }
        return LastGood();

        DbSample LastGood() => new(
            _lastDbSuccessUtc is { } success && nowUtc - success <= DbLastGoodLifetime ? _cachedDbTrack : null,
            LastKnownOnly: _dbStamp is null);
    }

    // The single SELECT is an implicit SQLite read transaction across main + WAL; copying those
    // files separately can return an old but perfectly valid database during a writer checkpoint.
    // No CREATE, no write access, no PRAGMAs and no busy timeout. Copy just the chosen row into
    // managed memory, then release the statement/connection before doing JSON work.
    private static bool TryReadSongDbSnapshot(string path, out (long Ord, BodianTrackInfo Track)? entry)
    {
        entry = null;
        long ord, id;
        string json, time;
        var openResult = NativeSqlite.OpenReadOnly(path, out var db);
        try
        {
            if (openResult != SqliteOk || db == 0) return false;
            const string sql = "SELECT ord, id, json, time FROM hist_song ORDER BY ord DESC LIMIT 1";
            var prepareResult = NativeSqlite.Prepare(db, sql, out var stmt);
            try
            {
                if (prepareResult != SqliteOk || stmt == 0) return false;
                var rc = NativeSqlite.Step(stmt);
                if (rc == SqliteDone) return true;
                if (rc != SqliteRow) return false;

                ord = NativeSqlite.ColumnInt64(stmt, 0);
                id = NativeSqlite.ColumnInt64(stmt, 1);
                json = NativeSqlite.ColumnText(stmt, 2);
                time = NativeSqlite.ColumnText(stmt, 3);
                if (NativeSqlite.Step(stmt) != SqliteDone) return false;
            }
            finally { NativeSqlite.Finalize(stmt); }
        }
        finally { NativeSqlite.Close(db); } // SQLite can return a handle even when the open fails.

        if (!TryParseSqliteTimestamp(time, out var updatedAt) ||
            !TryParseHistSongJson(json, id, updatedAt, out var track)) return false;
        entry = (ord, track);
        return true;
    }

    internal static bool TryParseLogTimestamp(string line, out DateTimeOffset timestamp)
    {
        timestamp = default;
        var span = line.AsSpan().TrimStart('\uFEFF');
        if (span.Length < 23) return false;
        if (!DateTimeOffset.TryParseExact(
                span[..23],
                "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var localTime))
        {
            return false;
        }

        timestamp = localTime;
        return true;
    }

    internal static bool TryParseSqliteTimestamp(string? text, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (trimmed.Length < 19 || trimmed[4] != '-' || trimmed[7] != '-') return false;
        string[] formats =
        [
            "yyyy-MM-dd HH:mm:ss.ffffff",
            "yyyy-MM-dd HH:mm:ss.fff",
            "yyyy-MM-dd HH:mm:ss"
        ];
        if (DateTimeOffset.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
        {
            timestamp = dt;
            return true;
        }
        return DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out timestamp);
    }

    internal static bool TryParseMpvPlayingEvent(string line, out bool isPlaying)
    {
        isPlaying = false;
        const string marker = "mpv playing event=";
        var idx = line.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return false;
        var value = line.AsSpan(idx + marker.Length).Trim();
        if (value.StartsWith("true", StringComparison.OrdinalIgnoreCase))
        {
            isPlaying = true;
            return true;
        }
        if (value.StartsWith("false", StringComparison.OrdinalIgnoreCase))
        {
            isPlaying = false;
            return true;
        }
        return false;
    }

    internal static bool TryParseSongInfoLine(string line, DateTimeOffset timestamp, out BodianTrackInfo track)
    {
        track = null!;
        const string marker = "歌曲的完整参数信息:{";
        var start = line.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return false;

        var body = line[(start + marker.Length)..];
        var idStr = ExtractBetween(body, "id: ", ", name: ");
        var name = ExtractBetween(body, ", name: ", ", albumId: ")?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return false;

        long.TryParse(idStr?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var songId);
        var album = ExtractBetween(body, ", album: ", ", albumPic: ")?.Trim() ?? string.Empty;
        var albumPic = ExtractBetween(body, ", albumPic: ", ", albumPic120: ")?.Trim() ?? string.Empty;
        var artist = ExtractBetween(body, ", artist: ", ", artistId: ")?.Trim() ?? string.Empty;
        var durationStr = ExtractBetween(body, ", duration: ", ", releaseDate: ")
                          ?? ExtractBetween(body, ", duration: ", ", ");
        double.TryParse(durationStr?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration);
        if (!double.IsFinite(duration) || duration < 0) duration = 0;

        track = new BodianTrackInfo(
            SongId: songId,
            Title: name,
            Artist: artist,
            Album: album,
            AlbumPicUrl: albumPic,
            DurationSeconds: duration,
            UpdatedAt: timestamp);
        return true;
    }

    internal static bool TryParseHistSongJson(string json, long fallbackSongId, DateTimeOffset updatedAt, out BodianTrackInfo track)
    {
        track = null!;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var root = doc.RootElement;

            var name = TryReadString(root, "name");
            if (string.IsNullOrWhiteSpace(name)) name = TryReadString(root, "songName");
            if (string.IsNullOrWhiteSpace(name)) return false;

            long songId = fallbackSongId;
            if (root.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.Number && idProp.TryGetInt64(out var parsedId))
            {
                songId = parsedId;
            }

            var artist = TryReadString(root, "artist") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(artist) && root.TryGetProperty("artists", out var artistsProp) && artistsProp.ValueKind == JsonValueKind.Array)
            {
                var names = new List<string>();
                foreach (var item in artistsProp.EnumerateArray())
                {
                    var n = TryReadString(item, "name");
                    if (!string.IsNullOrWhiteSpace(n)) names.Add(n);
                }
                artist = string.Join(" / ", names);
            }

            var album = TryReadString(root, "album") ?? string.Empty;
            var albumPic = TryReadString(root, "albumPic") ?? TryReadString(root, "albumPic120") ?? string.Empty;
            double duration = 0;
            if (root.TryGetProperty("duration", out var durProp))
            {
                if (durProp.ValueKind == JsonValueKind.Number && durProp.TryGetDouble(out var d) && double.IsFinite(d) && d > 0)
                    duration = d;
                else if (durProp.ValueKind == JsonValueKind.String &&
                         double.TryParse(durProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ds) &&
                         double.IsFinite(ds) && ds > 0)
                    duration = ds;
            }

            track = new BodianTrackInfo(
                SongId: songId,
                Title: name.Trim(),
                Artist: artist.Trim(),
                Album: album.Trim(),
                AlbumPicUrl: albumPic.Trim(),
                DurationSeconds: duration,
                UpdatedAt: updatedAt);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool TryParseSharedPreferences(string json, out BodianPreferences prefs)
    {
        prefs = new BodianPreferences(HotkeyOpenMedium: true, SongMode: 0);
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var root = doc.RootElement;

            bool hotkeyOpenMedium = true;
            if (root.TryGetProperty("flutter.hotkey_open_medium", out var hkProp))
            {
                if (hkProp.ValueKind == JsonValueKind.False) hotkeyOpenMedium = false;
                else if (hkProp.ValueKind == JsonValueKind.True) hotkeyOpenMedium = true;
            }

            int songMode = 0;
            if (root.TryGetProperty("flutter.song_mode", out var modeProp) && modeProp.ValueKind == JsonValueKind.Number && modeProp.TryGetInt32(out var parsedMode))
            {
                songMode = parsedMode;
            }

            prefs = new BodianPreferences(hotkeyOpenMedium, songMode);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? ExtractBetween(string text, string startMarker, string endMarker)
    {
        var startIdx = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (startIdx < 0) return null;
        var valueStart = startIdx + startMarker.Length;
        var endIdx = text.IndexOf(endMarker, valueStart, StringComparison.Ordinal);
        if (endIdx < valueStart) return null;
        return text[valueStart..endIdx];
    }

    private static string? TryReadString(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()?.Trim()
            : null;

    private static class NativeSqlite
    {
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_open_v2")]
        private static extern int sqlite3_open_v2(byte[] filenameUtf8, out nint ppDb, int flags, nint zVfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_close_v2")]
        private static extern int sqlite3_close_v2(nint db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_prepare_v2")]
        private static extern int sqlite3_prepare_v2(nint db, byte[] sqlUtf8, int nByte, out nint ppStmt, out nint pzTail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_step")]
        private static extern int sqlite3_step(nint stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_finalize")]
        private static extern int sqlite3_finalize(nint stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_int64")]
        private static extern long sqlite3_column_int64(nint stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_text")]
        private static extern nint sqlite3_column_text(nint stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_bytes")]
        private static extern int sqlite3_column_bytes(nint stmt, int iCol);

        internal static int OpenReadOnly(string path, out nint db)
        {
            var utf8 = Encoding.UTF8.GetBytes(path + "\0");
            return sqlite3_open_v2(utf8, out db, SqliteOpenReadOnly, 0);
        }

        internal static void Close(nint db)
        {
            if (db != 0) sqlite3_close_v2(db);
        }

        internal static int Prepare(nint db, string sql, out nint stmt)
        {
            var utf8 = Encoding.UTF8.GetBytes(sql + "\0");
            return sqlite3_prepare_v2(db, utf8, -1, out stmt, out _);
        }

        internal static int Step(nint stmt) => sqlite3_step(stmt);

        internal static void Finalize(nint stmt)
        {
            if (stmt != 0) sqlite3_finalize(stmt);
        }

        internal static long ColumnInt64(nint stmt, int col) => sqlite3_column_int64(stmt, col);

        internal static string ColumnText(nint stmt, int col)
        {
            var ptr = sqlite3_column_text(stmt, col);
            if (ptr == 0) return string.Empty;
            var len = sqlite3_column_bytes(stmt, col);
            if (len is <= 0 or > 4 * 1024 * 1024) return string.Empty;
            var bytes = new byte[len];
            Marshal.Copy(ptr, bytes, 0, len);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
