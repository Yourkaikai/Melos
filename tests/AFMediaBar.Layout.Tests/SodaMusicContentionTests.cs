using System.Diagnostics;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>隔离汽水读取与命令争用。 / Checks contention without a real player.</summary>
[TestClass, DoNotParallelize]
public sealed class SodaMusicContentionTests
{
    [TestMethod]
    public void Bug1376_WaitForColdProcessAndStableRendererButNotAnAlreadyRunningPlayer()
    {
        const long created = 133_000_000_000_000_000L;
        const long ms = TimeSpan.TicksPerMillisecond;
        var player = ((nint)1, (nint)2, 3);
        var warm = new SodaStartupGuard(created + 6000 * ms);
        Assert.AreEqual(0, warm.Observe(player, created, created + 6100 * ms, 100));
        Assert.IsTrue(warm.TakeFirstProbe());
        Assert.IsFalse(warm.TakeFirstProbe());

        var cold = new SodaStartupGuard(created - ms);
        Assert.AreEqual(3286, cold.Observe(player, created, created + 1714 * ms, 100));
        // Neither a wall clock jump nor a second caller can shorten or extend the initial deadline.
        Assert.AreEqual(1, cold.Observe(player, created, created + 99999 * ms, 3385));
        Assert.AreEqual(0, cold.Observe(player, created, created - ms, 3386));
        Assert.IsTrue(cold.TakeFirstProbe());
        Assert.AreEqual(0, cold.Observe(player, created, created + 5200 * ms, 3586));
        Assert.IsFalse(cold.TakeFirstProbe());

        // Same PID and handles, different creation time. A future timestamp must not block forever.
        long restarted = created + 7000 * ms;
        Assert.AreEqual(5000, cold.Observe(player, restarted, created, 4100));
        Assert.AreEqual(1000, cold.Observe((1, 4, 3), restarted, created, 9040));
        Assert.AreEqual(0, cold.Observe((1, 4, 3), restarted, created, 10040));
        Assert.IsTrue(cold.TakeFirstProbe());
    }

    [TestMethod]
    public void Bug1376_LateRendererAndSimultaneousStartupStillReceiveProtection()
    {
        var guard = new SodaStartupGuard(100);
        Assert.AreEqual(1000, guard.Observe((1, 2, 3), 200, 200 + TimeSpan.TicksPerSecond * 15, 0));
        Assert.AreEqual(0, guard.Observe((1, 2, 3), 200, 200, 1000));
        Assert.AreEqual(5000, guard.Observe((1, 2, 4), 99, 100, 2000));
        Assert.AreEqual(4800, guard.Observe((1, 5, 4), 99, 100, 2200));
    }

