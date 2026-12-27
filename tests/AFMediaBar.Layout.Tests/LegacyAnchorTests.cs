using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.Win32;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>早期版本中的行为与资源回归。 / Behavior and resource regressions from earlier releases.</summary>
[TestClass]
[DoNotParallelize]
public sealed class LegacyAnchorTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly TimeSpan TimeoutLimit = TimeSpan.FromSeconds(3);

    private static string Read(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
                return File.ReadAllText(Path.Combine(dir.FullName, "src", "AFMediaBar", relative));
        }
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    private static string Section(string path, string begin, string end)
    {
        var source = Read(path);
        int start = source.IndexOf(begin, StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, $"{path}: missing {begin}");
        int stop = source.IndexOf(end, start, StringComparison.Ordinal);
        Assert.IsTrue(stop > start, $"{path}: missing {end}");
        return Regex.Replace(source[start..stop], @"\s+", " ");
    }

    [DataTestMethod]
    [DataRow(nameof(AimpMediaProvider), "sent")]
    [DataRow(nameof(LxMusicMediaProvider), "response.IsSuccessStatusCode")]
    public async Task Bug026_SuccessfulSeeksWakeWaitingPollsAndCoalesceWhileBusy(string type, string success)
    {
        // Native transport and loopback HTTP must stay disconnected. Pin the seek branch separately.
        var seek = Section($"Classes/Services/Media/{type}.cs", "Task<bool> TrySeekAsync(", "public void ForceRefreshNow");
        StringAssert.Contains(seek.Replace("{ ", "").Replace("} ", ""), $"if ({success}) SignalWake(); return ");

        using IDisposable provider = type == nameof(AimpMediaProvider)
            ? new AimpMediaProvider(null!, null!, Dispatcher.CurrentDispatcher)
            : new LxMusicMediaProvider(null!, null!, Dispatcher.CurrentDispatcher);
        using var lifetime = new CancellationTokenSource(TimeoutLimit);
        Task Poll() => (Task)provider.GetType().GetMethod("WaitNextPollAsync", Members)!
            .Invoke(provider, new object[] { Timeout.Infinite, lifetime.Token })!;
        void Wake() => provider.GetType().GetMethod("SignalWake", Members)!.Invoke(provider, null);

        var waiting = Poll();
        Assert.IsFalse(waiting.IsCompleted);
        Wake();
        await waiting.WaitAsync(TimeoutLimit);
        Wake();
        Wake();
        await Poll().WaitAsync(TimeoutLimit);
        var next = Poll();
        Assert.IsFalse(next.IsCompleted, "A burst of wake-ups should not create a backlog of extra polls.");
        Wake();
        await next.WaitAsync(TimeoutLimit);
    }

    [TestMethod]
    public async Task Bug029_FocusReplacementsAndCloseRetirePendingCommandsAndLateReadbacks()
    {
        const string path = "Views/Windows/FocusLyricsWindow.cs";
        var seek = Section(path, "case \"seek\"", "var error = result");
        StringAssert.Contains(Read(path), "volatile bool _closed");
        StringAssert.Contains(seek, "var version = Interlocked.Increment(ref _seekVersion);");
        StringAssert.Contains(seek, "bool Current() => !_closed && version == Volatile.Read(ref _seekVersion) && track == _trackId;");
        StringAssert.Contains(seek, "SeekWithReadbackAsync(target, Current)");
        StringAssert.Contains(seek, "if (!Current() || !IsPageReady || ShouldSuspendBrowser || _suspendInFlight");
        StringAssert.Contains(seek, "error = \"seekUnavailable\"");
        StringAssert.Contains(seek, "_core is not { IsSuspended: false }");

        // Use one shared request so only the Focus lifetime guard can reject a stale result.
        var coordinator = new MediaSeekCoordinator();
        var request = coordinator.Begin();
        var readback = new TaskCompletionSource<SeekDispatchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int version = 1;
        bool closed = false;
        var sent = new List<int>();
        Task<SeekDispatchResult> Seek(int current) => coordinator.RunAsync(request,
            () => !closed && current == Volatile.Read(ref version), _ =>
            {
                sent.Add(current);
                return current == 1 ? readback.Task : Task.FromResult(SeekDispatchResult.Verified);
            }, default);

        var pending = Seek(version);
        CollectionAssert.AreEqual(new[] { 1 }, sent);
        var skipped = Seek(Interlocked.Increment(ref version));
        var latest = Seek(Interlocked.Increment(ref version));
        readback.SetResult(SeekDispatchResult.Verified);
        Assert.AreEqual(SeekDispatchResult.Failed, await pending.WaitAsync(TimeoutLimit));
        Assert.AreEqual(SeekDispatchResult.Failed, await skipped.WaitAsync(TimeoutLimit));
        Assert.AreEqual(SeekDispatchResult.Verified, await latest.WaitAsync(TimeoutLimit));
        closed = true;
        Assert.AreEqual(SeekDispatchResult.Failed, await Seek(version).WaitAsync(TimeoutLimit));
        CollectionAssert.AreEqual(new[] { 1, 3 }, sent);
    }

    [STATestMethod]
    public void Bug043_AudioCallbacksMarshalToThePanelAndRetireQueuedFeedbackOnClose()
    {
        var panel = (TaskbarFullPanelWindow)RuntimeHelpers.GetUninitializedObject(typeof(TaskbarFullPanelWindow));
        typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(panel, null);
        var text = new TextBlock { Visibility = Visibility.Collapsed };
        NameScope.SetNameScope(panel, new NameScope());
        panel.RegisterName("AudioFeedbackText", text);
        using var lifetime = new CancellationTokenSource();
        void Set(string field, object value) => panel.GetType().GetField(field, Members)!.SetValue(panel, value);
        object? Invoke(string name, params object[] args) => panel.GetType().GetMethod(name, Members)!.Invoke(panel, args);
        void Worker(Action action) => Task.Run(action).WaitAsync(TimeoutLimit).GetAwaiter().GetResult();
        void Drain() => panel.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        const string key = "Panel.Feedback.ReadFailed";
        void Show() => Invoke("ShowAudioFeedback", key, true, Array.Empty<object>());

        // Detached controls only. Mark the refresh as busy to stop before any audio-device access.
        Set("_interactionLifetime", lifetime);
        Set("_isRefreshingAudio", true);
        try
        {
            Task? refresh = null;
            Worker(() => refresh = (Task)Invoke("RefreshAudioCoreAsync", true)!);
            Assert.IsFalse(refresh!.IsCompleted, "The UI thread has not dispatched the refresh yet.");
            Worker(Show);
            Assert.AreEqual(Visibility.Collapsed, text.Visibility);
            Drain();
            refresh.WaitAsync(TimeoutLimit).GetAwaiter().GetResult();
            Assert.AreEqual(Visibility.Visible, text.Visibility);
            Assert.AreEqual(Translations.Format(key), text.Text);

            Worker(() => Invoke("HideAudioFeedback"));
            Assert.AreEqual(Visibility.Visible, text.Visibility);
            Drain();
            Assert.AreEqual(Visibility.Collapsed, text.Visibility);
            Worker(Show);
            Set("_isClosing", true);
            Drain();
            Assert.AreEqual(Visibility.Collapsed, text.Visibility);
        }
        finally
        {
            lifetime.Cancel();
            Drain();
        }
    }

    [TestMethod]
    public void Bug043_AudioRefreshRechecksTheDispatcherAfterReadingDevices()
    {
        var refresh = Section("Views/Windows/TaskbarFullPanelWindow.Interactions.cs",
            "private async Task RefreshAudioCoreAsync(", "private void ApplyAudioVolumeResult(");
        StringAssert.Contains(refresh, "if (!Dispatcher.CheckAccess())");
        StringAssert.Contains(refresh, "await Dispatcher.InvokeAsync(() => RefreshAudioCoreAsync(force)).Task.Unwrap()");
        StringAssert.Contains(refresh, "if (_isClosing || Dispatcher.HasShutdownStarted || _interactionLifetime.IsCancellationRequested");
        StringAssert.Contains(refresh, "version != _audioRefreshVersion || source != _snapshot.SourceId");
        StringAssert.Contains(refresh, "catch (ObjectDisposedException)");
        StringAssert.Contains(refresh, "if (Dispatcher.CheckAccess()) Commit(); else if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.BeginInvoke((Action)Commit);");
        StringAssert.Contains(refresh, "devices => Post(AudioReadPart.Devices");
        StringAssert.Contains(refresh, "volume => Post(AudioReadPart.Volume");
        StringAssert.Contains(refresh, "part => Post(part,");
    }

    [TestMethod]
    public void Bug057_ReleaseKeepsNativeDllsExternalAndPrunesOnlyWhenTheRootLoaderExists()
    {
        var project = XDocument.Parse(Read("AFMediaBar.csproj"));
        var extract = project.Descendants("IncludeNativeLibrariesForSelfExtract").Single();
        Assert.AreEqual("false", extract.Value);
        var release = extract.Parent!;
        Assert.AreEqual("true", release.Element("PublishSingleFile")?.Value);
        const string scope = "'$(Configuration)' == 'Release' and '$(RuntimeIdentifier)' == 'win-x64'";
        Assert.AreEqual(scope, (string?)release.Attribute("Condition"));

        var prune = project.Descendants("Target").Single(x => (string?)x.Attribute("Name") == "PruneDuplicateWebView2RuntimesDir");
        Assert.AreEqual("Publish", (string?)prune.Attribute("AfterTargets"));
        Assert.AreEqual(scope + " and Exists('$(PublishDir)WebView2Loader.dll') and Exists('$(PublishDir)runtimes')",
            (string?)prune.Attribute("Condition"));
        Assert.AreEqual("$(PublishDir)runtimes", (string?)prune.Elements("RemoveDir").Single().Attribute("Directories"));
    }

    [TestMethod]
    public void Bug046_DisposeInvalidatesTheOwnedProcessHandleEvenWhenRepeated()
    {
        using var owned = new ProcessMemory(Environment.ProcessId);
        Assert.IsTrue(owned.IsValid);
        owned.Dispose();
        owned.Dispose();
        Assert.IsFalse(owned.IsValid);
        var release = Section("Classes/Services/Win32/Memory.cs", "private void Dispose(bool disposing)", "public byte[] ReadBytes(");
        StringAssert.Contains(release, "Interlocked.Exchange(ref _process, nint.Zero)");
        StringAssert.Contains(release, "CloseHandle(handle)");
    }

    private sealed class SdkClients(HttpClient catalog, Func<HttpClient> getShare)
    {
        public readonly HttpClient Catalog = catalog;
        public HttpClient Share => getShare();
    }

    [TestMethod]
    public void Bug046_SdkTimeoutCoversFieldsAndPropertiesWithoutExtendingShorterBudgets()
    {
        using var catalog = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        using var share = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var clients = new SdkClients(catalog, () => share);
        LyricifyHttpTimeoutConfig.EnsureConfigured(clients);
        Assert.AreEqual(TimeSpan.FromSeconds(7), clients.Catalog.Timeout);
        Assert.AreEqual(TimeSpan.FromSeconds(3), clients.Share.Timeout);
        share.Timeout = TimeSpan.FromSeconds(100);
        LyricifyHttpTimeoutConfig.EnsureConfigured(clients);
        Assert.AreEqual(TimeSpan.FromSeconds(7), clients.Share.Timeout);
    }

    [TestMethod]
    public void Bug091_KuwoOwnershipChecksUseTheProcessNameWithoutRequestingExitStatus()
    {
        Assert.IsFalse(KuwoSharedMemory.IsKuwoProcess(Environment.ProcessId));
        Assert.IsFalse(KuwoSharedMemory.IsKuwoProcess(-1));
        var find = Section("Classes/Services/Media/KuwoClientControls.cs", " FindCurrent(CancellationToken token)",
            "internal static KuwoPlayerReading? ParseCaption(");
        var owner = Section("Classes/Services/Media/KuwoSharedMemory.cs", "internal static bool IsKuwoProcess(",
            "[DllImport(");
        StringAssert.Contains(find, "GetWindowThreadProcessId(");
        StringAssert.Contains(find, "KuwoSharedMemory.IsKuwoProcess(pid)");
        StringAssert.Contains(owner, "process.ProcessName.Equals(");
        Assert.IsFalse(find.Contains(".HasExited", StringComparison.Ordinal));
        Assert.IsFalse(owner.Contains(".HasExited", StringComparison.Ordinal));
    }
}
