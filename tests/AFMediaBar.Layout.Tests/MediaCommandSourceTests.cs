using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>切换来源时丢弃未派发的旧操作。 / Queued playback controls belong to one selection.</summary>
[TestClass]
[DoNotParallelize]
public sealed class MediaCommandSourceTests
{
    private sealed class Player : IControllableMediaSourceProvider
    {
        public string PrimarySourceId => "synthetic-player";
        public string ProviderKey => "provider:synthetic";
        public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged { add { } remove { } }
        public bool CanHandle(string id) => id == PrimarySourceId;
        public void Start() { }
        public void Dispose() { }
        public void UpdateSessionSnapshot(MediaSnapshot current) { }

        public List<string> Calls { get; } = [];
        public TaskCompletionSource<bool> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private Task<bool> Dispatch(string command)
        {
            Calls.Add(command);
            return Calls.Count == 1 ? First.Task : Task.FromResult(true);
        }

        public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default) =>
            Dispatch(command.ToString());

        public Task<bool> TryCycleRepeatModeAsync(CancellationToken cancellationToken = default) => Dispatch("Repeat");

        public Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null,
            CancellationToken cancellationToken = default) => Dispatch($"seek:{positionSeconds}");
    }

    [STATestMethod]
    [DataRow("pause", "switch")]
    [DataRow("next", "switch")]
    [DataRow("repeat", "switch")]
    [DataRow("pause", "disconnect")]
    [DataRow("next", "disconnect")]
    [DataRow("repeat", "disconnect")]
    [DataRow("pause", "same-source")]
    [DataRow("next", "same-source")]
    [DataRow("repeat", "same-source")]
    public async Task Bug245_QueuedCommandsCannotReviveWhenAPlayerReturns(string action, string change)
        => await RunDelayedCommandAsync(action, change);

    [STATestMethod]
    [DataRow(360, "switch")]
    [DataRow(-360, "switch")]
    [DataRow(360, "disconnect")]
    [DataRow(-360, "disconnect")]
    [DataRow(360, "same-source")]
    [DataRow(-360, "same-source")]
    public async Task Bug254_MultiStepWheelCannotCrossASelectionBoundary(int delta, string change)
    {
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings { Interaction = GlobalInteractionSettings.Default });
            await RunDelayedCommandAsync("wheel", change, delta);
        }
        finally { SettingsManager.Replace(previous); }
    }

    [STATestMethod]
    [DataRow("return")]
    [DataRow("fail")]
    [DataRow("throw")]
    public Task Bug719_OnlyDispatchedSeeksNotifyAndAlwaysFinish(string outcome) =>
        RunDelayedCommandAsync("seek", outcome);

    private static async Task CheckSeekDispatchAsync(MediaSessionService service, Player player, string outcome)
    {
        var events = new List<bool>();
        service.SeekDispatchChanged += events.Add;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await service.SeekWithReadbackAsync(0, cancellation: cancelled.Token);
        Assert.AreEqual(0, events.Count);

        var first = service.SeekWithReadbackAsync(0);
        var skipped = service.SeekWithReadbackAsync(30);
        var latest = service.SeekWithReadbackAsync(1);
        CollectionAssert.AreEqual(new[] { true }, events);
        if (outcome == "throw")
        {
            player.First.SetException(new InvalidOperationException("Test player"));
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => first);
        }
        else
        {
            player.First.SetResult(outcome == "return");
            Assert.AreEqual(SeekDispatchResult.Failed, await first, "The newer preview must win.");
        }
        Assert.AreEqual(SeekDispatchResult.Failed, await skipped);
        Assert.AreEqual(SeekDispatchResult.PendingAsync, await latest);
        CollectionAssert.AreEqual(new[] { "seek:0", "seek:1" }, player.Calls);
        CollectionAssert.AreEqual(new[] { true, false, true, false }, events);
    }

    private static async Task RunDelayedCommandAsync(string action, string change, int delta = 0)
    {
        // Use the production queues and publishing method without starting a system catalog, player, or WPF app.
        using var catalog = new MediaSessionCatalog();
        catalog.Dispose();
        using var modeGate = new SemaphoreSlim(1, 1);
        var service = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Set(string name, object value) => typeof(MediaSessionService).GetField(name, flags)!.SetValue(service, value);
        var player = new Player();
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = player.PrimarySourceId, Title = "Song", IsPlaying = true,
            CanSeek = action == "seek", Duration = 240, CanPlayPause = true, CanSkipNext = true, CanSkipPrevious = true, CanChangeRepeat = true, RepeatMode = MediaRepeatMode.All
        };
        var confirmation = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        Set("_catalog", catalog);
        Set("_selection", RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionSelectionService)));
        Set("_sourceProviders", new IMediaSourceProvider[] { player });
        Set("_sourceSnapshots", new Dictionary<IMediaSourceProvider, MediaSnapshot?> { [player] = track });
        Set("_sessionSnapshot", MediaSnapshot.Disconnected);
        Set("_lastResolvedSnapshot", MediaSnapshot.Disconnected);
        Set("_sharedLyrics", new SharedLyricsPlayback());
        Set("_nativeModeAccess", modeGate);
        Set("_transportCommands", new PanelAudioCommandQueue());
        Set("_seekRequests", new MediaSeekCoordinator());
        Set("_playbackExpectation", new MediaPlaybackExpectation());
        Set("_playbackConfirmationTimer", confirmation);
        Set("_qqOwner", new QQMusicProcessRecovery());
        foreach (var timer in new[] { "_appleSnapshotTimer", "_kugouTimelineTimer", "_foobarTimelineTimer" })
            Set(timer, new DispatcherTimer());

        var publish = typeof(MediaSessionService).GetMethod("PreparePublishDisplayLocked", flags)!;
        void Show(MediaSnapshot snapshot) => publish.Invoke(service, [snapshot]);
        try
        {
            Show(track);
            if (action == "seek")
            {
                await CheckSeekDispatchAsync(service, player, change);
                return;
            }
            Task<WheelTooltipResult?>? wheel = action == "wheel"
                ? new GlobalInteractionRouter(service, null!).ExecuteWheelAsync(delta, true, false, false)
                : null;
            Task first = wheel is not null
                ? wheel
                : action == "repeat" ? service.CycleRepeatModeAsync() : service.SkipNextAsync();
            Task second = action switch
            {
                "wheel" => Task.CompletedTask,
                "pause" => service.SetPlaybackAsync(false),
                "repeat" => service.CycleRepeatModeAsync(),
                _ => service.SkipNextAsync()
            };
            Assert.AreEqual(1, player.Calls.Count);
            if (change == "switch") Show(track with { SourceId = "other-player" });
            if (change == "disconnect") Show(MediaSnapshot.Disconnected);
            Show(track with { Title = "Next song" });
            player.First.SetResult(true);
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(3));
            var expectedCalls = change == "same-source" ? (wheel is null ? 2 : 3) : 1;
            Assert.AreEqual(expectedCalls, player.Calls.Count);
            if (wheel is not null)
            {
                Assert.AreEqual(change == "same-source", (await wheel).HasValue);
                Assert.IsTrue(player.Calls.All(command => command == (delta > 0 ? "Previous" : "Next")));
            }
            if (action == "pause")
                Assert.AreEqual(change == "same-source", await (Task<bool>)second);
            Assert.AreEqual(0, catalog.ConnectionVersion);
        }
        finally { confirmation.Stop(); }
    }
}