    [STATestMethod]
    [DataRow("resume")]
    [DataRow("native")]
    [DataRow("display")]
    public void Bug1376_StartupDeferralFreesAccessAndHonorsSessionOrDisplayChanges(string mode) =>
        RunWithDispatcher(async () =>
        {
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            long readyAt = 0;
            using var provider = new SodaMusicMediaProvider((token, defer) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    readyAt = Environment.TickCount64 + 350;
                    defer(350);
                    first.TrySetResult();
                    return null;
                }
                Assert.IsTrue(Environment.TickCount64 >= readyAt);
                return new("A", "Artist", 1, 200, true);
            }, (_, _, _, _) => false);
            provider.SnapshotChanged += (_, value) => { if (value is not null) published.TrySetResult(); };
            provider.Start();
            await first.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Delay(65);
            var gate = HoldRead(provider);
            gate.Release();
            provider.ForceRefreshNow();
            if (mode == "native") provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected with
                { IsConnected = true, SourceId = provider.PrimarySourceId, Title = "B" });
            if (mode == "display") provider.Prune(MemoryPruneLevel.DisplayOff);
            if (mode == "resume")
                await published.Task.WaitAsync(TimeSpan.FromSeconds(2));
            else
            {
                await Task.Delay(450);
                Assert.AreEqual(1, Volatile.Read(ref calls));
                Assert.IsFalse(published.Task.IsCompleted);
            }
        });

    [TestMethod]
    public async Task Bug1376_PassiveHeartSurvivesSequentialDeferralsButNeverRepeatsARealRead()
    {
        int calls = 0;
        var heart = await SodaFavorite.ReadWhenReadyAsync(defer =>
        {
            if (++calls <= 3)
            {
                defer(10);
                return Task.FromResult<SodaClientReading?>(null);
            }
            return Task.FromResult<SodaClientReading?>(new("A", "Artist", null, null, null, Liked: true));
        }, CancellationToken.None);
        Assert.AreEqual(4, calls);
        Assert.AreEqual(true, heart?.Liked);
        calls = 0;
        Assert.IsNull(await SodaFavorite.ReadWhenReadyAsync(_ =>
        {
            ++calls;
            return Task.FromResult<SodaClientReading?>(null);
        }, CancellationToken.None));
        Assert.AreEqual(1, calls);
        using var cancelled = new CancellationTokenSource();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => SodaFavorite.ReadWhenReadyAsync(defer =>
        {
            defer(5000);
            cancelled.Cancel();
            return Task.FromResult<SodaClientReading?>(null);
        }, cancelled.Token));
    }

    [TestMethod]
    public void Bug1376_StartupCheckPrecedesWindowMessagesForFooterCommandsAndHearts()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Classes/Services/Media");
        string source = File.ReadAllText(Path.Combine(dir, "SodaClientControls.cs"));
        int access = source.IndexOf("private static SodaClientReading? Access(", StringComparison.Ordinal);
        int find = source.IndexOf("FindPlayer(", access, StringComparison.Ordinal);
        int startup = source.IndexOf("Startup.Observe(", access, StringComparison.Ordinal);
        int probe = source.IndexOf("!Responsive(player)", access, StringComparison.Ordinal);
        int acquire = source.IndexOf("AccessibleObjectFromWindow(", access, StringComparison.Ordinal);
        Assert.IsTrue(access < find && find < startup && startup < probe && probe < acquire,
            "An early WM_NULL reply does not mean Chromium is ready for accessibility.");
        StringAssert.Contains(source, "previous.Item3 != pid");
        StringAssert.Contains(source, "PlayerWindowAccess.CreationTime(player.Pid) !=");
        StringAssert.Contains(File.ReadAllText(Path.Combine(dir, "SodaFavorite.cs")), "deferRead:");
    }

    [TestMethod]
    public async Task Bug937_NativeCommandCannotOverlapTheStandaloneFooterOrSendAfterReselection()
    {
        var gate = SodaClientControls.SharedAccess;
        Assert.IsTrue(await gate.WaitAsync(0));
        var selected = true;
        int calls = 0;
        Task<bool> request;
        try
        {
            request = SodaClientControls.SendSystemAsync(_ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(true);
            }, () => Volatile.Read(ref selected));
            Assert.IsFalse(request.IsCompleted);
            Volatile.Write(ref selected, false);
        }
        finally { gate.Release(); }
        Assert.IsFalse(await request);
        Assert.AreEqual(0, calls);
        Assert.IsTrue(await SodaClientControls.SendSystemAsync(_ => Task.FromResult(true), () => true));
    }

    [TestMethod]
    public async Task Bug937_WinRtTimeoutDoesNotReleaseTheNativeWritersSlotOrBlockOtherPlayers()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new PanelAudioCommandQueue();
        var gate = SodaClientControls.SharedAccess;
        var first = queue.RunAsync(() => SodaClientControls.SendSystemAsync(_ =>
        {
            entered.TrySetResult();
            return finish.Task;
        }, () => true, TimeSpan.FromSeconds(1)), () => true, CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var other = queue.RunAsync(() => Task.FromResult(true), () => true, CancellationToken.None);
            Assert.IsTrue(await other.WaitAsync(TimeSpan.FromSeconds(4)));
            Assert.IsFalse(await first);
            Assert.AreEqual(0, gate.CurrentCount, "The actual WinRT write has not returned yet.");
        }
        finally { finish.TrySetResult(true); }
        Assert.IsTrue(await gate.WaitAsync(TimeSpan.FromSeconds(2)));
        gate.Release();
    }

    [STATestMethod]
    public void Bug937_NativeWorkLeavesTheDispatcherButReturnsToItForPublication() =>
        RunWithDispatcher(async () =>
        {
            var ui = Dispatcher.CurrentDispatcher;
            bool result = await SodaClientControls.SendSystemAsync(
                _ => Task.FromResult(!ui.CheckAccess()), () => true);
            Assert.IsTrue(result);
            Assert.IsTrue(ui.CheckAccess());
        });

    [STATestMethod]
    public void Bug937_ResumeWaitsForTheClientToSettleBeforeScanningTheFooter() =>
        RunWithDispatcher(async () =>
        {
            var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var paused = new SodaClientReading("A", "Artist", 20, 200, false);
            using var provider = new SodaMusicMediaProvider(_ =>
            {
                firstRead.TrySetResult();
                return paused with { Position = 21, IsPlaying = true };
            }, (_, _, _, current) => current());
            provider.Observe(paused, DateTimeOffset.UtcNow.AddMinutes(-30));
            provider.Start();
            Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.Play));
            provider.ForceRefreshNow();
            await Task.Delay(250);
            Assert.IsFalse(firstRead.Task.IsCompleted, "An immediate forced refresh must not enter a waking player.");
            await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(2));
        });

    private static SodaMusicMediaProvider Playing()
    {
        var provider = new SodaMusicMediaProvider(_ => null, (_, _, _, _) =>
            throw new AssertFailedException("An already-playing track must not be toggled."));
        provider.Observe(new SodaClientReading("A", "Artist", 3, 100, true), DateTimeOffset.UtcNow);
        return provider;
    }

    private static SemaphoreSlim HoldRead(SodaMusicMediaProvider provider)
    {
        var access = (SemaphoreSlim)typeof(SodaMusicMediaProvider)
            .GetField("_access", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(provider)!;
        Assert.IsTrue(access.Wait(0));
        return access;
    }

    [STATestMethod]
    public async Task Bug432_StalledReadCannotHoldTheSharedTransportQueueIndefinitely()
    {
        using var provider = Playing();
        var read = HoldRead(provider);
        try
        {
            var queue = new PanelAudioCommandQueue();
            var command = queue.RunAsync(() => provider.TryExecuteCommandAsync(MediaTransportCommand.Play),
                () => true, CancellationToken.None);
            var nextPlayer = queue.RunAsync(() => Task.FromResult(true), () => true, CancellationToken.None);
            Assert.IsFalse(await command.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.IsTrue(await nextPlayer.WaitAsync(TimeSpan.FromSeconds(1)));
            Assert.AreEqual(0, read.CurrentCount, "The original reader still owns its slot.");
        }
        finally { read.Release(); }
    }

    [STATestMethod]
    public async Task Bug432_DisposalWakesACommandStillWaitingForTheRead()
    {
        using var provider = Playing();
        var read = HoldRead(provider);
        try
        {
            var command = provider.TryExecuteCommandAsync(MediaTransportCommand.Play);
            provider.Dispose();
            Assert.IsFalse(await command.WaitAsync(TimeSpan.FromMilliseconds(600)));
            Assert.AreEqual(0, read.CurrentCount);
        }
        finally { read.Release(); }
    }

    [STATestMethod]
    public async Task Bug432_CallerCanCancelWithoutReleasingTheReadersSlot()
    {
        using var provider = Playing();
        using var cancellation = new CancellationTokenSource();
        var read = HoldRead(provider);
        try
        {
            var command = provider.TryExecuteCommandAsync(MediaTransportCommand.Play, cancellation.Token);
            cancellation.Cancel();
            try
            {
                await command.WaitAsync(TimeSpan.FromMilliseconds(600));
                Assert.Fail("The caller must observe cancellation.");
            }
            catch (OperationCanceledException) { }
            Assert.AreEqual(0, read.CurrentCount);
        }
        finally { read.Release(); }
    }

    [STATestMethod]
    [DataRow("A", "Artist", true)]
    [DataRow("B", "Artist", false)]
    [DataRow("A", "Other", false)]
    public async Task Bug432_ShortReadRechecksSongAndArtistBeforeDispatch(string title, string artist, bool expected)
    {
        using var provider = Playing();
        var read = HoldRead(provider);
        var command = provider.TryExecuteCommandAsync(MediaTransportCommand.Play);
        provider.Observe(new SodaClientReading(title, artist, 4, 100, true), DateTimeOffset.UtcNow);
        read.Release();
        Assert.AreEqual(expected, await command.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.AreEqual(1, read.CurrentCount);
    }

    [STATestMethod]
    public async Task Bug432_ReturningToTheSameRecordingCannotReviveAnOldCommand()
    {
        using var provider = Playing();
        var read = HoldRead(provider);
        var command = provider.TryExecuteCommandAsync(MediaTransportCommand.Play);
        provider.Observe(new SodaClientReading("B", "Artist", 1, 100, true), DateTimeOffset.UtcNow);
        provider.Observe(new SodaClientReading("A", "Artist", 2, 100, true), DateTimeOffset.UtcNow);
        read.Release();
        Assert.IsFalse(await command.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.AreEqual(1, read.CurrentCount);
    }

    [STATestMethod]
    public void Bug432_DefaultRegistrationSharesOneSodaProvider()
    {
        using var services = new ServiceCollection()
            .AddSingleton<SodaMusicMediaProvider>()
            .AddSingleton<IMediaSourceProvider>(s => s.GetRequiredService<SodaMusicMediaProvider>())
            .AddSingleton<IMemoryPrunable>(s => s.GetRequiredService<SodaMusicMediaProvider>())
            .BuildServiceProvider();
        var provider = services.GetRequiredService<SodaMusicMediaProvider>();
        Assert.AreSame(provider, services.GetRequiredService<IMediaSourceProvider>());
        Assert.AreSame(provider, services.GetRequiredService<IMemoryPrunable>());
    }

    [STATestMethod]
    public async Task Bug432_SystemSessionTakingOverRetiresTheWaitingCommand()
    {
        using var provider = Playing();
        var read = HoldRead(provider);
        var command = provider.TryExecuteCommandAsync(MediaTransportCommand.Play);
        provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected with { IsConnected = true, SourceId = provider.PrimarySourceId });
        read.Release();
        Assert.IsFalse(await command.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.AreEqual(1, read.CurrentCount);
    }

    private static void RunWithDispatcher(Func<Task> test)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var started = Stopwatch.StartNew();
        var task = dispatcher.InvokeAsync(test).Task.Unwrap();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Normal,
            (_, _) => frame.Continue = !task.IsCompleted && started.ElapsedMilliseconds < 6000, dispatcher);
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(task.IsCompleted, "Timed out waiting for the provider.");
        task.GetAwaiter().GetResult();
    }

    [STATestMethod]
    [DataRow("native")]
    [DataRow("display")]
    [DataRow("steady")]
    [DataRow("timeout")]
    public void Bug675_LateReadCannotPublishAcrossSessionOrSleepBoundaries(string mode) =>
        RunWithDispatcher(async () =>
        {
            var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var titles = new List<string>();
            using var release = new ManualResetEventSlim();
            int reads = 0;
            var elapsed = new Stopwatch();
            using var provider = new SodaMusicMediaProvider(token =>
            {
                if (Interlocked.Increment(ref reads) != 1) return new("C", "Artist", 2, 160, true);
                elapsed.Start();
                entered.TrySetResult(token);
                release.Wait(TimeSpan.FromSeconds(5));
                return new("A", "Artist", 11, 120, true);
            }, (_, _, _, _) => false);
            provider.Observe(new("A", "Artist", 9, 120, true), DateTimeOffset.UtcNow);
            provider.SnapshotChanged += (_, snapshot) =>
            {
                if (snapshot is null) return;
                titles.Add(snapshot.Title);
                if (snapshot.Title == "C") recovered.TrySetResult();
            };
            provider.Start();
            try
            {
                var token = await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                if (mode == "native")
                {
                    provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected with
                        { IsConnected = true, SourceId = provider.PrimarySourceId, Title = "B" });
                    provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected);
                }
                if (mode == "display")
                {
                    provider.Prune(MemoryPruneLevel.DisplayOff);
                    provider.Prune(MemoryPruneLevel.None);
                }
                if (mode is "native" or "display") Assert.IsTrue(token.IsCancellationRequested);
                if (mode == "timeout")
                {
                    await Task.Delay(2300);
                    Assert.IsTrue(token.IsCancellationRequested);
                    Assert.AreEqual(1, reads);
                }
            }
            finally { release.Set(); }
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            if (mode == "timeout")
                Assert.IsTrue(elapsed.ElapsedMilliseconds >= 3300, "A late MSAA return must not trigger a second immediate scan.");
            CollectionAssert.AreEqual(mode == "steady" ? new[] { "A", "C" } : new[] { "C" }, titles);
        });

    [STATestMethod]
    public void Bug675_EnteredCommandCannotSendAfterDisplayReturns() =>
        RunWithDispatcher(async () =>
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            int sent = 0;
            using var provider = new SodaMusicMediaProvider(_ => null, (_, _, _, current) =>
            {
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(3));
                if (!current()) return false;
                Interlocked.Increment(ref sent);
                return true;
            });
            provider.Observe(new("A", "Artist", 9, 120, true), DateTimeOffset.UtcNow);
            var first = provider.TryExecuteCommandAsync(MediaTransportCommand.Next);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                provider.Prune(MemoryPruneLevel.DisplayOff);
                provider.Prune(MemoryPruneLevel.None);
            }
            finally { release.Set(); }
            Assert.IsFalse(await first);
            Assert.AreEqual(0, sent);
        });

    [STATestMethod]
    public void Bug675_EnteredCommandReleasesSharedQueueButRetainsExclusiveAccessUntilReturn() =>
        RunWithDispatcher(async () =>
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            int calls = 0, sent = 0;
            using var provider = new SodaMusicMediaProvider(_ => null, (_, _, _, current) =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(5));
                if (!current()) return false;
                Interlocked.Increment(ref sent);
                return true;
            });
            provider.Observe(new("A", "Artist", 9, 120, true), DateTimeOffset.UtcNow);
            var queue = new PanelAudioCommandQueue();
            var first = queue.RunAsync(() => provider.TryExecuteCommandAsync(MediaTransportCommand.Next),
                () => true, CancellationToken.None);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                var nextPlayer = queue.RunAsync(() => Task.FromResult(true), () => true, CancellationToken.None);
                Assert.IsTrue(await nextPlayer.WaitAsync(TimeSpan.FromSeconds(3)));
                Assert.IsFalse(await first);
                Assert.IsFalse(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
                Assert.AreEqual(1, calls);
            }
            finally { release.Set(); }
            Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
            Assert.AreEqual(2, calls);
            Assert.AreEqual(1, sent);
        });

    [STATestMethod]
    [DataRow(120, true)]
    [DataRow(450, true)]
    [DataRow(1100, false)]
    public void Bug432_CommandWaitsForAShortPollButNeverRunsAfterExpiry(int delay, bool expected) =>
        RunWithDispatcher(async () =>
        {
            var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var playing = new SodaClientReading("A", "Artist", 3, 100, true);
            int calls = 0;
            using var release = new ManualResetEventSlim();
            using var provider = new SodaMusicMediaProvider(_ =>
            {
                observed.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(4));
                return playing;
            }, (command, _, _, current) =>
            {
                if (command != MediaTransportCommand.Next || !current()) return false;
                Interlocked.Increment(ref calls);
                return true;
            });
            provider.Observe(playing, DateTimeOffset.UtcNow);
            provider.Start();
            try
            {
                await observed.Task.WaitAsync(TimeSpan.FromSeconds(2));
                var command = provider.TryExecuteCommandAsync(MediaTransportCommand.Next);
                await Task.Delay(delay);
                Assert.AreEqual(0, calls);
                Assert.AreEqual(!expected, command.IsCompleted);
                release.Set();
                Assert.AreEqual(expected, await command);
                await Task.Delay(40);
                Assert.AreEqual(expected ? 1 : 0, calls);
            }
            finally { release.Set(); }
        });

    [STATestMethod]
    public void Bug432_CancellingAnEnteredCallDoesNotPermitConcurrentNativeAccess() =>
        RunWithDispatcher(async () =>
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancellation = new CancellationTokenSource();
            using var release = new ManualResetEventSlim();
            int calls = 0;
            using var provider = new SodaMusicMediaProvider(_ => null, (_, _, token, _) =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(4));
                return !token.IsCancellationRequested;
            });
            provider.Observe(new SodaClientReading("A", "Artist", 3, 100, true), DateTimeOffset.UtcNow);
            var first = provider.TryExecuteCommandAsync(MediaTransportCommand.Next, cancellation.Token);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                cancellation.Cancel();
                Assert.IsFalse(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
                Assert.IsFalse(first.IsCompleted);
                Assert.AreEqual(1, calls);
            }
            finally { release.Set(); }
            Assert.IsFalse(await first);
            Assert.IsTrue(await provider.TryExecuteCommandAsync(MediaTransportCommand.Next));
            Assert.AreEqual(2, calls);
        });

    [STATestMethod]
    [DataRow("same")]
    [DataRow("returned")]
    [DataRow("newer")]
    [DataRow("returned-in-client")]
    [DataRow("newer-in-client")]
    [DataRow("toggle-then-play")]
    [DataRow("next-then-play")]
    public void Bug432_QueuedTransportBelongsOnlyToTheOriginalSelectionAndCurrentIntent(string change) =>
        RunWithDispatcher(async () =>
        {
            bool inClient = change.EndsWith("-in-client", StringComparison.Ordinal);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var continueClient = new ManualResetEventSlim(!inClient);
            var calls = new List<MediaTransportCommand>();
            using var provider = new SodaMusicMediaProvider(_ => null, (command, _, _, current) =>
            {
                entered.TrySetResult();
                if (!continueClient.Wait(TimeSpan.FromSeconds(3)) || !current()) return false;
                calls.Add(command);
                return true;
            });
            provider.Observe(new SodaClientReading("A", "Artist", 3, 100, true), DateTimeOffset.UtcNow);

            // Keep the service's real selection checks, shared transport queue and playback intent.
            using var catalog = new MediaSessionCatalog();
            catalog.Dispose();
            var service = (MediaSessionService)RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionService));
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            void Set(string field, object value) => typeof(MediaSessionService).GetField(field, flags)!.SetValue(service, value);
            var track = MediaSnapshot.Disconnected with
            {
                IsConnected = true, SourceId = provider.PrimarySourceId, Title = "A", Artist = "Artist", IsPlaying = true,
                CanPlayPause = true
            };
            var expected = new MediaPlaybackExpectation();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            Set("_catalog", catalog);
            Set("_selection", RuntimeHelpers.GetUninitializedObject(typeof(MediaSessionSelectionService)));
            Set("_sourceProviders", new IMediaSourceProvider[] { provider });
            Set("_sourceSnapshots", new Dictionary<IMediaSourceProvider, MediaSnapshot?> { [provider] = track });
            Set("_sessionSnapshot", MediaSnapshot.Disconnected);
            Set("_lastResolvedSnapshot", track);
            Set("<CurrentSnapshot>k__BackingField", track);
            Set("_transportCommands", new PanelAudioCommandQueue());
            Set("_playbackExpectation", expected);
            Set("_playbackConfirmationTimer", timer);
            Set("_qqOwner", new QQMusicProcessRecovery());

            var read = HoldRead(provider);
            try
            {
                bool next = change == "next-then-play";
                var pause = change == "toggle-then-play" || next ? null : service.SetPlaybackAsync(false);
                Task first = pause ?? (next ? service.SkipNextAsync() : service.TogglePlayPauseAsync());
                if (inClient)
                {
                    read.Release();
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
                }
                // A -> another source -> A has the same current provider but a new version.
                if (change.StartsWith("returned", StringComparison.Ordinal))
                    Set("_transportSourceVersion", service.TransportSourceVersion + 2);
                var play = pause is null || change.StartsWith("newer", StringComparison.Ordinal)
                    ? service.SetPlaybackAsync(true) : null;
                if (!inClient) read.Release();
                continueClient.Set();
                await first;
                if (pause is not null) Assert.AreEqual(change == "same", await pause);
                if (play is not null)
                {
                    Assert.IsTrue(await play);
                    Assert.AreEqual(true, expected.PendingPlaying);
                }
                MediaTransportCommand[] wanted = change switch
                {
                    "same" => [MediaTransportCommand.Pause],
                    "next-then-play" => [MediaTransportCommand.Next],
                    _ => []
                };
                CollectionAssert.AreEqual(wanted, calls, string.Join(", ", calls));
            }
            finally { continueClient.Set(); timer.Stop(); }
        });

    [TestMethod]
    public void Bug1375_SkipRequiresAStableTrackAndDoesNotJumpTwiceAfterAutoAdvance()
    {
        var ended = MediaSnapshot.Disconnected with
        {
            IsConnected = true, SourceId = "SodaMusic.exe", Title = "A", Duration = 201, Position = 201
        };
        var next = ended with { Title = "B", Position = 0, IsPlaying = true };
        Assert.IsTrue(MediaSessionService.CanSkipDisplayedSodaTrack(ended, ended));
        Assert.IsFalse(MediaSessionService.CanSkipDisplayedSodaTrack(ended, next));
        Assert.IsFalse(MediaSessionService.CanSkipDisplayedSodaTrack(ended, ended with { IsPlaybackChanging = true }));
        Assert.IsFalse(MediaSessionService.CanSkipDisplayedSodaTrack(ended, ended with { Duration = 150 }));
        Assert.IsFalse(MediaSessionService.CanSkipDisplayedSodaTrack(ended, null));
        Assert.IsTrue(MediaSessionService.HasNewSodaTrack(ended, next));
        Assert.IsFalse(MediaSessionService.HasNewSodaTrack(ended, ended));
        Assert.IsFalse(MediaSessionService.HasNewSodaTrack(ended, next with { IsPlaybackChanging = true }));
        Assert.IsFalse(MediaSessionService.HasNewSodaTrack(ended, next with { SourceId = "other" }));
        Assert.IsFalse(MediaSessionService.HasNewSodaTrack(ended, next with { Title = "" }));
    }

    [TestMethod]
    public void Bug1375_OnlyReadySkipButtonsReceiveCommandsIncludingAtEndOfTrack()
    {
        Assert.IsTrue(NativeMediaTransport.CanSkipSoda("next", Status.Stopped, true, false));
        Assert.IsTrue(NativeMediaTransport.CanSkipSoda("previous", Status.Playing, false, true));
        Assert.IsTrue(NativeMediaTransport.CanSkipSoda("next", null, null, null));
        Assert.IsFalse(NativeMediaTransport.CanSkipSoda("next", Status.Changing, true, true));
        Assert.IsFalse(NativeMediaTransport.CanSkipSoda("previous", Status.Closed, true, true));
        Assert.IsFalse(NativeMediaTransport.CanSkipSoda("next", Status.Playing, false, true));
        Assert.IsFalse(NativeMediaTransport.CanSkipSoda("previous", Status.Playing, true, false));
        Assert.IsFalse(SodaClientControls.CanUseSkipButton(0x801));
        Assert.IsFalse(SodaClientControls.CanUseSkipButton(0x800));
        Assert.IsFalse(SodaClientControls.CanUseSkipButton(1));
        Assert.IsTrue(SodaClientControls.CanUseSkipButton(4));
        Assert.IsTrue(SodaClientControls.CanUseSkipButton(null));
    }

    [STATestMethod]
    public void Bug1375_NaturalSongChangeDoesNotStartAFooterScanDuringAShortNativeGap() =>
        RunWithDispatcher(async () =>
        {
            var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var provider = new SodaMusicMediaProvider(_ =>
            {
                firstRead.TrySetResult();
                return new("A", "Singer", 200, 200, true);
            }, (_, _, _, _) => false);
            var native = MediaSnapshot.Disconnected with
            {
                IsConnected = true, IsPlaying = true, SourceId = provider.PrimarySourceId, Title = "A"
            };
            provider.UpdateSessionSnapshot(native);
            provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected);
            provider.ForceRefreshNow();
            await Task.Delay(230);
            provider.UpdateSessionSnapshot(native with { Title = "B" });
            Assert.IsFalse(firstRead.Task.IsCompleted);
            provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected);
            await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(2));
        });

    [STATestMethod]
    public void Bug1367_SessionDropoutDefersTheFooterWithoutHoldingTheCommandSlot() =>
        RunWithDispatcher(async () =>
        {
            var firstRead = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var provider = new SodaMusicMediaProvider(_ =>
            {
                firstRead.TrySetResult(SodaClientControls.PassiveReadDelay());
                return new SodaClientReading("A", "Artist", 21, 200, true);
            }, (_, _, _, _) => false);
            provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected with
            {
                IsConnected = true, IsPlaying = true, SourceId = provider.PrimarySourceId, Title = "A"
            });
            Assert.IsTrue(await SodaClientControls.SendSystemAsync(_ => Task.FromResult(true), () => true));
            provider.UpdateSessionSnapshot(MediaSnapshot.Disconnected);
            await Task.Delay(220);
            var slot = HoldRead(provider);
            slot.Release();

            // Another command renews the deadline while the first retry is pending.
            Assert.IsTrue(await SodaClientControls.SendSystemAsync(_ => Task.FromResult(true), () => true));
            provider.ForceRefreshNow();
            Assert.AreEqual(0, await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(2)),
                "The footer entered Chromium during a post-command repaint.");
        });

    [TestMethod]
    public async Task Bug980_NativeCommandLeavesAnIntervalBeforePassiveRendererProbes()
    {
        Assert.IsTrue(await SodaClientControls.SendSystemAsync(_ => Task.FromResult(true), () => true));
        Assert.IsTrue(SodaClientControls.PassiveReadDelay() is > 0 and <= 500);
        Assert.AreEqual(1, SodaClientControls.SharedAccess.CurrentCount);
        await Task.Delay(520);
        Assert.AreEqual(0, SodaClientControls.PassiveReadDelay());
    }
}
