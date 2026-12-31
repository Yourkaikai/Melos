using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Web;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.NetEaseMusic;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.Views.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>验证 DBG-057 Spotify 设置页状态持久化、解耦 Unloaded 取消、显著报错与三语文案。 / Verifies DBG-057 Spotify settings persistence, unload isolation, visible error feedback, and trilingual copy.</summary>
[TestClass]
[DoNotParallelize]
public sealed class SpotifySettingsUiTests
{
    private const string ClientId = "0123456789abcdef0123456789abcdef";
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MelosSpotifyUi057-");
    private string StorePath => Path.Combine(_directory.FullName, "spotify.json");

    [TestInitialize]
    public void Init() => SpotifyAuthDiagnostics.ResetRateLimitForTests();

    [TestCleanup]
    public void Cleanup()
    {
        if (_directory.Exists)
            _directory.Delete(recursive: true);
    }

    [TestMethod]
    public void PresentationMappingCoversEveryFailureAndOperation_WithPlainTrilingualCopy()
    {
        string[] forbiddenJargon =
        [
            "DPAPI", "ReparsePoint", "OAuth", "PKCE", "HTTP", "HWND", "DIP",
            "Token", "Scope", "Socket", "IOException", "TUN", "UIA", "SMTC", "WebView2", "LUT"
        ];

        var scenarios = new List<(SpotifyConnectionState State, string ExpectedStatus, string? ExpectedSummary, SpotifyStatusTone ExpectedTone, bool ExpectedExpand)>
        {
            (State(), "Offline", null, SpotifyStatusTone.Neutral, false),
            (State(op: SpotifyOperationKind.Connecting), "Waiting", "Summary.Waiting", SpotifyStatusTone.Active, true),
            (State(op: SpotifyOperationKind.FinishingSignIn), "FinishingSignIn", "Summary.FinishingSignIn", SpotifyStatusTone.Active, true),
            (State(op: SpotifyOperationKind.Binding), "Checking", "Summary.Checking", SpotifyStatusTone.Active, true),
            (State(op: SpotifyOperationKind.Disconnecting), "Disconnecting", "Summary.Disconnecting", SpotifyStatusTone.Active, true),
            (State(conn: Connection(deviceId: null, scope: "user-read-playback-state")), "NeedsConsent", "Summary.NeedsConsent", SpotifyStatusTone.Active, true),
            (State(conn: Connection(deviceId: null)), "NeedsBinding", "Summary.NeedsBinding", SpotifyStatusTone.Active, true),
            (State(conn: Connection(deviceId: "desk-1")), "Bound", "Summary.Bound", SpotifyStatusTone.Active, false),
            (State(stage: SpotifyAuthStage.Authorize, failure: SpotifyAuthFailureKind.InvalidClientId), "InvalidId", "Summary.Failed", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.Authorize, failure: SpotifyAuthFailureKind.BrowserUnavailable), "BrowserUnavailable", "Summary.Failed", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.Authorize, failure: SpotifyAuthFailureKind.PortBusy), "PortBusy", "Summary.Failed", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.Authorize, failure: SpotifyAuthFailureKind.Timeout), "AuthorizeTimeout", "Summary.Timeout", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.TokenExchange, failure: SpotifyAuthFailureKind.Timeout), "Timeout", "Summary.Timeout", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.Authorize, failure: SpotifyAuthFailureKind.AccessDenied), "AccessDenied", "Summary.Cancelled", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.TokenExchange, failure: SpotifyAuthFailureKind.Cancelled), "Cancelled", "Summary.Cancelled", SpotifyStatusTone.Active, true),
            (State(stage: SpotifyAuthStage.TokenExchange, failure: SpotifyAuthFailureKind.Network), "Network", "Summary.Network", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.TokenExchange, failure: SpotifyAuthFailureKind.HttpError, status: HttpStatusCode.BadRequest), "HttpError", "Summary.Failed", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.TokenExchange, failure: SpotifyAuthFailureKind.IncompleteScope), "IncompleteScope", "Summary.Failed", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.CredentialStore, failure: SpotifyAuthFailureKind.ProtectedStorage), "ProtectedStorage", "Summary.StorageBlocked", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.CredentialStore, failure: SpotifyAuthFailureKind.RedirectedPath), "RedirectedPath", "Summary.StorageBlocked", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.CredentialStore, failure: SpotifyAuthFailureKind.StorageIo), "StorageIo", "Summary.StorageBlocked", SpotifyStatusTone.Error, true),
            (State(conn: Connection(deviceId: null), stage: SpotifyAuthStage.BindDevice, failure: SpotifyAuthFailureKind.DeviceMissing), "DeviceMissing", "Summary.DeviceMissing", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.Disconnect, failure: SpotifyAuthFailureKind.StorageIo), "DisconnectBlocked", "Summary.DisconnectBlocked", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.Disconnect, failure: SpotifyAuthFailureKind.RedirectedPath), "DisconnectBlocked", "Summary.DisconnectBlocked", SpotifyStatusTone.Error, true),
            (State(stage: SpotifyAuthStage.TokenExchange, failure: SpotifyAuthFailureKind.Unexpected), "Error", "Summary.Failed", SpotifyStatusTone.Error, true),
        };

        // Ensure every defined failure kind is covered above.
        var coveredFailures = scenarios.Select(s => s.State.LastFailure).Distinct().ToHashSet();
        foreach (var kind in Enum.GetValues<SpotifyAuthFailureKind>())
            Assert.IsTrue(coveredFailures.Contains(kind), $"Missing scenario for {kind}");

        foreach (var (state, expectedStatus, expectedSummary, expectedTone, expectedExpand) in scenarios)
        {
            var view = SpotifySettingsPresentation.Resolve(state);
            Assert.AreEqual(expectedStatus, view.StatusKey);
            Assert.AreEqual(expectedSummary, view.SummaryKey);
            Assert.AreEqual(expectedTone, view.Tone);
            Assert.AreEqual(expectedExpand, view.ShouldExpandOnLoad);
            if (expectedStatus == "DisconnectBlocked")
            {
                Assert.IsFalse(view.CanConnect);
                Assert.IsTrue(view.CanDisconnectOrCancel && !view.UseCancelLabel);
            }

            foreach (var language in Enum.GetValues<LocalizationLanguage>())
            {
                string statusKey = "Media.Spotify." + view.StatusKey;
                string statusText = Translations.Get(statusKey, language);
                Assert.AreNotEqual(statusKey, statusText, $"Missing {statusKey} in {language}");
                Assert.IsFalse(string.IsNullOrWhiteSpace(statusText));
                AssertNoJargon(statusText, statusKey, language, forbiddenJargon);

                if (view.SummaryKey is { } summarySuffix)
                {
                    string summaryKey = "Media.Spotify." + summarySuffix;
                    string summaryText = Translations.Get(summaryKey, language);
                    Assert.AreNotEqual(summaryKey, summaryText, $"Missing {summaryKey} in {language}");
                    Assert.IsFalse(string.IsNullOrWhiteSpace(summaryText));
                    AssertNoJargon(summaryText, summaryKey, language, forbiddenJargon);
                }
            }
        }
    }

    [STATestMethod]
    public void Bug1454_StaleCancelButtonCannotDisconnectAFinishedBinding()
    {
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new TestHttpHandler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/token")
                return Json(new { access_token = "test-api", expires_in = 3600 });
            await resume.Task.WaitAsync(token);
            return Json(new { devices = new[] { new { id = "local", name = "TEST-PC", type = "Computer", is_active = true, is_restricted = false } } });
        }));
        var store = new SpotifyConnectionStore(StorePath);
        store.Save(new SpotifyConnection(ClientId, AFMediaBar.Classes.Utils.WindowsDataProtector.Protect("test-refresh")!,
            null, SpotifyAuthorization.Scope));
        var transport = new SpotifyTransport(http, store, "TEST-PC");
        using var coordinator = new SpotifyConnectionCoordinator(transport);
        WithSpotifyPageHost(host =>
        {
            var page = host.CreatePage(coordinator);
            host.Mount(page);
            var action = Find<ButtonBase>(page, "SpotifyDisconnect");
            var binding = coordinator.BindThisComputerAsync();
            PumpDispatcher();
            Assert.AreEqual(Translations.Get("Media.Spotify.Cancel"), action.Content);

            // Complete off-thread, leaving the final dispatcher update queued behind the user's click.
            resume.TrySetResult();
            Assert.IsTrue(binding.WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult().IsBound);
            Assert.AreEqual(Translations.Get("Media.Spotify.Cancel"), action.Content);
            action.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WaitUntil(() => !coordinator.CurrentState.IsBusy, TimeSpan.FromSeconds(5));
            PumpDispatcher();
            Assert.IsTrue(coordinator.CurrentState.IsBound);
            Assert.AreEqual("local", store.Load()?.DeviceId);
            Assert.AreEqual(Translations.Get("Media.Spotify.Disconnect"), action.Content);
            action.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WaitUntil(() => !coordinator.CurrentState.IsBusy, TimeSpan.FromSeconds(5));
            Assert.IsFalse(coordinator.CurrentState.IsConnected);
            Assert.IsFalse(File.Exists(StorePath));
        });
    }

    [STATestMethod]
    public void UnloadedDoesNotCancelInFlightTokenExchange_AndReopenedPageShowsNeedsBindingAndEnabledBind()
    {
        var tokenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseToken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new TestHttpHandler(async (_, token) =>
        {
            tokenStarted.TrySetResult();
            await releaseToken.Task.WaitAsync(token);
            return Json(new { access_token = "tok-ui", refresh_token = "ref-ui", scope = SpotifyAuthorization.Scope, expires_in = 3600 });
        })) { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=ui-unload-code");
            return true;
        });

        WithSpotifyPageHost(host =>
        {
            var page1 = host.CreatePage(coordinator);
            host.Mount(page1);

            var group1 = Find<SettingsGroup>(page1, "SpotifyGroup");
            var idBox1 = Find<TextBox>(page1, "SpotifyClientId");
            var connect1 = Find<ButtonBase>(page1, "SpotifyConnect");
            var bind1 = Find<ButtonBase>(page1, "SpotifyBind");
            var disconnect1 = Find<ButtonBase>(page1, "SpotifyDisconnect");
            var status1 = Find<TextBlock>(page1, "SpotifyStatus");

            Assert.AreEqual(Visibility.Visible, bind1.Visibility);
            Assert.IsFalse(bind1.IsEnabled);
            Assert.AreEqual(Translations.Get("Media.Spotify.Setup"), group1.Description);

            idBox1.Text = ClientId;
            connect1.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WaitUntil(() => tokenStarted.Task.IsCompleted, TimeSpan.FromSeconds(5));
            PumpDispatcher();

            Assert.IsTrue(coordinator.CurrentState.IsBusy);
            Assert.AreEqual(Translations.Get("Media.Spotify.Cancel"), disconnect1.Content);
            Assert.AreEqual(SpotifyOperationKind.FinishingSignIn, coordinator.CurrentState.ActiveOperation);
            Assert.AreEqual(Translations.Get("Media.Spotify.Summary.FinishingSignIn"), group1.Description);
            Assert.AreEqual(Translations.Get("Media.Spotify.FinishingSignIn"), status1.Text);
            Assert.IsTrue(idBox1.IsReadOnly);

            // Simulate closing settings window / switching page mid-token-exchange.
            host.Unmount();
            PumpDispatcher();
            Assert.IsTrue(coordinator.CurrentState.IsBusy, "Page Unloaded must not cancel an in-flight Spotify token exchange.");

            // Token exchange completes while no settings page is mounted.
            releaseToken.TrySetResult();
            WaitUntil(() => !coordinator.CurrentState.IsBusy, TimeSpan.FromSeconds(5));
            using var reply = callback!.GetAwaiter().GetResult();
            Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);

            // Reopen a brand-new ExtraFeaturesPage (simulating reopened SettingsWindow).
            var page2 = host.CreatePage(coordinator);
            host.Mount(page2);
            PumpDispatcher();

            var group2 = Find<SettingsGroup>(page2, "SpotifyGroup");
            var idBox2 = Find<TextBox>(page2, "SpotifyClientId");
            var connect2 = Find<ButtonBase>(page2, "SpotifyConnect");
            var bind2 = Find<ButtonBase>(page2, "SpotifyBind");
            var disconnect2 = Find<ButtonBase>(page2, "SpotifyDisconnect");
            var status2 = Find<TextBlock>(page2, "SpotifyStatus");
            var expander2 = (Expander)group2.Template.FindName("GroupExpander", group2);

            Assert.AreEqual(Visibility.Visible, bind2.Visibility);
            Assert.IsTrue(bind2.IsEnabled, "Bind button must be enabled immediately after token exchange completes.");
            Assert.IsFalse(connect2.IsEnabled);
            Assert.IsTrue(disconnect2.IsEnabled);
            Assert.AreEqual(Translations.Get("Media.Spotify.Disconnect"), disconnect2.Content);
            Assert.AreEqual(ClientId, idBox2.Text);
            Assert.IsTrue(idBox2.IsReadOnly);
            Assert.AreEqual(Translations.Format("Media.Spotify.NeedsBinding", Environment.MachineName), status2.Text);
            Assert.AreEqual(Translations.Get("Media.Spotify.Summary.NeedsBinding"), group2.Description);
            Assert.IsTrue(expander2.IsExpanded, "Unfinished Spotify setup should expand on reload so user sees next step.");
        });
    }

    [STATestMethod]
    public void ReopenedPagePersistsTimeoutFailure_WithValidationHighlightAndFoldoutSummary()
    {
        using var http = new HttpClient(new TestHttpHandler(async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return Json(new { });
        })) { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(
            http,
            new SpotifyConnectionStore(StorePath),
            "TEST-PC",
            tokenExchangeTimeout: TimeSpan.FromMilliseconds(100));
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=timeout-ui-code");
            return true;
        });

        WithSpotifyPageHost(host =>
        {
            var page1 = host.CreatePage(coordinator);
            host.Mount(page1);
            Find<TextBox>(page1, "SpotifyClientId").Text = ClientId;
            Find<ButtonBase>(page1, "SpotifyConnect").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            // Unload before timeout fires, then wait for timeout to settle in the coordinator.
            host.Unmount();
            WaitUntil(() => !coordinator.CurrentState.IsBusy && coordinator.CurrentState.HasFailure, TimeSpan.FromSeconds(5));
            using var reply = callback!.GetAwaiter().GetResult();
            Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);

            // Reopen a brand-new settings page: must show Timeout failure, never silently reset to Offline.
            var page2 = host.CreatePage(coordinator);
            host.Mount(page2);
            PumpDispatcher();

            var group2 = Find<SettingsGroup>(page2, "SpotifyGroup");
            var idBox2 = Find<TextBox>(page2, "SpotifyClientId");
            var bind2 = Find<ButtonBase>(page2, "SpotifyBind");
            var status2 = Find<TextBlock>(page2, "SpotifyStatus");
            var banner2 = Find<Border>(page2, "SpotifyStatusBanner");
            var expander2 = (Expander)group2.Template.FindName("GroupExpander", group2);
            var validationBrush = host.ValidationBrush;

            Assert.AreEqual(Translations.Get("Media.Spotify.Timeout"), status2.Text);
            Assert.AreNotEqual(Translations.Get("Media.Spotify.Offline"), status2.Text);
            Assert.AreNotEqual(Translations.Get("Media.Spotify.Cancelled"), status2.Text);
            Assert.AreEqual(Translations.Get("Media.Spotify.Summary.Timeout"), group2.Description);
            Assert.AreSame(validationBrush, status2.Foreground);
            Assert.AreSame(validationBrush, banner2.BorderBrush);
            Assert.IsTrue(expander2.IsExpanded);
            Assert.AreEqual(Visibility.Visible, bind2.Visibility);
            Assert.IsFalse(bind2.IsEnabled);
            Assert.AreEqual(ClientId, idBox2.Text);
            Assert.IsFalse(idBox2.IsReadOnly);
        });
    }

    [STATestMethod]
    public void ExplicitCancelCancelsOperation_LanguageSwitchRefreshesWithoutClobberingInput_AndUnloadDetachesListeners()
    {
        var tokenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new TestHttpHandler(async (_, token) =>
        {
            tokenStarted.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            return Json(new { });
        })) { Timeout = Timeout.InfiniteTimeSpan };

        var transport = new SpotifyTransport(
            http,
            new SpotifyConnectionStore(StorePath),
            "TEST-PC",
            tokenExchangeTimeout: TimeSpan.FromSeconds(10));
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=cancel-ui-code");
            return true;
        });

        WithSpotifyPageHost(host =>
        {
            var previousLanguage = Translations.ActiveLanguage;
            try
            {
                host.SetLanguage(LocalizationLanguage.SimplifiedChinese);
                var page = host.CreatePage(coordinator);
                host.Mount(page);

                var group = Find<SettingsGroup>(page, "SpotifyGroup");
                var idBox = Find<TextBox>(page, "SpotifyClientId");
                var connect = Find<ButtonBase>(page, "SpotifyConnect");
                var disconnect = Find<ButtonBase>(page, "SpotifyDisconnect");
                var status = Find<TextBlock>(page, "SpotifyStatus");

                idBox.Text = ClientId;
                connect.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                WaitUntil(() => tokenStarted.Task.IsCompleted, TimeSpan.FromSeconds(5));
                PumpDispatcher();

                // Click Cancel explicitly.
                disconnect.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                WaitUntil(() => !coordinator.CurrentState.IsBusy, TimeSpan.FromSeconds(5));
                PumpDispatcher();
                using var reply = callback!.GetAwaiter().GetResult();
                Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);

                Assert.AreEqual(SpotifyAuthFailureKind.Cancelled, coordinator.CurrentState.LastFailure);
                Assert.AreEqual(Translations.Get("Media.Spotify.Cancelled", LocalizationLanguage.SimplifiedChinese), status.Text);
                Assert.AreEqual(Translations.Get("Media.Spotify.Summary.Cancelled", LocalizationLanguage.SimplifiedChinese), group.Description);

                // User edits Client ID and switches language: status/summary translate without overwriting the typed draft.
                idBox.Text = "user-edited-draft";
                host.SetLanguage(LocalizationLanguage.English);
                PumpDispatcher();
                Assert.AreEqual("user-edited-draft", idBox.Text);
                Assert.AreEqual(Translations.Get("Media.Spotify.Cancelled", LocalizationLanguage.English), status.Text);
                Assert.AreEqual(Translations.Get("Media.Spotify.Summary.Cancelled", LocalizationLanguage.English), group.Description);

                // Unload page and verify subsequent coordinator & language changes do not touch detached UI.
                var frozenStatus = status.Text;
                host.Unmount();
                PumpDispatcher();
                coordinator.ClearFailure();
                host.SetLanguage(LocalizationLanguage.SimplifiedChinese);
                PumpDispatcher();
                Assert.AreEqual(frozenStatus, status.Text, "Unloaded page must unsubscribe from StateChanged and LanguageChanged.");
            }
            finally
            {
                host.SetLanguage(previousLanguage);
            }
        });
    }

    [STATestMethod]
    public void ErrorBannerValidationInkHasAccessibleContrastInLightAndDarkThemes()
    {
        foreach (bool dark in new[] { false, true })
        {
            var workspace = new ResourceDictionary();
            SettingsGlassPalette.ApplyWorkspace(workspace, Colors.SlateGray, Colors.RoyalBlue, dark, highContrast: false);
            var windowGlass = SettingsGlassPalette.CreateWindowGlass(dark, solidFallback: false);
            var validation = ((SolidColorBrush)workspace["AfSettingsValidationBrush"]).Color;
            var well = ((SolidColorBrush)windowGlass["AfSettingsWellBrush"]).Color;
            var card = ((SolidColorBrush)workspace["AfSettingsCardFillBrush"]).Color;

            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(validation, well) >= 4.5, $"Validation vs Well dark={dark}");
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(validation, card) >= 4.5, $"Validation vs Card dark={dark}");
        }
    }

    [STATestMethod]
    public void ExpandedSpotifyBannerAndButtonsHaveNonOverlappingGeometryAcrossThemesAndLanguagesAt192Dpi()
    {
        using var http = new HttpClient(new TestHttpHandler((_, _) =>
            throw new HttpRequestException("offline test"))) { Timeout = Timeout.InfiniteTimeSpan };
        var transport = new SpotifyTransport(http, new SpotifyConnectionStore(StorePath), "TEST-PC");
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        Task<HttpResponseMessage>? callback = null;
        using var coordinator = new SpotifyConnectionCoordinator(transport, url =>
        {
            var state = HttpUtility.ParseQueryString(new Uri(url).Query)["state"];
            callback = browser.GetAsync(SpotifyAuthorization.RedirectUri + "?state=" + state + "&code=layout-check");
            return true;
        });

        var final = coordinator.ConnectAsync(ClientId).GetAwaiter().GetResult();
        using var reply = callback!.GetAwaiter().GetResult();
        Assert.AreEqual(HttpStatusCode.OK, reply.StatusCode);
        Assert.AreEqual(SpotifyAuthFailureKind.Network, final.LastFailure);

        WithSpotifyPageHost(host =>
        {
            var previousLanguage = Translations.ActiveLanguage;
            try
            {
                foreach (bool dark in new[] { false, true })
                foreach (var language in new[] { LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.English })
                {
                    host.ApplyTheme(dark);
                    host.SetLanguage(language);
                    var page = host.CreatePage(coordinator);
                    host.Mount(page, dpiScale: 2.0);

                    var group = Find<SettingsGroup>(page, "SpotifyGroup");
                    var connect = Find<ButtonBase>(page, "SpotifyConnect");
                    var bind = Find<ButtonBase>(page, "SpotifyBind");
                    var disconnect = Find<ButtonBase>(page, "SpotifyDisconnect");
                    var banner = Find<Border>(page, "SpotifyStatusBanner");
                    var status = Find<TextBlock>(page, "SpotifyStatus");

                    Assert.AreEqual(Visibility.Visible, connect.Visibility);
                    Assert.AreEqual(Visibility.Visible, bind.Visibility);
                    Assert.AreEqual(Visibility.Visible, disconnect.Visibility);
                    Assert.IsTrue(connect.IsEnabled);
                    Assert.IsFalse(bind.IsEnabled);
                    Assert.IsFalse(disconnect.IsEnabled);
                    Assert.IsTrue(banner.IsVisible);
                    Assert.IsTrue(banner.ActualWidth > 200, $"Banner width dark={dark}, lang={language}");
                    Assert.IsTrue(banner.ActualHeight >= 30, $"Banner height dark={dark}, lang={language}");
                    Assert.IsTrue(status.ActualWidth > 160 && status.ActualHeight >= 16);

                    var bindBounds = new Rect(bind.TranslatePoint(default, group), bind.RenderSize);
                    var bannerBounds = new Rect(banner.TranslatePoint(default, group), banner.RenderSize);
                    Assert.IsTrue(bannerBounds.Top >= bindBounds.Bottom - 0.5,
                        $"Status banner overlapped buttons (dark={dark}, lang={language}): bind={bindBounds}, banner={bannerBounds}");

                    host.Unmount();
                }
            }
            finally
            {
                host.SetLanguage(previousLanguage);
            }
        });
    }

    private static SpotifyConnection Connection(string? deviceId = "desk-1", string? scope = SpotifyAuthorization.Scope) =>
        new(ClientId, "dpapi:test", deviceId, scope);

    private static SpotifyConnectionState State(
        SpotifyConnection? conn = null,
        SpotifyOperationKind op = SpotifyOperationKind.None,
        SpotifyAuthStage stage = SpotifyAuthStage.None,
        SpotifyAuthFailureKind failure = SpotifyAuthFailureKind.None,
        HttpStatusCode? status = null,
        string? oauthError = null,
        string? pendingId = null) =>
        new(SpotifyAccountStatus.From(conn), op, stage, failure, status, oauthError, pendingId);

    private static void AssertNoJargon(string text, string key, LocalizationLanguage language, string[] forbidden)
    {
        foreach (var term in forbidden)
            Assert.IsFalse(text.Contains(term, StringComparison.OrdinalIgnoreCase),
                $"Forbidden engineering term '{term}' leaked into {key} ({language}): {text}");
    }

    private static T Find<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        (T)(root.FindName(name) ?? throw new AssertFailedException($"Element '{name}' not found."));

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Timed out waiting for condition.");
            PumpDispatcher();
            Thread.Sleep(15);
        }
    }

    private static void WithSpotifyPageHost(Action<PageHost> run)
    {
        _ = Application.Current; // Register WPF pack URI scheme in the headless test process.
        _ = Application.ResourceAssembly;
        using var host = new PageHost();
        run(host);
    }

    private sealed class PageHost : IDisposable
    {
        private readonly HwndSource _source;
        private readonly Frame _frame;
        private readonly ResourceDictionary _resources;
        private readonly LocalizationService _localization;
        private readonly MediaSessionService _sessions;
        private readonly QQMusicFavoriteService _qqFavorite;
        private readonly ExtraFeaturesViewModel _viewModel;
        private readonly QQMusicQrLoginService _qqQr;
        private readonly NetEaseQrLoginService _netEaseQr;

        internal Brush ValidationBrush => (Brush)_resources["AfSettingsValidationBrush"];

        internal PageHost()
        {
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            _sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
            typeof(MediaSessionService).GetField("_lastDiscoveredSources", members)!.SetValue(_sessions, Array.Empty<MediaSourceDescriptor>());
            _localization = new LocalizationService();
            _qqFavorite = new QQMusicFavoriteService(_sessions, Dispatcher.CurrentDispatcher);
            _viewModel = new ExtraFeaturesViewModel(_sessions, new StubDisplayMonitorService(), _localization, _qqFavorite);
            _qqQr = new QQMusicQrLoginService();
            _netEaseQr = new NetEaseQrLoginService();

            _resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse("""
                <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                                    xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml">
                    <ResourceDictionary.MergedDictionaries>
                        <ui:ThemesDictionary Theme="Light" />
                        <ui:ControlsDictionary />
                        <ResourceDictionary Source="/AFMediaBar;component/Resources/MotionResources.xaml" />
                        <ResourceDictionary Source="/AFMediaBar;component/Resources/SettingsComponentResources.xaml" />
                    </ResourceDictionary.MergedDictionaries>
                </ResourceDictionary>
                """);
            _resources["AfBooleanToVisibilityConverter"] = new BooleanToVisibilityConverter();
            _resources["AppTextFontWeight"] = FontWeights.Normal;
            _resources["AppTextMediumFontWeight"] = FontWeights.Medium;
            _resources["AppTextStrongFontWeight"] = FontWeights.SemiBold;
            _resources["AfSettingsResetAvailable"] = true;
            // In production Application.Current.Resources supplies ControlsDictionary for SettingsAppearanceResources' StaticResource BasedOn lookup.
            _resources["AfSettingsButtonStyle"] = new Style(
                typeof(Wpf.Ui.Controls.Button),
                (Style)_resources[typeof(Wpf.Ui.Controls.Button)]);
            SettingsGlassPalette.ApplyWorkspace(_resources, Colors.SlateGray, Colors.RoyalBlue, dark: false, highContrast: false);
            LocalizationService.PublishResources(_resources, Translations.ActiveLanguage);

            var hostRoot = new Grid { Width = 720, Height = 640, Resources = _resources };
            _frame = new Frame
            {
                NavigationUIVisibility = NavigationUIVisibility.Hidden,
                JournalOwnership = JournalOwnership.OwnsJournal
            };
            hostRoot.Children.Add(_frame);
            _source = new HwndSource(new HwndSourceParameters("Melos Spotify UI test", 720, 640)
            {
                WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = 0x08000080
            })
            { RootVisual = hostRoot };
            hostRoot.Measure(new Size(720, 640));
            hostRoot.Arrange(new Rect(0, 0, 720, 640));
            hostRoot.UpdateLayout();
        }

        internal ExtraFeaturesPage CreatePage(SpotifyConnectionCoordinator coordinator)
        {
            var page = new ExtraFeaturesPage(_viewModel, _qqQr, _netEaseQr, _resources);
            page.UseSpotifyCoordinatorForTests(coordinator);
            return page;
        }

        internal void ApplyTheme(bool dark) =>
            SettingsGlassPalette.ApplyWorkspace(_resources, Colors.SlateGray, Colors.RoyalBlue, dark, highContrast: false);

        internal void Mount(ExtraFeaturesPage page, double dpiScale = 1.0)
        {
            VisualTreeHelper.SetRootDpi((Visual)_source.RootVisual, new DpiScale(dpiScale, dpiScale));
            _frame.Navigate(page);
            PumpDispatcher();
            _frame.UpdateLayout();
            PumpDispatcher();
        }

        internal void SetLanguage(LocalizationLanguage language)
        {
            Translations.SetActiveLanguage(language);
            LocalizationService.PublishResources(_resources, language);
            Translations.RaiseLanguageChanged();
        }

        internal void Unmount()
        {
            _frame.Content = null;
            while (_frame.CanGoBack)
                _frame.RemoveBackEntry();
            _frame.UpdateLayout();
            PumpDispatcher();
        }

        public void Dispose()
        {
            Unmount();
            _source.Dispose();
            const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
            SettingsManager.SettingsChanged -= typeof(ExtraFeaturesViewModel)
                .GetMethod("OnSettingsChanged", members)!.CreateDelegate<EventHandler<SettingsChangedEventArgs>>(_viewModel);
            _qqFavorite.Dispose();
            _localization.Dispose();
        }
    }

    private sealed class StubDisplayMonitorService : IDisplayMonitorService
    {
        public event EventHandler? MonitorsChanged { add { } remove { } }
        public IReadOnlyList<DisplayMonitorInfo> GetMonitors() => [];
        public void Refresh() { }
        public DisplayMonitorInfo? ResolveFixedMonitor(string? deviceId) => null;
        public DisplayMonitorInfo? ResolveNotificationMonitor(NotificationTargetMode mode, string? fixedDeviceId) => null;
        public bool IsForegroundWindowFullscreen() => false;
    }

    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(value) };

    private sealed class TestHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
