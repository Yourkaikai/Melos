using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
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
        page.ForgetFolderButton = new Wpf.Ui.Controls.Button();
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
