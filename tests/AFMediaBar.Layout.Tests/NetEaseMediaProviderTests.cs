using System.Runtime.InteropServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NetEaseMediaProviderTests
{
    [TestMethod]
    public void AnUnrelatedLocalSampleCannotSupplyPlayingStateOrClockToTheNativeRecording()
    {
        var system = MediaSnapshot.Disconnected with { Title = "Song", Artist = "One / Two" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Artist = "One,Two" }));
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Title = "Song Two" }));
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Artist = "Another singer" }));
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Artist = "One / Three" }));
    }

    [TestMethod]
    public void MatchesSystemRecordingHandlesNetEase3144PrimaryArtistAndBracketedDecorations()
    {
        // NetEase 3.1.44 SMTC (`app.chunk` `fe`) only sends `artists[0].name`, while playingList joins all artists.
        var multiArtistSystem = MediaSnapshot.Disconnected with { Title = "一半一半", Artist = "Top Barry" };
        var multiArtistMemory = multiArtistSystem with { Artist = "Top Barry,INDEcompany" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(multiArtistSystem, multiArtistMemory));

        // Single artist whose name itself contains a comma must still match the multi-artist memory sample.
        var commaArtistSystem = MediaSnapshot.Disconnected with { Title = "See You Again", Artist = "Tyler, The Creator" };
        var commaArtistMemory = commaArtistSystem with { Artist = "Tyler, The Creator,Kali Uchis" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(commaArtistSystem, commaArtistMemory));

        // Explicit bracketed alias/translation/live decorations and fullwidth brackets match cleanly.
        var aliasSystem = MediaSnapshot.Disconnected with { Title = "明知故犯 (You know that I feel bad)", Artist = "Max李玄" };
        var aliasMemory = aliasSystem with { Title = "明知故犯" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(aliasSystem, aliasMemory));
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(
            MediaSnapshot.Disconnected with { Title = "淡想（Memories）", Artist = "周童" },
            MediaSnapshot.Disconnected with { Title = "淡想 (Memories)", Artist = "周童" }));
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(
            MediaSnapshot.Disconnected with { Title = "Look at the Sky", Artist = "Porter Robinson" },
            MediaSnapshot.Disconnected with { Title = "Look at the Sky [Live]", Artist = "Porter Robinson" }));
    }

    [STATestMethod]
    public void NonUniqueNetEaseSmtcMergesTitledMatchingTracksAndRejectsEmptyTitleSessions()
    {
        using var provider = new NetEaseMediaProvider(new LyricsService(), Dispatcher.CurrentDispatcher);
        var memory = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            IsPlaying = true,
            Title = "一半一半",
            Artist = "Top Barry,INDEcompany",
            SourceId = NetEaseMediaProvider.MemoryPlayerSourceId,
            Duration = 235,
            Position = 42
        };

        var titledSmtc = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            Title = "一半一半",
            Artist = "Top Barry",
            SourceId = "cloudmusic.exe"
        };
        Assert.AreSame(memory, MediaSessionService.ResolveMatchedProviderSnapshot(titledSmtc, provider, hasUniqueSystemSession: false, memory));

        // When multiple cloudmusic.exe SMTC sessions exist, an empty-title session must never steal the memory snapshot.
        var emptySmtc = titledSmtc with { Title = string.Empty, Artist = string.Empty };
        Assert.IsNull(MediaSessionService.ResolveMatchedProviderSnapshot(emptySmtc, provider, hasUniqueSystemSession: false, memory));

        // When there is a unique cloudmusic.exe SMTC session, pre-metadata empty title still keeps smooth merge grace.
        Assert.AreSame(memory, MediaSessionService.ResolveMatchedProviderSnapshot(emptySmtc, provider, hasUniqueSystemSession: true, memory));
    }

    [TestMethod]
    public void SeekReadbackConfirmationAcceptsVerifiedJumpsAndRejectsDroppedClicks()
    {
        Assert.IsTrue(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 10, targetPosition: 120, duration: 240, observedPosition: 120.2,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(105)));
        Assert.IsFalse(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 10, targetPosition: 120, duration: 240, observedPosition: 10.2,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(105)));
        Assert.IsTrue(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 50, targetPosition: 20, duration: 240, observedPosition: 20.3,
            isPaused: true, elapsed: TimeSpan.FromMilliseconds(140)));
        Assert.IsTrue(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 10, targetPosition: 10.6, duration: 240, observedPosition: 10.7,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(100)));
        Assert.IsTrue(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 100, targetPosition: 1800, duration: 3600, observedPosition: 1811,
            isPaused: true, elapsed: TimeSpan.FromMilliseconds(100), barWidth: 300));
        // Dropped ±5s keyboard seek on a 15-min mix must NOT be falsely confirmed by scaled tolerance.
        Assert.IsFalse(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 100, targetPosition: 105, duration: 900, observedPosition: 100.1,
            isPaused: true, elapsed: TimeSpan.FromMilliseconds(80), barWidth: 400));
    }

    [TestMethod]
    public void CachedBarMissRetryDetectsViewGeometryChangeOrUnmovedClock()
    {
        Assert.IsTrue(NetEaseProgress.ShouldRetryAfterCachedMiss(
            initialPosition: 20, targetPosition: 120, duration: 240, observedPosition: 20.1,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(120), barMoved: true));
        Assert.IsTrue(NetEaseProgress.ShouldRetryAfterCachedMiss(
            initialPosition: 20, targetPosition: 120, duration: 240, observedPosition: 20.15,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(120), barMoved: false));
        Assert.IsFalse(NetEaseProgress.ShouldRetryAfterCachedMiss(
            initialPosition: 20, targetPosition: 120, duration: 240, observedPosition: 118.0,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(120), barMoved: false));
        Assert.IsFalse(NetEaseProgress.ShouldRetryAfterCachedMiss(
            initialPosition: 20, targetPosition: 20.5, duration: 240, observedPosition: 20.1,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(120), barMoved: false));
    }

    [STATestMethod]
    public void SongChangeAndPauseKeepEachLyricUpdateOnItsOwnPlaybackSample()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var lines = new LyricsResult("Netease", LyricsTextParser.Parse("[00:01.00]你好\n[00:03.00]再见"));
        var words = new LyricsResult("QQMusic", LyricsTextParser.Parse(
            "[1000,800]你(1000,400)好(1400,400)\n[3000,800]再(3000,400)见(3400,400)"));
        var oldUpgrade = new TaskCompletionSource<LyricsResult?>();
        var newUpgrade = new TaskCompletionSource<LyricsResult?>();
        var service = new LyricsService(
            new Source("Netease", _ => Task.FromResult<LyricsResult?>(lines)),
            new Source("QQMusic", id => id == "1" ? oldUpgrade.Task : newUpgrade.Task));
        using var provider = new NetEaseMediaProvider(service, dispatcher);
        var observed = new List<MediaSnapshot>();
        provider.SnapshotChanged += (_, snapshot) => observed.Add(snapshot!);
        var start = DateTimeOffset.UnixEpoch.AddHours(1);
        var first = new PlayerInfo
        {
            Identity = "1", Title = "First", Artists = "Artist", Album = "", Cover = "", Url = "",
            Duration = 200, Schedule = 10, Pause = false
        };
        void Sample(PlayerInfo info, int milliseconds) =>
            provider.PublishPlayerInfo(info, start.AddMilliseconds(milliseconds), CancellationToken.None);

        Sample(first, 0);
        PumpUntil(() => observed.LastOrDefault()?.Lyrics == lines);
        Assert.AreEqual(start, observed[^1].TimelineUpdatedAt);
        Sample(first with { Schedule = 10.3, Pause = true }, 300);
        PumpUntil(() => observed.LastOrDefault()?.IsPlaying == false);
        Assert.AreSame(lines, observed[^1].Lyrics);

        var next = first with { Identity = "2", Title = "Second", Schedule = 0.1 };
        Sample(next, 800);
        PumpUntil(() => observed.LastOrDefault() is { Title: "Second", Lyrics: not null });
        Assert.AreEqual(start.AddMilliseconds(800), observed[^1].TimelineUpdatedAt);
        oldUpgrade.SetResult(words with { Source = "obsolete" });
        Sample(next with { Schedule = 0.45 }, 1150);
        PumpUntil(() => observed.LastOrDefault()?.Position == 0.45);
        Assert.AreSame(lines, observed[^1].Lyrics);

        newUpgrade.SetResult(words);
        PumpUntil(() => observed.LastOrDefault()?.Lyrics?.Document.SyncType == LyricsSyncType.SyllableSynced);
        Assert.AreEqual("Second", observed[^1].Title);
        Assert.AreEqual(0.45, observed[^1].Position);
        Assert.AreEqual(start.AddMilliseconds(1150), observed[^1].TimelineUpdatedAt);
        Assert.IsFalse(observed.Any(sample => sample.Lyrics?.Source == "obsolete"));
    }

    [TestMethod]
    public void EmptyNetEaseSessionStillAcceptsLiveCaptionForMissingMemoryMetadata()
    {
        var blankSession = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "cloudmusic.exe", Title = " " };
        var expected = NetEaseMediaProvider.ResolveExpectedTrackMetadata(blankSession, true, "Testing Tone", "Melos QA", null);
        Assert.AreEqual(("Testing Tone", "Melos QA"), expected);
    }

    [STATestMethod]
    public void ProviderPollPublishesTitleOnlyFromTheRealWindowWhenNativeTitleIsMissing()
    {
        using var window = new CaptionWindow("Testing Tone - Melos QA");
        using var provider = new NetEaseMediaProvider(new LyricsService(new Source("Netease", _ => Task.FromResult<LyricsResult?>(null))), Dispatcher.CurrentDispatcher);
        var blankSession = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "cloudmusic.exe", Title = " " };
        provider.UpdateSessionSnapshot(blankSession);
        var observed = new List<MediaSnapshot?>();
        provider.SnapshotChanged += (_, x) => observed.Add(x);

        // Exercise discovery and publication from the same polling entry point the Melos process starts.
        // The synthetic player exports a Win32 window; it does not imitate private process memory or create an OS session.
        provider.Start();
        PumpUntil(() => observed.LastOrDefault() is { Title: "Testing Tone" });
        var captionOnly = observed.Last()!;
        Assert.AreEqual("Melos QA", captionOnly.Artist);
        Assert.AreEqual(0d, captionOnly.Duration);
        Assert.AreEqual(0d, captionOnly.Position);
        Assert.IsFalse(captionOnly.CanSeek);
        Assert.AreSame(captionOnly, MediaSessionService.ResolveMatchedProviderSnapshot(blankSession, provider, true, captionOnly));
        Assert.IsNull(MediaSessionService.ResolveMatchedProviderSnapshot(blankSession, provider, false, captionOnly));
        var untitledNativeClock = blankSession with
        {
            Duration = 250,
            Position = 150,
            CanSeek = true,
            IsPlaying = true,
            PlaybackRate = 2
        };
        var mergeable = MediaSessionService.ResolveMergeableSystemSnapshot(untitledNativeClock, provider, captionOnly);
        Assert.AreEqual(0d, mergeable.Duration, "An unidentified native clock must not be stuck onto the fallback song.");
        Assert.AreEqual(0d, mergeable.Position);
        Assert.IsFalse(mergeable.CanSeek);
        Assert.AreEqual(captionOnly.IsPlaying, mergeable.IsPlaying);
        var titledNativeClock = untitledNativeClock with { Title = captionOnly.Title, Artist = captionOnly.Artist };
        Assert.AreSame(titledNativeClock, MediaSessionService.ResolveMergeableSystemSnapshot(titledNativeClock, provider, captionOnly));
        var timedCandidate = captionOnly with { Duration = 250, Position = 151 };
        Assert.AreSame(untitledNativeClock, MediaSessionService.ResolveMergeableSystemSnapshot(untitledNativeClock, provider, timedCandidate));

        provider.UpdateSessionSnapshot(blankSession with { Title = "Actual Windows title" });
        provider.ForceRefreshNow();
        PumpUntil(() => observed.Count > 1 && observed.Last() is null);
    }

    private sealed class CaptionWindow : IDisposable
    {
        private static readonly WindowProcCallback WindowProc = DefWindowProc;
        private readonly nint _instance = GetModuleHandle(null);
        private nint _window;

        internal CaptionWindow(string caption)
        {
            var type = new WindowClass
            {
                Procedure = WindowProc,
                Instance = _instance,
                ClassName = NetEaseMediaProvider.NetEaseWindowClass
            };
            Assert.AreNotEqual((ushort)0, RegisterClass(ref type), "Cannot register test window.");
            _window = CreateWindowEx(0, type.ClassName, caption, 0, 0, 0, 320, 240, 0, 0, _instance, 0);
            Assert.AreNotEqual(nint.Zero, _window, "Cannot create test window.");
        }

        public void Dispose()
        {
            if (_window != 0)
            {
                DestroyWindow(_window);
                _window = 0;
            }
            UnregisterClass(NetEaseMediaProvider.NetEaseWindowClass, _instance);
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate nint WindowProcCallback(nint hwnd, uint msg, nint wParam, nint lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            internal uint Style;
            [MarshalAs(UnmanagedType.FunctionPtr)] internal WindowProcCallback Procedure;
            internal int ClassExtra, WindowExtra;
            internal nint Instance, Icon, Cursor, Background;
            internal string? MenuName;
            internal string ClassName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern nint GetModuleHandle(string? name);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClass(ref WindowClass windowClass);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool UnregisterClass(string name, nint instance);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowEx(uint extraStyle, string windowClass, string caption, uint style,
            int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(nint hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint DefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam);
    }

    private static void PumpUntil(Func<bool> observed)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) => frame.Continue = !observed() && DateTime.UtcNow < deadline;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(observed(), "The expected playback snapshot was not delivered.");
    }

    private sealed class Source(string name, Func<string?, Task<LyricsResult?>> lookup) : ILyricsProvider
    {
        public string SourceName => name;
        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken) =>
            lookup(request.NetEaseSongId);
    }
}
