using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class BodianMusicProviderTests
{
    [TestMethod]
    public void BodianSourceClassificationFormattingLyricsAndHonestGatingMatchContract()
    {
        Assert.AreEqual("bodian", MediaSourceKindPolicy.TryResolveCanonicalFamily("bodian_pc.exe"));
        Assert.AreEqual("bodian", MediaSourceKindPolicy.TryResolveCanonicalFamily("bodian"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("bodian_pc.exe"));

        var filter = new SmtcSourceFilterSettings(true, ["bodian"]).Normalize();
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("bodian_pc.exe", filter));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("bodian_pc", filter));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed("KuGou.exe", filter));

        var resolver = new MediaSourceProcessResolver();
        CollectionAssert.Contains(resolver.ResolveProcessNames("bodian_pc.exe").ToArray(), "bodian_pc");
        CollectionAssert.Contains(resolver.ResolveProcessNames("bodian").ToArray(), "bodian_pc");

        Assert.AreEqual(LyricsSourceCatalog.QQMusic, LyricsSourcePolicy.ResolvePreferredSourceName("bodian_pc.exe"));
        Assert.AreEqual(LyricsSourceCatalog.QQMusic, LyricsSourcePolicy.ResolvePreferredSourceName("bodian"));

        var normalized = TrackMetadataNormalizer.NormalizeForEnrichment("小半 - 波点音乐", "波点音乐", "bodian_pc.exe");
        Assert.AreEqual("小半", normalized.Title);
        Assert.AreEqual(string.Empty, normalized.Artist);

        var connected = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            SourceId = BodianMusicMediaProvider.BodianSourceId,
            Title = "小半",
            Artist = "陈粒"
        };
        // Favorites and repeat-mode writes are honestly disabled for Bodian (QR login wall / no tray-safe API).
        Assert.IsNull(PlayerFavorites.For(connected));
        Assert.IsFalse(MediaRepeatAvailability.IsClickable(MediaRepeatMode.Unavailable, connected.SourceId));
        Assert.IsFalse(MediaRepeatAvailability.UsesNativeMode(connected.SourceId));
    }

    [TestMethod]
    public void RunningPlayerDiagnosticRecognizesBodianAndClearsOnceConnected()
    {
        var filter = SmtcSourceFilterSettings.Default;
        var diag = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["bodian_pc"],
            audioSessionProcessNames: ["bodian_pc"],
            activeSessionSourceIds: [],
            discoveredSourceIds: [],
            filterSettings: filter);

        Assert.AreEqual(1, diag.Count);
        Assert.AreEqual("bodian", diag[0].PlayerId);
        Assert.AreEqual("bodian_pc", diag[0].ProcessName);
        Assert.AreEqual("Media.Diagnostic.Guide.Bodian", diag[0].GuideKey);
        Assert.AreEqual(PlayerDiagnosticState.PlayingWithoutSmtc, diag[0].State);

        var cleared = RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcessNames: ["bodian_pc"],
            audioSessionProcessNames: ["bodian_pc"],
            activeSessionSourceIds: ["bodian_pc.exe"],
            discoveredSourceIds: ["bodian_pc.exe"],
            filterSettings: filter);
        Assert.AreEqual(0, cleared.Count);
    }

    [TestMethod]
    public void BodianClientControlsMapsTransportCommandsToRegisteredHotkeyIds()
    {
        Assert.AreEqual(BodianClientControls.HotkeyIdPlayPause, BodianClientControls.MapCommandToHotkeyId(MediaTransportCommand.Play));
        Assert.AreEqual(BodianClientControls.HotkeyIdPlayPause, BodianClientControls.MapCommandToHotkeyId(MediaTransportCommand.Pause));
        Assert.AreEqual(BodianClientControls.HotkeyIdPlayPause, BodianClientControls.MapCommandToHotkeyId(MediaTransportCommand.TogglePlayPause));
        Assert.AreEqual(BodianClientControls.HotkeyIdNext, BodianClientControls.MapCommandToHotkeyId(MediaTransportCommand.Next));
        Assert.AreEqual(BodianClientControls.HotkeyIdPrevious, BodianClientControls.MapCommandToHotkeyId(MediaTransportCommand.Previous));
    }

    [TestMethod]
    public void BodianLocalStateReaderParsesLogEventsClockPauseResumeSwitchAndRotation()
    {
        var tempDir = CreateTempDir();
        try
        {
            var logPath = Path.Combine(tempDir, "log_0.log");
            var dbPath = Path.Combine(tempDir, "songDB.db");
            var prefsPath = Path.Combine(tempDir, "shared_preferences.json");
            File.WriteAllText(prefsPath, """{"flutter.hotkey_open_medium":true,"flutter.song_mode":2}""", Encoding.UTF8);

            var baseLocal = new DateTime(2026, 12, 7, 8, 0, 0, DateTimeKind.Local);
            var processStartUtc = new DateTimeOffset(baseLocal).ToUniversalTime();
            string Ts(double seconds) => baseLocal.AddSeconds(seconds).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

            // Include a stale entry from 10 minutes earlier that must be ignored.
            var initialLines = string.Join('\n',
                $"{Ts(-600)} [I] 歌曲的完整参数信息:{{id: 1, name: OldSong, albumId: 1, album: OldAlb, albumPic: https://example.com/old.webp, albumPic120: https://example.com/old120.webp, artist: OldArt, artistId: 1, duration: 100, releaseDate: 2020-01-01}}",
                $"{Ts(2)} [I] 歌曲的完整参数信息:{{id: 7214800, name: Hello, World, albumId: 562715, album: 小梦大半, albumPic: https://img4.kuwo.cn/star/albumcover/800/12/28/3566390289.webp, albumPic120: https://img4.kuwo.cn/star/albumcover/240/12/28/3566390289.webp, artist: 陈粒, artistId: 123, duration: 297, releaseDate: 2016-07-26}}",
                $"{Ts(2.005)} [I] mpv playing event=false",
                $"{Ts(3.2)} [I] mpv playing event=true",
                string.Empty);
            File.WriteAllText(logPath, initialLines, Encoding.UTF8);

            var reader = new BodianLocalStateReader(logPath, dbPath, prefsPath);
            var s1 = reader.Read(processId: 4242, processStartUtc, hasActiveAudio: true, nowUtc: new DateTimeOffset(baseLocal.AddSeconds(13.2)).ToUniversalTime());

            Assert.IsNotNull(s1.Track);
            Assert.AreEqual(7214800L, s1.Track.SongId);
            Assert.AreEqual("Hello, World", s1.Track.Title);
            Assert.AreEqual("陈粒", s1.Track.Artist);
            Assert.AreEqual("小梦大半", s1.Track.Album);
            Assert.AreEqual("https://img4.kuwo.cn/star/albumcover/800/12/28/3566390289.webp", s1.Track.AlbumPicUrl);
            Assert.AreEqual(297d, s1.Track.DurationSeconds, 0.001);
            Assert.AreEqual(true, s1.IsPlaying);
            Assert.AreEqual(10.0, s1.PositionSeconds, 0.05);
            Assert.IsTrue(s1.Preferences.HotkeyOpenMedium);
            Assert.AreEqual(2, s1.Preferences.SongMode);

            // Pause at t=15.2s (12s played), check position stays frozen at t=20.2s.
            File.AppendAllText(logPath, $"{Ts(15.2)} [I] mpv playing event=false\n", Encoding.UTF8);
            var s2 = reader.Read(4242, processStartUtc, hasActiveAudio: false, nowUtc: new DateTimeOffset(baseLocal.AddSeconds(20.2)).ToUniversalTime());
            Assert.AreEqual(false, s2.IsPlaying);
            Assert.AreEqual(12.0, s2.PositionSeconds, 0.05);

            // Resume at t=25.2s, check position at t=30.2s -> 17s.
            File.AppendAllText(logPath, $"{Ts(25.2)} [I] mpv playing event=true\n", Encoding.UTF8);
            var s3 = reader.Read(4242, processStartUtc, hasActiveAudio: true, nowUtc: new DateTimeOffset(baseLocal.AddSeconds(30.2)).ToUniversalTime());
            Assert.AreEqual(true, s3.IsPlaying);
            Assert.AreEqual(17.0, s3.PositionSeconds, 0.05);

            // Duplicate mpv playing event=true at t=32.2s (rebuffer) must keep elapsed time without rewinding!
            File.AppendAllText(logPath, $"{Ts(32.2)} [I] mpv playing event=true\n", Encoding.UTF8);
            var s3b = reader.Read(4242, processStartUtc, hasActiveAudio: true, nowUtc: new DateTimeOffset(baseLocal.AddSeconds(34.2)).ToUniversalTime());
            Assert.AreEqual(true, s3b.IsPlaying);
            Assert.AreEqual(21.0, s3b.PositionSeconds, 0.05);

            // Simulate log rotation (truncate shorter than previous offset) and track switch to a new song.
            var rotatedLines = string.Join('\n',
                $"{Ts(40)} [I] 歌曲的完整参数信息:{{id: 26277053, name: 在你的身边, albumId: 26983015, album: 在你的身边, albumPic: https://img4.kuwo.cn/star/albumcover/800/s3s38/21/3115970446.webp, albumPic120: https://img4.kuwo.cn/star/albumcover/240/s3s38/21/3115970446.webp, artist: 盛哲, artistId: 1476387, duration: 262, releaseDate: 2017-05-02}}",
                $"{Ts(40.002)} [I] mpv playing event=false",
                $"{Ts(41.0)} [I] mpv playing event=true",
                string.Empty);
            File.WriteAllText(logPath, rotatedLines, Encoding.UTF8);

            var s4 = reader.Read(4242, processStartUtc, hasActiveAudio: true, nowUtc: new DateTimeOffset(baseLocal.AddSeconds(44.0)).ToUniversalTime());
            Assert.IsNotNull(s4.Track);
            Assert.AreEqual(26277053L, s4.Track.SongId);
            Assert.AreEqual("在你的身边", s4.Track.Title);
            Assert.AreEqual("盛哲", s4.Track.Artist);
            Assert.AreEqual(true, s4.IsPlaying);
            Assert.AreEqual(3.0, s4.PositionSeconds, 0.05);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [TestMethod]
    public void BodianLocalStateReaderReadsSongDbSnapshotNonLockingAndFallsBackWhenLogMissing()
    {
        var tempDir = CreateTempDir();
        try
        {
            var logPath = Path.Combine(tempDir, "missing.log");
            var dbPath = Path.Combine(tempDir, "songDB.db");
            var prefsPath = Path.Combine(tempDir, "shared_preferences.json");
            File.WriteAllText(prefsPath, """{"flutter.hotkey_open_medium":false,"flutter.song_mode":1}""", Encoding.UTF8);

            var nowLocal = DateTime.Now;
            var timeStr = nowLocal.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
            CreateTestSongDb(dbPath,
                (1, 7214800, """{"id":7214800,"name":"小半","artist":"陈粒","album":"小梦大半","albumPic":"https://img4.kuwo.cn/a.webp","duration":297}""", nowLocal.AddMinutes(-2).ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)),
                (2, 541685970, """{"id":541685970,"name":"Boca","artists":[{"name":"Arkadiy Lazebnik"}],"album":"Boca","albumPic":"https://img4.kuwo.cn/b.webp","duration":67}""", timeStr));

            // Keep an open shared writer handle to ensure snapshot reading never fails or blocks on a live DB.
            using var simulatedClientHandle = new FileStream(dbPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

            var reader = new BodianLocalStateReader(logPath, dbPath, prefsPath);
            var state = reader.Read(
                processId: 9001,
                processStartUtc: new DateTimeOffset(nowLocal.AddSeconds(-10)).ToUniversalTime(),
                hasActiveAudio: true,
                nowUtc: new DateTimeOffset(nowLocal.AddSeconds(2)).ToUniversalTime());

            Assert.IsNotNull(state.Track);
            Assert.AreEqual(541685970L, state.Track.SongId);
            Assert.AreEqual("Boca", state.Track.Title);
            Assert.AreEqual("Arkadiy Lazebnik", state.Track.Artist);
            Assert.AreEqual("https://img4.kuwo.cn/b.webp", state.Track.AlbumPicUrl);
            Assert.AreEqual(67d, state.Track.DurationSeconds, 0.001);
            Assert.AreEqual(true, state.IsPlaying);
            Assert.IsFalse(state.Preferences.HotkeyOpenMedium);
            Assert.AreEqual(1, state.Preferences.SongMode);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [TestMethod]
    public void BodianMusicMediaProviderWebpFallbackAndSafeLifecycle()
    {
        Assert.AreEqual(
            "https://img4.kuwo.cn/star/albumcover/500/12/28/3566390289.jpg",
            BodianMusicMediaProvider.TryBuildJpgFallbackUrl("https://img4.kuwo.cn/star/albumcover/800/12/28/3566390289.webp"));
        Assert.AreEqual(
            "https://img4.kuwo.cn/star/albumcover/500/12/28/3566390289.jpg",
            BodianMusicMediaProvider.TryBuildJpgFallbackUrl("https://img4.kuwo.cn/star/albumcover/240/12/28/3566390289.webp"));
        Assert.AreEqual(
            "https://img4.kuwo.cn/cover.jpg?ver=2",
            BodianMusicMediaProvider.TryBuildJpgFallbackUrl("https://img4.kuwo.cn/cover.WEBP?ver=2"));
        Assert.IsNull(BodianMusicMediaProvider.TryBuildJpgFallbackUrl("https://img4.kuwo.cn/cover.jpg"));
        Assert.IsNull(BodianMusicMediaProvider.TryBuildJpgFallbackUrl("   "));

        var provider = new BodianMusicMediaProvider(
            new LyricsService([]),
            new OnlineArtworkService(),
            audioVolumes: null,
            new BodianLocalStateReader("NUL", "NUL", "NUL"),
            Dispatcher.CurrentDispatcher);

        Assert.IsTrue(provider.CanHandle("bodian_pc.exe"));
        Assert.IsTrue(provider.CanHandle("bodian"));
        Assert.IsFalse(provider.CanHandle("KuGou.exe"));
        Assert.IsFalse(provider.TrySeekAsync(MediaSnapshot.Disconnected, 30).GetAwaiter().GetResult());

        // Yielding to a future native SMTC session and double-disposing must never throw.
        provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "bodian_pc.exe" });
        provider.Dispose();
        provider.Dispose();
    }

    [TestMethod]
    public void BodianReadsCommittedWalRowsAcrossCheckpointWithoutChangingDatabaseOrWal()
    {
        using var f = new LiveHistoryFixture();
        f.Sql("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
        f.Add(1);
        f.Sql("PRAGMA wal_checkpoint(TRUNCATE);");
        f.Add(2); // Committed to WAL, not to the main file.
        var main = ReadSharedBytes(f.DbPath);
        var wal = ReadSharedBytes(f.DbPath + "-wal");
        Assert.IsTrue(wal.Length > 32);

        // Deterministic negative control for the previous separate-copy algorithm: save main,
        // let the writer checkpoint, then save WAL. The copied database is valid, but stale.
        var split = Path.Combine(f.DirectoryPath, "split.db");
        File.WriteAllBytes(split, main);
        Assert.AreEqual(2L, f.Read(0)?.SongId);
        CollectionAssert.AreEqual(main, ReadSharedBytes(f.DbPath));
        CollectionAssert.AreEqual(wal, ReadSharedBytes(f.DbPath + "-wal"));

        f.Sql("PRAGMA wal_checkpoint(TRUNCATE);");
        var clearedWal = ReadSharedBytes(f.DbPath + "-wal");
        Assert.AreEqual(0, clearedWal.Length);
        File.WriteAllBytes(split + "-wal", clearedWal);
        Assert.AreEqual(1L, f.Read(0, reader: f.NewReader(split))?.SongId);
        Assert.AreEqual(2L, f.Read(6)?.SongId);

        f.Sql("BEGIN IMMEDIATE;");
        f.Add(3);
        Assert.AreEqual(2L, f.Read(12)?.SongId, "Uncommitted row must stay invisible.");
        f.Sql("ROLLBACK;");
        Assert.AreEqual(2L, f.Read(18)?.SongId);
        f.Add(4);
        Assert.AreEqual(4L, f.Read(24)?.SongId, "A committed row must become visible.");
    }

    [TestMethod]
    public void BodianBusyReadKeepsLastGoodAndRetriesEvenWhenTheFilesDoNotChange()
    {
        using var f = new LiveHistoryFixture(); // DELETE journal, so BEGIN EXCLUSIVE really denies readers.
        f.Add(1);
        f.CloseWriter();
        Assert.AreEqual(1L, f.Read(0)?.SongId);
        f.OpenWriter();
        f.Add(2);
        f.CloseWriter();
        File.SetLastWriteTimeUtc(f.DbPath, new DateTime(2025, 1, 2, 1, 2, 3, DateTimeKind.Utc));

        f.OpenWriter();
        f.Sql("BEGIN EXCLUSIVE;");
        var before = f.MainStamp();
        Assert.AreEqual(1L, f.Read(2)?.SongId, "Never accept even readable raw bytes behind the player's SQLite lock.");
        f.Sql("ROLLBACK;");
        Assert.AreEqual(before, f.MainStamp(), "Unlocking without a write must not change the test stamp.");
        Assert.AreEqual(1L, f.Read(2.25)?.SongId, "Repeated polls must not spin on contention.");
        Assert.AreEqual(2L, f.Read(3.25)?.SongId, "A failed read must not consume the changed-file notification.");
    }

    [TestMethod]
    public void BodianRevalidatesAliasedStampsAndClearsSuccessfulEmptyOrDeletedDatabase()
    {
        using var f = new LiveHistoryFixture();
        f.Add(1);
        f.CloseWriter();
        var fixedTime = new DateTime(2025, 1, 3, 1, 2, 3, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(f.DbPath, fixedTime);
        var original = f.MainStamp();
        Assert.AreEqual(1L, f.Read(0)?.SongId);

        f.OpenWriter();
        f.Sql("""UPDATE hist_song SET id=2, json='{"name":"Song2"}';""");
        f.CloseWriter();
        File.SetLastWriteTimeUtc(f.DbPath, fixedTime);
        Assert.AreEqual(original, f.MainStamp(), "Different committed contents must really have identical size + mtime.");
        Assert.AreEqual(2L, f.Read(6)?.SongId);

        f.OpenWriter();
        f.Sql("DELETE FROM hist_song;");
        f.CloseWriter();
        Assert.IsNull(f.Read(12), "SQLITE_DONE without a row is a valid empty history.");
        f.OpenWriter();
        f.Add(3);
        f.CloseWriter();
        Assert.AreEqual(3L, f.Read(18)?.SongId);
        File.Delete(f.DbPath);
        Assert.IsNull(f.Read(20));
        Assert.IsFalse(File.Exists(f.DbPath), "A read must never create a missing player database.");
    }

    [TestMethod]
    public void BodianDropsExpiredFallbackAndDoesNotTreatAnOldOrUndatedSongAsNewSessionPlayback()
    {
        using var f = new LiveHistoryFixture();
        f.Add(1);
        Assert.AreEqual(1L, f.Read(0)?.SongId);
        f.Sql("BEGIN EXCLUSIVE;");
        Assert.AreEqual(1L, f.Read(6)?.SongId);
        Assert.IsNull(f.Read(16), "A long outage must not leave a last-known song visible forever.");
        f.Sql("ROLLBACK;");
        Assert.AreEqual(1L, f.Read(17)?.SongId);

        // Simulate the same PID reused only two seconds after the previous song was written.
        var nextProcessStart = f.Start.AddSeconds(2);
        Assert.IsNull(f.Read(60, session: nextProcessStart), "The OS can reuse the PID; audio alone doesn't identify a historical song.");
        f.Sql("""UPDATE hist_song SET time='not a date';""");
        Assert.IsNull(f.Read(66, session: nextProcessStart), "A missing timestamp is not 'now'.");
    }

    [TestMethod]
    public void BodianDatabaseOverrideIsNotASecondLogEventAndCanExpire()
    {
        using var f = new LiveHistoryFixture();
        f.Log(1, 0);
        f.Add(2, 2);
        Assert.AreEqual(2L, f.Read(3)?.SongId, "Fresh DB B should supersede log A.");
        Assert.AreEqual(2L, f.Read(4)?.SongId);

        f.Sql("BEGIN EXCLUSIVE;");
        Assert.AreEqual(2L, f.Read(9)?.SongId, "Brief outage may retain B.");
        f.Log(1, 0); // A rotated log can replay previously seen lines.
        Assert.IsNull(f.Read(19), "Neither an expired database B nor its superseded log A is current.");
        f.Sql("ROLLBACK;");
        Assert.AreEqual(2L, f.Read(20)?.SongId);
        f.Sql("DELETE FROM hist_song;");
        Assert.IsNull(f.Read(26), "A confirmed empty history must also clear B in mixed-source playback.");
        f.Log(3, 27);
        Assert.AreEqual(3L, f.Read(27)?.SongId, "The next genuine log C must win.");
    }

    [TestMethod]
    public void BodianDatabaseOnlySongChangeStartsANewPlaybackClock()
    {
        using var f = new LiveHistoryFixture();
        f.Add(1);
        Assert.AreEqual(0, f.State(0).PositionSeconds, .001);
        Assert.AreEqual(59, f.State(59).PositionSeconds, .001);

        f.Add(2, 60);
        var playingB = f.State(65);
        Assert.AreEqual(2L, playingB.Track?.SongId);
        Assert.AreEqual(5, playingB.PositionSeconds, .001, "The new song must not inherit A's minute.");
        Assert.AreEqual(11, f.State(71).PositionSeconds, .001, "Rechecking the same DB row must not restart B.");
        f.Sql("BEGIN EXCLUSIVE;");
        Assert.AreEqual(17, f.State(77).PositionSeconds, .001, "Last-good fallback must not reset the clock either.");
        f.Sql("ROLLBACK;");
    }

    [TestMethod]
    public void BodianClockFreezesAndResumesOnDatabaseOnlyAudioEdges()
    {
        using var f = new LiveHistoryFixture();
        f.Add(1);
        Assert.AreEqual(0, f.State(0).PositionSeconds, .001);
        Assert.AreEqual(50, f.State(50).PositionSeconds, .001);
        Assert.AreEqual(51, f.State(51, audio: false).PositionSeconds, .001);
        Assert.AreEqual(51, f.State(80, audio: false).PositionSeconds, .001);
        Assert.AreEqual(51, f.State(81).PositionSeconds, .001);
        Assert.AreEqual(56, f.State(86).PositionSeconds, .001, "The 30s pause must not be counted.");
    }

    [TestMethod]
    public void BodianOldMpvPauseDoesNotSilenceANewDatabaseTrack()
    {
        using var f = new LiveHistoryFixture();
        f.Log(1, 0);
        f.Playing(false, 1);
        f.Add(2, 10);
        var b = f.State(11);
        Assert.AreEqual(2L, b.Track?.SongId);
        Assert.AreEqual(true, b.IsPlaying);
        Assert.AreEqual(1, b.PositionSeconds, .001);
        f.Log(2, 11.5); // A genuine log for the same song may arrive after the DB fallback.
        Assert.AreEqual(1.5, f.State(11.5).PositionSeconds, .001);
        f.Playing(false, 12);
        var paused = f.State(15);
        Assert.AreEqual(false, paused.IsPlaying, "A pause timestamp belonging to B still wins over the audio estimate.");
        Assert.AreEqual(2, paused.PositionSeconds, .001);
        f.Playing(true, 18);
        Assert.AreEqual(4, f.State(20).PositionSeconds, .001);
    }

    private static byte[] ReadSharedBytes(string path)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        source.CopyTo(copy);
        return copy.ToArray();
    }

    // The only read/write SQLite connection in these tests belongs to this synthetic player.
    // Every production read goes through BodianLocalStateReader.Read against this private temp directory.
    private sealed class LiveHistoryFixture : IDisposable
    {
        internal readonly string DirectoryPath = CreateTempDir();
        internal readonly DateTimeOffset Start = new DateTimeOffset(new DateTime(2026, 3, 4, 12, 0, 0, DateTimeKind.Local)).ToUniversalTime();
        internal string DbPath => Path.Combine(DirectoryPath, "songDB.db");
        private readonly BodianLocalStateReader _reader;
        private nint _writer;
        internal LiveHistoryFixture()
        {
            _reader = NewReader(DbPath);
            OpenWriter();
            Sql("CREATE TABLE hist_song(ord INTEGER PRIMARY KEY, id INTEGER, json TEXT, time TEXT);");
        }
        internal BodianLocalStateReader NewReader(string db) =>
            new(Path.Combine(DirectoryPath, "missing.log"), db, Path.Combine(DirectoryPath, "missing.json"));
        internal BodianTrackInfo? Read(double seconds, BodianLocalStateReader? reader = null, DateTimeOffset? session = null) =>
            (reader ?? _reader).Read(4242, session ?? Start, hasActiveAudio: true, nowUtc: Start.AddSeconds(seconds)).Track;
        internal BodianLocalState State(double seconds, bool audio = true) =>
            _reader.Read(4242, Start, hasActiveAudio: audio, nowUtc: Start.AddSeconds(seconds));
        internal (long Length, DateTime Modified) MainStamp() => (new FileInfo(DbPath).Length, File.GetLastWriteTimeUtc(DbPath));
        internal void OpenWriter() =>
            Assert.AreEqual(0, sqlite3_open_v2(Encoding.UTF8.GetBytes(DbPath + "\0"), out _writer, 2 | 4, 0));
        internal void Sql(string sql) => ExecSql(_writer, sql);
        internal void Add(int id, double offset = 0)
        {
            var time = Start.AddSeconds(offset).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            Sql($$"""INSERT INTO hist_song VALUES ({{id}},{{id}},'{"name":"Song{{id}}"}','{{time}}');""");
        }
        internal void Log(int id, double offset)
        {
            var time = Start.AddSeconds(offset).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            File.AppendAllText(Path.Combine(DirectoryPath, "missing.log"),
                $"{time} [I] 歌曲的完整参数信息:{{id: {id}, name: Log{id}, albumId: 1, album: Album, artist: A, artistId: 1, duration: 100, releaseDate: 2020-01-01}}\n");
        }
        internal void Playing(bool value, double offset)
        {
            var time = Start.AddSeconds(offset).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            File.AppendAllText(Path.Combine(DirectoryPath, "missing.log"),
                $"{time} [I] mpv playing event={(value ? "true" : "false")}\n");
        }
        internal void CloseWriter()
        {
            if (_writer == 0) return;
            Assert.AreEqual(0, sqlite3_close_v2(_writer));
            _writer = 0;
        }
        public void Dispose()
        {
            CloseWriter();
            Directory.Delete(DirectoryPath, recursive: true); // Also catches leaked test/production handles on Windows.
        }
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "melos-bodian-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }

    private static void CreateTestSongDb(string dbPath, params (long Ord, long Id, string Json, string Time)[] rows)
    {
        var pathBytes = Encoding.UTF8.GetBytes(dbPath + "\0");
        Assert.AreEqual(0, sqlite3_open_v2(pathBytes, out var db, 0x00000002 | 0x00000004, 0));
        try
        {
            ExecSql(db, "CREATE TABLE hist_song (ord INTEGER PRIMARY KEY, id INTEGER, path TEXT, json TEXT, time TEXT);");
            foreach (var row in rows)
            {
                var escapedJson = row.Json.Replace("'", "''");
                var escapedTime = row.Time.Replace("'", "''");
                ExecSql(db, $"INSERT INTO hist_song (ord, id, path, json, time) VALUES ({row.Ord}, {row.Id}, '', '{escapedJson}', '{escapedTime}');");
            }
        }
        finally
        {
            sqlite3_close_v2(db);
        }
    }

    private static void ExecSql(nint db, string sql)
    {
        var bytes = Encoding.UTF8.GetBytes(sql + "\0");
        Assert.AreEqual(0, sqlite3_exec(db, bytes, 0, 0, out _));
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filenameUtf8, out nint ppDb, int flags, nint zVfs);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(nint db);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(nint db, byte[] sqlUtf8, nint callback, nint arg, out nint errMsg);
}
