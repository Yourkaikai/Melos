using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace AFMediaBar.Views.Windows;

/// <summary>Hosts the local focus stage on a secondary display and follows the active media session.</summary>
public sealed class FocusLyricsWindow : Window
{
    private const string HostName = "focus.melos.example";
    private const string PageUrl = "https://" + HostName + "/focus.html";
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/microsoft-edge/webview2/#download-section";
    // Focus mode only serves local virtual-host assets and cancels all external navigations,
    // so disable Chromium component downloads and background network traffic.
    private const string BrowserArguments = "--disable-component-update --disable-background-networking";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static FocusLyricsWindow? _current;

    private readonly MediaSessionService _media;
    private readonly MemoryPruneCoordinator? _pruneCoordinator;
    private readonly WebView2 _browser;
    private CoreWebView2? _core;
    private FocusState? _lastState;
    private LyricDocument? _lastDocument;
    private (string Source, string Title, string Artist, bool Connected) _displayedTrack;
    private long _trackId;
    private long _lastSentAt;
    private bool _fullScreen = true;
    private bool _placementQueued;
    private bool _backgroundPruned;
    private int _suspendVersion;
    private bool _ready;
    private bool _closed;

    private bool ShouldSuspendBrowser => WindowState == WindowState.Minimized || _backgroundPruned;

