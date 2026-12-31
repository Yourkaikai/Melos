using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Resources;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>网易云跳转的合并路径与录音边界。 / NetEase seek routing across mixed clocks and recording changes.</summary>
[TestClass]
[DoNotParallelize]
public sealed class NetEaseRouteTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddDays(1);
    private static PlayerInfo Info(string id) => new()
    {
        Identity = id, Title = "Song", Artists = "One / Two", Album = "Album", Cover = "",
        Schedule = 30, Duration = 200, Url = "", Pause = false
    };

    private static MediaSnapshot Sample(PlayerInfo info) =>
        MediaSnapshot.Disconnected with
        {
            SourceId = NetEaseMediaProvider.MemoryPlayerSourceId, Title = info.Title, Artist = info.Artists,
            IsConnected = true, CanSeek = true, IsPlaying = true, Position = info.Schedule,
            Duration = info.Duration, TimelineUpdatedAt = Start, NetEaseRecordingId = info.Identity
        };

    [STATestMethod]
    [DataRow(126.0, 72.08, 72.19, 1977)]
    [DataRow(77.0, 98.27, 98.34, 1936)]
    [DataRow(103.0, 132.56, 132.63, 1943)]
    public void Bug477_CapsuleHoldsTheClickedSecondAcrossDelayedPlayerReports(
        double origin, double target, double readback, int delayMs)
    {
        var original = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with
                {
                    RestProgressVisible = true, CapsuleProgressSeekEnabled = true
                }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            var down = DateTimeOffset.UtcNow.AddMilliseconds(-delayMs);
            var track = Sample(Info("test")) with { Position = origin, Duration = 206, TimelineUpdatedAt = down };
            bar.UpdateSongInfo(track);
            var requests = new MediaSeekCoordinator();
            Assert.IsTrue(bar.CanCommitProgressSeek(track));
            var send = bar.BeginProgressSeek(target, requests.Begin(), down);
            // The old rail reverted after 650 ms, before the three real replies at 1.94–1.98 s.
            bar.UpdateSongInfo(track with { Position = origin + 1.2, TimelineUpdatedAt = down.AddSeconds(1.2) });
            bar.CompleteProgressSeek(send, SeekDispatchResult.Verified);
            Assert.AreEqual(target, bar.TaskbarRestProgress.Value, .001);
            var applied = track with { Position = readback, TimelineUpdatedAt = DateTimeOffset.UtcNow, IsPlaying = false };
            bar.UpdateSongInfo(applied);
            Assert.AreEqual(readback, bar.TaskbarRestProgress.Value, .001);

            var confirmed = bar.BeginProgressSeek(106, requests.Begin(), DateTimeOffset.UtcNow);
            bar.CompleteProgressSeek(confirmed, SeekDispatchResult.Verified,
                applied with { Position = 108, TimelineUpdatedAt = DateTimeOffset.UtcNow });
            Assert.AreEqual(108, bar.TaskbarRestProgress.Value, .001);
            bar.UpdateSongInfo(applied with { TimelineUpdatedAt = DateTimeOffset.UtcNow });
            var earlier = bar.BeginProgressSeek(90, requests.Begin(), DateTimeOffset.UtcNow);
            var latest = bar.BeginProgressSeek(145, requests.Begin(), DateTimeOffset.UtcNow);
            bar.CompleteProgressSeek(earlier, SeekDispatchResult.Failed);
            Assert.AreEqual(145, bar.TaskbarRestProgress.Value, .001);
            bar.CompleteProgressSeek(latest, SeekDispatchResult.NetEaseWindowRequired);
            Assert.AreEqual(readback, bar.TaskbarRestProgress.Value, .001);

            var blocked = bar.BeginProgressSeek(135, requests.Begin(), DateTimeOffset.UtcNow);
            bar.CompleteProgressSeek(blocked, SeekDispatchResult.NetEasePromotionBlocked);
            Assert.AreEqual(readback, bar.TaskbarRestProgress.Value, .001);

            var expired = bar.BeginProgressSeek(112, requests.Begin(),
                DateTimeOffset.UtcNow - PanelSeekConfirmation.ConfirmationTimeout);
            bar.CompleteProgressSeek(expired, SeekDispatchResult.PendingAsync);
            Assert.AreEqual(readback, bar.TaskbarRestProgress.Value, .001);
            var other = applied with { NetEaseRecordingId = "other", Position = 9 };
            Assert.IsFalse(bar.CanCommitProgressSeek(other));
            bar.BeginProgressSeek(90, requests.Begin(), DateTimeOffset.UtcNow);
            bar.UpdateSongInfo(other);
            Assert.AreEqual(9, bar.TaskbarRestProgress.Value, .001);
        }
        finally { SettingsManager.Current = original; }
    }

    [STATestMethod]
    public void Bug472_OpeningNetEaseIsExplicitSingleUseAndRecordingBound()
    {
        var track = Sample(Info("first"));
        var next = Sample(Info("second"));
        var action = new NetEaseSeekButton();
        var queue = new MediaSeekCoordinator();
        action.Offer(track, queue.Begin(), 65.11);
        StringAssert.Contains(action.Content.ToString(), "1:05");
        var open = action.TakeTarget(track, track);
        Assert.AreEqual(65.11, open?.Seconds);
        Assert.IsTrue(open is { AllowNetEaseWindow: true, DismissNetEasePromotion: false });
        Assert.IsNull(action.TakeTarget(track, track));

        action.Offer(track, queue.Begin(), 65.11);
        Assert.IsNull(action.TakeTarget(track, next));
        action.Offer(track, queue.Begin(), 65.11);
        Assert.IsNull(action.TakeTarget(next, track));
        action.Offer(track, queue.Begin(), 65.11);
        queue.Begin();
        Assert.IsNull(action.TakeTarget(track, track));
        action.Offer(track, queue.Begin(), 65.11);
        action.Dismiss();
        Assert.IsNull(action.TakeTarget(track, track));
        action.Offer(track, queue.Begin(), 65.11);
        Assert.IsNull(action.TakeTarget(track, track with { CanSeek = false }));
    }

    [STATestMethod]
    public void Bug510_OnlyAnExplicitCurrentPromotionOfferCanDismissWithoutOpeningNetEase()
    {
        var track = Sample(Info("first"));
        var next = Sample(Info("second"));
        var queue = new MediaSeekCoordinator();
        var action = new NetEaseSeekButton();
        void Offer() => action.Offer(track, queue.Begin(), 105.25, SeekDispatchResult.NetEasePromotionBlocked);

        Offer();
        var accepted = action.TakeTarget(track, track);
        Assert.IsTrue(accepted is { Seconds: 105.25, AllowNetEaseWindow: false, DismissNetEasePromotion: true });
        Assert.AreEqual(System.Windows.Visibility.Collapsed, action.Visibility);
        Assert.IsNull(action.TakeTarget(track, track));
        Offer();
        Assert.IsNull(action.TakeTarget(track, next));
        Offer();
        Assert.IsNull(action.TakeTarget(next, track));
        Offer();
        queue.Begin();
        Assert.IsNull(action.TakeTarget(track, track));
        Offer();
        action.Dismiss();
        Assert.IsNull(action.TakeTarget(track, track));
        Offer();
        typeof(NetEaseSeekButton).GetField("_expiresAt", Members)!.SetValue(action, Environment.TickCount64 - 1);
        Assert.IsNull(action.TakeTarget(track, track));
        Offer();
        action.Offer(track, queue.Begin(), 77, SeekDispatchResult.NetEaseWindowRequired);
        Assert.IsTrue(action.TakeTarget(track, track) is { Seconds: 77, AllowNetEaseWindow: true, DismissNetEasePromotion: false });
        action.Offer(track, queue.Begin(), 77, SeekDispatchResult.Failed);
        Assert.IsNull(action.TakeTarget(track, track));
        Assert.AreEqual(System.Windows.Visibility.Collapsed, action.Visibility);
    }

    [STATestMethod]
    public void Bug510_ExplicitPromotionAndTimeFitTheDesktopCardAt192Dpi()
    {
        var before = Translations.ActiveLanguage;
        try
        {
            foreach (var language in Enum.GetValues<LocalizationLanguage>())
            {
                Translations.SetActiveLanguage(language);
                var track = Sample(Info("first")) with { Duration = 4000 };
                var action = new NetEaseSeekButton { Padding = new System.Windows.Thickness(10, 5, 10, 5) };
                System.Windows.Media.VisualTreeHelper.SetRootDpi(action, new System.Windows.DpiScale(2, 2));
                action.Offer(track, new MediaSeekCoordinator().Begin(), 3705, SeekDispatchResult.NetEasePromotionBlocked);
                action.Measure(new System.Windows.Size(double.PositiveInfinity, 44));
                StringAssert.Contains(action.Content.ToString(), "1:01:45");
                Assert.AreEqual(2d, System.Windows.Media.VisualTreeHelper.GetDpi(action).DpiScaleX);
                Assert.IsTrue(action.DesiredSize.Width is > 100 and <= 224, $"{language}: {action.DesiredSize.Width}");
                Assert.AreNotEqual(Translations.Format("Panel.Feedback.SeekNetEase", "1:01:45"), action.Content);
                Assert.AreNotEqual(Translations.Get("Taskbar.Progress.NetEasePromotion"),
                    Translations.Get("Taskbar.Progress.NetEaseBackground"));
            }
        }
        finally { Translations.SetActiveLanguage(before); }
    }

    private static MediaSnapshot SystemClock(double duration) => MediaSnapshot.Disconnected with
    {
        SourceId = "cloudmusic.exe", Title = "Song (Alias)", Artist = "One", IsConnected = true,
        IsPlaying = true, CanSeek = true, Duration = duration, Position = 31, TimelineUpdatedAt = Start.AddSeconds(1)
    };

    // Use the production merge without constructing a poller, reading a session or dispatching a command.
    private static MediaSnapshot Resolve(MediaSnapshot system, MediaSnapshot? sample, bool unique = false,
        bool manual = false, MediaSnapshot? previous = null, MediaSessionService? service = null)
    {
        static T Shell<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        var media = service ?? Shell<MediaSessionService>();
        var player = Shell<NetEaseMediaProvider>();
        void Set(string name, object? value) => typeof(MediaSessionService).GetField(name, Members)!.SetValue(media, value);
        Set("_selection", Shell<MediaSessionSelectionService>());
        Set("_standaloneSelection", new StandaloneMediaSelection());
        Set("_sourceProviders", new IMediaSourceProvider[] { player });
        Set("_sourceSnapshots", new Dictionary<IMediaSourceProvider, MediaSnapshot?> { [player] = sample });
        Set("_uniqueSystemProviders", new HashSet<IMediaSourceProvider>(unique ? [player] : []));
        Set("_lastResolvedSnapshot", previous ?? MediaSnapshot.Disconnected);
        if (manual) Set("_selectedProviderKey", player.ProviderKey);
        return (MediaSnapshot)typeof(MediaSessionService).GetMethod("ResolveSnapshot", Members)!.Invoke(media, [system])!;
    }

    [TestMethod, TestCategory("BUG-1415")]
    public void Bug1415_UnknownDurationAloneDoesNotDecideWhetherLyricsCanAdvance()
    {
        var now = DateTimeOffset.UtcNow;
        var local = Sample(Info("A")) with
        {
            Duration = 0, Position = 0, CanSeek = false, TimelineUpdatedAt = now.AddSeconds(-1),
            Lyrics = new("fixture", new([new(0, 12, "First"), new(12, 30, "Second")], LyricsSyncType.LineSynced, "LRC"))
        };
        var native = SystemClock(0) with
        {
            Title = local.Title, Artist = local.Artist, Lyrics = local.Lyrics, TimelineUpdatedAt = now,
            Position = 14, CanSeek = false
        };
        var previous = Resolve(native, local, unique: true);
        foreach (var provider in new[] { local, null })
        {
            var available = Resolve(native, provider, unique: true, previous: previous);
            Assert.AreEqual(0d, available.Duration);
            Assert.IsFalse(available.CanSeek);
            Assert.AreEqual(14d, TaskbarExperiencePolicy.GetLyricPosition(available, now));
            var lost = Resolve(native with { Position = 0 }, provider, unique: true, previous: previous);
            Assert.AreEqual(0d, lost.Position, "A prior observation cannot stand in for a missing position");
            Assert.IsFalse(TaskbarExperiencePolicy.HasLyricClock(lost));
            Assert.AreEqual(0d, TaskbarExperiencePolicy.GetLyricPosition(lost, now.AddSeconds(20)));
            Assert.IsFalse(lost.CanSeek);
        }
    }

    [TestMethod, TestCategory("BUG-1415")]
    public void Bug1415_UnknownLengthKeepsAFreshVerifiedPositionForLyricsOnly()
    {
        var now = DateTimeOffset.UtcNow;
        var sample = Sample(Info("A")) with
        {
            Duration = 0, Position = 0, CanSeek = false, TimelineUpdatedAt = now.AddSeconds(-2),
            Lyrics = new("fixture", new([new(0, 14, "First"), new(14, 20, "Second")], LyricsSyncType.LineSynced, "LRC"))
        };
        var system = SystemClock(0) with
        {
            Title = sample.Title, Artist = sample.Artist, Position = 12, TimelineUpdatedAt = now.AddSeconds(-1),
            PlaybackRate = 1.25, CanSeek = false
        };
        var displayed = Resolve(system, sample, unique: true);
        Assert.AreEqual(12d, displayed.Position);
        Assert.AreEqual(system.TimelineUpdatedAt, displayed.TimelineUpdatedAt);
        Assert.AreEqual(0d, displayed.Duration);
        Assert.IsFalse(displayed.CanSeek);
        Assert.AreEqual(0d, TaskbarExperiencePolicy.GetPosition(displayed, now));
        var presenter = new LyricLinePresenter();
        string Line(DateTimeOffset at) => presenter.Update(displayed.Lyrics,
            TaskbarExperiencePolicy.GetLyricPosition(displayed, at)).Text;
        Assert.AreEqual("First", Line(now));
        Assert.AreEqual("Second", Line(now.AddSeconds(1)));

        var laterPoll = sample with { TimelineUpdatedAt = now };
        var repeated = Resolve(system, laterPoll, unique: true, previous: displayed);
        Assert.AreEqual(12d, repeated.Position);
        Assert.AreEqual(system.TimelineUpdatedAt, repeated.TimelineUpdatedAt, "A poll cannot renew an old clock");
        Assert.AreEqual(0d, Resolve(system, sample).Position, "Multiple system sessions");
        foreach (var invalid in new[]
        {
            system with { Title = "" }, system with { Artist = "" }, system with { Title = "Song (Live)" },
            system with { NetEaseRecordingId = "other" }, system with { Position = double.NaN },
            system with { Position = -2 }, system with { Position = double.PositiveInfinity },
            system with { TimelineUpdatedAt = default }, system with { TimelineUpdatedAt = now.AddMinutes(-2) },
            system with { TimelineUpdatedAt = now.AddSeconds(1) }, system with { IsPlaybackChanging = true },
            system with { IsPlaying = false }
        })
            Assert.AreEqual(0d, Resolve(invalid, sample, unique: true).Position, invalid.ToString());
        foreach (var invalid in new[]
        {
            sample with { NetEaseRecordingId = null }, sample with { NetEaseRecordingId = "caption:Song" },
            sample with { TimelineUpdatedAt = now.AddMinutes(-2) }, sample with { IsPlaybackChanging = true }
        })
            Assert.AreEqual(0d, Resolve(system, invalid, unique: true).Position, invalid.ToString());
        Assert.AreEqual(0d, Resolve(system, laterPoll, unique: true).Position, "No earlier pairing");
        Assert.AreEqual(0d, Resolve(system with { Position = 17 }, laterPoll, unique: true, previous: displayed).Position,
            "Changed position without a new timestamp");

        var newRecording = sample with { NetEaseRecordingId = "B", TimelineUpdatedAt = now.AddMilliseconds(-500) };
        var switched = Resolve(system, newRecording, unique: true, previous: displayed);
        Assert.AreEqual(0d, switched.Position, "Same title, new recording");
        Assert.AreEqual(0d, Resolve(system, newRecording, unique: true, previous: switched).Position);
        var fresh = system with { Position = 1, TimelineUpdatedAt = now };
        Assert.AreEqual(1d, Resolve(fresh, newRecording, unique: true, previous: switched).Position);
        // A local result queued before the last A clock can be dispatched after it.
        // A duplicate artwork/lyrics callback for B must not revive that A clock.
        var service = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        var early = newRecording with { TimelineUpdatedAt = now.AddMilliseconds(-1500) };
        var delayed = Resolve(system, early, unique: true, previous: displayed, service: service);
        Assert.AreEqual(0d, delayed.Position);
        var duplicate = Resolve(system, early, unique: true, previous: delayed, service: service);
        Assert.AreEqual(0d, duplicate.Position, "Delayed local callback cannot reuse the old recording's clock");
        Assert.AreEqual(1d, Resolve(fresh, early, unique: true, previous: duplicate, service: service).Position);
        var real = Sample(Info("B")) with { TimelineUpdatedAt = now };
        Assert.AreEqual(real.Position, Resolve(fresh, real, unique: true, previous: switched).Position);
    }

    [TestMethod]
    [DataRow(0d, false, false, 200d)]
    [DataRow(0d, true, false, 200d)]
    [DataRow(0d, true, true, 200d)]
    [DataRow(199d, false, false, 199d)]
    [DataRow(204.99, false, false, 204.99)]
    public void MergedClockPreservesMemoryArtistAndCanSeek(double duration, bool unique, bool noTitle, double expected)
    {
        var info = Info("A");
        var sample = Sample(info);
        var system = SystemClock(duration);
        var displayed = Resolve(noTitle ? system with { Title = "" } : system, sample, unique);
        Assert.AreEqual("cloudmusic.exe", displayed.SourceId);
        Assert.AreEqual(info.Title, displayed.Title);
        Assert.AreEqual(info.Artists, displayed.Artist);
        Assert.AreEqual(expected, displayed.Duration);
        Assert.IsTrue(displayed.CanSeek);
        Assert.IsTrue(NetEaseMediaProvider.CanDispatchSeek(displayed, 70, info, sample));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DisconnectedSystemStillAllowsStandaloneNetEase(bool manual)
    {
        var info = Info("A");
        var sample = Sample(info);
        var displayed = Resolve(MediaSnapshot.Disconnected, sample, manual: manual);
        Assert.AreSame(sample, displayed);
        Assert.IsTrue(NetEaseMediaProvider.CanDispatchSeek(displayed, 70, info, sample));
    }

    [TestMethod]
    public void Bug610_BackgroundSessionDiscoveryDoesNotCancelStandaloneSeekOrAuthorizeHandover()
    {
        static T Shell<T>() where T : class => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        var media = Shell<MediaSessionService>();
        var selection = Shell<MediaSessionSelectionService>();
        var player = Shell<NetEaseMediaProvider>();
        var sample = Sample(Info("A"));
        void Set(string name, object? value) => typeof(MediaSessionService).GetField(name, Members)!.SetValue(media, value);
        Set("_selection", selection);
        Set("_sessionSnapshot", MediaSnapshot.Disconnected);
        Set("_sourceProviders", new IMediaSourceProvider[] { player });
        Set("_sourceSnapshots", new Dictionary<IMediaSourceProvider, MediaSnapshot?> { [player] = sample });
        typeof(MediaSessionService).GetProperty(nameof(media.CurrentSnapshot))!.SetValue(media, sample);
        var original = selection.SelectedKey;
        Assert.IsTrue(media.RetainsNetEaseSeekOwner(player, original, null));
        typeof(MediaSessionSelectionService).GetProperty(nameof(selection.SelectedKey))!.SetValue(selection, "other-player");
        Set("_sessionSnapshot", SystemClock(180) with { SourceId = "other-player" });
        Assert.IsTrue(media.RetainsNetEaseSeekOwner(player, original, null));
        Assert.IsFalse(media.RetainsNetEaseSeekOwner(Shell<NetEaseMediaProvider>(), original, null));
        Assert.IsFalse(media.RetainsNetEaseSeekOwner(player, original, player.ProviderKey));
        Set("_sessionSnapshot", sample);
        Assert.IsFalse(media.RetainsNetEaseSeekOwner(player, original, null));
        Set("_sessionSnapshot", MediaSnapshot.Disconnected);
        typeof(MediaSessionSelectionService).GetProperty(nameof(selection.IsManualSelection))!.SetValue(selection, true);
        Assert.IsFalse(media.RetainsNetEaseSeekOwner(player, original, null));
    }

    [TestMethod]
    public void UnmatchedOrUnverifiedSystemRowsDoNotOfferSeeking()
    {
        var sample = Sample(Info("A"));
        Assert.IsFalse(Resolve(SystemClock(0), null).CanSeek);
        Assert.IsFalse(Resolve(SystemClock(0) with { Title = "" }, sample).CanSeek);
        Assert.IsFalse(Resolve(SystemClock(0) with { Artist = "Three" }, sample).CanSeek);
        Assert.IsFalse(Resolve(SystemClock(200), sample with { CanSeek = false }).CanSeek);
    }

    [TestMethod]
    public void SameMetadataDoesNotAuthorizeANewMemoryIdentityBeforeTheDisplayCatchesUp()
    {
        var current = Sample(Info("A"));
        var displayed = Resolve(SystemClock(0), current);
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(displayed, 70, Info("B"), current),
            "A is still shown while the memory poll has already read B.");
    }

    [TestMethod]
    public void NewProviderSnapshotDoesNotAuthorizeThePreviousDisplayedRecording()
    {
        var displayed = Resolve(SystemClock(0), Sample(Info("A")));
        var next = Info("B");
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(displayed, 70, next, Sample(next)),
            "Both provider fields refer to B but the user still sees A.");
    }

    [TestMethod]
    public void EqualLabelsAndDurationDoNotKeepASeekForThePreviousRecordingAlive()
    {
        var old = Resolve(SystemClock(0), Sample(Info("A")));
        var next = Resolve(SystemClock(0), Sample(Info("B")));
        Assert.IsFalse(PanelSeekConfirmation.SameTrack(old, next));
        Assert.IsTrue(PanelSeekConfirmation.SameTrack(old, old with { Position = 90 }));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug375_EqualLabelsDoNotCarryInteractionsAcrossNetEaseRecordings(bool merged)
    {
        MediaSnapshot Track(string id) => merged ? Resolve(SystemClock(0), Sample(Info(id))) : Sample(Info(id));
        var before = Track("A");
        var next = Track("B");
        var tick = before with { Position = 34, TimelineUpdatedAt = Start.AddSeconds(4) };
        var displayed = PlaybackIdentity.From(before);
        Assert.IsTrue(FocusLyricsWindow.MatchesRecording(displayed, before.Duration, tick));
        Assert.IsTrue(TaskbarFullPanelWindow.IsTimelineOnlyUpdate(before, tick));
        Assert.AreEqual(TaskBarMediaControl.BuildProgressTrackKey(before), TaskBarMediaControl.BuildProgressTrackKey(tick));

        Assert.IsFalse(FocusLyricsWindow.MatchesRecording(displayed, before.Duration, next));
        Assert.IsFalse(TaskbarFullPanelWindow.IsTimelineOnlyUpdate(before, next));
        Assert.AreNotEqual(TaskBarMediaControl.BuildProgressTrackKey(before), TaskBarMediaControl.BuildProgressTrackKey(next));
        var latch = new MediaPlaybackExpectation();
        latch.Arm(before, false, Start);
        Assert.IsFalse(latch.Present(tick).IsPlaying);
        Assert.IsTrue(latch.Present(next).IsPlaying);
        Assert.AreEqual(next, latch.Apply(next, false, Start));
        Assert.IsFalse(latch.IsActive);
    }

    [TestMethod]
    public void Bug375_UnidentifiedClocksCannotBridgeTwoKnownRecordings()
    {
        var known = Sample(Info("A"));
        var unknown = known with { NetEaseRecordingId = null };
        Assert.IsTrue(FocusLyricsWindow.MatchesRecording(PlaybackIdentity.From(unknown), 0, unknown with { Position = 44 }));
        Assert.IsFalse(FocusLyricsWindow.MatchesRecording(PlaybackIdentity.From(known), 0, unknown));
        Assert.IsFalse(FocusLyricsWindow.MatchesRecording(PlaybackIdentity.From(unknown), 0, known));
        var qq = known with { SourceId = QQMusicPlaybackMonitor.SourceId, QQRecordingVersion = 1 };
        Assert.AreEqual(PlaybackIdentity.From(qq), PlaybackIdentity.From(qq with { NetEaseRecordingId = "B" }));
        Assert.AreEqual(PlaybackIdentity.From(known), PlaybackIdentity.From(known with { QQRecordingVersion = 2 }));
    }

    [TestMethod]
    public void Bug375_LyricTimingEditBelongsToTheRecordingEvenWithTheSameLyricKey()
    {
        var song = Sample(Info("A")) with
        {
            Lyrics = new LyricsResult("QQMusic", LyricsTextParser.Parse("[00:01.00]Line")) { TimingKey = "QQMusic:mid:same" }
        };
        var a = PanelLyricTimingTarget.FromSnapshot(song);
        var b = PanelLyricTimingTarget.FromSnapshot(song with { NetEaseRecordingId = "B" });
        Assert.IsNotNull(a);
        Assert.AreEqual(a.Value.Key, b?.Key);
        Assert.AreNotEqual(a, b);
    }

    [TestMethod]
    public void IdentitySurvivesAClockAndPlayStateMerge()
    {
        var current = Sample(Info("A"));
        var merged = Resolve(SystemClock(0), current);
        var readback = NetEaseTransport.MergeReadback(merged, SystemClock(0) with { IsPlaying = false }, Start.AddSeconds(2));
        Assert.IsFalse(readback.IsPlaying);
        Assert.IsTrue(NetEaseMediaProvider.CanDispatchSeek(readback, 70, Info("A"), current));
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(readback, 70, Info("B"), Sample(Info("B"))));
    }

    [TestMethod]
    [DataRow(194.99, false)]
    [DataRow(195d, false)]
    [DataRow(198d, true)]
    [DataRow(198.01, true)]
    [DataRow(200.0, true)]
    [DataRow(201.99, true)]
    [DataRow(202.0, true)]
    [DataRow(205.01, false)]
    [DataRow(195.01, true)]
    [DataRow(204.99, true)]
    [DataRow(205d, false)]
    public void AVisibleSystemClockMustUseTheDispatchTolerance(double seconds, bool allowed)
    {
        var info = Info("A");
        var sample = Sample(info);
        var newer = SystemClock(seconds);
        var displayed = Resolve(newer, sample);
        Assert.AreEqual(seconds, displayed.Duration);
        Assert.AreEqual(allowed, NetEaseMediaProvider.CanDispatchSeek(displayed, 70, info, sample));
        Assert.AreEqual(allowed, displayed.CanSeek);

        // An older system clock is replaced entirely. A discrepancy with that unused clock is immaterial.
        var trusted = Resolve(newer with { TimelineUpdatedAt = Start.AddSeconds(-1) }, sample);
        Assert.AreEqual(info.Duration, trusted.Duration);
        Assert.IsTrue(trusted.CanSeek);
        Assert.IsTrue(NetEaseMediaProvider.CanDispatchSeek(trusted, 70, info, sample));
    }

    [STATestMethod]
    [DataRow("recording")]
    [DataRow("player")]
    [DataRow("disconnect")]
    public void AQueuedSeekDoesNotReviveWhenTheOldLabelReturns(string change)
    {
        var initial = Resolve(SystemClock(0), Sample(Info("A")));
        var other = change switch
        {
            "recording" => Resolve(SystemClock(0), Sample(Info("B"))),
            "player" => SystemClock(200) with { SourceId = "other.exe" },
            _ => MediaSnapshot.Disconnected
        };
        var media = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        void Set(string name, object value) => typeof(MediaSessionService).GetField(name, Members)!.SetValue(media, value);
        Set("_lastResolvedSnapshot", MediaSnapshot.Disconnected);
        Set("_lastSnapshot", MediaSnapshot.Disconnected);
        Set("_sharedLyrics", new SharedLyricsPlayback());
        Set("_seekRequests", new MediaSeekCoordinator());
        Set("_pruneLevel", MemoryPruneLevel.DisplayOff);
        foreach (var timer in new[] { "_appleSnapshotTimer", "_kugouTimelineTimer", "_foobarTimelineTimer" })
            Set(timer, new DispatcherTimer());
        var publish = typeof(MediaSessionService).GetMethod("PreparePublishDisplayLocked", Members)!;
        publish.Invoke(media, [initial]);
        var pending = media.BeginSeekRequest();
        publish.Invoke(media, [initial with { Position = 31 }]);
        Assert.IsTrue(pending.IsCurrent);
        publish.Invoke(media, [other]);
        publish.Invoke(media, [initial]);
        Assert.IsFalse(pending.IsCurrent);
    }

    [TestMethod]
    public async Task Bug368_ChangingSelectionDuringReadbackInvalidatesTheLastSample()
    {
        bool selected = true;
        bool Read(out double position, out double duration, out bool paused)
        {
            selected = false;
            (position, duration, paused) = (75, 200, true);
            return true;
        }
        var result = await NetEaseProgress.PollSeekConfirmationAsync(20, 75, () => selected, Read, maxAttempts: 1);
        Assert.IsTrue(result.Dispatched);
        Assert.IsFalse(result.Confirmed);
    }

    [TestMethod]
    public void Bug367_ASeekRequiresOneVerifiedRecordingInAllThreeSamples()
    {
        var info = Info("A");
        var current = Sample(info);
        var unknown = current with { NetEaseRecordingId = null };
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(unknown, 45, info, unknown));
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(current with { CanSeek = false }, 45, info, current));
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(current, 45, info, current with { SourceId = "other.exe" }));
        Assert.IsTrue(NetEaseMediaProvider.CanDispatchSeek(current, 45, info, current));
    }

    [TestMethod]
    public void Bug367_BothSidesMustHaveATitleAndKnownDuration()
    {
        var info = Info("A");
        var song = Sample(info);
        foreach (var title in new[] { "", "  " })
        {
            var empty = song with { Title = title };
            var blankInfo = info with { Title = title };
            Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(empty, 45, info, song));
            Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(song, 45, blankInfo, empty));
            Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(empty, 45, blankInfo, empty));
        }
        foreach (var invalid in new[] { 0d, -1d, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var broken = song with { Duration = invalid };
            Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(broken, 45, info, song));
            Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(song, 45, info with { Duration = invalid }, broken));
        }
        // Empty system metadata is still permitted in the unique-session merge.
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(SystemClock(0) with { Title = "", Artist = "" }, song));
    }

    [TestMethod]
    [DataRow("Song (Live)", "Song (Acoustic)", false)]
    [DataRow("Song (Live)", "Song [Remix]", false)]
    [DataRow("Song", "Song Live", false)]
    [DataRow("Song", "Song - Remix", false)]
    [DataRow("Song", "Song Two", false)]
    [DataRow("Song", "Song (Translated Alias)", true)]
    [DataRow("Song (Alias)", "Song（Alias）", true)]
    [DataRow("Song [Live]", "Song", true)]
    public void Bug367_PreserveAliasesButRejectConflictingEditions(string title, string displayed, bool allowed)
    {
        var info = Info("A") with { Title = title };
        var song = Sample(info);
        var label = song with { Title = displayed };
        Assert.AreEqual(allowed, NetEaseMediaProvider.CanDispatchSeek(label, 45, info, song));
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(label with { Duration = 205 }, 45, info, song));
    }

    [TestMethod]
    [DataRow("One,Two", "One", true)]
    [DataRow("Alpha, Beta,Gamma", "Alpha, Beta", true)]
    [DataRow("One,Two", "", true)]
    [DataRow("One,Two", "Other", false)]
    [DataRow("One,Two", "Two", false)]
    [DataRow("One,Two", "One / Three", false)]
    [DataRow("One,Two", "On", false)]
    public void Bug367_AllowPrimaryArtistOmissionOnlyWhenTheCreditStillMatches(string artists, string shown, bool allowed)
    {
        var info = Info("A") with { Artists = artists };
        var song = Sample(info);
        var label = song with { Artist = shown, SourceId = "cloudmusic.exe" };
        Assert.AreEqual(allowed, NetEaseMediaProvider.CanDispatchSeek(label, 45, info, song));
    }

    [TestMethod]
    public void Bug367_DoNotIssueACommandOnDisconnectedUnverifiedOrDisposedState()
    {
        var info = Info("A");
        var current = Sample(info);
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(current, double.NaN, info, current));
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(current, 10, null, current));
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(current, 10, info, null));
        Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(current, 10, info, current, isDisposed: true));
        foreach (var item in new[] { current with { IsConnected = false }, current with { CanSeek = false },
            current with { SourceId = "other.exe" }, current with { Title = "Other" } })
        {
            Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(item, 10, info, current));
            Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(current, 10, info, item));
        }
        foreach (var id in new[] { "", "  ", "caption:Song\u001fOne" })
        {
            var unverified = Info(id);
            var sample = Sample(unverified);
            Assert.IsFalse(NetEaseMediaProvider.CanDispatchSeek(sample, 10, unverified, sample));
        }
    }

    [STATestMethod]
    public async Task Bug367_CheckSelectionBeforeLookingUpAPlayer()
    {
        using var provider = new NetEaseMediaProvider(new LyricsService(), Dispatcher.CurrentDispatcher);
        var info = Info("A");
        var current = Sample(info);
        typeof(NetEaseMediaProvider).GetProperty("CurrentInfo", Members)!.SetValue(provider, info);
        var state = (ProviderSnapshotState)typeof(NetEaseMediaProvider).GetField("_snapshots", Members)!.GetValue(provider)!;
        state.TryCommit(current);
        int checks = 0;
        Assert.AreEqual(SeekDispatchResult.Failed, await provider.TrySeekAsync(current, 55, () => { checks++; return false; }));
        Assert.AreEqual(1, checks);
        Assert.AreSame(current, state.Current);
    }

    [TestMethod]
    public void Bug368_AReadbackUpdatesOnlyTheClockOfTheSameRecording()
    {
        var info = Info("A");
        var state = new ProviderSnapshotState();
        var displayed = Sample(info);
        var result = NetEaseSeekResult.FromConfirmed(75, 200, true, Start.AddSeconds(2));
        var lyrics = new LyricsResult("Netease", LyricsTextParser.Parse("[00:01.00]First\n[00:03.00]Second"));
        var enriched = displayed with { Lyrics = lyrics, TimelineUpdatedAt = Start.AddSeconds(1) };
        state.TryCommit(enriched);
        var committed = NetEaseMediaProvider.CommitSeekReadback(state, displayed, info, result, false);
        Assert.IsNotNull(committed);
        Assert.AreSame(committed, state.Current);
        Assert.AreSame(lyrics, committed.Lyrics);
        Assert.AreEqual(enriched with { Position = 75, TimelineUpdatedAt = result.ObservedAt, IsPlaying = false }, committed);

        var other = Info("B");
        foreach (var (latest, observed) in new (MediaSnapshot?, PlayerInfo?)[]
            { (Sample(other), other), (enriched, other), (null, null), (enriched, null),
              (enriched with { TimelineUpdatedAt = Start.AddSeconds(3) }, info) })
        {
            state.TryCommit(latest);
            Assert.IsNull(NetEaseMediaProvider.CommitSeekReadback(state, displayed, observed, result, false));
            Assert.AreSame(latest, state.Current);
        }
        state.TryCommit(enriched);
        Assert.IsNull(NetEaseMediaProvider.CommitSeekReadback(state, displayed, info, result, true));
        Assert.IsNull(NetEaseMediaProvider.CommitSeekReadback(state, displayed, info, result with { DurationSeconds = 230 }, false));
        Assert.IsNull(NetEaseMediaProvider.CommitSeekReadback(state, displayed, info, NetEaseSeekResult.Unconfirmed, false));
        Assert.AreSame(enriched, state.Current);
    }

    [STATestMethod]
    public void Bug608_NewerPollCanCorroborateButNeverReplaceASeekConfirmation()
    {
        using var provider = new NetEaseMediaProvider(new LyricsService(), Dispatcher.CurrentDispatcher);
        var state = (ProviderSnapshotState)typeof(NetEaseMediaProvider).GetField("_snapshots", Members)!.GetValue(provider)!;
        var info = Info("A");
        var displayed = Sample(info);
        var confirmed = displayed with { Position = 75 };
        var result = NetEaseSeekResult.FromConfirmed(75, 200, false, Start);
        var newer = confirmed with { Position = 75.1, TimelineUpdatedAt = Start.AddMilliseconds(100) };
        state.TryCommit(newer);
        Assert.AreSame(newer, NetEaseMediaProvider.CommitSeekReadback(state, displayed, info, result, false));
        Assert.AreSame(newer, provider.CurrentReadback(confirmed));
        Assert.IsNull(NetEaseMediaProvider.CommitSeekReadback(state, displayed, info, NetEaseSeekResult.Unconfirmed, false));
        foreach (var changed in new[] { newer with { Position = 74.99 }, newer with { Position = 90 },
            newer with { IsPlaying = false }, newer with { Duration = 200.5 }, newer with { NetEaseRecordingId = "B" },
            newer with { TimelineUpdatedAt = Start.AddSeconds(1), Position = 76 } })
        {
            state.TryCommit(changed);
            Assert.IsNull(NetEaseMediaProvider.CommitSeekReadback(state, displayed, info, result, false));
            Assert.IsNull(provider.CurrentReadback(confirmed));
            Assert.AreSame(changed, state.Current);
        }
    }

    [STATestMethod]
    public void Bug368_EnrichmentBetweenReadbackAndUiPublicationSurvives()
    {
        using var provider = new NetEaseMediaProvider(new LyricsService(), Dispatcher.CurrentDispatcher);
        var state = (ProviderSnapshotState)typeof(NetEaseMediaProvider).GetField("_snapshots", Members)!.GetValue(provider)!;
        var confirmed = Sample(Info("A"));
        var enriched = confirmed with { Lyrics = new LyricsResult("Netease", LyricsTextParser.Parse("[00:01.00]Test")) };
        state.TryCommit(enriched);
        Assert.AreSame(enriched, provider.CurrentReadback(confirmed));
        state.TryCommit(Sample(Info("B")));
        Assert.IsNull(provider.CurrentReadback(confirmed));
        state.TryCommit(enriched with { TimelineUpdatedAt = Start.AddSeconds(1) });
        Assert.IsNull(provider.CurrentReadback(confirmed));
        state.TryCommit(null);
        Assert.IsNull(provider.CurrentReadback(confirmed));
    }
}
