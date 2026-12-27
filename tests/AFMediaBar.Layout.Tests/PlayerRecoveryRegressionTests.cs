using System.Net;
using System.Net.Http;
using System.Reflection;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PlayerRecoveryRegressionTests
{
    private sealed class Clock : TimeProvider
    {
        public long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    [TestMethod]
    public async Task Bug972_QQCommandsAndSessionActivityCancelOnlyTheOldFailureWindow()
    {
        int scans = 0;
        var clock = new Clock();
        var song = MediaSnapshot.Disconnected with { SourceId = QQMusicPlaybackMonitor.SourceId,
            Title = "Song", Artist = "Artist", IsConnected = true };
        using var monitor = new QQMusicPlaybackMonitor(() =>
        {
            scans++;
            return Task.FromResult<QQMusicPlaybackMonitor.Sample?>(null);
        }, clock);
        object first = new();
        monitor.Select(first, song);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = monitor.GetType();
        int Version(string key) => (int)type.GetField(key, flags)!.GetValue(monitor)!;
        var delay = type.GetMethod("DelayRetry", flags)!;
        foreach (var resume in new Action[] { monitor.Invalidate, monitor.ResumeAfterActivity,
            () => monitor.Select(first, song with { Title = "New song" }), () => monitor.Select(new object(), song) })
        {
            int generation = Version("_generation"), activity = Version("_activityVersion");
            for (int i = 0; i < 6; i++) delay.Invoke(monitor, [generation, activity, "test"]);
            int before = scans;
            clock.Milliseconds += 10_000;
            await monitor.RefreshAsync();
            Assert.AreEqual(before, scans);
            resume();
            delay.Invoke(monitor, [generation, activity, "late"]);
            await monitor.RefreshAsync();
            Assert.AreEqual(before + 1, scans);
        }
    }

    private sealed class LocalApi : HttpMessageHandler
    {
        public bool Available;
        public bool FailWrite;
        private bool _collected;
        public string Status = "playing";
        public int Reads, Writes;
        public readonly TaskCompletionSource<bool> Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/collect")
            {
                Interlocked.Increment(ref Writes);
                Entered.TrySetResult(true);
                await Release.Task.WaitAsync(token);
                if (!FailWrite) _collected = true;
                return new(FailWrite ? HttpStatusCode.InternalServerError : HttpStatusCode.OK);
            }
            Interlocked.Increment(ref Reads);
            if (!Available) throw new HttpRequestException("Not listening");
            var state = _collected ? "true" : "false";
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"status":"{{Status}}","name":"Song","singer":"ARTIST","duration":180,"collect":{{state}}}""")
            };
        }
    }

    [TestMethod]
    public async Task Bug1090_LxClickBypassesReadCooldownAndFailedWriteDoesNotBlockRefresh()
    {
        var song = MediaSnapshot.Disconnected with { SourceId = LxMusicMediaProvider.LxMusicSourceId,
            Title = "Song", Artist = "Artist", Duration = 180, IsConnected = true };
        var api = new LocalApi { FailWrite = true, Status = "Playing" };
        api.Release.SetResult(true);
        using var client = new HttpClient(api) { BaseAddress = new Uri("http://127.0.0.1/") };
        var favorite = new LxMusicFavorite.Client(client, () => true, new Clock());
        Task<bool?> Apply(bool? liked = null) => favorite.ApplyAsync(song, liked, default);
        Assert.IsNull(await Apply());
        api.Available = true;
        Assert.IsNull(await Apply());
        Assert.AreEqual(1, api.Reads);
        Assert.IsNull(await Apply(true));
        Assert.AreEqual(1, api.Writes);
        api.Status = "PAUSED";
        Assert.AreEqual(false, await Apply());
        Assert.AreEqual(3, api.Reads);
        api.FailWrite = false;
        Assert.AreEqual(true, await Apply(true));
        Assert.AreEqual(2, api.Writes);
        api.Status = "STOPPED";
        Assert.IsNull(await Apply(false));
        Assert.AreEqual(2, api.Writes);
    }

    [TestMethod]
    public async Task Bug973_LxChecksProcessAndBacksOffThenSerializesVerifiedWrites()
    {
        var song = MediaSnapshot.Disconnected with { SourceId = LxMusicMediaProvider.LxMusicSourceId,
            Title = "SONG", Artist = "Artist", Duration = 180, IsConnected = true };
        bool running = false;
        var clock = new Clock();
        var api = new LocalApi();
        using var client = new HttpClient(api) { BaseAddress = new Uri("http://127.0.0.1/") };
        var favorite = new LxMusicFavorite.Client(client, () => running, clock);
        Task<bool?> Apply(bool? liked = null) => favorite.ApplyAsync(song, liked, default);
        Assert.IsNull(await Apply());
        Assert.AreEqual(0, api.Reads);
        running = true;
        Assert.IsNull(await Apply());
        clock.Milliseconds += 9999;
        Assert.IsNull(await Apply());
        Assert.AreEqual(1, api.Reads);
        clock.Milliseconds++;
        api.Available = true;
        Assert.AreEqual(false, await Apply());
        var first = Apply(true);
        await api.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        try
        {
            Assert.IsNull(await Apply());
            var second = Apply(true);
            Assert.IsFalse(second.IsCompleted);
            api.Release.TrySetResult(true);
            Assert.AreEqual(true, await first);
            Assert.AreEqual(true, await second);
            Assert.AreEqual(1, api.Writes);
        }
        finally { api.Release.TrySetResult(true); }
    }
}
