using System.Windows;
using System.Windows.Controls.Primitives;
using AFMediaBar.Classes.Models;
using AFMediaBar.Components;
using AFMediaBar.ViewModels.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class TaskbarTransportClickTests
{
    [STATestMethod]
    public void RapidClicksAcrossRestAndHoverButtonsFollowTheDisplayedPlaybackState()
    {
        var control = new TaskBarMediaControl();
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, CanPlayPause = true,
            SourceId = "test-player", Title = "First track"
        };
        control.UpdateSongInfo(track);
        var requested = new List<bool>();
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        control.RequestPlaybackAsync = (source, playing) =>
        {
            Assert.AreEqual(track.SourceId, source);
            requested.Add(playing);
            return reply.Task;
        };

        var rest = (ButtonBase)control.FindName("TaskbarRestPlayPauseButton");
        var hover = (ButtonBase)control.FindName("TaskbarPlayPauseButton");
        rest.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        control.UpdateSongInfo(track);
        hover.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        rest.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        control.UpdateSongInfo(track with { Title = "Next track" });
        hover.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        reply.SetResult(true);
        CollectionAssert.AreEqual(new[] { false, true, false, false }, requested);
    }

    [STATestMethod]
    public void AimpIntentPreservesRapidDoubleClickWithoutFakingThePlaybackGlyph()
    {
        var control = new TaskBarMediaControl();
        var now = DateTimeOffset.UtcNow;
        var current = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, CanPlayPause = true, AimpRemoteReadStartedAt = 1,
            SourceId = "AIMP.exe", Title = "Fixture", Position = 6, Duration = 110, PlaybackRate = 1,
            TimelineUpdatedAt = now.AddSeconds(-1)
        };
        var requests = new List<bool>();
        control.RequestPlaybackAsync = (_, target) =>
        {
            requests.Add(target);
            return Task.FromResult(true);
        };
        var button = (ButtonBase)control.FindName("TaskbarRestPlayPauseButton");
        var icon = (HiFiTransportIcon)control.FindName("TaskbarRestPlayPauseMorph");
        void Click() => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        control.UpdateSongInfo(current);
        Click();
        Assert.IsTrue(icon.IsPlaying, "no native pause was observed");
        // Even a late read with a newer publication timestamp cannot settle a click
        // when its native sampling began before the command was sent.
        control.UpdateSongInfo(current with { TimelineUpdatedAt = now.AddSeconds(1) });
        Click();
        CollectionAssert.AreEqual(new[] { false, true }, requests);

        control.UpdateSongInfo(current with
        {
            IsPlaying = false, TimelineUpdatedAt = now.AddSeconds(2),
            AimpRemoteReadStartedAt = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency
        });
        Assert.IsFalse(icon.IsPlaying, "even contrary evidence updates the displayed state");
        Click();
        CollectionAssert.AreEqual(new[] { false, true, true }, requests, "the fresh native pause replaced stale intent");
    }

    [STATestMethod]
    public void ASourceNamedAimpDoesNotGainNativeAuthorityByName()
    {
        var control = new TaskBarMediaControl();
        control.UpdateSongInfo(MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, CanPlayPause = true,
            SourceId = "AIMP.exe", Title = "Only a named system media session"
        });
        control.RequestPlaybackAsync = (_, _) => Task.FromResult(true);
        var button = (ButtonBase)control.FindName("TaskbarRestPlayPauseButton");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsFalse(((HiFiTransportIcon)control.FindName("TaskbarRestPlayPauseMorph")).IsPlaying);
    }

    [STATestMethod]
    public void AppleClicksRememberThePendingIntentAndDisplayTheReportedState()
    {
        var control = new TaskBarMediaControl();
        control.UpdateSongInfo(MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = false, CanPlayPause = true,
            SourceId = "AppleInc.AppleMusicWin_nzyj5cx40ttqa!App", Title = "Track"
        });
        var requests = new List<bool>();
        var first = new TaskCompletionSource<bool>();
        control.RequestPlaybackAsync = (_, target) =>
        {
            requests.Add(target);
            return requests.Count == 1 ? first.Task : Task.FromResult(false);
        };
        var button = (ButtonBase)control.FindName("TaskbarPlayPauseButton");
        var icon = (HiFiTransportIcon)control.FindName("TaskbarPlayPauseMorph");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsFalse(icon.IsPlaying);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        first.SetResult(true);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        CollectionAssert.AreEqual(new[] { true, false, true }, requests);
        Assert.IsFalse(icon.IsPlaying);
    }

    [STATestMethod]
    public void RejectedPauseRestoresThePauseActionWithoutAnotherSnapshot()
    {
        var control = new TaskBarMediaControl();
        control.UpdateSongInfo(MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, CanPlayPause = true, SourceId = "test-player", Title = "Track"
        });
        var requests = new List<bool>();
        control.RequestPlaybackAsync = (_, target) => { requests.Add(target); return Task.FromResult(false); };
        var button = (ButtonBase)control.FindName("TaskbarRestPlayPauseButton");
        var icon = (HiFiTransportIcon)control.FindName("TaskbarRestPlayPauseMorph");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsTrue(icon.IsPlaying);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        CollectionAssert.AreEqual(new[] { false, false }, requests);
    }

    [STATestMethod]
    public void RejectedPauseImmediatelyRestoresBothCapsuleButtons()
    {
        var control = new TaskBarMediaControl();
        control.UpdateSongInfo(MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, CanPlayPause = true, SourceId = "player-a", Title = "A"
        });
        var requested = new List<bool>();
        control.RequestPlaybackAsync = (_, play) => { requested.Add(play); return Task.FromResult(false); };
        var button = (ButtonBase)control.FindName("TaskbarRestPlayPauseButton");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsTrue(((HiFiTransportIcon)control.FindName("TaskbarRestPlayPauseMorph")).IsPlaying);
        Assert.IsTrue(((HiFiTransportIcon)control.FindName("TaskbarPlayPauseMorph")).IsPlaying);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        CollectionAssert.AreEqual(new[] { false, false }, requested);
    }

    [STATestMethod]
    public void APreviousSourceRejectionCannotSettleTheNewPause()
    {
        var control = new TaskBarMediaControl();
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, CanPlayPause = true, SourceId = "player-a", Title = "Track"
        };
        control.UpdateSongInfo(track);
        var first = new TaskCompletionSource<bool>();
        var second = new TaskCompletionSource<bool>();
        control.RequestPlaybackAsync = (source, _) => source == "player-a" ? first.Task : second.Task;
        var button = (ButtonBase)control.FindName("TaskbarPlayPauseButton");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        control.UpdateSongInfo(track with { SourceId = "player-b" });
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        first.SetResult(false);
        Assert.IsFalse(((HiFiTransportIcon)control.FindName("TaskbarPlayPauseMorph")).IsPlaying);
        second.SetResult(true);
    }

    [STATestMethod]
    public void RepeatedSkipClicksReachTheCommandWhileThePlayerIsBusy()
    {
        var control = new TaskBarMediaControl();
        control.UpdateSongInfo(MediaSnapshot.Disconnected with
        {
            IsConnected = true, CanSkipPrevious = true, CanSkipNext = true, SourceId = "test-player"
        });
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new List<string>();
        Task Send(string direction)
        {
            requested.Add(direction);
            return reply.Task;
        }
        var previous = MainWindowViewModel.CreateTransportCommand(() => Send("Previous"));
        var next = MainWindowViewModel.CreateTransportCommand(() => Send("Next"));
        control.SkipPreviousRequested += (_, _) => { if (previous.CanExecute(null)) previous.Execute(null); };
        control.SkipNextRequested += (_, _) => { if (next.CanExecute(null)) next.Execute(null); };

        foreach (var name in new[] { "TaskbarRestNextButton", "TaskbarNextButton",
                                     "TaskbarPreviousButton", "TaskbarRestPreviousButton" })
        {
            var button = (ButtonBase)control.FindName(name);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        Assert.IsTrue(next.IsRunning && previous.IsRunning);
        reply.SetResult();
        CollectionAssert.AreEqual(new[] { "Next", "Next", "Previous", "Previous" }, requested);
    }
}
