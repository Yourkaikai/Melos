using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using AFMediaBar.Views.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Storage.Streams;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class ArtworkRecoveryTests
{
    [STATestMethod]
    public void Bug614_ReturnToSongDoesNotWaitForItsCancelledArtworkOrLoseTheNewRequest()
    {
        var pending = new List<(CancellationToken Token, TaskCompletionSource<BitmapImage?> Reply)>();
        var builder = new MediaSnapshotBuilder((_, _, _, token) =>
        {
            var reply = new TaskCompletionSource<BitmapImage?>();
            pending.Add((token, reply));
            return reply.Task;
        }, new LyricsService());
        var notifications = 0;
        builder.EnrichmentCompleted += () => notifications++;
        ImageSource? Select(string title) => builder.GetOnlineArtwork("KuGou.exe", title, "Artist", null);
        try
        {
            Select("A");
            Select("B");
            Select("A");
            Assert.AreEqual(3, pending.Count);
            Assert.IsTrue(pending[0].Token.IsCancellationRequested);
            Assert.IsTrue(pending[1].Token.IsCancellationRequested);
            pending[0].Reply.SetResult(new BitmapImage());
            pending[1].Reply.SetResult(null);
            Assert.IsNull(Select("A"));
            Assert.AreEqual(3, pending.Count);
            Assert.AreEqual(0, notifications);
            var cover = new BitmapImage();
            pending[2].Reply.SetResult(cover);
            Assert.AreSame(cover, Select("A"));
            Assert.AreEqual(1, notifications);
        }
        finally
        {
            builder.DisposeStandaloneLyrics();
            foreach (var request in pending) request.Reply.TrySetCanceled();
        }
    }

    [STATestMethod]
    public void Bug614_ReturnToCachedCoverRetiresOtherSongsPendingRequest()
    {
        var delayed = new TaskCompletionSource<BitmapImage?>();
        var cover = new BitmapImage();
        CancellationToken outstanding = default;
        var builder = new MediaSnapshotBuilder((title, _, _, token) =>
        {
            if (title == "A") return Task.FromResult<BitmapImage?>(cover);
            outstanding = token;
            return delayed.Task;
        }, new LyricsService());
        try
        {
            builder.GetOnlineArtwork("music", "A", "Artist", null);
            builder.GetOnlineArtwork("music", "B", "Artist", null);
            Assert.AreSame(cover, builder.GetOnlineArtwork("music", "A", "Artist", null));
            Assert.IsTrue(outstanding.IsCancellationRequested);
            delayed.SetResult(new BitmapImage());
            Assert.AreEqual(1, builder.CachedArtworkCount);
        }
        finally
        {
            builder.DisposeStandaloneLyrics();
            delayed.TrySetCanceled();
        }
    }

    [STATestMethod]
    public void Bug614_OnlineCoverAndMissCooldownBelongToTheRequestedAlbum()
    {
        var studio = new BitmapImage();
        var live = new BitmapImage();
        var builder = new MediaSnapshotBuilder((_, _, album, _) =>
            Task.FromResult(album switch { "Studio" => studio, "Live" => live, _ => null }), new LyricsService());
        ImageSource? Select(string? album) => builder.GetOnlineArtwork("music", "Same song", "Artist", album);
        try
        {
            Assert.IsNull(Select(null));
            Select("Studio");
            Assert.AreSame(studio, Select("Studio"));
            Select("Live");
            Assert.AreSame(live, Select("Live"));
            Assert.AreSame(studio, Select("Studio"));
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [STATestMethod]
    public void Bug573_BusyPanelQueuesOneRefreshWithoutRetainingEveryArtworkAndSkipsRetiredViews()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var type = typeof(TaskbarFullPanelWindow);
        var panel = (TaskbarFullPanelWindow)RuntimeHelpers.GetUninitializedObject(type);
        typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(panel, null);
        var notify = type.GetMethod("OnSnapshotChanged", flags)!.CreateDelegate<EventHandler<MediaSnapshot>>(panel);
        int posted = 0;
        void Count(object? sender, DispatcherHookEventArgs e)
        {
            if (e.Operation.Priority == DispatcherPriority.Normal)
                Interlocked.Increment(ref posted);
        }

        panel.Dispatcher.Hooks.OperationPosted += Count;
        try
        {
            var discarded = Task.Run(() =>
            {
                var old = new List<WeakReference>();
                for (int i = 0; i < 24; i++)
                {
                    var snapshot = MediaSnapshot.Disconnected with { Title = $"Test {i}", Artwork = new DrawingImage() };
                    old.Add(new WeakReference(snapshot));
                    notify(null, snapshot);
                }
                return old;
            }).GetAwaiter().GetResult();
            Assert.AreEqual(1, posted);
            GC.Collect();
            Assert.AreEqual(0, discarded.Count(item => item.IsAlive));
            // No media service on this shell. A late callback would throw if it tried to render.
            type.GetField("_surfaceDisposed", flags)!.SetValue(panel, true);
            panel.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Assert.AreEqual(0, type.GetField("_snapshotRefreshQueued", flags)!.GetValue(panel));
        }
        finally { panel.Dispatcher.Hooks.OperationPosted -= Count; }
    }

    [STATestMethod]
    public void Bug566_AppleMusicCanCorrectTheCoverWithoutChangingTheSongAgain()
    {
        var coverA = new DrawingImage();
        var coverB = new DrawingImage();
        ImageSource? shown = null;
        (string? Title, string? Artist, string? Album) previous = default;
        void Receive(string title, ImageSource? thumbnail)
        {
            var current = (title, "Artist", "Album");
            if (MediaSessionService.ShouldRefreshArtworkAfterMetadata(
                    AppleMusicTimeline.SourceId, previous, current, shown is not null))
                shown = MediaSnapshotBuilder.SelectRetainedArtworkAfterDecode(shown, thumbnail);
            previous = current;
        }

        Receive("A", coverA);
        Receive("B", coverA);
        Receive("B", coverB);
        Assert.AreSame(coverB, shown, "The later B-only artwork update must replace A.");
        Receive("B", null);
        Assert.AreSame(coverB, shown);
        Receive("A", coverB);
        Receive("A", coverA);
        Assert.AreSame(coverA, shown, "Returning to A must also accept a delayed correction.");
        Receive("C", coverA);
        Assert.AreSame(coverA, shown, "Two songs may legitimately share a cover.");

        Assert.IsFalse(MediaSessionService.ShouldRefreshArtworkAfterMetadata("cloudmusic.exe", previous, previous, true));
        Assert.IsTrue(MediaSessionService.ShouldRefreshArtworkAfterMetadata("cloudmusic.exe", previous, previous, false));
        Assert.IsTrue(MediaSessionService.ShouldRefreshArtworkAfterMetadata("cloudmusic.exe", previous, ("C", "Artist", "Other"), true));
    }

    [TestMethod]
    public void Bug566_AppleArtworkVerificationOnlyFollowsTrackChangesAndRejectsLateReadback()
    {
        var a = MediaSnapshot.Disconnected with
        {
            SourceId = AppleMusicTimeline.SourceId, IsConnected = true, Title = "A", Artist = "Artist"
        };
        var b = a with { Title = "B" };
        var other = b with { SourceId = "other.exe" };
        Assert.IsTrue(MediaSessionService.NeedsAppleArtworkCheck(a, b));
        Assert.IsTrue(MediaSessionService.NeedsAppleArtworkCheck(b, a));
        Assert.IsTrue(MediaSessionService.NeedsAppleArtworkCheck(a, a with { Artist = "Other" }));
        Assert.IsFalse(MediaSessionService.NeedsAppleArtworkCheck(a, other));
        Assert.IsFalse(MediaSessionService.NeedsAppleArtworkCheck(other, a));
        Assert.IsFalse(MediaSessionService.NeedsAppleArtworkCheck(a, a with { Title = "" }));
        for (var i = 0; i < 3600; ++i)
            Assert.IsFalse(MediaSessionService.NeedsAppleArtworkCheck(b, b with { Position = i }));

        Assert.IsTrue(MediaSessionService.MatchesAppleArtworkReadback(b, "B", "Artist"));
        Assert.IsFalse(MediaSessionService.MatchesAppleArtworkReadback(a, "B", "Artist"));
        Assert.IsFalse(MediaSessionService.MatchesAppleArtworkReadback(b, "B", "Other"));
        Assert.IsFalse(MediaSessionService.MatchesAppleArtworkReadback(other, "B", "Artist"));
        Assert.IsFalse(MediaSessionService.MatchesAppleArtworkReadback(b, null, null));

        // A -> B -> A: matching titles alone must not let a read from the first A win.
        var state = new SessionMetadataRead<string>();
        var first = state.Revision;
        state.Invalidate();
        state.Invalidate();
        Assert.IsFalse(state.SeedFromExternalRead("first A", DateTimeOffset.UnixEpoch, first));
        var reads = new NativeSnapshotReads();
        var check = reads.TryBeginSnapshot(state, refreshMetadata: true, appleTimerPoll: true);
        Assert.IsNotNull(check);
        Assert.IsNull(reads.TryBeginSnapshot(state, refreshMetadata: true, appleTimerPoll: true));
        var command = reads.Begin(state);
        Assert.IsFalse(reads.IsCurrent(check.Value));
        Assert.IsTrue(reads.IsCurrent(command));
    }

    [TestMethod]
    public void Bug676_AppleMusicAlbumChangeCannotReuseAnEarlierEdition()
    {
        var first = MediaSnapshot.Disconnected with
        {
            SourceId = AppleMusicTimeline.SourceId, IsConnected = true, Title = "Same", Artist = "Singer",
            LyricsAlbum = "First"
        };
        var next = first with { LyricsAlbum = "Second" };
        Assert.IsTrue(MediaSessionService.NeedsAppleArtworkCheck(first, next));
        Assert.IsTrue(MediaSessionService.NeedsAppleArtworkCheck(next, first));
        Assert.IsFalse(MediaSessionService.NeedsAppleArtworkCheck(next, next with { Position = 123 }));
        Assert.IsFalse(MediaSessionService.MatchesAppleArtworkReadback(next, "Same", "Singer", "First"));
        Assert.IsFalse(MediaSessionService.MatchesAppleArtworkReadback(next, "Same", "Singer", null));
        Assert.IsFalse(MediaSessionService.MatchesAppleArtworkReadback(first, "Same", "Singer", "Second"));
        Assert.IsTrue(MediaSessionService.MatchesAppleArtworkReadback(next, "Same", "Singer", "Second"));
        Assert.IsTrue(RecordingAlbum.Conflicts("First", "Second"));
        Assert.IsFalse(RecordingAlbum.Conflicts(null, "Second"));
        Assert.IsFalse(RecordingAlbum.Conflicts("Second - Single", "Second"));
    }

    [STATestMethod]
    public void Bug677_NetEaseThumbnailOnlyCorrectionsCanArriveAfterTheDelayedCheck()
    {
        var old = new DrawingImage();
        var corrected = new DrawingImage();
        ImageSource? shown = old;
        var current = ("Same", "Singer", "Second");
        foreach (var thumbnail in new DrawingImage?[] { old, null, corrected, null })
        {
            if (MediaSessionService.ShouldRefreshArtworkAfterMetadata("cloudmusic.exe", current, current,
                    shown is not null, hasThumbnail: thumbnail is not null))
                shown = MediaSnapshotBuilder.SelectRetainedArtworkAfterDecode(shown, thumbnail);
        }
        Assert.AreSame(corrected, shown);
        var system = MediaSnapshot.Disconnected with
        {
            SourceId = "cloudmusic.exe", IsConnected = true, Title = "Same", Artist = "Singer",
            Artwork = old, LyricsAlbum = "First"
        };
        var client = system with
        {
            SourceId = NetEaseMediaProvider.MemoryPlayerSourceId, Artwork = null,
            LyricsAlbum = "Second", NetEaseRecordingId = "202"
        };
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, client));
        Assert.IsNull(MediaSessionService.ResolveMergedProviderArtwork(system, client));
        Assert.AreSame(old, MediaSessionService.ResolveMergedProviderArtwork(system, client with { LyricsAlbum = "" }));
        Assert.AreSame(corrected, MediaSessionService.ResolveMergedProviderArtwork(
            system with { Artwork = corrected, LyricsAlbum = "Second" }, client));
    }

    [STATestMethod]
    public void Bug725_BrowserAndWebSourcesReplacePlaceholderIconOnDelayedThumbnailOnlyMetadataUpdate()
    {
        var chromeIcon = new DrawingImage();
        var realCover = new DrawingImage();
        ImageSource? shown = null;
        (string? Title, string? Artist, string? Album) previous = default;
        var trackB = ("Song B", "Artist B", "Album B");

        void Receive(string sourceId, (string? Title, string? Artist, string? Album) next, ImageSource? thumbnail)
        {
            if (MediaSessionService.ShouldRefreshArtworkAfterMetadata(
                    sourceId, previous, next, shown is not null, hasThumbnail: thumbnail is not null))
                shown = MediaSnapshotBuilder.SelectRetainedArtworkAfterDecode(shown, thumbnail);
            previous = next;
        }

        // #47: Chrome + Navidrome first publishes the new title with Chrome's 256x256 icon,
        // then sends a second MediaPropertiesChanged ~1.1s later with the same title and real cover.
        Receive("chrome.exe", ("Song A", "Artist A", "Album A"), realCover);
        Receive("chrome.exe", trackB, chromeIcon);
        Assert.AreSame(chromeIcon, shown);

        Receive("chrome.exe", trackB, realCover);
        Assert.AreSame(realCover, shown, "Delayed real album cover from Chrome must replace the placeholder icon.");

        // A later thumbnail-less metadata update on the same track must not trigger a blank refresh or drop the cover.
        Assert.IsFalse(MediaSessionService.ShouldRefreshArtworkAfterMetadata("chrome.exe", trackB, trackB, hasArtwork: true, hasThumbnail: false));
        Receive("chrome.exe", trackB, null);
        Assert.AreSame(realCover, shown);

        // Edge, Firefox, Chrome PWAs, dedicated music web apps and generic SMTC players follow the same rule.
        foreach (var source in new[]
                 {
                     "msedge.exe",
                     "firefox.exe",
                     "Chrome._crx_navidromepwa",
                     "cinhimbnkkaeohfgghhklpknlkffjgod",
                     "Spotify.exe"
                 })
        {
            Assert.IsTrue(MediaSessionService.ShouldRefreshArtworkAfterMetadata(source, trackB, trackB, hasArtwork: true, hasThumbnail: true), source);
            Assert.IsFalse(MediaSessionService.ShouldRefreshArtworkAfterMetadata(source, trackB, trackB, hasArtwork: true, hasThumbnail: false), source);
            Assert.IsTrue(MediaSessionService.ShouldRefreshArtworkAfterMetadata(source, trackB, trackB, hasArtwork: false, hasThumbnail: false), source);
        }
    }

    [TestMethod]
    [DataRow("chrome.exe")]
    [DataRow("msedge.exe")]
    [DataRow("firefox.exe")]
    public void Bug928_BrowserOnlyRechecksWhenTrackOrSessionChanges(string source)
    {
        var track = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = source, Title = "A",
            Artist = "B", LyricsAlbum = "First" };
        var next = track with { LyricsAlbum = "Second" };
        Assert.IsTrue(MediaSessionService.NeedsBrowserArtworkCheck(MediaSnapshot.Disconnected, track, true));
        Assert.IsTrue(MediaSessionService.NeedsBrowserArtworkCheck(track, track, true));
        Assert.IsTrue(MediaSessionService.NeedsBrowserArtworkCheck(track, next, false));
        Assert.IsTrue(MediaSessionService.NeedsBrowserArtworkCheck(track, track with { Title = "C" }, false));
        Assert.IsFalse(MediaSessionService.NeedsBrowserArtworkCheck(track, track with { Position = 3, IsPlaying = true }, false));
        Assert.IsFalse(MediaSessionService.NeedsBrowserArtworkCheck(track, next with { IsConnected = false }, false));
        Assert.IsFalse(MediaSessionService.NeedsBrowserArtworkCheck(track, next with { Title = " " }, true));
        Assert.IsFalse(MediaSessionService.NeedsBrowserArtworkCheck(track, next with { SourceId = "Spotify.exe" }, true));
        Assert.IsFalse(MediaSessionService.MatchesBrowserArtworkReadback(next, "A", "B", "First"));
        Assert.IsFalse(MediaSessionService.MatchesBrowserArtworkReadback(next, "A", "B", null));
        Assert.IsFalse(MediaSessionService.MatchesBrowserArtworkReadback(next, "A", "C", "Second"));
        Assert.IsFalse(MediaSessionService.MatchesBrowserArtworkReadback(next, "C", "B", "Second"));
        Assert.IsTrue(MediaSessionService.MatchesBrowserArtworkReadback(next, "A", "B", "Second"));
    }

    [STATestMethod]
    public void Bug928_QuietBrowserReadbackCanReplaceLargeIconWithSmallerAlbumArt()
    {
        var icon = CreateWinRtThumbnail(CreateSolidPngBytes(256, 256, Colors.Blue), out var iconStream);
        var cover = CreateWinRtThumbnail(CreateSolidPngBytes(150, 150, Colors.Red), out var coverStream);
        var builder = new MediaSnapshotBuilder((_, _, _, _) => Task.FromResult<BitmapImage?>(null), new LyricsService());
        try
        {
            var song = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "chrome.exe", Title = "A",
                Artist = "B", LyricsAlbum = "C" };
            ImageSource? Read(bool refresh, bool same, RandomAccessStreamReference thumbnail) =>
                builder.UpdateSmtcArtworkAndResolve(false, refresh, same, false, new object(), thumbnail,
                    song.SourceId, song.Title, song.Artist, song.LyricsAlbum);
            Read(true, false, icon);
            WaitUntil(() => !builder.HasInFlightSmtcArtworkRead);
            var first = Read(false, true, icon);
            Assert.IsNotNull(first);

            // No second change event. A single delayed read sees the real cover, with identical labels.
            Assert.IsTrue(MediaSessionService.NeedsBrowserArtworkCheck(song with { Title = "Old" }, song, false));
            Read(MediaSessionService.MatchesBrowserArtworkReadback(song, "A", "B", "C"), true, cover);
            WaitUntil(() => !builder.HasInFlightSmtcArtworkRead);
            var second = Read(false, true, cover);
            Assert.IsNotNull(second);
            Assert.AreNotSame(first, second);
            var pixel = new byte[4];
            ((BitmapSource)second).CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
            Assert.IsTrue(pixel[2] > pixel[0]);
            Assert.IsFalse(MediaSessionService.NeedsBrowserArtworkCheck(song, song with { Artwork = second }, false));
        }
        finally
        {
            builder.DisposeStandaloneLyrics();
            iconStream.Dispose();
            coverStream.Dispose();
        }
    }

    [STATestMethod]
    public void Bug756_FocusUsesSourcePixelsWithoutReplacingCapsuleOrUpscaling()
    {
        var data = CreateSolidPngBytes(800, 400, Colors.Orange);
        var preview = ArtworkLoader.DecodeThumbnailBytes(data, 128)!;
        var focus = ArtworkLoader.ForFocus(preview);
        Assert.AreEqual(128, preview.PixelWidth);
        Assert.AreEqual(800, focus.PixelWidth);
        Assert.AreEqual(400, focus.PixelHeight);
        Assert.IsTrue(focus.IsFrozen);
        Assert.AreSame(preview, ArtworkLoader.DecodeThumbnailBytes(data, 128));
        var small = ArtworkLoader.DecodeThumbnailBytes(CreateSolidPngBytes(40, 40, Colors.Green), 128)!;
        Assert.AreSame(small, ArtworkLoader.ForFocus(small));
        var builder = new MediaSnapshotBuilder(null!);
        try
        {
            var hung = builder.GetThumbnailReader("hung")!;
            Assert.IsTrue(hung.Wait(0));
            Assert.AreSame(hung, builder.GetThumbnailReader("hung"));
            Assert.IsTrue(builder.GetThumbnailReader("other")!.Wait(0));
            hung.Release();
        }
        finally { builder.DisposeStandaloneLyrics(); }
    }

    [STATestMethod]
    public void Bug757_SpotifyCoverWaitDoesNotLeakAcrossPlayersOrDisconnects()
    {
        var before = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "Spotify.exe", Title = "A",
            Artwork = ArtworkLoader.DecodeThumbnailBytes(CreateSolidPngBytes(40, 40, Colors.Purple)) };
        var next = before with { Title = "B", Artwork = null };
        Assert.IsTrue(AFMediaBar.Components.TaskBarMediaControl.ShouldWaitForSpotifyCover(before, next, false));
        Assert.IsFalse(AFMediaBar.Components.TaskBarMediaControl.ShouldWaitForSpotifyCover(before, next with { SourceId = "msedge" }, true));
        Assert.IsFalse(AFMediaBar.Components.TaskBarMediaControl.ShouldWaitForSpotifyCover(before, MediaSnapshot.Disconnected, true));
        Assert.IsFalse(AFMediaBar.Components.TaskBarMediaControl.ShouldWaitForSpotifyCover(before, before, true));
    }

    private static byte[] CreateSolidPngBytes(int width, int height, Color color)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static RandomAccessStreamReference CreateWinRtThumbnail(byte[] pngBytes, out InMemoryRandomAccessStream backingStream)
    {
        backingStream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(backingStream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(pngBytes);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }

        backingStream.Seek(0);
        return RandomAccessStreamReference.CreateFromStream(backingStream);
    }

    private static int ReadGlobalThumbnailHash()
    {
        using var _ = ExecutionContext.SuppressFlow();
        return Task.Run(() => ArtworkLoader.CurrentThumbnailHash).GetAwaiter().GetResult();
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
                Assert.Fail("Timed out waiting for async artwork completion.");
            Thread.Sleep(5);
        }
    }

    [STATestMethod]
    public void Bug1450_SmtcCompletionObserverSeesTheFinishedReadAndCommittedArtwork()
    {
        var bytes = CreateSolidPngBytes(256, 256, Color.FromRgb(186, 87, 90));
        var thumbnail = CreateWinRtThumbnail(bytes, out var stream);
        var builder = new MediaSnapshotBuilder((_, _, _, _) => Task.FromResult<BitmapImage?>(null), new LyricsService());
        var observed = new TaskCompletionSource<(bool Reading, int Hash)>(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.EnrichmentCompleted += () => observed.TrySetResult((builder.HasInFlightSmtcArtworkRead, ArtworkLoader.CurrentThumbnailHash));
        try
        {
            ArtworkLoader.SetCurrentHash(0);
            _ = builder.UpdateSmtcArtworkAndResolve(false, true, false, true, new object(), thumbnail,
                "chrome.exe", "Song", "Artist", "Album", deferOnline: true);
            var state = observed.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Assert.IsFalse(state.Reading);
            Assert.AreNotEqual(0, state.Hash);
            Assert.AreEqual(ReadGlobalThumbnailHash(), state.Hash);
        }
        finally
        {
            builder.DisposeStandaloneLyrics();
            stream.Dispose();
        }
    }

    [STATestMethod]
    public void Bug725_RedundantLowResSmtcRefreshPreservesCachedOnlineHdArtworkHashAndColors()
    {
        var lowBlueBytes = CreateSolidPngBytes(150, 150, Color.FromRgb(40, 140, 255));
        var hdGreenBytes = CreateSolidPngBytes(300, 300, Color.FromRgb(40, 220, 90));
        var sharpRedBytes = CreateSolidPngBytes(256, 256, Color.FromRgb(235, 65, 65));

        ArtworkLoader.SetCurrentHash(0);
        var (hdGreen, hdGreenHash) = ArtworkLoader.DecodeThumbnailBytes(hdGreenBytes, 0, updateCurrentHash: false, CancellationToken.None);
        Assert.IsNotNull(hdGreen);
        Assert.AreNotEqual(0, hdGreenHash);

        var lowStreamRef = CreateWinRtThumbnail(lowBlueBytes, out var lowStream);
        var sharpStreamRef = CreateWinRtThumbnail(sharpRedBytes, out var sharpStream);
        var onlineCalls = 0;
        var builder = new MediaSnapshotBuilder((title, _, _, _) =>
        {
            if (title != "Song B") return Task.FromResult<BitmapImage?>(null);
            Interlocked.Increment(ref onlineCalls);
            return Task.FromResult<BitmapImage?>(hdGreen);
        }, new LyricsService());

        var notifications = 0;
        builder.EnrichmentCompleted += () => Interlocked.Increment(ref notifications);

        try
        {
            // Step 1: Initial 150x150 SMTC cover finishes, then upgrades to 300x300 online HD cover.
            _ = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: true, sameArtworkIdentity: false, albumTitleChanged: true,
                thumbnailPropertiesToken: new object(), thumbnail: lowStreamRef,
                cacheId: "chrome.exe", enrichmentTitle: "Song B", enrichmentArtist: "Artist B", onlineAlbum: "Album B", deferOnline: true);
            // BUG-1450: the read flag clears before observers run. Wait for the notification itself.
            WaitUntil(() => Volatile.Read(ref notifications) > 0 && !builder.HasInFlightSmtcArtworkRead);
            Assert.AreEqual(1, Volatile.Read(ref notifications));

            _ = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: false, sameArtworkIdentity: true, albumTitleChanged: false,
                thumbnailPropertiesToken: new object(), thumbnail: lowStreamRef,
                cacheId: "chrome.exe", enrichmentTitle: "Song B", enrichmentArtist: "Artist B", onlineAlbum: "Album B");
            WaitUntil(() => Volatile.Read(ref notifications) >= 2);
            Assert.AreEqual(2, Volatile.Read(ref notifications));

            var shownHd = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: false, sameArtworkIdentity: true, albumTitleChanged: false,
                thumbnailPropertiesToken: new object(), thumbnail: lowStreamRef,
                cacheId: "chrome.exe", enrichmentTitle: "Song B", enrichmentArtist: "Artist B", onlineAlbum: "Album B");
            Assert.AreSame(hdGreen, shownHd);
            Assert.AreEqual(1, Volatile.Read(ref onlineCalls));
            Assert.AreEqual(hdGreenHash, ReadGlobalThumbnailHash());
            var greenColor = BitmapHelper.SavedDominantColors[0].Color;
            Assert.IsTrue(greenColor.G > greenColor.B && greenColor.G > greenColor.R, $"Expected green dominant color, got {greenColor}");

            // Step 2 (QA P1): Redundant same-track MediaPropertiesChanged carrying the same 150x150 thumbnail
            // must NOT flash back to 150x150 during in-flight decode, clobber global hash/colors, or churn EnrichmentCompleted.
            var notificationsBeforeRedundant = Volatile.Read(ref notifications);
            builder.SmtcArtworkGate.Wait();
            ImageSource? shownDuringInFlight;
            try
            {
                shownDuringInFlight = builder.UpdateSmtcArtworkAndResolve(
                    loadingShell: false, refreshArtwork: true, sameArtworkIdentity: true, albumTitleChanged: false,
                    thumbnailPropertiesToken: new object(), thumbnail: lowStreamRef,
                    cacheId: "chrome.exe", enrichmentTitle: "Song B", enrichmentArtist: "Artist B", onlineAlbum: "Album B");
                Assert.IsTrue(builder.HasInFlightSmtcArtworkRead);
                Assert.AreSame(hdGreen, shownDuringInFlight, "In-flight redundant SMTC decode must keep cached HD cover.");
            }
            finally
            {
                builder.SmtcArtworkGate.Release();
            }

            WaitUntil(() => !builder.HasInFlightSmtcArtworkRead);
            Assert.AreEqual(hdGreenHash, ReadGlobalThumbnailHash(), "Redundant low-res SMTC decode must not clobber HD global hash.");
            var colorAfterRedundant = BitmapHelper.SavedDominantColors[0].Color;
            Assert.AreEqual(greenColor, colorAfterRedundant, "Redundant low-res SMTC decode must not clobber HD dominant color.");
            Assert.AreEqual(notificationsBeforeRedundant, Volatile.Read(ref notifications), "No redundant EnrichmentCompleted churn expected.");
            Assert.AreEqual(1, Volatile.Read(ref onlineCalls));

            // Step 3: Returning to Track B after Track C (sameArtworkIdentity == false) while Track B's online HD cover
            // is still cached must NOT get stuck on null — LoadSmtcArtworkAsync must still notify and restore HD cleanly.
            var notificationsBeforeChange = Volatile.Read(ref notifications);
            _ = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: true, sameArtworkIdentity: false, albumTitleChanged: true,
                thumbnailPropertiesToken: new object(), thumbnail: sharpStreamRef,
                cacheId: "chrome.exe", enrichmentTitle: "Song C", enrichmentArtist: "Artist C", onlineAlbum: "Album C");
            WaitUntil(() => Volatile.Read(ref notifications) > notificationsBeforeChange && !builder.HasInFlightSmtcArtworkRead);
            Assert.AreEqual(notificationsBeforeChange + 1, Volatile.Read(ref notifications));
            Assert.AreNotEqual(hdGreenHash, ReadGlobalThumbnailHash());

            var notificationsBeforeReturn = Volatile.Read(ref notifications);
            _ = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: true, sameArtworkIdentity: false, albumTitleChanged: true,
                thumbnailPropertiesToken: new object(), thumbnail: lowStreamRef,
                cacheId: "chrome.exe", enrichmentTitle: "Song B", enrichmentArtist: "Artist B", onlineAlbum: "Album B");
            WaitUntil(() => Volatile.Read(ref notifications) > notificationsBeforeReturn && !builder.HasInFlightSmtcArtworkRead);
            Assert.AreEqual(notificationsBeforeReturn + 1, Volatile.Read(ref notifications), "Returning to a track must still notify so cached HD cover displays.");
            var restoredHd = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: false, sameArtworkIdentity: true, albumTitleChanged: false,
                thumbnailPropertiesToken: new object(), thumbnail: lowStreamRef,
                cacheId: "chrome.exe", enrichmentTitle: "Song B", enrichmentArtist: "Artist B", onlineAlbum: "Album B");
            Assert.AreSame(hdGreen, restoredHd);
            Assert.AreEqual(hdGreenHash, ReadGlobalThumbnailHash());

            // Step 4: A delayed sharp (>= 200px) SMTC cover on the same track MUST still override the cached online HD cover.
            var notificationsBeforeSharp = Volatile.Read(ref notifications);
            _ = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: true, sameArtworkIdentity: true, albumTitleChanged: false,
                thumbnailPropertiesToken: new object(), thumbnail: sharpStreamRef,
                cacheId: "chrome.exe", enrichmentTitle: "Song B", enrichmentArtist: "Artist B", onlineAlbum: "Album B");
            WaitUntil(() => Volatile.Read(ref notifications) > notificationsBeforeSharp && !builder.HasInFlightSmtcArtworkRead);
            Assert.AreEqual(notificationsBeforeSharp + 1, Volatile.Read(ref notifications));
            var sharpShown = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: false, sameArtworkIdentity: true, albumTitleChanged: false,
                thumbnailPropertiesToken: new object(), thumbnail: sharpStreamRef,
                cacheId: "chrome.exe", enrichmentTitle: "Song B", enrichmentArtist: "Artist B", onlineAlbum: "Album B");
            Assert.IsNotNull(sharpShown);
            Assert.AreNotSame(hdGreen, sharpShown);
            Assert.AreEqual(ReadGlobalThumbnailHash(), ArtworkLoader.CurrentThumbnailHash);
            var redColor = BitmapHelper.SavedDominantColors[0].Color;
            Assert.IsTrue(redColor.R > redColor.G && redColor.R > redColor.B, $"Expected sharp SMTC red dominant color, got {redColor}");
        }
        finally
        {
            builder.DisposeStandaloneLyrics();
            lowStream.Dispose();
            sharpStream.Dispose();
        }
    }

    [STATestMethod]
    public void Bug725_SameTrackNullThumbnailRefreshDoesNotCancelInFlightSmtcDecode()
    {
        var coverBytes = CreateSolidPngBytes(256, 256, Color.FromRgb(180, 70, 220));
        var coverStreamRef = CreateWinRtThumbnail(coverBytes, out var coverStream);
        var builder = new MediaSnapshotBuilder((_, _, _, _) => Task.FromResult<BitmapImage?>(null), new LyricsService());
        var notifications = 0;
        builder.EnrichmentCompleted += () => Interlocked.Increment(ref notifications);

        try
        {
            builder.SmtcArtworkGate.Wait();
            try
            {
                // Start initial SMTC decode for Song D; hold the gate so it stays in flight.
                _ = builder.UpdateSmtcArtworkAndResolve(
                    loadingShell: false, refreshArtwork: true, sameArtworkIdentity: false, albumTitleChanged: true,
                    thumbnailPropertiesToken: new object(), thumbnail: coverStreamRef,
                    cacheId: "chrome.exe", enrichmentTitle: "Song D", enrichmentArtist: "Artist D", onlineAlbum: "Album D");
                Assert.IsTrue(builder.HasInFlightSmtcArtworkRead);

                // QA P2: A same-track metadata refresh with Thumbnail == null while the decode is in flight
                // must NOT cancel the active decode.
                _ = builder.UpdateSmtcArtworkAndResolve(
                    loadingShell: false, refreshArtwork: true, sameArtworkIdentity: true, albumTitleChanged: false,
                    thumbnailPropertiesToken: new object(), thumbnail: null,
                    cacheId: "chrome.exe", enrichmentTitle: "Song D", enrichmentArtist: "Artist D", onlineAlbum: "Album D");
                Assert.IsTrue(builder.HasInFlightSmtcArtworkRead, "Same-track null-thumbnail refresh must keep in-flight decode alive.");
            }
            finally
            {
                builder.SmtcArtworkGate.Release();
            }

            WaitUntil(() => Volatile.Read(ref notifications) > 0 && !builder.HasInFlightSmtcArtworkRead);
            Assert.AreEqual(1, Volatile.Read(ref notifications));
            var resolved = builder.UpdateSmtcArtworkAndResolve(
                loadingShell: false, refreshArtwork: false, sameArtworkIdentity: true, albumTitleChanged: false,
                thumbnailPropertiesToken: new object(), thumbnail: null,
                cacheId: "chrome.exe", enrichmentTitle: "Song D", enrichmentArtist: "Artist D", onlineAlbum: "Album D");
            Assert.IsInstanceOfType<BitmapImage>(resolved);
            var bmp = (BitmapImage)resolved;
            Assert.AreEqual(256, bmp.PixelWidth);
            Assert.AreEqual(256, bmp.PixelHeight);
        }
        finally
        {
            builder.DisposeStandaloneLyrics();
            coverStream.Dispose();
        }
    }

    [TestMethod]
    public void Bug572_BusyAppleReadDefersVerificationOnceWithoutReplacingTheCommand()
    {
        var reads = new NativeSnapshotReads();
        var owner = new SessionMetadataRead<string>();
        var command = reads.Begin(owner);
        Assert.IsNull(reads.TryBeginSnapshot(owner, refreshMetadata: true, appleTimerPoll: true));
        Assert.IsTrue(reads.IsCurrent(command));
        reads.End(command);
        Assert.IsNotNull(reads.TryBeginSnapshot(owner, refreshMetadata: true, appleTimerPoll: true));

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        Assert.IsNotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.cs"));
        var gate = source[source.IndexOf("var ticket = metadata.IsReading ? null", StringComparison.Ordinal)..];
        gate = gate[..gate.IndexOf("var connection = _catalog.ConnectionVersion", StringComparison.Ordinal)];
        StringAssert.Contains(gate, "verifyArtwork && _appleArtworkRetryAvailable && ReferenceEquals(_snapshotSession, selected)");
        int consumed = gate.IndexOf("_appleArtworkRetryAvailable = false;", StringComparison.Ordinal);
        Assert.IsTrue(consumed > 0 && consumed < gate.IndexOf("_appleArtworkTimer?.Start()", StringComparison.Ordinal));
        Assert.AreEqual(2, source.Split("_appleArtworkRetryAvailable = true;").Length);
    }

    [TestMethod]
    public void Bug566_ArtworkCheckIsOneShotAndCannotSeedStaleMetadata()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        Assert.IsNotNull(root);
        var directory = Path.Combine(root.FullName, "src", "AFMediaBar", "Classes", "Services", "Media");
        var source = File.ReadAllText(Path.Combine(directory, "MediaSessionService.cs"));
        var tick = source[source.IndexOf("private void OnAppleArtworkTick", StringComparison.Ordinal)..
            source.IndexOf("private void OnAppleSnapshotTick", StringComparison.Ordinal)];
        StringAssert.Contains(tick, "_appleArtworkTimer?.Stop()");
        StringAssert.Contains(tick, "appleTimerPoll: true, verifyArtwork: true");
        StringAssert.Contains(source, "artworkTimer.Tick -= OnAppleArtworkTick");
        StringAssert.Contains(source, "NeedsAppleArtworkCheck(_sessionSnapshot, snapshot)");
        StringAssert.Contains(File.ReadAllText(Path.Combine(directory, "MediaSessionService.Metadata.cs")),
            "ShouldRefreshArtworkAfterMetadata(session.Id");
        var refresh = source[source.IndexOf("private async Task RefreshNativeSnapshotAsync", StringComparison.Ordinal)..
            source.IndexOf("private async Task PublishNetEaseReadbackAsync", StringComparison.Ordinal)];
        int check = refresh.IndexOf("!MatchesAppleArtworkReadback(", StringComparison.Ordinal);
        Assert.IsTrue(check > 0 && check < refresh.IndexOf("metadata.SeedFromExternalRead(", StringComparison.Ordinal));
        int empty = refresh.IndexOf("verifyArtwork && properties.Thumbnail is null", StringComparison.Ordinal);
        Assert.IsTrue(empty > 0 && empty < refresh.IndexOf("metadata.SeedFromExternalRead(", StringComparison.Ordinal));
        StringAssert.Contains(refresh, "BuildNativeSnapshot(selected, current, cachedProperties)");
    }

    private sealed class Clock : TimeProvider
    {
        private long _milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _milliseconds;
        public void Advance(long milliseconds) => _milliseconds += milliseconds;
    }

    [STATestMethod]
    public void MissingArtworkRetriesOnTheNextPollAfterCooldownAndSuccessStaysCached()
    {
        var clock = new Clock();
        var cache = new ProviderArtworkCache(clock);
        Assert.IsTrue(cache.TryBeginLoad("A"));
        cache.Record("A", null);
        cache.EndLoad("A");

        for (var tick = 0; tick < 150; tick++)
        {
            Assert.IsNull(cache.Get("A"));
            Assert.IsFalse(cache.TryBeginLoad("A"));
            clock.Advance(100);
        }

        Assert.IsTrue(cache.TryBeginLoad("A"));
        Assert.IsFalse(cache.TryBeginLoad("A"));
        var image = new DrawingImage();
        cache.Record("A", image);
        cache.EndLoad("A");
        clock.Advance(600_000);
        Assert.AreSame(image, cache.Get("A"));
        Assert.IsFalse(cache.TryBeginLoad("A"));
    }

    [TestMethod]
    public void MissesArePerTrackAndDoNotDelayAnInterruptedRequest()
    {
        var clock = new Clock();
        var cache = new ProviderArtworkCache(clock);
        Assert.IsTrue(cache.TryBeginLoad("A"));
        Assert.IsTrue(cache.TryBeginLoad("B"));
        cache.EndLoad("A"); // cancelled on track change
        cache.Record("B", null);
        cache.EndLoad("B");
        Assert.IsTrue(cache.TryBeginLoad("A"));
        cache.EndLoad("A");
        Assert.IsFalse(cache.TryBeginLoad("B"));
        clock.Advance(15_000);
        Assert.IsTrue(cache.TryBeginLoad("B"));
        cache.Record("B", null);
        cache.EndLoad("B");
        clock.Advance(14_999);
        Assert.IsFalse(cache.TryBeginLoad("B"));
        clock.Advance(1);
        Assert.IsTrue(cache.TryBeginLoad("B"));
    }

    [STATestMethod]
    public void LateArtworkCannotReplaceANewerTrackOrPlaybackPosition_Bug111()
    {
        var state = new ProviderSnapshotState();
        var cache = new ProviderArtworkCache();
        var first = MediaSnapshot.Disconnected with { IsConnected = true, Title = "A", Position = 12 };
        var second = first with { Title = "B", Position = 2 };
        var image = new DrawingImage();

        Assert.IsTrue(state.TryCommit(null));
        Assert.IsFalse(state.TryCommit(null));
        Assert.IsTrue(state.TryCommit(first));
        Assert.IsTrue(cache.TryBeginLoad("A"));

        // The callback has validated A. The poll publishes B before the callback can commit.
        var captured = state.Current!;
        Assert.IsTrue(state.TryCommit(second));
        Assert.IsTrue(cache.Record("A", image));
        Assert.IsFalse(state.TryCommit(captured with { Artwork = image }, captured));
        cache.EndLoad("A");
        Assert.AreSame(second, state.Current);
        Assert.IsNull(state.Current!.Artwork);
        Assert.IsNull(cache.Get("B"));
        Assert.AreSame(image, cache.Get("A"));

        // A later poll for the same song must not roll back to the old position either.
        var advanced = second with { Position = 44 };
        Assert.IsTrue(state.TryCommit(advanced));
        Assert.IsFalse(state.TryCommit(second with { Artwork = image }, second));
        Assert.IsTrue(state.TryCommit(advanced with { Artwork = image }, advanced));
        Assert.AreEqual(44d, state.Current!.Position);
        Assert.AreSame(image, state.Current.Artwork);
    }

    [TestMethod]
    public void AllPollingProvidersCaptureBeforeValidationAndCommitConditionally_Bug111()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        Assert.IsNotNull(root);
        var directory = Path.Combine(root.FullName, "src", "AFMediaBar", "Classes", "Services", "Media");
        foreach (var provider in new[] { "AimpMediaProvider", "BodianMusicMediaProvider", "FoobarBeefwebProvider",
                     "KuwoMusicMediaProvider", "LxMusicMediaProvider", "NetEaseMediaProvider" })
        {
            var source = File.ReadAllText(Path.Combine(directory, provider + ".cs"));
            var start = source.IndexOf("private async Task LoadArtworkAsync(", StringComparison.Ordinal);
            var capture = source.IndexOf("var current = _snapshots.Current;", start, StringComparison.Ordinal);
            var validate = source.IndexOf("version == _version", start, StringComparison.Ordinal);
            var end = source.IndexOf("_artworkCache.EndLoad(", start, StringComparison.Ordinal);
            Assert.IsTrue(start < capture && capture < validate && validate < end, provider);
            var callback = source[start..end];
            StringAssert.Contains(callback, "}, current);", provider);
            StringAssert.Contains(source, "_snapshots.TryCommit(snapshot, expected)", provider);
            Assert.IsFalse(callback.Contains("SignalWake(", StringComparison.Ordinal), provider);
        }
    }

    [STATestMethod]
    public void PruningKeepsOnlyTheStillActiveInFlightRequest_Bug111()
    {
        var cache = new ProviderArtworkCache();
        Assert.IsTrue(cache.TryBeginLoad("A"));
        Assert.IsTrue(cache.TryBeginLoad("B"));
        cache.TrimToActive("B");
        Assert.IsFalse(cache.Record("A", null));
        Assert.IsTrue(cache.Record("B", new DrawingImage()));
        cache.EndLoad("A");
        cache.EndLoad("B");
        Assert.AreEqual(1, cache.Count);
        Assert.IsNotNull(cache.Get("B"));
        Assert.IsTrue(cache.TryBeginLoad("A"), "An obsolete miss must not postpone a new request.");
        cache.EndLoad("A");
    }

    [STATestMethod]
    public void IdlePruningKeepsOnlyActiveEntryAndDoesNotForgetAnInFlightRequest()
    {
        var cache = new ProviderArtworkCache();
        for (int i = 0; i < 6; i++)
            cache.Record(i.ToString(), new DrawingImage());
        Assert.AreEqual(4, cache.Count);
        Assert.IsNull(cache.Get("1"));
        cache.TrimToActive("3");
        Assert.AreEqual(1, cache.Count);
        Assert.IsNotNull(cache.Get("3"));
        Assert.IsNull(cache.Get("5"));

        Assert.IsTrue(cache.TryBeginLoad("pending"));
        cache.Clear();
        Assert.AreEqual(0, cache.Count);
        Assert.IsFalse(cache.TryBeginLoad("pending"));
        cache.Record("pending", new DrawingImage());
        Assert.AreEqual(0, cache.Count, "BUG-111: an image finishing after DisplayOff cannot repopulate the cleared cache.");
        cache.EndLoad("pending");
        Assert.IsTrue(cache.TryBeginLoad("pending"));
    }
}
