using System.Buffers.Binary;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PlayerFavoritesAndKuwoTests
{
    [TestMethod]
    public void KuwoParseCaptionHandlesNormalRotatedAndAmbiguousTitles()
    {
        const string raw = "酷我音乐 Melo Kugou QA 1-Melo QA-";
        var parsed = KuwoClientControls.ParseCaption(raw);
        Assert.IsNotNull(parsed);
        Assert.AreEqual("Melo Kugou QA 1", parsed.Title);
        Assert.AreEqual("Melo QA", parsed.Artist);

        // Rotating across both the marker and track text must yield the same reading.
        foreach (int shift in new[] { 1, 2, 3, 5, 11, raw.Length - 2 })
        {
            var rotated = raw[shift..] + raw[..shift];
            var reading = KuwoClientControls.ParseCaption(rotated);
            Assert.IsNotNull(reading, $"Shift {shift} failed for '{rotated}'");
            Assert.AreEqual("Melo Kugou QA 1", reading.Title);
            Assert.AreEqual("Melo QA", reading.Artist);
        }

        // Ambiguous extra hyphen preserves full text as Title without splitting arbitrarily.
        var hyphenated = KuwoClientControls.ParseCaption("酷我音乐 99 Problems-Jay-Z-");
        Assert.IsNotNull(hyphenated);
        Assert.AreEqual("99 Problems-Jay-Z", hyphenated.Title);
        Assert.AreEqual(string.Empty, hyphenated.Artist);
    }

    [DataTestMethod]
    [DataRow("酷我音乐")]
    [DataRow("酷我音乐 ")]
    [DataRow("酷我音乐 没有末尾横杠")]
    [DataRow("酷我音乐 -无歌名-")]
    [DataRow("酷我音乐 歌名无歌手-")]
    [DataRow("酷我音乐 A-B-酷我音乐 C-D-")]
    [DataRow("无关窗口标题")]
    public void KuwoParseCaptionRejectsNonTrackCaptions(string caption) =>
        Assert.IsNull(KuwoClientControls.ParseCaption(caption));

    [TestMethod]
    public void KuwoSourceClassificationFormattingAndFilteringMatchAliases()
    {
        Assert.AreEqual("kuwo", MediaSourceKindPolicy.TryResolveCanonicalFamily("KwMusic.exe"));
        Assert.AreEqual("kuwo", MediaSourceKindPolicy.TryResolveCanonicalFamily("kuwo"));
        Assert.IsFalse(MediaSourceKindPolicy.IsBrowser("KwMusic.exe"));

        var filter = new SmtcSourceFilterSettings(true, ["kuwo"]).Normalize();
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("KwMusic.exe", filter));
        Assert.IsTrue(MediaSourceFilterPolicy.IsAllowed("kwmusic", filter));
        Assert.IsFalse(MediaSourceFilterPolicy.IsAllowed("KuGou.exe", filter));

        var resolver = new MediaSourceProcessResolver();
        CollectionAssert.Contains(resolver.ResolveProcessNames("KwMusic.exe").ToArray(), "KwMusic");
        CollectionAssert.Contains(resolver.ResolveProcessNames("kuwo").ToArray(), "KwMusic");
    }

    [TestMethod]
    public void PlayerFavoritesRoutesEachSupportedDesktopClientAndRejectsIncompleteTracks()
    {
        var baseTrack = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            Title = "Test Song",
            Artist = "Test Artist"
        };

        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = AppleMusicTimeline.SourceId }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = AppleMusicTimeline.SourceId, Artist = "" }));
        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = "lx-music-desktop.exe" }));
        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = "KuGou.exe" }));
        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = "KwMusic.exe" }));
        Assert.IsNotNull(PlayerFavorites.For(baseTrack with { SourceId = "SodaMusic.exe" }));

        // Disconnected or blank-title snapshots must never match.
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "KwMusic.exe", IsConnected = false }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "KuGou.exe", Title = "   " }));

        // Sources handled by dedicated favorite pipelines stay outside PlayerFavorites.For.
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "YouTubeMusic.Web:ego" }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "Spotify.exe" }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "Tencent.QQMusic" }));
        Assert.IsNull(PlayerFavorites.For(baseTrack with { SourceId = "cloudmusic.exe" }));
    }

    [TestMethod]
    public void YouTubeMusicBrowserProcessesScopesWebSourcesStrictly()
    {
        CollectionAssert.AreEqual(new[] { "ego", "egolite" }, YouTubeMusicFavorite.BrowserProcesses("YouTubeMusic.Web:ego"));
        CollectionAssert.AreEqual(new[] { "chrome" }, YouTubeMusicFavorite.BrowserProcesses("YouTubeMusic.Web:chrome"));
        Assert.AreEqual(0, YouTubeMusicFavorite.BrowserProcesses("YouTubeMusic.Web:unknown").Length);
        CollectionAssert.AreEqual(new[] { "chrome" }, YouTubeMusicFavorite.BrowserProcesses("Chrome._crx_cinhimbnkkaeohfgghhklpknlkffjgod"));
        CollectionAssert.AreEqual(new[] { "msedge" }, YouTubeMusicFavorite.BrowserProcesses("MSEdge._crx_cinhimbnkkaeohfgghhklpknlkffjgod"));
    }

    [STATestMethod]
    public async Task DisposedProvidersAndInvalidHandlesReturnSafelyWithoutThrowing()
    {
        Assert.IsNull(KuwoFooter.Read(0));
        Assert.IsNull(SodaFavorite.ReadPlayerIcon(0, 0, 0, 20, 20, Environment.ProcessId, CancellationToken.None));

        var kuwo = new KuwoMusicMediaProvider();
        kuwo.Dispose();
        kuwo.ForceRefreshNow();
        kuwo.Prune(MemoryPruneLevel.None);
        Assert.IsFalse(await kuwo.TryExecuteCommandAsync(MediaTransportCommand.Play));
        Assert.IsFalse(await kuwo.TrySeekAsync(MediaSnapshot.Disconnected, 30));

        var soda = new SodaMusicMediaProvider();
        soda.Dispose();
        soda.ForceRefreshNow();
        soda.Prune(MemoryPruneLevel.None);
        Assert.IsFalse(await soda.TryExecuteCommandAsync(MediaTransportCommand.Play));

        var yt = new YouTubeMusicWebProvider();
        yt.Dispose();
        yt.SetSelected(true);
        yt.Discover([]);
        Assert.IsFalse(await yt.TryExecuteCommandAsync(MediaTransportCommand.Play));
    }

    [TestMethod]
    public void KuwoSharedMemoryTryParseHandlesPlayingPausedClampingAndInvalidBuffers()
    {
        var buffer = new byte[KuwoSharedMemory.SectionSize];

        // Playing (state=3), 245.5s duration, 61.25s position, 1.25x playback rate.
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(KuwoSharedMemory.PlaybackRateOffset, 4), 1.25f);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.DurationMsOffset, 4), 245_500u);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.PlaybackStateOffset, 4), KuwoSharedMemory.StatePlaying);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.PositionMsOffset, 4), 61_250u);

        Assert.IsTrue(KuwoSharedMemory.TryParse(buffer, out var playing));
        Assert.IsTrue(playing.IsPlaying);
        Assert.AreEqual(245.5, playing.DurationSeconds, 0.001);
        Assert.AreEqual(61.25, playing.PositionSeconds, 0.001);
        Assert.AreEqual(1.25, playing.PlaybackRate, 0.001);

        // Paused (state=4), position beyond duration clamps to duration, invalid rate falls back to 1.0.
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(KuwoSharedMemory.PlaybackRateOffset, 4), float.NaN);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.DurationMsOffset, 4), 180_000u);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.PlaybackStateOffset, 4), KuwoSharedMemory.StatePaused);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.PositionMsOffset, 4), 250_000u);

        Assert.IsTrue(KuwoSharedMemory.TryParse(buffer, out var paused));
        Assert.IsFalse(paused.IsPlaying);
        Assert.AreEqual(180.0, paused.DurationSeconds, 0.001);
        Assert.AreEqual(180.0, paused.PositionSeconds, 0.001);
        Assert.AreEqual(1.0, paused.PlaybackRate, 0.001);

        // Zero duration clamps position to 0, out-of-range rate (> 4x) falls back to 1.0.
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(KuwoSharedMemory.PlaybackRateOffset, 4), 8.0f);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.DurationMsOffset, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.PositionMsOffset, 4), 12_000u);
        Assert.IsTrue(KuwoSharedMemory.TryParse(buffer, out var zeroDuration));
        Assert.AreEqual(0.0, zeroDuration.DurationSeconds, 0.001);
        Assert.AreEqual(0.0, zeroDuration.PositionSeconds, 0.001);
        Assert.AreEqual(1.0, zeroDuration.PlaybackRate, 0.001);

        // Unknown / zero states must be rejected cleanly.
        foreach (uint badState in new[] { 0u, 1u, 2u, 5u, 99u })
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.PlaybackStateOffset, 4), badState);
            Assert.IsFalse(KuwoSharedMemory.TryParse(buffer, out _), $"State {badState} should be rejected");
        }

        // Excessive duration (> 24h) and short buffers must be rejected.
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.PlaybackStateOffset, 4), KuwoSharedMemory.StatePlaying);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(KuwoSharedMemory.DurationMsOffset, 4), KuwoSharedMemory.MaxDurationMilliseconds + 1u);
        Assert.IsFalse(KuwoSharedMemory.TryParse(buffer, out _));
        Assert.IsFalse(KuwoSharedMemory.TryParse(buffer.AsSpan(0, KuwoSharedMemory.MinimumBufferLength - 1), out _));
    }

    [TestMethod]
    public void KuwoFooterScaleCandidatesDeduplicateAndPrioritizeCachedAndQuantizedScales()
    {
        // 175% DPI display where KuWo actually renders at 1.5x: cached 1.5x goes first, no duplicates.
        var withCache = KuwoFooter.BuildScaleCandidates(windowScale: 1.75, cachedScale: 1.5);
        Assert.AreEqual(1.5, withCache[0], 0.001);
        Assert.AreEqual(1.75, withCache[1], 0.001);
        Assert.AreEqual(withCache.Length, withCache.Distinct().Count());
        CollectionAssert.Contains(withCache, 1.0);
        CollectionAssert.Contains(withCache, 1.25);
        CollectionAssert.Contains(withCache, 2.0);

        // Uncached 175% DPI includes windowScale first and 1.5x right after it.
        var uncached = KuwoFooter.BuildScaleCandidates(windowScale: 1.75);
        Assert.AreEqual(1.75, uncached[0], 0.001);
        Assert.AreEqual(1.5, uncached[1], 0.001);

        // Non-finite and extreme scales are sanitized without throwing.
        var sanitized = KuwoFooter.BuildScaleCandidates(windowScale: double.NaN, cachedScale: 5.0);
        Assert.AreEqual(3.0, sanitized[0], 0.001);
        Assert.IsTrue(sanitized.All(s => s is >= 1.0 and <= 3.0));
    }

    [TestMethod]
    public void KuwoFooterFindHeartDetectsSolidRedHollowOutlineAndRejectsBlankOrAlbumBleed()
    {
        const double scale = 1.5;
        const int width = 260;
        const int rows = 120;
        const int playY = 42;
        const int lightBg = 0xF3F4F8;
        const int darkBg = 0x141531;
        int heartCx = (int)Math.Round(12 + 91 * scale); // 148
        int heartCy = playY + (int)Math.Round(24.5 * scale); // 79

        // 1. Blank background -> null.
        var blank = CreateFilledBuffer(width, rows, lightBg);
        var (blankLiked, blankPt) = KuwoFooter.FindHeartInBuffer(blank, width, rows, scale, playY);
        Assert.IsNull(blankLiked);
        Assert.IsTrue(blankPt.IsEmpty);

        // 2. Red album cover strictly left of BT_Fav (x <= 114 at 1.5x) must NOT false-trigger liked heart.
        var albumRed = CreateFilledBuffer(width, rows, lightBg);
        FillRect(albumRed, width, rows, 12, playY, 114, playY + 55, 0xE63946);
        var (albumLiked, _) = KuwoFooter.FindHeartInBuffer(albumRed, width, rows, scale, playY);
        Assert.IsNull(albumLiked);

        // 3. Solid red heart -> Liked = true, centroid near (148, 79) (upper lobes pull centroid slightly above curve origin).
        var solidRed = CreateFilledBuffer(width, rows, lightBg);
        DrawSyntheticHeart(solidRed, width, rows, heartCx, heartCy, radius: 13, color: 0xF03E3E, filled: true);
        var (liked, likedCenter) = KuwoFooter.FindHeartInBuffer(solidRed, width, rows, scale, playY);
        Assert.AreEqual(true, liked);
        Assert.IsTrue(Math.Abs(likedCenter.X - heartCx) <= 2, $"Expected X≈{heartCx}, got {likedCenter.X}");
        Assert.IsTrue(Math.Abs(likedCenter.Y - heartCy) <= 4, $"Expected Y≈{heartCy}, got {likedCenter.Y}");
        Assert.AreEqual(0xF03E3E, solidRed[likedCenter.Y * width + likedCenter.X], "Centroid must land inside the solid red heart");

        // 4. Hollow outline heart on light theme -> Liked = false, center near (148, 79).
        var hollowLight = CreateFilledBuffer(width, rows, lightBg);
        DrawSyntheticHeart(hollowLight, width, rows, heartCx, heartCy, radius: 13, color: 0x666666, filled: false);
        var (unlikedLight, unlikedCenter) = KuwoFooter.FindHeartInBuffer(hollowLight, width, rows, scale, playY);
        Assert.AreEqual(false, unlikedLight);
        Assert.IsTrue(Math.Abs(unlikedCenter.X - heartCx) <= 3, $"Expected X≈{heartCx}, got {unlikedCenter.X}");
        Assert.IsTrue(Math.Abs(unlikedCenter.Y - heartCy) <= 4, $"Expected Y≈{heartCy}, got {unlikedCenter.Y}");

        // 5. Hollow outline heart on dark theme -> Liked = false, center near (148, 79).
        var hollowDark = CreateFilledBuffer(width, rows, darkBg);
        DrawSyntheticHeart(hollowDark, width, rows, heartCx, heartCy, radius: 13, color: 0xDCDCE6, filled: false);
        var (unlikedDark, darkCenter) = KuwoFooter.FindHeartInBuffer(hollowDark, width, rows, scale, playY);
        Assert.AreEqual(false, unlikedDark);
        Assert.IsTrue(Math.Abs(darkCenter.X - heartCx) <= 3, $"Expected X≈{heartCx}, got {darkCenter.X}");
        Assert.IsTrue(Math.Abs(darkCenter.Y - heartCy) <= 4, $"Expected Y≈{heartCy}, got {darkCenter.Y}");
    }

    [TestMethod]
    public void KuwoFooterProgressBarEstimationClickXAndSeekConfirmationWorkAccurately()
    {
        // ClickX calculation across endpoints, midpoint, clamping, and invalid inputs.
        Assert.AreEqual(474, KuwoFooter.ComputeProgressClickX(472, 1242, 0, 200));
        Assert.AreEqual(857, KuwoFooter.ComputeProgressClickX(472, 1242, 100, 200));
        Assert.AreEqual(1240, KuwoFooter.ComputeProgressClickX(472, 1242, 200, 200));
        Assert.AreEqual(1240, KuwoFooter.ComputeProgressClickX(472, 1242, 999, 200));
        Assert.AreEqual(-1, KuwoFooter.ComputeProgressClickX(500, 500, 50, 200));
        Assert.AreEqual(-1, KuwoFooter.ComputeProgressClickX(472, 1242, 50, 0));
        Assert.AreEqual(-1, KuwoFooter.ComputeProgressClickX(472, 1242, double.NaN, 200));

        // Pixel-detected progress track matches drawn bar exactly on 1824x1134 @ 1.5x slice.
        const int width = 1824;
        const int rows = 150;
        const double scale = 1.5;
        const int playX = 860;
        const int playY = 68;
        const int drawnLeft = 480;
        const int drawnRight = 1236;
        const int drawnY = 114;

        var withTrack = CreateFilledBuffer(width, rows, 0xF3F4F8);
        FillRect(withTrack, width, rows, drawnLeft, drawnY - 1, drawnRight, drawnY + 1, 0xD0D0D5);
        FillRect(withTrack, width, rows, drawnLeft, drawnY - 1, 700, drawnY + 1, 0xFFE12C);
        var detected = KuwoFooter.EstimateProgressBar(withTrack, width, rows, scale, playX, playY, heartX: 148);
        Assert.AreEqual(drawnLeft, detected.Left);
        Assert.AreEqual(drawnRight, detected.Right);
        Assert.IsTrue(Math.Abs(detected.Y - drawnY) <= 1);

        // Blank fallback still yields valid KwMusic.xml geometry centered near playX.
        var blank = CreateFilledBuffer(width, rows, 0xF3F4F8);
        var fallback = KuwoFooter.EstimateProgressBar(blank, width, rows, scale, playX, playY, heartX: 148);
        Assert.IsTrue(fallback.Left is >= 450 and <= 500, $"Fallback left={fallback.Left}");
        Assert.IsTrue(fallback.Right is >= 1200 and <= 1270, $"Fallback right={fallback.Right}");
        Assert.IsTrue(Math.Abs(fallback.Y - (playY + 45)) <= 2, $"Fallback y={fallback.Y}");

        // Seek confirmation logic: exact landing, unmoved rejection, and clamped VIP preview progress.
        Assert.IsTrue(KuwoClientControls.IsSeekConfirmed(10, 90, 240, isPlaying: true, TimeSpan.FromMilliseconds(200), observedPosition: 90.4));
        Assert.IsFalse(KuwoClientControls.IsSeekConfirmed(10, 90, 240, isPlaying: true, TimeSpan.FromMilliseconds(200), observedPosition: 10.2));
        Assert.IsFalse(KuwoClientControls.IsSeekConfirmed(10, 120, 240, isPlaying: true, TimeSpan.FromMilliseconds(200), observedPosition: 60.0, allowClampedProgress: false));
        Assert.IsTrue(KuwoClientControls.IsSeekConfirmed(10, 120, 240, isPlaying: true, TimeSpan.FromMilliseconds(400), observedPosition: 60.0, allowClampedProgress: true));
    }

    [STATestMethod]
    public void KuwoMusicMediaProviderPruneAndDisposeHygieneClearsCachesSafely()
    {
        var provider = new KuwoMusicMediaProvider(
            new LyricsService([]),
            onlineArtworkService: null,
            Dispatcher.CurrentDispatcher);

        try
        {
            provider.SeedCachesForTest("Song A\u001fArtist A", artwork: null, lyrics: null);
            provider.SeedCachesForTest("Song B\u001fArtist B", artwork: null, lyrics: null);
            Assert.AreEqual(2, provider.CachedArtworkCount);
            Assert.AreEqual(2, provider.CachedLyricsCount);

            // Panel-idle prune when disconnected clears all cached entries safely.
            ((IPanelIdleMemoryPrunable)provider).PruneAfterPanelIdle();
            Assert.AreEqual(0, provider.CachedArtworkCount);
            Assert.AreEqual(0, provider.CachedLyricsCount);

            // Re-seed and verify MemoryPruneLevel.DisplayOff clears caches without restarting polling.
            provider.SeedCachesForTest("Song C\u001fArtist C", artwork: null, lyrics: null);
            Assert.AreEqual(1, provider.CachedArtworkCount);
            provider.Prune(MemoryPruneLevel.DisplayOff);
            Assert.AreEqual(0, provider.CachedArtworkCount);
            Assert.AreEqual(0, provider.CachedLyricsCount);
        }
        finally
        {
            provider.Dispose();
            provider.Dispose();
        }
    }

    [TestMethod]
    public void KuwoVipPreviewDurationOmitsLyricsDurationHintAndGuardsSeek()
    {
        Assert.IsTrue(KuwoClientControls.IsLikelyVipPreviewDuration(29.0));
        Assert.IsTrue(KuwoClientControls.IsLikelyVipPreviewDuration(30.0));
        Assert.IsFalse(KuwoClientControls.IsLikelyVipPreviewDuration(248.0));
        Assert.IsFalse(KuwoClientControls.IsLikelyVipPreviewDuration(15.0));

        Assert.IsNull(KuwoClientControls.ResolveLyricsDurationHint(29.0));
        Assert.IsNull(KuwoClientControls.ResolveLyricsDurationHint(0.0));
        Assert.AreEqual(248.0, KuwoClientControls.ResolveLyricsDurationHint(248.0));
    }

    [STATestMethod]
    public void Bug627_KuwoCachesSeparateRecordingsWithTheSameCaption()
    {
        var first = new LyricsResult("first", LyricsTextParser.Parse("[00:01.00]First"));
        var second = new LyricsResult("second", LyricsTextParser.Parse("[00:02.00]Second"));
        var source = new KuwoLyricsSource(duration => Task.FromResult<LyricsResult?>(duration == 240.599 ? first : second));
        using var provider = new KuwoMusicMediaProvider(new LyricsService(source), null, Dispatcher.CurrentDispatcher);

        Assert.AreSame(first, Sample(provider, 240.599, 215).Lyrics);
        var changed = Sample(provider, 244.531, 0.25);
        Assert.AreSame(second, changed.Lyrics);
        Assert.AreEqual(0.25, changed.Position);
        Assert.AreEqual(244.531, changed.Duration);
        Assert.AreSame(second, Sample(provider, 0).Lyrics);
        Assert.AreSame(first, Sample(provider, 240.599).Lyrics);
        provider.TrimCachesToActiveTrack();
        Assert.AreEqual(1, provider.CachedLyricsCount);
        Assert.AreSame(first, Sample(provider, 240.599).Lyrics);
        CollectionAssert.AreEqual(new double?[] { 240.599, 244.531 }, source.Durations);
    }

    [STATestMethod]
    public void Bug627_KuwoCancelsLateLyricsWhenOnlyRecordingDurationChanges()
    {
        var delayed = new TaskCompletionSource<LyricsResult?>();
        var second = new LyricsResult("second", LyricsTextParser.Parse("[00:02.00]Second"));
        var source = new KuwoLyricsSource(duration => duration == 240.599
            ? delayed.Task : Task.FromResult<LyricsResult?>(second));
        using var provider = new KuwoMusicMediaProvider(new LyricsService(source), null, Dispatcher.CurrentDispatcher);

        Assert.IsNull(Sample(provider, 240.599).Lyrics);
        var pending = source.LastToken;
        var changed = Sample(provider, 244.531);
        Assert.IsTrue(pending.IsCancellationRequested);
        delayed.SetResult(new LyricsResult("obsolete", LyricsTextParser.Parse("[00:01.00]Old")));
        Assert.AreSame(second, changed.Lyrics);
        Assert.AreSame(second, Sample(provider, 244.531, 2).Lyrics);
        Assert.AreEqual(1, provider.CachedLyricsCount);
        CollectionAssert.AreEqual(new double?[] { 240.599, 244.531 }, source.Durations);
    }

    [STATestMethod]
    public void Bug627_KuwoClockDropoutDoesNotRestartAnActiveLookup()
    {
        var pending = new TaskCompletionSource<LyricsResult?>();
        var source = new KuwoLyricsSource(_ => pending.Task);
        using var provider = new KuwoMusicMediaProvider(new LyricsService(source), null, Dispatcher.CurrentDispatcher);

        Sample(provider, 240.599);
        var first = source.LastToken;
        Assert.AreEqual(0d, Sample(provider, 0).Duration);
        Sample(provider, 240.49);
        Assert.IsFalse(first.IsCancellationRequested);
        CollectionAssert.AreEqual(new double?[] { 240.599 }, source.Durations);
    }

    [STATestMethod]
    public void Bug627_KuwoRefinesUnknownDurationOnceAndIgnoresPreviewAndClockJitter()
    {
        var source = new KuwoLyricsSource(_ => Task.FromResult<LyricsResult?>(null));
        using var provider = new KuwoMusicMediaProvider(new LyricsService(source), null, Dispatcher.CurrentDispatcher);

        foreach (double duration in new[] { 0, 25, 30, 35, 240.599, 240.49, 240.61, 240.48 })
            Assert.AreEqual(duration, Sample(provider, duration).Duration);
        CollectionAssert.AreEqual(new double?[] { null, 240.599 }, source.Durations);

        provider.TrimCachesToActiveTrack();
        Sample(provider, 30);
        Sample(provider, 240.599);
        CollectionAssert.AreEqual(new double?[] { null, 240.599, null }, source.Durations);
    }

    private static MediaSnapshot Sample(KuwoMusicMediaProvider provider, double duration, double position = 0)
    {
        MediaSnapshot? published = null;
        void Observe(IMediaSourceProvider _, MediaSnapshot? snapshot) => published = snapshot;
        provider.SnapshotChanged += Observe;
        var reading = new KuwoPlayerReading("冬の花", "宮本浩次", true, position, duration);
        provider.PublishReading(reading, DateTimeOffset.UtcNow, artworkService: null, CancellationToken.None);
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        provider.SnapshotChanged -= Observe;
        Assert.IsNotNull(published);
        return published;
    }

    private sealed class KuwoLyricsSource(Func<double?, Task<LyricsResult?>> lookup) : ILyricsProvider
    {
        public string SourceName => LyricsSourceCatalog.QQMusic;
        internal List<double?> Durations { get; } = [];
        internal CancellationToken LastToken { get; private set; }

        public Task<LyricsResult?> GetLyricsAsync(LyricsRequest request, CancellationToken cancellationToken)
        {
            Durations.Add(request.DurationSeconds);
            LastToken = cancellationToken;
            return lookup(request.DurationSeconds);
        }
    }

    private static int[] CreateFilledBuffer(int width, int rows, int rgb)
    {
        var pixels = new int[width * rows];
        Array.Fill(pixels, rgb);
        return pixels;
    }

    private static void FillRect(int[] pixels, int width, int rows, int x0, int y0, int x1, int y1, int rgb)
    {
        int xs = Math.Clamp(x0, 0, width - 1);
        int xe = Math.Clamp(x1, 0, width - 1);
        int ys = Math.Clamp(y0, 0, rows - 1);
        int ye = Math.Clamp(y1, 0, rows - 1);
        for (int y = ys; y <= ye; y++)
        {
            int row = y * width;
            for (int x = xs; x <= xe; x++)
            {
                pixels[row + x] = rgb;
            }
        }
    }

    private static void DrawSyntheticHeart(int[] pixels, int width, int rows, int cx, int cy, int radius, int color, bool filled)
    {
        // Classic implicit heart curve: (x^2 + y^2 - 1)^3 - x^2 * y^3 <= 0 (with y flipped for screen coordinates).
        double inv = 1.35 / radius;
        for (int y = Math.Max(0, cy - radius - 2); y <= Math.Min(rows - 1, cy + radius + 2); y++)
        {
            double ny = (cy - y) * inv;
            int row = y * width;
            for (int x = Math.Max(0, cx - radius - 2); x <= Math.Min(width - 1, cx + radius + 2); x++)
            {
                double nx = (x - cx) * inv;
                double a = nx * nx + ny * ny - 1.0;
                double f = a * a * a - nx * nx * ny * ny * ny;
                if (filled)
                {
                    if (f <= 0.0)
                    {
                        pixels[row + x] = color;
                    }
                }
                else if (f is >= -0.35 and <= 0.08)
                {
                    pixels[row + x] = color;
                }
            }
        }
    }
}
