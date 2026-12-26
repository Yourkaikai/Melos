using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>模拟经典 iTunes 自动化对象，无须打开播放器。 / Checks classic iTunes automation without touching a player.</summary>
[TestClass, DoNotParallelize]
public sealed class ITunesMediaProviderTests
{
    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int RegisterActiveObject([MarshalAs(UnmanagedType.IUnknown)] object instance, in Guid clsid,
        uint flags, out uint cookie);

    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int RevokeActiveObject(uint cookie, IntPtr reserved);

    [STATestMethod]
    public void Bug688_RegisteredRunningObjectWorksWithoutAProgIdOrClassRegistryEntry()
    {
        var clsid = Guid.NewGuid();
        using var process = Process.GetCurrentProcess();
        var player = new Player();
        Marshal.ThrowExceptionForHR(RegisterActiveObject(player, in clsid, 0, out var cookie));
        try
        {
            Assert.IsTrue(ITunesAutomation.WithPlayer(process, clsid, () => true, (app, instance) =>
            {
                var song = ITunesAutomation.Read(app, instance, null, () => true);
                Assert.AreEqual("Song", song?.Title);
                StringAssert.StartsWith(song!.ITunesRecordingId!, $"{process.Id}/{process.StartTime.ToFileTimeUtc()}/");
                return true;
            }));
        }
        finally { Marshal.ThrowExceptionForHR(RevokeActiveObject(cookie, IntPtr.Zero)); }
    }

