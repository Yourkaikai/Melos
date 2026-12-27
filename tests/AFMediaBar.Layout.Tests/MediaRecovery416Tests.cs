using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.Players;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Media;
using NativeManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using WinMemory = AFMediaBar.Classes.Services.Win32.Memory;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class MediaRecovery416Tests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Empty<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    private static void Set(object o, string name, object value) => o.GetType().GetField(name, Hidden)!.SetValue(o, value);
    private static T Get<T>(object o, string name) => (T)o.GetType().GetField(name, Hidden)!.GetValue(o)!;

    private static string Code(string file)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "src", "AFMediaBar.slnx"))) folder = folder.Parent;
        return File.ReadAllText(Path.Combine(folder!.FullName, "src", "AFMediaBar", file)).ReplaceLineEndings("\n");
    }

    private static string Media(string file) => Code("Classes/Services/Media/" + file + ".cs");

    [TestMethod]
    public void Bug1373_ResumeReopensFastProbingOrPreservesTheRealPausePosition()
    {
        var service = Empty<MediaSessionService>();
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        var change = typeof(MediaSessionService).GetMethod("UpdateKugouClockForPlayback", Hidden)!;
        Set(service, "_kugouMisses", 8);
        Set(service, "_kugouReadAt", now);
        change.Invoke(service, [true, now]);
        Assert.AreEqual(default(DateTimeOffset), Get<DateTimeOffset>(service, "_kugouReadAt"));
        Assert.AreEqual(450d, MediaSessionService.TimelineProbeDelay(
            Get<int>(service, "_kugouMisses") + 1, true, false).TotalMilliseconds);

        Set(service, "_lastResolvedSnapshot", MediaSnapshot.Disconnected with { PlaybackRate = 1.5 });
        Set(service, "_kugouState", new KugouClientState(10, 200, now.AddSeconds(-2), default));
        change.Invoke(service, [false, now]);
        change.Invoke(service, [true, now.AddMinutes(6)]);
        var restored = Get<KugouClientState>(service, "_kugouState");
        Assert.AreEqual(13d, restored.Position);
        Assert.AreEqual(now.AddMinutes(6), restored.UpdatedAt);
    }

    [TestMethod]
    public void Bug858_UnreadableTimelineIsBoundedWhileRetainingRecovery()
    {
        Assert.AreEqual(450, MediaSessionService.TimelineProbeDelay(0, true, false).TotalMilliseconds);
        Assert.AreEqual(1, MediaSessionService.TimelineProbeDelay(3, true, false).TotalSeconds);
        Assert.AreEqual(4, MediaSessionService.TimelineProbeDelay(3, false, false).TotalSeconds);
        Assert.AreEqual(4, MediaSessionService.TimelineProbeDelay(3, true, true).TotalSeconds);
        Assert.AreEqual(15, MediaSessionService.TimelineProbeDelay(int.MaxValue, true, true).TotalSeconds);
    }

    private sealed class Clock : TimeProvider
    {
        internal long Tick;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Tick;
    }

    [TestMethod]
    public async Task Bug859_NativeFailureBacksOffAndReconnectBypassesDelay()
    {
        int requests = 0;
        var clock = new Clock();
        using var monitor = new QQMusicPlaybackMonitor(clock: clock)
        {
            RequestManagerAsync = _ =>
            {
                requests++;
                return Task.FromException<NativeManager>(new InvalidOperationException());
            }
        };
        monitor.Select(new object(), MediaSnapshot.Disconnected with
            { IsConnected = true, Title = "A", SourceId = "Tencent.QQMusic", Duration = 120 });
        for (int i = 0; i < 20; i++) await monitor.RefreshAsync();
        Assert.AreEqual(1, requests);
        clock.Tick = 1001;
        await monitor.RefreshAsync();
        Assert.AreEqual(2, requests);
        clock.Tick = 2900;
        await monitor.RefreshAsync();
        Assert.AreEqual(2, requests);
        monitor.ResetNativeConnection();
        await monitor.RefreshAsync();
        Assert.AreEqual(3, requests);
    }

    [TestMethod]
    public void Bug860_OptionalSqliteAndTransientStateFailuresHaveDifferentRecovery()
    {
        foreach (string n in new[] { "NetEaseClientFavorite", "BodianLocalStateReader" })
        {
            var code = Media(n);
            StringAssert.Contains(code, "Interlocked.Exchange(ref _sqliteUnavailable, 1)");
            StringAssert.Contains(code, "Volatile.Read(ref _sqliteUnavailable)");
        }
        var source = Media("NetEaseMediaProvider");
        StringAssert.Contains(source, "DelayMemoryRetry(_memoryPlayerId,");
        StringAssert.Contains(source, "DelayMemoryRetry(processId, created, ex)");
        StringAssert.Contains(source, "created == _failedMemoryCreation");
    }

    [TestMethod]
    public void Bug861_ManualVideoRecoversOnlyWithVideo()
    {
        Assert.IsTrue(MediaSessionSelectionService.MatchesBrowserMedia(true, MediaPlaybackType.Video));
        Assert.IsTrue(MediaSessionSelectionService.MatchesBrowserMedia(false, null));
        Assert.IsFalse(MediaSessionSelectionService.MatchesBrowserMedia(false, MediaPlaybackType.Video));
        Assert.IsFalse(MediaSessionSelectionService.MatchesBrowserMedia(true, MediaPlaybackType.Music));
        Assert.IsFalse(MediaSessionSelectionService.MatchesBrowserMedia(false, MediaPlaybackType.Image));
        Assert.IsFalse(MediaSessionSelectionService.MatchesBrowserMedia(true, MediaPlaybackType.Image));
    }

    [STATestMethod]
    public void Bug862_ManualReconnectKeepsAnExitAndPublishesNewOptions()
    {
        var service = Empty<MediaSessionService>();
        var selection = Empty<MediaSessionSelectionService>();
        Set(service, "_selection", selection);
        Set(selection, "<SelectedSourceId>k__BackingField", "MSEdge");
        Set(selection, "<IsManualSelection>k__BackingField", true);
        Set(selection, "_missingSessionSinceUtc", DateTime.UtcNow.AddSeconds(-6));
        Assert.IsTrue(service.IsWaitingForManualBrowser);
        Set(selection, "_missingSessionSinceUtc", DateTime.UtcNow.AddSeconds(-16));
        Assert.IsFalse(service.IsWaitingForManualBrowser);
        Assert.AreEqual(4, Media("MediaSessionService").Split("ClearExpiredBrowserDisplay();\n").Length);
        Assert.AreEqual(3, Code("Views/Windows/TaskbarFullPanelWindow.xaml.cs").Split("IsWaitingForManualBrowser").Length);
    }

    [TestMethod]
    public void Bug863_KnownFirefoxIdsAreNotGenericDesktopPlayers()
    {
        foreach (var id in new[] { "308046b0af4a39cb", "E7CF176E110C211B" })
        {
            Assert.IsTrue(MediaSourceKindPolicy.IsBrowser(id));
            Assert.IsTrue(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(id, MediaPlaybackType.Music, true));
            Assert.AreEqual("Firefox", MediaSourceNameFormatter.GetDisplayName(id, "unknown"));
            CollectionAssert.AreEqual(new[] { "firefox" }, new MediaSourceProcessResolver().ResolveProcessNames(id).ToArray());
        }
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("0000000000000000"));
    }

    [TestMethod]
    public void Bug864_WebAndBlockedPlayersGetAccurateDiagnostics()
    {
        const string browser = "Brave._crx_difmhklfbejcgiocghhcofgeaoljlecj";
        var empty = RunningPlayerDiagnosticPolicy.Evaluate([], [], [], [browser], new(false, [], false), [browser]);
        Assert.AreEqual("qqmusic", empty.Single().PlayerId);
        Assert.AreEqual(PlayerDiagnosticState.ConnectedEmptyTitle, empty.Single().State);
        var filtered = RunningPlayerDiagnosticPolicy.Evaluate(["Spotify"], ["Spotify"], [], [], new(true, ["cloudmusic"], false));
        Assert.AreEqual(PlayerDiagnosticState.FilteredByAllowList, filtered.Single().State);
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("YouTubeMusic.Web:brave"));
        Assert.AreEqual(0, RunningPlayerDiagnosticPolicy.Evaluate(["chrome"], [], [], ["Chrome"], new(false, [], true)).Count);
    }

    [TestMethod]
    public void Bug865_OnlyLatestPlaybackIntentMayExecuteExceptSkips()
    {
        var service = Empty<MediaSessionService>();
        Set(service, "_playbackIntent", 3);
        Assert.IsTrue(service.CanSendTransport(MediaTransportCommand.Next, 0, 2));
        Assert.IsFalse(service.CanSendTransport(MediaTransportCommand.Pause, 0, 2));
        Assert.IsTrue(service.CanSendTransport(MediaTransportCommand.Play, 0, 3));
        StringAssert.Contains(Media("MediaSessionService"), "name is \"previous\" or \"next\" || intent == Volatile.Read");
        foreach (var file in new[] { "FocusLyricsWindow.cs", "DesktopMusicCardWindow.xaml.cs", "DynamicIslandWindow.xaml.cs" })
            StringAssert.Contains(Code("Views/Windows/" + file), "ToggleDisplayedPlaybackAsync(");
    }

    [STATestMethod]
    public void Bug866_StaleCloudWriteOnlyReevaluatesTheSameTrack()
    {
        using var service = new QQMusicFavoriteService(Empty<MediaSessionService>(), Dispatcher.CurrentDispatcher);
        Set(service, "_resolvedTrackKey", "A");
        var refresh = typeof(QQMusicFavoriteService).GetMethod("RefreshReturnedTrackUnlocked", Hidden)!;
        int gen = Get<int>(service, "_generation");
        refresh.Invoke(service, ["B"]);
        Assert.AreEqual(gen, Get<int>(service, "_generation"));
        refresh.Invoke(service, ["A"]);
        Assert.AreEqual(gen + 1, Get<int>(service, "_generation"));
    }

    [TestMethod]
    public void Bug867_SystemAndDesktopRepeatUsePendingGate()
    {
        var playback = Media("MediaSessionService.PlaybackMode");
        StringAssert.Contains(playback, "if (StillSelected()) await CycleSystemRepeatModeAsync()");
        StringAssert.Contains(Code("Views/Windows/DesktopMusicCardWindow.xaml.cs"), "finally { _repeatPending = false; }");
    }

    [TestMethod]
    public void Bug868_OutputDeviceCommandsStaySerializedUntilWriteCompletes()
    {
        var code = Code("Classes/Services/Audio/AudioInteractionService.cs");
        StringAssert.Contains(code, "await OutputSwitch.WaitAsync(TimeSpan.FromSeconds(4), cancellation)");
        StringAssert.Contains(code, "return await SwitchSerializedAsync");
        StringAssert.Contains(code, "finally { OutputSwitch.Release(); }");
        StringAssert.Contains(code, "await owner.InvokeAsync(stillCurrent)");
        StringAssert.Contains(code, "request != Volatile.Read(ref _outputRequest) || version != _audioMonitorService.DefaultOutputVersion");
    }

    [STATestMethod]
    public void Bug869_YouTubeTrimsPrivateBuilderAndArtworkOnIdle()
    {
        using var web = new YouTubeMusicWebProvider();
        ((IPanelIdleMemoryPrunable)web).PruneAfterPanelIdle();
        web.Prune(MemoryPruneLevel.Idle);
        web.Prune(MemoryPruneLevel.DisplayOff);
        StringAssert.Contains(Media("YouTubeMusicWebProvider"), "_lyrics?.PruneStandaloneLyrics(suspended: true)");
    }

    [TestMethod]
    public void Bug870_NetEaseShortIdCanStillUseHeapAndAmbiguousSamplesAreRejected()
    {
        Assert.IsTrue(NetEase.TryStringLayout(6, 31, out bool inline));
        Assert.IsFalse(inline);
        Assert.IsTrue(NetEase.TryStringLayout(6, 15, out inline));
        Assert.IsTrue(inline);
        Assert.IsFalse(NetEase.TryStringLayout(16, 15, out _));
        Assert.AreEqual("12345", NetEase.DecodeSongIdentity("12345_live"u8.ToArray()));
        Assert.AreEqual("", NetEase.DecodeSongIdentity([0xff, 0x10]));
        Assert.AreEqual("", NetEase.DecodeSongIdentity("12\0ab"u8.ToArray()));
        Assert.AreEqual((nint)0, WinMemory.FindPattern("01 02", 100, [1, 2, 3, 1, 2]));
        Assert.AreEqual((nint)101, WinMemory.FindPattern("01 02", 100, [3, 1, 2]));
    }

    [TestMethod]
    public void Bug871_ProcessIdentityUsesLimitedInformation()
    {
        Assert.IsTrue(PlayerWindowAccess.MatchesProcess(Environment.ProcessId, Path.GetFileNameWithoutExtension(Environment.ProcessPath)!));
        Assert.IsTrue(PlayerWindowAccess.CreationTime(Environment.ProcessId) > 0);
        Assert.IsFalse(PlayerWindowAccess.MatchesProcess(Environment.ProcessId, "not-a-real-player"));
        Assert.AreEqual(0L, PlayerWindowAccess.CreationTime(-1));
    }

    [TestMethod]
    public void Bug872_AimpRejectsTornFilesAndInactiveRecords()
    {
        var sample = new AimpMediaProvider.AimpRemoteFileInfo(true, 120000, "A", "B", "C", "Title");
        Assert.IsTrue(AimpMediaProvider.ConsistentFileInfo(sample, sample, 120.1));
        Assert.IsFalse(AimpMediaProvider.ConsistentFileInfo(sample, sample with { Title = "Next" }, 120));
        Assert.IsFalse(AimpMediaProvider.ConsistentFileInfo(sample, sample, 180));
        var unloaded = sample with { Active = false };
        Assert.IsFalse(AimpMediaProvider.ConsistentFileInfo(unloaded, unloaded, 120));
    }

    [TestMethod]
    public void Bug873_LocalLyricsRejectDevicesAndRemotePaths()
    {
        foreach (var path in new[] { @"C:\CON.lrc", @"C:\LPT1\track.mp3", @"\\remote\song.mp3", @"C:\song.mp3:stream" })
            Assert.IsFalse(MusicBeeCurrentFile.IsSafeLocalFile(path));
        StringAssert.Contains(Code("Classes/Services/Lyrics/MusicPlayer2LocalLyrics.cs"), "InvalidDataException or DecoderFallbackException");
    }

    [STATestMethod]
    public void Bug874_LayoutResetDoesNotClearCredentialsWhileLyricsSettingsRefreshMatch()
    {
        var original = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings());
            using var favorite = new QQMusicFavoriteService(Empty<MediaSessionService>(), Dispatcher.CurrentDispatcher);
            int revision = Get<int>(favorite, "_libraryRevision");
            int generation = Get<int>(favorite, "_generation");
            SettingsManager.Replace(SettingsManager.Current.Clone(), SettingsResetScope.Layout);
            Assert.AreEqual(revision, Get<int>(favorite, "_libraryRevision"));
            Assert.AreEqual(generation, Get<int>(favorite, "_generation"));
            SettingsManager.SetLyricsMatchStrictness(LyricsMatchStrictness.Exact);
            Assert.AreEqual(revision, Get<int>(favorite, "_libraryRevision"));
            Assert.AreEqual(generation + 1, Get<int>(favorite, "_generation"));
            SettingsManager.SetLyricsArtistSeparators(new(["|"]));
            Assert.AreEqual(generation + 2, Get<int>(favorite, "_generation"));
        }
        finally { SettingsManager.Replace(original); }
    }

    [TestMethod]
    public void Bug875_WakeDoesNotProjectASongThroughEightHoursOfSleep()
    {
        var wake = DateTimeOffset.UtcNow;
        var old = MediaSnapshot.Disconnected with { IsConnected = true, Position = 45, Duration = 150, IsPlaying = true,
            TimelineUpdatedAt = wake.AddHours(-8) };
        var resumed = MediaSessionService.RebaseExpiredClock(old, wake);
        Assert.AreEqual(46d, TaskbarExperiencePolicy.GetPosition(resumed, wake.AddSeconds(1)));
        var shortOff = old with { TimelineUpdatedAt = wake.AddSeconds(-3) };
        Assert.AreSame(shortOff, MediaSessionService.RebaseExpiredClock(shortOff, wake));
        Assert.AreSame(resumed, MediaSessionService.RebaseExpiredClock(resumed, wake));
    }

    [TestMethod]
    public void Bug876_MusicWebAppsDoNotUseDesktopTransport()
    {
        const string qq = "Brave._crx_difmhklfbejcgiocghhcofgeaoljlecj";
        const string ne = "Ego._crx_lhcgghjljfebdbicadjanajjcddjjoef";
        Assert.IsTrue(QQMusicFavoriteResolveKey.SupportsCloud(qq));
        Assert.IsFalse(MediaRepeatAvailability.IsQQMusic(qq));
        Assert.IsTrue(QQMusicFavoriteService.SupportsNetEaseCloud(ne));
        Assert.IsFalse(NetEaseTransport.IsSource(ne));
        Assert.IsFalse(QQMusicFavoriteResolveKey.SupportsCloud("Chrome"));
        foreach (string browser in new[] { "brave", "opera", "vivaldi", "egolite", "360chromeX" })
            CollectionAssert.AreEqual(new[] { browser }, YouTubeMusicFavorite.BrowserProcesses(browser + "._crx_cinhimbnkkaeohfgghhklpknlkffjgod"));
    }

    private sealed class Player : IControllableMediaSourceProvider
    {
        public string PrimarySourceId => "synthetic-player";
        public string ProviderKey => "provider:synthetic";
        public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged { add { } remove { } }
        public bool CanHandle(string id) => id == PrimarySourceId;
        public void Start() { }
        public void Dispose() { }
        public void UpdateSessionSnapshot(MediaSnapshot current) { }

        public List<string> Calls { get; } = [];
        public TaskCompletionSource<bool> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private Task<bool> Dispatch(string command)
        {
            Calls.Add(command);
            return Calls.Count == 1 ? First.Task : Task.FromResult(true);
        }

        public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default) =>
            Dispatch(command.ToString());

        public Task<bool> TryCycleRepeatModeAsync(CancellationToken cancellationToken = default) => Dispatch("Repeat");

        public Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null,
            CancellationToken cancellationToken = default) => Dispatch($"seek:{positionSeconds}");
    }

    [STATestMethod]
    public async Task Bug865_RapidPressesWhileNextIsPendingDeliverOnlyTheFinalTarget()
    {
        using var catalog = new MediaSessionCatalog();
        catalog.Dispose();
        var modeGate = new PlayerOperationGate();
        var service = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(string name, object value) => typeof(MediaSessionService).GetField(name, flags)!.SetValue(service, value);
        var player = new Player();
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = player.PrimarySourceId, Title = "Song", IsPlaying = true,
            CanSeek = false, Duration = 240, CanPlayPause = true, CanSkipNext = true, CanSkipPrevious = true, CanChangeRepeat = true, RepeatMode = MediaRepeatMode.All
        };
        var confirmation = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        Set("_catalog", catalog);
        Set("_selection", RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionSelectionService)));
        Set("_sourceProviders", new IMediaSourceProvider[] { player });
        Set("_sourceSnapshots", new Dictionary<IMediaSourceProvider, MediaSnapshot?> { [player] = track });
        Set("_sessionSnapshot", MediaSnapshot.Disconnected);
        Set("_lastResolvedSnapshot", MediaSnapshot.Disconnected);
        Set("_sharedLyrics", new SharedLyricsPlayback());
        Set("_nativeModeAccess", modeGate);
        Set("_transportCommands", new PanelAudioCommandQueue());
        Set("_seekRequests", new MediaSeekCoordinator());
        Set("_playbackExpectation", new MediaPlaybackExpectation());
        Set("_playbackConfirmationTimer", confirmation);
        Set("_qqOwner", new QQMusicProcessRecovery());
        foreach (var timer in new[] { "_appleSnapshotTimer", "_kugouTimelineTimer", "_foobarTimelineTimer" })
            Set(timer, new DispatcherTimer());

        var publish = typeof(MediaSessionService).GetMethod("PreparePublishDisplayLocked", flags)!;
        void Show(MediaSnapshot snapshot) => publish.Invoke(service, [snapshot]);
        try
        {
            Show(track);
            var next = service.SkipNextAsync();
            var pause = service.ToggleDisplayedPlaybackAsync(true);
            var resume = service.ToggleDisplayedPlaybackAsync(true);
            Assert.AreEqual(1, player.Calls.Count);
            player.First.TrySetResult(true);
            await Task.WhenAll(next, pause, resume).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsFalse(await pause);
            Assert.IsTrue(await resume);
            CollectionAssert.AreEqual(new[] { "Next", "Play" }, player.Calls);
        }
        finally { confirmation.Stop(); }
    }
}
