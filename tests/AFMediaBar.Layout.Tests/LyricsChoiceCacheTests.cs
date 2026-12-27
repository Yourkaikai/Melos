using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class LyricsChoiceCacheTests
{
    private static readonly LyricsRequest Request = new("Test", "Author", "", 210, null, SourceAppId: "Spotify.exe");
    private const string Source = LyricsSourceCatalog.QQMusic;
    private static readonly LyricsResult Auto = new(Source, LyricsTextParser.Parse("[00:01]Test")) { TimingKey = "auto" };
    private static readonly LyricsResult Picked = Auto with { TimingKey = "choice" };
    private AppSettings _previous = null!;

    [TestInitialize]
    public void Setup()
    {
        _previous = SettingsManager.Current;
        SettingsManager.Current = new AppSettings { LyricsSource = new([Source]) };
    }

    [TestCleanup]
    public void Cleanup() => SettingsManager.Current = _previous;

    [TestMethod]
    public void Bug1030_RestoringAutomaticWakesAPausedSelectedTrackWithAnExistingCacheHit()
    {
        var provider = new SongLyricsChoiceTests.Provider(Source, _ => Task.FromResult<LyricsResult?>(Auto));
        var builder = new MediaSnapshotBuilder(new LyricsService(provider));
        LyricsResult? Read() => builder.GetLyrics("session", "Spotify.exe", "Test", "Author", "", 12, 210, false);
        try
        {
            Assert.AreSame(Auto, Read());
            Assert.IsTrue(SongLyricsChoice.Remember(SettingsManager.Current, Request, new(Source, Picked)));
            Assert.AreSame(Picked, Read());
            int wakes = 0;
            builder.EnrichmentCompleted += () => wakes++;
            Assert.IsTrue(SongLyricsChoice.Remember(SettingsManager.Current, Request, null));
            Assert.AreEqual(1, wakes);
            Assert.AreSame(Auto, Read());
            Assert.AreEqual(1, provider.Calls);
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [TestMethod]
    public void Bug1031_RepeatedFirstChoiceRefreshesAStaleFailureWithoutEvictingAnotherRecording()
    {
        var settings = SettingsManager.Current;
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Request, new(Source, Picked)));
        var saved = settings.SongLyricsChoices[0] with { };
        SettingsManager.Current = new AppSettings { SongLyricsChoices = [saved] };
        settings = SettingsManager.Current;
        Assert.AreSame(saved, settings.SongLyricsChoices[0]);
        var cache = new LyricsCache();
        cache.Set("song", null, new(Request));
        cache.Set("other", Auto, new(Request with { Artist = "Other" }));
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Request, new(Source, Picked)));
        Assert.AreNotSame(saved, settings.SongLyricsChoices[0]);
        Assert.IsTrue(cache.ConsumeChoiceChange(Request));
        Assert.IsFalse(cache.ConsumeChoiceChange(Request));
        Assert.IsTrue(cache.TryGetValue("song", out var selected));
        Assert.AreSame(Picked, selected);
        Assert.IsTrue(cache.TryGetValue("other", out var other));
        Assert.AreSame(Auto, other);
    }

    [TestMethod]
    [DataRow(29)]
    [DataRow(30)]
    public async Task Bug1034_KuwoPreviewKeepsTheChoiceIdentityButSearchesForFullLyrics(int duration)
    {
        var song = MediaSnapshot.Disconnected with
        {
            IsConnected = true, Title = "Test", Artist = "Author", SourceId = "KwMusic.exe", Duration = duration
        };
        var request = SongLyricsChoice.Request(song);
        Assert.IsNull(request.DurationSeconds);
        Assert.AreEqual((double)duration, request.ChoiceDurationSeconds);
        var provider = new SongLyricsChoiceTests.Provider(Source, _ => Task.FromResult<LyricsResult?>(Auto));
        var choices = await new LyricsService(provider).FindAlternativesAsync(request, default);
        Assert.AreEqual(1, choices.Count);
        Assert.IsNotNull(provider.Request);
        Assert.IsNull(provider.Request.DurationSeconds);
        Assert.IsTrue(SongLyricsChoice.Remember(SettingsManager.Current, request, choices.Single()));
        Assert.IsNotNull(SongLyricsChoice.Find(SettingsManager.Current, request));
        Assert.IsTrue(SongLyricsChoice.Remember(SettingsManager.Current, request, null));
        Assert.IsNull(SongLyricsChoice.Find(SettingsManager.Current, request));
    }

    [TestMethod]
    public void Bug1032_ProviderWakesOnlyForItsOwnTrackIncludingRestore()
    {
        var settings = SettingsManager.Current;
        var cache = new LyricsCache();
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "Spotify.exe", Artist = "Author", Title = "Test", Duration = 210
        };
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Request with { Title = "Other" }, new(Source, Auto)));
        Assert.IsFalse(cache.ConsumeChoiceChangeFor(track));
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Request, new(Source, Picked)));
        Assert.IsTrue(cache.ConsumeChoiceChangeFor(track));
        Assert.IsTrue(SongLyricsChoice.Remember(settings, Request, null));
        Assert.IsTrue(cache.ConsumeChoiceChangeFor(track));
        Assert.IsFalse(cache.ConsumeChoiceChangeFor(track));
    }

    [TestMethod]
    public void Bug1242_ChoiceInvalidatesStaleFailureEvenAfterCollection()
    {
        var settings = SettingsManager.Current;
        var key = SongLyricsChoice.Key(Request)!;
        var saved = new SongLyricsChoice(key, Source, "choice");
        settings.SongLyricsChoices = [saved];
        var cache = new LyricsCache();
        cache.Set("song", null, new(Request));
        PickTemporary(settings);
        GC.Collect();
        Assert.IsFalse(settings.SongLyricsChoices[0].TryGetApplied(out _));
        Assert.IsTrue(cache.ConsumeChoiceChange(Request));
        Assert.IsFalse(cache.TryGetValue("song", out _));

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void PickTemporary(AppSettings value) =>
            Assert.IsTrue(SongLyricsChoice.Remember(value, Request, new(Source, Picked with { })));
    }

    [TestMethod]
    [DataRow(@"C:\Music\KwMusic.exe")]
    [DataRow("KuwoMusic")]
    public void Bug1242_KuwoPreviewIdentityUsesTheSourcePolicy(string source)
    {
        var request = SongLyricsChoice.Request(MediaSnapshot.Disconnected with { SourceId = source, Duration = 30 });
        Assert.IsNull(request.DurationSeconds);
        Assert.AreEqual(30d, request.ChoiceDurationSeconds);
    }
}
