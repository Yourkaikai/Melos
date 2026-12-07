using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class FoobarAdaptationTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-07T08:00:00Z");

    [TestMethod]
    public void FoobarCanonicalFamilyUnifiesDesktopAndStoreVariantsInAllowList()
    {
        var filter = new SmtcSourceFilterSettings(true, ["foobar2000"]).Normalize();

        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("foobar2000.exe", filter));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(@"C:\Program Files\foobar2000\foobar2000.exe", filter));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("Resolute.foobar2000modern_abc123!App", filter));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed("Spotify.exe", filter));
        Assert.AreEqual("foobar2000", MediaSourceNameFormatter.GetDisplayName("foobar2000.exe", "Unknown"));
        Assert.AreEqual("foobar2000", MediaSourceNameFormatter.GetDisplayName("Resolute.foobar2000modern_abc123!App", "Unknown"));
    }

    [TestMethod]
    public void RepeatButtonHidesOnlyForUnavailableBrowsersAndFoobar()
    {
        Assert.IsTrue(MediaRepeatAvailability.ShouldHideWhenUnavailable("foobar2000.exe"));
        Assert.IsTrue(MediaRepeatAvailability.ShouldHideWhenUnavailable("Resolute.foobar2000modern_abc!App"));
        Assert.IsTrue(MediaRepeatAvailability.ShouldHideWhenUnavailable("chrome.exe"));
        Assert.IsFalse(MediaRepeatAvailability.ShouldHideWhenUnavailable("Spotify.exe"));
        Assert.IsFalse(MediaRepeatAvailability.ShouldHideWhenUnavailable("QQMusic.exe"));
        Assert.IsFalse(MediaRepeatAvailability.ShouldHideWhenUnavailable("cloudmusic"));
        Assert.IsFalse(MediaRepeatAvailability.ShouldHideWhenUnavailable(string.Empty));
    }

    [TestMethod]
    public void TimelineLessDesktopPlayerClaimRequiresWasapiAudioAndNeverRelaxesBrowsersOrStaleTimelines()
    {
        // Stock foobar2000: Playing, no SMTC timeline (default, duration=0), non-browser, WASAPI Active -> trusted.
        Assert.IsTrue(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: default,
            durationSeconds: 0,
            isBrowser: false,
            hasActiveAudioSession: true,
            now: Now));

        // Same session without active WASAPI audio -> untrusted (no stale takeover).
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: default,
            durationSeconds: 0,
            isBrowser: false,
            hasActiveAudioSession: false,
            now: Now));

        // Browser claiming Playing with 0:00/0:00 NEVER qualifies even if the browser has active audio (e.g. muted/other tab).
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: default,
            durationSeconds: 0,
            isBrowser: true,
            hasActiveAudioSession: true,
            now: Now));

        // Desktop player that DOES report a timeline but stopped updating >15s ago -> still stale/untrusted.
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: Now.AddSeconds(-30),
            durationSeconds: 210,
            isBrowser: false,
            hasActiveAudioSession: true,
            now: Now));

        // Desktop player with fresh timeline remains trusted even without WASAPI lookup (e.g. WASAPI Exclusive/ASIO).
        Assert.IsTrue(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: Now.AddSeconds(-2),
            durationSeconds: 210,
            isBrowser: false,
            hasActiveAudioSession: false,
            now: Now));

        // Paused player is never trusted even if audio tail is active.
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: false,
            timelineLastUpdated: default,
            durationSeconds: 0,
            isBrowser: false,
            hasActiveAudioSession: true,
            now: Now));
    }

    [TestMethod]
    public void FoobarStatusBarClassMatcherRecognizesAtlAndStockStatusBarClasses()
    {
        Assert.IsTrue(FoobarClientTimeline.IsStatusBarClassName("ATL:msctls_statusbar32"));
        Assert.IsTrue(FoobarClientTimeline.IsStatusBarClassName("msctls_statusbar32"));
        Assert.IsFalse(FoobarClientTimeline.IsStatusBarClassName("ATL:ToolbarWindow32"));
        Assert.IsFalse(FoobarClientTimeline.IsStatusBarClassName(""));
    }

    [DataTestMethod]
    [DataRow("MP3 | 128 kbps | 44100 Hz | stereo | 0:04 / 1:05", 4, 65)]
    [DataRow("FLAC | 985 kbps | 96000 Hz | stereo | 01:23 / 04:12", 83, 252)]
    [DataRow("AAC | 256 kbps | 48000 Hz | stereo | 1:02:03 / 1:15:00", 3723, 4500)]
    [DataRow("OPUS | 160 kbps | 48000 Hz | stereo | 4:12 / 1:02:30", 252, 3750)]
    [DataRow("0:00 / 3:45", 0, 225)]
    [DataRow("MP3 | 128 kbps | 1:06 / 1:05", 65, 65)]
    public void FoobarStatusBarParserExtractsValidClocks(string statusText, int expectedPos, int expectedDur)
    {
        Assert.IsTrue(FoobarClientTimeline.TryParseStatusBarClock(statusText, out var pos, out var dur));
        Assert.AreEqual((double)expectedPos, pos);
        Assert.AreEqual((double)expectedDur, dur);
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("Stopped.")]
    [DataRow("MP3 | 128 kbps | 44100 Hz | stereo | 0:42")]
    [DataRow("MP3 | 128 kbps | 44100 Hz | stereo | -1:01 / 1:05")]
    [DataRow("MP3 | 128 kbps | 44100 Hz | stereo | 0:00 / 0:00")]
    [DataRow("MP3 | 128 kbps | 44100 Hz | stereo | 2:00 / 1:05")]
    [DataRow("MP3 | 128 kbps | 44100 Hz | stereo | 0:60 / 1:05")]
    public void FoobarStatusBarParserRejectsCountdownStreamAndInvalidClocks(string statusText)
    {
        Assert.IsFalse(FoobarClientTimeline.TryParseStatusBarClock(statusText, out _, out _));
    }

    [TestMethod]
    public void BeefwebParserReadsModernOptionsApiAndSanitizesMissingTagPlaceholders()
    {
        const string json = """
            {
              "player": {
                "playbackState": "playing",
                "options": [
                  {
                    "id": "playbackOrder",
                    "name": "Playback order",
                    "type": "enum",
                    "value": 1,
                    "enumNames": [
                      "Default",
                      "Repeat (playlist)",
                      "Repeat (track)",
                      "Random",
                      "Shuffle (tracks)",
                      "Shuffle (albums)",
                      "Shuffle (folders)"
                    ]
                  }
                ],
                "activeItem": {
                  "playlistId": "p1",
                  "playlistIndex": 0,
                  "index": 3,
                  "position": 42.75,
                  "duration": 245.5,
                  "columns": ["MelosQAFoobar", "?", "?"]
                }
              }
            }
            """;

        Assert.IsTrue(FoobarBeefwebProvider.TryParsePlayerResponseJson(json, out var state));
        Assert.IsTrue(state.IsPlaying);
        Assert.IsFalse(state.IsStopped);
        Assert.AreEqual("MelosQAFoobar", state.Title);
        Assert.AreEqual(string.Empty, state.Artist);
        Assert.AreEqual(string.Empty, state.Album);
        Assert.AreEqual("p1", state.PlaylistId);
        Assert.AreEqual(3, state.ItemIndex);
        Assert.AreEqual(42.75, state.PositionSeconds, 0.001);
        Assert.AreEqual(245.5, state.DurationSeconds, 0.001);
        Assert.IsTrue(state.HasPlaybackOrder);
        Assert.IsTrue(state.UsesOptionsApi);
        Assert.AreEqual(1, state.PlaybackOrderIndex);
        Assert.AreEqual(MediaRepeatMode.All, state.RepeatMode);
    }

    [TestMethod]
    public void BeefwebParserFallsBackToLegacyPlaybackModeAndHandlesStoppedAndMalformedJson()
    {
        const string legacyJson = """
            {
              "player": {
                "playbackState": "paused",
                "playbackMode": 4,
                "playbackModes": ["Default", "Repeat (playlist)", "Repeat (track)", "Random", "Shuffle (tracks)"],
                "activeItem": {
                  "playlistId": "p0",
                  "index": 0,
                  "position": 10.0,
                  "duration": 180.0,
                  "columns": ["晴天", "周杰伦", "叶惠美"]
                }
              }
            }
            """;

        Assert.IsTrue(FoobarBeefwebProvider.TryParsePlayerResponseJson(legacyJson, out var paused));
        Assert.IsFalse(paused.IsPlaying);
        Assert.IsFalse(paused.IsStopped);
        Assert.IsTrue(paused.HasPlaybackOrder);
        Assert.IsFalse(paused.UsesOptionsApi);
        Assert.AreEqual(MediaRepeatMode.Shuffle, paused.RepeatMode);
        Assert.AreEqual("晴天", paused.Title);
        Assert.AreEqual("周杰伦", paused.Artist);

        const string stoppedJson = """{"player":{"playbackState":"stopped","activeItem":{"index":-1,"position":-1,"duration":-1,"columns":[]}}}""";
        Assert.IsTrue(FoobarBeefwebProvider.TryParsePlayerResponseJson(stoppedJson, out var stopped));
        Assert.IsTrue(stopped.IsStopped);

        Assert.IsFalse(FoobarBeefwebProvider.TryParsePlayerResponseJson("not-json", out _));
        Assert.IsFalse(FoobarBeefwebProvider.TryParsePlayerResponseJson("{}", out _));
    }

    [TestMethod]
    public void BeefwebPlaybackOrderCyclesCleanlyAcrossAllFourStandardModes()
    {
        string[] names = ["Default", "Repeat (playlist)", "Repeat (track)", "Random", "Shuffle (tracks)", "Shuffle (albums)", "Shuffle (folders)"];
        FoobarBeefwebProvider.BeefwebPlayerState MakeState(int idx) => new(
            "Track", "Artist", "", "p1", 0, 10, 120, true, false, true, true, idx, names,
            FoobarBeefwebProvider.MapPlaybackOrderToRepeatMode(names, idx));

        Assert.IsTrue(FoobarBeefwebProvider.TryResolveNextPlaybackOrderIndex(MakeState(0), out var afterDefault));
        Assert.AreEqual(1, afterDefault); // Repeat (playlist)

        Assert.IsTrue(FoobarBeefwebProvider.TryResolveNextPlaybackOrderIndex(MakeState(1), out var afterAll));
        Assert.AreEqual(2, afterAll); // Repeat (track)

        Assert.IsTrue(FoobarBeefwebProvider.TryResolveNextPlaybackOrderIndex(MakeState(2), out var afterOne));
        Assert.AreEqual(4, afterOne); // Shuffle (tracks)

        Assert.IsTrue(FoobarBeefwebProvider.TryResolveNextPlaybackOrderIndex(MakeState(4), out var afterShuffle));
        Assert.AreEqual(0, afterShuffle); // Default
    }

    [STATestMethod]
    public async Task BeefwebProviderExecutesPollSeekTransportRepeatArtworkAndRespectsProcessGate()
    {
        var currentOrder = 0;
        var currentPos = 18.5;
        var currentState = "playing";
        var requests = new ConcurrentQueue<(string Method, string PathAndQuery, string Body)>();
        var pngBytes = CreateSamplePngBytes();

        using var handler = new StubHttpMessageHandler((method, pathAndQuery, body) =>
        {
            requests.Enqueue((method, pathAndQuery, body));
            if (method == "GET" && pathAndQuery.StartsWith("/api/player", StringComparison.Ordinal))
            {
                var payload = $$"""
                    {
                      "player": {
                        "playbackState": "{{currentState}}",
                        "options": [
                          {
                            "id": "playbackOrder",
                            "value": {{currentOrder}},
                            "enumNames": ["Default", "Repeat (playlist)", "Repeat (track)", "Random", "Shuffle (tracks)"]
                          }
                        ],
                        "activeItem": {
                          "playlistId": "p1",
                          "index": 2,
                          "position": {{currentPos.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
                          "duration": 240.0,
                          "columns": ["Test Track", "Test Artist", "Test Album"]
                        }
                      }
                    }
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
            }

            if (method == "GET" && pathAndQuery == "/api/artwork/p1/2")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(pngBytes)
                };
            }

            if (method == "POST" && pathAndQuery == "/api/player")
            {
                if (body.Contains("\"position\":", StringComparison.Ordinal))
                {
                    currentPos = 95.5;
                }
                else if (body.Contains("\"playbackOrder\"", StringComparison.Ordinal))
                {
                    currentOrder = 1;
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (method == "POST" && pathAndQuery.StartsWith("/api/player/", StringComparison.Ordinal))
            {
                if (pathAndQuery == "/api/player/pause") currentState = "paused";
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var processRunning = false;
        MediaSnapshot? latest = null;
        var provider = new FoobarBeefwebProvider(
            new LyricsService([]),
            new OnlineArtworkService(),
            Dispatcher.CurrentDispatcher,
            http,
            FoobarBeefwebProvider.DefaultBaseUrl,
            () => processRunning);
        provider.SnapshotChanged += (_, snap) => latest = snap;

        try
        {
            // When foobar2000 process is NOT running, zero HTTP requests may be issued.
            Assert.IsFalse(await provider.PollOnceForTestAsync());
            Assert.AreEqual(0, requests.Count);

            // Once process runs, poll populates full timeline, seekability, repeat mode, and artwork.
            processRunning = true;
            Assert.IsTrue(await provider.PollOnceForTestAsync());
            Assert.IsNotNull(latest);
            Assert.IsTrue(latest!.IsConnected);
            Assert.IsTrue(latest.IsPlaying);
            Assert.IsTrue(latest.CanSeek);
            Assert.IsTrue(latest.CanChangeRepeat);
            Assert.AreEqual(MediaRepeatMode.Off, latest.RepeatMode);
            Assert.AreEqual("Test Track", latest.Title);
            Assert.AreEqual("Test Artist", latest.Artist);
            Assert.AreEqual(18.5, latest.Position, 0.01);
            Assert.AreEqual(240.0, latest.Duration, 0.01);

            // Allow background artwork decode to complete and verify embedded artwork was loaded.
            for (var i = 0; i < 20 && latest.Artwork is null; i++)
            {
                await Task.Delay(25);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            }
            Assert.IsNotNull(latest.Artwork);

            // Absolute seek sends POST /api/player with {"position":95.5}.
            Assert.IsTrue(await provider.TrySeekAsync(latest, 95.5, () => true));
            Assert.IsFalse(await provider.TrySeekAsync(latest, -5, () => true));
            Assert.IsFalse(await provider.TrySeekAsync(latest, double.NaN, () => true));
            Assert.IsFalse(await provider.TrySeekAsync(latest, 50, () => false));

            // Bidirectional repeat toggle sends options payload and immediately updates snapshot mode.
            Assert.IsTrue(await provider.TryCycleRepeatModeAsync());
            Assert.AreEqual(MediaRepeatMode.All, latest.RepeatMode);

            // Transport commands hit official beefweb POST endpoints.
            Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.Pause));
            Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
            Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.Previous));
            Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.TogglePlayPause));

            var recorded = requests.ToArray();
            Assert.IsTrue(recorded.Any(r => r.Method == "POST" && r.PathAndQuery == "/api/player" && r.Body == "{\"position\":95.5}"));
            Assert.IsTrue(recorded.Any(r => r.Method == "POST" && r.PathAndQuery == "/api/player" && r.Body == "{\"options\":[{\"id\":\"playbackOrder\",\"value\":1}]}"));
            Assert.IsTrue(recorded.Any(r => r.Method == "POST" && r.PathAndQuery == "/api/player/pause"));
            Assert.IsTrue(recorded.Any(r => r.Method == "POST" && r.PathAndQuery == "/api/player/next"));
            Assert.IsTrue(recorded.Any(r => r.Method == "POST" && r.PathAndQuery == "/api/player/previous"));
            Assert.IsTrue(recorded.Any(r => r.Method == "POST" && r.PathAndQuery == "/api/player/play-pause"));
        }
        finally
        {
            // Disposal & post-dispose safety: repeated Dispose/Prune/command calls must never throw.
            provider.Prune(MemoryPruneLevel.Idle);
            provider.Prune(MemoryPruneLevel.DisplayOff);
            provider.Dispose();
            provider.Dispose();
            provider.ForceRefreshNow();
            provider.Prune(MemoryPruneLevel.None);
            Assert.IsFalse(await provider.TryExecuteCommandAsync(MediaTransportCommand.Play));
            Assert.IsFalse(await provider.TrySeekAsync(MediaSnapshot.Disconnected, 10));
            Assert.IsFalse(await provider.TryCycleRepeatModeAsync());
        }
    }

    [TestMethod]
    public void MediaPlaybackClaimPolicy_TreatsWinRtFileTimeEpochAsUnsetForDesktopPlayersOnly()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var winRtZero = DateTimeOffset.FromFileTime(0); // 1601-01-01T00:00:00Z

        Assert.IsTrue(MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(default));
        Assert.IsTrue(MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(winRtZero));
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(now.AddMinutes(-5)));
        Assert.IsFalse(MediaPlaybackClaimPolicy.IsTimelineFresh(winRtZero, now));

        Assert.IsTrue(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: winRtZero,
            durationSeconds: 0,
            isBrowser: false,
            hasActiveAudioSession: true,
            now: now));

        Assert.IsFalse(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: winRtZero,
            durationSeconds: 0,
            isBrowser: true,
            hasActiveAudioSession: true,
            now: now));

        Assert.IsFalse(MediaPlaybackClaimPolicy.IsPlayingClaimTrusted(
            claimedPlaying: true,
            timelineLastUpdated: winRtZero,
            durationSeconds: 0,
            isBrowser: false,
            hasActiveAudioSession: false,
            now: now));
    }

    [TestMethod]
    [DataRow("周杰伦 - [叶惠美] 晴天  [foobar2000]", true, "晴天", "周杰伦", "叶惠美")]
    [DataRow("Various Artists - [OST CD1 #03] Theme // Composer  [foobar2000]", true, "Theme", "Composer", "OST")]
    [DataRow("MelosQAFoobar  [foobar2000]", true, "MelosQAFoobar", "", "")]
    [DataRow("Artist - Track Title  [foobar2000]", true, "Track Title", "Artist", "")]
    [DataRow("foobar2000 v2.26.3", false, "", "", "")]
    [DataRow("foobar2000", false, "", "", "")]
    [DataRow("Preferences", false, "", "", "")]
    public void FoobarClientTimeline_ParsesStockWindowCaptionsAndRejectsIdleCaptions(
        string caption,
        bool expected,
        string expectedTitle,
        string expectedArtist,
        string expectedAlbum)
    {
        var ok = FoobarClientTimeline.TryParseWindowCaption(caption, out var title, out var artist, out var album);
        Assert.AreEqual(expected, ok);
        if (expected)
        {
            Assert.AreEqual(expectedTitle, title);
            Assert.AreEqual(expectedArtist, artist);
            Assert.AreEqual(expectedAlbum, album);
        }
    }

    [TestMethod]
    public void FoobarBeefwebProvider_WindowFallbackWorksWithoutSmtcAndYieldsToSmtc()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        Task? runTask = null;

        runTask = Task.Run(async () =>
        {
            using var handler = new StubHttpMessageHandler((_, _, _) =>
                throw new HttpRequestException("Connection refused"));
            using var http = new HttpClient(handler);

            var audioActive = true;
            var windowState = new FoobarWindowState("晴天", "周杰伦", "叶惠美", 12, 65, @"C:\fb2k\foobar2000.exe");
            var dispatchedCommands = new List<(MediaTransportCommand Cmd, string? Path)>();
            MediaSnapshot? latest = null;

            var provider = new FoobarBeefwebProvider(
                new LyricsService([]),
                new OnlineArtworkService(),
                dispatcher,
                http,
                FoobarBeefwebProvider.DefaultBaseUrl,
                isProcessRunning: () => true,
                hasActiveAudioSession: () => audioActive,
                readWindowFallback: () => windowState,
                executeCliFallback: (cmd, path) =>
                {
                    dispatchedCommands.Add((cmd, path));
                    return true;
                });
            provider.SnapshotChanged += (_, snap) => latest = snap;

            Task FlushUiAsync() => dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background).Task;

            try
            {
                // No beefweb & no SMTC -> L2 plugin-free fallback publishes honest view-only snapshot.
                Assert.IsTrue(await provider.PollOnceForTestAsync());
                await FlushUiAsync();
                Assert.IsNotNull(latest);
                Assert.IsTrue(latest!.IsConnected);
                Assert.IsTrue(latest.IsPlaying);
                Assert.AreEqual("晴天", latest.Title);
                Assert.AreEqual("周杰伦", latest.Artist);
                Assert.AreEqual(12, latest.Position, 0.01);
                Assert.AreEqual(65, latest.Duration, 0.01);
                Assert.IsFalse(latest.CanSeek);
                Assert.IsFalse(latest.CanChangeRepeat);
                Assert.AreEqual(MediaRepeatMode.Unavailable, latest.RepeatMode);

                // Transport routes through native CLI switches; seek & repeat honestly return false.
                Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.Pause));
                Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
                Assert.IsFalse(await provider.TrySeekAsync(latest, 30));
                Assert.IsFalse(await provider.TryCycleRepeatModeAsync());
                Assert.AreEqual(2, dispatchedCommands.Count);
                Assert.AreEqual(MediaTransportCommand.Pause, dispatchedCommands[0].Cmd);
                Assert.AreEqual(@"C:\fb2k\foobar2000.exe", dispatchedCommands[0].Path);

                // Pause reflects immediately once WASAPI audio stops and clock stops advancing.
                audioActive = false;
                Assert.IsTrue(await provider.PollOnceForTestAsync());
                await FlushUiAsync();
                Assert.IsFalse(latest!.IsPlaying);

                // As soon as Windows SMTC exposes a native foobar2000 session, fallback yields cleanly.
                provider.UpdateSystemSessionPresence(true);
                await FlushUiAsync();
                Assert.IsNull(latest);
                Assert.IsFalse(await provider.PollOnceForTestAsync());
                await FlushUiAsync();
                Assert.IsNull(latest);
            }
            finally
            {
                provider.Dispose();
            }
        });

        runTask.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        runTask.GetAwaiter().GetResult();
    }

    private static byte[] CreateSamplePngBytes()
    {
        var bitmap = BitmapSource.Create(
            2, 2, 96, 96, PixelFormats.Bgra32, null,
            new byte[16] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255 },
            8);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private sealed class StubHttpMessageHandler(Func<string, string, string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var pathAndQuery = request.RequestUri?.PathAndQuery ?? string.Empty;
            return responder(request.Method.Method, pathAndQuery, body);
        }
    }
}
