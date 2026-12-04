using System.Collections.ObjectModel;
using AFMediaBar.Classes.Models;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class TaskbarVolumeSessionTests
{
    private static ApplicationVolumeSnapshot Volume(string id, int percent) => new(id, id, percent, false, true, null);

    [TestMethod]
    public void ChangingSourceDropsPendingDragAndRejectsItsDelayedReadEvenAfterSwitchingBack()
    {
        var session = new TaskbarVolumeSession();
        var first = session.SourceVersion;
        session.AcceptRead(first, Volume("player-a", 48));
        session.Queue(75);
        session.Reset();
        session.AcceptRead(session.SourceVersion, Volume("player-b", 21));
        Assert.IsNull(session.TakePending());
        Assert.IsFalse(session.AcceptRead(first, Volume("player-a", 50)));
        Assert.AreEqual("player-b", session.Current?.ProcessName);
        session.Reset();
        Assert.IsFalse(session.AcceptRead(first, Volume("player-a", 75)));
    }

    [TestMethod]
    public void CommittedDragKeepsItsOwnProcessAndCannotConfirmAnOlderOrFailedRequest()
    {
        var session = new TaskbarVolumeSession();
        session.AcceptRead(session.SourceVersion, Volume("player-a", 33));
        session.Queue(65);
        var first = session.TakePending()!;
        session.Queue(78);
        var latest = session.TakePending()!;
        Assert.IsFalse(session.IsCurrent(first));
        Assert.IsTrue(session.IsCurrent(latest));
        Assert.AreEqual(33, session.Current?.VolumePercent);
        session.AcceptRead(session.SourceVersion, Volume("replacement-process", 22));
        Assert.IsFalse(session.IsCurrent(latest));
        Assert.AreEqual("player-a", latest.ProcessName);
        Assert.AreEqual(78, latest.Percent);
        Assert.AreEqual(22, session.Current?.VolumePercent);
    }

    [TestMethod]
    public void OpeningReadCannotOverwriteNewWheelIntentOrItsCompletedWrite()
    {
        var session = new TaskbarVolumeSession();
        var source = session.SourceVersion;
        session.AcceptRead(source, Volume("player-a", 45));
        var openingEdit = session.EditVersion;
        session.Queue(49);
        var write = session.TakePending()!;
        Assert.IsTrue(session.AcceptRefresh(source, openingEdit, Volume("player-a", 45)));
        Assert.AreEqual(49, session.DisplayedPercent);
        Assert.IsTrue(session.IsCurrent(write));
        session.ConfirmPercent(write.Percent);
        session.FinishWrite();
        Assert.IsTrue(session.AcceptRefresh(source, openingEdit, Volume("player-a", 45)));
        Assert.AreEqual(49, session.DisplayedPercent);
        session.AcceptRefresh(source, session.EditVersion, Volume("player-a", 53));
        Assert.AreEqual(53, session.DisplayedPercent);
    }

    [TestMethod]
    public void MixerRefreshPreservesRowsAndAnActiveEditWithoutIssuingAVolumeCommand()
    {
        int commands = 0;
        var a = new ApplicationVolumeItemViewModel(Volume("a", 50), (_, _, _) => commands++);
        var b = new ApplicationVolumeItemViewModel(Volume("b", 40), (_, _, _) => commands++);
        var rows = new ObservableCollection<ApplicationVolumeItemViewModel> { a, b };
        int collectionChanges = 0;
        rows.CollectionChanged += (_, _) => collectionChanges++;
        a.SetApplyImmediately(true);
        a.VolumePercent = 60;
        a.Synchronize(Volume("a", 50) with { DisplayName = "Player A" }, true);
        AudioControlViewModel.ReconcileItems(rows, [a, b]);
        Assert.AreEqual(0, collectionChanges);
        Assert.AreSame(a, rows[0]);
        Assert.AreEqual(60, a.VolumePercent);
        Assert.AreEqual("Player A", a.DisplayName);

        a.SetApplyImmediately(false);
        a.Synchronize(Volume("a", 58), true);
        AudioControlViewModel.ReconcileItems(rows, [b, a]);
        Assert.AreSame(a, rows[1]);
        Assert.AreEqual(1, collectionChanges);
        Assert.AreEqual(58, a.VolumePercent);
        Assert.AreEqual(1, commands);
    }
}