    private FocusLyricsWindow(MediaSessionService media)
    {
        _media = media;
        _pruneCoordinator = MemoryPruneCoordinator.Current;
        SetResourceReference(TitleProperty, "Loc.Panel.Utility.FocusLyrics");
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Black;
        Width = 960;
        Height = 600;
        _browser = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.Black,
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AFMediaBar", "FocusWebView2"),
                AdditionalBrowserArguments = BrowserArguments
            }
        };
        Content = _browser;
        _media.SnapshotChanged += OnSnapshotChanged;
        if (_pruneCoordinator is not null)
        {
            _backgroundPruned = _pruneCoordinator.CurrentLevel >= MemoryPruneLevel.DisplayOff;
            _pruneCoordinator.LevelChanged += OnPruneLevelChanged;
        }
        Loaded += InitializePage;
        DpiChanged += (_, _) => QueueFullScreenPlacement();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public static void Open(MediaSessionService media)
    {
        if (_current is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            if (existing._ready) existing._browser.Focus();
            return;
        }

        var monitor = SelectStartupMonitor();
        var window = new FocusLyricsWindow(media);
        _current = window;
        // Move the HWND first so WPF initializes the child browser at the target display's DPI.
        new WindowInteropHelper(window).EnsureHandle();
        window.PlaceOnMonitor(monitor);
        window.Show();
        window.PlaceOnMonitor(monitor);
        window.Activate();
    }

    public static void CloseCurrent() => _current?.Close();

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(QueueFullScreenPlacement);

    private void QueueFullScreenPlacement()
    {
        if (_closed || !_fullScreen || _placementQueued) return;
        _placementQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _placementQueued = false;
            if (_closed || !_fullScreen || WindowState == WindowState.Minimized) return;
            PlaceOnMonitor(MonitorUtil.GetMonitor(new WindowInteropHelper(this).Handle));
        }, DispatcherPriority.ContextIdle);
    }

    private static MonitorUtil.MonitorInfo SelectStartupMonitor()
    {
        var foreground = MonitorUtil.GetMonitor(NativeMethods.GetForegroundWindow());
        if (!foreground.isPrimary && foreground.monitorArea.Width > 0)
            return foreground;
        var secondary = MonitorUtil.GetMonitors().FirstOrDefault(m => !m.isPrimary && m.monitorArea.Width > 0);
        return secondary.monitorArea.Width > 0 ? secondary : foreground;
    }

    private void PlaceOnMonitor(MonitorUtil.MonitorInfo monitor)
    {
        var area = _fullScreen ? monitor.monitorArea : monitor.workArea;
        if (area.Width <= 0 || area.Height <= 0)
        {
            WindowState = _fullScreen ? WindowState.Maximized : WindowState.Normal;
            return;
        }

        int width = (int)(_fullScreen ? area.Width : area.Width * 0.82);
        int height = (int)(_fullScreen ? area.Height : area.Height * 0.82);
        NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, 0,
            (int)(area.Left + (area.Width - width) / 2), (int)(area.Top + (area.Height - height) / 2),
            width, height, NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    private void ToggleFullScreen()
    {
        var monitor = MonitorUtil.GetMonitor(new WindowInteropHelper(this).Handle);
        _fullScreen = !_fullScreen;
        WindowState = WindowState.Normal;
        WindowStyle = _fullScreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = _fullScreen ? ResizeMode.NoResize : ResizeMode.CanResize;
        PlaceOnMonitor(monitor);
        PublishState();
    }

    private async void InitializePage(object sender, RoutedEventArgs e)
    {
        Loaded -= InitializePage;
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "Assets", "Focus");
            if (!File.Exists(Path.Combine(folder, "focus.html")))
                throw new FileNotFoundException("Missing focus.html", folder);

            await _browser.EnsureCoreWebView2Async();
            if (_closed) return;
            _core = _browser.CoreWebView2;
            _core.Settings.AreDefaultContextMenusEnabled = false;
            _core.Settings.AreDevToolsEnabled = false;
            _core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            _core.Settings.IsZoomControlEnabled = false;
            _core.Settings.IsStatusBarEnabled = false;
            _core.SetVirtualHostNameToFolderMapping(HostName, folder, CoreWebView2HostResourceAccessKind.Deny);
            _core.NavigationStarting += OnNavigationStarting;
            _core.NavigationCompleted += OnNavigationCompleted;
            _core.WebMessageReceived += OnWebMessage;
            _core.ProcessFailed += OnProcessFailed;
            _core.Navigate(PageUrl);
            if (ShouldSuspendBrowser)
                SyncBrowserSuspension();
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            ShowError(ex.Message, "Focus.WebView2Missing", offerRuntimeDownload: true);
        }
        catch (NotImplementedException ex)
        {
            ShowError(ex.Message, "Focus.WebView2TooOld", offerRuntimeDownload: true);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private static bool IsFocusPage(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.GetLeftPart(UriPartial.Path) == PageUrl;

    private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e) =>
        e.Cancel = !IsFocusPage(e.Uri);

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            ShowError(e.WebErrorStatus.ToString());
    }

    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
            CoreWebView2ProcessFailedKind.RenderProcessExited)
            ShowError(e.ProcessFailedKind.ToString());
    }

    private void ShowError(string reason, string messageKey = "Focus.Unavailable", bool offerRuntimeDownload = false)
    {
        if (_closed || Content != _browser) return;
        AppLogService.Current?.Warn("FocusLyrics", reason);
        _ready = false;
        var close = new Button { Content = Translations.Get("Settings.Window.Close"),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 20, 0, 0), MinWidth = 88 };
        close.Click += (_, _) => Close();
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock
        {
            Text = Translations.Get(messageKey),
            Foreground = Brushes.White,
            FontSize = 18,
            MaxWidth = 560,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        if (offerRuntimeDownload)
        {
            var download = new Button
            {
                Content = Translations.Get("Focus.WebView2Download"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 0)
            };
            download.Click += (_, _) => ExternalLinkLauncher.TryOpen(WebView2DownloadUrl);
            panel.Children.Add(download);
        }
        panel.Children.Add(close);
        Content = panel;
        close.Focus();
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closed || Content != _browser || !IsFocusPage(e.Source)) return;
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var message = document.RootElement;
            if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String)
                return;

            var snapshot = _media.CurrentSnapshot;
            switch (type.GetString())
            {
                case "initializationFailed" when !_ready:
                    var reason = message.TryGetProperty("reason", out var detail) && detail.ValueKind == JsonValueKind.String
                        ? detail.GetString() : null;
                    ShowError(reason ?? "Focus stage initialization failed.", "Focus.StageInitializationFailed");
                    break;
                case "ready":
                    _ready = true;
                    _lastState = null;
                    if (ShouldSuspendBrowser)
                    {
                        SyncBrowserSuspension();
                    }
                    else
                    {
                        PublishState();
                        if (IsActive) _browser.Focus();
                    }
                    break;
                case "close":
                    _ = Dispatcher.BeginInvoke(new Action(() => { if (!_closed) Close(); }));
                    break;
                case "toggleFullscreen":
                    ToggleFullScreen();
                    break;
                case "togglePlayback" when snapshot is { IsConnected: true, CanPlayPause: true } &&
                    MatchesDisplayedTrack(message, snapshot):
                    if (message.TryGetProperty("play", out var play) &&
                        play.ValueKind is JsonValueKind.True or JsonValueKind.False && play.GetBoolean() != snapshot.IsPlaying)
                        await _media.SetPlaybackAsync(play.GetBoolean());
                    break;
                case "seek" when snapshot is { IsConnected: true, CanSeek: true } && MatchesDisplayedTrack(message, snapshot):
                    if (message.TryGetProperty("position", out var position) && position.ValueKind == JsonValueKind.Number &&
                        position.TryGetDouble(out var target) && double.IsFinite(target))
                        await _media.SeekAsync(target);
                    break;
            }
        }
        catch (Exception ex)
        {
            if (!_closed) AppLogService.Current?.Warn("FocusLyrics", ex.Message);
        }
    }

    private bool MatchesDisplayedTrack(JsonElement message, MediaSnapshot snapshot) =>
        _ready && IsSameRecording(snapshot) &&
        message.TryGetProperty("trackId", out var id) && id.ValueKind == JsonValueKind.Number &&
        id.TryGetInt64(out var value) && value == _trackId;

    private bool IsSameRecording(MediaSnapshot snapshot) =>
        _displayedTrack == (snapshot.SourceId, snapshot.Title, snapshot.Artist, snapshot.IsConnected) &&
        (_lastState is not { Duration: > 0 } last || snapshot.Duration <= 0 ||
         Math.Abs(last.Duration - snapshot.Duration) < 2);

    private void OnSnapshotChanged(object? sender, MediaSnapshot e)
    {
        if (Dispatcher.CheckAccess()) PublishState();
        else Dispatcher.InvokeAsync(PublishState, DispatcherPriority.Background);
    }

    private void OnPruneLevelChanged(object? sender, MemoryPruneLevelChangedEventArgs e)
    {
        if (_closed) return;
        var pruned = e.Level >= MemoryPruneLevel.DisplayOff;
        if (_backgroundPruned == pruned) return;
        _backgroundPruned = pruned;
        SyncBrowserSuspension();
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        SyncBrowserSuspension();
    }

    private void SyncBrowserSuspension()
    {
        if (_browser is null || _closed) return;
        var version = ++_suspendVersion;
        if (ShouldSuspendBrowser)
        {
            _browser.Visibility = Visibility.Hidden;
            if (_core is { IsSuspended: false } core)
                _ = SuspendBrowserAsync(core, version);
            return;
        }

        _browser.Visibility = Visibility.Visible;
        if (_core is { IsSuspended: true } suspendedCore)
        {
            try
            {
                suspendedCore.Resume();
            }
            catch (Exception ex)
            {
                if (!_closed) AppLogService.Current?.Warn("FocusLyrics", $"恢复 WebView2 失败 / WebView2 resume failed: {ex.Message}");
            }
        }

        _lastState = null;
        PublishState();
    }

    private async Task SuspendBrowserAsync(CoreWebView2 core, int version)
    {
        try
        {
            // Let WPF propagate Visibility.Hidden to CoreWebView2Controller.IsVisible before TrySuspendAsync,
            // which requires IsVisible == false and otherwise fails with ERROR_INVALID_STATE.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            if (_closed || version != _suspendVersion || !ShouldSuspendBrowser ||
                !ReferenceEquals(_core, core) || _browser.Visibility == Visibility.Visible || core.IsSuspended)
                return;

            await core.TrySuspendAsync();
            if (!_closed && ReferenceEquals(_core, core) && !ShouldSuspendBrowser && core.IsSuspended)
                SyncBrowserSuspension();
        }
        catch (Exception ex)
        {
            if (!_closed) AppLogService.Current?.Warn("FocusLyrics", $"挂起 WebView2 失败 / WebView2 suspend failed: {ex.Message}");
        }
    }

    private void PublishState()
    {
        if (!_ready || _core is null || _closed || ShouldSuspendBrowser || _core.IsSuspended) return;
        var snapshot = _media.CurrentSnapshot ?? MediaSnapshot.Disconnected;
        var now = Stopwatch.GetTimestamp();
        var rate = snapshot.Duration <= 0 || snapshot.TimelineUpdatedAt == DateTimeOffset.MinValue
            ? 0 : snapshot.PlaybackRate > 0 ? snapshot.PlaybackRate : 1;
        if (!IsSameRecording(snapshot))
        {
            _displayedTrack = (snapshot.SourceId, snapshot.Title, snapshot.Artist, snapshot.IsConnected);
            _trackId++;
        }
        var state = new FocusState(_trackId, snapshot.Title, snapshot.Artist, snapshot.IsConnected, snapshot.IsPlaying,
            snapshot.CanPlayPause, snapshot.CanSeek, TaskbarExperiencePolicy.GetPosition(snapshot, DateTimeOffset.UtcNow),
            snapshot.Duration, rate, _fullScreen) { PositionLimit = snapshot.AppleMusicClock?.Limit };
        var lyrics = snapshot.Lyrics?.Document;
        bool sendLyrics = _lastState is null || !ReferenceEquals(_lastDocument, lyrics) ||
            _lastState.TrackId != state.TrackId;
        if (!sendLyrics && _lastState is { } last && (state with { Position = last.Position }) == last)
        {
            // The page extrapolates its own clock. Send seeks, rate changes and drift greater than
            // one 120 Hz frame. Paused positions are authoritative down to the original precision.
            var projected = last.IsPlaying
                ? Math.Min(last.PositionLimit ?? last.Duration, last.Position + Stopwatch.GetElapsedTime(_lastSentAt, now).TotalSeconds * last.PlaybackRate)
                : last.Position;
            if (Math.Abs(state.Position - projected) <= (last.IsPlaying ? 1.0 / 120 : 0)) return;
        }

        var message = sendLyrics ? state with
        {
            Lyrics = (lyrics?.Lines ?? []).Select(line => new
            {
                line.Text, line.Start, line.End, Words = line.Words.Count > 0 ? line.Words : null
            })
        } : state;
        try
        {
            _core.PostWebMessageAsJson(JsonSerializer.Serialize(message, JsonOptions));
            _lastState = state;
            _lastSentAt = now;
            _lastDocument = lyrics;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // The page handles Escape while focused so its open popovers can dismiss first.
        if (e.Key == Key.Escape && !_ready)
        {
            e.Handled = true;
            Close();
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _suspendVersion++;
        _current = null;
        _media.SnapshotChanged -= OnSnapshotChanged;
        if (_pruneCoordinator is not null)
            _pruneCoordinator.LevelChanged -= OnPruneLevelChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Loaded -= InitializePage;
        if (_core is not null)
        {
            _core.NavigationStarting -= OnNavigationStarting;
            _core.NavigationCompleted -= OnNavigationCompleted;
            _core.WebMessageReceived -= OnWebMessage;
            _core.ProcessFailed -= OnProcessFailed;
            _core = null;
        }
        _browser.Dispose();
        (_pruneCoordinator ?? MemoryPruneCoordinator.Current)?.RequestTrim(MemoryTrimTrigger.FocusWindowClosed);
        base.OnClosed(e);
    }

    private sealed record FocusState(long TrackId, string Title, string Artist, bool IsConnected, bool IsPlaying,
        bool CanPlayPause, bool CanSeek, double Position, double Duration, double PlaybackRate, bool IsFullScreen)
    {
        public string Type => "state";
        public double? PositionLimit { get; init; }
        public IEnumerable<object>? Lyrics { get; init; }
    }
}
