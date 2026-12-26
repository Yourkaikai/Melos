using System.IO;
using System.Xml.Linq;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class ConnectionLaunchTests
{
    private static QuickLaunchEntry Exe(string name, string? source = null) =>
        new(name, name, QuickLaunchTargetKind.Executable, @"C:\Music\" + name + ".exe", source);

    [TestMethod]
    public void Bug925_SelectedGuideNeverOpensAnUnrelatedDefault()
    {
        var qq = Exe("QQMusic");
        var netease = Exe("cloudmusic");
        var entries = new QuickLaunchSettings([qq]);
        var other = ConnectionLaunchPolicy.Resolve("netease", entries, []);
        Assert.IsNull(other.Direct);
        Assert.AreSame(qq, other.Menu.Single());
        Assert.AreSame(netease, ConnectionLaunchPolicy.Resolve("netease", entries, [netease]).Direct);
        Assert.AreSame(qq, ConnectionLaunchPolicy.Resolve("qqmusic", entries, []).Direct);
        Assert.AreSame(qq, ConnectionLaunchPolicy.Resolve(null, entries, []).Direct);
        Assert.IsFalse(ConnectionLaunchPolicy.Resolve("netease", QuickLaunchSettings.Default, []).Visible);
        var duplicate = netease with { Target = @"D:\Other\cloudmusic.exe" };
        var choice = ConnectionLaunchPolicy.Resolve("netease", new([qq, netease, duplicate]), []);
        Assert.IsNull(choice.Direct);
        CollectionAssert.AreEqual(new[] { netease, duplicate }, choice.Menu.ToArray());
    }

    [TestMethod]
    public void Bug925_ExplicitIdentityAndPackagedAppsBeatNamesAndTheGenericMenuCap()
    {
        var app = new QuickLaunchEntry("s", "My player", QuickLaunchTargetKind.AppUserModelId,
            "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify");
        var configured = Enumerable.Range(0, 13).Select(n => Exe("other" + n)).Append(app).ToArray();
        Assert.AreSame(app, ConnectionLaunchPolicy.Resolve("spotify", new(configured), []).Direct);
        Assert.AreEqual(QuickOpenMenuPolicy.MaximumItems, ConnectionLaunchPolicy.Resolve(null, new(configured), []).Menu.Count);
        var shortcut = new QuickLaunchEntry("custom", "Music", QuickLaunchTargetKind.Shortcut,
            @"C:\Music\custom.lnk", "Tencent.QQMusic");
        Assert.IsTrue(ConnectionLaunchPolicy.Matches("qqmusic", shortcut));
        Assert.IsFalse(ConnectionLaunchPolicy.Matches("qqmusic", Exe("QQMusic", "cloudmusic.exe")));
        Assert.IsFalse(ConnectionLaunchPolicy.Matches("qqmusic", Exe("QQMusicHelper")));
        Assert.IsFalse(ConnectionLaunchPolicy.Matches("netease", Exe("unrelated") with { DisplayName = "网易云音乐" }));
    }

    [TestMethod]
    public void Bug925_OnlyDirectLocalPlayerPathsAreAutoDetected()
    {
        Assert.IsTrue(ConnectionLaunchPolicy.IsLocalTarget(@"D:\Program Files\CloudMusic.exe", "cloudmusic.exe"));
        foreach (var value in new[] { null, "cloudmusic.exe", @"\\host\music\cloudmusic.exe",
            @"C:\cloudmusic.exe --startup", @"C:\cloudmusic.exe:cloudmusic.exe", @"C:\another.exe" })
            Assert.IsFalse(ConnectionLaunchPolicy.IsLocalTarget(value, "cloudmusic.exe"), value);
    }

    [TestMethod]
    public void EditorHasOneAccessibleSelectorAndTwoEqualButtons()
    {
        var views = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views"));
        var page = XElement.Load(Path.Combine(views, "Pages/DisplayModesPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var header = page.Descendants().Single(el => (string?)el.Attribute(x + "Name") == "EditorHeader");
        Assert.IsFalse(header.Descendants().Any(el => (string?)el.Attribute(x + "Name") == "EditLabel"));
        Assert.AreEqual(3, header.Descendants().Count(el => el.Name.LocalName == "RadioButton" && el.Attribute("AutomationProperties.Name") != null));
        Assert.AreEqual(2, header.Elements().Count(el => el.Name.LocalName == "Button" && (string?)el.Attribute("Width") == "40"));
        var tray = XElement.Load(Path.Combine(views, "Windows/MainWindow.xaml")).Descendants()
            .Single(el => (string?)el.Attribute(x + "Name") == "TrayMenu");
        Assert.IsTrue(tray.Elements().Any(el => (string?)el.Attribute(x + "Name") == "TrayRestoreDesktopCardInput"));
        Assert.IsTrue(tray.Elements().Any(el => (string?)el.Attribute("Command") == "{Binding ViewModel.ExitApplicationCommand}"));
    }
}
