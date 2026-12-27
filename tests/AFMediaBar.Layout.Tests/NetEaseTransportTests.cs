using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Foundation;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NetEaseTransportTests
{
    [TestMethod]
    [DataRow("caught up")]
    [DataRow("expired")]
    [DataRow("returned")]
    [DataRow("system")]
    [DataRow("disconnected")]
    public void Bug619_StandaloneMustRetireTheOriginalCommandReadback(string reason)
    {
        long command = Stopwatch.GetTimestamp();
        var observed = DateTimeOffset.UtcNow;
        var old = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = NetEaseMediaProvider.MemoryPlayerSourceId, Title = "A", IsPlaying = true
        };
        var native = old with { SourceId = "cloudmusic.exe", Title = "B", IsPlaying = false };
        MediaSessionService.NetEaseReadback? pending = new(native, observed, command, 4);
        var tick = command + Stopwatch.Frequency / 2;
        var shown = MediaSessionService.ApplyNetEaseReadback(old, ref pending, 4, tick);
        Assert.AreEqual("B", shown.Title);
        Assert.IsFalse(shown.IsPlaying);
        var next = reason switch
        {
            "caught up" => shown,
            "disconnected" => old with { IsConnected = false },
            "system" => native,
            _ => old
        };
        if (reason == "expired") tick += 2 * Stopwatch.Frequency;
        Assert.AreSame(next, MediaSessionService.ApplyNetEaseReadback(next, ref pending, reason == "returned" ? 6 : 4, tick));
        Assert.IsNull(pending);
        Assert.AreSame(old, MediaSessionService.ApplyNetEaseReadback(old, ref pending, 4, tick));
    }

    [TestMethod]
    public void Bug619_TemporaryPauseEndsWhenThePlayerCatchesUpOrTheOriginalDeadlinePasses()
    {
        var observed = DateTimeOffset.UtcNow;
        var playing = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = NetEaseMediaProvider.MemoryPlayerSourceId, Title = "A", IsPlaying = true,
            Position = 10, Duration = 200, TimelineUpdatedAt = observed.AddSeconds(-1), NetEaseRecordingId = "live"
        };
        var paused = playing with { SourceId = "cloudmusic.exe", IsPlaying = false, Position = 0 };
        MediaSessionService.NetEaseReadback? pending = new(paused, observed, 0, 1);
        var frozen = MediaSessionService.ApplyNetEaseReadback(playing, ref pending, 1, Stopwatch.Frequency);
        Assert.IsFalse(frozen.IsPlaying);
        Assert.AreEqual("live", frozen.NetEaseRecordingId);
        Assert.AreEqual(11, frozen.Position);
        Assert.AreSame(frozen, MediaSessionService.ApplyNetEaseReadback(frozen, ref pending, 1, Stopwatch.Frequency));
        Assert.AreSame(playing, MediaSessionService.ApplyNetEaseReadback(playing, ref pending, 1, Stopwatch.Frequency));

        pending = new(paused, observed, 0, 1);
        for (var ms = 233; ms < 3000; ms += 233)
        {
            var sample = MediaSessionService.ApplyNetEaseReadback(playing, ref pending, 1, Stopwatch.Frequency * ms / 1000);
            Assert.AreEqual(ms >= 2500, sample.IsPlaying, $"elapsed={ms} ms");
        }
    }

    [TestMethod]
    public void Bug619_PassiveProviderUpdatesCannotCreateOrRefreshNativeSessions()
    {
        var service = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "src/AFMediaBar/Classes/Services/Media/MediaSessionService.cs"));
        Assert.IsFalse(service.Contains("NativeMediaTransport.FindCurrentAsync(", StringComparison.Ordinal));
        var build = service[service.IndexOf("private bool BuildNativeSnapshot(", StringComparison.Ordinal)..
            service.IndexOf("private void RefreshSnapshot(IReadOnlyList", StringComparison.Ordinal)];
        Assert.IsFalse(build.Contains("_netEaseNativeReadback", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug620_StandaloneReadbackUsesTheBoundedNativeReader()
    {
        var transport = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "src/AFMediaBar/Classes/Services/Media/NetEaseTransport.cs"));
        Assert.IsTrue(transport.Contains("await MediaSessionGuard.ReadNativePropertiesAsync(session)"));
    }

    private sealed class StalledRead : IAsyncOperation<int>
    {
        public uint Id => 1;
        public AsyncStatus Status { get; private set; } = AsyncStatus.Started;
        public Exception ErrorCode => null!;
        public AsyncOperationCompletedHandler<int> Completed { get; set; } = null!;
        public TaskCompletionSource Cancelling { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Cancel()
        {
            Cancelling.TrySetResult();
            Resume.Task.Wait(TimeSpan.FromSeconds(4));
        }
        public void Close() { }
        public int GetResults() => 1;
        public void Finish() => Completed(this, Status = AsyncStatus.Completed);
    }

    [TestMethod]
    public async Task Bug620_AlreadyCancelledCallerDoesNotRegisterABlockingNativeCancel()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var operation = new StalledRead();
        var read = MediaSessionGuard.WaitForReadAsync(operation, cancel.Token);
        var error = await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => read);
        Assert.AreEqual(cancel.Token, error.CancellationToken);
        Assert.IsFalse(operation.Cancelling.Task.IsCompleted);
    }

    [TestMethod]
    public async Task Bug620_StalledReadCannotHoldTheNextCommandOrReplayTheFirst()
    {
        var queue = new PanelAudioCommandQueue();
        var operation = new StalledRead();
        using var deadline = new CancellationTokenSource();
        var sends = 0;
        var first = queue.RunAsync(async () =>
        {
            sends++;
            return await MediaSessionGuard.WaitForReadAsync(operation, deadline.Token) > 0;
        }, () => true, default);
        var second = queue.RunAsync(() => Task.FromResult(++sends == 2), () => true, default);
        Assert.AreEqual(1, sends);
        var cancel = Task.Run(() => deadline.Cancel());
        try
        {
            await operation.Cancelling.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.IsTrue(await second.WaitAsync(TimeSpan.FromSeconds(1)));
            await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(1)));
        }
        finally
        {
            operation.Resume.TrySetResult();
            await cancel;
            operation.Finish();
        }
        Assert.AreEqual(2, sends);
    }

    [TestMethod]
    public void Bug621_ExistingWindowDispatchMustRecheckTheSelectionAndPlaybackIntent()
    {
        var folder = Path.Combine(FindRepoRoot(), "src/AFMediaBar/Classes/Services/Media");
        var service = File.ReadAllText(Path.Combine(folder, "MediaSessionService.cs"));
        Assert.IsTrue(service.Contains("netEaseProvider.TryExecuteCommandAsync(command, CanSend)"));
        var transport = File.ReadAllText(Path.Combine(folder, "NetEaseTransport.cs"));
        StringAssert.Contains(transport, "TrySendBackgroundAccessibleAsync(command, playerId, canDispatch)");
        Assert.AreEqual(1, transport.Split("accDoDefaultAction(").Length - 1);
    }

    [TestMethod]
    public async Task Bug621_SourceChangeWhileWaitingForTheWindowLockCancelsDiscovery()
    {
        var gate = (SemaphoreSlim)typeof(NetEaseTransport)
            .GetField("AccessibleGate", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        Assert.IsTrue(await gate.WaitAsync(TimeSpan.FromSeconds(1)));
        var current = true;
        int checks = 0;
        Task<bool?> command;
        try
        {
            command = NetEaseTransport.TrySendAsync("next", int.MaxValue, () => { checks++; return current; });
            Assert.AreEqual(1, checks);
            Assert.IsFalse(command.IsCompleted);
            current = false;
        }
        finally { gate.Release(); }
        Assert.IsNull(await command.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.AreEqual(2, checks);
        Assert.AreEqual(1, gate.CurrentCount);
    }

    [TestMethod]
    [DataRow("returned", MediaTransportCommand.Next, 0)]
    [DataRow("disconnected", MediaTransportCommand.Previous, 0)]
    [DataRow("disposed", MediaTransportCommand.Pause, 0)]
    [DataRow("timeout", MediaTransportCommand.Next, 0)]
    [DataRow("new intent", MediaTransportCommand.Pause, 0)]
    [DataRow("new intent", MediaTransportCommand.Play, 0)]
    [DataRow("new intent", MediaTransportCommand.TogglePlayPause, 0)]
    [DataRow("new intent", MediaTransportCommand.Next, 1)]
    [DataRow("rapid skips", MediaTransportCommand.Next, 2)]
    [DataRow("proxy disconnected after click", MediaTransportCommand.Next, 1)]
    public void Bug621_ClickAfterDiscoveryMustBelongToTheOriginalSourceAndPlaybackIntent(
        string change, MediaTransportCommand command, int expectedClicks)
    {
        var service = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
        void Set(string field, object value) =>
            typeof(MediaSessionService).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(service, value);
        using var timeout = new CancellationTokenSource();
        bool CanSend() => service.CanSendTransport(command, 0, 0);
        Assert.IsTrue(CanSend());
        // The window and button discovery can block while a newer user action arrives.
        switch (change)
        {
            case "returned": Set("_transportSourceVersion", 2); break;
            case "disconnected": Set("_transportSourceVersion", 1); break;
            case "disposed": Set("_isDisposed", true); break;
            case "timeout": timeout.Cancel(); break;
            case "new intent": Set("_playbackIntent", 1); break;
        }
        var clicks = 0;
        void Click()
        {
            clicks++;
            if (change == "proxy disconnected after click") throw new COMException();
        }
        Assert.AreEqual(expectedClicks != 0, NetEaseTransport.TryInvokeBackgroundAction(CanSend, timeout.Token, Click));
        if (change == "rapid skips")
            Assert.IsTrue(NetEaseTransport.TryInvokeBackgroundAction(CanSend, timeout.Token, Click));
        Assert.AreEqual(expectedClicks, clicks);
    }

    [TestMethod]
    public void Bug517_MinimizedRailMustFinishExpandingBeforePress()
    {
        Assert.IsFalse(NetEaseProgress.IsRailHeightStable(6, 15));
        Assert.IsFalse(NetEaseProgress.IsRailHeightStable(15, 6));
        Assert.IsFalse(NetEaseProgress.IsRailHeightStable(0, 0));
        Assert.IsTrue(NetEaseProgress.IsRailHeightStable(14, 15));
        Assert.IsTrue(NetEaseProgress.IsRailHeightStable(6, 6));
        var file = Path.Combine(FindRepoRoot(), "src", "AFMediaBar", "Classes", "Services",
            "Media", "NetEaseProgress.Minimized.cs");
        StringAssert.Contains(File.ReadAllText(file), "IsRailHeightStable(prior.RailHeight, bar.RailHeight)");
    }

    [TestMethod]
    public void Bug516_ShieldCannotActivateOverAGameOrUnknownForeground()
    {
        Assert.IsFalse(NetEaseProgress.CanUseShieldFrom(0));
        Assert.IsFalse(NetEaseProgress.CanUseShieldFrom(-1));
        Assert.IsFalse(NetEaseProgress.CanUseShieldFrom(Environment.ProcessId + 1));
        Assert.IsTrue(NetEaseProgress.CanUseShieldFrom(Environment.ProcessId));
    }

    [TestMethod]
    public void Bug515_OnlyCoverAnExistingHiddenOrMinimizedPlayer()
    {
        var minimized = new NetEaseProgress.WindowState(42, 123, true, true);
        Assert.IsTrue(NetEaseProgress.CanShield(minimized));
        Assert.IsTrue(NetEaseProgress.CanShield(minimized with { Visible = false, Minimized = false }));
        Assert.IsFalse(NetEaseProgress.CanShield(minimized with { Minimized = false }));
        Assert.IsFalse(NetEaseProgress.CanShield(minimized with { Host = 0 }));
        Assert.IsFalse(NetEaseProgress.CanShield(minimized with { Pid = 0 }));
    }

    [TestMethod]
    public void Bug515_DoNotMinimizeAPlayerOpenedByTheUser()
    {
        Assert.IsTrue(NetEaseProgress.YieldRestoredPlayer(true, true, false));
        Assert.IsTrue(NetEaseProgress.YieldRestoredPlayer(false, false, true));
        Assert.IsFalse(NetEaseProgress.YieldRestoredPlayer(false, true, false));
        Assert.IsFalse(NetEaseProgress.YieldRestoredPlayer(true, false, false));
    }

    [TestMethod]
    public void NativeSkipPublishesNewTrackEvenIfTheProviderRepeatsThePreviousTrack()
    {
        var old = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = false, Title = "99", Artist = "TizzyT", SourceId = "cloudmusic",
            Duration = 282, Position = 160
        };
        var native = old with { SourceId = "cloudmusic.exe", IsPlaying = true, Title = "一半一半",
            Artist = "Top Barry / INDEcompany", Position = 0, Duration = 0 };
        var observed = DateTimeOffset.UtcNow;
        var merged = NetEaseTransport.MergeReadback(old, native, observed);
        Assert.AreEqual(native.Title, merged.Title);
        Assert.AreEqual(0, merged.Position);
        Assert.IsTrue(merged.IsPlaying);
        Assert.AreEqual("cloudmusic", merged.SourceId);
        var ready = old with { Title = native.Title, Artist = "Top Barry,INDEcompany", IsPlaying = true,
            Position = 0.52, Duration = 235.3, TimelineUpdatedAt = observed.AddMilliseconds(150) };
        Assert.AreSame(ready, NetEaseTransport.MergeReadback(ready, native, observed));
    }

    [TestMethod]
    public void NativeResumeKeepsTheRichTrackAndStartsItsClockAtTheReadback()
    {
        var observed = DateTimeOffset.UtcNow;
        var paused = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "cloudmusic", Title = "一半一半",
            Artist = "Top Barry,INDEcompany", Duration = 235.3, Position = 158.5, TimelineUpdatedAt = observed.AddMinutes(-2) };
        var native = paused with { SourceId = "cloudmusic.exe", Artist = "Top Barry / INDEcompany",
            IsPlaying = true, Duration = 0, Position = 0 };
        var shown = NetEaseTransport.MergeReadback(paused, native, observed);
        Assert.IsTrue(shown.IsPlaying);
        Assert.AreEqual(paused.Artist, shown.Artist);
        Assert.AreEqual(158.5, shown.Position);
        Assert.AreEqual(235.3, shown.Duration);
        Assert.AreEqual(observed, shown.TimelineUpdatedAt);
    }

    [TestMethod]
    public void NativeReadbackWithPrimaryArtistAndAliasSuffixPreservesRichProviderSnapshot()
    {
        var observed = DateTimeOffset.UtcNow;
        var provider = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            SourceId = "cloudmusic",
            Title = "明知故犯",
            Artist = "Max李玄,合作歌手",
            Duration = 166.4,
            Position = 42.0,
            IsPlaying = false,
            TimelineUpdatedAt = observed.AddSeconds(-3)
        };
        var native = provider with
        {
            SourceId = "cloudmusic.exe",
            Title = "明知故犯 (You know that I feel bad)",
            Artist = "Max李玄",
            IsPlaying = true,
            Duration = 0,
            Position = 0
        };
        var merged = NetEaseTransport.MergeReadback(provider, native, observed);
        Assert.IsTrue(merged.IsPlaying);
        Assert.AreEqual(provider.Title, merged.Title);
        Assert.AreEqual(provider.Artist, merged.Artist);
        Assert.AreEqual(166.4, merged.Duration);
        Assert.AreEqual(42.0, merged.Position);
    }

    [TestMethod]
    public async Task PauseSendsTheAbsoluteCommandWithoutConsultingCachedPlaybackState()
    {
        bool sent = false;
        Assert.IsTrue(await NetEaseTransport.SendSystemCommandAsync(false, () =>
        {
            sent = true;
            return Task.FromResult(true);
        }, _ => throw new AssertFailedException("An accepted absolute command should not read the toggle state."),
            () => throw new AssertFailedException("An accepted pause cannot toggle playback."), () => true));
        Assert.IsTrue(sent);
    }

    [TestMethod]
    public async Task RejectedPauseCannotSucceedMerelyBecauseTheSessionReportsPaused()
    {
        Assert.IsFalse(await NetEaseTransport.SendSystemCommandAsync(false, () => Task.FromResult(false),
            target => NetEaseTransport.CanToggleSystemPlayback(target, Status.Paused, false, true),
            () => throw new AssertFailedException("A reported paused session cannot safely toggle to pause."), () => true));
    }

    [DataRow(false, Status.Playing, false, true, true)]
    [DataRow(true, Status.Paused, false, true, true)]
    [DataRow(true, Status.Stopped, false, true, true)]
    [DataRow(false, Status.Playing, true, true, false)]
    [DataRow(false, Status.Playing, false, false, false)]
    [DataRow(false, Status.Changing, false, true, false)]
    [TestMethod]
    public void ToggleFallbackRequiresAnUnambiguousOppositeStateAndNoAbsoluteSupport(bool play, Status status,
        bool absoluteEnabled, bool toggleEnabled, bool allowed) =>
        Assert.AreEqual(allowed, NetEaseTransport.CanToggleSystemPlayback(play, status, absoluteEnabled, toggleEnabled));

    [TestMethod]
    public async Task SelectionChangesBeforeToggleCancelTheRejectedAbsoluteCommandFallback()
    {
        bool selected = true;
        Assert.IsFalse(await NetEaseTransport.SendSystemCommandAsync(false, () => Task.FromResult(false), _ =>
        {
            selected = false;
            return true;
        }, () => throw new AssertFailedException("The selected source changed before fallback dispatch."), () => selected));
    }

    [TestMethod]
    [DataRow("previous")]
    [DataRow("next")]
    [DataRow("play")]
    [DataRow("pause")]
    [DataRow("toggle")]
    public async Task Bug561_UnavailablePlaybackButtonsCannotSpawnAnotherClient(string command)
    {
        Assert.IsNull(await NetEaseTransport.TrySendAsync(command, 0, static () => true));
        var file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Media/NetEaseTransport.cs"));
        var code = File.ReadAllText(file);
        var playback = code[code.IndexOf("Task<bool?> TrySendAsync(", StringComparison.Ordinal)..
            code.IndexOf("internal static async Task<bool?> TrySendForegroundProtocolAsync", StringComparison.Ordinal)];
        StringAssert.Contains(playback, "TrySendBackgroundAccessibleAsync(command, playerId, canDispatch)");
        Assert.IsFalse(playback.Contains("ProtocolAsync("));
        Assert.IsFalse(playback.Contains("Process.Start("));
    }

    [TestMethod]
    public void Bug561_RecognizesTransportIconsWithoutButtonText()
    {
        (string, string?)[] buttons = [("", "prev_song"), ("", "pause_icon"), ("", "next_song")];
        Assert.AreEqual(0, NetEaseTransport.ResolveTargetButtonIndex(buttons, "previous", out _));
        Assert.AreEqual(1, NetEaseTransport.ResolveTargetButtonIndex(buttons, "pause", out _));
        Assert.AreEqual(2, NetEaseTransport.ResolveTargetButtonIndex(buttons, "next", out _));
        Assert.AreEqual(-1, NetEaseTransport.ResolveTargetButtonIndex(buttons, "play", out var already));
        Assert.IsTrue(already);
    }

    [TestMethod]
    public void Bug598_LocalLoaderPreventsSecondaryLaunchWithoutLookingAtSystemLibraries()
    {
        var folder = Directory.CreateTempSubdirectory("melos-seek-");
        var marker = Path.Combine(folder.FullName, "msimg32.dll");
        var client = Path.Combine(folder.FullName, "cloudmusic.exe");
        try
        {
            Assert.IsFalse(NetEaseTransport.HasLocalGraphicsLoader(client));
            File.WriteAllBytes(marker, []);
            Assert.IsTrue(NetEaseTransport.HasLocalGraphicsLoader(client));
            Assert.IsTrue(NetEaseMediaProvider.CanReportSeekable(180, true, false, true));
            Assert.IsFalse(NetEaseMediaProvider.CanReportSeekable(180, false, false, true));
        }
        finally
        {
            File.Delete(marker);
            folder.Delete();
        }
    }

    [TestMethod]
    public async Task BackgroundSeekNeverLaunchesTheProtocol()
    {
        Assert.IsNull(await NetEaseTransport.TrySendForegroundProtocolAsync(NetEaseTransport.GetSeekProtocolUrl(10),
            () => false, () => throw new AssertFailedException("A background command reached the protocol launcher.")));
    }

    [TestMethod]
    public async Task ReturningToAnotherAppDuringLookupCancelsTheProtocol()
    {
        var foreground = true;
        Assert.IsNull(await NetEaseTransport.TrySendForegroundProtocolAsync(NetEaseTransport.GetSeekProtocolUrl(10),
            () => foreground, () =>
            {
                foreground = false;
                // A real, harmless executable makes accidental dispatch distinguishable from cancellation.
                return Path.Combine(Environment.SystemDirectory, "where.exe");
            }));
        Assert.IsFalse(foreground);
    }

    [DataRow(0d)]
    [DataRow(86.525d)]
    [TestMethod]
    public void EncodesASeekAsAbsoluteSeconds(double position)
    {
        const string scheme = "orpheus://";
        var url = NetEaseTransport.GetSeekProtocolUrl(position);
        Assert.IsNotNull(url);
        StringAssert.StartsWith(url, scheme);
        using var json = JsonDocument.Parse(Convert.FromBase64String(url[scheme.Length..]));
        Assert.AreEqual("seek", json.RootElement.GetProperty("cmd").GetString());
        Assert.AreEqual(position, json.RootElement.GetProperty("value").GetDouble());
    }

    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [TestMethod]
    public async Task InvalidSeekIsRejectedBeforeDispatch(double position)
    {
        Assert.IsNull(await NetEaseTransport.TrySeekAsync(position, 0, () =>
            throw new AssertFailedException("The request should not reach the client guard.")));
    }

    [DataRow("cloudmusic", true)]
    [DataRow("cloudmusic.exe", true)]
    [DataRow(@"{6D809377-6AF0-444B-8957-A3773F02200E}\NetEase\CloudMusic\cloudmusic.exe", true)]
    [DataRow("NetEase.CloudMusic_Web!App", false)]
    [DataRow("Chrome.CloudMusic", false)]
    [DataRow("Tencent.QQMusic", false)]
    [TestMethod]
    public void OnlyNativeClientIdentifiersUseDirectControl(string sourceId, bool matches)
    {
        Assert.AreEqual(matches, NetEaseTransport.IsSource(sourceId));
    }

    [DataRow("\"C:\\Program Files\\NetEase\\cloudmusic.exe\"--webcmd=\"%1\"", true)]
    [DataRow("\"C:\\Program Files\\NetEase\\cloudmusic.exe\" --webcmd=\"%1\"", true)]
    [DataRow("\"C:\\Other Install\\NetEase\\cloudmusic.exe\"--webcmd=\"%1\"", false)]
    [DataRow("\"C:\\Program Files\\NetEase\\cloudmusic.exe\"--webcmd=\"%1\" --other", false)]
    [TestMethod]
    public void ProtocolHandlerMustBelongToTheRunningClient(string registration, bool matches)
    {
        const string path = @"C:\Program Files\NetEase\cloudmusic.exe";
        Assert.AreEqual(matches, NetEaseTransport.MatchesProtocolHandler(registration, path));
    }

    [TestMethod]
    public void PlaybackModeResolverHandlesCompoundTokensChineseLabelsHeartbeatAndConflicts()
    {
        Assert.AreEqual(MediaRepeatMode.Off, NetEasePlaybackMode.ResolveMode("order", "order"));
        Assert.AreEqual(MediaRepeatMode.All, NetEasePlaybackMode.ResolveMode("loop 列表循环", "loop"));
        Assert.AreEqual(MediaRepeatMode.One, NetEasePlaybackMode.ResolveMode("单曲循环", null));
        Assert.AreEqual(MediaRepeatMode.Shuffle, NetEasePlaybackMode.ResolveMode("", "shuffle"));
        Assert.AreEqual(MediaRepeatMode.Radar, NetEasePlaybackMode.ResolveMode("心动模式", "heartbeat"));
        Assert.AreEqual(MediaRepeatMode.Unavailable, NetEasePlaybackMode.ResolveMode("loop", "shuffle"));
        Assert.AreEqual(MediaRepeatMode.Unavailable, NetEasePlaybackMode.ResolveMode("上一首", "pre"));
    }

    [TestMethod]
    public void Bug496_ModeIsReadFromTheTransportStripAndNeverFromTheFavoriteButton()
    {
        Assert.AreEqual(MediaRepeatMode.All, NetEasePlaybackMode.ResolveMode("loop", "loop"));
        Assert.AreEqual(MediaRepeatMode.One, NetEasePlaybackMode.ResolveMode("singleLoop", "singleLoop"));
        Assert.AreEqual(MediaRepeatMode.Radar, NetEasePlaybackMode.ResolveMode("心动模式", "heartbeat"));
        Assert.AreEqual(MediaRepeatMode.Unavailable, NetEasePlaybackMode.ResolveMode("我喜欢", "heart"));
        Assert.AreEqual(MediaRepeatMode.Unavailable, NetEasePlaybackMode.ResolveMode("like", "like_number"));
        Assert.AreEqual(MediaRepeatMode.Unavailable, NetEasePlaybackMode.ResolveMode("loop", "singleLoop"));
    }

    [TestMethod]
    public async Task Bug496_ColdModeReadsAndClicksShareDiscoveryButOnlyClicksTakeTheSeekGate()
    {
        var dispatched = false;
        Assert.IsFalse(await NetEaseProgress.WithModeRendererAsync(0, 0, () => false, (_, _) =>
        {
            dispatched = true;
            return Task.FromResult(true);
        }));
        Assert.IsFalse(dispatched);

        var dir = Path.Combine(FindRepoRoot(), "src", "AFMediaBar", "Classes", "Services", "Media");
        var mode = File.ReadAllText(Path.Combine(dir, "NetEasePlaybackMode.cs"));
        StringAssert.Contains(mode, "NetEaseProgress.WakeEmptyDocument(renderer, document, acquired)");
        StringAssert.Contains(mode, "FindButton(before.Renderer, pid, keepButton: false");
        StringAssert.Contains(mode, "ReleaseAccessible(before.Button)");
        Assert.AreEqual(1, mode.Split("accDoDefaultAction(").Length - 1);
        var passive = mode[..mode.IndexOf("Task<bool> CycleAsync", StringComparison.Ordinal)];
        Assert.IsFalse(passive.Contains("WithModeRendererAsync", StringComparison.Ordinal));
        var minimized = File.ReadAllText(Path.Combine(dir, "NetEaseProgress.Minimized.cs"));
        var cycle = minimized[minimized.IndexOf("Task<bool> WithModeRendererAsync", StringComparison.Ordinal)..];
        StringAssert.Contains(cycle, "await Gate.WaitAsync(TimeSpan.FromMilliseconds(1200))");
        StringAssert.Contains(cycle, "WithMinimizedRendererAsync(host, browser, pid, Ready");
        StringAssert.Contains(cycle, "finally { Gate.Release(); }");
        var service = File.ReadAllText(Path.Combine(dir, "MediaSessionService.cs"));
        var initial = service[service.IndexOf("_nativeModeSource = snapshot.SourceId;", StringComparison.Ordinal)..];
        StringAssert.Contains(initial[..initial.IndexOf("_nativeMode = MediaRepeatMode.Unavailable", StringComparison.Ordinal)],
            "RefreshPlaybackModeAsync()");
    }

    [TestMethod]
    public void Bug497_MinimizedFullWidthRailMapsToThePlayersNativePixels()
    {
        var layout = NetEaseProgress.MinimizedLayout(1891, 1317, 168);
        Assert.AreEqual((1891, 1317), layout!.Value);
        var (width, height) = layout.Value;
        Assert.IsTrue(NetEaseProgress.TryMapAccessibleBarToClient(0, 3202, 1892, 6,
            0, 2030, width, height, true, 0, 2030, 1892, 1318, out var x, out var y, out var rail));
        Assert.AreEqual(0, x);
        Assert.AreEqual(1174, y);
        Assert.AreEqual(width, rail);
        Assert.IsNull(NetEaseProgress.MinimizedLayout(32768, 8192, 768));
    }

    [TestMethod]
    public void ProgressBarNameMatcherRecognizesLocalizedProgressSlidersAndRejectsVolume()
    {
        Assert.IsTrue(NetEaseProgress.IsProgressBarAccessibleName("播放进度调节"));
        Assert.IsTrue(NetEaseProgress.IsProgressBarAccessibleName("播放进度"));
        Assert.IsTrue(NetEaseProgress.IsProgressBarAccessibleName("Playback progress"));
        Assert.IsFalse(NetEaseProgress.IsProgressBarAccessibleName("音量调节"));
        Assert.IsFalse(NetEaseProgress.IsProgressBarAccessibleName("Volume"));
        Assert.IsFalse(NetEaseProgress.IsProgressBarAccessibleName(""));
    }

    [TestMethod]
    public void SystemCommandFallbackPreventsDoubleSkipWhenSmtcAcceptedWhileAllowingSafeFallbacks()
    {
        // Confirmed always returns true.
        Assert.AreEqual(true, NetEaseTransport.ResolveSystemCommandResult("next", accepted: true, confirmed: true));
        Assert.AreEqual(true, NetEaseTransport.ResolveSystemCommandResult("play", accepted: true, confirmed: true));

        // Rejected (accepted == false) safely returns null so background MSAA fallback can run for every command.
        Assert.IsNull(NetEaseTransport.ResolveSystemCommandResult("next", accepted: false, confirmed: false));
        Assert.IsNull(NetEaseTransport.ResolveSystemCommandResult("previous", accepted: false, confirmed: false));
        Assert.IsNull(NetEaseTransport.ResolveSystemCommandResult("pause", accepted: false, confirmed: false));

        // Accepted-but-unconfirmed skips must return false (no blind second MSAA click -> zero double-skip),
        // while idempotent play/pause/toggle can still fall back safely.
        Assert.AreEqual(false, NetEaseTransport.ResolveSystemCommandResult("next", accepted: true, confirmed: false));
        Assert.AreEqual(false, NetEaseTransport.ResolveSystemCommandResult("previous", accepted: true, confirmed: false));
        Assert.IsNull(NetEaseTransport.ResolveSystemCommandResult("play", accepted: true, confirmed: false));
        Assert.IsNull(NetEaseTransport.ResolveSystemCommandResult("pause", accepted: true, confirmed: false));
        Assert.IsNull(NetEaseTransport.ResolveSystemCommandResult("toggle", accepted: true, confirmed: false));

        // Standalone NetEase memory mode ("cloudmusic") must route repeat cycling through native NetEasePlaybackMode
        // rather than the default IMediaSourceProvider.TryCycleRepeatModeAsync() no-op.
        Assert.IsFalse(MediaRepeatAvailability.ShouldUseProviderRepeatControl(NetEaseMediaProvider.MemoryPlayerSourceId));
        Assert.IsFalse(MediaRepeatAvailability.ShouldUseProviderRepeatControl("cloudmusic.exe"));
        Assert.IsTrue(MediaRepeatAvailability.ShouldUseProviderRepeatControl("foobar2000.exe"));
    }

    [DataTestMethod]
    [DataRow(96, 1080, 753)]
    [DataRow(120, 1350, 941)]
    [DataRow(144, 1620, 1130)]
    [DataRow(168, 1890, 1318)]
    [DataRow(192, 2160, 1506)]
    public void Bug478_MinimizedRendererUsesTheReattachedWidgetForInput(int dpi, int width, int height)
    {
        var layout = NetEaseProgress.MinimizedLayout(width, height, (uint)dpi);
        Assert.IsNotNull(layout);
        // BUG-497: preserve the native size in the player's own DPI context.
        Assert.AreEqual((width, height), layout.Value);
        const int w = 1080, h = 753;

        // Real 175% trace. The short rail expands on hover and the document
        // origin is offset from the native window by 156 pixels.
        foreach (var (top, thickness) in new[] { (-31486, 3), (-31489, 8) })
        {
            Assert.IsTrue(NetEaseProgress.TryMapAccessibleBarToClient(-32000, top, 1080, thickness,
                -32000, -32000, w, h, true, -32000, -32156, 1080, 753,
                out var x, out var y, out var barWidth));
            Assert.AreEqual(0, x);
            Assert.AreEqual(1080, barWidth);
            Assert.IsTrue(y is 671 or 672);
        }
    }

    [TestMethod]
    public void Bug478_TrayMissDoesNotSuppressTheFirstVisibleWindowOrContinuouslyPrewarm()
    {
        var tray = new NetEaseProgress.WindowState(41, 77, false, false);
        var visible = tray with { Visible = true };
        var minimized = visible with { Minimized = true };
        Assert.IsFalse(tray.ShouldWarmAfter(default));
        Assert.IsFalse(minimized.ShouldWarmAfter(visible));
        Assert.IsTrue(visible.ShouldWarmAfter(tray));
        Assert.IsTrue(visible.ShouldWarmAfter(minimized));
        Assert.IsTrue(visible.ShouldWarmAfter(visible with { Host = 99 }));
        Assert.IsFalse(visible.ShouldWarmAfter(visible));

        var source = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "src", "AFMediaBar", "Classes", "Services", "Media", "NetEaseProgress.cs"));
        StringAssert.Contains(source, "failure.Window == window");
        StringAssert.Contains(source, "ChromiumAccessibility.AcquireAccessible2(document)");
        StringAssert.Contains(source, "Marshal.Release(ia2)");
        var warm = source[source.IndexOf("void PrewarmBarCache", StringComparison.Ordinal)..
            source.IndexOf("bool CanSeek(", StringComparison.Ordinal)];
        Assert.IsFalse(warm.Contains("RecordLocateFailure", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug487_RepeatedMinimizedSeeksUseStableRestoreBoundsEvenWithATinyParkedRenderer()
    {
        Assert.IsTrue(NetEaseProgress.IsCollapsed(0, 0));
        Assert.IsTrue(NetEaseProgress.IsCollapsed(100, 40));
        Assert.IsTrue(NetEaseProgress.IsCollapsed(1081, 0));
        Assert.IsFalse(NetEaseProgress.IsCollapsed(1081, 753));
        // Real 175% trace. Re-using the parked dimensions fails by click three.
        Assert.AreEqual((1891, 1317), NetEaseProgress.MinimizedLayout(1891, 1317, 168)!.Value);
        Assert.AreEqual((1082, 755), NetEaseProgress.MinimizedLayout(1082, 755, 168)!.Value);
        Assert.IsNull(NetEaseProgress.MinimizedLayout(620, 433, 168));
        var dir = Path.Combine(FindRepoRoot(), "src", "AFMediaBar", "Classes", "Services", "Media");
        var minimized = File.ReadAllText(Path.Combine(dir, "NetEaseProgress.Minimized.cs"));
        StringAssert.Contains(minimized, "GetWindowPlacement(host, ref placement)");
        StringAssert.Contains(minimized, "placement.NormalPosition");
        StringAssert.Contains(minimized, "ClientSize(browser) != original");
        var source = File.ReadAllText(Path.Combine(dir, "NetEaseProgress.cs"));
        var seek = source[source.IndexOf("Task<NetEaseSeekResult> SeekAsync(", StringComparison.Ordinal)..];
        Assert.IsTrue(seek.IndexOf("SeekMinimizedAsync(", StringComparison.Ordinal) >= 0 &&
            seek.IndexOf("SeekMinimizedAsync(", StringComparison.Ordinal) <
            seek.IndexOf("!HasSeekableRenderer(", StringComparison.Ordinal));
        StringAssert.Contains(source, "AccessibleObjectFromWindow(renderer, chromiumAlertObjectId");
    }

    [TestMethod]
    public void Bug478_TheMinimizedPathNeverRestoresOrActivatesTheMainWindow()
    {
        Assert.IsNull(NetEaseProgress.MinimizedLayout(0, 0, 168));
        Assert.IsNull(NetEaseProgress.MinimizedLayout(1890, 1318, 0));
        Assert.IsNull(NetEaseProgress.MinimizedLayout(276, 45, 168));

        var dir = Path.Combine(FindRepoRoot(), "src", "AFMediaBar", "Classes", "Services", "Media");
        var source = File.ReadAllText(Path.Combine(dir, "NetEaseProgress.Minimized.cs"));
        StringAssert.Contains(source, "SWP_NOACTIVATE");
        StringAssert.Contains(source, "NativeMethods.GetParent(attached) == widget");
        StringAssert.Contains(source, "PollSeekConfirmationAsync");
        StringAssert.Contains(source, "finally");
        StringAssert.Contains(source, "ResizeBrowser(browser, original.Width, original.Height)");
        StringAssert.Contains(source, "SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(browser))");
        foreach (var forbidden in new[] { "ShowWindow", "SWP_SHOWWINDOW", "SetForegroundWindow", "SetWindowPos(host,", "NetEaseTransport.TrySeekAsync" })
            Assert.IsFalse(source.Contains(forbidden, StringComparison.Ordinal), forbidden);
    }

    [TestMethod]
    public async Task Bug477_UnreachableBackgroundSeekNeverRunsTheClientOrClaimsSuccess()
    {
        static bool Read(out double position, out double duration, out bool paused) =>
            throw new AssertFailedException("An unavailable renderer must not begin a background protocol seek.");

        Assert.IsNull(await NetEaseTransport.TrySeekAsync(98.27, 0,
            () => throw new AssertFailedException("A non-foreground client must not reach the protocol launcher.")));
        var skipped = await NetEaseProgress.TrySeekAsync(0, 98.27, 206, 72.19, () => true, Read,
            canSendTransport: true, allowPlayerWindow: false);
        Assert.IsFalse(skipped.Dispatched);
        Assert.IsFalse(skipped.Confirmed);
    }

    [TestMethod]
    public void Bug472_HoverNeverHoldsTheSeekGateOrOpensThePlayer()
    {
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "src", "AFMediaBar", "Classes", "Services", "Media", "NetEaseProgress.cs"));
        var warm = source[source.IndexOf("void PrewarmBarCache", StringComparison.Ordinal)..
            source.IndexOf("bool CanSeek(", StringComparison.Ordinal)];
        StringAssert.Contains(warm, "_prewarmRunning");
        Assert.IsFalse(warm.Contains("Gate.Wait", StringComparison.Ordinal));
        Assert.IsFalse(warm.Contains("Gate.Release", StringComparison.Ordinal));
        Assert.IsFalse(warm.Contains("TrySeekAsync", StringComparison.Ordinal));
        Assert.IsFalse(warm.Contains("ShowWindow", StringComparison.Ordinal));
    }

    [TestMethod]
    public void NetEaseSeekPrefersRendererReadbackBecauseSmtcPositionChangesAreSilentlyIgnored()
    {
        // BUG-096：网易云 3.1.44 接受 SMTC 跳转指令却从不真的跳（时间轴恒为 0:00 / 0:00，播放位置不动），
        // 旧顺序先发系统指令，面板等满 4 秒才提示「播放器尚未确认跳转」，而用户拖的那一下其实没生效。
        // BUG-096: NetEase 3.1.44 accepts an SMTC position change and never applies it (its timeline stays
        // 0:00 / 0:00), so the old system-command-first order timed out on a seek the player never honoured.
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSessionService.cs"));
        int branch = source.IndexOf("if (NetEaseTransport.IsSource(displayed.SourceId))", StringComparison.Ordinal);
        Assert.IsTrue(branch > 0, "NetEase seek branch not found in MediaSessionService.");
        int branchEnd = source.IndexOf("FindMatchingControlProvider(displayed, sample => sample.CanSeek)",
            branch, StringComparison.Ordinal);
        Assert.IsTrue(branchEnd > branch, "NetEase seek branch end not found in MediaSessionService.");

        string netEaseBranch = source[branch..branchEnd];
        int nativeSeek = netEaseBranch.IndexOf("TrySeekNetEaseAsync(netEasePlayer", StringComparison.Ordinal);
        int systemSeek = netEaseBranch.IndexOf("SeekSystemAsync(", StringComparison.Ordinal);
        Assert.IsTrue(nativeSeek >= 0, "NetEase branch must keep the renderer seek.");
        Assert.AreEqual(-1, systemSeek,
            "NetEase must never fall back to the SMTC position change: the desktop client acknowledges it without moving playback.");

        // Without the memory-clock provider the merged NetEase snapshot must not claim to be seekable.
        StringAssert.Contains(source, "NetEaseTransport.IsSource(snapshot.SourceId) && snapshot.CanSeek ? snapshot with { CanSeek = false } : snapshot");
        StringAssert.Contains(source, "CanSeek = provider is NetEaseMediaProvider");
    }

    [TestMethod]
    public void NativeSeekCapabilityIsReportedHonestlyAfterTheRendererProgressBarCannotBeLocated()
    {
        // Host reachable and no failure history: seekable.
        Assert.IsTrue(NetEaseProgress.ShouldReportSeekable(hostReachable: true, hasCachedBar: false, sinceLocateFailure: null));
        // A cached bar keeps the slider usable regardless of an older failure.
        Assert.IsTrue(NetEaseProgress.ShouldReportSeekable(true, hasCachedBar: true, TimeSpan.FromSeconds(1)));
        // Recent locate failure (e.g. renderer accessibility tree unavailable): honestly not seekable.
        Assert.IsFalse(NetEaseProgress.ShouldReportSeekable(true, hasCachedBar: false, TimeSpan.FromSeconds(5)));
        // After the honesty window a fresh attempt is allowed again.
        Assert.IsTrue(NetEaseProgress.ShouldReportSeekable(true, hasCachedBar: false, NetEaseProgress.LocateFailureHonestyWindow));
        // Unreachable host is never seekable.
        Assert.IsFalse(NetEaseProgress.ShouldReportSeekable(hostReachable: false, hasCachedBar: true, sinceLocateFailure: null));

        // The seek path must self-heal a detached memory reader instead of refusing with memory=0.
        var provider = File.ReadAllText(Path.Combine(FindRepoRoot(),
            "src", "AFMediaBar", "Classes", "Services", "Media", "NetEaseMediaProvider.cs"));
        int seek = provider.IndexOf("internal async Task<SeekDispatchResult> TrySeekAsync(", StringComparison.Ordinal);
        int ensure = provider.IndexOf("TryEnsureMemoryReader(playerId, out var attachFailure)", seek, StringComparison.Ordinal);
        int clock = provider.IndexOf("if (!TryReadClock(out var initialPosition", seek, StringComparison.Ordinal);
        Assert.IsTrue(seek > 0 && ensure > seek && clock > ensure,
            "TrySeekAsync must re-attach the memory reader before reading the live clock.");
        int poll = provider.IndexOf("private async Task PollAsync(", StringComparison.Ordinal);
        int cancelGuard = provider.IndexOf("if (token.IsCancellationRequested)", poll, StringComparison.Ordinal);
        int publish = provider.IndexOf("PublishPlayerInfo(info,", poll, StringComparison.Ordinal);
        Assert.IsTrue(poll > 0 && cancelGuard > poll && publish > cancelGuard,
            "The poller must not publish a sample after StopPolling cancelled it.");
    }

    [TestMethod]
    public void OnlyIdentifiedNetEaseTracksWithARealRouteCanSeek()
    {
        Assert.IsTrue(NetEaseMediaProvider.CanReportSeekable(180, false, true, true));
        Assert.IsTrue(NetEaseMediaProvider.CanReportSeekable(180, true, false, true));
        Assert.IsFalse(NetEaseMediaProvider.CanReportSeekable(180, false, false, true));
        Assert.IsFalse(NetEaseMediaProvider.CanReportSeekable(180, true, true, false));
        Assert.IsFalse(NetEaseMediaProvider.CanReportSeekable(0, true, true, true));
        Assert.IsFalse(NetEaseMediaProvider.CanReportSeekable(double.NaN, true, true, true));
    }

    [TestMethod]
    public void Bug513_MinimizingDuringStartupUsesAStableWorkspaceBoundedViewport()
    {
        // The 175% client launches at 32×32. After one use the parked renderer is 1792×1262.
        Assert.IsNull(NetEaseProgress.MinimizedLayout(32, 32, 168));
        Assert.IsNull(NetEaseProgress.MinimizedLayout(34, 34, 168));
        Assert.AreEqual((1792, 1260), NetEaseProgress.StartupLayout(2560, 1356, 168)!.Value);
        Assert.AreEqual((1024, 720), NetEaseProgress.StartupLayout(1920, 1040, 96)!.Value);
        Assert.AreEqual((1280, 672), NetEaseProgress.StartupLayout(1280, 672, 120)!.Value);
        Assert.AreEqual((1920, 1000), NetEaseProgress.StartupLayout(1920, 1000, 192)!.Value);
        Assert.IsNull(NetEaseProgress.StartupLayout(0, 900, 144));
        Assert.IsNull(NetEaseProgress.StartupLayout(1280, 600, 192));
        Assert.IsNull(NetEaseProgress.StartupLayout(1920, 1080, 0));
        var source = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "AFMediaBar", "Classes", "Services", "Media",
            "NetEaseProgress.Minimized.cs"));
        StringAssert.Contains(source, "width is > 0 and <= 100 && height is > 0 and <= 40");
        StringAssert.Contains(source, "MonitorFromWindow(host, NativeMethods.MONITOR_DEFAULTTONEAREST)");
        Assert.IsTrue(source.IndexOf("return StartupLayout(", StringComparison.Ordinal) <
            source.IndexOf("return Renderers(host, pid)", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Bug510_PromotionNeedsTheCenteredDialogAndAnUnambiguousActionPair()
    {
        // 175%: the large blocking feature promotion and the unrelated corner pet tip coexist.
        Assert.IsTrue(NetEaseProgress.IsCenteredPromotion(538, 277, 774, 764, 1850, 1318, 0x100000, ""));
        Assert.IsTrue(NetEaseProgress.IsCenteredPromotion(559, 277, 774, 764, 1892, 1318, 0x100000, ""));
        Assert.IsFalse(NetEaseProgress.IsCenteredPromotion(1323, 94, 494, 527, 1850, 1318, 0x100000, ""));
        Assert.IsFalse(NetEaseProgress.IsCenteredPromotion(538, 277, 774, 764, 1850, 1318, 0x108000, ""));
        Assert.IsFalse(NetEaseProgress.IsCenteredPromotion(538, 277, 774, 764, 1850, 1318, 0x100000, "登录"));
        Assert.IsTrue(NetEaseProgress.IsPromotionActionSet(["去体验", "close"]));
        Assert.IsFalse(NetEaseProgress.IsPromotionActionSet(["close"]));
        Assert.IsFalse(NetEaseProgress.IsPromotionActionSet(["去领养", "close"]));
        Assert.IsFalse(NetEaseProgress.IsPromotionActionSet(["去体验", "close", "允许"]));
        Assert.IsFalse(NetEaseProgress.IsPromotionActionSet(["去体验", "close", "close"]));
    }

    [TestMethod]
    public void Bug510_PromotionRetryMustBeExplicitAndNeverOpensAWindow()
    {
        var blocked = NetEaseSeekResult.Skipped with { PromotionBlocked = true };
        var raced = NetEaseSeekResult.Unconfirmed with { PromotionBlocked = true, FollowedNaturalClock = true };
        foreach (var sample in new[] { blocked, raced })
        {
            Assert.AreEqual(SeekDispatchResult.NetEasePromotionBlocked,
                NetEaseMediaProvider.UnconfirmedSeekResult(sample, false, false, true));
            Assert.AreEqual(SeekDispatchResult.Failed, NetEaseMediaProvider.UnconfirmedSeekResult(sample, true, true, true));
            Assert.AreEqual(SeekDispatchResult.Failed, NetEaseMediaProvider.UnconfirmedSeekResult(sample, true, false, false));
        }
        Assert.AreEqual(SeekDispatchResult.Failed, NetEaseMediaProvider.UnconfirmedSeekResult(
            raced with { FollowedNaturalClock = false }, true, false, true));
        var dir = Path.Combine(FindRepoRoot(), "src", "AFMediaBar", "Classes", "Services", "Media");
        var source = File.ReadAllText(Path.Combine(dir, "NetEaseProgress.Minimized.cs"));
        StringAssert.Contains(source, "if (!dismissPromotion) return NetEaseSeekResult.Skipped with { PromotionBlocked = true }");
        StringAssert.Contains(source, "result.FollowedNaturalClock && Ready()");
        StringAssert.Contains(source, "latest.PromotionBlocked && !dismissPromotion && Ready()");
        var dialog = File.ReadAllText(Path.Combine(dir, "NetEaseProgress.Promotion.cs"));
        StringAssert.Contains(dialog, "if (close is null || !ready()) return false;");
        Assert.AreEqual(1, dialog.Split("close.accDoDefaultAction(0)").Length - 1);
        foreach (var input in new[] { "SendPointer(", "SendInput(", "ShowWindow(", "SetForegroundWindow(" })
            Assert.IsFalse(dialog.Contains(input, StringComparison.Ordinal));
        var progress = File.ReadAllText(Path.Combine(dir, "NetEaseProgress.cs"));
        StringAssert.Contains(progress, "if (dismissPromotion || result.PromotionBlocked) return result;");
        StringAssert.Contains(progress, "needsColdStartRetry = ex is InvalidCastException;");
    }

    [TestMethod]
    public void Bug509_AForegroundRetryRequiresTheSameTrackAndClearEvidence()
    {
        var ignored = NetEaseSeekResult.Unconfirmed with { FollowedNaturalClock = true };
        foreach (var result in new[] { NetEaseSeekResult.Skipped, ignored })
        {
            Assert.AreEqual(SeekDispatchResult.NetEaseWindowRequired,
                NetEaseMediaProvider.UnconfirmedSeekResult(result, true, false, true));
            Assert.AreEqual(SeekDispatchResult.Failed, NetEaseMediaProvider.UnconfirmedSeekResult(result, false, false, true));
            Assert.AreEqual(SeekDispatchResult.Failed, NetEaseMediaProvider.UnconfirmedSeekResult(result, true, true, true));
            Assert.AreEqual(SeekDispatchResult.Failed, NetEaseMediaProvider.UnconfirmedSeekResult(result, true, false, false));
        }
        Assert.AreEqual(SeekDispatchResult.Failed,
            NetEaseMediaProvider.UnconfirmedSeekResult(NetEaseSeekResult.Unconfirmed, true, false, true));
        Assert.AreEqual(SeekDispatchResult.Failed, NetEaseMediaProvider.UnconfirmedSeekResult(
            NetEaseSeekResult.FromConfirmed(105, 300, false, DateTimeOffset.UtcNow), true, false, true));
    }

    [TestMethod]
    public void Bug509_OnlyContinuousPlaybackFarFromTheTargetCountsAsNaturalMotion()
    {
        static bool Natural(double observed, double previous = 6.3, double target = 105.015,
            double duration = 300.042, bool paused = false) =>
            NetEaseProgress.IsNaturalPlaybackSample(5.32, target, 300.042, previous, observed, duration, paused,
                TimeSpan.FromSeconds(1.29));

        Assert.IsTrue(Natural(6.61));
        Assert.IsFalse(Natural(6.61, paused: true));
        Assert.IsFalse(Natural(6.61, previous: 6.71));
        Assert.IsFalse(Natural(6.61, duration: 280));
        Assert.IsFalse(Natural(6.61, target: 8.9));
        Assert.IsFalse(Natural(6.61, target: 2.4));
        Assert.IsFalse(Natural(6.61, target: double.NaN));
        Assert.IsFalse(Natural(5.32, previous: 5.32));
        Assert.IsFalse(Natural(12.4));
        Assert.IsFalse(Natural(double.NaN));
    }

    [TestMethod]
    public async Task Bug509_AnUninterruptedReadbackCanOfferARetryButNeverClaimsSuccess()
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        bool Read(out double position, out double duration, out bool paused)
        {
            position = 5.32 + System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;
            duration = 300.042;
            paused = false;
            return true;
        }

        var ignored = await NetEaseProgress.PollSeekConfirmationAsync(5.32, 105.015, () => true, Read,
            dispatchedAtTimestamp: started, playingDuration: 300.042);
        Assert.IsTrue(ignored.Dispatched && !ignored.Confirmed && ignored.FollowedNaturalClock);
        var interrupted = await NetEaseProgress.PollSeekConfirmationAsync(5.32, 105.015, () => false, Read,
            dispatchedAtTimestamp: started, playingDuration: 300.042);
        Assert.IsFalse(interrupted.FollowedNaturalClock);
        var shortened = await NetEaseProgress.PollSeekConfirmationAsync(5.32, 105.015, () => true, Read,
            maxAttempts: 1, dispatchedAtTimestamp: started, playingDuration: 300.042);
        Assert.IsFalse(shortened.FollowedNaturalClock);
    }

    [TestMethod]
    public void Bug509_MinimizedSeekChecksTheHoveredRailBeforeItsOnlyPress()
    {
        var dir = Path.Combine(FindRepoRoot(), "src", "AFMediaBar", "Classes", "Services", "Media");
        var source = File.ReadAllText(Path.Combine(dir, "NetEaseProgress.Minimized.cs"));
        var seek = source[source.IndexOf("Task<NetEaseSeekResult> SeekMinimizedAsync(", StringComparison.Ordinal)..
            source.IndexOf("Task<bool> WithModeRendererAsync(", StringComparison.Ordinal)];
        StringAssert.Contains(seek, "prior.X == bar.X && prior.Width == bar.Width");
        StringAssert.Contains(seek, "Math.Abs(prior.Y - bar.Y)");
        StringAssert.Contains(seek, "SendPointerWithWindowDpi(renderer, 0x200");
        StringAssert.Contains(seek, "primed: true");
        var locate = seek.IndexOf("await LocateMinimizedBarAsync(", StringComparison.Ordinal);
        var clock = seek.IndexOf("!readClock(out var from", StringComparison.Ordinal);
        var press = seek.IndexOf("DispatchBarClickAsync(", StringComparison.Ordinal);
        Assert.IsTrue(locate >= 0 && clock > locate && press > clock);
        Assert.AreEqual(press, seek.LastIndexOf("DispatchBarClickAsync(", StringComparison.Ordinal));
        StringAssert.Contains(File.ReadAllText(Path.Combine(dir, "NetEaseProgress.cs")),
            "if (result.Dispatched || !canSendTransport || !stillSelected())");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing src/AFMediaBar.slnx.");
    }
}
