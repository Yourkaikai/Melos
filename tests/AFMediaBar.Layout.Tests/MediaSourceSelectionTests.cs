using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Media.Control;

namespace AFMediaBar.Layout.Tests;

/// <summary>来源筛选、暂停后自动跟随和滚轮切换。 / Source filters, automatic following while paused, and wheel selection.</summary>
[TestClass]
[DoNotParallelize]
public sealed class MediaSourceSelectionTests
{
    [TestMethod]
    [DataRow("MyPlayerGO.exe")]
    [DataRow("WhiteBr1ck.MyPlayerGO")]
    public void MyPlayerGoHasOneFilterIdentityAndRejectsExplicitVideo(string id)
    {
        Assert.AreEqual("myplayergo", MediaSourceKindPolicy.TryResolveCanonicalFamily(id));
        Assert.AreEqual("MyPlayerGO", MediaSourceNameFormatter.GetDisplayName(id, "unknown"));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed(id, new(true, ["WhiteBr1ck.MyPlayerGO"])));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed(id, new(true, ["Spotify.exe"])));
        Assert.IsTrue(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(id, Windows.Media.MediaPlaybackType.Video));
        Assert.IsTrue(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(id, Windows.Media.MediaPlaybackType.Image));
        Assert.IsFalse(MediaSourceKindPolicy.IsSupportedMusicSource("not." + id));
        CollectionAssert.Contains(new AFMediaBar.Classes.Services.Audio.MediaSourceProcessResolver()
            .ResolveProcessNames(id).ToArray(), "MyPlayerGO");
    }

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Shell<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    private static void Set(object owner, string name, object value) => owner.GetType().GetField(name, Members)!.SetValue(owner, value);
    private static void Invoke(object owner, string name, params object?[] args) => owner.GetType().GetMethod(name, Members)!.Invoke(owner, args);

    private static MediaSessionService Create(MediaSessionSelectionService selection)
    {
        var service = Shell<MediaSessionService>();
        Set(selection, "_timer", new DispatcherTimer());
        Set(service, "_selection", selection);
        Set(service, "_standaloneSelection", new StandaloneMediaSelection());
        Set(service, "_dispatcher", Dispatcher.CurrentDispatcher);
        Set(service, "_pendingRefresh", 2); // Leave the catalog refresh queued. No system catalog runs in this test.
        return service;
    }

    [STATestMethod]
    public void Bug1417_BusyVolumeGateIsUnknownForAnOwnedTabAndTheNetEaseCaptionReader()
    {
        var audio = new ApplicationVolumeService(null!, null!, null!);
        var gate = typeof(ApplicationVolumeService).GetField("_gate", Members)!.GetValue(audio)!;
        var diagnostics = new RunningPlayerDiagnosticService(audio);
        using var selection = Shell<MediaSessionSelectionService>();
        Set(selection, "_timer", new DispatcherTimer());
        Set(selection, "<SelectedSourceId>k__BackingField", "Chrome.exe");
        using var probe = new PlayerPresenceProbe<IReadOnlyCollection<string>>(Dispatcher.CurrentDispatcher,
            diagnostics.GetActiveAudioProcessNames, notifyUnavailable: true);
        Set(selection, "_audioProbe", probe);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var holder = Task.Run(() =>
        {
            lock (gate)
            {
                held.Set();
                release.Wait(TimeSpan.FromSeconds(6));
            }
        });
        try
        {
            Assert.IsTrue(held.Wait(TimeSpan.FromSeconds(1)));
            var ready = new TaskCompletionSource<bool>();
            probe.Read(() => ready.TrySetResult(true));
            Assert.IsTrue(selection.RetainPlayingBrowserAudio("Chrome.exe", 100, out var silent));
            Assert.IsFalse(silent);
            Assert.IsNull(diagnostics.CheckPlayerAudio("cloudmusic"));
            using var provider = new NetEaseMediaProvider(new LyricsService([]), Dispatcher.CurrentDispatcher,
                diagnosticService: diagnostics);
            object?[] args = [IntPtr.Zero, 0, false, true, "First - Artist"];
            Assert.IsNull(typeof(NetEaseMediaProvider).GetMethod("TryReadWindowCaptionFallback", Members)!
                .Invoke(provider, args));
            Assert.AreEqual(true, args[2]);
            Assert.IsTrue(TestTrayDocking.Pump(ready.Task));
            Assert.IsFalse(probe.IsPending);
            Assert.IsNull(probe.Read(null));
            Assert.IsTrue(selection.RetainPlayingBrowserAudio("Chrome.exe", 2100, out silent));
            Assert.IsFalse(silent);
            Assert.IsFalse(selection.RetainPlayingBrowserAudio("Firefox.exe", 2100, out _));
            Assert.IsFalse(selection.RetainPlayingBrowserAudio("Chrome.exe", 4100, out silent));
            Assert.IsFalse(silent, "A prolonged failure retires the owner without declaring a confirmed mute.");
            Assert.IsFalse(holder.IsCompleted);
        }
        finally
        {
            release.Set();
            holder.GetAwaiter().GetResult();
        }
    }

    [STATestMethod]
    [DataRow("playing", true, false)]
    [DataRow("other", false, true)]
    [DataRow("muted", false, true)]
    [DataRow("partial", true, false)]
    [DataRow("denied", false, false)]
    public void Bug1417_AudioScanDistinguishesTheSelectedTabFromOtherOutput(string state, bool keep, bool quiet)
    {
        using var selection = Shell<MediaSessionSelectionService>();
        Set(selection, "_timer", new DispatcherTimer());
        Set(selection, "<SelectedSourceId>k__BackingField", "Chrome.exe");
        var result = new ApplicationVolumeService.ProcessActivity
        {
            Complete = state != "partial", AccessDenied = state == "denied"
        };
        if (state is "playing" or "other" or "partial") result.Add(state == "playing" ? "Chrome" : "cloudmusic");
        if (state == "partial")
        {
            Assert.IsTrue(result.Check("cloudmusic"));
            Assert.IsNull(result.Check("Chrome"));
        }
        using var probe = new PlayerPresenceProbe<IReadOnlyCollection<string>>(Dispatcher.CurrentDispatcher, () => result);
        Set(selection, "_audioProbe", probe);
        var ready = new TaskCompletionSource<bool>();
        probe.Read(() => ready.TrySetResult(true));
        Assert.IsTrue(TestTrayDocking.Pump(ready.Task));
        Assert.AreEqual(keep, selection.RetainPlayingBrowserAudio("Chrome.exe", 10, out var silent));
        Assert.AreEqual(quiet, silent);
    }

    [STATestMethod]
    public void Bug1411_ReleasedAutoTabCanRecoverWithoutAnotherSmtcEventButNeverPollsWhileUnselected()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings { SmtcSourceFilter = new(false, [], true, true) };
            VerifyTabRecheck();
        }
        finally { SettingsManager.Current = saved; }
    }

    private static void VerifyTabRecheck()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        using var catalog = new MediaSessionCatalog();
        Set(selection, "_catalog", catalog);
        Set(selection, "_timer", new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) });
        int scans = 0, ready = 0;
        using var probe = new PlayerPresenceProbe<IReadOnlyCollection<string>>(Dispatcher.CurrentDispatcher,
            () => Interlocked.Increment(ref scans) < 3 ? [] : ["Chrome"]);
        Set(selection, "_audioProbe", probe);
        selection.AudioPresenceReady += () => ready++;
        void AwaitScan(int expected)
        {
            var frame = new DispatcherFrame();
            var end = DateTime.UtcNow.AddSeconds(3);
            var check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            check.Tick += (_, _) => frame.Continue = ready < expected && DateTime.UtcNow < end;
            check.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { check.Stop(); }
            Assert.AreEqual(expected, ready);
        }
        probe.Read(() => ready++);
        AwaitScan(1);
        Assert.AreEqual(0, probe.Read(null)?.Count);
        Invoke(selection, "StartBrowserCheck", "Chrome.exe");
        var timer = (DispatcherTimer)typeof(MediaSessionSelectionService).GetField("_browserCheck", Members)!
            .GetValue(selection)!;
        Assert.AreEqual(TimeSpan.FromMilliseconds(1900), selection.BrowserRecheckDelay);
        AwaitScan(3);
        CollectionAssert.AreEqual(new[] { "Chrome" }, probe.Read(null)!.ToArray());
        Assert.AreEqual(3, scans);
        Assert.IsFalse(timer.IsEnabled);
        Assert.AreEqual(TimeSpan.Zero, selection.BrowserRecheckDelay);
        Assert.IsNull(selection.SelectedKey, "The audio probe cannot grant selection.");
        Invoke(selection, "StartBrowserCheck", "Chrome.exe");
        Set(selection, "_pendingAutoSwitchKey", "started");
        Invoke(selection, "OnBrowserCheck", timer, EventArgs.Empty);
        Assert.IsFalse(timer.IsEnabled);
        Assert.IsFalse(probe.IsPending);
        selection.ClearSelection();
        Invoke(selection, "StartBrowserCheck", "Chrome.exe");
        selection.Resolve([], allowOtherMediaSources: true, followBrowserWhenIdle: false);
        Assert.IsFalse(timer.IsEnabled);
        Invoke(selection, "StartBrowserCheck", "Chrome.exe");
        SettingsManager.Current.SmtcSourceFilter = new(true, ["QQMusic.exe"], true, true);
        Invoke(selection, "OnBrowserCheck", timer, EventArgs.Empty);
        Assert.IsFalse(timer.IsEnabled);
        Assert.IsFalse(probe.IsPending);
        foreach (var level in new[] { MemoryPruneLevel.DisplayOff, MemoryPruneLevel.Suspended })
        {
            selection.Prune(MemoryPruneLevel.None);
            Invoke(selection, "StartBrowserCheck", "Chrome.exe");
            Assert.IsTrue(timer.IsEnabled);
            selection.Prune(level);
            Assert.IsFalse(timer.IsEnabled);
        }
    }

    [STATestMethod]
    public void Bug938_AppleTitleGapTemporarilyAcceleratesTheExistingWatchdogOnlyOnce()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        using var catalog = new MediaSessionCatalog();
        var service = Create(selection);
        var timer = new DispatcherTimer();
        var system = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        Set(service, "_appleSnapshotTimer", timer);
        Set(service, "_systemResyncTimer", system);
        Set(service, "_catalog", catalog);
        Set(selection, "<SelectedSourceId>k__BackingField", AppleMusicTimeline.SourceId);
        var gap = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Title = " ", SourceId = AppleMusicTimeline.SourceId
        };
        void Publish(MediaSnapshot snapshot)
        {
            Set(service, "_lastResolvedSnapshot", snapshot);
            Invoke(service, "UpdateAppleSnapshotTimer", snapshot);
        }
        try
        {
            foreach (var delay in new[] { 1200, 3000, 6000 })
            {
                for (var i = 0; i < 10; i++) Publish(gap);
                Assert.IsTrue(timer.IsEnabled);
                Assert.AreEqual(TimeSpan.FromMilliseconds(delay), timer.Interval);
                Invoke(service, "OnAppleSnapshotTick", timer, EventArgs.Empty);
            }
            for (var i = 0; i < 100; i++) Publish(gap);
            Assert.IsTrue(timer.Interval >= TimeSpan.FromSeconds(12));
            Publish(gap with { Title = "Song" });
            Publish(gap);
            Assert.AreEqual(TimeSpan.FromMilliseconds(1200), timer.Interval);
            Publish(gap with { IsPlaying = false });
            Assert.IsTrue(timer.Interval >= TimeSpan.FromSeconds(20));
            system.Start();
            Publish(gap);
            system.Stop();
            Publish(gap);
            Assert.IsTrue(timer.Interval >= TimeSpan.FromSeconds(12));
            Publish(gap with { SourceId = "MSEdge._/music.apple.com" });
            Assert.IsFalse(timer.IsEnabled);
        }
        finally { timer.Stop(); system.Stop(); }
    }

    [STATestMethod]
    public void Bug633_ManualStandaloneSelectionAndPlayingNativeSessionRejectBrowserDiscovery()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        var media = Create(selection);
        using var web = new YouTubeMusicWebProvider();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var probe = new BrowserPlaybackProbe(Dispatcher.CurrentDispatcher, () => 0,
            () => new HashSet<string> { "chrome" }, () => started.TrySetResult(true));
        Set(media, "_browserProbe", probe);
        // Default filtering can leave an empty eligible list even while a
        // standalone player is explicitly selected. Do not enumerate providers.
        Set(media, "_selectedProviderKey", LxMusicMediaProvider.LxMusicProviderKey);
        Invoke(media, "DiscoverPlayingBrowsers", (object)Array.Empty<MediaSession>());
        Assert.IsTrue(web.CanDiscover);
        Assert.IsFalse(started.Task.IsCompleted);
        Set(media, "_selectedProviderKey", null!);
        Set(media, "_sourceProviders", new IMediaSourceProvider[] { web });
        Invoke(media, "DiscoverPlayingBrowsers", (object)Array.Empty<MediaSession>());
        Assert.IsTrue(TestTrayDocking.Pump(started.Task.WaitAsync(TimeSpan.FromSeconds(2))));
        // No catalog is installed. Both superseding selections must short-circuit
        // before accessing any session, starting UIA or entering cooldown.
        Set(media, "_selectedProviderKey", LxMusicMediaProvider.LxMusicProviderKey);
        Invoke(media, "OnBrowserPlaybackReady");
        Set(media, "_selectedProviderKey", null!);
        Set(selection, "<SelectedKey>k__BackingField", "cloudmusic.exe");
        Set(media, "_sessionSnapshot", MediaSnapshot.Disconnected with { IsPlaying = true, IsConnected = true });
        Invoke(media, "OnBrowserPlaybackReady");
        Assert.IsTrue(web.CanDiscover);
    }

    private static MediaSessionService Timeline(MediaSessionSelectionService selection, MediaSnapshot track)
    {
        var media = Create(selection);
        var source = track.SourceId;
        Set(media, "_nativeModeSource", source);
        Set(media, "_lastResolvedSnapshot", track);
        Set(media, "<CurrentSnapshot>k__BackingField", track);
        Set(media, "_foobarTimelineTrackKey", $"{source}\u001f{track.Title}\u001f{track.Artist}");
        Set(media, "_sharedLyrics", new SharedLyricsPlayback());
        Set(media, "_seekRequests", new MediaSeekCoordinator());
        Set(media, "_pruneLevel", MemoryPruneLevel.DisplayOff);
        foreach (var timer in new[] { "_appleSnapshotTimer", "_kugouTimelineTimer", "_foobarTimelineTimer" })
            Set(media, timer, new DispatcherTimer());

        return media;
    }

    private static void PublishWithoutPlayerRefresh(MediaSessionService media, MediaSnapshot snapshot)
    {
        // Cancel posted refreshes before the dispatcher can run any player I/O.
        var dispatcher = Dispatcher.CurrentDispatcher;
        void CancelRefresh(object? sender, DispatcherHookEventArgs e)
        {
            if (dispatcher.CheckAccess() && e.Operation.Priority == DispatcherPriority.Normal)
                e.Operation.Abort();
        }
        dispatcher.Hooks.OperationPosted += CancelRefresh;
        try
        {
            Invoke(media, "PreparePublishDisplayLocked", snapshot);
        }
        finally { dispatcher.Hooks.OperationPosted -= CancelRefresh; }
    }

    [STATestMethod]
    public void Bug468_HiddenFoobarRetainsOnlyItsOwnClockThroughRepeatedPolls()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        using var context = new CancellationTokenSource();
        using var access = new SemaphoreSlim(1, 1);
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "foobar2000.exe", IsPlaying = true, Title = "A", PlaybackRate = 1.25
        };
        var media = Timeline(selection, track);
        Set(media, "_publishGate", new object());
        Set(media, "_foobarTimelineContext", context);
        Set(media, "_foobarTimelineAccess", access);
        var read = typeof(MediaSessionService).GetMethod("RefreshFoobarTimelineAsync", Members)!
            .CreateDelegate<Func<bool, Task>>(media);
        var start = DateTimeOffset.UtcNow.AddSeconds(-12);
        FoobarTimelineState anchor;
        using (var hidden = new System.Windows.Interop.HwndSource(
            new System.Windows.Interop.HwndSourceParameters("Melos foobar hidden test")
                { WindowStyle = 0, Width = 1, Height = 1 }))
        {
            anchor = new FoobarTimelineState(42, 300, start, hidden.Handle, Environment.ProcessId);
            Assert.IsTrue(FoobarClientTimeline.IsHiddenPlayerWindow(anchor));
            Assert.IsFalse(FoobarClientTimeline.IsHiddenPlayerWindow(anchor with { ProcessId = Environment.ProcessId + 1 }));
            Assert.IsFalse(FoobarClientTimeline.IsHiddenPlayerWindow(anchor with { Duration = 0 }));
            Set(media, "_foobarTimelineState", anchor);
            Set(media, "_foobarNullReads", 2);
            PublishWithoutPlayerRefresh(media, track);
            for (int i = 0; i < 5; i++)
                Task.Run(() => read(true)).GetAwaiter().GetResult();

            Assert.AreEqual(0, typeof(MediaSessionService).GetField("_foobarNullReads", Members)!.GetValue(media));
            Assert.AreSame(anchor, typeof(MediaSessionService).GetField("_foobarTimelineState", Members)!.GetValue(media));
            Assert.IsFalse(media.CurrentSnapshot!.CanSeek);
            Assert.AreEqual(117d, TaskbarExperiencePolicy.GetPosition(media.CurrentSnapshot, start.AddSeconds(60)));
            Assert.AreEqual(300d, TaskbarExperiencePolicy.GetPosition(media.CurrentSnapshot, start.AddMinutes(5)));

            PublishWithoutPlayerRefresh(media, track with { IsPlaying = false });
            var paused = media.CurrentSnapshot!;
            Assert.AreEqual(42 + (paused.TimelineUpdatedAt - start).TotalSeconds * 1.25,
                TaskbarExperiencePolicy.GetPosition(paused, start.AddMinutes(1)), 0.001);
        }
        Assert.IsFalse(FoobarClientTimeline.IsHiddenPlayerWindow(anchor));
        PublishWithoutPlayerRefresh(media, track with { Title = "B" });
        using var next = (CancellationTokenSource?)typeof(MediaSessionService).GetField("_foobarTimelineContext", Members)!.GetValue(media);
        Assert.AreEqual(0d, media.CurrentSnapshot!.Duration);
        Assert.IsNull(typeof(MediaSessionService).GetField("_foobarTimelineState", Members)!.GetValue(media));
    }

    [STATestMethod]
    public void Bug469_ManualBrowserKeepsItsChoiceLongerThanTheOldSong()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        var media = Create(selection);
        Set(selection, "<SelectedKey>k__BackingField", "MSEdge");
        Set(selection, "<SelectedSourceId>k__BackingField", "MSEdge");
        Set(selection, "<IsManualSelection>k__BackingField", true);
        Assert.IsNull(selection.Resolve([], true));
        Assert.IsTrue(selection.MatchesMissingBrowserSource("MSEdge.Profile"));
        Assert.IsFalse(selection.MatchesMissingBrowserSource("Firefox"));
        Assert.IsFalse(selection.MissingBrowserDisplayExpired);
        Set(selection, "_missingSessionSinceUtc", DateTime.UtcNow.AddSeconds(-8));
        Assert.IsNull(selection.Resolve([], true));
        Assert.IsTrue(selection.MissingBrowserDisplayExpired);
        Assert.IsTrue(selection.MatchesMissingBrowserSource("msedge"));
        Assert.IsFalse(selection.MatchesMissingBrowserSource("MSEdge.Profile"));
        Assert.IsTrue(media.HasManualSelection);
        Set(selection, "_missingSessionSinceUtc", DateTime.UtcNow.AddSeconds(-16));
        Assert.IsFalse(selection.TryHoldMissingSession());
        Assert.IsFalse(selection.MatchesMissingBrowserSource("MSEdge"));
        selection.ClearSelection();
        Assert.IsFalse(media.HasManualSelection);
        Assert.IsFalse(selection.MissingBrowserDisplayExpired);

        Set(selection, "<SelectedSourceId>k__BackingField", "MSEdge");
        Set(selection, "_missingSessionSinceUtc", DateTime.UtcNow.AddSeconds(-4));
        Assert.IsFalse(selection.TryHoldMissingSession(), "Automatic selections get no extended wait.");
        Set(selection, "<SelectedSourceId>k__BackingField", "Spotify.exe");
        Set(selection, "<IsManualSelection>k__BackingField", true);
        Assert.IsFalse(selection.TryHoldMissingSession());
    }

    [STATestMethod]
    public void Bug483_ManualBrowserOnlyRescansOnceAfterAUniqueUnlistedSourceReturns()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        _ = Create(selection);
        void Hold(bool manual)
        {
            Set(selection, "<SelectedKey>k__BackingField", "MSEdge");
            Set(selection, "<SelectedSourceId>k__BackingField", "MSEdge");
            Set(selection, "<IsManualSelection>k__BackingField", manual);
            Assert.IsTrue(selection.TryHoldMissingSession());
        }
        bool Unexpected(string id) => throw new AssertFailedException($"Unexpected Windows read for {id}");

        Assert.IsFalse(selection.TryReserveBrowserRescan(Unexpected));
        Hold(false);
        Assert.IsFalse(selection.TryReserveBrowserRescan(Unexpected));
        selection.ClearSelection();

        Hold(true);
        Assert.IsFalse(selection.TryReserveBrowserRescan(_ => false));
        Assert.IsTrue(selection.TryReserveBrowserRescan(id => id == "MSEdge"));
        Assert.IsTrue(selection.IsBrowserReconnectPending);
        Assert.IsFalse(selection.TryReserveBrowserRescan(Unexpected));

        selection.ClearSelection();
        Hold(true);
        Set(selection, "_missingSessionSinceUtc", DateTime.UtcNow.AddSeconds(-16));
        Assert.IsFalse(selection.TryReserveBrowserRescan(Unexpected));
        selection.ClearSelection();
        Hold(true);
        Assert.IsTrue(selection.TryReserveBrowserRescan(_ => true));
    }

    [STATestMethod]
    public void Bug482_BrowserReconnectDoesNotControlADifferentTabWithTheOldKey()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        var media = Create(selection);
        Set(media, "_qqOwner", new QQMusicProcessRecovery());
        Set(selection, "<SelectedKey>k__BackingField", "MSEdge");
        Set(selection, "<SelectedSourceId>k__BackingField", "MSEdge");
        Set(selection, "<IsManualSelection>k__BackingField", true);
        Assert.IsTrue(selection.TryHoldMissingSession());

        // No catalog is installed: a command during the gap must return before
        // looking up a new tab by the old key, even just after timeout but before refresh.
        var tryGet = typeof(MediaSessionService).GetMethod("TryGetSelectedControlSession", Members)!;
        foreach (var age in new[] { 1, 8, 16 })
        {
            Set(selection, "_missingSessionSinceUtc", DateTime.UtcNow.AddSeconds(-age));
            object?[] arguments = [null];
            Assert.IsFalse((bool)tryGet.Invoke(media, arguments)!);
            Assert.IsNull(arguments[0]);
            Assert.AreEqual("MSEdge", selection.SelectedKey);
            Assert.IsTrue(media.HasManualSelection);
        }
    }

    [STATestMethod]
    public void Bug482_BrowserReconnectRequiresAnUnambiguousNativeSession()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        _ = Create(selection);
        Set(selection, "<SelectedKey>k__BackingField", "MSEdge");
        Set(selection, "<SelectedSourceId>k__BackingField", "MSEdge");
        Set(selection, "<IsManualSelection>k__BackingField", true);
        Assert.IsTrue(selection.TryHoldMissingSession());

        // The catalog counts matching native sessions before choosing one, including
        // video tabs that would not appear as playable songs in the filtered dictionary.
        int CountPeers(string candidate, params string[] ids) =>
            ids.Count(id => selection.IsBrowserReconnectPeer(candidate, id));

        Assert.AreEqual(2, CountPeers("MSEdge", "MSEdge", "msedge", "Spotify.exe"));
        Assert.AreEqual(1, CountPeers("MSEdge", "MSEdge", "MSEdge.Profile", "Firefox"));
        Assert.AreEqual(0, CountPeers("MSEdge", "MSEdge.Profile", "Firefox"));
        Assert.AreEqual(2, CountPeers("MSEdge.Profile", "MSEdge", "MSEdge.Profile"));
        Assert.AreEqual(1, CountPeers("MSEdge.Profile", "MSEdge.Profile", "Spotify.exe"));
    }

    [STATestMethod]
    public void Bug469_DisconnectClearsStaleWebPlaybackWithoutClearingTheManualChoice()
    {
        using var catalog = new MediaSessionCatalog();
        using var selection = Shell<MediaSessionSelectionService>();
        using var monitor = new QQMusicPlaybackMonitor(() => throw new AssertFailedException("Unexpected native read"));
        var (media, _, _, _, _) = CreatePair(catalog, selection, monitor);
        var builder = new MediaSnapshotBuilder(new LyricsService([]));
        try
        {
            var stale = MediaSnapshot.Disconnected with { SourceId = "MSEdge", Title = "Old", IsPlaying = true, IsConnected = true };
            Set(media, "_snapshotBuilder", builder);
            Set(media, "_sourceSnapshots", new Dictionary<IMediaSourceProvider, MediaSnapshot?>());
            Set(media, "_qqPlaybackTimer", new DispatcherTimer());
            Set(media, "_sessionSnapshot", stale);
            PublishWithoutPlayerRefresh(media, stale);
            Set(selection, "<SelectedKey>k__BackingField", stale.SourceId);
            Set(selection, "<SelectedSourceId>k__BackingField", stale.SourceId);
            Set(selection, "<IsManualSelection>k__BackingField", true);
            Assert.IsTrue(selection.TryHoldMissingSession());
            Invoke(media, "ClearExpiredBrowserDisplay");
            Assert.AreSame(stale, media.CurrentSnapshot);
            Set(selection, "_missingSessionSinceUtc", DateTime.UtcNow.AddSeconds(-6));
            Invoke(media, "ClearExpiredBrowserDisplay");
            Assert.IsFalse(media.CurrentSnapshot!.IsConnected);
            Assert.IsTrue(selection.MatchesMissingBrowserSource(stale.SourceId));
            Assert.IsTrue(media.HasManualSelection);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void Bug471_ClosedSessionDoesNotClaimPlayback()
    {
        var closed = Shell<MediaSession>();
        Assert.IsFalse(MediaSessionGuard.ReportsPlaying(closed));
    }

    private static MediaSession NewTab(string id) => new(id, Shell<GlobalSystemMediaTransportControlsSession>());

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug623_UnknownPlaybackCanRecoverOnceWithoutOverwritingAnExplicitPause(bool paused)
    {
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var session = NewTab("Chrome");
        var ready = new TaskCompletionSource<bool>();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int reads = 0;
        var playback = new SessionOptionPlayback(_ =>
        {
            if (ui.CheckAccess()) return null;
            Interlocked.Increment(ref reads);
            started.Set();
            release.Wait(TimeSpan.FromSeconds(4));
            return true;
        }, _ => DateTimeOffset.UtcNow);
        void Recovered(MediaSession tab) => ready.TrySetResult(ui.CheckAccess() && ReferenceEquals(session, tab));
        try
        {
            playback.Publish(session, null, Recovered);
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(1)));
            for (var i = 0; i < 20; i++)
            {
                playback.Publish(session, null, Recovered);
                Assert.AreEqual((false, false), playback.Read(session, DateTimeOffset.UtcNow));
            }
            if (paused) playback.Publish(session, false, Recovered);
        }
        finally { release.Set(); }
        if (paused)
        {
            var another = NewTab("Chrome");
            playback.Publish(another, null, _ => ready.TrySetResult(true));
        }
        Assert.IsTrue(TestTrayDocking.Pump(ready.Task.WaitAsync(TimeSpan.FromSeconds(3))));
        Assert.AreEqual((!paused, !paused), playback.Read(session, DateTimeOffset.UtcNow));
        Assert.AreEqual(paused ? 2 : 1, reads);
    }

    [STATestMethod]
    public void Bug623_PanelAndTitleCallbacksReuseOnlyTheLiveWrappersPlayback()
    {
        const string id = "Chrome";
        var original = SettingsManager.Current;
        using var catalog = new MediaSessionCatalog();
        using var selection = Shell<MediaSessionSelectionService>();
        using var monitor = new QQMusicPlaybackMonitor(() => throw new AssertFailedException("Unexpected native read"));
        var (media, local, _, first, _) = CreatePair(catalog, selection, monitor);
        var tab = NewTab(id);
        var sessions = new[] { tab };
        var manager = new NativeSessionDirectory();
        Set(manager, "_sessions", sessions);
        Set(catalog, "_mediaManager", manager);
        var metadata = new ConditionalWeakTable<MediaSession, SessionMetadataRead<GlobalSystemMediaTransportControlsSessionMediaProperties>>();
        Set(media, "_sessionMetadata", metadata);
        int stateReads = 0, clockReads = 0;
        bool publishing = true;
        var playback = new SessionOptionPlayback(_ =>
        {
            Assert.IsTrue(publishing, "The panel must not read the player even at Background priority.");
            stateReads++;
            return true;
        }, _ =>
        {
            Assert.IsTrue(publishing, "Title completion must not read the browser clock.");
            clockReads++;
            return DateTimeOffset.UtcNow;
        });
        Set(media, "_optionPlayback", playback);
        try
        {
            SettingsManager.Replace(new AppSettings { SmtcSourceFilter = new(false, [], true) });
            Assert.IsTrue(selection.Select(id, [tab]));
            var displayed = first with { SourceId = id, Title = "Now" };
            Set(media, "_snapshotSession", tab);
            Set(media, "_sessionSnapshot", displayed);
            Set(media, "<CurrentSnapshot>k__BackingField", displayed);
            Invoke(media, "PublishSessions", (object)new[] { tab });
            publishing = false;
            MediaSessionOption Read(Action? ready = null) =>
                media.GetSelectableSessionsSnapshot(titlesReady: ready).Single(s => s.SourceId == id);
            var initial = Read();
            Assert.IsTrue(initial.IsSelected && initial.IsClaimedPlaying && initial.IsPlaying);
            Assert.AreEqual("Now", initial.TrackTitle);
            Assert.IsTrue(media.IsAnyPlaybackActive);
            Set(media, "_optionsSampledAt", System.Diagnostics.Stopwatch.GetTimestamp() - System.Diagnostics.Stopwatch.Frequency * 60);
            Assert.IsFalse(media.IsAnyPlaybackActive, "A missed pause event must allow the periodic background check.");
            Assert.AreEqual((true, false), playback.Read(tab, DateTimeOffset.UtcNow.AddMinutes(1)));
            Set(media, "<CurrentSnapshot>k__BackingField", displayed with { Title = "Next" });
            for (int i = 0; i < 32; i++)
            {
                var current = Read();
                Assert.IsTrue(current.IsPlaying);
                Assert.AreEqual("Next", current.TrackTitle);
            }
            playback.NoteTimeline(tab, null);
            var stale = Read();
            Assert.IsTrue(stale.IsClaimedPlaying && !stale.IsPlaying);

            // A replacement with the same AUMId cannot inherit the previous song, claim or clock.
            var replacement = sessions[0] = NewTab(id);
            var pending = metadata.GetOrCreateValue(replacement);
            Assert.IsTrue(pending.TryBeginRead(false, DateTimeOffset.UtcNow, out var revision));
            int callbacks = 0;
            void TitlesReady()
            {
                callbacks++;
                Assert.IsFalse(Read().IsClaimedPlaying);
            }
            var next = Read(TitlesReady);
            Assert.IsFalse(next.IsPlaying || next.IsClaimedPlaying);
            Assert.AreEqual(string.Empty, next.TrackTitle);
            Assert.IsTrue(pending.TryComplete(revision, null, DateTimeOffset.UtcNow));
            pending.NotifyTitleReaders();
            Assert.AreEqual(1, callbacks);
            Assert.AreEqual(1, stateReads);
            Assert.AreEqual(1, clockReads);
            SettingsManager.Replace(new AppSettings());
            Assert.IsFalse(media.GetSelectableSessionsSnapshot().Any(s => s.SourceId == id));
            media.SelectSession(local.ProviderKey);
            Assert.AreEqual(first.SourceId, media.GetSelectableSessionsSnapshot().Single(s => s.IsSelected).SourceId);
        }
        finally { SettingsManager.Replace(original); }
    }

    [STATestMethod]
    public void Bug623_CompletedMenuReadFollowsASelectionMadeDuringTheReadAndPreservesNativeRefreshes()
    {
        var original = SettingsManager.Current;
        using var catalog = new MediaSessionCatalog();
        using var selection = Shell<MediaSessionSelectionService>();
        using var monitor = new QQMusicPlaybackMonitor(() => throw new AssertFailedException("Unexpected native read"));
        var (media, _, _, _, _) = CreatePair(catalog, selection, monitor);
        var tab = NewTab("Spotify.exe");
        var manager = new NativeSessionDirectory();
        Set(manager, "_sessions", new[] { tab });
        Set(catalog, "_mediaManager", manager);
        Set(media, "_sessionMetadata", new ConditionalWeakTable<MediaSession, SessionMetadataRead<GlobalSystemMediaTransportControlsSessionMediaProperties>>());
        Set(media, "_optionPlayback", new SessionOptionPlayback(
            _ => throw new AssertFailedException("Repeated playback query"),
            _ => throw new AssertFailedException("Repeated timeline query")));
        Set(media, "_pendingRefresh", 0);
        var pending = typeof(MediaSessionService).GetField("_pendingRefresh", Members)!;
        void Completed(bool menu) => Invoke(media, "RefreshAfterMetadata", tab, menu, ("Old", "", ""), ("New", "", ""), false);
        var posted = new List<DispatcherOperation>();
        void Capture(object? sender, DispatcherHookEventArgs e) => posted.Add(e.Operation);
        var ui = Dispatcher.CurrentDispatcher;
        try
        {
            SettingsManager.Replace(new AppSettings());
            ui.Hooks.OperationPosted += Capture;
            Completed(menu: true);
            Assert.AreEqual(0, pending.GetValue(media));
            Assert.IsTrue(media.CurrentSessionOptions.Any(option => option.SourceId == tab.Id));
            Assert.IsTrue(selection.Select(tab.Id, [tab]));
            Completed(menu: true);
            Assert.AreEqual(1, pending.GetValue(media), "The newly selected player needs its snapshot.");
            selection.ClearSelection();
            Completed(menu: false);
            Assert.AreEqual(2, pending.GetValue(media), "A native change must still run normal source selection.");
            Assert.AreEqual(1, posted.Count, "The native change should upgrade the pending refresh in place.");
        }
        finally
        {
            ui.Hooks.OperationPosted -= Capture;
            foreach (var operation in posted) operation.Abort();
            SettingsManager.Replace(original);
        }
    }

    [STATestMethod]
    [DataRow("kugou.exe")]
    [DataRow("foobar2000.exe")]
    public void Bug018_PauseSettlesTheClockAndResumeExcludesThePausedInterval(string source)
    {
        using var selection = Shell<MediaSessionSelectionService>();
        var track = MediaSnapshot.Disconnected with { SourceId = source, Title = "A", IsConnected = true, IsPlaying = true };
        var media = Timeline(selection, track);
        void Seed(double position, DateTimeOffset instant)
        {
            if (source == "kugou.exe")
                Set(media, "_kugouState", new KugouClientState(position, 300, instant, MediaRepeatMode.Unavailable));
            else
                Set(media, "_foobarTimelineState", new FoobarTimelineState(position, 300, instant));
        }

        var origin = DateTimeOffset.UtcNow.AddSeconds(-12);
        Seed(30, origin);
        PublishWithoutPlayerRefresh(media, track with { IsPlaying = false });
        var paused = media.CurrentSnapshot!;
        Assert.IsFalse(paused.IsPlaying);
        Assert.IsTrue(paused.TimelineUpdatedAt > origin);
        Assert.AreEqual(30 + (paused.TimelineUpdatedAt - origin).TotalSeconds, paused.Position, 0.001);

        Seed(paused.Position, DateTimeOffset.UtcNow.AddMinutes(-3));
        var resumedAt = DateTimeOffset.UtcNow;
        PublishWithoutPlayerRefresh(media, track);
        var resumed = media.CurrentSnapshot!;
        Assert.IsTrue(resumed.IsPlaying);
        Assert.AreEqual(paused.Position, resumed.Position, 0.001);
        Assert.IsTrue(resumed.TimelineUpdatedAt >= resumedAt);
    }

    [STATestMethod]
    public async Task Bug019_TwoUnreadableKugouSamplesKeepTheClockAndTheThirdClearsIt()
    {
        // No catalog connection and no title. No native player read can start.
        using var catalog = new MediaSessionCatalog();
        using var selection = Shell<MediaSessionSelectionService>();
        using var context = new CancellationTokenSource();
        var track = MediaSnapshot.Disconnected with { SourceId = "kugou.exe", IsConnected = true, Title = "" };
        var media = Timeline(selection, track);
        Set(media, "_catalog", catalog);
        Set(media, "_publishGate", new object());
        Set(media, "_sourceProviders", Array.Empty<IMediaSourceProvider>());
        Set(media, "_kugouContext", context);
        Set(media, "_kugouState", new KugouClientState(42, 300, DateTimeOffset.UtcNow, MediaRepeatMode.Unavailable));
        Invoke(media, "PreparePublishDisplayLocked", track);
        var read = typeof(MediaSessionService).GetMethod("ReadKugouStateAsync", Members)!
            .CreateDelegate<Func<MediaSnapshot, CancellationToken, Task>>(media);

        var misses = typeof(MediaSessionService).GetField("_kugouNullReads", Members)!;
        for (int i = 1; i <= 2; i++)
        {
            await read(track, default);
            Assert.AreEqual(i, misses.GetValue(media));
            Assert.AreEqual(42d, media.CurrentSnapshot!.Position);
            Assert.AreEqual(300d, media.CurrentSnapshot.Duration);
        }
        await read(track, default);
        Assert.AreEqual(0d, media.CurrentSnapshot!.Duration);
        Assert.AreEqual(0, misses.GetValue(media));
    }

    [STATestMethod]
    [DataRow("kugou.exe", "_kugouNullReads", "_kugouContext")]
    [DataRow("foobar2000.exe", "_foobarNullReads", "_foobarTimelineContext")]
    public void Bug019_NewTrackDoesNotInheritThePreviousNullReadCount(string source, string counter, string token)
    {
        using var selection = Shell<MediaSessionSelectionService>();
        var track = MediaSnapshot.Disconnected with { SourceId = source, Title = "A", IsConnected = true };
        var media = Timeline(selection, track);
        Set(media, counter, 2);
        PublishWithoutPlayerRefresh(media, track with { Title = "B" });
        using var context = (CancellationTokenSource?)typeof(MediaSessionService).GetField(token, Members)!.GetValue(media);
        Assert.AreEqual("B", media.CurrentSnapshot!.Title);
        Assert.AreEqual(0, typeof(MediaSessionService).GetField(counter, Members)!.GetValue(media));
    }

    [STATestMethod]
    public void Bug030_DisconnectedManualWebTabReleasesTheNextAutomaticSource()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        var media = Create(selection);
        var web = Shell<YouTubeMusicWebProvider>();
        Set(web, "_timer", new DispatcherTimer());
        var local = new Source(AimpMediaProvider.AimpSourceId);
        var playing = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = local.PrimarySourceId, IsPlaying = true };
        Set(media, "_selectedProviderKey", web.ProviderKey);
        Set(media, "_sourceProviders", new IMediaSourceProvider[] { web, local });
        Set(media, "_sourceSnapshots", new Dictionary<IMediaSourceProvider, MediaSnapshot?>
        {
            [web] = MediaSnapshot.Disconnected, [local] = playing
        });
        var resolve = typeof(MediaSessionService).GetMethod("ResolveSnapshot", Members)!;
        var original = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings());
            Assert.IsTrue(media.HasManualSelection);
            Assert.AreSame(playing, resolve.Invoke(media, [MediaSnapshot.Disconnected]));
            Assert.IsFalse(media.HasManualSelection);
        }
        finally { SettingsManager.Replace(original); }
    }

    [STATestMethod]
    public void Bug330_OneCatalogPassAndOneSignalPerLiveWrapperCanRunAboveDeferredInput()
    {
        using var selection = Shell<MediaSessionSelectionService>();
        var media = Create(selection);
        var catalog = Shell<MediaSessionCatalog>();
        Set(media, "_catalog", catalog);
        Set(media, "_pendingRefresh", 0);
        Set(media, "_sessionMetadata", Activator.CreateInstance(
            typeof(MediaSessionService).GetField("_sessionMetadata", Members)!.FieldType)!);
        var a = Shell<MediaSession>();
        var b = Shell<MediaSession>();
        var posted = new List<DispatcherOperation>();
        void Capture(object? sender, DispatcherHookEventArgs e) => posted.Add(e.Operation);
        var dispatcher = Dispatcher.CurrentDispatcher;
        dispatcher.Hooks.OperationPosted += Capture;
        try
        {
            Invoke(media, "QueueRefresh", false);
            Invoke(media, "QueueRefresh", true);
            Invoke(media, "QueueRefresh", false);
            Assert.AreEqual(2, typeof(MediaSessionService).GetField("_pendingRefresh", Members)!.GetValue(media));
            Assert.AreEqual(1, posted.Count);
            for (int i = 0; i < 50; i++)
            {
                Invoke(media, "OnAnyMediaPropertyChanged", a);
                Invoke(media, "OnAnyMediaPropertyChanged", b);
            }
            Assert.AreEqual(3, posted.Count);
            Set(catalog, "_connectionVersion", 1);
            Invoke(media, "OnAnyMediaPropertyChanged", a);
            Assert.AreEqual(4, posted.Count);
            Assert.IsTrue(posted.All(op => op.Priority == DispatcherPriority.Loaded));
        }
        finally
        {
            dispatcher.Hooks.OperationPosted -= Capture;
            foreach (var op in posted) op.Abort();
        }
    }

    [STATestMethod]
    [DataRow(LxMusicMediaProvider.LxMusicSourceId, "lx-music", true)]
    [DataRow("cloudmusic.exe", "cloudmusic", false)]
    [DataRow("Chrome", "Chrome", false)]
    [DataRow("MSEdge._crx_mlagnjgnlogjknoojlbndlaohlggdfip", "Spotify.exe", false)]
    public void Bug283_AnAllowedManualChoiceStaysPinnedUntilItsPermissionIsRemoved(string source, string alias, bool standalone)
    {
        var original = SettingsManager.Current;
        using var selection = Shell<MediaSessionSelectionService>();
        var media = Create(selection);
        try
        {
            SettingsManager.Replace(new AppSettings());
            bool browser = MediaSourceKindPolicy.IsBrowser(source);
            if (standalone)
            {
                Set(media, "_selectedProviderKey", LxMusicMediaProvider.LxMusicProviderKey);
                Set(media, "<CurrentSnapshot>k__BackingField", MediaSnapshot.Disconnected with { SourceId = source, IsConnected = true });
            }
            else
            {
                Set(selection, "<SelectedKey>k__BackingField", source);
                Set(selection, "<SelectedSourceId>k__BackingField", source);
                Set(selection, "<IsManualSelection>k__BackingField", true);
                if (browser) Assert.IsTrue(selection.TryHoldMissingSession());
            }

            void Apply(SmtcSourceFilterSettings filter)
            {
                SettingsManager.SetSmtcSourceFilterSettings(filter);
                Invoke(media, "OnSettingsChanged", null, new SettingsChangedEventArgs(propertyName: nameof(AppSettings.SmtcSourceFilter)));
            }

            Apply(new(false, ["AIMP.exe"], browser));
            Assert.IsTrue(media.HasManualSelection);
            Apply(new(true, [alias, "AIMP.exe"], browser));
            Assert.IsTrue(media.HasManualSelection);
            Apply(new(true, [alias, "AIMP.exe", "foobar2000"], browser));
            Assert.IsTrue(media.HasManualSelection);
            Invoke(media, "OnSettingsChanged", null, new SettingsChangedEventArgs(SettingsResetScope.DisplayModes));
            Assert.IsTrue(media.HasManualSelection);
            Apply(new(true, browser ? [alias] : ["AIMP.exe"], false));
            Assert.IsFalse(media.HasManualSelection);
            Assert.IsFalse(selection.IsMissingSessionGraceActive);
            Apply(new(true, [alias], true));
            Assert.IsFalse(media.HasManualSelection);
            if (browser) Assert.IsTrue(MediaSourceKindPolicy.IsExcludedFromAutomaticSelection(source, null, true));

            // Resetting media settings is an explicit return to the defaults, even if the player is allowed.
            Set(media, "_selectedProviderKey", LxMusicMediaProvider.LxMusicProviderKey);
            Set(media, "<CurrentSnapshot>k__BackingField", MediaSnapshot.Disconnected with { SourceId = LxMusicMediaProvider.LxMusicSourceId, IsConnected = true });
            SettingsManager.ResetExtraFeatures();
            Invoke(media, "OnSettingsChanged", null, new SettingsChangedEventArgs(SettingsResetScope.ExtraFeatures));
            Assert.IsFalse(media.HasManualSelection);
        }
        finally { SettingsManager.Replace(original); }
    }

    private static (MediaSessionService Media, Source A, Source B, MediaSnapshot First, MediaSnapshot Second) CreatePair(
        MediaSessionCatalog catalog, MediaSessionSelectionService selection, QQMusicPlaybackMonitor monitor)
    {
        var media = Create(selection);
        var a = new Source(AimpMediaProvider.AimpSourceId);
        var b = new Source(LxMusicMediaProvider.LxMusicSourceId);
        var first = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = a.PrimarySourceId, Title = "A" };
        var second = first with { SourceId = b.PrimarySourceId, Title = "B", IsPlaying = true };
        // Seed the two discoveries, avoiding all process lookup, real players, and audio.
        Set(media, "_catalog", catalog);
        Set(media, "_publishGate", new object());
        Set(media, "_sourceProviders", new IMediaSourceProvider[] { a, b });
        Set(media, "_sourceSnapshots", new Dictionary<IMediaSourceProvider, MediaSnapshot?> { [a] = first });
        Set(media, "_uniqueSystemProviders", new HashSet<IMediaSourceProvider>());
        Set(media, "_lastDiscoveredSourceIds", new[] { first.SourceId, second.SourceId });
        Set(media, "_lastSessionOptions", Array.Empty<MediaSessionOption>());
        Set(media, "_sessionSnapshot", MediaSnapshot.Disconnected);
        Set(media, "_lastResolvedSnapshot", MediaSnapshot.Disconnected);
        Set(media, "_lastSnapshot", MediaSnapshot.Disconnected);
        Set(media, "_sharedLyrics", new SharedLyricsPlayback());
        Set(media, "_seekRequests", new MediaSeekCoordinator());
        Set(media, "_playbackExpectation", new MediaPlaybackExpectation());
        Set(media, "_qqOwner", new QQMusicProcessRecovery());
        Set(media, "_qqTrackPreview", new QQMusicTrackPreview());
        Set(media, "_qqPlayback", monitor);
        Set(media, "_snapshotBuilder", Shell<MediaSnapshotBuilder>());
        foreach (var timer in new[] { "_systemResyncTimer", "_qqPlaybackTimer", "_appleSnapshotTimer", "_kugouTimelineTimer", "_foobarTimelineTimer" })
            Set(media, timer, new DispatcherTimer());
        return (media, a, b, first, second);
    }

    [STATestMethod]
    [DataRow(120)]
    [DataRow(-120)]
    public async Task Bug295_WheelingBackToTheCurrentSourceDoesNotPinItOrClaimASwitch(int delta)
    {
        var original = SettingsManager.Current;
        using var catalog = new MediaSessionCatalog();
        catalog.Dispose();
        using var selection = Shell<MediaSessionSelectionService>();
        using var monitor = new QQMusicPlaybackMonitor(() => throw new AssertFailedException("Unexpected native read"));
        var (media, a, b, first, second) = CreatePair(catalog, selection, monitor);
        try
        {
            SettingsManager.Replace(new AppSettings
                { Interaction = GlobalInteractionSettings.Default with { PrimaryWheelAction = WheelAction.SwitchMediaSource } });
            var router = new GlobalInteractionRouter(media, null!);
            Task<WheelTooltipResult?> Roll(int steps) => router.ExecuteWheelAsync(delta * steps, false, false, false);

            Invoke(media, "OnSourceSnapshotChanged", b, second);
            Assert.AreEqual(second.SourceId, media.CurrentSnapshot!.SourceId);
            Assert.IsNull(await Roll(2));
            Assert.IsFalse(media.HasManualSelection);
            Assert.IsNotNull(await Roll(1));
            Assert.AreEqual(first.SourceId, media.CurrentSnapshot.SourceId);
            Assert.IsTrue(media.HasManualSelection);
            Assert.IsNull(await Roll(4));
            Assert.IsTrue(media.HasManualSelection);
            Assert.AreEqual(first.SourceId, media.CurrentSnapshot.SourceId);

            media.ClearManualSelection();
            Set(media, "_lastDiscoveredSourceIds", new[] { first.SourceId });
            Invoke(media, "OnSourceSnapshotChanged", b, null);
            Assert.AreEqual(1, media.CurrentSessionOptions.Count);
            Assert.IsNull(await Roll(1));
            Assert.IsFalse(media.HasManualSelection);

            // Explicit selection, including a lone unselected option, still pins the requested source.
            media.SelectSession(a.ProviderKey);
            Assert.IsTrue(media.HasManualSelection);
            media.ClearManualSelection();
            Set(media, "_lastSessionOptions", new[] { media.CurrentSessionOptions.Single() with { IsSelected = false } });
            Assert.IsNotNull(await Roll(1));
            Assert.IsTrue(media.HasManualSelection);
            media.ClearManualSelection();
            Assert.IsNull(await Roll(1));
            Set(media, "_lastDiscoveredSourceIds", new[] { first.SourceId, second.SourceId });
            Invoke(media, "OnSourceSnapshotChanged", b, second);
            Assert.AreEqual(second.SourceId, media.CurrentSnapshot.SourceId);
            Assert.IsFalse(media.HasManualSelection);
            Assert.AreEqual(0, catalog.ConnectionVersion);
        }
        finally { SettingsManager.Replace(original); }
    }

    [STATestMethod]
    public void IdleBrowserFollowsOnlyWhenAllowedStandalonePlaybackIsIdle()
    {
        var original = SettingsManager.Current;
        using var catalog = new MediaSessionCatalog();
        catalog.Dispose();
        using var selection = Shell<MediaSessionSelectionService>();
        using var monitor = new QQMusicPlaybackMonitor(() => throw new AssertFailedException("Unexpected native read"));
        var (media, _, b, _, track) = CreatePair(catalog, selection, monitor);
        try
        {
            var enabled = new SmtcSourceFilterSettings(false, [], true, true);
            SettingsManager.Replace(new AppSettings { SmtcSourceFilter = enabled });
            Assert.IsTrue(media.MayFollowBrowser(enabled));
            Assert.IsFalse(media.MayFollowBrowser(enabled with { AutoFollowBrowserWhenIdle = false }));
            void Push(MediaSnapshot sample) => Invoke(media, "OnSourceSnapshotChanged", b, sample);
            Push(track);
            Assert.IsFalse(media.MayFollowBrowser(enabled));
            Assert.IsTrue(media.MayFollowBrowser(new(true, ["Chrome.exe"], true, true)));
            Push(track with { IsPlaying = false });
            Assert.IsTrue(media.MayFollowBrowser(enabled));
            var tab = track with { Title = "Tab", SourceId = "Chrome.exe" };
            MediaSnapshot Resolve() => (MediaSnapshot)typeof(MediaSessionService)
                .GetMethod("ResolveSnapshot", Members)!.Invoke(media, [tab])!;
            Assert.AreEqual(tab.SourceId, Resolve().SourceId);
            Push(track);
            Assert.AreEqual(track.SourceId, Resolve().SourceId);
            Push(track with { IsPlaying = false });
            Set(media, "_selectedProviderKey", b.ProviderKey);
            Assert.IsFalse(media.MayFollowBrowser(enabled));
            Assert.AreEqual(track.SourceId, Resolve().SourceId);
        }
        finally { SettingsManager.Replace(original); }
    }

    [STATestMethod]
    public async Task Bug284_TheFirstWheelStepAfterAPausedTrackChangeUsesTheDisplayedPlayer()
    {
        var original = SettingsManager.Current;
        using var catalog = new MediaSessionCatalog();
        catalog.Dispose();
        using var selection = Shell<MediaSessionSelectionService>();
        using var monitor = new QQMusicPlaybackMonitor(() => throw new AssertFailedException("Unexpected native read"));
        var (media, a, b, first, second) = CreatePair(catalog, selection, monitor);
        try
        {
            SettingsManager.Replace(new AppSettings
                { Interaction = GlobalInteractionSettings.Default with { PrimaryWheelAction = WheelAction.SwitchMediaSource } });
            void Push(MediaSnapshot value) => Invoke(media, "OnSourceSnapshotChanged", b, value);
            string Selected() => media.CurrentSessionOptions.Single(s => s.IsSelected).SourceId;
            Push(second);
            Push(second with { IsPlaying = false });
            Assert.AreEqual(second.SourceId, Selected());
            int changes = 0;
            media.SessionsChanged += _ => changes++;
            var pausedNext = second with { IsPlaying = false, Title = "C" };
            Push(pausedNext);
            Assert.AreEqual(first.SourceId, media.CurrentSnapshot!.SourceId);
            Assert.AreEqual(first.SourceId, Selected());
            Assert.AreEqual(first.SourceId, media.GetSelectableSessionsSnapshot().Single(s => s.IsSelected).SourceId);
            int otherSourceReads = a.KeyReads;
            for (int tick = 0; tick < 32; tick++)
                Push(pausedNext with { Position = tick });
            Assert.AreEqual(1, changes);
            Assert.AreEqual(otherSourceReads, a.KeyReads, "Progress alone must not rebuild the menu.");

            var result = await new GlobalInteractionRouter(media, null!).ExecuteWheelAsync(-120, false, false, false);
            Assert.AreEqual(second.SourceId, media.CurrentSnapshot.SourceId);
            Assert.AreEqual(second.SourceId, Selected());
            Assert.AreEqual(media.CurrentSessionOptions.Single(s => s.IsSelected).DisplayName, result!.Value.Detail);
            Assert.IsTrue(media.HasManualSelection);

            // The two providers are still available when Windows cannot supply a catalog.
            media.ClearManualSelection();
            Assert.AreEqual(first.SourceId, media.CurrentSnapshot.SourceId);
            Assert.AreEqual(first.SourceId, Selected());
            media.SelectSession(b.ProviderKey);
            SettingsManager.SetSmtcSourceFilterSettings(new(true, [a.PrimarySourceId]));
            Invoke(media, "OnSettingsChanged", null, new SettingsChangedEventArgs(propertyName: nameof(AppSettings.SmtcSourceFilter)));
            Invoke(media, "RefreshSessionList", false);
            Assert.IsFalse(media.HasManualSelection);
            Assert.AreEqual(first.SourceId, media.CurrentSnapshot.SourceId);
            Assert.AreEqual(first.SourceId, media.CurrentSessionOptions.Single().SourceId);
            // An absent system session still owns the recovery grace period.
            Set(selection, "<SelectedKey>k__BackingField", "Chrome");
            Set(selection, "<SelectedSourceId>k__BackingField", "Chrome");
            Set(selection, "<IsManualSelection>k__BackingField", true);
            SettingsManager.SetSmtcSourceFilterSettings(new(false, [], true));
            Assert.IsTrue(selection.TryHoldMissingSession());
            Invoke(media, "RefreshSessionList", false);
            Assert.IsTrue(media.HasManualSelection);
            Assert.IsTrue(selection.IsMissingSessionGraceActive);
            Assert.AreEqual(0, catalog.ConnectionVersion);
        }
        finally { SettingsManager.Replace(original); }
    }

    [STATestMethod]
    public void Bug299_AnUnselectedPlayerCanChangeTitlesWithoutRebuildingEveryMenu()
    {
        var original = SettingsManager.Current;
        using var catalog = new MediaSessionCatalog();
        catalog.Dispose();
        using var selection = Shell<MediaSessionSelectionService>();
        using var monitor = new QQMusicPlaybackMonitor(() => throw new AssertFailedException("Unexpected native read"));
        var (media, a, b, first, second) = CreatePair(catalog, selection, monitor);
        try
        {
            SettingsManager.Replace(new AppSettings());
            void Push(Source source, MediaSnapshot value) => Invoke(media, "OnSourceSnapshotChanged", source, value);
            Push(b, second);
            var published = media.CurrentSessionOptions;
            int menus = 0;
            var changed = new List<string>();
            media.StandaloneTitleChanged += changed.Add;
            media.SessionsChanged += _ => menus++;
            var next = first with { Title = "Next" };
            Push(a, next);

            var updated = media.CurrentSessionOptions;
            Assert.AreEqual("Next", updated.Single(option => !option.IsSelected).TrackTitle);
            Assert.AreEqual("A", published.Single(option => !option.IsSelected).TrackTitle);
            Assert.AreEqual(second.SourceId, media.CurrentSnapshot!.SourceId);
            Assert.IsFalse(media.HasManualSelection);
            int reads = b.KeyReads;
            for (int tick = 0; tick < 32; tick++)
                Push(a, next with { Position = tick });
            Assert.AreSame(updated, media.CurrentSessionOptions);
            Assert.AreEqual(reads, b.KeyReads);

            Push(a, next with { Title = "  Next  " });
            Assert.AreSame(updated, media.CurrentSessionOptions);
            CollectionAssert.AreEqual(new[] { first.SourceId }, changed);

            Push(a, next with { Title = string.Empty });
            Assert.AreEqual(string.Empty, media.CurrentSessionOptions.Single(option => !option.IsSelected).TrackTitle);
            Push(b, second with { Title = "Active" });
            Assert.AreEqual("Active", media.CurrentSessionOptions.Single(option => option.IsSelected).TrackTitle);
            CollectionAssert.AreEqual(new[] { first.SourceId, first.SourceId }, changed);
            Assert.AreEqual(0, menus);
            media.SelectSession(a.ProviderKey);
            Assert.IsTrue(media.HasManualSelection);
            menus = 0;
            Push(b, second with { Title = "Third" });
            Assert.AreEqual(a.PrimarySourceId, media.CurrentSnapshot.SourceId);
            Assert.IsTrue(media.HasManualSelection);
            CollectionAssert.AreEqual(new[] { first.SourceId, first.SourceId, second.SourceId }, changed);
            Assert.AreEqual(0, menus);
            Assert.AreEqual(0, catalog.ConnectionVersion);
        }
        finally { SettingsManager.Replace(original); }
    }

    private sealed class Source(string id) : IControllableMediaSourceProvider
    {
        public string PrimarySourceId => id;
        public int KeyReads { get; private set; }
        public string ProviderKey { get { KeyReads++; return "test:" + id; } }
        public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged { add { } remove { } }
        public bool CanHandle(string sourceId) => sourceId == id;
        public void Start() => throw new AssertFailedException("Unexpected player start");
        public void Dispose() { }
        public void UpdateSessionSnapshot(MediaSnapshot current) { }
        public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default) =>
            throw new AssertFailedException("Unexpected transport operation");
        public Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null,
            CancellationToken cancellationToken = default) => throw new AssertFailedException("Unexpected seek");
        public Task<bool> TryCycleRepeatModeAsync(CancellationToken cancellationToken = default) =>
            throw new AssertFailedException("Unexpected repeat mode change");
    }
}
