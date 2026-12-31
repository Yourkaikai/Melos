using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>任务栏切条与音源空读的呈现边界。 / Taskbar presentation across clip and player read gaps.</summary>
[TestClass, DoNotParallelize]
public sealed class TaskbarTrackGapTests
{
    private const BindingFlags Members = BindingFlags.NonPublic | BindingFlags.Instance;
    private static MediaSnapshot Track(string source = "QQMusic.exe")
    {
        var art = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null,
            Enumerable.Repeat(0xFF078090u, 32 * 32).ToArray(), 128);
        art.Freeze();
        return MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Title = "First", Artist = "Artist", SourceId = source,
            Artwork = art, CanSeek = true, CanPlayPause = true, CanSkipPrevious = true, CanSkipNext = true,
            Position = 7, Duration = 180, TimelineUpdatedAt = DateTimeOffset.UtcNow
        };
    }

    private static void WithBar(Action<TaskBarMediaControl> run)
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Current = new AppSettings
            {
                TaskbarExperience = TaskbarExperienceSettings.Default with { IdleComponents = [] }
            };
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal);
            bar.ApplyPrimaryLength(320);
            try { run(bar); }
            finally { bar.EndTrackGap(); }
        }
        finally { SettingsManager.Current = saved; }
    }

    private static DispatcherTimer Timer(TaskBarMediaControl bar) =>
        (DispatcherTimer)typeof(TaskBarMediaControl).GetField("_trackGapTimer", Members)!.GetValue(bar)!;

    private sealed class SlotProbe : ITaskbarOccupiedAreaProbe
    {
        internal int Reads;
        public void Start(nint tray, NativeMethods.RECT bounds, LayoutOrientation orientation, double scale,
            int padding, Action<IReadOnlyList<TaskbarPrimaryRange>> succeeded, Action failed)
        {
            Reads++;
            succeeded([new TaskbarPrimaryRange(16, 520)]);
        }
    }

    [STATestMethod]
    public void Bug1411_SameSourceRecoveryKeepsTheMeasuredSlotButAnotherPlayerInvalidatesIt() => WithBar(bar =>
    {
        SettingsManager.Current.TaskbarBarAvoidIcons = true;
        var probe = new SlotProbe();
        var service = new TaskbarOccupiedAreaService(probe)
        {
            UtcNow = () => DateTime.UnixEpoch, IsTrayShellElevated = _ => false
        };
        var host = (TaskbarWindow)RuntimeHelpers.GetUninitializedObject(typeof(TaskbarWindow));
        host.MediaControl = bar;
        typeof(TaskbarWindow).GetField("_occupiedAreaService", Members)!.SetValue(host, service);
        typeof(TaskbarWindow).GetField("_lastTaskbarHandle", Members)!.SetValue(host, (nint)1);
        var moved = typeof(TaskbarWindow).GetField("_taskbarButtonsMoved", Members)!;
        var refresh = typeof(TaskbarWindow).GetMethod("RefreshSlotForMediaStart", Members)!;
        IReadOnlyList<TaskbarPrimaryRange> Slots() => service.GetSafePrimaryRanges(1,
            new NativeMethods.RECT { Right = 1024, Bottom = 48 }, LayoutOrientation.Horizontal, 1, 0);
        Slots();
        var track = Track("cloudmusic");
        bar.UpdateSongInfo(track);
        Assert.IsTrue(bar.TryHoldTrackGap(MediaSnapshot.Disconnected, false, () => Assert.Fail()));
        refresh.Invoke(host, [track with { Title = "Second" }]);
        Assert.AreEqual(false, moved.GetValue(host));
        Assert.AreEqual(new TaskbarPrimaryRange(16, 520), Slots().Single());
        Assert.AreEqual(1, probe.Reads);
        refresh.Invoke(host, [Track("QQMusic.exe")]);
        Assert.AreEqual(true, moved.GetValue(host));
        Slots();
        Assert.AreEqual(2, probe.Reads);
    });

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug1411_VisibleFrameSurvivesTheGapAndTextDoesNotReenterAtZeroOpacity(bool dark) => WithBar(bar =>
    {
        SettingsManager.Current.TaskbarExperience = TaskbarExperienceSettings.Default with
        {
            CapsuleBackgroundMode = CapsuleBackgroundMode.SolidColor,
            CapsuleSolidColor = dark ? "#1B1F24" : "#EDF1F6", CapsuleSolidOpacityPercent = 100
        };
        var host = new Border { Child = bar, Background = dark ? Brushes.Black : Brushes.White };
        var track = Track() with { Title = "第一段", Artist = "Player" };
        bar.ApplyAdaptiveForegroundDecision(new PlayerForegroundDecision(dark, false));
        bar.UpdateSongInfo(track);
        bar.ApplyAppearanceSettings();
        var text = (FrameworkElement)bar.FindName("SongInfoStackPanel");
        text.BeginAnimation(UIElement.OpacityProperty, null);
        text.Opacity = 1;
        byte[] Frame(string name)
        {
            host.Measure(new Size(320, 48));
            host.Arrange(new Rect(0, 0, 320, 48));
            host.UpdateLayout();
            var bitmap = new RenderTargetBitmap(640, 96, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(host);
            if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is { Length: > 0 } path)
            {
                Directory.CreateDirectory(path);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(path, $"Clip-{dark}-{name}-192.png"));
                encoder.Save(output);
            }
            var result = new byte[640 * 96 * 4];
            bitmap.CopyPixels(result, 640 * 4, 0);
            return result;
        }
        var before = Frame("playing");
        Assert.IsTrue(bar.TryHoldTrackGap(MediaSnapshot.Disconnected, false, () => Assert.Fail()));
        var during = Frame("handoff");
        CollectionAssert.AreEqual(before, during);
        bar.UpdateSongInfo(track with { Title = "Second clip", Artist = "播放器" });
        Assert.AreEqual(1d, text.Opacity);
        var after = Frame("resumed");
        Assert.IsFalse(after.AsSpan().SequenceEqual(before));
        bar.UpdateSongInfo(MediaSnapshot.Disconnected);
        Assert.IsFalse(Frame("idle").AsSpan().SequenceEqual(during));
    });

    [STATestMethod]
    public void Bug1411_DropoutAndEmptyMetadataKeepOneFrameWithoutAnOldTransportTarget() => WithBar(bar =>
    {
        var track = Track();
        var pending = track with { Title = "", Artwork = null, IsPlaying = false };
        bar.UpdateSongInfo(track);
        var title = (TextBlock)bar.FindName("SongTitle");
        var cover = (ImageBrush)bar.FindName("SongImage");
        var surface = (UIElement)bar.FindName("InteractionSurface");
        var next = (ButtonBase)bar.FindName("TaskbarNextButton");
        var previous = (ButtonBase)bar.FindName("TaskbarRestPreviousButton");
        int clicks = 0;
        bar.SkipNextRequested += (_, _) => clicks++;
        bar.SkipPreviousRequested += (_, _) => clicks++;
        Assert.IsTrue(bar.CanCommitProgressSeek(track));
        Assert.IsTrue(bar.TryHoldTrackGap(MediaSnapshot.Disconnected, false, () => Assert.Fail("Stale tick")));
        var timer = Timer(bar);
        Assert.IsTrue(bar.TryHoldTrackGap(pending, false, () => Assert.Fail("Renewed tick")));
        Assert.AreSame(timer, Timer(bar));
        Assert.IsFalse(bar.ShouldHideTaskbarWindow);
        StringAssert.Contains(title.Text, "First");
        Assert.AreSame(track.Artwork, cover.ImageSource);
        Assert.IsFalse(surface.IsHitTestVisible);
        Assert.IsFalse(bar.IsPlaying);
        Assert.IsFalse(bar.CanCommitProgressSeek(track));
        Assert.IsFalse(bar.TryHandleShiftHorizontalWheel(120));
        next.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        previous.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.AreEqual(0, clicks);
        var replacement = track with { Title = "Second" };
        Assert.IsTrue(bar.IsRestoringTrackGap(replacement));
        Assert.IsFalse(bar.IsRestoringTrackGap(replacement with { SourceId = "cloudmusic.exe" }));
        Assert.IsFalse(bar.TryHoldTrackGap(replacement, false, () => Assert.Fail()));
        Assert.IsFalse(bar.TryApplyTimelineSnapshot(replacement));
        bar.UpdateSongInfo(replacement);
        Assert.IsFalse(bar.IsRestoringTrackGap(replacement));
        Assert.IsFalse(timer.IsEnabled);
        Assert.IsTrue(surface.IsHitTestVisible);
        Assert.IsTrue(bar.IsPlaying);
        Assert.IsTrue(bar.CanCommitProgressSeek(replacement));
        next.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.AreEqual(1, clicks);
        StringAssert.Contains(title.Text, "Second");
        Assert.IsTrue(bar.TryHoldTrackGap(MediaSnapshot.Disconnected, false, () => Assert.Fail("Wrong timer")));
        typeof(TaskBarMediaControl).GetMethod("TrackGapExpired", Members)!.Invoke(bar, [timer, EventArgs.Empty]);
        Assert.IsTrue(bar.IsHoldingTrackGap);
    });

    [STATestMethod]
    public void Bug1412_SlowerPlayerTiersStillCompleteTwoReadsWithinTheTaskbarHold() => WithBar(bar =>
    {
        var budget = typeof(HardwarePerformanceTierPolicy).GetField("_currentBudget",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var prior = HardwarePerformanceTierPolicy.CurrentBudget;
        try
        {
            foreach (var tier in Enum.GetValues<HardwarePerformanceTier>())
            {
                var current = HardwarePerformanceTierPolicy.ResolveBudget(tier);
                budget.SetValue(null, current);
                bar.UpdateSongInfo(Track("cloudmusic"));
                Assert.IsTrue(bar.TryHoldTrackGap(MediaSnapshot.Disconnected, false, () => Assert.Fail()));
                var interval = Timer(bar).Interval.TotalMilliseconds;
                Assert.IsTrue(interval > 2 * Math.Round(233 * current.MediaPollIntervalMultiplier), tier.ToString());
                Assert.IsTrue(interval < 1500);
                bar.UpdateSongInfo(Track("QQMusic.exe"));
                Assert.IsFalse(bar.IsHoldingTrackGap);
            }
        }
        finally { budget.SetValue(null, prior); }
    });

    [STATestMethod]
    public void Bug1412_TrueExitCommitsConfiguredHiddenIdleOnceEvenAfterRepeatedMisses() => WithBar(bar =>
    {
        var track = Track("cloudmusic.exe");
        bar.UpdateSongInfo(track);
        int commits = 0;
        void Commit()
        {
            commits++;
            bar.UpdateSongInfo(MediaSnapshot.Disconnected);
        }
        Assert.IsTrue(bar.TryHoldTrackGap(MediaSnapshot.Disconnected, false, Commit));
        var pending = Timer(bar);
        Assert.IsTrue(pending.Interval >= NetEaseMediaProvider.TrackReadWindow);
        for (int i = 0; i < 10; i++) Assert.IsTrue(bar.TryHoldTrackGap(MediaSnapshot.Disconnected, false, Commit));
        Assert.AreSame(pending, Timer(bar));
        Assert.IsFalse(bar.ShouldHideTaskbarWindow);
        var frame = new DispatcherFrame();
        var check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        var end = DateTime.UtcNow.AddSeconds(3);
        check.Tick += (_, _) => frame.Continue = commits == 0 && DateTime.UtcNow < end;
        check.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { check.Stop(); }
        Assert.AreEqual(1, commits);
        Assert.IsFalse(pending.IsEnabled);
        Assert.IsTrue(bar.ShouldHideTaskbarWindow);
        Assert.IsNull(((ImageBrush)bar.FindName("SongImage")).ImageSource);
    });

    [STATestMethod]
    public void Bug1411_OnlyOptedInAutomaticWebPlaybackIncludesTheReentryPeriod() => WithBar(bar =>
    {
        var track = Track("Chrome.exe");
        bar.UpdateSongInfo(track);
        bool Hold(bool manual, MediaSnapshot? sample = null, TimeSpan recheck = default) =>
            bar.TryHoldTrackGap(sample ?? MediaSnapshot.Disconnected, manual, () => Assert.Fail(), recheck);
        Assert.IsFalse(Hold(false));
        SettingsManager.Current.SmtcSourceFilter = new(false, [], true);
        Assert.IsFalse(Hold(false));
        Assert.IsFalse(Hold(true));
        Assert.IsTrue(Hold(true, track with { Title = "", Artwork = null }));
        var handoff = Timer(bar).Interval;
        bar.UpdateSongInfo(track);
        Assert.IsFalse(Hold(true, track with { Title = "", Artwork = Track().Artwork }));
        Assert.IsTrue(Hold(true, track with { Title = "" }));
        Assert.AreEqual(handoff, Timer(bar).Interval);
        bar.UpdateSongInfo(track);
        SettingsManager.Current.SmtcSourceFilter = new(false, [], true, true);
        Assert.IsTrue(Hold(false));
        Assert.AreEqual(handoff, Timer(bar).Interval, "A closed tab has no pending audio admission.");
        bar.UpdateSongInfo(track);
        var recovery = TimeSpan.FromMilliseconds(1900);
        Assert.IsTrue(Hold(false, recheck: recovery));
        Assert.AreEqual(handoff + recovery, Timer(bar).Interval);
        SettingsManager.Current.SmtcSourceFilter = new(false, [], true);
        Assert.IsFalse(bar.MayHoldTrackGap(false));
        bar.UpdateSongInfo(track);
        Assert.IsFalse(Hold(true));
        SettingsManager.Current.SmtcSourceFilter = new(true, ["QQMusic.exe"], true, true);
        Assert.IsFalse(Hold(false));
    });

    [STATestMethod]
    public void Bug1411_PauseOtherOwnerUpdateAndSuspendedPresentationWinImmediately() => WithBar(bar =>
    {
        var track = Track();
        bool Hold(MediaSnapshot sample) => bar.TryHoldTrackGap(sample, false, () => bar.UpdateSongInfo(sample));
        bar.UpdateSongInfo(track);
        Assert.IsFalse(Hold(track with { Title = "", Artwork = null, SourceId = "cloudmusic.exe" }));
        Assert.IsFalse(Hold(track with { IsPlaying = false }));
        bar.UpdateSongInfo(track with { IsPlaying = false });
        Assert.IsFalse(Hold(MediaSnapshot.Disconnected));
        bar.UpdateSongInfo(track);
        Assert.IsTrue(Hold(MediaSnapshot.Disconnected));
        bar.ApplyUpdateOverlay(CapsuleUpdateBannerState.Inactive with { IsActive = true });
        Assert.IsFalse(bar.IsHoldingTrackGap);
        Assert.IsTrue(((UIElement)bar.FindName("InteractionSurface")).IsHitTestVisible);
        bar.UpdateSongInfo(track);
        Assert.IsFalse(Hold(MediaSnapshot.Disconnected));
        bar.ApplyUpdateOverlay(CapsuleUpdateBannerState.Inactive);
        bar.ApplyBackgroundPruneLevel(MemoryPruneLevel.DisplayOff);
        Assert.IsFalse(Hold(MediaSnapshot.Disconnected));
        bar.ApplyBackgroundPruneLevel(MemoryPruneLevel.None);
        bar.ApplyLayout(WindowMode.DynamicIsland, LayoutOrientation.Horizontal);
        Assert.IsFalse(Hold(MediaSnapshot.Disconnected));
    });

    [TestMethod]
    public void Bug1411_ShellRemeasurementDuringHandoffUsesTheVisibleTrackBudget()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs"));
        var budget = source.Split("TaskbarAutoPositionPolicy.AnchorBudget(")[1].Split(");")[0];
        StringAssert.Contains(budget, "(_lastSnapshot.IsConnected || MediaControl.IsHoldingTrackGap) && !_isDragging");
    }
}
