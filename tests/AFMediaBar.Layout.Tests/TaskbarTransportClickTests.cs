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
        control.RequestPlaybackAsync = playing =>
        {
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
        control.RequestPlaybackAsync = target =>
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
        control.RequestPlaybackAsync = target => { requests.Add(target); return Task.FromResult(false); };
        var button = (ButtonBase)control.FindName("TaskbarRestPlayPauseButton");
        var icon = (HiFiTransportIcon)control.FindName("TaskbarRestPlayPauseMorph");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsTrue(icon.IsPlaying);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        CollectionAssert.AreEqual(new[] { false, false }, requests);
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
