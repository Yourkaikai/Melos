using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 覆盖分组跳转、账号和来源的搜索落点。/ Covers group navigation and the actual account and source search destinations.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SettingsJourneyTests
{
    private const string Accounts = "Common.Group.QQMusicFavorite";

    [DataTestMethod]
    [DataRow("登录", "")]
    [DataRow("登入", "")]
    [DataRow("account", "")]
    [DataRow("sign in", "")]
    [DataRow("login", "")]
    [DataRow("微信", "Media.QQMusicFavorite.QrLogin.WeChatButton")]
    [DataRow("WeChat", "Media.QQMusicFavorite.QrLogin.WeChatButton")]
    [DataRow("QQ音乐登录", "Media.QQMusicFavorite.QrLogin.Title")]
    [DataRow("QQ Music login", "Media.QQMusicFavorite.QrLogin.Title")]
    [DataRow("網易雲登入", "Media.NetEaseFavorite.QrLogin.Title")]
    [DataRow("NetEase login", "Media.NetEaseFavorite.QrLogin.Title")]
    [DataRow("Cookie", "Media.QQMusicFavorite.Cookie.Label")]
    [DataRow("sign out", "Media.QQMusicFavorite.QrLogin.SignOut")]
    [DataRow("重新驗證", "Media.QQMusicFavorite.Save")]
    public void Bug224_AccountActionComesBeforeUnrelatedSponsorsAndStartup(string query, string target)
    {
        foreach (var lang in new[] { LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.TraditionalChinese, LocalizationLanguage.English })
        {
            var hits = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Build(lang));
            Assert.IsTrue(hits.Count > 0, $"{lang} / {query}");
            Assert.AreEqual(Accounts, hits[0].GroupKey, $"{lang} / {query}");
            Assert.AreEqual(target, hits[0].TargetKey, $"{lang} / {query}");
            Assert.AreEqual(hits.Count, hits.Select(h => (h.Page, h.Mode, h.GroupKey, h.Title)).Distinct().Count());
        }
    }

    [STATestMethod]
    public void Bug224_SignOutActionsAreDistinctAndUnavailableAccountsHaveASafeFallback()
    {
        var qqLogin = Action("Media.QQMusicFavorite.QrLogin.Button");
        var wechatLogin = Action("Media.QQMusicFavorite.QrLogin.WeChatButton");
        var netEaseLogin = Action("Media.NetEaseFavorite.QrLogin.Button");
        const string signOut = "Media.QQMusicFavorite.QrLogin.SignOut";
        const string qq = "Media.QQMusicFavorite.QrLogin.SignOutName";
        const string netEase = "Media.NetEaseFavorite.QrLogin.SignOutName";
        var leaveQq = Action(signOut);
        var leaveNetEase = Action(signOut);
        AutomationProperties.SetName(leaveQq, Translations.Get(qq));
        AutomationProperties.SetName(leaveNetEase, Translations.Get(netEase));
        var group = Group(new CheckBox(), qqLogin, wechatLogin, leaveQq, netEaseLogin, leaveNetEase);

        Assert.AreSame(qqLogin, Locate(group, Accounts).Focus);
        Assert.AreSame(wechatLogin, Locate(group, "Media.QQMusicFavorite.QrLogin.WeChatButton").Focus);
        Assert.AreSame(leaveNetEase, Locate(group, netEase).Focus);
        Assert.AreSame(leaveQq, Locate(group, qq).Focus);
        leaveQq.Visibility = Visibility.Collapsed;
        Assert.AreSame(leaveNetEase, Locate(group, signOut).Focus);
        Assert.AreSame(qqLogin, Locate(group, qq).Focus);
        leaveNetEase.Visibility = Visibility.Collapsed;
        var fallback = Locate(group, netEase);
        Assert.AreSame(netEaseLogin, fallback.Focus);
        Assert.AreEqual(Translations.Get("Media.QQMusicFavorite.Status.NotConfigured"), fallback.Notice);
    }

    [STATestMethod]
    public void Bug224_ManualLoginOpensOnlyItsEditorAndRespectsTheDisabledHeart()
    {
        const string enabled = "Media.QQMusicFavorite.Enabled.Title";
        var toggle = new CheckBox { IsChecked = false };
        var field = new PasswordBox { Password = "synthetic-draft" };
        var verify = Action("Media.QQMusicFavorite.Reverify");
        var editor = Card("Media.QQMusicFavorite.Cookie.Title", new StackPanel { Children = { field, verify } });
        var group = Group(new SettingsRow { Title = Translations.Get(enabled), Content = toggle }, editor);
        const string key = "Media.QQMusicFavorite.Cookie.Label";

        Assert.AreSame(field, Locate(group, key).Focus);
        Assert.IsTrue(editor.IsExpanded);
        Assert.AreSame(verify, Locate(group, "Media.QQMusicFavorite.Save").Focus);
        Assert.AreEqual("synthetic-draft", field.Password);
        Assert.IsFalse(SettingsSearchIndex.Entries.Any(h => h.Title.Contains(field.Password) || h.Description.Contains(field.Password)));
        editor.IsEnabled = false;
        var blocked = Locate(group, key);
        Assert.AreSame(toggle, blocked.Focus);
        StringAssert.Contains(blocked.Notice, Translations.Get(enabled));
        Assert.IsFalse(toggle.IsChecked);
    }

    [DataTestMethod]
    [DataRow("已检测来源", "Media.SourceList.Title")]
    [DataRow("source list", "Media.SourceList.Title")]
    [DataRow("检测到未连接的音乐播放器", "Media.Diagnostic.Title")]
    [DataRow("Add to launch list", "Media.SourceList.AddToQuickLaunch")]
    [DataRow("加入打开列表", "Media.SourceList.AddToQuickLaunch")]
    [DataRow("加入開啟清單", "Media.SourceList.AddToQuickLaunch")]
    [DataRow("添加到菜单", "Media.SourceList.AddToQuickLaunch")]
    [DataRow("加入選單", "Media.SourceList.AddToQuickLaunch")]
    [DataRow("Add to menu", "Media.SourceList.AddToQuickLaunch")]
    [DataRow("重新检测", "Media.Diagnostic.Refresh")]
    [DataRow("notification monitor", "Media.Notification.FixedMonitor.Title")]
    [DataRow("通知顯示器", "Common.TargetMonitor")]
    public void Bug225_TheNamedActionIsTheFirstResult(string query, string target)
    {
        var hit = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries).First();
        Assert.AreEqual(target, hit.TargetKey);
        if (target == "Common.TargetMonitor")
            Assert.AreEqual("Common.Group.TrackChangeNotification", hit.GroupKey);
    }

    [DataTestMethod]
    [DataRow("Windows startup apps")]
    [DataRow("Windows 启动应用")]
    [DataRow("Windows 啟動應用程式")]
    public void Bug632_Bug225_StartupSearchFollowsTheProfileAndRestoresTheAction(string query)
    {
        const string variable = SettingsPersistenceService.DataDirectoryEnvironmentVariable;
        const string action = "About.Startup.OpenWindows";
        var previous = Environment.GetEnvironmentVariable(variable);
        string FirstTarget() => SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries).First().TargetKey;
        try
        {
            // Only build the index. Never open Windows settings or change startup registration.
            Environment.SetEnvironmentVariable(variable, null);
            Assert.AreEqual(action, FirstTarget());
            Environment.SetEnvironmentVariable(variable, System.IO.Path.GetTempPath());
            Assert.AreEqual("About.Row.Startup.Title", FirstTarget());
            Assert.IsNull(SettingsSearchIndex.FindTarget(action));
            Environment.SetEnvironmentVariable(variable, null);
            Assert.AreEqual(action, FirstTarget());
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [STATestMethod]
    public void Bug225_DetectedPlayersExpandAndAnEmptyListGivesTheRefreshAction()
    {
        const string sourceList = "Media.SourceList.Title";
        var guide = Action("Media.Diagnostic.OpenGuide");
        var refresh = Action("Media.Diagnostic.Refresh");
        var allowed = new CheckBox { IsChecked = false };
        var filter = new CheckBox { IsChecked = true };
        var card = Card(sourceList, allowed);
        var group = Group(guide, new SettingsRow { Title = Translations.Get("Media.SourceFilter.Title"), Content = filter },
            card, refresh);

        Assert.AreSame(filter, Locate(group, "Media.SourceFilter.Title").Focus);
        Assert.AreSame(refresh, Locate(group, "Media.Diagnostic.RefreshRow.Title").Focus);
        Assert.IsFalse(card.IsExpanded);
        Assert.AreSame(allowed, Locate(group, sourceList).Focus);
        Assert.IsTrue(card.IsExpanded);
        Assert.IsFalse(allowed.IsChecked);
        Assert.IsTrue(filter.IsChecked);

        card.Content = new TextBlock();
        var empty = Locate(group, sourceList);
        Assert.AreSame(refresh, empty.Focus);
        Assert.AreEqual(Translations.Get("Media.SourceList.Description"), empty.Notice);
    }

    [STATestMethod]
    public void Bug404_PanelListLinkReachesAPlayerOrRescanWithoutFlippingTheFilter()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/MainWindow.xaml.cs"));
        var start = source.IndexOf("internal async void OpenSourceFilterSettings()", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0);
        var end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
        const string route = "Media.SourceList.Title";
        StringAssert.Contains(source[start..end], $"window.NavigateToSetting(\"{route}\")");
        var refresh = Action("Media.Diagnostic.Refresh");
        var filter = new CheckBox { IsChecked = true };
        var player = new CheckBox { IsChecked = false };
        var list = Card("Media.SourceList.Title", player);
        var group = Group(new SettingsRow { Title = Translations.Get("Media.SourceFilter.Title"), Content = filter },
            list, refresh);

        Assert.AreSame(player, Locate(group, route).Focus);
        Assert.IsTrue(list.IsExpanded);
        Assert.IsFalse(player.IsChecked);
        Assert.IsTrue(filter.IsChecked);
        list.Visibility = Visibility.Collapsed;
        Assert.AreSame(refresh, Locate(group, route).Focus);
        Assert.IsTrue(filter.IsChecked);
    }

    [STATestMethod]
    public void Bug241_EmptySourceListHasNoArrowButBothSearchActionsStillWork()
    {
        var card = Card("Media.SourceList.Title", new TextBlock());
        card.Visibility = Visibility.Collapsed;
        var refresh = Action("Media.Diagnostic.Refresh");
        var group = Group(card, refresh);
        Assert.AreSame(refresh, Locate(group, "Media.SourceList.Title").Focus);
        var add = Locate(group, "Media.SourceList.AddToQuickLaunch");
        Assert.AreEqual("Media.QuickLaunch.Browse", add.AlternativeTarget);
        Assert.AreEqual(Translations.Get("Media.SourceList.AddToQuickLaunch.ToolTip"), add.Notice);
        Assert.IsFalse(card.IsExpanded);
    }

    [STATestMethod]
    public void Bug406_TheSourceListTargetsTheSwitchEvenWhenAddIsShownFirst()
    {
        const string list = "Media.SourceList.Title";
        const string launch = "Media.SourceList.AddToQuickLaunch";
        var add = Action(launch);
        var allowed = new CheckBox { IsChecked = false };
        var actions = new StackPanel { Children = { add, allowed } };
        var card = Card(list, actions);
        var group = Group(card);
        Assert.AreSame(allowed, Locate(group, list).Focus);
        Assert.AreSame(add, Locate(group, launch).Focus);
        add.Visibility = Visibility.Collapsed;
        Assert.AreSame(allowed, Locate(group, list).Focus);
        Assert.IsFalse(allowed.IsChecked);
    }

    [STATestMethod]
    public void Bug225_SearchSkipsUnlaunchableSourcesAndDoesNotAddThem()
    {
        const string add = "Media.SourceList.AddToQuickLaunch";
        var unavailable = Action(add);
        unavailable.IsEnabled = false;
        var available = Action(add);
        var card = Card("Media.SourceList.Title", new StackPanel { Children = { unavailable, available } });
        var group = Group(card);
        Assert.AreSame(available, Locate(group, add).Focus);
        Assert.IsTrue(card.IsExpanded);
        available.IsEnabled = false;
        var fallback = Locate(group, add);
        Assert.AreEqual("Media.QuickLaunch.Browse", fallback.AlternativeTarget);
        Assert.AreEqual(Translations.Get(add + ".ToolTip"), fallback.Notice);
    }

    [STATestMethod]
    public void Bug225_MissingDiagnosticsOfferARescanAndAvailableOnesOpenInPlace()
    {
        const string key = "Media.Diagnostic.Title";
        var refresh = Action("Media.Diagnostic.Refresh");
        var guide = Action("Media.Diagnostic.OpenGuide");
        var card = Card(key, guide);
        var group = Group(refresh, card);
        card.Visibility = Visibility.Collapsed;
        var empty = Locate(group, key);
        Assert.AreSame(refresh, empty.Focus);
        Assert.AreEqual(Translations.Get("Media.Diagnostic.Empty"), empty.Notice);
        card.Visibility = Visibility.Visible;
        Assert.AreSame(guide, Locate(group, key).Focus);
        Assert.IsTrue(card.IsExpanded);
    }

    [DataTestMethod]
    [DataRow(834d, 895d, 80d, 127d, 856d)] // Monitor picker on a short work area.
    [DataRow(773d, 881d, 20d, 112d, 797d)] // First toggle below a multi-line section header.
    [DataRow(250d, 350d, 20d, 130d, 242d)] // Already visible, preserve the section top.
    [DataRow(200d, 290d, 90d, 85d, 290d)] // Taller than the viewport, show its start.
    [DataRow(840d, 980d, 20d, 100d, 900d)] // No overscroll at the bottom.
    public void Bug226_TheFocusedControlStaysInView(double anchor, double top, double height, double viewport, double expected)
    {
        Assert.AreEqual(expected, SettingsGroupScrollPolicy.ResolveSearchOffset(anchor, top, height, 8, viewport, 1000));
    }

    [STATestMethod]
    public void Bug226_OpeningAGroupSkipsItsCollapseHeaderAndUnavailableButtons()
    {
        var first = Action("Media.QuickLaunch.Browse");
        var ignored = new Button { Focusable = false };
        KeyboardNavigation.SetIsTabStop(ignored, false);
        var group = Group(new Button { Visibility = Visibility.Collapsed }, new Button { IsEnabled = false }, ignored, first);
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.AppendChild(new FrameworkElementFactory(typeof(ToggleButton), "HeaderSite"));
        panel.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        group.Template = new ControlTemplate(typeof(SettingsGroup)) { VisualTree = panel };
        Layout(group);

        var destination = Locate(group, "Common.Group.QuickLaunch");
        Assert.AreSame(group, destination.Anchor);
        Assert.AreSame(first, destination.Focus);
        Assert.IsNull(destination.Notice);
    }

    [STATestMethod]
    public void Bug226_StaticInformationTargetsItsNamedHeadingWithoutAddingATabStop()
    {
        var title = new FrameworkElementFactory(typeof(TextBlock), "GroupTitle");
        title.SetValue(TextBlock.TextProperty, Translations.Get("About.Product.Group"));
        var group = Group(new TextBlock { Text = "Melos" });
        group.Template = new ControlTemplate(typeof(SettingsGroup)) { VisualTree = title };
        Layout(group);

        var result = Locate(group, "About.Product.Group");
        Assert.AreSame(group.Template.FindName("GroupTitle", group), result.Anchor);
        Assert.IsFalse(result.Anchor.Focusable);
        Assert.IsNull(result.Focus);
    }

    [DataTestMethod]
    [DataRow("Client ID", "Media.Spotify.ClientId")]
    [DataRow("Spotify Client ID", "Media.Spotify.ClientId")]
    [DataRow("Redirect URI", "Media.Spotify.RedirectUri")]
    [DataRow("Spotify Redirect URI", "Media.Spotify.RedirectUri")]
    [DataRow("開發者後台", "Media.Spotify.Dashboard")]
    [DataRow("开发者后台", "Media.Spotify.Dashboard")]
    [DataRow("Developer dashboard", "Media.Spotify.Dashboard")]
    [DataRow("Authorize Spotify", "Media.Spotify.Connect")]
    [DataRow("绑定本机", "Media.Spotify.Bind")]
    [DataRow("中斷連線", "Media.Spotify.Disconnect")]
    public void Bug233_SpotifyFieldAndActionNamesReachTheirOwnControls(string query, string key)
    {
        foreach (var lang in new[] { LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.TraditionalChinese, LocalizationLanguage.English })
        {
            var hits = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Build(lang));
            Assert.AreEqual(key, hits.First().TargetKey, $"{lang} / {query}");
            Assert.AreEqual(1, hits.Count(hit => hit.GroupKey == "Media.Spotify.Title"));
        }
    }

    [STATestMethod]
    public void Bug233_SpotifySetupDoesNotSelectTheBrowserOrInvokeDisabledActions()
    {
        var id = new TextBox { Text = "synthetic-id" };
        var redirect = new TextBox { IsReadOnly = true };
        var dashboard = Action("Media.Spotify.Dashboard");
        var connect = Action("Media.Spotify.Connect");
        var bind = Action("Media.Spotify.Bind");
        var disconnect = Action("Media.Spotify.Disconnect");
        var group = Group(new SettingsRow { Title = Translations.Get("Media.Spotify.GetClientId"), Content = dashboard },
            new SettingsRow { Title = Translations.Get("Media.Spotify.RedirectUri"), Content = redirect },
            new SettingsRow { Title = Translations.Get("Media.Spotify.ClientId"), Content = id },
            connect, bind, disconnect);

        bind.IsEnabled = disconnect.IsEnabled = false;
        Assert.AreSame(id, Locate(group, "Media.Spotify.Title").Focus);
        Assert.AreSame(id, Locate(group, "Media.Spotify.GetClientId").Focus);
        Assert.AreSame(id, Locate(group, "Media.Spotify.ClientId").Focus);
        Assert.AreSame(redirect, Locate(group, "Media.Spotify.RedirectUri").Focus);
        Assert.AreSame(dashboard, Locate(group, "Media.Spotify.Dashboard").Focus);
        Assert.AreSame(connect, Locate(group, "Media.Spotify.Connect").Focus);
        Assert.AreSame(id, Locate(group, "Media.Spotify.Bind").Focus);
        Assert.AreEqual(Translations.Get("Media.Spotify.NotAuthorized"), Locate(group, "Media.Spotify.Disconnect").Notice);

        id.IsReadOnly = true;
        bind.IsEnabled = disconnect.IsEnabled = true;
        connect.IsEnabled = false;
        Assert.AreSame(id, Locate(group, "Media.Spotify.ClientId").Focus);
        Assert.AreSame(bind, Locate(group, "Media.Spotify.Bind").Focus);
        Assert.AreSame(disconnect, Locate(group, "Media.Spotify.Disconnect").Focus);
        Assert.AreEqual(Translations.Get("Media.Spotify.Authorized"), Locate(group, "Media.Spotify.Connect").Notice);

        bind.IsEnabled = false;
        disconnect.Content = Translations.Get("Media.Spotify.Cancel");
        var busy = Locate(group, "Media.Spotify.Disconnect");
        Assert.AreSame(id, busy.Focus);
        Assert.AreEqual(Translations.Get("Media.Spotify.Busy"), busy.Notice);
        Assert.AreEqual("synthetic-id", id.Text);
        Assert.IsTrue(id.IsReadOnly);
    }

    [DataTestMethod]
    [DataRow("打开设置文件夹", "About.Row.OpenFolder.Button")]
    [DataRow("開啟設定資料夾", "About.Row.OpenFolder.Button")]
    [DataRow("Open settings folder", "About.Row.OpenFolder.Button")]
    [DataRow("settings.json", "About.Row.OpenFolder.Button")]
    [DataRow("打开日志文件夹", "About.Row.LogFolder.Button")]
    [DataRow("開啟日誌資料夾", "About.Row.LogFolder.Button")]
    [DataRow("Open log folder", "About.Row.LogFolder.Button")]
    [DataRow(@"logs\app.log", "About.Row.LogFolder.Button")]
    [DataRow("崩溃", "About.Row.LogFolder.Button")]
    [DataRow("崩潰", "About.Row.LogFolder.Button")]
    [DataRow("crash", "About.Row.LogFolder.Button")]
    [DataRow("恢复出厂设置", "About.Row.ResetAll.Title")]
    [DataRow("恢复我的默认设置", "About.Row.ResetAll.Title")]
    [DataRow("覆寫我的預設設定", "About.Row.SaveDefaults.Title")]
    [DataRow("clear defaults", "About.Row.ClearDefaults.Title")]
    [DataRow("压缩内存占用", "About.Row.TrimMemory.Title")]
    public void Bug240_ApplicationSearchUsesOneCanonicalActionAcrossDisplayLanguages(string query, string key)
    {
        foreach (var lang in new[] { LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.TraditionalChinese, LocalizationLanguage.English })
        {
            var hits = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Build(lang));
            Assert.AreEqual(key, hits.First().TargetKey, $"{lang} / {query}");
            Assert.AreEqual(SettingsPageKey.Application, hits.First().Page);
            Assert.IsFalse(hits.Any(hit => hit.Page == SettingsPageKey.About && hit.GroupKey == "Common.Group.Diagnostics"));
        }
    }

    [TestMethod]
    public void Bug240_ApplicationPutsDefaultsTogetherAndKeepsRecoveryRestrictions()
    {
        var page = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Pages/ApplicationPage.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace c = "clr-namespace:AFMediaBar.Components";
        var groups = page.Descendants(c + "SettingsGroup").ToArray();
        CollectionAssert.AreEqual(new[] { "Common.Group.Application", "Common.Group.SettingsFile", "Common.Group.Diagnostics" }
            .Select(Resource).ToArray(), groups.Select(el => (string?)el.Attribute("Header")).ToArray());
        AssertRows(0, "About.Language.Title", "About.Row.Startup.Title", "About.PlayerLink.Title", "About.PerformanceMode.Title",
            "About.SoftwareRendering.Title");
        AssertRows(1, "About.Row.SaveDefaults.Title", "About.Row.ClearDefaults.Title", "About.Row.ResetAll.Title");
        AssertRows(2, "About.Row.OpenFolder.Title", "Diagnostics.Title", "About.Row.LogFolder.Title", "About.Row.ClickCheck.Title", "About.Row.TrimMemory.Title");
        var save = ActionButton("SaveDefaults_Click");
        var clear = ActionButton("ClearDefaults_Click");
        var reset = ActionButton("ResetAllButton_Click");
        Assert.AreEqual("{Binding ViewModel.CanSaveUserDefaults}", (string?)save.Attribute("IsEnabled"));
        Assert.IsTrue(save.Descendants().Any(el => (string?)el.Attribute("Binding") == "{Binding ViewModel.WillReplaceDefaults}"));
        Assert.AreEqual("{Binding ViewModel.SettingsReady}", (string?)clear.Parent!.Attribute("IsEnabled"));
        Assert.AreEqual("{Binding ViewModel.CanClearUserDefaults}", (string?)clear.Attribute("IsEnabled"));
        Assert.AreEqual("{DynamicResource AfSettingsResetAvailable}", (string?)reset.Attribute("IsEnabled"));
        Assert.AreEqual("{Binding ViewModel.UserDefaultsSourceText}", (string?)reset.Attribute("AutomationProperties.HelpText"));
        Assert.AreEqual((string?)reset.Attribute("AutomationProperties.HelpText"), (string?)reset.Parent!.Attribute("Badge"));
        foreach (var key in new[] { "OpenFolder", "LogFolder" })
        {
            var button = ActionButton(key == "OpenFolder" ? "OpenSettingsFolder_Click" : "OpenLogFolder_Click");
            Assert.AreEqual(Resource($"About.Row.{key}.Button"), (string?)button.Attribute("Content"));
            Assert.AreEqual((string?)button.Attribute("Content"), (string?)button.Attribute("AutomationProperties.Name"));
        }

        static string Resource(string key) => "{DynamicResource Loc." + key + "}";
        XElement ActionButton(string handler) => page.Descendants().Single(el => (string?)el.Attribute("Click") == handler);
        void AssertRows(int index, params string[] keys)
        {
            var titles = groups[index].Descendants(c + "SettingsRow").Select(el =>
                (string?)el.Attribute(x + "Name") == "PerformanceModeRow"
                    ? Resource("About.PerformanceMode.Title") : (string?)el.Attribute("Title"));
            CollectionAssert.AreEqual(keys.Select(Resource).ToArray(), titles.ToArray());
        }
    }

    [STATestMethod]
    public void Bug240_SearchReadsWhyDefaultsAreUnavailableAndReturnsToTheButtonWhenReady()
    {
        const string clear = "About.Row.ClearDefaults.Title";
        var action = Action(clear);
        action.IsEnabled = false;
        var row = new SettingsRow { Content = action, Title = Translations.Get(clear) };
        AutomationProperties.SetHelpText(row, Translations.Get("About.Row.SaveDefaults.NotSaved"));
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.AppendChild(new FrameworkElementFactory(typeof(TextBlock), "RowTitle"));
        panel.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        row.Template = new ControlTemplate(typeof(SettingsRow)) { VisualTree = panel };
        var group = Group(row);
        var body = new FrameworkElementFactory(typeof(StackPanel));
        body.AppendChild(new FrameworkElementFactory(typeof(TextBlock), "GroupTitle"));
        body.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        group.Template = new ControlTemplate(typeof(SettingsGroup)) { VisualTree = body };
        Layout(group);

        var unavailable = Locate(group, clear);
        Assert.AreSame(row.Template.FindName("RowTitle", row), unavailable.Anchor);
        Assert.AreEqual(AutomationProperties.GetHelpText(row), unavailable.Notice);
        Assert.IsFalse(action.IsEnabled);
        row.IsEnabled = false;
        Assert.AreSame(group.Template.FindName("GroupTitle", group), Locate(group, clear).Anchor);
        row.IsEnabled = action.IsEnabled = true;
        var available = Locate(group, clear);
        Assert.AreSame(action, available.Focus);
        Assert.IsNull(available.Notice);
    }

    private static SettingsSearchLocator.Destination Locate(SettingsGroup group, string key) =>
        SettingsSearchLocator.Locate(group, SettingsSearchIndex.FindTarget(key)!.Value);

    private static Button Action(string key)
    {
        var button = new Button { Content = Translations.Get(key) };
        button.Click += (_, _) => Assert.Fail($"Search must never invoke {key}.");
        return button;
    }

    private static Expander Card(string key, FrameworkElement body)
    {
        var card = new Wpf.Ui.Controls.CardExpander { Content = body, IsExpanded = false };
        AutomationProperties.SetName(card, Translations.Get(key));
        return card;
    }

    private static SettingsGroup Group(params FrameworkElement[] controls)
    {
        var body = new StackPanel();
        foreach (var control in controls)
            body.Children.Add(control);
        var group = new SettingsGroup { Content = body };
        Layout(group);
        return group;
    }

    private static void Layout(SettingsGroup group)
    {
        group.Measure(new Size(440, 480));
        group.Arrange(new Rect(0, 0, 440, 480));
    }
}
