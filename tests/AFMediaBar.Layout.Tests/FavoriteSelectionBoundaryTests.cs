using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.NetEaseMusic;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FavoriteSelectionBoundaryTests
{
    private static FieldInfo Field(string name) => typeof(QQMusicFavoriteService)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static MediaSessionService Session() =>
        (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));

    private static MediaSnapshot First => MediaSnapshot.Disconnected with
    {
        IsConnected = true, Title = "Song", Artist = "Singer",
        SourceId = NetEaseMediaProvider.MemoryPlayerSourceId, Duration = 202
    };

    [STATestMethod]
    public void Bug1375_SodaSkipsUnstableInitialReadsAndCancelsPendingReadsAtTheEnd()
    {
        var session = Session();
        using var service = new QQMusicFavoriteService(session, Dispatcher.CurrentDispatcher);
        var track = First with { SourceId = "SodaMusic.exe", IsPlaying = true };
        var evaluate = typeof(QQMusicFavoriteService).GetMethod("EvaluateClientFavoriteUnlocked",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Observe(MediaSnapshot snapshot)
        {
            typeof(MediaSessionService).GetProperty(nameof(session.CurrentSnapshot))!.SetValue(session, snapshot);
            Assert.IsTrue((bool)evaluate.Invoke(service, [snapshot])!);
        }
        var ended = track with { Position = track.Duration };
        Observe(ended);
        Observe(track with { IsPlaying = false });
        Observe(track with { IsPlaybackChanging = true });
        Assert.IsNull(Field("_clientRead").GetValue(service));
        Observe(track);
        var pending = ((CancellationTokenSource)Field("_clientRead").GetValue(service)!).Token;
        Assert.IsFalse(pending.IsCancellationRequested);
        Observe(ended);
        Assert.IsTrue(pending.IsCancellationRequested);
        Observe(track with { Title = "New" });
        Assert.IsNotNull(Field("_clientRead").GetValue(service));
    }

    [STATestMethod]
    public async Task Bug937_HoverDoesNotWakePausedSodaOrScanThePreviousSong()
    {
        var session = Session();
        using var service = new QQMusicFavoriteService(session, Dispatcher.CurrentDispatcher);
        var track = First with { SourceId = "SodaMusic.exe", IsPlaying = true };
        var shown = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, Liked: true);
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Field("_state").SetValue(service, shown);
        Field("_resolveCts").SetValue(service, new CancellationTokenSource());
        Field("_clientTrack").SetValue(service, track);
        Field("_resolvedTrackKey").SetValue(service, QQMusicFavoriteService.BuildClientFavoriteResolveKey(track, false, false));
        Field("_applyPlayerFavorite").SetValue(service, new ApplyPlayerFavorite((_, _, _) =>
        {
            read.TrySetResult();
            return Task.FromResult<bool?>(true);
        }));
        var snapshot = typeof(MediaSessionService).GetProperty(nameof(session.CurrentSnapshot))!;
        foreach (var other in new[] { track with { IsPlaying = false }, track with { Title = "New" },
            track with { IsPlaybackChanging = true }, track with { Position = track.Duration } })
        {
            snapshot.SetValue(session, other);
            service.RefreshClientFavorite();
            Assert.AreEqual(0L, Field("_clientOperation").GetValue(service));
        }
        snapshot.SetValue(session, track);
        service.RefreshClientFavorite();
        await read.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.AreEqual(1L, Field("_clientOperation").GetValue(service));
    }

    [STATestMethod]
    [DataRow(false, "title")]
    [DataRow(false, "artist")]
    [DataRow(false, "disconnect")]
    [DataRow(true, "other-player")]
    [DataRow(true, "title")]
    [DataRow(true, "disconnect")]
    public async Task Bug198_AQueuedPlayerChangeMustBlockOldFavoriteButtons(bool cloud, string change)
    {
        var original = SettingsManager.Current;
        try
        {
            // A disconnected fake, no saved login and a stubbed local command. No external effects.
            SettingsManager.Replace(new AppSettings());
            var session = Session();
            using var service = new QQMusicFavoriteService(session, Dispatcher.CurrentDispatcher);
            var shown = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, Liked: true);
            Field("_state").SetValue(service, shown);
            Field("_resolveCts").SetValue(service, new CancellationTokenSource());
            if (cloud)
            {
                Field("_resolvedNetEaseSongId").SetValue(service, 42L);
                Field("_resolvedTrackKey").SetValue(service,
                    QQMusicFavoriteResolveKey.Build("NetEaseCloud", First.Title, First.Artist, First.Duration));
            }
            else
            {
                Field("_clientTrack").SetValue(service, First);
                Field("_applyPlayerFavorite").SetValue(service,
                    new ApplyPlayerFavorite((_, _, _) => Task.FromResult<bool?>(false)));
                Field("_resolvedTrackKey").SetValue(service,
                    QQMusicFavoriteService.BuildClientFavoriteResolveKey(First, false, true));
            }

            var updated = change switch
            {
                "title" => First with { Title = "Next" },
                "artist" => First with { Artist = "Other" },
                "other-player" => First with { SourceId = "Spotify" },
                _ => MediaSnapshot.Disconnected
            };
            typeof(MediaSessionService).GetProperty(nameof(session.CurrentSnapshot))!.SetValue(session, updated);
            await service.ToggleLikeAsync(shown);
            Assert.AreSame(shown, service.CurrentState);
            Assert.AreEqual(0L, Field("_clientOperation").GetValue(service));
        }
        finally { SettingsManager.Replace(original); }
    }

    private sealed class Reply(Action duringRequest) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var json = ++Calls == 3 ? """{"code":200,"playlist":[{"userId":123,"specialType":5,"id":347}]}"""
                : Calls == 1
                ? """{"code":200,"account":{"id":123},"profile":{"nickname":"Synthetic"}}"""
                : """{"code":200,"ids":[101,202]}""";
            if (Calls == 2) duringRequest();
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
    }

    [STATestMethod]
    [DataRow("signout")]
    [DataRow("switch")]
    [DataRow("same")]
    public async Task Bug199_PreviousAccountVerificationCannotReplaceTheAccountOrRefillItsCache(string action)
    {
        var original = SettingsManager.Current;
        try
        {
            var first = NetEaseCookieVault.Save(NetEaseCookiePolicy.BuildCookieString("mock-source"));
            var next = action == "switch" ? NetEaseCookieVault.Save(NetEaseCookiePolicy.BuildCookieString("mock-next", uid: "456")) : null;
            Assert.IsNotNull(first);
            if (action == "switch") Assert.IsNotNull(next);
            SettingsManager.Replace(new AppSettings { NetEaseFavorite = new(true, first) });
            using var handler = new Reply(() =>
            {
                if (action != "same")
                    SettingsManager.SetNetEaseFavoriteSettings(new(true, next));
            });
            using var service = new QQMusicFavoriteService(Session(), Dispatcher.CurrentDispatcher, handler);
            var status = await service.VerifyNetEaseCredentialsAsync();
            Assert.AreEqual(action == "same" ? 3 : 2, handler.Calls);
            var cache = (HashSet<long>)Field("_netEaseLikedIds").GetValue(service)!;
            if (action == "same")
            {
                Assert.AreEqual(QQMusicFavoriteOutcome.Success, status.Outcome);
                Assert.AreEqual("123", NetEaseCookieVault.Load(SettingsManager.Current.NetEaseFavorite.CookieCipher)?.Uid);
                Assert.AreEqual("347", NetEaseCookieVault.Load(SettingsManager.Current.NetEaseFavorite.CookieCipher)?.StarPlaylistId);
                Assert.IsTrue(cache.SetEquals([101, 202]));
            }
            else
            {
                Assert.IsTrue(SettingsManager.Current.NetEaseFavorite.CookieCipher == next, "A retired login was restored");
                Assert.AreEqual(0, cache.Count);
                Assert.AreEqual("", status.DisplayIdentity);
                Assert.AreNotEqual(QQMusicFavoriteOutcome.Success, status.Outcome);
            }
        }
        finally { SettingsManager.Replace(original); }
    }

    private sealed class CloudWriter(Action duringWrite) : HttpMessageHandler
    {
        internal int Writes, Reads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("musics.fcg", StringComparison.Ordinal))
            {
                ++Writes;
                duringWrite();
            }
            else ++Reads;
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(
                """{"code":0,"req":{"code":0,"data":{"m_fan":{"MID":true}}}}""") });
        }
    }

    [STATestMethod]
    public async Task Bug1042_TrackChangedDuringWriteStillVerifiesAndUpdatesOriginalSong()
    {
        QQMusicFavoriteService? service = null;
        using var handler = new CloudWriter(() =>
        {
            lock (Field("_gate").GetValue(service)!)
                typeof(QQMusicFavoriteService).GetMethod("InvalidateResolutionUnlocked",
                    BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(service, null);
        });
        using var owner = service = new QQMusicFavoriteService(Session(), Dispatcher.CurrentDispatcher, handler);
        Field("_sessionCredentials").SetValue(service, QQMusicCookiePolicy.Parse("uin=123; qm_keyst=test"));
        Field("_lastMusickeyRefreshUtc").SetValue(service, DateTime.UtcNow);
        Field("_state").SetValue(service, new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, Liked: false));
        Field("_resolvedMid").SetValue(service, "MID");
        Field("_resolvedId").SetValue(service, "42");
        Field("_resolveCts").SetValue(service, new CancellationTokenSource());
        await service.ToggleLikeAsync();
        Assert.IsTrue(SpinWait.SpinUntil(() =>
        {
            lock (Field("_gate").GetValue(service)!)
                return ((HashSet<long>)Field("_likedIds").GetValue(service)!).Contains(42);
        }, TimeSpan.FromSeconds(3)));
        Assert.AreEqual(1, handler.Writes);
        Assert.AreEqual(1, handler.Reads);
    }

    [STATestMethod]
    public void Bug978_WritesSurviveTrackChangesButNotAccountChangeOrServiceExit()
    {
        using var service = new QQMusicFavoriteService(Session(), Dispatcher.CurrentDispatcher);
        var type = typeof(QQMusicFavoriteService);
        const BindingFlags members = BindingFlags.NonPublic | BindingFlags.Instance;
        CancellationToken Cloud() => (CancellationToken)type.GetMethod("CloudWriteTokenUnlocked", members)!.Invoke(service, null)!;
        var read = new CancellationTokenSource();
        var readToken = read.Token;
        Field("_resolveCts").SetValue(service, read);
        var write = Cloud();
        type.GetMethod("InvalidateResolutionUnlocked", members)!.Invoke(service, null);
        Assert.IsTrue(readToken.IsCancellationRequested);
        Assert.IsFalse(write.IsCancellationRequested);
        Assert.AreEqual(write, Cloud());
        type.GetMethod("RetireCloudWritesUnlocked", members)!.Invoke(service, null);
        Assert.IsTrue(write.IsCancellationRequested);
        var renewed = Cloud();
        Assert.IsFalse(renewed.IsCancellationRequested);
        service.Dispose();
        Assert.IsTrue(renewed.IsCancellationRequested);
        Assert.IsTrue(Cloud().IsCancellationRequested);
    }
}
