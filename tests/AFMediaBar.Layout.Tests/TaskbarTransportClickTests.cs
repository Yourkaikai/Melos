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
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Send(bool playing)
        {
            requested.Add(playing);
            return reply.Task;
        }
        var pause = MainWindowViewModel.CreateTransportCommand(() => Send(false));
        var resume = MainWindowViewModel.CreateTransportCommand(() => Send(true));
        control.PlayPauseRequested += (_, play) =>
        {
            var command = play ? resume : pause;
            if (command.CanExecute(null))
                command.Execute(null);
        };

        var rest = (ButtonBase)control.FindName("TaskbarRestPlayPauseButton");
        var hover = (ButtonBase)control.FindName("TaskbarPlayPauseButton");
        rest.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsTrue(pause.IsRunning);
        control.UpdateSongInfo(track);
        hover.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        rest.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsTrue(resume.IsRunning);
        control.UpdateSongInfo(track with { Title = "Next track" });
        hover.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        reply.SetResult();
        CollectionAssert.AreEqual(new[] { false, true, false, false }, requested);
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
