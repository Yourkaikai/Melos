using System.Reflection;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows.Controls;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>单曲歌词比较、保存和恢复。 / Track-specific lyric comparison, persistence and automatic fallback.</summary>
[TestClass]
[DoNotParallelize]
public sealed class SongLyricsChoiceTests
{
    // Old page tests bypass both the XAML constructor and field initializers.
    internal static void AttachChoiceControls(LyricsPage page)
    {
        typeof(LyricsPage).GetField("_choiceScope", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(page, new ShareLookupCancellationScope());
        page.FolderButton = new Wpf.Ui.Controls.Button();
        page.FolderLabel = new TextBlock();
        page.AdditionalFolders = new ItemsControl();
        page.SpwSetup = new Wpf.Ui.Controls.Button();
        page.SpwDisconnect = new Wpf.Ui.Controls.Button();
        page.SpwEditor = new Border();
        page.SpwStatus = new TextBlock();
        page.SpwError = new TextBlock();
        page.SpwToken = new PasswordBox();
        page.ForgetFolderButton = new Wpf.Ui.Controls.Button();
        page.EmbeddedFolderRow = new AFMediaBar.Components.SettingsRow();
        page.PreferEmbeddedLyricsSwitch = new Wpf.Ui.Controls.ToggleSwitch();
        page.FolderError = new TextBlock();
        page.SongChoiceRow = new AFMediaBar.Components.SettingsRow();
        page.ChooseLyricsButton = new Wpf.Ui.Controls.Button();
        page.RestoreLyricsButton = new Wpf.Ui.Controls.Button();
        page.ChoiceStatus = new TextBlock();
        page.ChoiceList = new ItemsControl();
        page.ChoicePanel = new StackPanel();
    }

    private const string A = LyricsSourceCatalog.QQMusic;
    private const string B = LyricsSourceCatalog.NetEaseSearch;
    private static readonly LyricsRequest Track = new("Synthetic recording", "Artist", "Album", 219.85, null, SourceAppId: "Spotify.exe");
    private static readonly LyricsResult First = Result(A, "one");
    private static readonly LyricsResult Second = Result(B, "two");
    private AppSettings _old = null!;

    private static LyricsResult Result(string provider, string id) => new(provider,
        new LyricDocument([new LyricLine(0, 2, "preview " + id)], LyricsSyncType.LineSynced, "lrc"))
        { TimingKey = provider + ":" + id };

    internal sealed class Provider(string name, Func<CancellationToken, Task<LyricsResult?>> lookup) : ILyricsProvider
    {
        public int Calls;
        public LyricsRequest? Request;
        public string SourceName => name;

        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            Request = request;
            return lookup(cancellationToken);
        }
    }

    [TestInitialize]
    public void Before()
    {
        _old = SettingsManager.Current;
        SettingsManager.Current = new AppSettings { LyricsSource = new([A, B]) };
    }

    [TestCleanup]
    public void After() => SettingsManager.Current = _old;

    [TestMethod]
    public async Task Bug1383_DisabledSourcesAndMissingSongIdAreNotConnectionFailures()
    {
        var source = new Provider(LyricsSourceCatalog.NetEase, _ => Task.FromResult<LyricsResult?>(null));
        var service = new LyricsService(source);
        SettingsManager.Current.LyricsSource = new([]);
        Assert.AreEqual(LyricsEmptyReason.Disabled, (await service.FindAlternativesAsync(Track, default)).EmptyReason);
        SettingsManager.Current.LyricsSource = new([LyricsSourceCatalog.NetEase]);
        Assert.AreEqual(LyricsEmptyReason.NoSource, (await service.FindAlternativesAsync(Track, default)).EmptyReason);
        Assert.AreEqual(0, source.Calls);
        var withId = Track with { NetEaseSongId = "42" };
        Assert.AreEqual(LyricsEmptyReason.None, (await service.FindAlternativesAsync(withId, default)).EmptyReason);
        Assert.AreEqual(1, source.Calls);
    }

