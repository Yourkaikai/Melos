using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.QQMusic;
using Lyricify.Lyrics.Searchers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicFavoriteStateTests
{
    private const BindingFlags ServiceMembers = BindingFlags.Instance | BindingFlags.NonPublic;

    [TestMethod]
    public void DisconnectInvalidatesResolutionAndSuppressesQueuedAndLateStates() =>
        WithDispatcher(VerifyDisconnect);

    [TestMethod]
    public void StaleClickDoesNotToggleTheNewTrack() => WithDispatcher(VerifyStaleClick);

    private static void WithDispatcher(Action<Dispatcher> verify)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            try
            {
                verify(dispatcher);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static void VerifyDisconnect(Dispatcher dispatcher)
    {
        // The media service's default snapshot is disconnected. Bypass its constructor
        // so the test never starts real media sources or reaches the signed service.
        var sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        using var service = new QQMusicFavoriteService(sessions, dispatcher);
        var phases = new List<QQMusicFavoritePhase>();
        service.StateChanged += (_, state) =>
        {
            Assert.IsTrue(dispatcher.CheckAccess());
            phases.Add(state.Phase);
        };

        var serviceType = typeof(QQMusicFavoriteService);
        var source = new CancellationTokenSource();
        var token = source.Token;
        serviceType.GetField("_resolveCts", ServiceMembers)!.SetValue(service, source);
        var key = serviceType.GetField("_resolvedTrackKey", ServiceMembers)!;
        key.SetValue(service, "qqmusic:走走");
        var generation = (int)serviceType.GetField("_generation", ServiceMembers)!.GetValue(service)!;
        var ready = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, Liked: true, MatchedTitle: "走走");
        Task.Run(() => serviceType.GetMethod("PublishUnlocked", ServiceMembers)!.Invoke(service, [ready]))
            .GetAwaiter().GetResult();

        // A disconnected snapshot reaches the normal evaluation path before the
        // queued Ready callback, and a late login failure completes after disconnect.
        serviceType.GetMethod("OnSnapshotChanged", ServiceMembers)!.Invoke(service, [null, MediaSnapshot.Disconnected]);
        serviceType.GetMethod("Publish", ServiceMembers)!
            .Invoke(service, [generation, QQMusicFavoritePhase.LoginExpired]);
        service.ResetAndRefresh();

        Assert.IsTrue(token.IsCancellationRequested);
        Assert.IsNull(key.GetValue(service), "same-track reconnect must be eligible to resolve again");
        Assert.AreEqual(QQMusicFavoritePhase.Disabled, service.CurrentState.Phase);

        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.Background);
        Dispatcher.PushFrame(frame);
        CollectionAssert.AreEqual(new[] { QQMusicFavoritePhase.Disabled }, phases);
    }

    private static void VerifyStaleClick(Dispatcher dispatcher)
    {
        var sessions = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        using var service = new QQMusicFavoriteService(sessions, dispatcher);
        var serviceType = typeof(QQMusicFavoriteService);
        var rendered = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, Liked: true, MatchedTitle: "Old song");
        var next = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, Liked: false, MatchedTitle: "New song");
        serviceType.GetField("_resolvedMid", ServiceMembers)!.SetValue(service, "new-song-test-fixture");
        serviceType.GetField("_resolvedId", ServiceMembers)!.SetValue(service, int.MaxValue.ToString());
        serviceType.GetMethod("PublishUnlocked", ServiceMembers)!.Invoke(service, [next]);

        service.ToggleLikeAsync(rendered).GetAwaiter().GetResult();

        Assert.AreSame(next, service.CurrentState, "a click on the previous song must not toggle the new song");
    }

    [TestMethod]
    public void NativeAliasKeepsAllCreditsVersionAndDurationAndRejectsMultipleMatches()
    {
        var request = new LyricsRequest("Song (Live)", "A、B", "", 200, null);
        var candidate = new QQMusicSearchResult("Song (Live)", ["A", "B"], "Album", null, 200000, "1", "catalog");
        var matching = new QQMusicFavoriteLikedTrack("favorite", 2, "Song (Live)", "A/B", 201);
        var otherTracks = new QQMusicFavoriteLikedTrack[]
        {
            new("studio", 3, "Song", "A/B", 200),
            new("solo", 4, "Song (Live)", "A", 200),
            new("different-duration", 5, "Song (Live)", "A/B", 215),
            new("unknown-duration", 6, "Song (Live)", "A/B", null),
            new("unknown-id", 0, "Song (Live)", "A/B", 200)
        };

        Assert.AreEqual((matching, false), QQMusicFavoriteService.FindNativeAlias(request, candidate, [.. otherTracks, matching]));
        var another = matching with { Mid = "another", Id = 7 };
        Assert.AreEqual((null, true), QQMusicFavoriteService.FindNativeAlias(request, candidate, [matching, another]));
    }
}
