using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Credits;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 校验独立「感谢名单」侧边栏入口、搜索路由、实时公开名单同步服务与自愿署名交互边界。
/// Verifies the dedicated Supporters sidebar entry, search routing, live supporter roll service, and opt-in alias flow.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SupporterRollServiceTests
{
    private static string RepoPath(params string[] segments) =>
        Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. segments]));

    private static string CreateTempCachePath()
    {
        var dir = Path.Combine(Path.GetTempPath(), "MelosThanksTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "supporters.json");
    }

    private static void CleanupCacheDir(string cachePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Ignore transient temp cleanup issues in tests.
        }
    }

    [TestMethod]
    public void SettingsWindowPlacesThanksFirstAndPreservesNormalLandingPage()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var xaml = XDocument.Load(RepoPath("src", "AFMediaBar", "Views", "Windows", "SettingsWindow.xaml"));
        var items = xaml.Descendants()
            .Where(el => el.Name.LocalName == "NavigationViewItem" && el.Parent?.Name.LocalName == "NavigationView.MenuItems")
            .ToList();

        int sponsorIndex = items.FindIndex(el => (string?)el.Attribute(x + "Name") == "SponsorNavigationItem");
        int thanksIndex = items.FindIndex(el => (string?)el.Attribute(x + "Name") == "ThanksNavigationItem");

        Assert.IsTrue(sponsorIndex >= 0, "SponsorNavigationItem missing.");
        Assert.AreEqual(0, thanksIndex, "Supporters have the first place in the settings sidebar.");

        var thanksItem = items[thanksIndex];
        Assert.AreEqual("{DynamicResource Loc.Common.Page.Thanks}", (string?)thanksItem.Attribute("Content"));
        Assert.AreEqual("{x:Type pages:ThanksPage}", (string?)thanksItem.Attribute("TargetPageType"));
        StringAssert.Contains((string?)thanksItem.Attribute("Icon") ?? string.Empty, "Heart20");

        var codeBehind = File.ReadAllText(RepoPath("src", "AFMediaBar", "Views", "Windows", "SettingsWindow.xaml.cs"));
        StringAssert.Contains(codeBehind, "_pendingLandingPage ?? typeof(DisplayModesPage)");
        StringAssert.Contains(codeBehind, "[SettingsPageKey.Thanks] = typeof(ThanksPage)");
        StringAssert.Contains(codeBehind, "public void NavigateToThanksPage() => OpenPage(typeof(ThanksPage));");

        var appCs = File.ReadAllText(RepoPath("src", "AFMediaBar", "App.xaml.cs"));
        StringAssert.Contains(appCs, "services.AddSingleton<SupporterRollService>();");
        StringAssert.Contains(appCs, "services.AddScoped<ThanksPage>();");
        StringAssert.Contains(appCs, "services.AddScoped<ThanksViewModel>();");
    }

    [TestMethod]
    public void SponsorPageDelegatesToThanksPageWithoutDuplicatedInlineThanksScroll()
    {
        var sponsorXaml = File.ReadAllText(RepoPath("src", "AFMediaBar", "Views", "Pages", "SponsorPage.xaml"));
        Assert.IsFalse(sponsorXaml.Contains("x:Name=\"ThanksScroll\"", StringComparison.Ordinal));
        StringAssert.Contains(sponsorXaml, "Click=\"OpenThanks_Click\"");

        var sponsorCs = File.ReadAllText(RepoPath("src", "AFMediaBar", "Views", "Pages", "SponsorPage.xaml.cs"));
        StringAssert.Contains(sponsorCs, "NavigateToThanksPage()");
        Assert.IsFalse(sponsorCs.Contains("ThanksScroll", StringComparison.Ordinal));
    }

    [DataTestMethod]
    [DataRow("感谢名单")]
    [DataRow("感謝名單")]
    [DataRow("感谢页")]
    [DataRow("致谢")]
    [DataRow("留名")]
    [DataRow("补登")]
    [DataRow("supporters")]
    [DataRow("thanks")]
    [DataRow("credits")]
    public void SearchRoutesSupporterQueriesDirectlyToThanksPageAcrossLanguages(string query)
    {
        foreach (var lang in new[]
                 {
                     LocalizationLanguage.SimplifiedChinese,
                     LocalizationLanguage.TraditionalChinese,
                     LocalizationLanguage.English
                 })
        {
            var hits = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Build(lang));
            Assert.IsTrue(hits.Count > 0, $"No search hit for '{query}' in {lang}.");
            Assert.AreEqual(SettingsPageKey.Thanks, hits[0].Page,
                $"Query '{query}' in {lang} routed to {hits[0].Page} ({hits[0].GroupKey}) instead of Thanks.");
        }
    }

    [TestMethod]
    public void DefaultEndpointsAreReadOnlyFirstPartyHttpsWithoutQueries()
    {
        Assert.AreEqual(2, SupporterRollService.DefaultEndpoints.Count);
        Assert.AreEqual("https://yourkaikai.github.io/Melos/supporters.json", SupporterRollService.DefaultEndpoints[0]);
        Assert.AreEqual("https://raw.githubusercontent.com/Yourkaikai/Melos/gh-pages/supporters.json", SupporterRollService.DefaultEndpoints[1]);

        foreach (var endpoint in SupporterRollService.DefaultEndpoints)
        {
            Assert.IsTrue(Uri.TryCreate(endpoint, UriKind.Absolute, out var uri));
            Assert.AreEqual(Uri.UriSchemeHttps, uri.Scheme);
            Assert.AreEqual(string.Empty, uri.Query);
        }
    }

    [TestMethod]
    public async Task LiveRefreshNormalizesFiltersDeduplicatesSortsAndPersistsDiskCache()
    {
        var cachePath = CreateTempCachePath();
        try
        {
            var now = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
            var requests = new List<HttpRequestMessage>();
            using var handler = new StubHttpHandler((req, _) =>
            {
                requests.Add(req);
                Assert.AreEqual(HttpMethod.Get, req.Method);
                Assert.AreEqual(string.Empty, req.RequestUri!.Query);
                const string payload = """["  ＱＡ·一 ","qa·一","听众","@private","<script>","https://example.org","订单12345","bad\nname","Bob"]""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                });
            });

            using (var service = new SupporterRollService(
                       SupporterRollService.DefaultEndpoints,
                       handler,
                       cachePath,
                       embeddedFallback: ["Initial"],
                       utcNow: () => now))
            {
                // Instant 0ms startup shows embedded snapshot before any network call.
                CollectionAssert.AreEqual(new[] { "Initial" }, service.Current.Names.ToArray());
                Assert.AreEqual(SupporterRollSource.Embedded, service.Current.Source);
                Assert.AreEqual(0, requests.Count);

                var updated = await service.RefreshAsync(force: false);
                Assert.AreEqual(SupporterRollSource.Live, updated.Source);
                Assert.IsFalse(updated.IsRefreshing);
                Assert.IsFalse(updated.LastRefreshFailed);
                Assert.AreEqual(now, updated.LastSyncedUtc);
                CollectionAssert.AreEqual(new[] { "Bob", "QA·一", "听众" }, updated.Names.ToArray());
                Assert.AreEqual(1, requests.Count);
                Assert.AreEqual(SupporterRollService.PrimaryEndpoint, requests[0].RequestUri!.AbsoluteUri);
            }

            // Reload from disk cache in a fresh service instance with 0 network calls.
            using var reloaded = new SupporterRollService(
                SupporterRollService.DefaultEndpoints,
                handler,
                cachePath,
                embeddedFallback: ["Initial"],
                utcNow: () => now);
            Assert.AreEqual(SupporterRollSource.LocalCache, reloaded.Current.Source);
            CollectionAssert.AreEqual(new[] { "Bob", "QA·一", "听众" }, reloaded.Current.Names.ToArray());
            Assert.AreEqual(1, requests.Count);
        }
        finally
        {
            CleanupCacheDir(cachePath);
        }
    }

    [TestMethod]
    public async Task PrimaryFailureFallsBackToSecondaryEndpoint()
    {
        var cachePath = CreateTempCachePath();
        try
        {
            var visited = new List<string>();
            using var handler = new StubHttpHandler((req, _) =>
            {
                visited.Add(req.RequestUri!.AbsoluteUri);
                if (req.RequestUri.AbsoluteUri == SupporterRollService.PrimaryEndpoint)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""["FallbackFriend"]""", Encoding.UTF8, "application/json")
                });
            });

            using var service = new SupporterRollService(
                SupporterRollService.DefaultEndpoints,
                handler,
                cachePath,
                embeddedFallback: []);
            var result = await service.RefreshAsync(force: true);

            CollectionAssert.AreEqual(SupporterRollService.DefaultEndpoints.ToArray(), visited);
            Assert.AreEqual(SupporterRollSource.Live, result.Source);
            Assert.IsFalse(result.LastRefreshFailed);
            CollectionAssert.AreEqual(new[] { "FallbackFriend" }, result.Names.ToArray());
        }
        finally
        {
            CleanupCacheDir(cachePath);
        }
    }

    [TestMethod]
    public async Task ValidEmptyRemoteRollClearsStaleCacheAndStaysClearedAfterReload()
    {
        var cachePath = CreateTempCachePath();
        try
        {
            var now = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
            string remoteBody = """["RemovedUser"]""";
            using var handler = new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(remoteBody, Encoding.UTF8, "application/json")
            }));

            using (var service = new SupporterRollService(
                       [SupporterRollService.PrimaryEndpoint],
                       handler,
                       cachePath,
                       embeddedFallback: ["OldBundledName"],
                       utcNow: () => now,
                       manualRefreshDebounce: TimeSpan.Zero))
            {
                var populated = await service.RefreshAsync(force: true);
                CollectionAssert.AreEqual(new[] { "RemovedUser" }, populated.Names.ToArray());

                remoteBody = "[]";
                now = now.AddMinutes(5);
                var cleared = await service.RefreshAsync(force: true);
                Assert.AreEqual(SupporterRollSource.Live, cleared.Source);
                Assert.IsFalse(cleared.LastRefreshFailed);
                Assert.AreEqual(0, cleared.Names.Count);
            }

            // Reopening must respect the persisted empty roll rather than resurrecting the older embedded entry.
            using var reloaded = new SupporterRollService(
                [SupporterRollService.PrimaryEndpoint],
                handler,
                cachePath,
                embeddedFallback: ["OldBundledName"],
                utcNow: () => now);
            Assert.AreEqual(SupporterRollSource.LocalCache, reloaded.Current.Source);
            Assert.AreEqual(0, reloaded.Current.Names.Count);
        }
        finally
        {
            CleanupCacheDir(cachePath);
        }
    }

    [DataTestMethod]
    [DataRow("{broken json")]
    [DataRow("""{"names":["A"]}""")]
    [DataRow("null")]
    [DataRow("\"string\"")]
    [DataRow("123")]
    [DataRow("[123]")]
    [DataRow("[null]")]
    [DataRow("""["", "12345", "!!!"]""")]
    public async Task MalformedOrNonStringArrayPayloadsPreserveExistingCacheSilently(string badBody)
    {
        var cachePath = CreateTempCachePath();
        try
        {
            using var handler = new StubHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(badBody, Encoding.UTF8, "application/json")
            }));

            using var service = new SupporterRollService(
                [SupporterRollService.PrimaryEndpoint],
                handler,
                cachePath,
                embeddedFallback: ["Preserved"]);

            var result = await service.RefreshAsync(force: true);
            Assert.IsTrue(result.LastRefreshFailed);
            Assert.IsFalse(result.IsRefreshing);
            Assert.AreEqual(SupporterRollSource.Embedded, result.Source);
            CollectionAssert.AreEqual(new[] { "Preserved" }, result.Names.ToArray());
            Assert.IsFalse(File.Exists(cachePath));
        }
        finally
        {
            CleanupCacheDir(cachePath);
        }
    }

    [TestMethod]
    public async Task Http500TimeoutAndOversizedResponsesPreserveCacheWithoutThrowing()
    {
        var cachePath = CreateTempCachePath();
        try
        {
            // 1. HTTP 500
            using var http500 = new StubHttpHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
            using (var service = new SupporterRollService(
                       [SupporterRollService.PrimaryEndpoint], http500, cachePath, embeddedFallback: ["KeepMe"]))
            {
                var r = await service.RefreshAsync(force: true);
                Assert.IsTrue(r.LastRefreshFailed);
                CollectionAssert.AreEqual(new[] { "KeepMe" }, r.Names.ToArray());
            }

            // 2. Oversized chunked payload (no Content-Length header)
            using var oversized = new StubHttpHandler((_, _) =>
            {
                var huge = "[" + string.Join(",", Enumerable.Range(0, 200).Select(i => $"\"Name{i}\"")) + "]";
                var content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(huge)));
                // Explicitly leave ContentLength null to verify streaming byte cap.
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            });
            using (var service = new SupporterRollService(
                       [SupporterRollService.PrimaryEndpoint],
                       oversized,
                       cachePath,
                       embeddedFallback: ["KeepMe"],
                       maxResponseBytes: 128))
            {
                var r = await service.RefreshAsync(force: true);
                Assert.IsTrue(r.LastRefreshFailed);
                CollectionAssert.AreEqual(new[] { "KeepMe" }, r.Names.ToArray());
            }

            // 3. Per-request timeout
            using var slow = new StubHttpHandler(async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            });
            using (var service = new SupporterRollService(
                       [SupporterRollService.PrimaryEndpoint],
                       slow,
                       cachePath,
                       embeddedFallback: ["KeepMe"],
                       requestTimeout: TimeSpan.FromMilliseconds(40)))
            {
                var r = await service.RefreshAsync(force: true);
                Assert.IsTrue(r.LastRefreshFailed);
                CollectionAssert.AreEqual(new[] { "KeepMe" }, r.Names.ToArray());
            }
        }
        finally
        {
            CleanupCacheDir(cachePath);
        }
    }

    [TestMethod]
    public async Task CooldownAndManualDebounceThrottleRequestsCorrectly()
    {
        var cachePath = CreateTempCachePath();
        try
        {
            var now = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
            int hits = 0;
            using var handler = new StubHttpHandler((_, _) =>
            {
                hits++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""["Friend"]""", Encoding.UTF8, "application/json")
                });
            });

            using var service = new SupporterRollService(
                [SupporterRollService.PrimaryEndpoint],
                handler,
                cachePath,
                embeddedFallback: [],
                utcNow: () => now,
                autoRefreshCooldown: TimeSpan.FromSeconds(60),
                manualRefreshDebounce: TimeSpan.FromSeconds(3));

            await service.RefreshAsync(force: false);
            Assert.AreEqual(1, hits);

            // Second auto refresh within 60s is skipped.
            now = now.AddSeconds(30);
            await service.RefreshAsync(force: false);
            Assert.AreEqual(1, hits);

            // Manual refresh bypasses the 60s auto cooldown.
            await service.RefreshAsync(force: true);
            Assert.AreEqual(2, hits);

            // Immediate second manual refresh within 3s is debounced.
            now = now.AddSeconds(1);
            await service.RefreshAsync(force: true);
            Assert.AreEqual(2, hits);

            // Once 3s manual debounce passes, manual refresh runs again.
            now = now.AddSeconds(3);
            await service.RefreshAsync(force: true);
            Assert.AreEqual(3, hits);

            // Once 60s auto cooldown passes, auto refresh runs again.
            now = now.AddSeconds(61);
            await service.RefreshAsync(force: false);
            Assert.AreEqual(4, hits);
        }
        finally
        {
            CleanupCacheDir(cachePath);
        }
    }

    [TestMethod]
    public async Task CancellationAndDisposalAbortCleanlyWithoutErrorState()
    {
        var cachePath = CreateTempCachePath();
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var handler = new StubHttpHandler(async (_, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            });

            using (var service = new SupporterRollService(
                       [SupporterRollService.PrimaryEndpoint], handler, cachePath, embeddedFallback: ["Keep"]))
            {
                using var cts = new CancellationTokenSource();
                var task = service.RefreshAsync(force: true, cts.Token);
                await started.Task;
                cts.Cancel();

                bool canceled = false;
                try { await task; }
                catch (OperationCanceledException) { canceled = true; }

                Assert.IsTrue(canceled);
                Assert.IsFalse(service.Current.IsRefreshing);
                Assert.IsFalse(service.Current.LastRefreshFailed);
                CollectionAssert.AreEqual(new[] { "Keep" }, service.Current.Names.ToArray());
            }

            // Disposing while in flight must return gracefully without throwing.
            var started2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var handler2 = new StubHttpHandler(async (_, ct) =>
            {
                started2.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
            });
            var disposableService = new SupporterRollService(
                [SupporterRollService.PrimaryEndpoint], handler2, cachePath, embeddedFallback: ["Keep"]);
            var inFlight = disposableService.RefreshAsync(force: true);
            await started2.Task;
            disposableService.Dispose();
            var finalSnap = await inFlight;
            CollectionAssert.AreEqual(new[] { "Keep" }, finalSnap.Names.ToArray());
        }
        finally
        {
            CleanupCacheDir(cachePath);
        }
    }

    [TestMethod]
    public void SupporterRollTryParseRemoteCapsAtMaxEntries()
    {
        var payload = JsonSerializer.Serialize(Enumerable.Range(0, 15).Select(i => $"Friend{i}"));
        Assert.IsTrue(SupporterRoll.TryParseRemote(payload, out var parsed, maxEntries: 5));
        Assert.AreEqual(5, parsed.Count);
    }

    [TestMethod]
    public void ThanksViewModelValidatesAliasResetsConsentOnEditAndResetsOnDeactivate()
    {
        var cachePath = CreateTempCachePath();
        try
        {
            using var handler = new StubHttpHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") }));
            using var service = new SupporterRollService(
                [SupporterRollService.PrimaryEndpoint], handler, cachePath, embeddedFallback: []);

            var vm = new ThanksViewModel(service);
            vm.Activate();

            Assert.IsTrue(vm.IsEmpty);
            Assert.IsFalse(vm.HasNames);
            Assert.IsFalse(vm.IsAliasValid);
            Assert.IsFalse(vm.CanCopyDraft);
            Assert.IsFalse(vm.HasDraftPreview);

            // Invalid input shows validation hint and disables consent/copy.
            vm.AliasInput = "12345";
            Assert.IsFalse(vm.IsAliasValid);
            Assert.IsTrue(vm.ShowInvalidAlias);
            Assert.IsFalse(vm.CanCopyDraft);

            // Valid alias enables consent; draft only appears after explicit consent.
            vm.AliasInput = " 听众·ＱＡ ";
            Assert.IsTrue(vm.IsAliasValid);
            Assert.IsFalse(vm.ShowInvalidAlias);
            Assert.IsFalse(vm.HasDraftPreview);
            Assert.IsFalse(vm.CanCopyDraft);

            vm.HasConsented = true;
            Assert.IsTrue(vm.HasDraftPreview);
            Assert.IsTrue(vm.CanCopyDraft);
            StringAssert.Contains(vm.DraftPreview, "听众·QA");

            vm.RecordCopySucceeded();
            Assert.AreEqual("Thanks.Copied", vm.StatusMessageKey);

            // Editing alias revokes previous consent and resets status back to send prompt.
            vm.AliasInput = "新代号";
            Assert.IsFalse(vm.HasConsented);
            Assert.IsFalse(vm.HasDraftPreview);
            Assert.IsFalse(vm.CanCopyDraft);
            Assert.AreEqual("Thanks.Send", vm.StatusMessageKey);

            vm.HasConsented = true;
            Assert.IsTrue(vm.CanCopyDraft);

            // Leaving page clears form for privacy.
            vm.Deactivate();
            Assert.AreEqual(string.Empty, vm.AliasInput);
            Assert.IsFalse(vm.HasConsented);
            Assert.IsFalse(vm.HasDraftPreview);
            Assert.IsFalse(vm.CanCopyDraft);
        }
        finally
        {
            CleanupCacheDir(cachePath);
        }
    }

    [TestMethod]
    public async Task ThanksViewModelReflectsLiveRefreshEmptyPopulatedOfflineAndLanguageReset()
    {
        var cachePath = CreateTempCachePath();
        var previousLanguage = Translations.ActiveLanguage;
        try
        {
            string? responseBody = """["Alice","清风"]""";
            HttpStatusCode status = HttpStatusCode.OK;
            using var handler = new StubHttpHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(status)
                {
                    Content = new StringContent(responseBody ?? string.Empty, Encoding.UTF8, "application/json")
                }));
            using var service = new SupporterRollService(
                [SupporterRollService.PrimaryEndpoint],
                handler,
                cachePath,
                embeddedFallback: [],
                manualRefreshDebounce: TimeSpan.Zero);

            using var localization = new LocalizationService();
            localization.Apply(InterfaceLanguage.SimplifiedChinese, dispatcher: null);
            var vm = new ThanksViewModel(service, localization);
            vm.Activate();

            // Initially empty embedded snapshot.
            Assert.IsTrue(vm.IsEmpty);
            Assert.IsFalse(vm.HasNames);
            Assert.AreEqual(Translations.Get("Thanks.Status.CachedEmpty"), vm.SyncStatusText);

            // Live refresh populates names.
            await vm.RefreshAsync(force: false, CancellationToken.None);
            Assert.IsFalse(vm.IsEmpty);
            Assert.IsTrue(vm.HasNames);
            CollectionAssert.AreEqual(new[] { "Alice", "清风" }, vm.Names.ToArray());
            Assert.AreEqual(Translations.Format("Thanks.Status.SyncedCount", 2), vm.SyncStatusText);

            // Subsequent offline failure preserves names and shows calm offline status cue.
            status = HttpStatusCode.ServiceUnavailable;
            await vm.RefreshAsync(force: true, CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "Alice", "清风" }, vm.Names.ToArray());
            Assert.AreEqual(Translations.Get("Thanks.Status.Offline"), vm.RefreshHint);

            Assert.AreEqual(Translations.Format("Thanks.Status.CachedCount", 2), vm.SyncStatusText);

            // Prepare a consented draft, then switch language -> draft and consent must reset.
            vm.AliasInput = "听众A";
            vm.HasConsented = true;
            Assert.IsTrue(vm.CanCopyDraft);
            localization.Apply(InterfaceLanguage.English, dispatcher: null);
            Assert.AreEqual(string.Empty, vm.AliasInput);
            Assert.IsFalse(vm.HasConsented);
            Assert.IsFalse(vm.CanCopyDraft);
            Assert.AreEqual(Translations.Get("Thanks.Status.Offline", LocalizationLanguage.English), vm.RefreshHint);

            vm.Deactivate();
        }
        finally
        {
            Translations.SetActiveLanguage(previousLanguage);
            CleanupCacheDir(cachePath);
        }
    }

    [TestMethod]
    public void SupporterPagesCoverEveryAliasOnceAndQuerySearchesAllPages()
    {
        var path = CreateTempCachePath();
        try
        {
            string[] aliases = Enumerable.Range(0, SupporterRoll.MaxEntries)
                .Select(i => $"Guest{i:D4}").ToArray();
            using var service = new SupporterRollService(null, null, path, aliases);
            var vm = new ThanksViewModel(service);
            vm.Activate();
            Assert.IsTrue(vm.ShowPager && vm.CanSearch);
            vm.PreviousPage();
            Assert.IsFalse(vm.HasPrevious);
            var all = new List<string>();
            for (int i = 0; i < aliases.Length; i += ThanksViewModel.PageSize)
            {
                Assert.IsTrue(vm.Names.Count is > 0 and <= ThanksViewModel.PageSize);
                all.AddRange(vm.Names);
                vm.NextPage();
            }
            Assert.IsFalse(vm.HasNext);
            CollectionAssert.AreEqual(aliases, all.ToArray());
            vm.Query = "  ｇＵＥＳＴ０１２３ ";
            Assert.IsFalse(vm.ShowPager);
            CollectionAssert.AreEqual(new[] { "Guest0123" }, vm.Names.ToArray());
            vm.Query = "未登记";
            Assert.IsTrue(vm.NoMatches && !vm.IsEmpty && !vm.HasNames);
            vm.AliasInput = "guest1999";
            Assert.AreEqual(Translations.Get("Thanks.AlreadyListed"), vm.AliasRuleText);
            vm.Query = "Guest00";
            Assert.AreEqual(Translations.Format("Thanks.Results", 100), vm.SyncStatusText);
            vm.NextPage();
            Assert.IsTrue(vm.HasPrevious);
            vm.Deactivate();
            Assert.IsFalse(vm.HasQuery || vm.HasPrevious || vm.NoMatches);
            Assert.AreEqual("Guest0000", vm.Names[0]);
        }
        finally { CleanupCacheDir(path); }
    }

    [TestMethod]
    public async Task LiveRollRefreshClampsPagesAndPreservesLocalSearchWithoutSendingIt()
    {
        var path = CreateTempCachePath();
        try
        {
            var calls = new List<string>();
            var response = """["春天", "夏天"]""";
            using var handler = new StubHttpHandler((request, _) =>
            {
                calls.Add(request.RequestUri!.AbsoluteUri);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(response, Encoding.UTF8, "application/json")
                });
            });
            string[] aliases = Enumerable.Range(0, 45).Select(i => $"春天{i}").ToArray();
            using var service = new SupporterRollService(null, handler, path, aliases, manualRefreshDebounce: TimeSpan.Zero);
            var vm = new ThanksViewModel(service);
            vm.Activate();
            vm.Query = "春天";
            vm.NextPage();
            vm.NextPage();
            vm.AliasInput = "夏天";
            Assert.AreEqual(0, calls.Count);
            await vm.RefreshAsync(true, CancellationToken.None);
            Assert.AreEqual("春天", vm.Names.Single());
            Assert.IsTrue(vm.CanSearch && !vm.HasPrevious && !vm.HasNext);
            Assert.AreEqual(Translations.Get("Thanks.AlreadyListed"), vm.AliasRuleText);
            vm.Query = "";
            Assert.IsFalse(vm.CanSearch);
            Assert.AreEqual(2, vm.Names.Count);
            response = "[]";
            await vm.RefreshAsync(true, CancellationToken.None);
            Assert.IsTrue(vm.IsEmpty && !vm.NoMatches);
            Assert.AreEqual(Translations.Get("Thanks.Rules"), vm.AliasRuleText);
            CollectionAssert.AreEqual(new[] { SupporterRollService.PrimaryEndpoint, SupporterRollService.PrimaryEndpoint }, calls);
            vm.Deactivate();
        }
        finally { CleanupCacheDir(path); }
    }

    [TestMethod]
    public void RegistrationIsAboveNamesAndSponsorShortcutUsesTheSameSettingsGroup()
    {
        var view = XDocument.Load(RepoPath("src", "AFMediaBar", "Views", "Pages", "ThanksPage.xaml"));
        var groups = view.Descendants().Where(el => el.Name.LocalName == "SettingsGroup").ToArray();
        var register = SettingsSearchIndex.FindTarget("Thanks.Register");
        var list = SettingsSearchIndex.FindTarget("Thanks.Wall.Group");
        Assert.IsNotNull(register);
        Assert.IsNotNull(list);
        Assert.AreEqual(0, register.Value.GroupIndex);
        Assert.AreEqual(1, list.Value.GroupIndex);
        Assert.AreEqual("{DynamicResource Loc.Thanks.Register}", groups.First().Attribute("Header")?.Value);
        Assert.AreEqual("{DynamicResource Loc.Thanks.Wall.Group}", groups.Last().Attribute("Header")?.Value);
        var sponsor = File.ReadAllText(RepoPath("src", "AFMediaBar", "Views", "Pages", "SponsorPage.xaml.cs"));
        StringAssert.Contains(sponsor, "NavigateToSetting(\"Thanks.Register\")");
    }

    [TestMethod]
    public void ThanksPageXamlWiresLiveWallEmptyStateRefreshAndDraftControls()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Load(RepoPath("src", "AFMediaBar", "Views", "Pages", "ThanksPage.xaml"));
        XElement Named(string name) => doc.Descendants().Single(el => (string?)el.Attribute(x + "Name") == name);

        var wall = Named("ThankedNames");
        Assert.AreEqual("False", (string?)wall.Attribute("Focusable"));
        Assert.AreEqual("{Binding ViewModel.Names}", (string?)wall.Attribute("ItemsSource"));
        StringAssert.Contains((string?)wall.Attribute("Visibility") ?? string.Empty, "ViewModel.HasNames");

        var empty = Named("EmptyRollState");
        StringAssert.Contains((string?)empty.Attribute("Visibility") ?? string.Empty, "ViewModel.IsEmpty");

        var refresh = Named("RefreshRollButton");
        Assert.AreEqual("RefreshRoll_Click", (string?)refresh.Attribute("Click"));
        Assert.AreEqual("{Binding ViewModel.CanRefresh}", (string?)refresh.Attribute("IsEnabled"));

        var status = Named("SyncStatusText");
        Assert.AreEqual("{Binding ViewModel.SyncStatusText}", (string?)status.Attribute("Text"));
        Assert.AreEqual("Polite", (string?)status.Attribute("AutomationProperties.LiveSetting"));

        var alias = Named("ThanksAlias");
        Assert.AreEqual("False", (string?)alias.Attribute("IsUndoEnabled"));
        StringAssert.Contains((string?)alias.Attribute("Text") ?? string.Empty, "ViewModel.AliasInput");

        var consent = Named("ThanksConsent");
        StringAssert.Contains((string?)consent.Attribute("IsChecked") ?? string.Empty, "ViewModel.HasConsented");
        Assert.AreEqual("{Binding ViewModel.IsAliasValid}", (string?)consent.Attribute("IsEnabled"));

        var draft = Named("ThanksDraft");
        Assert.AreEqual("True", (string?)draft.Attribute("IsReadOnly"));
        StringAssert.Contains((string?)draft.Attribute("Text") ?? string.Empty, "ViewModel.DraftPreview");
        StringAssert.Contains((string?)draft.Attribute("Visibility") ?? string.Empty, "ViewModel.HasDraftPreview");

        var copy = Named("CopyThanksButton");
        Assert.AreEqual("CopyThanks_Click", (string?)copy.Attribute("Click"));
        Assert.AreEqual("{Binding ViewModel.CanCopyDraft}", (string?)copy.Attribute("IsEnabled"));
    }

    [TestMethod]
    public void ThanksPageEnforcesAntiJaggedChineseRenderingDefaults()
    {
        var root = XElement.Load(RepoPath("src", "AFMediaBar", "Views", "Pages", "ThanksPage.xaml"));
        Assert.AreEqual("True", (string?)root.Attribute("UseLayoutRounding"));
        Assert.AreEqual("False", (string?)root.Attribute("SnapsToDevicePixels"));
        Assert.AreEqual("Ideal", (string?)root.Attribute("TextOptions.TextFormattingMode"));
        Assert.AreEqual("Grayscale", (string?)root.Attribute("TextOptions.TextRenderingMode"));
        Assert.AreEqual("Animated", (string?)root.Attribute("TextOptions.TextHintingMode"));
        Assert.IsFalse(root.DescendantsAndSelf().Attributes("RenderOptions.ClearTypeHint")
            .Any(a => string.Equals(a.Value, "Enabled", StringComparison.OrdinalIgnoreCase)));

        var allowedWeights = new HashSet<string>(StringComparer.Ordinal) { "Normal", "Medium", "Bold", "{DynamicResource AppTextMediumFontWeight}", "{DynamicResource AppTextStrongFontWeight}" };
        foreach (var element in root.Descendants())
        {
            if (element.Attribute("FontWeight")?.Value is { } weight)
                Assert.IsTrue(allowedWeights.Contains(weight), $"Unexpected non-bundled FontWeight '{weight}' on <{element.Name.LocalName}>.");

            if (element.Name.LocalName is "TextBlock" or "Button" or "CheckBox")
            {
                if (element.Attribute("FontSize")?.Value is { } rawSize &&
                    double.TryParse(rawSize, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var size))
                {
                    Assert.AreEqual(Math.Truncate(size), size, $"Fractional FontSize '{rawSize}' on <{element.Name.LocalName}> degrades 96-DPI CJK legibility.");
                    Assert.IsTrue(size >= 13d, $"FontSize '{rawSize}' on <{element.Name.LocalName}> is too small for CJK strokes at 96 DPI.");
                }

                if (element.Attribute("LineHeight")?.Value is { } rawLineHeight &&
                    double.TryParse(rawLineHeight, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lineHeight))
                {
                    Assert.AreEqual(Math.Truncate(lineHeight), lineHeight, $"Fractional LineHeight '{rawLineHeight}' on <{element.Name.LocalName}> degrades pixel alignment.");
                }
            }
        }
    }

    [TestMethod]
    public void WebsiteBuildPublishesSupportersJsonFromDocsSourceOfTruth()
    {
        var buildScript = File.ReadAllText(RepoPath("website", "scripts", "build.mjs"));
        StringAssert.Contains(buildScript, "../../tools/supporters.mjs");
        StringAssert.Contains(buildScript, "../../docs/supporters.json");
        StringAssert.Contains(buildScript, "new URL('supporters.json', dist)");
    }

    private sealed class StubHttpHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
