using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NetEaseMediaProviderTests
{
    [TestMethod]
    public void Bug530_OnlyUncreditedNetEaseLoadingIsPending()
    {
        const string source = @"{6D809377-6AF0-444B-8957-A3773F02200E}\NetEase\CloudMusic\cloudmusic.exe";
        foreach (string? name in new[] { "Loading", " loading... ", "加载中…", "載入中。", "", null })
        {
            Assert.IsTrue(NetEaseMediaProvider.NeedsTrackRecovery(source, name, null, "", 0));
            Assert.IsTrue(NetEaseMediaProvider.NeedsTrackRecovery(source, name, "网易云音乐", "CloudMusic", 0));
            Assert.IsFalse(NetEaseMediaProvider.NeedsTrackRecovery("QQMusic.exe", name, "", "", 0));
        }
        Assert.IsFalse(NetEaseMediaProvider.NeedsTrackRecovery(source, "Loading", "Artist", "", 0));
        Assert.IsFalse(NetEaseMediaProvider.NeedsTrackRecovery(source, "Loading", "", "Loading", 0));
        Assert.IsFalse(NetEaseMediaProvider.NeedsTrackRecovery(source, "Loading", "", "", 218));
        Assert.IsFalse(NetEaseMediaProvider.NeedsTrackRecovery(source, "Loading My Heart", "", "", 0));
        Assert.IsFalse(NetEaseMediaProvider.NeedsTrackRecovery(source, "下雪哈尔滨（2026魔力歌先生现场）", "亚森", "", 0));
    }

    [TestMethod]
    public void Bug530_MenuReadAndNullResponseCannotStrandTheSelectedPlayer()
    {
        var state = new SessionMetadataRead<string>();
        var now = DateTimeOffset.UnixEpoch;
        Assert.IsTrue(state.TryBeginRead(false, now, out int menu));
        Assert.IsTrue(state.TryComplete(menu, "Loading", now));
        state.NoteNetEaseRead(true, null, selectedRead: false);
        Assert.IsTrue(state.PendingNetEaseTrack);
        Assert.IsTrue(state.NetEaseRetryDue(now));
        Assert.IsTrue(state.TryBeginRead(state.NetEaseRetryDue(now), now, out int first));
        Assert.IsFalse(state.TryBeginRead(true, now, out _));
        Assert.IsTrue(state.TryComplete(first, null, now));
        state.NoteNetEaseRead(true, null);
        Assert.IsFalse(state.NetEaseRetryDue(now));
        Assert.AreEqual(TimeSpan.FromMilliseconds(750), state.NetEaseRetryDelay);
        now += state.NetEaseRetryDelay!.Value;
        Assert.IsTrue(state.TryBeginRead(state.NetEaseRetryDue(now), now, out int second));
        Assert.IsTrue(state.PendingNetEaseTrack);
        state.Invalidate();
        Assert.IsFalse(state.TryComplete(second, "Loading", now));
        Assert.IsTrue(state.TryBeginRead(false, now, out int final));
        Assert.IsTrue(state.TryComplete(final, "下雪哈尔滨", now));
        state.NoteNetEaseRead(false, null);
        Assert.IsFalse(state.PendingNetEaseTrack);
        Assert.IsFalse(state.NetEaseRetryDue(now.AddMinutes(2)));
        Assert.IsFalse(state.SeedFromExternalRead("Loading", now, first));
        Assert.AreEqual("下雪哈尔滨", state.Value);
    }

    [TestMethod]
    public void Bug530_LateTrackSignalRecoversAfterTheThreeAutomaticRetries()
    {
        var state = new SessionMetadataRead<string>();
        var now = DateTimeOffset.UnixEpoch;
        for (int i = 0; i < 4; ++i)
        {
            Assert.IsTrue(state.TryBeginRead(i > 0, now, out var read));
            Assert.IsTrue(state.TryComplete(read, "Loading", now));
            state.NoteNetEaseRead(true, null);
            now += state.NetEaseRetryDelay ?? TimeSpan.Zero;
        }
        Assert.IsNull(state.NetEaseRetryDelay);
        Assert.IsTrue(state.PendingNetEaseTrack);
        Assert.IsFalse(state.TryBeginRead(false, now, out _));
        Assert.IsTrue(state.TryQueueSignal(1));
        Assert.IsFalse(state.TryQueueSignal(1));
        state.DequeueSignal(1);
        state.Invalidate();
        Assert.IsTrue(state.TryBeginRead(false, now, out int fresh));
        Assert.IsTrue(state.TryComplete(fresh, "下雪哈尔滨", now));
        state.NoteNetEaseRead(false, null);
        Assert.IsFalse(state.PendingNetEaseTrack);
        Assert.AreEqual("下雪哈尔滨", state.Value);
    }

    private sealed record PlayerStream(string App, string Title, string Artist, int Seconds)
    {
        public bool Playing { get; set; } = true;
        public int Reads { get; set; }
    }

    [TestMethod]
    public async Task Bug530_SiblingRecoveryPairsTitleAndClockAndRejectsAmbiguousStreams()
    {
        const string id = "cloudmusic.exe";
        var shell = new PlayerStream(id, "Loading", "网易云音乐", 0);
        var inactive = new PlayerStream(id, "上首歌", "歌手", 160) { Playing = false };
        var unrelated = new PlayerStream("QQMusic.exe", "另一首", "歌手", 215);
        var pending = new PlayerStream(id, "Loading…", "", 0);
        var valid = new PlayerStream("CloudMusic.exe", "下雪哈尔滨", "亚森", 231);
        var second = new PlayerStream(id, "下一首", "歌手", 188);
        var closing = new PlayerStream(id, "正在退出", "歌手", 165);
        var pausing = new PlayerStream(id, "正在暂停", "歌手", 178);

        Task<(PlayerStream Session, string Properties)?> Read(params PlayerStream[] streams) =>
            MediaSessionCatalog.ReadSinglePlayingTrackAsync(streams, shell, id, s => s.App, s => s.Playing,
                async s =>
                {
                    ++s.Reads;
                    await Task.Yield();
                    if (s == closing) throw new ObjectDisposedException("closed");
                    if (s == pausing) s.Playing = false;
                    return NetEaseMediaProvider.NeedsTrackRecovery(s.App, s.Title, s.Artist, null, s.Seconds) ? null : s.Title;
                });

        var resolved = await Read(shell, unrelated, pending, inactive, pausing, closing, valid);
        Assert.IsNotNull(resolved);
        Assert.AreSame(valid, resolved.Value.Session);
        Assert.AreEqual("下雪哈尔滨", resolved.Value.Properties);
        Assert.AreEqual(231, resolved.Value.Session.Seconds);
        Assert.AreEqual(0, unrelated.Reads + inactive.Reads + shell.Reads);
        Assert.IsNull(await Read(shell, valid, second));
        valid.Playing = false;
        Assert.AreSame(second, (await Read(shell, valid, second))!.Value.Session);
        Assert.IsNull(await Read(shell, valid, pending));
    }

    [TestMethod]
    public void Bug524_LoadingShellDoesNotBlockActiveCaptionOrBecomeACreditedSong()
    {
        var shell = MediaSnapshot.Disconnected with
            { IsConnected = true, SourceId = "cloudmusic.exe", Title = "Loading", Artist = "网易云音乐" };
        const string name = "下雪哈尔滨（2026魔力歌先生现场）";
        var fallback = NetEaseMediaProvider.CreateCaptionFallback(shell, name + " - 亚森", true, true);
        Assert.IsNotNull(fallback);
        Assert.AreEqual(name, fallback.Value.Title);
        Assert.AreEqual(0d, Convert.ToDouble(fallback.Value.Duration));
        Assert.AreEqual((name,"亚森"), NetEaseMediaProvider.ResolveExpectedTrackMetadata(shell, true, name, "亚森", null));
        Assert.IsNull(NetEaseMediaProvider.CreateCaptionFallback(shell, name + " - 亚森", false, true));
        Assert.IsTrue(NetEaseMediaProvider.IsLoadingShell(shell.SourceId, " Loading… ", "", "", 0));
        Assert.IsFalse(NetEaseMediaProvider.IsLoadingShell(shell.SourceId, "Loading", "Artist", "", 0));
        Assert.IsFalse(NetEaseMediaProvider.IsLoadingShell(shell.SourceId, "Loading", "", "", 210));
        Assert.IsFalse(NetEaseMediaProvider.IsLoadingShell(shell.SourceId, "Loading", "", "Album", 0));
        Assert.IsFalse(NetEaseMediaProvider.IsLoadingShell("other.exe", "Loading", "", "", 0));
    }

    [TestMethod]
    public void Bug524_OldReadCanNotOverwriteNewSongAndLoadingDoesNotSpin()
    {
        var state = new SessionMetadataRead<string>();
        var now = DateTimeOffset.UtcNow;
        for (int i=0; i<4; i++)
        {
            Assert.IsTrue(state.TryBeginRead(true,now,out var revision));
            Assert.IsTrue(state.TryComplete(revision, "Loading",now));
            state.NoteNetEaseRead(true,null);
            Assert.IsFalse(state.NetEaseRetryDue(now.AddMilliseconds(100)));
            Assert.AreEqual(i<3,state.NetEaseRetryDelay.HasValue);
            now = now.AddSeconds(20);
            Assert.IsTrue(state.NetEaseRetryDue(now));
        }
        Assert.IsTrue(state.TryBeginRead(true,now,out var old));
        state.Invalidate();
        Assert.IsFalse(state.TryComplete(old, "stale track", now));
        Assert.IsTrue(state.TryBeginRead(false,now,out var current));
        Assert.IsTrue(state.TryComplete(current, "new song",now));
        state.NoteNetEaseRead(false,null);
        Assert.IsFalse(state.NetEaseRetryDue(now.AddDays(1)));
        Assert.AreEqual("new song",state.Value);
    }

    [TestMethod]
    public void APlayingCaptionCanRecoverFromMissingMemoryTrackWithoutInventingProgress()
    {
        var unavailableSystem = MediaSnapshot.Disconnected;
        const string caption = "A real track - A real artist";
        var fallback = NetEaseMediaProvider.CreateCaptionFallback(
            unavailableSystem, caption, isActivelyPlaying: true, requireActiveAudio: true);
        Assert.IsNotNull(fallback);
        Assert.AreEqual("A real track", fallback.Value.Title);
        Assert.AreEqual("A real artist", fallback.Value.Artists);
        Assert.IsFalse(fallback.Value.Pause);
        Assert.AreEqual(0d, Convert.ToDouble(fallback.Value.Duration));
        Assert.AreEqual(0d, Convert.ToDouble(fallback.Value.Schedule));

        Assert.IsNull(NetEaseMediaProvider.CreateCaptionFallback(
            unavailableSystem, caption, isActivelyPlaying: false, requireActiveAudio: true));
        Assert.IsNull(NetEaseMediaProvider.CreateCaptionFallback(
            unavailableSystem, "网易云音乐", isActivelyPlaying: true, requireActiveAudio: true));

        var shell = unavailableSystem with { IsConnected = true, SourceId = "cloudmusic.exe" };
        Assert.IsNotNull(NetEaseMediaProvider.CreateCaptionFallback(
            shell, caption, isActivelyPlaying: true, requireActiveAudio: true));
        Assert.AreEqual(("A real track", "A real artist"),
            NetEaseMediaProvider.ResolveExpectedTrackMetadata(shell, true, "A real track", "A real artist", null));

        var titled = shell with { Title = "Trusted system track" };
        Assert.IsNull(NetEaseMediaProvider.CreateCaptionFallback(
            titled, caption, isActivelyPlaying: true, requireActiveAudio: true));
    }

    [TestMethod]
    public void AnUnrelatedLocalSampleCannotSupplyPlayingStateOrClockToTheNativeRecording()
    {
        var system = MediaSnapshot.Disconnected with { Title = "Song", Artist = "One / Two" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Artist = "One,Two" }));
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Title = "Song Two" }));
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Artist = "Another singer" }));
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Artist = "One / Three" }));
    }

    [TestMethod]
    public void MatchesSystemRecordingHandlesNetEase3144PrimaryArtistAndBracketedDecorations()
    {
        // NetEase 3.1.44 SMTC (`app.chunk` `fe`) only sends `artists[0].name`, while playingList joins all artists.
        var multiArtistSystem = MediaSnapshot.Disconnected with { Title = "一半一半", Artist = "Top Barry" };
        var multiArtistMemory = multiArtistSystem with { Artist = "Top Barry,INDEcompany" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(multiArtistSystem, multiArtistMemory));

        // Single artist whose name itself contains a comma must still match the multi-artist memory sample.
        var commaArtistSystem = MediaSnapshot.Disconnected with { Title = "See You Again", Artist = "Tyler, The Creator" };
        var commaArtistMemory = commaArtistSystem with { Artist = "Tyler, The Creator,Kali Uchis" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(commaArtistSystem, commaArtistMemory));

        // Explicit bracketed alias/translation/live decorations and fullwidth brackets match cleanly.
        var aliasSystem = MediaSnapshot.Disconnected with { Title = "明知故犯 (You know that I feel bad)", Artist = "Max李玄" };
        var aliasMemory = aliasSystem with { Title = "明知故犯" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(aliasSystem, aliasMemory));
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(
            MediaSnapshot.Disconnected with { Title = "淡想（Memories）", Artist = "周童" },
            MediaSnapshot.Disconnected with { Title = "淡想 (Memories)", Artist = "周童" }));
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(
            MediaSnapshot.Disconnected with { Title = "Look at the Sky", Artist = "Porter Robinson" },
            MediaSnapshot.Disconnected with { Title = "Look at the Sky [Live]", Artist = "Porter Robinson" }));
    }

    [STATestMethod]
    public void NonUniqueNetEaseSmtcMergesTitledMatchingTracksAndRejectsEmptyTitleSessions()
    {
        using var provider = new NetEaseMediaProvider(new LyricsService(), Dispatcher.CurrentDispatcher);
        var memory = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            IsPlaying = true,
            Title = "一半一半",
            Artist = "Top Barry,INDEcompany",
            SourceId = NetEaseMediaProvider.MemoryPlayerSourceId,
            Duration = 235,
            Position = 42
        };

        var titledSmtc = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            Title = "一半一半",
            Artist = "Top Barry",
            SourceId = "cloudmusic.exe"
        };
        Assert.AreSame(memory, MediaSessionService.ResolveMatchedProviderSnapshot(titledSmtc, provider, hasUniqueSystemSession: false, memory));

        // When multiple cloudmusic.exe SMTC sessions exist, an empty-title session must never steal the memory snapshot.
        var emptySmtc = titledSmtc with { Title = string.Empty, Artist = string.Empty };
        Assert.IsNull(MediaSessionService.ResolveMatchedProviderSnapshot(emptySmtc, provider, hasUniqueSystemSession: false, memory));

        // When there is a unique cloudmusic.exe SMTC session, pre-metadata empty title still keeps smooth merge grace.
        Assert.AreSame(memory, MediaSessionService.ResolveMatchedProviderSnapshot(emptySmtc, provider, hasUniqueSystemSession: true, memory));
    }

    [TestMethod]
    public void SeekReadbackConfirmationAcceptsVerifiedJumpsAndRejectsDroppedClicks()
    {
        Assert.IsTrue(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 10, targetPosition: 120, duration: 240, observedPosition: 120.2,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(105)));
        Assert.IsFalse(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 10, targetPosition: 120, duration: 240, observedPosition: 10.2,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(105)));
        Assert.IsTrue(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 50, targetPosition: 20, duration: 240, observedPosition: 20.3,
            isPaused: true, elapsed: TimeSpan.FromMilliseconds(140)));
        Assert.IsTrue(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 10, targetPosition: 10.6, duration: 240, observedPosition: 10.7,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(100)));
        Assert.IsTrue(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 100, targetPosition: 1800, duration: 3600, observedPosition: 1811,
            isPaused: true, elapsed: TimeSpan.FromMilliseconds(100), barWidth: 300));
        // Dropped ±5s keyboard seek on a 15-min mix must NOT be falsely confirmed by scaled tolerance.
        Assert.IsFalse(NetEaseProgress.IsSeekReadbackConfirmed(
            initialPosition: 100, targetPosition: 105, duration: 900, observedPosition: 100.1,
            isPaused: true, elapsed: TimeSpan.FromMilliseconds(80), barWidth: 400));
    }

    [TestMethod]
    public void CachedBarMissRetryDetectsViewGeometryChangeOrUnmovedClock()
    {
        Assert.IsTrue(NetEaseProgress.ShouldRetryAfterCachedMiss(
            initialPosition: 20, targetPosition: 120, duration: 240, observedPosition: 20.1,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(120), barMoved: true));
        Assert.IsTrue(NetEaseProgress.ShouldRetryAfterCachedMiss(
            initialPosition: 20, targetPosition: 120, duration: 240, observedPosition: 20.15,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(120), barMoved: false));
        Assert.IsFalse(NetEaseProgress.ShouldRetryAfterCachedMiss(
            initialPosition: 20, targetPosition: 120, duration: 240, observedPosition: 118.0,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(120), barMoved: false));
        Assert.IsFalse(NetEaseProgress.ShouldRetryAfterCachedMiss(
            initialPosition: 20, targetPosition: 20.5, duration: 240, observedPosition: 20.1,
            isPaused: false, elapsed: TimeSpan.FromMilliseconds(120), barMoved: false));
    }

    [TestMethod]
    public void Bug655_SameIdNewSongCannotBorrowTheOldArtworkLibraryIdOrLyrics()
    {
        var first = new PlayerInfo
        {
            Identity = "101", Title = "First", Artists = "Artist A", Album = "A",
            Cover = "old-cover", Url = "", Duration = 200, Schedule = 137, Pause = false
        };
        var next = first with { Title = "Second", Artists = "Artist B", Album = "B", Duration = 225, Schedule = 1 };
        var waiting = NetEaseMediaProvider.ResolveRecording(first, next);
        StringAssert.StartsWith(waiting.Identity, "caption:");
        Assert.AreEqual("", waiting.Cover);
        var restored = next with { HasCatalogMetadata = true, Cover = "confirmed-cover" };
        Assert.AreEqual(restored, NetEaseMediaProvider.ResolveRecording(first, restored));
        var edition = first with { Album = "Live", Url = "old-url" };
        var provisional = NetEaseMediaProvider.ResolveRecording(first, edition);
        StringAssert.StartsWith(provisional.Identity, "caption:");
        Assert.AreEqual(string.Empty, provisional.Url);
        var unlabelled = first with { Album = "" };
        Assert.AreEqual(unlabelled, NetEaseMediaProvider.ResolveRecording(first, unlabelled));
        Assert.AreNotEqual(NetEaseMediaProvider.TrackCacheKey(first), NetEaseMediaProvider.TrackCacheKey(next));
        Assert.AreEqual(waiting, NetEaseMediaProvider.ResolveRecording(first, next));
        Assert.AreEqual("new-cover", NetEaseMediaProvider.ResolveRecording(first, next with { Cover = "new-cover" }).Cover);
        var corrected = next with { Identity = "202", Cover = "current" };
        Assert.AreEqual(corrected, NetEaseMediaProvider.ResolveRecording(first, corrected));
        var paused = first with { Schedule = 12, Pause = true };
        Assert.AreEqual(paused, NetEaseMediaProvider.ResolveRecording(first, paused));
        Assert.AreEqual(NetEaseMediaProvider.TrackCacheKey(first), NetEaseMediaProvider.TrackCacheKey(paused));
        Assert.AreNotEqual(NetEaseMediaProvider.TrackCacheKey(first), NetEaseMediaProvider.TrackCacheKey(first with { Album = "Live" }));
    }

    [TestMethod]
    public void Bug655_NetEaseChecksTheSettledThumbnailOnlyOnTrackBoundaries()
    {
        var first = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "cloudmusic.exe", Title = "First", Artist = "Artist", LyricsAlbum = "A"
        };
        var next = first with { Title = "Second", LyricsAlbum = "B" };
        Assert.IsTrue(MediaSessionService.NeedsNetEaseArtworkCheck(first, next));
        Assert.IsFalse(MediaSessionService.NeedsNetEaseArtworkCheck(next, next with { Position = 11, IsPlaying = true }));
        Assert.IsFalse(MediaSessionService.NeedsNetEaseArtworkCheck(next, first with { SourceId = "QQMusic.exe" }));
        Assert.IsFalse(MediaSessionService.MatchesNetEaseArtworkReadback(next, "First", "Artist", "A"));
        Assert.IsFalse(MediaSessionService.MatchesNetEaseArtworkReadback(next, "Second", "Artist", "A"));
        Assert.IsFalse(MediaSessionService.MatchesNetEaseArtworkReadback(next, "Second", "Wrong", "B"));
        Assert.IsTrue(MediaSessionService.MatchesNetEaseArtworkReadback(next, "Second", "Artist", "B"));
    }

    [STATestMethod]
    public void Bug1412_MissingTrackRetiresTransportButKeepsBoundedReadCadenceAndKeyedLyrics()
    {
        int requests = 0;
        var lines = new LyricsResult("Netease", LyricsTextParser.Parse("[00:01.00]first"));
        var service = new LyricsService(new Source("Netease", id =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(id == "1" ? lines : null);
        }));
        using var provider = new NetEaseMediaProvider(service, Dispatcher.CurrentDispatcher);
        // A disconnected publication trims non-displayed providers before the UI
        // gets the event. Exercise that actual path without starting a system catalog.
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var owner = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        typeof(MediaSessionService).GetField("_sourceProviders", fields)!.SetValue(owner, new IMediaSourceProvider[] { provider });
        var finalize = typeof(MediaSessionService).GetMethod("FinalizePublishDisplay", fields)!;
        var resultType = finalize.GetParameters()[0].ParameterType;
        var observed = new List<MediaSnapshot>();
        owner.SnapshotChanged += (_, snapshot) => observed.Add(snapshot);
        provider.SnapshotChanged += (_, snapshot) => finalize.Invoke(owner,
            [Activator.CreateInstance(resultType, true, snapshot ?? MediaSnapshot.Disconnected, null, null)]);
        var artwork = (ProviderArtworkCache)typeof(NetEaseMediaProvider).GetField("_artworkCache", fields)!.GetValue(provider)!;
        var cover = new DrawingImage();
        cover.Freeze();
        var track = new PlayerInfo
        {
            Identity = "1", Title = "First", Artists = "Artist", Album = "", Cover = "", Url = "",
            Duration = 200, Schedule = 10, Pause = false
        };
        void Sample(PlayerInfo info) => provider.PublishPlayerInfo(info, DateTimeOffset.UtcNow, CancellationToken.None);
        var key = NetEaseMediaProvider.TrackCacheKey(track);
        artwork.Record(key, cover);
        Sample(track);
        PumpUntil(() => observed.LastOrDefault()?.Lyrics == lines);
        artwork.Record("unrelated", null);
        var firstDelay = provider.PublishMissingTrack(sameReader: true, awaitingMetadata: false);
        Assert.IsTrue(firstDelay is >= 233 and < 750);
        PumpUntil(() => !observed[^1].IsConnected);
        Assert.AreEqual(1, provider.CachedArtworkCount, "Publication should trim to the one pending recording.");
        Assert.AreEqual(firstDelay, provider.PublishMissingTrack(true, false));
        Assert.AreEqual(1, provider.CachedArtworkCount);
        Assert.IsTrue(NetEaseMediaProvider.TrackReadWindow.TotalMilliseconds > 2 * firstDelay);
        Sample(track with { Schedule = 11 });
        PumpUntil(() => observed[^1].Position == 11);
        Assert.AreSame(cover, observed[^1].Artwork);
        Assert.AreSame(lines, observed[^1].Lyrics);
        Assert.AreEqual(1, requests);

        Assert.AreEqual(firstDelay, provider.PublishMissingTrack(true, false));
        PumpUntil(() => !observed[^1].IsConnected);
        var other = track with { Identity = "2" };
        var otherKey = NetEaseMediaProvider.TrackCacheKey(other);
        Assert.IsTrue(artwork.TryBeginLoad(otherKey)); // Keep the fixture offline.
        try
        {
            Sample(other);
            PumpUntil(() => observed[^1].NetEaseRecordingId == "2");
            Assert.IsNull(observed[^1].Artwork);
            Assert.IsNull(observed[^1].Lyrics);
            Assert.IsNull(artwork.Get(key));
        }
        finally { artwork.EndLoad(otherKey); }

        artwork.Record(key, cover);
        Sample(track);
        Assert.AreEqual(firstDelay, provider.PublishMissingTrack(true, false));
        Assert.AreEqual(firstDelay, provider.PublishMissingTrack(true, false));
        Assert.AreEqual(2000, provider.PublishMissingTrack(true, false));
        Assert.AreEqual(0, provider.CachedArtworkCount);
        Assert.AreEqual(firstDelay, provider.PublishMissingTrack(true, true));
        artwork.Record(key, cover);
        Sample(track with { Pause = true });
        Assert.AreEqual(2000, provider.PublishMissingTrack(true, false));
        Assert.AreEqual(0, provider.CachedArtworkCount);
        artwork.Record(key, cover);
        Sample(track);
        Assert.AreEqual(2000, provider.PublishMissingTrack(false, false));
        Assert.AreEqual(0, provider.CachedArtworkCount);
        artwork.Record(key, cover);
        Sample(track);
        Assert.AreEqual(firstDelay, provider.PublishMissingTrack(true, false));
        Assert.AreEqual(2000, provider.PublishMissingTrack(false, false));
        Assert.AreEqual(0, provider.CachedArtworkCount);
        artwork.Record(key, cover);
        Sample(track);
        Assert.AreEqual(firstDelay, provider.PublishMissingTrack(true, false));
        provider.Prune(MemoryPruneLevel.DisplayOff);
        Assert.AreEqual(0, provider.CachedArtworkCount);
    }

    [STATestMethod]
    public void SongChangeAndPauseKeepEachLyricUpdateOnItsOwnPlaybackSample()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var lines = new LyricsResult("Netease", LyricsTextParser.Parse("[00:01.00]你好\n[00:03.00]再见"));
        var words = new LyricsResult("QQMusic", LyricsTextParser.Parse(
            "[1000,800]你(1000,400)好(1400,400)\n[3000,800]再(3000,400)见(3400,400)"));
        var oldUpgrade = new TaskCompletionSource<LyricsResult?>();
        var newUpgrade = new TaskCompletionSource<LyricsResult?>();
        var service = new LyricsService(
            new Source("Netease", _ => Task.FromResult<LyricsResult?>(lines)),
            new Source("QQMusic", id => id == "1" ? oldUpgrade.Task : newUpgrade.Task));
        using var provider = new NetEaseMediaProvider(service, dispatcher);
        var observed = new List<MediaSnapshot>();
        provider.SnapshotChanged += (_, snapshot) => observed.Add(snapshot!);
        var start = DateTimeOffset.UnixEpoch.AddHours(1);
        var first = new PlayerInfo
        {
            Identity = "1", Title = "First", Artists = "Artist", Album = "", Cover = "", Url = "",
            Duration = 200, Schedule = 10, Pause = false
        };
        void Sample(PlayerInfo info, int milliseconds) =>
            provider.PublishPlayerInfo(info, start.AddMilliseconds(milliseconds), CancellationToken.None);

        Sample(first, 0);
        PumpUntil(() => observed.LastOrDefault()?.Lyrics == lines);
        Assert.AreEqual(start, observed[^1].TimelineUpdatedAt);
        Sample(first with { Schedule = 10.3, Pause = true }, 300);
        PumpUntil(() => observed.LastOrDefault()?.IsPlaying == false);
        Assert.AreSame(lines, observed[^1].Lyrics);

        var next = first with { Identity = "2", Title = "Second", Schedule = 0.1 };
        Sample(next, 800);
        PumpUntil(() => observed.LastOrDefault() is { Title: "Second", Lyrics: not null });
        Assert.AreEqual(start.AddMilliseconds(800), observed[^1].TimelineUpdatedAt);
        oldUpgrade.SetResult(words with { Source = "obsolete" });
        Sample(next with { Schedule = 0.45 }, 1150);
        PumpUntil(() => observed.LastOrDefault()?.Position == 0.45);
        Assert.AreSame(lines, observed[^1].Lyrics);

        newUpgrade.SetResult(words);
        PumpUntil(() => observed.LastOrDefault()?.Lyrics?.Document.SyncType == LyricsSyncType.SyllableSynced);
        Assert.AreEqual("Second", observed[^1].Title);
        Assert.AreEqual(0.45, observed[^1].Position);
        Assert.AreEqual(start.AddMilliseconds(1150), observed[^1].TimelineUpdatedAt);
        Assert.IsFalse(observed.Any(sample => sample.Lyrics?.Source == "obsolete"));
    }

    private static void PumpUntil(Func<bool> observed)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        timer.Tick += (_, _) => frame.Continue = !observed() && DateTime.UtcNow < deadline;
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(observed(), "The expected playback snapshot was not delivered.");
    }

    private sealed class Source(string name, Func<string?, Task<LyricsResult?>> lookup) : ILyricsProvider
    {
        public string SourceName => name;
        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken) =>
            lookup(request.NetEaseSongId);
    }
}