    [TestMethod]
    public async Task Bug1383_SwallowedSearchFaultsStayWithTheirSourceAndNeverExposeQueries()
    {
        var root = Directory.CreateTempSubdirectory("Melos-Lyrics-");
        try
        {
            using var log = new AppLogService(root.FullName);
            var dns = new Provider(A, async token =>
            {
                await Task.Yield();
                throw new HttpRequestException("secret", new SocketException((int)SocketError.HostNotFound));
            });
            var denied = new Provider(B, async token =>
            {
                await LyricsSearch.FindAsync(LyricsSearch.ToTrackMetadata(Track),
                    _ => throw new SocketException((int)SocketError.AccessDenied),
                    Lyricify.Lyrics.Searchers.Helpers.CompareHelper.MatchType.High, token);
                return null;
            });
            var service = new LyricsService(dns, denied);
            var result = await service.FindAlternativesAsync(Track, default);
            Assert.AreEqual(LyricsEmptyReason.Network, result.EmptyReason);
            Assert.IsNull(await service.GetLyricsAsync(Track, default));
            log.Flush(TimeSpan.FromSeconds(2));
            var report = SupportDiagnostics.RecentEvents(log.SnapshotForDiagnostics(), DateTime.Now);
            Assert.AreEqual(2, report.Length);
            StringAssert.Contains(report[0], "lyrics.manual  QQMusic=Dns NeteaseSearch=AccessDenied");
            StringAssert.Contains(report[1], "lyrics.auto  QQMusic=Dns NeteaseSearch=AccessDenied");
            Assert.IsFalse(report.Any(line => line.Contains("secret") || line.Contains(Track.Title)));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task Bug1383_TimeoutOrFaultNeverOverwritesAValidChoiceOrLaterEmptyLookup()
    {
        var slow = new Provider(A, async token => { await Task.Delay(Timeout.Infinite, token); return null; });
        var timeout = new LyricsService(TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(1), slow);
        Assert.AreEqual(LyricsEmptyReason.Timeout, (await timeout.FindAlternativesAsync(Track, default)).EmptyReason);
        var refused = new Provider(A, _ => throw new SocketException((int)SocketError.ConnectionRefused));
        var good = new Provider(B, _ => Task.FromResult<LyricsResult?>(Second));
        var choices = await new LyricsService(refused, good).FindAlternativesAsync(Track, default);
        Assert.AreSame(Second, choices.Single().Lyrics);
        Assert.AreEqual(LyricsEmptyReason.None, choices.EmptyReason);
        var absent = new Provider(A, _ => throw new HttpRequestException("missing", null, HttpStatusCode.NotFound));
        Assert.AreEqual(LyricsEmptyReason.None, (await new LyricsService(absent).FindAlternativesAsync(Track, default)).EmptyReason);
    }

    private sealed class OfflineReply(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    [TestMethod]
    [DataRow(404, "None")]
    [DataRow(407, "Network")]
    [DataRow(429, "Unavailable")]
    [DataRow(504, "Timeout")]
    public async Task Bug1383_CatalogRefusalsAreDistinctFromNormalMisses(int status, string reason)
    {
        SettingsManager.Current.LyricsSource = new([LyricsSourceCatalog.Lrclib]);
        using var http = new HttpClient(new OfflineReply((HttpStatusCode)status));
        var service = new LyricsService(new LrclibLyricsProvider(http));
        var results = await service.FindAlternativesAsync(Track, default);
        Assert.AreEqual(0, results.Count);
        Assert.AreEqual(reason, results.EmptyReason.ToString());
    }

    [TestMethod]
    public async Task OnlyEnabledDistinctSourcesInPreferenceOrderEvenWhenSlower()
    {
        var settings = SettingsManager.Current;
        settings.LyricsSource = new([A, B, LyricsSourceCatalog.Kugou, LyricsSourceCatalog.Lrclib]);
        settings.LyricsMatchStrictness = LyricsMatchStrictness.Exact;
        settings.LyricsInfoLineFilterEnabled = false;
        var whenBothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = new Provider(A, async token => { await whenBothStarted.Task.WaitAsync(token); return First; });
        var b = new Provider(B, _ => { whenBothStarted.TrySetResult(); return Task.FromResult<LyricsResult?>(Second); });
        var duplicate = new Provider(LyricsSourceCatalog.Kugou, _ => Task.FromResult<LyricsResult?>(First));
        var disabled = new Provider(LyricsSourceCatalog.SodaMusic, _ => throw new InvalidOperationException());
        var empty = new Provider(LyricsSourceCatalog.Lrclib, _ => Task.FromResult<LyricsResult?>(new("empty", LyricDocument.Empty)));
        var service = new LyricsService(b, duplicate, disabled, a, empty);
        var hits = await service.FindAlternativesAsync(Track, default);
        CollectionAssert.AreEqual(new[] { A, B }, hits.Select(h => h.Provider).ToArray());
        Assert.AreEqual(0, disabled.Calls);
        Assert.IsFalse(a.Request!.FilterInfoLines);
        Assert.AreEqual(LyricsMatchStrictness.Exact, b.Request!.MatchStrictness);
        Assert.AreEqual(1, empty.Calls);
        settings.LyricsSource = new([]);
        Assert.AreEqual(0, (await service.FindAlternativesAsync(Track, default)).Count);
        Assert.AreEqual(1, a.Calls);
        Assert.AreEqual(1, b.Calls);
    }

    [TestMethod]
    public async Task TimedOutOrFaultingSourcesDoNotBlockGoodResultsAndCancellationWins()
    {
        var quick = new Provider(A, _ => Task.FromResult<LyricsResult?>(First));
        var slow = new Provider(B, _ => new TaskCompletionSource<LyricsResult?>().Task);
        var service = new LyricsService(TimeSpan.FromMilliseconds(65), TimeSpan.FromSeconds(2), quick, slow);
        Assert.AreSame(First, (await service.FindAlternativesAsync(Track, default)).Single().Lyrics);
        using var canceled = new CancellationTokenSource();
        var task = service.FindAlternativesAsync(Track, canceled.Token);
        canceled.Cancel();
        try { await task; Assert.Fail("A canceled comparison must not return choices."); }
        catch (OperationCanceledException) { Assert.IsTrue(task.IsCanceled); }
        var error = new Provider(B, _ => throw new InvalidOperationException());
        Assert.AreSame(First, (await new LyricsService(quick, error).FindAlternativesAsync(Track, default)).Single().Lyrics);
    }

    [TestMethod]
    public async Task RememberAcrossRestartByRecordingOnlyAndRespectDisabledSourceAndReset()
    {
        var a = new Provider(A, _ => Task.FromResult<LyricsResult?>(First));
        var b = new Provider(B, _ => Task.FromResult<LyricsResult?>(Second));
        var service = new LyricsService(a, b);
        var settings = SettingsManager.Current;
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Track, new(B, Second)));
        var json = JsonSerializer.Serialize(settings.SongLyricsChoices);
        Assert.IsFalse(json.Contains(Track.Title));
        Assert.IsFalse(json.Contains("preview"));
        SettingsManager.Current = new AppSettings
        {
            LyricsSource = new([A, B]),
            SongLyricsChoices = JsonSerializer.Deserialize<SongLyricsChoice[]>(json)
        };
        var reloaded = SettingsManager.Current;
        Assert.AreSame(Second, await service.GetLyricsAsync(Track, default));
        Assert.AreEqual(0, a.Calls);
        foreach (var other in new[] { Track with { Title = "Other" }, Track with { Artist = "Cover" },
            Track with { Album = "Live" }, Track with { DurationSeconds = 228 },
            Track with { SourceAppId = "Other" }, Track with { DurationSeconds = null } })
            Assert.IsNull(SongLyricsChoice.Find(reloaded, other));
        reloaded.LyricsSource = new([A]);
        Assert.AreSame(First, await service.GetLyricsAsync(Track, default));
        Assert.AreEqual(1, b.Calls);
        reloaded.LyricsSource = new([A, B]);
        Assert.IsTrue(SongLyricsChoice.Remember(reloaded, Track, null));
        Assert.IsNull(SongLyricsChoice.Find(reloaded, Track));
        Assert.AreSame(First, await service.GetLyricsAsync(Track, default));
    }

    [TestMethod]
    public async Task ChangedEntryOrUnavailablePreferenceFallsBackWithoutQueryingTwice()
    {
        Assert.IsTrue(SongLyricsChoice.Remember(SettingsManager.Current, Track, new(B, Second)));
        foreach (var value in new[] { Result(B, "different") with { MatchScore = 60 }, null })
        {
            var a = new Provider(A, _ => Task.FromResult<LyricsResult?>(First));
            var b = new Provider(B, _ => Task.FromResult(value));
            Assert.AreSame(First, await new LyricsService(a, b).GetLyricsAsync(Track, default));
            Assert.AreEqual(1, b.Calls);
            Assert.AreEqual(1, a.Calls);
        }
    }

    [TestMethod]
    public void BoundedSettingsRejectInvalidOrAmbiguousPreferences()
    {
        var settings = SettingsManager.Current;
        Assert.IsFalse(SongLyricsChoice.Remember(settings, Track with { Artist = "" }, new(A, First)));
        Assert.IsFalse(SongLyricsChoice.Remember(settings, Track, new(A, First with { TimingKey = null })));
        for (int i = 0; i < 80; i++)
            SongLyricsChoice.Remember(settings, Track with { Title = i.ToString() }, new(A, First));
        Assert.AreEqual(SongLyricsChoice.Capacity, settings.SongLyricsChoices.Count);
        Assert.IsNull(SongLyricsChoice.Find(settings, Track with { Title = "0" }));
        Assert.IsNotNull(SongLyricsChoice.Find(settings, Track with { Title = "79" }));
        var pick = settings.SongLyricsChoices[0];
        settings.SongLyricsChoices = [null!, pick, pick, pick with { Track = "bad" }, pick with { Provider = "wrong" }];
        Assert.AreEqual(1, settings.SongLyricsChoices.Count);
        Assert.AreEqual(0, SettingsResetPolicy.WithPersonalDataFrom(settings, new()).SongLyricsChoices.Count);
    }
}
