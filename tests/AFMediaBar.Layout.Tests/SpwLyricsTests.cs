using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class SpwLyricsTests
{
    private const string Salt = "com.moriafly.SaltPlayer";
    private const string Sample = "[00:01.000]<00:01.000>甲<00:01.500>乙[00:03.000]\n[00:01.000]Alpha\n[00:05.000]第二行";
    private const string Token = "synthetic-test-grant";
    private static readonly LyricsRequest Request = new("Track", "Artist", "Album", 120, null, SourceAppId: Salt);
    private static readonly MediaSnapshot Song = MediaSnapshot.Disconnected with
    {
        IsConnected = true, IsPlaying = true, SourceId = Salt, Title = "Track", Artist = "Artist",
        LyricsAlbum = "Album", Duration = 120, Position = 4, TimelineUpdatedAt = DateTimeOffset.UnixEpoch
    };

    private static string Snapshot(long revision = 1, long trackRevision = 1, string session = "session",
        string title = "Track", string artist = "Artist", string album = "Album", int duration = 120000,
        string key = "one", string spl = Sample, string? ttml = null, string status = "ready", bool active = true,
        string format = "lrc", int offset = 235) => JsonSerializer.Serialize(new
    {
        protocolVersion = 1, sessionId = session, revision, trackRevision, active,
        identity = new { sessionId = session, trackRevision, trackKey = key },
        track = new { title, artist, artists = new[] { artist }, album, durationMs = duration },
        playback = new { state = "playing", playing = true, positionMs = 2000, playbackRate = 1.5, sampledAtMs = 100000L },
        lyrics = new { available = status == "ready", status, updating = true, format, ttml, spl,
            offsetMs = offset, trackOffsetMs = 230, sourceOffsetMs = 5 }
    });

    private static string Playback(int pb, long revision = 1, long trackRevision = 1, string session = "session",
        string key = "one", string state = "paused", long position = 4000) => JsonSerializer.Serialize(new
    {
        protocolVersion = 1, sessionId = session, revision, trackRevision, trackKey = key, playbackRevision = pb,
        state, playing = state == "playing", positionMs = position, sampledAtMs = 100000L, playbackRate = 2.0, durationMs = 120000
    });

    [TestMethod]
    public void SplUsesMillisecondsOnceAndPlaybackOnlyChangesTheLyricClock()
    {
        var protocol = new SpwLyricsProtocol(Request);
        Assert.IsTrue(protocol.Apply("snapshot", Snapshot(), "session:1:7"));
        Assert.IsNotNull(protocol.Current);
        var result = protocol.Current.Lyrics;
        var first = result.Document.Lines[0];
        Assert.AreEqual("甲乙", first.Text);
        Assert.AreEqual("Alpha", first.Translation);
        Assert.AreEqual(1.235, first.Start, 0.0001);
        Assert.AreEqual(2, first.Words.Count);
        Assert.AreEqual(3.235, first.Words[1].End, 0.0001);
        Assert.AreEqual(1.135, LyricTimingPolicy.WithDisplayOffset(result, 1).Document.Lines[0].Start, 0.0001);
        var later = DateTimeOffset.FromUnixTimeMilliseconds(102000);
        var presented = Song with { Lyrics = result, SpwClock = protocol.Current.Clock };
        Assert.AreEqual(5, TaskbarExperiencePolicy.GetLyricPosition(presented, later), 0.0001);
        Assert.AreEqual(4, presented.Position);
        Assert.IsFalse(presented.CanSeek);
        Assert.IsFalse(protocol.Apply("playback", Playback(6), null));
        Assert.IsTrue(protocol.Apply("playback", Playback(8), null));
        Assert.AreSame(result, protocol.Current!.Lyrics);
        Assert.AreEqual(4, protocol.Current.Clock!.Value.At(later));
        Assert.IsTrue(protocol.Apply("playback", Playback(9, state: "playing", position: 115000), null));
        Assert.AreEqual(119, protocol.Current!.Clock!.Value.At(later));
        Assert.AreEqual(120, protocol.Current.Clock!.Value.At(later.AddMinutes(1)));
        Assert.IsTrue(protocol.Apply("playback", Playback(10, state: "stopped"), null));
        Assert.IsNull(protocol.Current);
    }

    [TestMethod]
    public void TrackSwitchesRestartsAndConnectionBaselinesRejectOldEvents()
    {
        var p = new SpwLyricsProtocol(Request);
        p.Apply("snapshot", Snapshot(), "session:1:1");
        Assert.IsNotNull(p.Current);
        p.Apply("snapshot", Snapshot(2, 2, title: "Other"), null);
        Assert.IsNull(p.Current);
        Assert.IsFalse(p.Apply("snapshot", Snapshot(), null));
        Assert.IsNull(p.Current);
        p.Apply("snapshot", Snapshot(3, 3, offset: -345), "session:3:6");
        Assert.AreEqual(0.655, p.Current!.Lyrics.Document.Lines[0].Start, 0.0001);
        Assert.IsFalse(p.Apply("playback", Playback(7, revision: 3), null));
        Assert.IsFalse(p.Apply("playback", Playback(7, revision: 3, trackRevision: 3, key: "other"), null));
        Assert.IsFalse(p.Apply("playback", Playback(7, revision: 2, trackRevision: 3), null));
        Assert.IsFalse(p.Apply("playback", Playback(7, revision: 3, trackRevision: 3, session: "older"), null));
        Assert.IsTrue(p.Apply("playback", Playback(8, revision: 3, trackRevision: 3), null));
        Assert.IsFalse(p.Apply("playback", Playback(7, revision: 3, trackRevision: 3), null));
        p.Apply("snapshot", Snapshot(1, 1, "new"), "new:1:0");
        Assert.IsTrue(p.Apply("playback", Playback(1, session: "new"), null));
        p.Apply("snapshot", Snapshot(2, 2, "new", active: false), null);
        Assert.IsNull(p.Current);
    }

    [TestMethod]
    public void NoBodyOrUnverifiedRecordingImmediatelyRemovesPreviousLyrics()
    {
        foreach (var sample in new[]
        {
            Snapshot(2, artist: "Cover artist"), Snapshot(2, title: "Track (live)"), Snapshot(2, album: "Live"),
            Snapshot(2, duration: 88000), Snapshot(2, spl: ""), Snapshot(2, key: ""), Snapshot(2, active: false),
            Snapshot(2, status: "loading"), Snapshot(2, status: "instrumental"), Snapshot(2, status: "following_host"),
            Snapshot(2, status: "unavailable"), Snapshot(2, status: "empty"), Snapshot(2, spl: "broken")
        })
        {
            var protocol = new SpwLyricsProtocol(Request);
            protocol.Apply("snapshot", Snapshot(), null);
            Assert.IsNotNull(protocol.Current);
            protocol.Apply("snapshot", sample, null);
            Assert.IsNull(protocol.Current, sample);
        }
    }

    [TestMethod]
    public void TtmlWinsOverSplAndPlainTextDoesNotClaimWordTiming()
    {
        const string xml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><div><p begin="00:00:02.000" end="00:00:05.000">Timed</p></div></body></tt>""";
        var p = new SpwLyricsProtocol(Request);
        p.Apply("snapshot", Snapshot(ttml: xml, format: "ttml"), null);
        Assert.AreEqual("Timed", p.Current!.Lyrics.Document.Lines[0].Text);
        p.Apply("snapshot", Snapshot(2, ttml: "<tt>bad", format: "ttml"), null);
        Assert.AreEqual("甲乙", p.Current!.Lyrics.Document.Lines[0].Text);
        p.Apply("snapshot", Snapshot(3, spl: "Sample\nText", format: "plain"), null);
        Assert.AreEqual(LyricsSyncType.Unsynced, p.Current!.Lyrics.Document.SyncType);
    }

    [TestMethod]
    public void TokenStaysProtectedAndCannotAuthorizeADifferentPortOrASettingsBackup()
    {
        foreach (int port in new[] { -1, 80, 1023, 65536 }) Assert.IsFalse(SpwLyricsSettings.Connect(port, Token).Enabled);
        Assert.IsFalse(SpwLyricsSettings.Connect(47831, "bad\r\nheader").Enabled);
        Assert.IsFalse(new SpwLyricsSettings(true, 47831, Token).Normalize().Enabled);
        var grant = SpwLyricsSettings.Connect(47831, Token);
        var settings = new AppSettings { SpwLyrics = grant };
        var json = JsonSerializer.Serialize(settings.Clone());
        Assert.IsFalse(json.Contains(Token));
        Assert.IsFalse(grant.ToString().Contains(Token));
        Assert.AreEqual(Token, JsonSerializer.Deserialize<AppSettings>(json)!.SpwLyrics.ReadToken());
        Assert.IsNull((grant with { Port = 47832 }).ReadToken());
        Assert.IsNull(SettingsResetPolicy.WithPersonalDataFrom(settings, new AppSettings()).SpwLyrics.TokenCipher);
        Assert.IsNull(SettingsResetPolicy.FromBackup(settings).SpwLyrics.TokenCipher);
    }

    private const string Headers = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream; charset=utf-8\r\nConnection: close\r\n\r\n";
    private static void Send(TcpClient client, string text) =>
        client.GetStream().Write(Encoding.UTF8.GetBytes(text));

    private static void AssertClosed(TcpClient client)
    {
        try { Assert.AreEqual(-1, client.GetStream().ReadByte()); }
        catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
        {
            // Windows sends RST instead of FIN if cancellation beat the last queued read.
        }
    }

    private static TcpClient Accept(TcpListener listener)
    {
        var client = listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
        client.ReceiveTimeout = 3000;
        using var reader = new StreamReader(client.GetStream(), Encoding.ASCII, leaveOpen: true);
        var lines = new List<string>();
        while (reader.ReadLine() is { Length: > 0 } line) lines.Add(line);
        Assert.AreEqual("GET /v1/events HTTP/1.1", lines[0]);
        CollectionAssert.Contains(lines, $"Host: {listener.LocalEndpoint}");
        CollectionAssert.Contains(lines, "Authorization: Bearer " + Token);
        Assert.AreEqual(1, lines.Count(line => line.Contains(Token, StringComparison.Ordinal)));
        Assert.IsFalse(lines.Any(line => line.Contains("Cookie") || line.Contains("Artist") || line.Contains("Track")));
        return client;
    }

    private static void Pump(Func<bool> done)
    {
        if (done()) return;
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        check.Tick += (_, _) => frame.Continue = !done() && elapsed.Elapsed < TimeSpan.FromSeconds(6);
        check.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { check.Stop(); }
        Assert.IsTrue(done(), "The loopback subscription did not reach its expected state.");
    }

    private static void WithServer(Action<TcpListener, AppSettings> check)
    {
        var previous = SettingsManager.Current;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            SettingsManager.Current = new AppSettings();
            var settings = SettingsManager.Current;
            settings.SpwLyrics = SpwLyricsSettings.Connect(((IPEndPoint)listener.LocalEndpoint).Port, Token);
            check(listener, settings);
        }
        finally { SettingsManager.Current = previous; }
    }

    [STATestMethod]
    public void RealLoopbackHandlesChunkedEventsPlaybackDisconnectedFallbackAndANewBaseline() => WithServer((listener, settings) =>
    {
        int changes = 0;
        using var source = new SpwLyricsSubscription(Dispatcher.CurrentDispatcher, _ => changes++);
        var fallback = new LyricsResult("fallback", LyricsTextParser.Parse("[00:01.00]Local backup"));
        var provider = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.QQMusic, _ => Task.FromResult<LyricsResult?>(fallback));
        settings.LyricsSource = new([provider.SourceName]);
        var builder = new MediaSnapshotBuilder(new LyricsService(provider)) { SpwLyrics = source };
        LyricsResult? Read() => builder.GetLyrics("session", Salt, "Track", "Artist", "Album", 4, 120, false);
        try
        {
            Assert.IsNull(Read());
            Assert.AreEqual(0, provider.Calls);
            source.Observe(Song);
            using (var first = Accept(listener))
            {
                Send(first, Headers + "retry: 3000\r\n\r\n: heartbeat\r\nid: session:1:8\r\nevent: snapshot\r\ndata: {\r\n");
                Send(first, "data: " + Snapshot()[1..] + "\r\n\r\n");
                Pump(() => source.Status == SpwStatusKind.Active);
                var one = source.Observe(Song);
                Assert.AreEqual("SPW Lyrics", one.Lyrics?.Source);
                Assert.IsNull(Read());
                Assert.AreEqual(0, provider.Calls);
                Send(first, "event: playback\ndata: " + Playback(9) + "\n\n");
                Pump(() => changes == 2);
                var paused = source.Observe(Song);
                Assert.AreSame(one.Lyrics, paused.Lyrics);
                Assert.AreEqual(0, paused.SpwClock!.Value.Rate);
                Assert.AreEqual(Song.IsPlaying, paused.IsPlaying);
            }
            Pump(() => source.Status == SpwStatusKind.Unavailable);
            Assert.IsNull(source.Observe(Song).Lyrics);
            Assert.AreSame(fallback, Read());
            Assert.AreEqual(1, provider.Calls);
            using var second = Accept(listener);
            Send(second, Headers + "event: snapshot\ndata: " + Snapshot(offset: 0) + "\n\n" +
                "event: playback\ndata: " + Playback(1, position: 8000) + "\n\n");
            Pump(() => changes == 5);
            var restored = source.Observe(Song with { Lyrics = fallback });
            Assert.AreEqual("SPW Lyrics", restored.Lyrics?.Source);
            Assert.AreEqual(8, restored.SpwClock!.Value.Position);
            Send(second, "event: snapshot\ndata: " + Snapshot(2, 2, title: "Other") + "\n\n");
            Pump(() => source.Status == SpwStatusKind.NoMatch);
            Assert.AreSame(fallback, source.Observe(Song with { Lyrics = fallback }).Lyrics);
            settings.SpwLyrics = SpwLyricsSettings.Default;
            Assert.IsNull(source.Observe(Song).SpwClock);
            AssertClosed(second);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    });

    [STATestMethod]
    public void SameRoundedDurationNeverHoldsTheFallbackBehindANonexistentSubscription() => WithServer((listener, settings) =>
    {
        using var source = new SpwLyricsSubscription(Dispatcher.CurrentDispatcher, _ => { });
        var backup = new LyricsResult("fallback", LyricsTextParser.Parse("[00:01.00]Local backup"));
        var provider = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.QQMusic, _ => Task.FromResult<LyricsResult?>(backup));
        settings.LyricsSource = new([provider.SourceName]);
        var builder = new MediaSnapshotBuilder(new LyricsService(provider)) { SpwLyrics = source };
        try
        {
            // The builder keeps the first duration until its rounded key changes.
            // A later SMTC sample can differ by over half a second inside that key.
            Assert.IsNull(builder.GetLyrics("session", Salt, "Track", "Artist", "Album", 4, 119.6, false));
            source.Observe(Song with { Duration = 120.35 });
            using var client = Accept(listener);
            Send(client, Headers + "event: snapshot\ndata: " + Snapshot(status: "empty") + "\n\n");
            Pump(() => source.Status == SpwStatusKind.NoMatch);
            Assert.AreSame(backup, builder.GetLyrics("session", Salt, "Track", "Artist", "Album", 4, 120.35, false));
            Assert.AreEqual(1, provider.Calls);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    });

    [STATestMethod]
    public void AReadyUpgradeCancelsOnlyItsOwnUnfinishedAutomaticFallback() => WithServer((listener, settings) =>
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new SongLyricsChoiceTests.Provider(LyricsSourceCatalog.QQMusic, async token =>
        {
            using var registration = token.Register(() => cancelled.TrySetResult());
            await Task.Delay(Timeout.Infinite, token);
            return null;
        });
        settings.LyricsSource = new([provider.SourceName]);
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        using var source = new SpwLyricsSubscription(Dispatcher.CurrentDispatcher, fallback =>
        {
            if (!fallback) builder.StopSupersededSaltLookup();
        });
        builder.SpwLyrics = source;
        try
        {
            source.Observe(Song);
            using var client = Accept(listener);
            Send(client, Headers + "event: snapshot\ndata: " + Snapshot(status: "loading") + "\n\n");
            Pump(() => source.Status == SpwStatusKind.NoMatch);
            Assert.IsNull(builder.GetLyrics("session", Salt, "Track", "Artist", "Album", 4, 120, false));
            Assert.AreEqual(1, provider.Calls);
            Send(client, "event: snapshot\ndata: " + Snapshot(2) + "\n\n");
            Pump(() => cancelled.Task.IsCompleted);
            Assert.IsFalse(source.ReplacesLookup(Request with { Title = "Another" }));
            Assert.IsFalse(source.ReplacesLookup(Request with { SourceAppId = "QQMusic.exe" }));
            Assert.AreEqual("SPW Lyrics", source.Observe(Song).Lyrics?.Source);
            Assert.AreEqual(0, builder.CachedLyricsCount);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    });

    [STATestMethod]
    public void OptInCurrentPlayerAndTeardownOwnTheSocketAndQueuedFrames() => WithServer((listener, settings) =>
    {
        int updates = 0;
        using var source = new SpwLyricsSubscription(Dispatcher.CurrentDispatcher, _ => updates++);
        var grant = settings.SpwLyrics;
        settings.SpwLyrics = SpwLyricsSettings.Default;
        source.Observe(Song);
        settings.SpwLyrics = grant;
        foreach (var player in new[] { "QQMusic.exe", "browser.exe", "https://host/SaltPlayer", "notSaltPlayer.exe" })
            source.Observe(Song with { SourceId = player });
        source.Observe(MediaSnapshot.Disconnected);
        settings.SmtcSourceFilter = new(true, ["QQMusic.exe"], false, false);
        source.Observe(Song);
        Assert.IsFalse(listener.Pending());
        settings.SmtcSourceFilter = new(false, [], false, false);
        foreach (var action in new[] { "switch", "revoke", "suspend", "dispose" })
        {
            source.Observe(Song);
            using var client = Accept(listener);
            Send(client, Headers + "event: snapshot\ndata: " + Snapshot() + "\n\n");
            if (action == "switch") source.Observe(Song with { SourceId = "QQMusic.exe" });
            else if (action == "revoke")
            {
                settings.SmtcSourceFilter = new(true, ["QQMusic.exe"], false, false);
                source.Observe(Song);
                settings.SmtcSourceFilter = new(false, [], false, false);
            }
            else if (action == "suspend") source.Suspend();
            else source.Dispose();
            AssertClosed(client);
            Assert.AreEqual(SpwStatusKind.Waiting, source.Status);
        }
        source.Observe(Song);
        Assert.IsFalse(listener.Pending());
        Assert.AreEqual(0, updates);
    });

    [STATestMethod]
    [DataRow("silent")]
    [DataRow("oversized")]
    [DataRow("malformed")]
    [DataRow("wrong-content-type")]
    public void InvalidLocalEndpointsReleaseAutomaticLookupAndClearOldClocks(string failure) => WithServer((listener, _) =>
    {
        using var source = new SpwLyricsSubscription(Dispatcher.CurrentDispatcher, _ => { });
        source.Observe(Song);
        using var client = Accept(listener);
        if (failure == "wrong-content-type")
            Send(client, "HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 0\r\n\r\n");
        else if (failure == "silent")
            Send(client, Headers + ": heartbeat\n\n");
        else
        {
            Send(client, Headers + "event: snapshot\ndata: " + Snapshot() + "\n\n");
            Pump(() => source.Status == SpwStatusKind.Active);
            if (failure == "malformed") Send(client, "event: playback\ndata: {bad}\n\n");
            else
            {
                client.SendTimeout = 3000;
                // A single unterminated line must be rejected before it reaches the parser.
                Send(client, "event: snapshot\ndata: " + new string('a', 4 * 1024 * 1024));
            }
        }
        Pump(() => source.Status == SpwStatusKind.Unavailable);
        Assert.IsFalse(source.WaitForLocal(Request));
        Assert.IsNull(source.Observe(Song).SpwClock);
        Assert.IsNull(source.Observe(Song).Lyrics);
    });

    [STATestMethod]
    [DataRow(302)]
    [DataRow(401)]
    [DataRow(403)]
    public void DeniedOrRedirectedGrantNeverReachesAnotherEndpoint(int code) => WithServer((listener, _) =>
    {
        using var destination = new TcpListener(IPAddress.Loopback, 0);
        destination.Start();
        using var source = new SpwLyricsSubscription(Dispatcher.CurrentDispatcher, _ => { });
        source.Observe(Song);
        using var client = Accept(listener);
        Send(client, $"HTTP/1.1 {code} Denied\r\nLocation: http://{destination.LocalEndpoint}/other\r\nContent-Length: 0\r\n\r\n");
        Pump(() => source.Status == SpwStatusKind.Denied);
        Assert.IsFalse(destination.Pending());
        Assert.IsFalse(source.WaitForLocal(Request));
        Assert.IsNull(source.Observe(Song).Lyrics);
    });
}
