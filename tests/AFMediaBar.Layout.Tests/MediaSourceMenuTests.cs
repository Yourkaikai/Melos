using System.Windows;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using CommunityToolkit.Mvvm.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MenuItem = Wpf.Ui.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class MediaSourceMenuTests
{
    private static readonly MediaSessionOption[] Sessions =
    [
        new("first", "browser", "Example A", false, false),
        new("second", "browser", "Example B", true, true)
    ];

    private static void Click(MenuItem item) =>
        item.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent, item));

    [STATestMethod]
    public void Bug393_EmptyStateOffersHelpAndReconnectWithoutADeadSeparator()
    {
        var menu = new MenuItem();
        var opened = new List<string?>();
        int reconnected = 0;
        var reconnect = new RelayCommand(() => reconnected++);
        MediaSourceMenu.Populate(menu, [], null, new RelayCommand(() => Assert.Fail()), reconnect, opened.Add);

        Assert.AreEqual(3, menu.Items.Count);
        Assert.IsFalse(((MenuItem)menu.Items[0]).IsEnabled);
        var guide = (MenuItem)menu.Items[1];
        Assert.AreEqual(Translations.Get("Menu.MediaSource.ConnectionGuide"), guide.Header);
        Click(guide);
        Assert.AreEqual(1, opened.Count);
        Assert.IsNull(opened[0]);
        Assert.AreEqual(0, reconnected);
        var retry = (MenuItem)menu.Items[2];
        Assert.AreSame(reconnect, retry.Command);
        retry.Command!.Execute(null);
        Assert.AreEqual(1, reconnected);
    }

    [STATestMethod]
    public void Bug393_MultipleSessionsKeepTheirOwnKeyAndHelpRemainsAvailable()
    {
        var menu = new MenuItem();
        string? selected = null;
        var select = new RelayCommand<string>(key => selected = key);
        var opened = new List<string?>();
        MediaSourceMenu.Populate(menu, Sessions, [], select, new RelayCommand(() => Assert.Fail()), opened.Add);

        Assert.AreEqual(4, menu.Items.Count);
        for (int i = 0; i < Sessions.Length; i++)
        {
            var item = (MenuItem)menu.Items[i];
            Assert.AreEqual(Sessions[i].DisplayName, ((System.Windows.Controls.TextBlock)item.Header).Text);
            Assert.IsNull(item.ToolTip);
            Assert.IsTrue(item.IsCheckable);
            Assert.AreEqual(Sessions[i].IsSelected, item.IsChecked);
            Assert.AreSame(select, item.Command);
            item.Command!.Execute(item.CommandParameter);
            Assert.AreEqual(Sessions[i].Key, selected);
        }
        Assert.IsInstanceOfType<Separator>(menu.Items[2]);
        Click((MenuItem)menu.Items[3]);
        Assert.AreEqual(1, opened.Count);
        Assert.IsNull(opened[0]);
    }

    [STATestMethod]
    public void Bug454_TitledSourceCanBeIdentifiedAndSelectedWithoutChangingItsKey()
    {
        var menu = new MenuItem();
        string? selected = null;
        var option = new MediaSessionOption("second", "Spotify.exe", "Spotify (2)", true, false, " A_B\r\nC ");
        MediaSourceMenu.Populate(menu, [option], [], new RelayCommand<string>(key => selected = key),
            new RelayCommand(() => Assert.Fail()), _ => Assert.Fail());
        var item = (MenuItem)menu.Items[0];
        var header = (System.Windows.Controls.TextBlock)item.Header;
        Assert.AreEqual("Spotify (2) · A_B C", header.Text);
        Assert.AreEqual(header.Text, System.Windows.Automation.AutomationProperties.GetName(item));
        Assert.AreEqual(TextTrimming.CharacterEllipsis, header.TextTrimming);
        Assert.AreEqual("A_B C", item.ToolTip);
        item.Command!.Execute(item.CommandParameter);
        Assert.AreEqual(option.Key, selected);
    }

    [STATestMethod]
    public void Bug393_RefreshKeepsEachDiagnosticBoundToItsOwnPlayer()
    {
        var menu = new MenuItem();
        var opened = new List<string?>();
        var unused = new RelayCommand(() => Assert.Fail());
        var players = Enumerable.Range(1, 5).Select(i =>
            new UnconnectedPlayerDiagnostic($"id{i}", $"Player {i}", "app", i % 2 == 0, false, "guide")).ToArray();
        MediaSourceMenu.Populate(menu, Sessions, players, unused, unused, opened.Add);
        Assert.AreEqual(7, menu.Items.Count);
        Assert.IsInstanceOfType<Separator>(menu.Items[2]);
        for (int i = 0; i < 4; i++)
        {
            var item = (MenuItem)menu.Items[i + 3];
            var key = players[i].IsFilteredByAllowList ? "Menu.MediaSource.FilteredItem" : "Menu.MediaSource.UnconnectedItem";
            Assert.AreEqual(Translations.Format(key, players[i].DisplayName), item.Header);
            Assert.IsNull(item.Command);
            Click(item);
            Assert.AreEqual(players[i].PlayerId, opened[i]);
        }
        MediaSourceMenu.Populate(menu, [], [players[4]], unused, unused, opened.Add);
        Assert.AreEqual(1, menu.Items.Count);
        Click((MenuItem)menu.Items[0]);
        CollectionAssert.AreEqual(players.Select(p => p.PlayerId).ToArray(), opened);
    }

    [STATestMethod]
    public void Bug398_CheckedPlayerWithAnEmptyTitleKeepsItsOwnGuide()
    {
        var diagnostics = RunningPlayerDiagnosticPolicy.Evaluate(["Spotify", "SodaMusic"], ["SodaMusic"], [],
            ["Spotify.exe"], default, ["Spotify.exe"]);
        var spotify = diagnostics.Single(item => item.PlayerId == "spotify");
        Assert.AreEqual(PlayerDiagnosticState.ConnectedEmptyTitle, spotify.State);
        var session = new MediaSessionOption("remote/one", "Spotify.exe", "Spotify", false, true, " ");
        var menu = new MenuItem();
        var opened = new List<string?>();
        var unused = new RelayCommand(() => Assert.Fail());
        MediaSourceMenu.Populate(menu, [session], diagnostics, unused, unused, opened.Add);
        Assert.IsTrue(((MenuItem)menu.Items[0]).IsChecked);
        Assert.AreEqual(session.Key, ((MenuItem)menu.Items[0]).CommandParameter);
        Assert.AreEqual(Translations.Format("Menu.MediaSource.AudioOnlyItem", diagnostics[0].DisplayName),
            ((MenuItem)menu.Items[2]).Header);
        var pending = (MenuItem)menu.Items[3];
        Assert.AreEqual(Translations.Format("Menu.MediaSource.TitlePendingItem", spotify.DisplayName), pending.Header);
        Assert.IsTrue(pending.IsEnabled);
        Click(pending);
        Assert.AreEqual("spotify", opened.Single());
    }

    [STATestMethod]
    [DataRow(PlayerDiagnosticState.ConnectedEmptyTitle, "Menu.MediaSource.TitlePendingItem")]
    [DataRow(PlayerDiagnosticState.FilteredByAllowList, "Menu.MediaSource.FilteredItem")]
    [DataRow(PlayerDiagnosticState.PlayingWithoutSmtc, "Menu.MediaSource.AudioOnlyItem")]
    [DataRow(PlayerDiagnosticState.RunningWithoutSmtc, "Menu.MediaSource.UnconnectedItem")]
    public void Bug398_OnlyMatchingSessionsOverrideDiagnostics(PlayerDiagnosticState state, string expected)
    {
        var player = new UnconnectedPlayerDiagnostic("spotify", "Spotify", "Spotify", false, false, "guide",
            state, "remote.source");
        var browser = new MediaSessionOption("remote.source", "chrome.exe", "Spotify", true, true, "Web", IsBrowser: true);
        var menu = new MenuItem();
        var unused = new RelayCommand(() => Assert.Fail());
        MediaSourceMenu.Populate(menu, [browser], [player], unused, unused, _ => Assert.Fail());
        Assert.AreEqual(Translations.Format(expected, player.DisplayName), ((MenuItem)menu.Items[2]).Header);
        var remote = new MediaSessionOption("other-key", "REMOTE.SOURCE", "Player", false, false);
        MediaSourceMenu.Populate(menu, [browser, remote], [player], unused, unused, _ => Assert.Fail());
        Assert.AreEqual(Translations.Format("Menu.MediaSource.TitlePendingItem", player.DisplayName),
            ((MenuItem)menu.Items[3]).Header);
    }

    [STATestMethod]
    public void Bug398_ReadySiblingClearsStaleWarningBeforeApplyingTheFourItemLimit()
    {
        var stale = RunningPlayerDiagnosticPolicy.Evaluate(["Spotify"], [], [], [], default).Single();
        var pending = new MediaSessionOption("one", "Spotify.exe", "Spotify", false, true);
        var ready = new MediaSessionOption("two", "SpotifyAB.SpotifyMusic!App", "Spotify (2)", true, false, "Track");
        var others = Enumerable.Range(1, 4).Select(i =>
            new UnconnectedPlayerDiagnostic($"id{i}", $"Player {i}", "app", false, false, "guide")).ToArray();
        var menu = new MenuItem();
        var opened = new List<string?>();
        var unused = new RelayCommand(() => Assert.Fail());
        MediaSourceMenu.Populate(menu, [pending, ready], [stale, .. others], unused, unused, opened.Add);
        Assert.AreEqual(7, menu.Items.Count);
        for (int i = 0; i < 4; i++) Click((MenuItem)menu.Items[3 + i]);
        CollectionAssert.AreEqual(others.Select(player => player.PlayerId).ToArray(), opened);

        MediaSourceMenu.Populate(menu, [ready], [stale], unused, unused, opened.Add);
        var guide = (MenuItem)menu.Items[2];
        Assert.AreEqual(Translations.Get("Menu.MediaSource.ConnectionGuide"), guide.Header);
        Click(guide);
        Assert.IsNull(opened.Last());
    }

    [STATestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void Bug403_AnUntitledAllowedSourceKeepsTheOtherSourceBlocked(bool manual, bool differentPlayer)
    {
        const string allowed = "VideoLAN.VLC!Allowed", blocked = "VideoLAN.VLC!Other";
        var filter = new SmtcSourceFilterSettings(true, [allowed, "Spotify.exe"], true);
        var diagnostic = RunningPlayerDiagnosticPolicy.Evaluate(["vlc"], [], [],
            [allowed, blocked], filter, [allowed]).Single();
        Assert.AreEqual(blocked, diagnostic.SourceId);
        Assert.AreEqual(PlayerDiagnosticState.FilteredByAllowList, diagnostic.State);
        var vlc = new MediaSessionOption("vlc.key", allowed, "VLC", false, !differentPlayer);
        var spotify = new MediaSessionOption("spotify.key", "Spotify.exe", "Spotify", true, true, "Song");
        MediaSessionOption[] sessions = differentPlayer ? [vlc, spotify] : [vlc];
        var current = sessions.Single(s => s.IsSelected);
        var snapshot = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = current.SourceId, Title = current.TrackTitle
        };
        var menu = new MenuItem();
        var unused = new RelayCommand(() => Assert.Fail());
        string? target = null;
        MediaSourceMenu.Populate(menu, sessions, [diagnostic], unused, unused, id => target = id);
        var item = (MenuItem)menu.Items[sessions.Length + 1];
        Click(item);
        Assert.AreEqual("vlc", target);
        var panel = ConnectionPanelStatePolicy.ResolveGuide(snapshot, [diagnostic], sessions,
            manual, target, true, false, target, filter);
        Assert.AreEqual(ConnectionPanelState.FilteredByAllowList, panel.State);
        Assert.AreEqual(blocked, panel.Diagnostic?.SourceId);
        Assert.AreEqual(manual, panel.ShowRestoreAutoFollow);
        Assert.AreEqual(Translations.Format("Menu.MediaSource.FilteredItem", "VLC"), item.Header);
    }

    [STATestMethod]
    [DataRow("VideoLAN.VLC!Other", "Song", "ConnectionGuide")]
    [DataRow("VideoLAN.VLC!Other", "", "TitlePendingItem")]
    [DataRow("VideoLAN.VLC!Allowed", "Song", "ConnectionGuide")]
    [DataRow("SpotifyAB.SpotifyMusic!App", "", "TitlePendingItem")]
    public void Bug403_SameAllowedSourceOrReadyPlayerClearsStaleBlock(string source, string title, string key)
    {
        bool spotify = source.StartsWith("Spotify", StringComparison.Ordinal);
        var filter = new SmtcSourceFilterSettings(true, [], true);
        var diagnostic = RunningPlayerDiagnosticPolicy.Evaluate([spotify ? "Spotify" : "vlc"], [], [],
            [spotify ? "Spotify.exe" : "VideoLAN.VLC!Other"], filter).Single();
        var menu = new MenuItem();
        var unused = new RelayCommand(() => Assert.Fail());
        var option = new MediaSessionOption("remote-key", source, diagnostic.DisplayName, false, true, title);
        MediaSourceMenu.Populate(menu, [option], [diagnostic], unused, unused, _ => Assert.Fail());
        Assert.AreEqual(Translations.Format("Menu.MediaSource." + key, diagnostic.DisplayName),
            ((MenuItem)menu.Items[2]).Header);
    }
}