    [STATestMethod]
    public void Bug688_EmptySystemBridgesCannotHideTheDesktopSongOrReplaceNativeMetadata()
    {
        using var provider = new ITunesMediaProvider((_, _) => false, TimeSpan.FromSeconds(1));
        var empty = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "iTunes.SMTC.exe" };
        var song = Read(new Player());
        foreach (var unique in new[] { true, false })
        {
            MediaSnapshot? Match(MediaSnapshot baseline, MediaSnapshot candidate) =>
                MediaSessionService.ResolveMatchedProviderSnapshot(baseline, provider, unique, candidate);
            Assert.AreSame(song, Match(empty, song));
            Assert.IsNull(Match(empty with { Title = "Native" }, song));
            Assert.IsNull(Match(empty with { SourceId = "AppleMusic.exe" }, song));
            Assert.IsNull(Match(empty, song with { ITunesRecordingId = null }));
        }
    }

    [STATestMethod]
    public async Task Bug688_DiagnosticsDistinguishMissingRegistrationPermissionsAndAnEmptyTrack()
    {
        var player = new Player { CurrentTrack = null };
        Exception? error = new COMException("private", unchecked((int)0x80040154));
        using var provider = new ITunesMediaProvider((_, action) =>
            error is not null ? throw error : action(player, "test"), TimeSpan.FromSeconds(2));
        await provider.PollAsync();
        Assert.AreEqual("itunes.notRegistered", provider.BridgeStatus);
        error = new System.Reflection.TargetInvocationException(
            new COMException("private", unchecked((int)0x8002801D)));
        await provider.PollAsync();
        Assert.AreEqual("itunes.typeLibraryMissing", provider.BridgeStatus);
        error = new UnauthorizedAccessException("private");
        await provider.PollAsync();
        Assert.AreEqual("itunes.accessDenied", provider.BridgeStatus);
        error = null;
        await provider.PollAsync();
        Assert.AreEqual("itunes.noTrack", provider.BridgeStatus);
        player.CurrentTrack = new();
        await provider.PollAsync();
        Assert.AreEqual("itunes.connected", provider.BridgeStatus);
    }

    [TestMethod]
    public void Bug688_MissingOptionalFieldsKeepTheTitleAndUseTheSecondsClock()
    {
        var app = new
        {
            CurrentTrack = new { Name = "Song", TrackID = DBNull.Value, Duration = 200 },
            PlayerPositionMS = DBNull.Value, PlayerPosition = 17
        };
        var song = ITunesAutomation.Read(app, "test", null, () => true);
        Assert.AreEqual("Song", song?.Title);
        Assert.AreEqual(17d, song!.Position);
        Assert.IsTrue(song.CanSeek);
        Assert.IsFalse(song.IsPlaying);
    }

    private sealed class Art
    {
        public int Format => 2;
        public int Calls { get; private set; }
        public string? FileName { get; private set; }
        public Action? OnSave { get; set; }
        public void SaveArtworkToFile(string path)
        {
            FileName = path;
            Calls++;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96,
                PixelFormats.Bgra32, null, new byte[] { 30, 90, 180, 255 }, 4)));
            using var file = File.Create(path);
            encoder.Save(file);
            OnSave?.Invoke();
        }
    }

    private sealed class ArtCollection(Art art)
    {
        public int Count => 1;
        public Art this[int index] => index == 1 ? art : throw new IndexOutOfRangeException();
    }

    private sealed record Track(int TrackDatabaseID = 10, string Name = "  Song  ", string Artist = "Artist",
        string Album = "Studio", int Duration = 215, ArtCollection? Artwork = null)
    {
        public int PlaylistID => 5;
        public int TrackID => 20;
    }

    private sealed class Playlist
    {
        public bool Shuffle { get; set; }
        public int SongRepeat { get; set; }
    }

    private class Player
    {
        public Track? CurrentTrack { get; set; } = new();
        public int PlayerState { get; set; } = 1;
        public int PlayerPosition { get; set; } = 3;
        public Playlist CurrentPlaylist { get; } = new();
        public bool CanRepeat { get; set; } = true;
        public bool CanShuffle { get; set; } = true;
        public bool CanSetShuffle(Playlist list) => CanShuffle && list == CurrentPlaylist;
        public bool CanSetSongRepeat(Playlist list) => CanRepeat && list == CurrentPlaylist;
        public List<string> Calls { get; } = [];
        public void Play() => Calls.Add(nameof(Play));
        public void Pause() => Calls.Add(nameof(Pause));
        public void PlayPause() => Calls.Add(nameof(PlayPause));
        public void PreviousTrack() => Calls.Add(nameof(PreviousTrack));
        public void NextTrack() => Calls.Add(nameof(NextTrack));
    }

    private sealed class ModernPlayer : Player
    {
        public int PlayerPositionMS { get; set; } = 12345;
    }

    private static MediaSnapshot Read(Player player, MediaSnapshot? prior = null) =>
        ITunesAutomation.Read(player, "pid/start", prior, () => true)!;

    [STATestMethod]
    public void LocalCoverIsFrozenReusedAndDeletedEvenOnReadFailure()
    {
        var art = new Art();
        var player = new ModernPlayer { CurrentTrack = new(Artwork: new(art)) };
        var first = Read(player);
        Assert.AreEqual("iTunes.exe", first.SourceId);
        Assert.AreEqual("Song", first.Title);
        Assert.AreEqual("Artist", first.Artist);
        Assert.AreEqual("Studio", first.LyricsAlbum);
        Assert.IsTrue(first.IsPlaying && first.CanSeek && first.CanPlayPause && first.CanSkipPrevious && first.CanSkipNext);
        Assert.AreEqual(12.345, first.Position, 0.0001);
        Assert.AreEqual(215d, first.Duration);
        Assert.IsTrue(first.Artwork?.IsFrozen);
        Assert.IsFalse(File.Exists(art.FileName));
        Assert.AreSame(first.Artwork, Read(player, first).Artwork);
        Assert.AreEqual(1, art.Calls);
        art.OnSave = () => throw new IOException();
        player.CurrentTrack = new(11, Artwork: new(art));
        Assert.IsNull(Read(player, first).Artwork);
        Assert.IsFalse(File.Exists(art.FileName));
        Assert.AreEqual(2, art.Calls);
    }

    [STATestMethod]
    public void LateArtworkCanReplaceAMissingCoverWithoutTouchingTheActiveSessionHash()
    {
        var player = new Player();
        var initial = Read(player);
        Assert.IsNull(initial.Artwork);
        var art = new Art();
        player.CurrentTrack = new(Artwork: new(art));
        Assert.IsNull(Read(player, initial).Artwork);
        var hash = Classes.Utils.ArtworkLoader.CurrentThumbnailHash;
        var updated = ITunesAutomation.Read(player, "pid/start", initial, () => true, retryCover: true);
        Assert.IsNotNull(updated?.Artwork);
        Assert.AreEqual(hash, Classes.Utils.ArtworkLoader.CurrentThumbnailHash);
        Assert.AreEqual(1, art.Calls);
        Assert.IsFalse(File.Exists(art.FileName));
    }

    [STATestMethod]
    public void TrackChangeDuringArtworkExportDropsTheMixedRead()
    {
        var art = new Art();
        var player = new Player { CurrentTrack = new(Artwork: new(art)) };
        art.OnSave = () => player.CurrentTrack = new(11, Album: "Live");
        Assert.IsNull(Read(player));
        Assert.IsFalse(File.Exists(art.FileName));
    }

    [TestMethod]
    public void OlderVersionsReportSecondsAndStationsNeverExposeAnInvalidSeek()
    {
        var player = new Player { PlayerState = 0 };
        var track = Read(player);
        Assert.IsFalse(track.IsPlaying);
        Assert.AreEqual(3d, track.Position);
        Assert.IsTrue(ITunesAutomation.Seek(player, "pid/start", track, 12.6, () => true));
        Assert.AreEqual(13, player.PlayerPosition);
        player.CurrentTrack = new(Duration: 0);
        Assert.IsFalse(Read(player).CanSeek);
        player.CurrentTrack = new(Name: " ");
        Assert.IsNull(Read(player));
        player.CurrentTrack = null;
        Assert.IsNull(Read(player));
    }

    [TestMethod]
    public void SeekGuardsProcessRecordingAndLatestRequestThenReadsPlayerClock()
    {
        var player = new ModernPlayer();
        var track = Read(player);
        bool Seek(double value, string instance = "pid/start", bool latest = true) =>
            ITunesAutomation.Seek(player, instance, track, value, () => latest);
        Assert.IsFalse(Seek(double.NaN));
        Assert.IsFalse(Seek(-1));
        Assert.IsFalse(Seek(300));
        Assert.IsFalse(Seek(10, "pid/restart"));
        Assert.IsFalse(Seek(10, latest: false));
        player.CurrentTrack = new(11);
        Assert.AreNotEqual(PlaybackIdentity.From(track), PlaybackIdentity.From(Read(player)));
        Assert.IsFalse(PanelSeekConfirmation.SameTrack(track, Read(player)));
        Assert.IsFalse(Seek(10));
        player.CurrentTrack = new(Album: "Live");
        Assert.IsFalse(Seek(10));
        Assert.AreEqual(12345, player.PlayerPositionMS);
        player.CurrentTrack = new();
        Assert.IsTrue(Seek(51.888));
        Assert.AreEqual(51888, player.PlayerPositionMS);
        Assert.AreEqual(51.888, Read(player).Position, 0.0001);
    }

    [TestMethod]
    public void PlaylistModeUsesOnlySupportedSetters()
    {
        var player = new Player();
        bool Cycle(bool selected = true) => ITunesAutomation.CycleMode(player, "pid/start", Read(player), () => selected);
        Assert.IsFalse(Cycle(false));
        Assert.AreEqual(MediaRepeatMode.Off, Read(player).RepeatMode);
        foreach (var next in new[] { MediaRepeatMode.All, MediaRepeatMode.One, MediaRepeatMode.Shuffle, MediaRepeatMode.Off })
        {
            Assert.IsTrue(Cycle());
            Assert.AreEqual(next, Read(player).RepeatMode);
        }
        player.CanRepeat = false;
        Assert.IsTrue(Cycle());
        Assert.IsTrue(player.CurrentPlaylist.Shuffle);
        player.CanShuffle = false;
        Assert.IsFalse(Cycle());
        Assert.IsFalse(Read(player).CanChangeRepeat);
        Assert.IsTrue(MediaRepeatAvailability.ShouldHideWhenUnavailable("iTunes.exe"));
    }

    [STATestMethod]
    public async Task RegisteredProviderControlsDesktopAndRetiresWhenWindowsHasASong()
    {
        var player = new ModernPlayer();
        var instance = "one";
        using var provider = new ITunesMediaProvider((_, action) => action(player, instance), TimeSpan.FromSeconds(2));
        MediaSnapshot? track = null;
        provider.SnapshotChanged += (_, value) => track = value;
        var session = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "iTunes.SMTC.exe" };
        provider.UpdateSessionSnapshot(session);
        await provider.PollAsync();
        Assert.IsNotNull(track);
        Assert.IsFalse(provider.CanHandle("AppleMusic.exe"));
        Assert.IsTrue(provider.CanHandle("iTunes.exe"));
        foreach (var command in Enum.GetValues<MediaTransportCommand>())
            Assert.IsTrue(await provider.TryExecuteCommandAsync(command));
        CollectionAssert.AreEqual(new[] { "Play", "Pause", "PlayPause", "PreviousTrack", "NextTrack" }, player.Calls);
        Assert.IsTrue(await provider.TrySeekAsync(track, 81.1));
        Assert.IsTrue(await provider.TryCycleRepeatModeAsync());
        await provider.PollAsync();
        Assert.AreEqual(81.1, track.Position, 0.0001);
        Assert.AreEqual(MediaRepeatMode.All, track.RepeatMode);
        instance = "reopened";
        Assert.IsFalse(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
        await provider.PollAsync();
        Assert.IsFalse(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next, () => false));
        provider.UpdateSessionSnapshot(session with { Title = "Song" });
        await provider.PollAsync();
        Assert.IsNull(track);
        Assert.IsFalse(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
        Assert.AreEqual(5, player.Calls.Count);
        provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected);
        await provider.PollAsync();
        Assert.IsNotNull(track);
        player.CurrentTrack = null;
        await provider.PollAsync();
        await provider.PollAsync();
        Assert.IsNull(track);
    }

    [TestMethod]
    public void Bug908_ActivationRequiresTheSameWindowAndALiveRequestAtDispatch()
    {
        bool valid = true;
        Assert.IsTrue(ITunesAutomation.CanUseLocalServer(() => valid, () => 42, () => true));
        Assert.IsFalse(ITunesAutomation.CanUseLocalServer(() => valid, () => 0, () => true));
        Assert.IsFalse(ITunesAutomation.CanUseLocalServer(() => valid, () => 42, () => false));
        int handle = 42;
        Assert.IsFalse(ITunesAutomation.CanUseLocalServer(() => valid, () => handle++, () => true));
        Assert.IsFalse(ITunesAutomation.CanUseLocalServer(() => valid, () => 42, () => { valid = false; return true; }));
        Assert.IsFalse(ITunesAutomation.CanUseLocalServer(() => valid, () => throw new InvalidOperationException(), () => true));
    }

    [STATestMethod]
    public async Task DisplayOffRetiresPendingReadAndResumesOnWake()
    {
        var player = new Player();
        using var entered = new ManualResetEventSlim();
        using var leave = new ManualResetEventSlim();
        int activations = 0;
        using var provider = new ITunesMediaProvider((valid, action) =>
        {
            entered.Set();
            if (!leave.Wait(3000) || !ITunesAutomation.CanUseLocalServer(valid, () => 42, () => true)) return false;
            Interlocked.Increment(ref activations);
            return action(player, "session");
        }, TimeSpan.FromSeconds(2));
        MediaSnapshot? track = null;
        provider.SnapshotChanged += (_, value) => track = value;
        var pending = provider.PollAsync();
        try
        {
            Assert.IsTrue(entered.Wait(1000));
            provider.Prune(MemoryPruneLevel.DisplayOff);
            provider.Prune(MemoryPruneLevel.None);
        }
        finally { leave.Set(); }
        await pending;
        Assert.IsNull(track);
        Assert.AreEqual(0, activations);
        await provider.PollAsync();
        Assert.IsNotNull(track);
        Assert.AreEqual(1, activations);
    }

    [STATestMethod]
    public async Task Bug908_ChangingSourceDuringDiscoveryRetiresActivation()
    {
        var player = new Player();
        bool selected = true;
        bool reading = true;
        int activations = 0;
        using var provider = new ITunesMediaProvider((valid, action) =>
        {
            if (reading) return action(player, "session");
            selected = false;
            if (!ITunesAutomation.CanUseLocalServer(valid, () => 42, () => true)) return false;
            activations++;
            return action(player, "session");
        }, TimeSpan.FromSeconds(2));
        await provider.PollAsync();
        reading = false;
        Assert.IsFalse(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next, () => selected));
        Assert.IsFalse(selected);
        Assert.AreEqual(0, activations);
        Assert.AreEqual(0, player.Calls.Count);
    }

    [STATestMethod]
    public async Task BlockedAutomationTimesOutWithoutQueuingWorkersOrSendingLateClicks()
    {
        int calls = 0, lateActivations = 0;
        var player = new Player();
        using var leave = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        using var provider = new ITunesMediaProvider((valid, action) =>
        {
            if (Interlocked.Increment(ref calls) == 1) return action(player, "session");
            try
            {
                if (!leave.Wait(3000) || !ITunesAutomation.CanUseLocalServer(valid, () => 42, () => true)) return false;
                Interlocked.Increment(ref lateActivations);
                return action(player, "session");
            }
            finally { done.Set(); }
        }, TimeSpan.FromMilliseconds(250));
        await provider.PollAsync();
        try
        {
            Assert.IsFalse(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
            await provider.PollAsync();
            await provider.PollAsync();
            Assert.AreEqual(2, calls);
        }
        finally { leave.Set(); }
        Assert.IsTrue(done.Wait(1500));
        Assert.AreEqual(0, lateActivations);
        Assert.AreEqual(0, player.Calls.Count);
    }
}
