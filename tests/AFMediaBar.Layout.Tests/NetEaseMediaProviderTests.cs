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
    public void AnUnrelatedLocalSampleCannotSupplyPlayingStateOrClockToTheNativeRecording()
    {
        var system = MediaSnapshot.Disconnected with { Title = "Song", Artist = "One / Two" };
        Assert.IsTrue(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Artist = "One,Two" }));
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Title = "Song Two" }));
        Assert.IsFalse(NetEaseMediaProvider.MatchesSystemRecording(system, system with { Artist = "Another singer" }));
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
