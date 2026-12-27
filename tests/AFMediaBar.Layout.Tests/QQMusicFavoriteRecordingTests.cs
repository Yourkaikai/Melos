using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class QQMusicFavoriteRecordingTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static MediaSnapshot Song => MediaSnapshot.Disconnected with
    {
        IsConnected = true, Title = "Song", Artist = "Singer", SourceId = "Tencent.QQMusic",
        Duration = 200, QQRecordingVersion = 4, QQAlbumTitle = "Studio", QQTrackNumber = 2
    };

    [TestMethod]
    public async Task Bug417_DismissalEndsThePromptBeforeAccountReadback()
    {
        var changes = new List<bool>();
        int checks = 0;
        await QQMusicClientFavorite.WaitForConfirmationAsync(() => ++checks == 1, changes.Add,
            CancellationToken.None, TimeSpan.FromSeconds(3));
        CollectionAssert.AreEqual(new[] { true, false }, changes);
        Assert.AreEqual(2, checks);
    }

    [TestMethod]
    public async Task Bug417_TimeoutAndTrackChangeStopObservationWithoutClaimingDismissal()
    {
        foreach (bool changedTrack in new[] { false, true })
        {
            using var track = new CancellationTokenSource();
            var changes = new List<bool>();
            var pending = QQMusicClientFavorite.WaitForConfirmationAsync(() => true, changes.Add,
                track.Token, changedTrack ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(40));
            if (changedTrack) track.Cancel();
            try
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.Fail("An unresolved dialog must not start account readback.");
            }
            catch (OperationCanceledException) { }
            Assert.AreEqual(changedTrack, track.IsCancellationRequested);
            CollectionAssert.AreEqual(new[] { true }, changes);
        }
    }

    [STATestMethod]
    public void Bug417_AfterDismissalAnUnchangedHeartCanMeanCancel()
    {
        var sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        using var service = new QQMusicFavoriteService(sessions, Dispatcher.CurrentDispatcher);
        var type = typeof(QQMusicFavoriteService);
        type.GetField("_qqClientTrack", Instance)!.SetValue(service, Song);
        var generation = (int)type.GetField("_generation", Instance)!.GetValue(service)!;
        foreach (bool prompted in new[] { true, false })
        {
            var reading = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, IsBusy: true, Liked: true)
                { PendingLiked = false };
            type.GetField("_state", Instance)!.SetValue(service, reading);
            type.GetMethod("FinishToggle", Instance)!.Invoke(service,
                [generation, "synthetic", "1", false, true, QQMusicFavoriteOutcome.Failed, prompted]);
            var result = service.CurrentState;
            Assert.IsTrue(result.CanToggle && result.Liked == true);
            Assert.IsNull(result.PendingLiked);
            Assert.IsFalse(result.AwaitingClientConfirmation);
            Assert.AreEqual(!prompted, result.WriteUnconfirmed);
        }
    }

    [STATestMethod]
    public async Task Bug190_DifferentEditionsRetireBothTheCachedHeartAndItsPendingConfirmation()
    {
        var original = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings { QQMusicFavorite = new(true, null) });
            foreach (var next in new[]
            {
                Song with { QQRecordingVersion = 5, QQAlbumTitle = "Live" },
                Song with { QQRecordingVersion = 5, QQTrackNumber = 6 },
                Song with { QQRecordingVersion = 5, QQAlbumTitle = "Live", Duration = 0 }
            })
            {
                // The synthetic service has no media session, account or client. An invalidated
                // resolution can only reach Unconfigured, never a live lookup or a write.
                var sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
                using var resolution = new CancellationTokenSource();
                using var service = new QQMusicFavoriteService(sessions, Dispatcher.CurrentDispatcher);
                void Set(string name, object value) =>
                    typeof(QQMusicFavoriteService).GetField(name, Instance)!.SetValue(service, value);

                Set("_state", new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, IsBusy: next.Duration == 0, Liked: true));
                Set("_qqClientTrack", Song);
                Set("_resolvedTrackKey", QQMusicFavoriteResolveKey.Build(Song));
                Set("_resolveCts", resolution);
                typeof(MediaSessionService).GetProperty(nameof(sessions.CurrentSnapshot))!.SetValue(sessions, next);
                await (Task)typeof(QQMusicFavoriteService).GetMethod("EvaluateAsync", Instance)!.Invoke(service, null)!;
                Assert.IsTrue(resolution.IsCancellationRequested, $"previous action survived {next.QQAlbumTitle} #{next.QQTrackNumber}");
                Assert.AreEqual(QQMusicFavoritePhase.Unconfigured, service.CurrentState.Phase);
            }
        }
        finally { SettingsManager.Replace(original); }
    }

    [TestMethod]
    public async Task Bug191_AnExactButConflictingLikedEditionCannotStopTheCatalogSearch()
    {
        var studio = new QQMusicTrackCandidate("studio", 1, "Song", ["Singer"], "Studio", 200000);
        var live = studio with { Id = 2, Mid = "live", Album = "Ｌｉｖｅ" };
        var request = new LyricsRequest("Song", "Singer", "Live", 200, null, SourceAppId: "Tencent.QQMusic");
        var result = await QQMusicCatalogSearcher.ExecuteWaterfallAsync(
            request, true, new HashSet<string> { "studio" }, new HashSet<long> { 1 },
            (_, _) => Task.FromResult<IReadOnlyList<QQMusicTrackCandidate>>([studio]),
            (_, _, _) => Task.FromResult<IReadOnlyList<QQMusicTrackCandidate>>([live]),
            null, CancellationToken.None);
        Assert.AreEqual("live", result.Selection.Best?.Mid);
    }

    [STATestMethod]
    public async Task Bug190_DoNotWriteAgainstThePreviousSongWhileChangeNotificationIsQueued()
    {
        var sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        using var service = new QQMusicFavoriteService(sessions, Dispatcher.CurrentDispatcher);
        var shown = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, Liked: true);
        void Set(string name, object value) =>
            typeof(QQMusicFavoriteService).GetField(name, Instance)!.SetValue(service, value);
        Set("_state", shown);
        Set("_qqClientTrack", Song);
        Set("_resolvedMid", "synthetic");
        Set("_resolvedId", "1");
        // Leave _resolveCts null as a tripwire. Reaching the sender would fail before starting any task.
        foreach (var current in new[] { Song with { QQAlbumTitle = "Live" }, Song with { QQTrackNumber = 3 },
            Song with { QQRecordingVersion = 6 }, Song with { SourceId = "different" }, MediaSnapshot.Disconnected })
        {
            typeof(MediaSessionService).GetProperty(nameof(sessions.CurrentSnapshot))!.SetValue(sessions, current);
            await service.ToggleLikeAsync(shown);
            Assert.AreSame(shown, service.CurrentState);
        }
    }

    [TestMethod]
    public void Bug190_AZeroDurationAloneDoesNotEndAConfirmation()
    {
        Assert.IsTrue(QQMusicFavoriteResolveKey.SameRecording(Song, Song with { Duration = 0, QQAlbumTitle = "Ｓｔｕｄｉｏ" }));
        Assert.IsTrue(QQMusicFavoriteResolveKey.SameRecording(Song with { Duration = 0 }, Song));
        Assert.IsFalse(QQMusicFavoriteResolveKey.SameRecording(Song, Song with { Duration = 0, QQTrackNumber = 6 }));
        Assert.IsFalse(QQMusicFavoriteResolveKey.SameRecording(Song, Song with { Duration = 0, QQRecordingVersion = 8 }));
        Assert.AreEqual(QQMusicFavoriteResolveKey.Build(Song), QQMusicFavoriteResolveKey.Build(Song with { Duration = 200.1 }));
        Assert.AreNotEqual(QQMusicFavoriteResolveKey.Build(Song), QQMusicFavoriteResolveKey.Build(Song with { QQTrackNumber = 6 }));
    }

    [TestMethod]
    public async Task Bug191_BothLikedEntryPathsAndCatalogHonorAlbumAndNumber()
    {
        var data = new { dirinfo = new { songnum = 4, mtime = 2 }, songlist = new object[] {
            new { mid = "studio", id = 1, title = "Song", singername = "Singer", interval = 200, album = new { name = "Studio" }, index_album = 2 },
            new { mid = "unknown", id = 2, title = "Song", singername = "Singer", interval = 200 },
            new { mid = "other", id = 3, title = "Song", singername = "Singer", interval = 200, albumname = "Live", index_album = 6 },
            new { mid = "correct", id = 4, title = "Song", singername = "Singer", interval = 200, album = new { title = "《Ｌｉｖｅ》" }, index_album = "2" }
        } };
        var (_, page) = await QQMusicFavoriteService.ReadLikedPlaylistAsync(
            (_, _) => Task.FromResult(JsonSerializer.SerializeToDocument(new { code = 0, req = new { code = 0, data } })),
            CancellationToken.None);
        var liked = page!.Tracks;
        var request = new LyricsRequest("Song", "Singer", "Live", 200, null, SourceAppId: "Tencent.QQMusic") { QQTrackNumber = 2 };
        var edition = QQMusicFavoriteEdition.For(request);
        var candidate = new Lyricify.Lyrics.Searchers.QQMusicSearchResult("Song", ["Singer"], "Live", null, 200000, "77", "catalog");
        foreach (var entries in new[] { liked, liked.AsEnumerable().Reverse().ToList(), liked[..3] })
        {
            var expected = entries.Count == 4 ? "correct" : null;
            Assert.AreEqual(expected, QQMusicFavoriteLikedAliasPolicy.FindDirectMatch(entries, "Song", "Singer", 200, null, edition)?.Mid);
            Assert.AreEqual(expected, QQMusicFavoriteLikedAliasPolicy.FindBestAlias(entries, "Song", "Singer", 200, null, edition)?.Mid);
            var (alias, ambiguous) = QQMusicFavoriteService.FindNativeAlias(request, candidate, entries);
            Assert.IsFalse(ambiguous);
            Assert.AreEqual(expected, alias?.Mid);
        }
        using var doc = JsonSerializer.SerializeToDocument(new
        {
            req = new { code = 0, data = new { body = new { item_song = new[] { new { grp = data.songlist } } } } }
        });
        var candidates = QQMusicCatalogSearcher.ParseMobileSearchCandidates(doc.RootElement);
        Assert.AreEqual(4, candidates.Count);
        Assert.AreEqual(2L, candidates.Last().TrackNumber);
        var match = await QQMusicCatalogSearcher.ExecuteWaterfallAsync(request, true, null, null,
            (_, _) => Task.FromResult(candidates), (_, _, _) => Task.FromResult(candidates), null, CancellationToken.None);
        Assert.AreEqual("correct", match.Selection.Best?.Mid);
    }

    [TestMethod]
    public void Bug191_RequireTrackNumberAcrossRetriesOnlyAfterAWitnessedConflict()
    {
        var other = Song with { QQTrackNumber = 6, Duration = 0 };
        Assert.IsFalse(QQMusicFavoriteEdition.NeedsNumber(Song, null, false));
        Assert.IsTrue(QQMusicFavoriteEdition.NeedsNumber(other, Song, false));
        Assert.IsTrue(QQMusicFavoriteEdition.NeedsNumber(other with { Duration = 200 }, other, true));
        Assert.IsFalse(QQMusicFavoriteEdition.NeedsNumber(other with { QQAlbumTitle = "Live" }, other, true));
        Assert.IsFalse(QQMusicFavoriteEdition.NeedsNumber(other with { Title = "Next" }, other, true));
        var request = new LyricsRequest("Song", "Singer", "Studio", 200, null) { QQTrackNumber = 6 };
        var release = RecordingAlbum.From("Studio");
        var strict = QQMusicFavoriteEdition.For(request, true);
        Assert.IsTrue(QQMusicFavoriteEdition.For(request).Accepts(release, 0));
        Assert.IsFalse(strict.Accepts(release, 0));
        Assert.IsFalse(strict.Accepts(release, 2));
        Assert.IsFalse(strict.Accepts(default, 6));
        Assert.IsTrue(strict.Accepts(release, 6));
    }

    [TestMethod]
    public async Task Bug1251_BudgetKeepsTheEarlierPool()
    {
        using var budget = new CancellationTokenSource();
        var candidate = new QQMusicTrackCandidate("track", 1, "Song", ["Another"], "Other", 200000);
        var request = new LyricsRequest("Song", "Singer", "Release", 200, null);
        int calls = 0;
        Task<IReadOnlyList<QQMusicTrackCandidate>> Search()
        {
            if (++calls == 1) return Task.FromResult<IReadOnlyList<QQMusicTrackCandidate>>([candidate]);
            budget.Cancel();
            return Task.FromCanceled<IReadOnlyList<QQMusicTrackCandidate>>(budget.Token);
        }
        var report = await QQMusicCatalogSearcher.ExecuteWaterfallAsync(request, false, null, null,
            (_, _) => Search(), (_, _, _) => Search(), null, budget.Token, callerToken: CancellationToken.None);
        Assert.IsTrue(budget.IsCancellationRequested);
        Assert.AreEqual(1, report.CandidateCount);
    }
}
