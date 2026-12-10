using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using Windows.Media.Control;
using Windows.Media;
using WindowsMediaController;
using static WindowsMediaController.MediaManager;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 协调媒体会话目录、来源选择、快照构建和来源扩展，并向 ViewModel 发布统一状态。
/// Coordinates the session catalog, source selection, snapshot building, and source enrichers,
/// publishing a unified state to ViewModels.
/// </summary>
public sealed partial class MediaSessionService : IDisposable, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    private readonly MediaSessionCatalog _catalog;
    private readonly MediaSessionSelectionService _selection;
    private readonly MediaSnapshotBuilder _snapshotBuilder;
    private readonly IReadOnlyList<IMediaSourceProvider> _sourceProviders;
    private readonly MediaSourceActivationService _sourceActivator;
    private readonly RunningPlayerDiagnosticService? _diagnosticService;
    private readonly Dispatcher _dispatcher;
    private readonly object _publishGate = new();
    private string? _selectedProviderKey;
    private readonly StandaloneMediaSelection _standaloneSelection = new();
    private IReadOnlyList<MediaSessionOption> _lastSessionOptions = Array.Empty<MediaSessionOption>();
    private IReadOnlyList<MediaSourceDescriptor> _lastDiscoveredSources = Array.Empty<MediaSourceDescriptor>();
    private string[] _lastDiscoveredSourceIds = Array.Empty<string>();
    private MediaSnapshot _sessionSnapshot = MediaSnapshot.Disconnected;
    private readonly Dictionary<IMediaSourceProvider, MediaSnapshot?> _sourceSnapshots = new();
    private readonly HashSet<IMediaSourceProvider> _uniqueSystemProviders = [];
    private bool _resolvedUsedSourceProvider;
    private MediaSnapshot _lastResolvedSnapshot = MediaSnapshot.Disconnected;
    private MediaSnapshot _lastSnapshot = MediaSnapshot.Disconnected;
    private readonly DispatcherTimer _systemResyncTimer;
    private readonly DispatcherTimer _appleSnapshotTimer;
    private static readonly TimeSpan[] SystemRetryDelays =
        [TimeSpan.FromMilliseconds(1200), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6)];
    private int _systemRetryIndex;
    private bool _waitingForManualSession;
    private readonly NativeSnapshotReads _nativeSnapshotReads = new();
    private MediaSession? _nativeCommandSession;
    private MediaSnapshot? _netEaseNativeReadback;
    private DateTimeOffset _netEaseNativeReadAt;
    private bool _checkingNetEaseReadback;
    private readonly QQMusicPlaybackMonitor _qqPlayback;
    private readonly QQMusicProcessRecovery _qqOwner = new();
    private long _lastQQRescan;
    private readonly QQMusicTrackPreview _qqTrackPreview = new();
    private readonly DispatcherTimer _qqPlaybackTimer;
    private readonly MediaPlaybackExpectation _playbackExpectation = new();
    private readonly DispatcherTimer _playbackConfirmationTimer;
    private readonly PanelAudioCommandQueue _transportCommands = new();
    private static readonly TimeSpan NormalQQPoll = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan PausedQQPoll = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan CommandQQPoll = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan FastFallbackTimelinePoll = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan NormalKugouTimelinePoll = TimeSpan.FromMilliseconds(1250);
    private static readonly TimeSpan NormalFoobarTimelinePoll = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan IdleFallbackTimelinePoll = TimeSpan.FromMilliseconds(2000);
    private long _lastQQCommand;
    private int _pendingQQNativeRefresh;
    private int _playbackIntent;
    private int _pendingRefresh;
    private int _artworkRefreshNeeded = 1;
    private string? _netEaseMetadataMismatchKey;
    private int _netEaseMetadataMismatchAttempts;
    private long _lastNetEaseMetadataRefreshTick;
    private MemoryPruneLevel _pruneLevel = MemoryPruneLevel.None;
    private string? _lastTrimmedActiveSourceId;
    private string? _lastRefreshErrorSignature;
    private volatile bool _isDisposed;

    /// <summary>最近一次写进日志的快照指纹；相同则不再重复记录（时间戳每次轮询都变，否则会刷屏）。/ Signature of the last logged snapshot; an identical one is not logged again, since the timestamp changes on every poll.</summary>
    private string? _loggedSnapshotSignature;

    /// <summary>最近一次写进日志的播放位置（秒），用于播放中每秒最多记一条进度。/ Playback position of the last logged line, in seconds, used to write at most one progress line per second while playing.</summary>
    private double _loggedPositionSeconds;

    /// <summary>播放中记录进度所需的最小位置变化（秒）。/ Smallest position change, in seconds, that earns a progress line while playing.</summary>
    private const double PositionLogStepSeconds = 1;

    /// <summary>当前运行中的媒体会话服务实例，供无法通过构造注入的任务栏胶囊预热跳转目标。 / Active media session service instance for taskbar capsule seek prewarm.</summary>
    internal static MediaSessionService? Current { get; private set; }

    /// <summary>最新的媒体快照。 / Latest published media snapshot.</summary>
    public MediaSnapshot? CurrentSnapshot { get; private set; }

    /// <summary>在 UI 线程上触发。 / Raised on the UI thread.</summary>
    public event EventHandler<MediaSnapshot>? SnapshotChanged;

    /// <summary>会话列表变化时在 UI 线程触发。 / Raised on the UI thread when the session list changes.</summary>
    public event Action<IReadOnlyList<MediaSessionOption>>? SessionsChanged;
    public event Action<IReadOnlyList<MediaSourceDescriptor>>? DiscoveredSourcesChanged;

    public string SelectedSourceId => _lastSnapshot.SourceId;
    public string SelectedSourceName => _lastSnapshot.SourceName;
    public IReadOnlyList<MediaSessionOption> CurrentSessionOptions => _lastSessionOptions;
    public IReadOnlyList<MediaSourceDescriptor> CurrentDiscoveredSources => _lastDiscoveredSources;

    /// <summary>
    /// 指示当前是否存在任一正在播放的媒体来源（涵盖 SMTC 会话以及网易云/AIMP/洛雪等独立提供器），供内存剪枝判定避免误剪。
    /// Indicates whether any media source (SMTC or standalone provider such as NetEase, AIMP, or LX Music) is currently playing.
    /// </summary>
    public bool IsAnyPlaybackActive
    {
        get
        {
            lock (_publishGate)
            {
                if (_lastSnapshot is { IsConnected: true, IsPlaying: true } ||
                    _lastResolvedSnapshot is { IsConnected: true, IsPlaying: true })
                {
                    return true;
                }

                foreach (var snapshot in _sourceSnapshots.Values)
                {
                    if (snapshot is { IsConnected: true, IsPlaying: true })
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }

    /// <summary>
    /// 指示当前媒体来源是否由用户手动锁定（手动选定了某个 SMTC 会话或独立提供器）。
    /// Indicates whether the current media source is manually pinned by the user.
    /// </summary>
    public bool HasManualSelection => _selectedProviderKey is not null || _selection.IsManualSelection;
    internal YouTubeMusicPage? SelectedYouTubePage => _sourceProviders.OfType<YouTubeMusicWebProvider>().FirstOrDefault()?.SelectedPage;

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "media-session-polls";

    /// <inheritdoc />
    public void Prune(MemoryPruneLevel level)
    {
        if (_isDisposed)
        {
            return;
        }

        _pruneLevel = level;
        UpdateQQPlaybackTimer();
        var current = CurrentSnapshot ?? _lastResolvedSnapshot;
        var kugou = current.IsConnected && KugouClientControls.IsSource(current.SourceId);
        UpdateKugouTimelineTimer(kugou, current.IsPlaying);
        var foobarNeedsTimeline = _lastResolvedSnapshot.IsConnected &&
                                  FoobarClientTimeline.IsSource(_lastResolvedSnapshot.SourceId) &&
                                  _lastResolvedSnapshot.Duration <= 0;
        UpdateFoobarTimelineTimer(foobarNeedsTimeline, _lastResolvedSnapshot.IsPlaying);
        UpdateAppleSnapshotTimer(current);
        if (level >= MemoryPruneLevel.Idle)
        {
            PruneInactiveSessionMetadata();
        }
    }

    /// <inheritdoc />
    void IPanelIdleMemoryPrunable.PruneAfterPanelIdle()
    {
        if (_isDisposed)
        {
            return;
        }

        PruneInactiveSessionMetadata();
    }

    /// <summary>
    /// 创建媒体协调器并接管目录、选择器和来源提供器的事件订阅；释放本服务时会按相反顺序解除订阅。
    /// Creates the media coordinator and owns subscriptions to the catalog, selector, and source providers; disposal removes them in reverse ownership order.
    /// </summary>
    public MediaSessionService(
        MediaSessionCatalog catalog,
        MediaSessionSelectionService selection,
        MediaSnapshotBuilder snapshotBuilder,
        IEnumerable<IMediaSourceProvider> sourceProviders,
        MediaSourceActivationService sourceActivator,
        RunningPlayerDiagnosticService? diagnosticService = null)
    {
        _catalog = catalog;
        _selection = selection;
        _snapshotBuilder = snapshotBuilder;
        Current = this;
        _qqPlayback = new QQMusicPlaybackMonitor(trackTimeline: snapshotBuilder.QQTimeline,
            recoveryCaption: () => _qqOwner.Generation > 0 ? _qqOwner.ReadCaption() : null);
        _qqPlayback.NativeStateChanged += OnQQNativeStateChanged;
        _sourceProviders = sourceProviders.ToArray();
        _sourceActivator = sourceActivator;
        _diagnosticService = diagnosticService;
        _dispatcher = Application.Current.Dispatcher;
        _appleSnapshotTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _appleSnapshotTimer.Tick += OnAppleSnapshotTick;
        _playbackConfirmationTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            { Interval = MediaPlaybackExpectation.ConfirmationTimeout };
        _playbackConfirmationTimer.Tick += OnPlaybackConfirmationTimeout;
        _kugouTimelineTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(1250) };
        _kugouTimelineTimer.Tick += OnKugouTimelineTick;
        _foobarTimelineTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = TimeSpan.FromMilliseconds(1000) };
        _foobarTimelineTimer.Tick += OnFoobarTimelineTick;
        _systemResyncTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _systemResyncTimer.Tick += OnSystemResyncTick;
        _qqPlaybackTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = NormalQQPoll
        };
        _qqPlaybackTimer.Tick += OnQQPlaybackTick;

        _catalog.ConnectionChanging += OnSystemConnectionChanging;
        _catalog.ConnectionChanged += OnSystemConnectionChanged;
        _catalog.AnyMediaPropertyChanged += OnAnyMediaPropertyChanged;
        _catalog.AnyPlaybackStateChanged += OnAnyPlaybackStateChanged;
        _catalog.AnySessionOpened += OnAnySessionOpened;
        _catalog.AnySessionClosed += OnAnySessionClosed;
        _catalog.FocusedSessionChanged += OnFocusedSessionChanged;
        _catalog.AnyTimelinePropertyChanged += OnAnyTimelinePropertyChanged;
        _selection.RefreshRequested += OnSelectionRefreshRequested;
        _snapshotBuilder.EnrichmentCompleted += OnSnapshotEnrichmentCompleted;
        SpotifyTransport.Current.ConnectionChanged += OnSpotifyConnectionChanged;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        foreach (var provider in _sourceProviders)
        {
            provider.SnapshotChanged += OnSourceSnapshotChanged;
            provider.Start();
        }

        _ = _catalog.ReconnectAsync();
    }

    /// <summary>
    /// 使用当前稳定会话目录立即重建并发布快照。
    /// Immediately rebuilds and publishes a snapshot from the current stable session catalog.
    /// </summary>
    public void RefreshNow() => RefreshSnapshot(refreshMetadata: true);

    /// <summary>
    /// 唤醒独立提供器并请求新的 Windows 会话目录。
    /// Wakes the standalone providers and requests a new Windows session directory.
    /// </summary>
    public void Reconnect() => _ = ReconnectAsync();

    public Task ReconnectAsync()
    {
        if (_isDisposed) return Task.CompletedTask;
        foreach (var provider in _sourceProviders.OfType<IControllableMediaSourceProvider>())
        {
            provider.ForceRefreshNow();
        }

        return RequestSystemReconnectAsync();
    }

    /// <summary>Reacquire GSMTC after Explorer recreates the taskbar. Independent providers keep running.</summary>
    internal void ReconnectSystemSessions() => _ = RequestSystemReconnectAsync();

    private Task RequestSystemReconnectAsync()
    {
        if (_isDisposed) return Task.CompletedTask;
        _systemResyncTimer.Stop();
        _systemRetryIndex = 0;
        _qqPlayback.ResetNativeConnection();
        return _catalog.ReconnectAsync();
    }

    /// <summary>
    /// 清除用户的手动媒体源锁定并立即恢复自动跟随（优先音乐播放器）。
    /// Clears any manual media-source pin and immediately restores automatic source following.
    /// </summary>
    public void ClearManualSelection()
    {
        if (_isDisposed)
        {
            return;
        }

        _selectedProviderKey = null;
        _waitingForManualSession = false;
        _standaloneSelection.Clear();
        _selection.ClearSelection();
        Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
        RefreshSessionList();
        if (!_sessionSnapshot.IsConnected)
        {
            PublishResolved(ResolveSnapshot(_sessionSnapshot));
        }
    }

    /// <summary>
    /// 将单个被允许列表排除的来源加入允许列表、持久化设置，并立即触发重连刷新。
    /// Adds a single source identifier to the SMTC allow-list, persists settings, and immediately reconnects.
    /// </summary>
    public void AllowSourceAndRefresh(string sourceId) => _ = AllowSourceAndRefreshAsync(sourceId);

    public Task AllowSourceAndRefreshAsync(string sourceId)
    {
        if (_isDisposed || string.IsNullOrWhiteSpace(sourceId) || MediaSourceKindPolicy.IsBlockedSource(sourceId))
        {
            return Task.CompletedTask;
        }

        var trimmed = sourceId.Trim();
        var current = SettingsManager.Current.SmtcSourceFilter.Normalize();
        if (current.Enabled && !MediaSourceFilterPolicy.IsAllowed(trimmed, current))
        {
            var updated = (current.AllowedSourceIds ?? []).Append(trimmed).ToArray();
            SettingsManager.SetSmtcSourceFilterSettings((current with { AllowedSourceIds = updated }).Normalize());
        }

        return ReconnectAsync();
    }

    /// <summary>
    /// 按需读取当前所有可切换的媒体会话快照（含曲目标题与浏览器标识），供统一连接面板展示一键跟随选项。
    /// On-demand snapshot of all selectable media sessions (including track titles and browser flags) for the unified connection panel.
    /// </summary>
    public IReadOnlyList<MediaSessionOption> GetSelectableSessionsSnapshot(
        bool discoverWebPlayers = false,
        Action? titlesReady = null)
    {
        if (_isDisposed)
        {
            return Array.Empty<MediaSessionOption>();
        }

        var sessions = _catalog.TryGetSnapshot(out var raw) ? FilterSessions(raw) : Array.Empty<MediaSession>();
        if (discoverWebPlayers)
            _sourceProviders.OfType<YouTubeMusicWebProvider>().FirstOrDefault()?.Discover(sessions.Select(MediaSessionGuard.GetSourceId));
        return BuildSessionOptions(sessions, includeTrackTitles: true, titlesReady)
            .OrderByDescending(option => option.IsPlaying && !option.IsSelected)
            .ThenByDescending(option => option.IsSelected)
            .ToArray();
    }

    /// <summary>
    /// 检测正在运行但尚未传出有效歌名（或被允许列表拦截、或标题为空）的本地音乐播放器，供统一面板、菜单与设置页给出排查引导。
    /// Detects running local music players without a titled media session (or blocked by the allow-list, or reporting an empty title)
    /// so panels, menus, and settings can display actionable troubleshooting guidance.
    /// </summary>
    public IReadOnlyList<UnconnectedPlayerDiagnostic> GetUnconnectedPlayerDiagnostics(Action? titlesReady = null)
    {
        if (_diagnosticService is null)
        {
            return Array.Empty<UnconnectedPlayerDiagnostic>();
        }

        var activeTitledIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var emptyTitleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void RecordSource(string? sourceId, string? title)
        {
            if (string.IsNullOrWhiteSpace(sourceId))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(title))
            {
                activeTitledIds.Add(sourceId);
            }
            else
            {
                emptyTitleIds.Add(sourceId);
            }
        }

        if (CurrentSnapshot is { IsConnected: true } current)
        {
            RecordSource(current.SourceId, current.Title);
        }

        lock (_publishGate)
        {
            foreach (var snapshot in _sourceSnapshots.Values)
            {
                if (snapshot is { IsConnected: true })
                {
                    RecordSource(snapshot.SourceId, snapshot.Title);
                }
            }
        }

        if (_catalog.TryGetSnapshot(out var sessions))
        {
            foreach (var session in FilterSessions(sessions))
            {
                var sourceId = MediaSessionGuard.GetSourceId(session);
                if (string.IsNullOrWhiteSpace(sourceId) || activeTitledIds.Contains(sourceId))
                {
                    continue;
                }

                var title = ReferenceEquals(session, _snapshotSession) && _sessionSnapshot.IsConnected &&
                            !string.IsNullOrWhiteSpace(_sessionSnapshot.Title)
                    ? _sessionSnapshot.Title
                    : TryReadSessionTitle(session, titlesReady);
                // An in-flight first read is neither a missing session nor an empty reported title.
                if (title is null) activeTitledIds.Add(sourceId);
                else RecordSource(sourceId, title);
            }
        }

        emptyTitleIds.ExceptWith(activeTitledIds);

        var discoveredIds = _lastDiscoveredSources
            .Select(source => source.SourceId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToArray();

        return _diagnosticService.Diagnose(
            activeTitledIds,
            discoveredIds,
            SettingsManager.Current.SmtcSourceFilter,
            emptyTitleIds);
    }

    /// <summary>
    /// 将有效会话键设为手动选择（支持 SMTC 会话与独立提供器），并基于同一目录快照重新发布列表和媒体状态。
    /// Selects a valid session key manually (supporting both SMTC sessions and standalone providers)
    /// and republishes the list and media state from the same catalog snapshot.
    /// </summary>
    public void SelectSession(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return;
        }

        var hasSnapshot = _catalog.TryGetSnapshot(out var sessions);
        var eligible = hasSnapshot ? FilterSessions(sessions) : Array.Empty<MediaSession>();

        if (FindActiveStandaloneProvider(key, eligible) is not null)
        {
            _standaloneSelection.Clear();
            _selectedProviderKey = key;
            _waitingForManualSession = false;
            _selection.ClearSelection();
            PublishResolved(ResolveSnapshot(_sessionSnapshot));
            PublishSessions(eligible);
            return;
        }

        if (!hasSnapshot || !_selection.Select(key, eligible))
        {
            return;
        }

        _standaloneSelection.Clear();
        _selectedProviderKey = null;
        _waitingForManualSession = false;
        PublishSessions(eligible);
        RefreshSnapshot(eligible);
    }

    /// <summary>
    /// 将播放/暂停请求转发给当前选中的 SMTC 会话；会话已消失时安全忽略。
    /// Forwards play/pause to the selected SMTC session and safely ignores the request if that session has disappeared.
    /// </summary>
    public Task TogglePlayPauseAsync() => SendTransportAsync("toggle", s => s.TryTogglePlayPauseAsync().AsTask());

    /// <summary>
    /// 按"目标状态"下命令而不是盲切换：QQ 音乐的状态上报滞后可达 10 秒，盲切换在旧状态上会把
    /// "暂停"翻转成"恢复"。TryPauseAsync/TryPlayAsync 是幂等的绝对命令，状态再旧也不会把动作做反。
    /// Commands the target state instead of blind-toggling: QQ Music's status reporting lags up to 10 s, so a
    /// blind toggle computed on the stale state turns "pause" into "resume". TryPauseAsync/TryPlayAsync are
    /// idempotent absolute commands and can never invert, however stale the state is.
    /// </summary>
    public Task<bool> SetPlaybackAsync(bool play) => SendTransportAsync(play ? "play" : "pause",
        s => play ? s.TryPlayAsync().AsTask() : s.TryPauseAsync().AsTask(), play);

    private async Task<bool> SendTransportAsync(string name, Func<GlobalSystemMediaTransportControlsSession, Task<bool>> send,
        bool? expectedPlaying = null)
    {
        var displayed = CurrentSnapshot is null ? _sessionSnapshot : _lastResolvedSnapshot;
        var key = _selection.SelectedKey;
        var pinnedProviderKey = _selectedProviderKey;
        var standaloneProvider = GetActiveDisplayedStandaloneProvider(displayed);
        bool standaloneMode = standaloneProvider is not null;
        var sourceId = standaloneMode ? displayed.SourceId : _selection.SelectedSourceId;
        bool netEase = standaloneProvider is NetEaseMediaProvider || NetEaseTransport.IsSource(sourceId);
        var netEaseSessionId = netEase && _selectedProviderKey is null && NetEaseTransport.IsSource(_selection.SelectedSourceId)
            ? _selection.SelectedSourceId : null;
        if (!TryGetSelectedControlSession(out var controlSession) && !standaloneMode && !netEase) return false;
        bool qq = !standaloneMode && sourceId == QQMusicPlaybackMonitor.SourceId;
        bool apple = !standaloneMode && NativeMediaTransport.IsAppleMusic(sourceId);
        bool nativeReadback = !standaloneMode && !qq && !netEase &&
            !(SpotifyTransport.IsDesktopSource(sourceId) && SpotifyTransport.Current.Connection?.DeviceId is not null);
        if (qq && CheckQQProcess()) return false;
        var ownerGeneration = _qqOwner.Generation;
        if (qq && _qqOwner.Waiting) return false;
        int intent = _playbackIntent;
        var connectionVersion = _catalog.ConnectionVersion;
        if (expectedPlaying is { } play)
        {
            intent = ++_playbackIntent;
            if (!nativeReadback && !netEase) ArmPlaybackExpectation(displayed, play);
            else _playbackExpectation.Clear();
        }
        bool StillSelected() => !_isDisposed &&
            (netEase
                ? _selection.SelectedKey == key && _selectedProviderKey == pinnedProviderKey && NetEaseTransport.IsSource(CurrentSnapshot?.SourceId)
                : standaloneMode
                ? ReferenceEquals(GetActiveDisplayedStandaloneProvider(CurrentSnapshot ?? displayed), standaloneProvider)
                : _catalog.ConnectionVersion == connectionVersion && _selection.SelectedKey == key &&
                  string.Equals(CurrentSnapshot?.SourceId, displayed.SourceId, StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(displayed.SourceId, _sessionSnapshot.SourceId, StringComparison.OrdinalIgnoreCase) &&
                  _selectedProviderKey == pinnedProviderKey && (!qq || _qqOwner.Generation == ownerGeneration));
        long startedAt = Stopwatch.GetTimestamp();
        long dispatchAt = startedAt, replyAt = startedAt;
        string route = "smtc";
        async Task<bool> Dispatch()
        {
            dispatchAt = Stopwatch.GetTimestamp();
            try
            {
                if (netEase)
                {
                    route = "netease-smtc";
                    var native = await NetEaseTransport.TrySendSystemAsync(netEaseSessionId, name, expectedPlaying, send, StillSelected,
                        fresh => PublishNetEaseReadbackAsync(fresh, StillSelected));
                    if (native.HasValue || standaloneProvider is null || !StillSelected())
                        return native == true;
                    _netEaseNativeReadback = null;
                    if (expectedPlaying is { } desired && intent == _playbackIntent) ArmPlaybackExpectation(displayed, desired);
                }
                if (!standaloneMode && !netEase &&
                    !string.Equals(controlSession.SourceAppUserModelId, displayed.SourceId, StringComparison.OrdinalIgnoreCase))
                    return false;
                var command = name switch
                {
                    "play" => MediaTransportCommand.Play,
                    "pause" => MediaTransportCommand.Pause,
                    "previous" => MediaTransportCommand.Previous,
                    "next" => MediaTransportCommand.Next,
                    _ => MediaTransportCommand.TogglePlayPause
                };
                var directProvider = standaloneProvider;
                if (directProvider is null && !SupportsTransport(_sessionSnapshot, command))
                {
                    directProvider = FindMatchingControlProvider(displayed, sample => SupportsTransport(sample, command));
                }
                if (directProvider is not null)
                {
                    if (nativeReadback && expectedPlaying is { } desired && intent == _playbackIntent)
                        ArmPlaybackExpectation(displayed, desired);
                    route = $"provider:{directProvider.PrimarySourceId}";
                    return await directProvider.TryExecuteCommandAsync(command).ConfigureAwait(false);
                }
                if (qq && name is ("previous" or "next") && _qqPlayback.HasUniqueControlSession)
                {
                    var before = _qqTrackPreview.Begin(key!, _sessionSnapshot, DateTimeOffset.UtcNow, QQMusicTrackPreviewWindow.Bind());
                    _snapshotBuilder.QQTimeline.OnSkip(name == "next", before);
                }
                if (qq && _qqPlayback.HasUniqueControlSession && await QQMusicTransport.TrySendAsync(name) is { } forwarded)
                {
                    route = "qq-client";
                    return forwarded;
                }
                if (SpotifyTransport.IsDesktopSource(sourceId) && SpotifyTransport.Current.Connection?.DeviceId is not null)
                {
                    if (!_catalog.HasUniqueNativeSession(SpotifyTransport.IsDesktopSource))
                    {
                        route = "spotify-ambiguous";
                        return false;
                    }
                    if (await SpotifyTransport.TrySendAsync(displayed, name,
                        () => StillSelected() && IsDisplayedRecording(displayed), _spotifyTrack) is { } spotify)
                    {
                        route = "spotify-connect";
                        return spotify;
                    }
                }
                if (!StillSelected()) return false;
                if (nativeReadback)
                {
                    if (!string.Equals(controlSession.SourceAppUserModelId, displayed.SourceId, StringComparison.OrdinalIgnoreCase))
                        return false;
                    route = apple ? "apple-smtc" : "selected-smtc";
                    bool SameSession() => StillSelected() && TryGetSelectedControlSession(out var current) &&
                        ReferenceEquals(current, controlSession);
                    return await NativeMediaTransport.SendAsync(name, controlSession, send, SameSession,
                        fresh => TryPublishNativeReadbackAsync(fresh, SameSession));
                }
                if (name is "play" or "pause" or "toggle")
                {
                    var playback = controlSession.GetPlaybackInfo();
                    if (playback?.Controls is { } controls)
                    {
                        bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                        bool target = expectedPlaying ?? !playing;
                        if (name == "toggle" && !controls.IsPlayPauseToggleEnabled)
                            return target ? await controlSession.TryPlayAsync() : await controlSession.TryPauseAsync();
                        if (name != "toggle" && !(target ? controls.IsPlayEnabled : controls.IsPauseEnabled) && controls.IsPlayPauseToggleEnabled)
                            return target == playing || await controlSession.TryTogglePlayPauseAsync();
                    }
                }
                return await send(controlSession).ConfigureAwait(false);
            }
            finally { replyAt = Stopwatch.GetTimestamp(); }
        }
        bool accepted = false;
        try
        {
            // Dispatch before repainting; serialize native commands through their observed state transitions.
            var sent = _transportCommands.RunAsync(Dispatch, StillSelected, CancellationToken.None);
            if (qq)
            {
                _qqPlayback.Invalidate();
                _lastQQCommand = startedAt;
                if (_qqPlaybackTimer.Interval != CommandQQPoll)
                    _qqPlaybackTimer.Interval = CommandQQPoll;
                if (expectedPlaying.HasValue)
                    PublishResolved(displayed);
            }
            accepted = await sent;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or
                                   OperationCanceledException or System.IO.IOException)
        {
            Debug.WriteLine($"[MediaSessionService] {name}: {ex.Message}");
        }
        if (!StillSelected()) return false;
        if (!accepted && expectedPlaying.HasValue && intent == _playbackIntent)
        {
            _playbackExpectation.Clear();
            PublishResolved(ResolveSnapshot(_sessionSnapshot));
        }
        AppLogService.Current?.Info("Transport", $"{name} completed={accepted} source={sourceId} route={route} " +
            $"queueMs={Stopwatch.GetElapsedTime(startedAt, dispatchAt).TotalMilliseconds:0} " +
            $"dispatchMs={Stopwatch.GetElapsedTime(dispatchAt, replyAt).TotalMilliseconds:0}");
        if (qq && _qqPlayback.IsSelected)
            OnQQPlaybackTick(null, EventArgs.Empty);
        else if (accepted && !standaloneMode)
            ScheduleRefresh();
        return accepted;
    }

    private static bool SupportsTransport(MediaSnapshot snapshot, MediaTransportCommand command) => command switch
    {
        MediaTransportCommand.Previous => snapshot.CanSkipPrevious,
        MediaTransportCommand.Next => snapshot.CanSkipNext,
        _ => snapshot.CanPlayPause
    };

    private IControllableMediaSourceProvider? FindMatchingControlProvider(MediaSnapshot displayed, Func<MediaSnapshot, bool> supports) =>
        _sourceProviders.OfType<IControllableMediaSourceProvider>().FirstOrDefault(provider =>
            provider.CanHandle(displayed.SourceId) && _sourceSnapshots.GetValueOrDefault(provider) is { IsConnected: true } sample &&
            displayed.Title == sample.Title && displayed.Artist == sample.Artist && supports(sample) &&
            _catalog.HasUniqueNativeSession(id => id is not null && provider.CanHandle(id)));

    /// <summary>
    /// 将上一首请求转发给当前仍有效的选中会话。
    /// Forwards the previous-track request to the selected session while it remains valid.
    /// </summary>
    public Task SkipPreviousAsync() => SendTransportAsync("previous", s => s.TrySkipPreviousAsync().AsTask());

    /// <summary>
    /// 将下一首请求转发给当前仍有效的选中会话。
    /// Forwards the next-track request to the selected session while it remains valid.
    /// </summary>
    public Task SkipNextAsync() => SendTransportAsync("next", s => s.TrySkipNextAsync().AsTask());

    /// <summary>在用户悬停或按下进度条时提前预热原生进度条坐标缓存，消除首次跳转时的跨进程查找延迟。 / Pre-warms native progress-bar geometry cache on slider hover/press so the first seek dispatches immediately.</summary>
    internal void PrewarmSeekTarget()
    {
        if (CurrentSnapshot is not { IsConnected: true, CanSeek: true } displayed)
            return;
        if (GetQQSeekOwner(displayed) is { } owner)
        {
            QQMusicProgress.PrewarmBarCache(displayed, owner);
            return;
        }
        if (NetEaseTransport.IsSource(displayed.SourceId))
        {
            _sourceProviders.OfType<NetEaseMediaProvider>().FirstOrDefault()?.PrewarmSeekTarget();
        }
    }

    /// <summary>跳转到当前媒体的相对播放位置。 / Seeks to a relative position in the selected media item.</summary>
    public Task SeekAsync(double positionSeconds) => SeekWithReadbackAsync(positionSeconds);

    // Verified only after the player's verified clock has been published; PendingAsync when an async seek
    // was accepted and expects timeline readback; Failed when rejected, cancelled, or deterministically unconfirmed.
    internal async Task<SeekDispatchResult> SeekWithReadbackAsync(double positionSeconds, Func<bool>? isCurrentRequest = null)
    {
        if (!double.IsFinite(positionSeconds) || CurrentSnapshot is not { IsConnected: true, CanSeek: true } displayed)
            return SeekDispatchResult.Failed;
        var key = _selection.SelectedKey;
        var connectionVersion = _catalog.ConnectionVersion;
        var standaloneProvider = GetActiveDisplayedStandaloneProvider(displayed);
        bool StillSelected() => (isCurrentRequest?.Invoke() ?? true) &&
            (standaloneProvider is not null || connectionVersion == _catalog.ConnectionVersion) &&
            key == _selection.SelectedKey && IsDisplayedRecording(displayed);
        if (GetQQSeekOwner(displayed) is { } owner && TryGetSelectedControlSession(out var qqSession))
        {
            bool SameQQTrack() => StillSelected() && GetQQSeekOwner(displayed) == owner;
            // Lock-free fast predicate for the background polling loop: avoids 30+ synchronous UI-thread Dispatcher.Invoke hops per seek.
            bool StillSelectedFast() => !_isDisposed && !_dispatcher.HasShutdownStarted &&
                (isCurrentRequest?.Invoke() ?? true) &&
                connectionVersion == _catalog.ConnectionVersion &&
                string.Equals(key, _selection.SelectedKey, StringComparison.Ordinal);
            QQMusicTrackTimeline.Reading? readback = null;
            var result = await QQMusicProgress.TrySeekAsync(displayed, positionSeconds, owner, qqSession,
                    StillSelectedFast,
                    sample => readback = sample);
            AppLogService.Current?.Info("Transport", $"QQ seek target={positionSeconds:F2} native={result?.ToString() ?? "unavailable"} readback={readback?.Position:F2}");
            if (result.HasValue)
            {
                if (result != true || readback is not { } clock || !SameQQTrack() ||
                    !_qqPlayback.ApplyConfirmedSeek(displayed, clock))
                    return SeekDispatchResult.Failed;
                PublishResolved(ResolveSnapshot(_sessionSnapshot));
                return SeekDispatchResult.Verified;
            }
        }
        if (SpotifyTransport.IsDesktopSource(displayed.SourceId) && SpotifyTransport.Current.Connection?.DeviceId is not null)
        {
            if (!HasUniqueSpotifySession) return SeekDispatchResult.Failed;
            SpotifyTrackState? readback = null;
            var result = await SpotifyTransport.Current.SeekAsync(displayed, positionSeconds, StillSelected, _spotifyTrack,
                sample => readback = sample);
            if (result.HasValue)
            {
                if (result != true || readback is null || !StillSelected())
                    return SeekDispatchResult.Failed;
                _spotifySeekClock = readback;
                PublishSpotifyTrack(displayed, readback);
                _ = RefreshSpotifySeekAfterGraceAsync(readback);
                return CurrentSnapshot?.TimelineUpdatedAt == readback.ObservedAt
                    ? SeekDispatchResult.Verified
                    : SeekDispatchResult.PendingAsync;
            }
        }
        if (KugouClientControls.IsSource(displayed.SourceId) && !_sessionSnapshot.CanSeek)
        {
            if (!TryAcquireKugouToken(out var kugouContext, out var kugouToken))
                return SeekDispatchResult.Failed;
            bool StillSelectedFast() => !_isDisposed && !_dispatcher.HasShutdownStarted &&
                !kugouToken.IsCancellationRequested &&
                (isCurrentRequest?.Invoke() ?? true) &&
                connectionVersion == _catalog.ConnectionVersion &&
                string.Equals(key, _selection.SelectedKey, StringComparison.Ordinal);
            KugouClientState? confirmed;
            try
            {
                confirmed = await KugouClientControls.TrySeekAsync(displayed, positionSeconds, StillSelectedFast, kugouToken);
            }
            catch (OperationCanceledException)
            {
                return SeekDispatchResult.Failed;
            }
            AppLogService.Current?.Info("Transport",
                $"Kugou seek target={positionSeconds:F2} confirmed={confirmed is not null} readback={confirmed?.Position:F2}");
            if (confirmed is not { Duration: > 0 } || !StillSelected())
                return SeekDispatchResult.Failed;
            PublishDisplayResult kugouPublish;
            lock (_publishGate)
            {
                if (_isDisposed || kugouToken.IsCancellationRequested ||
                    !ReferenceEquals(_kugouContext, kugouContext) || !IsDisplayedRecording(displayed))
                    return SeekDispatchResult.Failed;
                _kugouNullReads = 0;
                _kugouState = confirmed;
                _kugouReadAt = confirmed.UpdatedAt;
                _nativeMode = confirmed.RepeatMode;
                kugouPublish = PreparePublishDisplayLocked(_lastResolvedSnapshot);
            }
            FinalizePublishDisplay(kugouPublish);
            return SeekDispatchResult.Verified;
        }
        if (standaloneProvider is NetEaseMediaProvider standaloneNetEase)
        {
            return await TrySeekNetEaseAsync(standaloneNetEase, displayed, positionSeconds, StillSelected)
                ? SeekDispatchResult.Verified
                : SeekDispatchResult.Failed;
        }
        if (standaloneProvider is not null)
        {
            return await standaloneProvider.TrySeekAsync(displayed, positionSeconds, StillSelected)
                ? SeekDispatchResult.PendingAsync
                : SeekDispatchResult.Failed;
        }
        if (!StillSelected()) return SeekDispatchResult.Failed;
        if (NetEaseTransport.IsSource(displayed.SourceId))
        {
            var netEasePlayer = _sourceProviders.OfType<NetEaseMediaProvider>().FirstOrDefault();
            if (_sessionSnapshot.CanSeek && await SeekSystemAsync(positionSeconds))
            {
                netEasePlayer?.ForceRefreshNow();
                return SeekDispatchResult.PendingAsync;
            }

            if (StillSelected() && netEasePlayer is not null)
            {
                return await TrySeekNetEaseAsync(netEasePlayer, displayed, positionSeconds, StillSelected)
                    ? SeekDispatchResult.Verified
                    : SeekDispatchResult.Failed;
            }

            return SeekDispatchResult.Failed;
        }
        if (!StillSelected()) return SeekDispatchResult.Failed;
        if (!_sessionSnapshot.CanSeek && FindMatchingControlProvider(displayed, sample => sample.CanSeek) is { } provider)
        {
            return await provider.TrySeekAsync(displayed, positionSeconds, StillSelected)
                ? SeekDispatchResult.PendingAsync
                : SeekDispatchResult.Failed;
        }
        var systemAccepted = await SeekSystemAsync(positionSeconds);
        if (!systemAccepted)
        {
            if (StillSelected() && FindMatchingControlProvider(displayed, sample => sample.CanSeek) is { } fallbackProvider)
            {
                return await fallbackProvider.TrySeekAsync(displayed, positionSeconds, StillSelected)
                    ? SeekDispatchResult.PendingAsync
                    : SeekDispatchResult.Failed;
            }
            return SeekDispatchResult.Failed;
        }

        if (StillSelected() && FindMatchingControlProvider(displayed, _ => true) is { } matchingProvider)
        {
            matchingProvider.ForceRefreshNow();
        }
        if (_qqPlayback.IsSelected && StillSelected())
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(120).ConfigureAwait(false);
                if (_isDisposed || _dispatcher.HasShutdownStarted)
                    return;
                await _dispatcher.InvokeAsync(async () =>
                {
                    if (!_isDisposed && _qqPlayback.IsSelected && StillSelected() && await _qqPlayback.RefreshAsync())
                        PublishResolved(ResolveSnapshot(_sessionSnapshot));
                });
            });
        }
        return SeekDispatchResult.PendingAsync;
    }

    private async Task<bool> TrySeekNetEaseAsync(
        NetEaseMediaProvider player,
        MediaSnapshot displayed,
        double positionSeconds,
        Func<bool> stillSelected)
    {
        MediaSnapshot? confirmedSnapshot = null;
        var result = await player.TrySeekAsync(
            displayed,
            positionSeconds,
            stillSelected,
            confirmed => confirmedSnapshot = confirmed);
        if (result != true || confirmedSnapshot is null || !stillSelected())
            return false;

        lock (_publishGate)
        {
            _sourceSnapshots[player] = confirmedSnapshot;
        }

        PublishResolved(ResolveSnapshot(_sessionSnapshot));
        return true;
    }

    private QQMusicProcessRecovery.Owner? GetQQSeekOwner(MediaSnapshot displayed) =>
        displayed.SourceId == QQMusicPlaybackMonitor.SourceId && displayed.Duration > 0 &&
        !_qqOwner.Waiting && _qqPlayback.HasUniqueControlSession && _snapshotBuilder.QQTimeline.CanSeek(displayed.Duration) &&
        _qqOwner.Current is { } owner && QQMusicProgress.Supports(owner) ? owner : null;

    private async Task<bool> SeekSystemAsync(double positionSeconds)
    {
        var accepted = false;
        await ExecuteOnSelectedAsync(async controlSession =>
        {
            var controls = controlSession.GetPlaybackInfo()?.Controls;
            var timeline = controlSession.GetTimelineProperties();
            if (timeline is null || controls?.IsPlaybackPositionEnabled != true)
                return;
            var duration = Math.Max(0, (timeline.EndTime - timeline.StartTime).TotalSeconds);
            if (duration <= 0 || (_qqPlayback.IsSelected && !_snapshotBuilder.QQTimeline.CanSeek(duration)))
            {
                return;
            }

            var target = timeline.StartTime + TimeSpan.FromSeconds(Math.Clamp(positionSeconds, 0, duration));
            accepted = await controlSession.TryChangePlaybackPositionAsync(target.Ticks);
            if (accepted)
                ScheduleRefresh();
        });
        return accepted;
    }

    private Task CycleSystemRepeatModeAsync() => ExecuteOnSelectedAsync(async controlSession =>
    {
        var playback = controlSession.GetPlaybackInfo();
        if (playback is null)
            return;
        var current = SystemPlaybackModePolicy.From(playback.AutoRepeatMode, playback.IsShuffleActive);
        var next = SystemPlaybackModePolicy.Next(current,
            playback.Controls?.IsRepeatEnabled == true && playback.AutoRepeatMode.HasValue,
            playback.Controls?.IsShuffleEnabled == true && playback.IsShuffleActive.HasValue);
        if (next == current) return;
        var accepted = SystemPlaybackModePolicy.IsShuffle(next) != SystemPlaybackModePolicy.IsShuffle(current)
            ? await controlSession.TryChangeShuffleActiveAsync(SystemPlaybackModePolicy.IsShuffle(next))
            : await controlSession.TryChangeAutoRepeatModeAsync(SystemPlaybackModePolicy.Repeat(next));
        if (accepted) ScheduleRefresh();
    });

    /// <summary>
    /// 尝试激活当前媒体来源对应的前台窗口，不存在可用进程时保持无操作。
    /// Attempts to activate the foreground window for the selected media source and becomes a no-op when no process is available.
    /// </summary>
    public void ActivateSelectedSource() => _sourceActivator.Activate(SelectedSourceId);

    /// <summary>
    /// 幂等停止来源提供器并解除所有目录、选择和补全事件，阻止释放后继续发布状态。
    /// Idempotently stops source providers and removes catalog, selection, and enrichment subscriptions so no state is published after disposal.
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource? retiredKugou;
        CancellationTokenSource? retiredFoobar;
        lock (_publishGate)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            if (ReferenceEquals(Current, this))
                Current = null;
            retiredKugou = _kugouContext;
            _kugouContext = null;
            retiredFoobar = _foobarTimelineContext;
            _foobarTimelineContext = null;
        }

        CancelAndDisposeContext(retiredKugou);
        CancelAndDisposeContext(retiredFoobar);
        _sessionMetadata.Clear();
        _appleSnapshotTimer.Stop();
        _appleSnapshotTimer.Tick -= OnAppleSnapshotTick;
        _playbackConfirmationTimer.Stop();
        _playbackConfirmationTimer.Tick -= OnPlaybackConfirmationTimeout;
        _kugouTimelineTimer.Stop();
        _kugouTimelineTimer.Tick -= OnKugouTimelineTick;
        _foobarTimelineTimer.Stop();
        _foobarTimelineTimer.Tick -= OnFoobarTimelineTick;
        _systemResyncTimer.Stop();
        _systemResyncTimer.Tick -= OnSystemResyncTick;
        _qqPlaybackTimer.Stop();
        _qqPlaybackTimer.Tick -= OnQQPlaybackTick;
        _qqPlayback.NativeStateChanged -= OnQQNativeStateChanged;
        _qqTrackPreview.Clear();
        _qqPlayback.Select(null, MediaSnapshot.Disconnected);
        _qqPlayback.Dispose();
        _catalog.ConnectionChanging -= OnSystemConnectionChanging;
        _catalog.ConnectionChanged -= OnSystemConnectionChanged;
        _catalog.AnyMediaPropertyChanged -= OnAnyMediaPropertyChanged;
        _catalog.AnyPlaybackStateChanged -= OnAnyPlaybackStateChanged;
        _catalog.AnySessionOpened -= OnAnySessionOpened;
        _catalog.AnySessionClosed -= OnAnySessionClosed;
        _catalog.FocusedSessionChanged -= OnFocusedSessionChanged;
        _catalog.AnyTimelinePropertyChanged -= OnAnyTimelinePropertyChanged;
        _selection.RefreshRequested -= OnSelectionRefreshRequested;
        _snapshotBuilder.EnrichmentCompleted -= OnSnapshotEnrichmentCompleted;
        _snapshotBuilder.Build(null, false, null);
        SpotifyTransport.Current.ConnectionChanged -= OnSpotifyConnectionChanged;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        foreach (var provider in _sourceProviders)
        {
            provider.SnapshotChanged -= OnSourceSnapshotChanged;
            provider.Dispose();
        }
        _selection.Dispose();
        _catalog.Dispose();
    }

    /// <summary>
    /// 解析当前选中会话的控制引用；无目录快照、无选中或引用已清空时失败。命令发送与"可送达"判定共用这一条路径。
    /// Resolves the selected session's control reference; fails when there is no catalog snapshot, no selection, or the
    /// reference has been cleared. Command sending and the deliverability check share this one path.
    /// </summary>
    /// <summary>
    /// 解析当前展示中的独立媒体来源提供器；若当前由 SMTC 会话驱动则返回 <see langword="null"/>。
    /// Resolves the active standalone provider backing the displayed snapshot, or <see langword="null"/> when driven by SMTC.
    /// </summary>
    private IControllableMediaSourceProvider? GetActiveDisplayedStandaloneProvider(MediaSnapshot? displayed)
    {
        if (displayed is not { IsConnected: true })
        {
            return null;
        }

        if (_selectedProviderKey is not null)
        {
            var manual = _sourceProviders
                .OfType<IControllableMediaSourceProvider>()
                .FirstOrDefault(provider =>
                    string.Equals(provider.ProviderKey, _selectedProviderKey, StringComparison.Ordinal) &&
                    _sourceSnapshots.TryGetValue(provider, out var candidate) &&
                    candidate is { IsConnected: true });
            if (manual is not null)
            {
                var nativeOwnsDisplay = _sessionSnapshot.IsConnected && _uniqueSystemProviders.Contains(manual) &&
                    manual.CanHandle(_sessionSnapshot.SourceId) && displayed.SourceId == _sessionSnapshot.SourceId;
                return nativeOwnsDisplay ? null : manual;
            }
        }

        if (_sessionSnapshot.IsConnected &&
            string.Equals(_sessionSnapshot.SourceId, displayed.SourceId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return _sourceProviders
            .OfType<IControllableMediaSourceProvider>()
            .FirstOrDefault(provider =>
                _sourceSnapshots.TryGetValue(provider, out var candidate) &&
                candidate is { IsConnected: true } &&
                string.Equals(candidate.SourceId, displayed.SourceId, StringComparison.OrdinalIgnoreCase));
    }

    private bool TryGetSelectedControlSession(out GlobalSystemMediaTransportControlsSession controlSession)
    {
        if (_qqOwner.Waiting && _selection.SelectedSourceId == QQMusicPlaybackMonitor.SourceId)
        {
            controlSession = null!;
            return false;
        }
        if (_catalog.TryGetSnapshot(out var sessions))
        {
            var selected = FilterSessions(sessions).FirstOrDefault(session =>
                string.Equals(session.Id, _selection.SelectedKey, StringComparison.Ordinal));

            // 会话可能刚被第三方库关闭；此处只取一次引用，后续命令交给该引用，避免读取过程中属性被置空。
            // The session may have just been closed by the third-party library; capture the reference once and issue commands
            // through that local so a concurrently cleared property cannot turn the call into a null reference.
            if (GetCurrentControlSession(selected) is { } control)
            {
                controlSession = control;
                return true;
            }
        }

        controlSession = null!;
        return false;
    }

    private static bool IsAppleMusic(string? sourceId) =>
        NativeMediaTransport.IsAppleMusic(sourceId);

    private GlobalSystemMediaTransportControlsSession? GetCurrentControlSession(MediaSession? selected) =>
        IsAppleMusic(selected?.Id)
            ? _catalog.GetUniqueNativeSession(IsAppleMusic) ?? selected?.ControlSession
            : _qqPlayback.GetFreshControlSession(selected) ?? selected?.ControlSession;

    private void UpdateAppleSnapshotTimer(MediaSnapshot snapshot)
    {
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff || !IsAppleMusic(snapshot.SourceId))
        {
            _appleSnapshotTimer.Stop();
            return;
        }
        var interval = TimeSpan.FromMilliseconds(snapshot.IsPlaying && _pruneLevel < MemoryPruneLevel.Idle ? 1250 : 2000);
        if (_appleSnapshotTimer.Interval != interval) _appleSnapshotTimer.Interval = interval;
        _appleSnapshotTimer.Start();
    }

    private void OnAppleSnapshotTick(object? sender, EventArgs args)
    {
        if (!IsAppleMusic(_selection.SelectedSourceId))
            _appleSnapshotTimer.Stop();
        else
            RefreshSnapshot(refreshMetadata: true, appleTimerPoll: true);
    }

    private void ArmPlaybackExpectation(MediaSnapshot displayed, bool play)
    {
        _playbackExpectation.Arm(displayed, play, DateTimeOffset.UtcNow);
        _playbackConfirmationTimer.Stop();
        _playbackConfirmationTimer.Start();
    }

    private void OnPlaybackConfirmationTimeout(object? sender, EventArgs args)
    {
        _playbackConfirmationTimer.Stop();
        if (!_playbackExpectation.IsActive) return;
        _playbackExpectation.Clear();
        RefreshSnapshot();
        PublishResolved(ResolveSnapshot(_sessionSnapshot));
    }

    private async Task ExecuteOnSelectedAsync(Func<GlobalSystemMediaTransportControlsSession, Task> action)
    {
        try
        {
            if (CurrentSnapshot is { IsConnected: true } displayed && GetActiveDisplayedStandaloneProvider(displayed) is null &&
                TryGetSelectedControlSession(out var session) && session.SourceAppUserModelId == displayed.SourceId)
                await action(session);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            Debug.WriteLine($"[MediaSessionService] Media command failed: {ex}");
        }
    }

    private void OnAnyPlaybackStateChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo) => ScheduleSessionsRefresh();

    private void OnAnySessionOpened(MediaSession session) => ScheduleSessionsRefresh();

    private void OnAnySessionClosed(MediaSession session) => ScheduleSessionsRefresh();

    private void OnFocusedSessionChanged(MediaSession session) => ScheduleSessionsRefresh();

    private void OnAnyTimelinePropertyChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionTimelineProperties properties) => ScheduleRefresh();

    private void OnSelectionRefreshRequested() => ScheduleSessionsRefresh();

    private void OnSnapshotEnrichmentCompleted() => ScheduleRefresh();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.LyricTimingOffsets) ||
            e.PropertyName == nameof(AppSettings.PlayerLyricTimingOffsets) ||
            (e.PropertyName is null && e.ResetScope is null or SettingsResetScope.Lyrics or SettingsResetScope.All))
        {
            if (_dispatcher.CheckAccess())
                PublishDisplay(_lastResolvedSnapshot);
            else if (!_dispatcher.HasShutdownStarted)
                _dispatcher.BeginInvoke(() => PublishDisplay(_lastResolvedSnapshot));
        }

        if (e.PropertyName != nameof(AppSettings.SmtcSourceFilter) &&
            e.ResetScope is not SettingsResetScope.ExtraFeatures and not SettingsResetScope.All)
            return;
        _selectedProviderKey = null;
        _standaloneSelection.Clear();
        _selection.ClearSelection();
        ScheduleSessionsRefresh();
    }

    private void OnSourceSnapshotChanged(IMediaSourceProvider provider, MediaSnapshot? snapshot)
    {
        MediaSnapshot? previous;
        lock (_publishGate)
        {
            _sourceSnapshots.TryGetValue(provider, out previous);
            if (previous is { IsConnected: true } && snapshot is { IsConnected: true } &&
                string.Equals(previous.Title, snapshot.Title, StringComparison.Ordinal) &&
                string.Equals(previous.Artist, snapshot.Artist, StringComparison.Ordinal) &&
                snapshot.TimelineUpdatedAt != default && previous.TimelineUpdatedAt != default &&
                snapshot.TimelineUpdatedAt < previous.TimelineUpdatedAt)
            {
                return;
            }
            _sourceSnapshots[provider] = snapshot;
        }

        var topologyOrStateChanged =
            (previous?.IsConnected == true) != (snapshot?.IsConnected == true) ||
            (previous?.IsPlaying == true) != (snapshot?.IsPlaying == true) ||
            !string.Equals(previous?.SourceId, snapshot?.SourceId, StringComparison.OrdinalIgnoreCase);

        if (provider is IControllableMediaSourceProvider controllable &&
            string.Equals(_selectedProviderKey, controllable.ProviderKey, StringComparison.Ordinal) &&
            snapshot is not { IsConnected: true } && !_uniqueSystemProviders.Contains(controllable))
        {
            _selectedProviderKey = null;
            ScheduleSessionsRefresh();
        }

        PublishResolved(ResolveSnapshot(_sessionSnapshot));
        if (topologyOrStateChanged && (_catalog.TryGetSnapshot(out var sessions) || !_catalog.IsStarted))
        {
            PublishDiscoveredSources(sessions);
            PublishSessions(FilterSessions(sessions));
        }

        if (provider is NetEaseMediaProvider)
        {
            if (_resolvedUsedSourceProvider)
            {
                _netEaseMetadataMismatchKey = null;
                _netEaseMetadataMismatchAttempts = 0;
            }
            else if (_sessionSnapshot.IsConnected &&
                     provider.CanHandle(_sessionSnapshot.SourceId) &&
                     (snapshot is { IsConnected: true } || previous is { IsConnected: true }))
            {
                TryRequestNetEaseSmtcMetadataRefresh(snapshot?.Title ?? string.Empty);
            }
        }

        if (!_resolvedUsedSourceProvider)
        {
            TryRequestFallbackLyrics();
        }
    }

    private void TryRequestNetEaseSmtcMetadataRefresh(string providerTitle)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted)
            return;

        var mismatchKey = $"{_sessionSnapshot.Title}\u001f{providerTitle}";
        if (!ShouldRequestNetEaseSmtcMetadataRefresh(
                mismatchKey,
                ref _netEaseMetadataMismatchKey,
                ref _netEaseMetadataMismatchAttempts,
                ref _lastNetEaseMetadataRefreshTick,
                Environment.TickCount64))
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_isDisposed)
                return;
            RefreshSnapshot(refreshMetadata: true);
        }));
    }

    internal static bool ShouldRequestNetEaseSmtcMetadataRefresh(
        string mismatchKey,
        ref string? lastKey,
        ref int attempts,
        ref long lastRefreshTick,
        long nowTick)
    {
        const int maxAttemptsPerMismatch = 3;
        const long cooldownMs = 1000;

        if (!string.Equals(lastKey, mismatchKey, StringComparison.Ordinal))
        {
            lastKey = mismatchKey;
            attempts = 0;
            lastRefreshTick = 0;
        }

        if (attempts >= maxAttemptsPerMismatch)
            return false;

        if (lastRefreshTick != 0 && nowTick - lastRefreshTick < cooldownMs)
            return false;

        attempts++;
        lastRefreshTick = nowTick;
        return true;
    }

    /// <summary>Use SMTC metadata when the native source has reported but did not enrich the active SMTC baseline.</summary>
    private void TryRequestFallbackLyrics()
    {
        var baseline = _sessionSnapshot;
        var provider = baseline.IsConnected
            ? _sourceProviders.FirstOrDefault(candidate => candidate.CanHandle(baseline.SourceId))
            : null;
        var providerUnavailableForBaseline = provider is not null &&
                                             _sourceSnapshots.ContainsKey(provider) &&
                                             !_resolvedUsedSourceProvider;
        if (!MediaEnrichmentFallbackPolicy.ShouldRequestOnlineLyrics(
                baseline.IsConnected,
                provider is not null,
                providerUnavailableForBaseline,
                baseline.Title))
        {
            return;
        }

        _snapshotBuilder.RequestSelectedOnlineLyrics();
    }

    private void ScheduleRefresh() => QueueRefresh(includeSessionList: false);

    private void ScheduleSessionsRefresh()
    {
        Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
        QueueRefresh(includeSessionList: true);
    }

    private void QueueRefresh(bool includeSessionList)
    {
        if (_dispatcher.HasShutdownStarted || _isDisposed)
            return;

        // A single song change can raise metadata, playback and timeline events together.
        // A session-list refresh already builds the snapshot. Leave room for the next input.
        var pending = includeSessionList ? Interlocked.Exchange(ref _pendingRefresh, 2)
            : Interlocked.CompareExchange(ref _pendingRefresh, 1, 0);
        if (pending != 0) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            var refresh = Interlocked.Exchange(ref _pendingRefresh, 0);
            if (refresh == 2)
                RefreshSessionList();
            else if (refresh == 1)
                RefreshSnapshot();
        }));
    }

    private void RefreshSessionList(bool systemConnectionChanged = false)
    {
        if (_isDisposed || (!_catalog.TryGetSnapshot(out var sessions) && !systemConnectionChanged))
        {
            return;
        }

        try
        {
            _uniqueSystemProviders.Clear();
            foreach (var provider in _sourceProviders)
            {
                var session = provider is NetEaseMediaProvider || sessions.Any(s => provider.CanHandle(MediaSessionGuard.GetSourceId(s)))
                    ? _catalog.GetUniqueNativeSession(id => id is not null && provider.CanHandle(id))
                    : null;
                if (session is not null) _uniqueSystemProviders.Add(provider);
                if (provider is NetEaseMediaProvider netEase) netEase.UpdateSystemControls(session);
                if (provider is FoobarBeefwebProvider foobar)
                    foobar.UpdateSystemSessionPresence(sessions.Any(s => provider.CanHandle(MediaSessionGuard.GetSourceId(s))));
            }
            if (_qqPlayback.IsSelected || _qqOwner.Waiting) CheckQQProcess();
            PublishDiscoveredSources(sessions);
            var eligible = FilterSessions(sessions);
            if (_selectedProviderKey is not null && _sourceProviders.OfType<IControllableMediaSourceProvider>()
                    .FirstOrDefault(p => p.ProviderKey == _selectedProviderKey && _uniqueSystemProviders.Contains(p)) is { } pinned &&
                eligible.FirstOrDefault(s => pinned.CanHandle(MediaSessionGuard.GetSourceId(s))) is { } native &&
                (!_selection.IsManualSelection || _selection.SelectedKey != native.Id))
            {
                _selection.Select(native.Id, eligible);
            }
            if (ShouldWaitForManualSession(eligible))
            {
                PublishSessions(eligible);
                return;
            }
            if (eligible.Count == 0)
            {
                // 浏览器可能是唯一的 SMTC 会话；其重建期间空数组也必须启动恢复缓冲。
                // The browser may be the only SMTC session; an empty array must also start the recovery grace period.
                if (sessions.Length == 0 && _selection.TryHoldMissingSession())
                {
                    if (systemConnectionChanged) PublishSessions(eligible);
                    return;
                }

                _selection.ClearSelection();
                Publish(MediaSnapshot.Disconnected);
                PublishSessions(eligible);
                return;
            }

            var allowBrowserAutoFollow = SettingsManager.Current.SmtcSourceFilter.AutoFollowBrowserMedia;
            var selected = _selection.Resolve(eligible, allowBrowserAutoFollow);
            if (selected is null && _selection.IsMissingSessionGraceActive)
            {
                if (systemConnectionChanged) PublishSessions(eligible);
                return;
            }

            RefreshSnapshot(eligible);
            PublishSessions(eligible);
        }
        catch (Exception ex)
        {
            // 本方法是 Dispatcher 回调：第三方会话状态在刷新过程中被改写时只记录并等待下一次刷新，不得让异常终止应用。
            // This method is a Dispatcher callback: a third-party session changing state mid-refresh is logged and left to
            // the next refresh instead of tearing down the application.
            Debug.WriteLine($"[MediaSessionService] Failed to refresh session list: {ex}");
            LogRefreshError("session-list", ex);
        }
    }

    private void OnSystemConnectionChanged()
    {
        if (_isDisposed) return;
        // Session events only schedule a reread. Include any already queued events in this
        // refresh, including when Windows has no session or sends no new song-change event.
        Interlocked.Exchange(ref _pendingRefresh, 0);
        Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
        RefreshSessionList(systemConnectionChanged: true);

        ScheduleSystemRetry();
    }

    private void OnSystemConnectionChanging()
    {
        if (_isDisposed) return;
        _sessionMetadata.Clear();
        _nativeCommandSession = null;
        _nativeSnapshotReads.Invalidate();
        _systemResyncTimer.Stop();
        _waitingForManualSession = _selectedProviderKey is null && _selection.IsManualSelection && _systemRetryIndex < SystemRetryDelays.Length;
        if (GetActiveDisplayedStandaloneProvider(CurrentSnapshot) is null)
            _playbackExpectation.Clear();
        _qqTrackPreview.Clear();
        _snapshotBuilder.Build(null, false, null);
        _uniqueSystemProviders.Clear();
        // The manager retired, not the QQ process. Resolve the disconnected SMTC baseline
        // through the live standalone providers while the new Windows request is in flight.
        _sessionSnapshot = MediaSnapshot.Disconnected;
        Publish(MediaSnapshot.Disconnected);
        _sourceProviders.OfType<NetEaseMediaProvider>().FirstOrDefault()?.UpdateSystemControls(null);
        PublishDiscoveredSources([]);
        PublishSessions([]);
    }

    private bool ShouldWaitForManualSession(IReadOnlyList<MediaSession> sessions) =>
        _waitingForManualSession && _systemRetryIndex < SystemRetryDelays.Length && _selection.IsManualSelection &&
        !sessions.Any(session => session.Id == _selection.SelectedKey);

    private MediaSessionRecoveryPolicy.Retry GetSystemRetry()
    {
        var hasSessions = _catalog.TryGetSnapshot(out var sessions) && sessions.Length != 0;
        var eligible = FilterSessions(sessions);
        return MediaSessionRecoveryPolicy.NextRetry(hasSessions, ShouldWaitForManualSession(eligible),
            eligible.Any(session => session.Id == _selection.SelectedKey),
            _sessionSnapshot.IsConnected && !string.IsNullOrWhiteSpace(_sessionSnapshot.Title));
    }

    private void ScheduleSystemRetry()
    {
        _systemResyncTimer.Stop();
        if (_systemRetryIndex >= SystemRetryDelays.Length || GetSystemRetry() == MediaSessionRecoveryPolicy.Retry.None)
            return;
        _systemResyncTimer.Interval = SystemRetryDelays[_systemRetryIndex];
        _systemResyncTimer.Start();
    }

    private void OnSystemResyncTick(object? sender, EventArgs e)
    {
        _systemResyncTimer.Stop();
        if (_isDisposed) return;
        var retry = GetSystemRetry();
        if (retry == MediaSessionRecoveryPolicy.Retry.None) return;
        _systemRetryIndex++;
        if (retry == MediaSessionRecoveryPolicy.Retry.ReconnectDirectory)
        {
            _ = _catalog.ReconnectAsync();
            return;
        }
        RefreshSnapshot(refreshMetadata: true);
        ScheduleSystemRetry();
    }

    private void OnQQNativeStateChanged()
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted)
            return;

        if (Interlocked.CompareExchange(ref _pendingQQNativeRefresh, 1, 0) != 0)
            return;

        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Interlocked.Exchange(ref _pendingQQNativeRefresh, 0);
            if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff)
                return;

            if (_qqPlayback.IsSelected || _qqOwner.WatchWithoutSession(DateTimeOffset.UtcNow))
            {
                OnQQPlaybackTick(this, EventArgs.Empty);
            }
        }));
    }

    private async void OnQQPlaybackTick(object? sender, EventArgs e)
    {
        try
        {
            CheckQQProcess();
            if (_qqOwner.Waiting)
            {
                if (_qqOwner.Current is not null) await _qqPlayback.RefreshAsync();
                if (_isDisposed) return;
                if (_qqOwner.Waiting && !_qqPlayback.IsSelected && _qqOwner.Current is not null &&
                    Stopwatch.GetElapsedTime(_lastQQRescan) >= TimeSpan.FromSeconds(1))
                {
                    _lastQQRescan = Stopwatch.GetTimestamp();
                    _catalog.ForceUpdate();
                }
                RefreshSessionList();
                return;
            }
            if (_qqTrackPreview.Poll(_selection.SelectedKey, _qqPlayback.HasUniqueControlSession, DateTimeOffset.UtcNow))
                PublishResolved(ResolveSnapshot(_sessionSnapshot));
            UpdateQQPlaybackTimer();
            var changed = await _qqPlayback.RefreshAsync();
            if (_isDisposed || (!changed && !_playbackExpectation.IsActive))
                return;

            if (changed && _qqPlayback.NeedsTrackRefresh)
            {
                Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
                RefreshSnapshot();
                if (_qqPlayback.StaleSession is MediaSession stale &&
                    _catalog.TryRecoverReplacedSession(stale, listedByFreshManager: true))
                {
                    AppLogService.Current?.Info("Media", "QQ 已切歌，已重新连接仍停在上一首的媒体会话。");
                    ScheduleSessionsRefresh();
                }
                return;
            }

            var wasPlaying = CurrentSnapshot?.IsPlaying;
            PublishResolved(ResolveSnapshot(_sessionSnapshot));
            UpdateQQPlaybackTimer();
            if (wasPlaying != CurrentSnapshot?.IsPlaying)
                ScheduleSessionsRefresh();
            else if (CurrentSnapshot is { Duration: > 0 } snapshot && snapshot.Duration != _sessionSnapshot.Duration)
                ScheduleRefresh();
        }
        catch (Exception ex)
        {
            LogRefreshError("qq-playback", ex);
        }
    }

    private bool CheckQQProcess()
    {
        if (!_qqOwner.ObserveProcess(_sessionSnapshot)) return false;
        _qqTrackPreview.Clear();
        _playbackExpectation.Clear();
        _qqPlayback.Select(null, MediaSnapshot.Disconnected);
        _snapshotBuilder.Build(null, false, null); // cancels enrichment bound to the retired recording
        _snapshotBuilder.QQTimeline.ResetAfterProcessExit();
        _sessionSnapshot = MediaSnapshot.Disconnected;
        _lastQQRescan = 0;
        UpdateQQPlaybackTimer();
        PublishQQRecoveryPreview();
        AppLogService.Current?.Info("Media", $"QQ 播放器进程已更换，旧曲目信息已清除。pid={_qqOwner.Current?.Pid}");
        return true;
    }

    private MediaSnapshot QQRecoveryPreview() => _qqOwner.Preview(_qqOwner.ReadCaption(),
        MediaSourceNameFormatter.GetDisplayName(QQMusicPlaybackMonitor.SourceId, Translations.Get("Service.MediaSource.Unknown")));

    private void PublishQQRecoveryPreview()
    {
        var allowed = MediaSourceFilterPolicy.IsAllowed(QQMusicPlaybackMonitor.SourceId, SettingsManager.Current.SmtcSourceFilter);
        var preview = allowed && (_qqPlayback.IsSelected || _qqOwner.WatchWithoutSession(DateTimeOffset.UtcNow))
            ? QQRecoveryPreview() : MediaSnapshot.Disconnected;
        if (preview != CurrentSnapshot) PublishDisplay(preview);
    }

    private void RefreshRestartedQQ(MediaSession selected)
    {
        var caption = _qqOwner.ReadCaption();
        if (_qqPlayback.Latest is { ControlSession: not null } sample &&
            _qqPlayback.GetFreshControlSession(selected) is not null && _qqOwner.CanAccept(sample, caption))
        {
            _snapshotBuilder.QQTimeline.ResetAfterProcessExit();
            var snapshot = _snapshotBuilder.Build(selected, _catalog.IsStarted, sample.MediaProperties, sample.ControlSession);
            if (snapshot is not null && QQMusicTrackPreview.Track.From(snapshot.Title, snapshot.Artist) ==
                QQMusicTrackPreview.Track.From(sample.Title, sample.Artist))
            {
                _qqPlayback.AdoptRecovered(selected, snapshot, sample);
                _qqOwner.Complete();
                Publish(snapshot, selected);
                TryRequestFallbackLyrics();
                return;
            }
        }
        // Track the replacement through a new Windows session manager. A bare QQ
        // baseline keeps the monitor running without feeding old lyrics or clock to the UI.
        _qqPlayback.Select(selected, MediaSnapshot.Disconnected with { IsConnected = true,
            SourceId = QQMusicPlaybackMonitor.SourceId });
        UpdateQQPlaybackTimer();
        PublishQQRecoveryPreview();
    }

    private void LogRefreshError(string stage, Exception ex)
    {
        var signature = $"{stage}:{ex.GetType().Name}:{ex.Message}";
        if (string.Equals(_lastRefreshErrorSignature, signature, StringComparison.Ordinal))
        {
            return;
        }

        _lastRefreshErrorSignature = signature;
        AppLogService.Current?.Warn("Media", $"媒体刷新异常 ({stage}) / refresh failed: {ex.GetType().Name}: {ex.Message}");
    }

    private void RefreshSnapshot(bool refreshMetadata = false, bool appleTimerPoll = false)
    {
        if (_catalog.TryGetSnapshot(out var sessions))
        {
            PublishDiscoveredSources(sessions);
            RefreshSnapshot(FilterSessions(sessions), refreshMetadata, appleTimerPoll);
        }
    }

    private static async Task<GlobalSystemMediaTransportControlsSessionMediaProperties?> ReadNativePropertiesAsync(
        GlobalSystemMediaTransportControlsSession session)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        return await session.TryGetMediaPropertiesAsync().AsTask(timeout.Token).WaitAsync(timeout.Token);
    }

    private async Task RefreshNativeSnapshotAsync(MediaSession selected, bool appleTimerPoll)
    {
        var ticket = appleTimerPoll ? _nativeSnapshotReads.TryBeginPoll() : _nativeSnapshotReads.Begin();
        if (ticket is not { } read) return;
        var connection = _catalog.ConnectionVersion;
        try
        {
            if (selected.ControlSession is not { } held) return;
            // Bound discovery too: a stalled Windows manager must not suppress all future polls.
            using var lookupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var matches = await NativeMediaTransport.FindCurrentAsync(held.SourceAppUserModelId, lookupTimeout.Token);
            var current = NativeMediaTransport.SelectTarget(matches, IsAppleMusic(selected.Id) ? null : held);
            if (_isDisposed || !_nativeSnapshotReads.IsCurrent(read) || connection != _catalog.ConnectionVersion ||
                _selection.SelectedKey != selected.Id || current is null) return;
            var properties = await ReadNativePropertiesAsync(current);
            if (_isDisposed || !_nativeSnapshotReads.IsCurrent(read) || connection != _catalog.ConnectionVersion ||
                _selection.SelectedKey != selected.Id) return;
            if (properties is null || !BuildNativeSnapshot(selected, current, properties))
                _catalog.TryRecoverReplacedSession(selected);
        }
        catch (Exception ex)
        {
            LogRefreshError("native-snapshot", ex);
        }
        finally { _nativeSnapshotReads.End(read); }
    }

    private async Task PublishNetEaseReadbackAsync(GlobalSystemMediaTransportControlsSession fresh, Func<bool> stillSelected)
    {
        if (!await TryPublishNativeReadbackAsync(fresh, stillSelected))
        {
            var snapshot = await NetEaseTransport.ReadSnapshotAsync(fresh);
            if (snapshot is null || !stillSelected()) return;
            _netEaseNativeReadback = snapshot;
            _netEaseNativeReadAt = DateTimeOffset.UtcNow;
            PublishResolved(ResolveSnapshot(_sessionSnapshot));
        }
        _sourceProviders.OfType<NetEaseMediaProvider>().FirstOrDefault()?.ForceRefreshNow();
    }

    private async Task<bool> TryPublishNativeReadbackAsync(GlobalSystemMediaTransportControlsSession fresh, Func<bool>? stillSelected = null)
    {
        if (!_catalog.TryGetSnapshot(out var sessions) ||
            sessions.FirstOrDefault(s => s.Id == _selection.SelectedKey) is not { } selected ||
            !string.Equals(selected.ControlSession?.SourceAppUserModelId, fresh.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase))
            return false;

        _nativeCommandSession = selected;
        var read = _nativeSnapshotReads.Begin();
        var connection = _catalog.ConnectionVersion;
        try
        {
            GlobalSystemMediaTransportControlsSessionMediaProperties? properties;
            try
            {
                properties = await ReadNativePropertiesAsync(fresh);
            }
            catch (Exception ex)
            {
                LogRefreshError("native-readback", ex);
                return false;
            }
            if (_isDisposed || !_nativeSnapshotReads.IsCurrent(read) || connection != _catalog.ConnectionVersion ||
                _selection.SelectedKey != selected.Id || (stillSelected is not null && !stillSelected()) ||
                properties is null)
                return false;
            return BuildNativeSnapshot(selected, fresh, properties);
        }
        finally { _nativeSnapshotReads.End(read); }
    }

    private bool BuildNativeSnapshot(
        MediaSession selected,
        GlobalSystemMediaTransportControlsSession fresh,
        GlobalSystemMediaTransportControlsSessionMediaProperties properties)
    {
        bool artwork = Interlocked.Exchange(ref _artworkRefreshNeeded, 0) != 0;
        if (_snapshotBuilder.Build(selected, _catalog.IsStarted, properties, fresh, artwork) is not { } snapshot) return false;
        if (NetEaseTransport.IsSource(snapshot.SourceId))
        {
            _netEaseNativeReadback = snapshot;
            _netEaseNativeReadAt = DateTimeOffset.UtcNow;
        }
        Publish(snapshot, selected);
        TryRequestFallbackLyrics();
        return true;
    }

    private void RefreshSnapshot(IReadOnlyList<MediaSession> sessions, bool refreshMetadata = false, bool appleTimerPoll = false)
    {
        if (_isDisposed || ShouldWaitForManualSession(sessions))
        {
            return;
        }

        try
        {
            var allowBrowserAutoFollow = SettingsManager.Current.SmtcSourceFilter.AutoFollowBrowserMedia;
            var beforeSelectedKey = _selection.SelectedKey;
            var selected = _selection.Resolve(sessions, allowBrowserAutoFollow);
            if (selected is null && _selection.IsMissingSessionGraceActive)
            {
                return;
            }

            if (_selection.TryAutoSwitchToPlaying(sessions, GetObservedSessionPlaying(selected), allowBrowserAutoFollow))
            {
                selected = sessions.FirstOrDefault(session =>
                    string.Equals(session.Id, _selection.SelectedKey, StringComparison.Ordinal));
            }

            if (!string.Equals(beforeSelectedKey, _selection.SelectedKey, StringComparison.Ordinal))
            {
                Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
                PublishSessions(sessions);
            }

            if (selected is not null && MediaSessionGuard.GetSourceId(selected) == QQMusicPlaybackMonitor.SourceId)
            {
                CheckQQProcess();
                if (_qqOwner.Waiting)
                {
                    RefreshRestartedQQ(selected);
                    return;
                }
            }

            if (!ReferenceEquals(selected, _nativeCommandSession)) _nativeCommandSession = null;
            if (selected is not null && _catalog.IsStarted && (IsAppleMusic(selected.Id) || _nativeCommandSession is not null))
            {
                if (IsAppleMusic(selected.Id) && !_appleSnapshotTimer.IsEnabled)
                    UpdateAppleSnapshotTimer(CurrentSnapshot is { } cur && IsAppleMusic(cur.SourceId)
                        ? cur
                        : MediaSnapshot.Disconnected with { SourceId = selected.Id });
                _ = RefreshNativeSnapshotAsync(selected, appleTimerPoll && IsAppleMusic(selected.Id));
                return;
            }

            var control = GetCurrentControlSession(selected);
            GlobalSystemMediaTransportControlsSessionMediaProperties? properties = null;
            if (selected is not null && control is not null && _catalog.IsStarted)
            {
                if (_qqPlayback.GetFreshControlSession(selected) is not null)
                    properties = _qqPlayback.Latest?.MediaProperties;
                if (properties is null)
                {
                    var metadata = GetMetadata(selected, control, refreshMetadata);
                    if (!metadata.HasResult)
                    {
                        if (_sessionSnapshot.IsConnected && !ReferenceEquals(selected, _snapshotSession))
                        {
                            _snapshotBuilder.Build(null, false, null);
                            var sourceId = control.SourceAppUserModelId ?? MediaSessionGuard.GetSourceId(selected);
                            Publish(MediaSnapshot.Disconnected with
                            {
                                IsConnected = true, SourceId = sourceId,
                                SourceName = MediaSourceNameFormatter.GetDisplayName(sourceId, Translations.Get("Service.MediaSource.Unknown"))
                            }, selected);
                        }
                        return;
                    }
                    properties = metadata.Value;
                }
            }
            var refreshArtwork = Interlocked.Exchange(ref _artworkRefreshNeeded, 0) != 0;
            var snapshot = _snapshotBuilder.Build(selected, _catalog.IsStarted, properties, control, refreshArtwork);
            if (snapshot is null)
            {
                // QQ can replace a session without changing its AUMId. A confirmed
                // replacement triggers a fresh directory and a new metadata read.
                if (selected is not null)
                {
                    _catalog.TryRecoverReplacedSession(selected);
                }

                return;
            }

            Publish(snapshot, selected);
            TryRequestFallbackLyrics();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MediaSessionService] Failed to refresh snapshot: {ex}");
            LogRefreshError("snapshot", ex);
        }
    }

    private void PublishSessions(IReadOnlyList<MediaSession> sessions)
    {
        var finalOptions = BuildSessionOptions(sessions, includeTrackTitles: false);
        if (finalOptions.SequenceEqual(_lastSessionOptions))
        {
            return;
        }

        _lastSessionOptions = finalOptions;
        SessionsChanged?.Invoke(finalOptions);
    }

    private MediaSessionOption[] BuildSessionOptions(IReadOnlyList<MediaSession> sessions, bool includeTrackTitles, Action? titlesReady = null)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var activeStandalone = GetActiveDisplayedStandaloneProvider(CurrentSnapshot ?? _lastResolvedSnapshot);
        var options = new List<MediaSessionOption>(sessions.Count + _sourceProviders.Count);
        var now = DateTimeOffset.UtcNow;

        foreach (var session in sessions)
        {
            var sourceId = MediaSessionGuard.GetSourceId(session);
            occurrences.TryGetValue(sourceId, out var occurrence);
            occurrence++;
            occurrences[sourceId] = occurrence;
            var displayName = MediaSourceNameFormatter.GetDisplayName(sourceId, Translations.Get("Service.MediaSource.Unknown"));
            if (occurrence > 1)
            {
                displayName = $"{displayName} ({occurrence})";
            }

            var isBrowser = MediaSourceKindPolicy.IsBrowser(sourceId);
            var isSelected = activeStandalone is null
                ? string.Equals(session.Id, _selection.SelectedKey, StringComparison.Ordinal)
                : _uniqueSystemProviders.Contains(activeStandalone) && activeStandalone.CanHandle(sourceId);
            var rawPlaying = _qqPlayback.GetPlaying(session) ?? IsPlaying(session);
            var isPlaying = _qqPlayback.GetPlaying(session) ??
                            (isBrowser ? MediaSessionSelectionService.IsSessionPlayingFresh(session, now) : rawPlaying);
            var trackTitle = _sessionMetadata.TryGetValue(session, out var known) ? known.Value?.Title?.Trim() ?? string.Empty : string.Empty;
            if (includeTrackTitles)
            {
                trackTitle = isSelected && CurrentSnapshot is { IsConnected: true } displayed &&
                             (activeStandalone is not null || ReferenceEquals(session, _snapshotSession) && displayed.SourceId == _sessionSnapshot.SourceId) &&
                             !string.IsNullOrWhiteSpace(displayed.Title)
                    ? displayed.Title
                    : TryReadSessionTitle(session, titlesReady) ?? string.Empty;
            }

            options.Add(new MediaSessionOption(
                session.Id,
                sourceId,
                displayName,
                isPlaying,
                isSelected,
                trackTitle,
                isBrowser,
                rawPlaying));
        }

        foreach (var (provider, snapshot) in GetActiveStandaloneProviders(sessions, applyFilter: true))
        {
            var displayName = MediaSourceNameFormatter.GetDisplayName(snapshot.SourceId, Translations.Get("Service.MediaSource.Unknown"));
            options.Add(new MediaSessionOption(
                provider.ProviderKey,
                snapshot.SourceId,
                displayName,
                snapshot.IsPlaying,
                ReferenceEquals(provider, activeStandalone),
                includeTrackTitles ? snapshot.Title : string.Empty,
                IsBrowser: provider is YouTubeMusicWebProvider,
                IsClaimedPlaying: snapshot.IsPlaying));
        }

        return options.ToArray();
    }

    private IEnumerable<(IControllableMediaSourceProvider Provider, MediaSnapshot Snapshot)> GetActiveStandaloneProviders(
        IReadOnlyList<MediaSession> sessions,
        bool applyFilter)
    {
        var filter = SettingsManager.Current.SmtcSourceFilter;
        foreach (var provider in _sourceProviders.OfType<IControllableMediaSourceProvider>())
        {
            if (!_sourceSnapshots.TryGetValue(provider, out var snapshot) || snapshot is not { IsConnected: true })
            {
                continue;
            }

            if ((provider.ProviderKey != _selectedProviderKey || _uniqueSystemProviders.Contains(provider)) &&
                sessions.Any(session => MediaSessionGuard.IsUsable(session) && provider.CanHandle(MediaSessionGuard.GetSourceId(session))))
            {
                continue;
            }

            if (applyFilter && !MediaSourceFilterPolicy.IsAllowed(snapshot.SourceId, filter))
            {
                continue;
            }

            yield return (provider, snapshot);
        }
    }

    private IControllableMediaSourceProvider? FindActiveStandaloneProvider(string key, IReadOnlyList<MediaSession> sessions) =>
        GetActiveStandaloneProviders(sessions, applyFilter: true)
            .FirstOrDefault(entry => string.Equals(entry.Provider.ProviderKey, key, StringComparison.Ordinal))
            .Provider;

    private IReadOnlyList<MediaSession> FilterSessions(IReadOnlyList<MediaSession> sessions)
    {
        // 会话列表的唯一消费入口：第三方库可能在目录拷贝之后关闭会话，这里再次剔除已失效实例，
        // 使选择、快照、菜单和命令只面对仍可读取的会话。
        // The single consumption point for the session list: the third-party library can close a session after the catalog
        // copied it, so unusable instances are dropped here and selection, snapshots, menus, and commands only ever see
        // readable sessions.
        var usable = sessions.Where(MediaSessionGuard.IsUsable);
        if (_qqOwner.Waiting && _qqOwner.Current is null)
            usable = usable.Where(s => MediaSessionGuard.GetSourceId(s) != QQMusicPlaybackMonitor.SourceId);
        var settings = SettingsManager.Current.SmtcSourceFilter;
        if (!settings.Enabled)
        {
            // Turning off the configurable filter must not reintroduce blocked or unsupported sources.
            return usable.Where(session => !MediaSourceKindPolicy.IsBlockedSource(
                MediaSessionGuard.GetSourceId(session))).ToArray();
        }
        return usable.Where(session => MediaSourceFilterPolicy.IsAllowed(
            MediaSessionGuard.GetSourceId(session),
            settings)).ToArray();
    }

    private void PublishDiscoveredSources(IReadOnlyList<MediaSession> sessions)
    {
        var sourceIds = sessions
            .Select(MediaSessionGuard.GetSourceId)
            .Concat(GetActiveStandaloneProviders(sessions, applyFilter: false).Select(entry => entry.Snapshot.SourceId))
            .Where(sourceId => !string.IsNullOrWhiteSpace(sourceId) && !MediaSourceKindPolicy.IsBlockedSource(sourceId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(sourceId => sourceId, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (sourceIds.SequenceEqual(_lastDiscoveredSourceIds, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        _lastDiscoveredSourceIds = sourceIds;
        var sources = sourceIds
            .Select(_sourceActivator.Describe)
            .OrderBy(source => source.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        if (sources.SequenceEqual(_lastDiscoveredSources))
            return;
        _lastDiscoveredSources = sources;
        DiscoveredSourcesChanged?.Invoke(sources);
    }

    private void UpdateQQPlaybackTimer()
    {
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff)
        {
            _qqPlaybackTimer.IsEnabled = false;
            return;
        }

        var shouldRun = _qqPlayback.IsSelected || _qqOwner.WatchWithoutSession(DateTimeOffset.UtcNow);
        if (!shouldRun)
        {
            _qqPlaybackTimer.IsEnabled = false;
            return;
        }

        var inCommandWindow = _lastQQCommand != 0 && Stopwatch.GetElapsedTime(_lastQQCommand) < TimeSpan.FromSeconds(1);
        var qqPaused = !_qqOwner.Waiting &&
                       _qqPlayback.IsSelected &&
                       (CurrentSnapshot is { SourceId: QQMusicPlaybackMonitor.SourceId, IsPlaying: false } ||
                        (_sessionSnapshot.SourceId == QQMusicPlaybackMonitor.SourceId && !_sessionSnapshot.IsPlaying && _qqPlayback.Latest?.Playing != true));

        var desiredInterval = inCommandWindow
            ? CommandQQPoll
            : (_pruneLevel >= MemoryPruneLevel.Idle || qqPaused ? PausedQQPoll : NormalQQPoll);
        if (_qqPlaybackTimer.Interval != desiredInterval)
        {
            _qqPlaybackTimer.Interval = desiredInterval;
        }

        _qqPlaybackTimer.IsEnabled = true;
    }

    private void UpdateKugouTimelineTimer(bool kugou, bool isPlaying)
    {
        var needsInitialRead = kugou && _kugouState is null;
        var shouldRun = !_isDisposed && kugou && _pruneLevel < MemoryPruneLevel.DisplayOff && (isPlaying || needsInitialRead);
        if (!shouldRun)
        {
            _kugouTimelineTimer.IsEnabled = false;
            return;
        }

        var desiredInterval = ResolveFallbackTimelinePollInterval(needsInitialRead, _pruneLevel, NormalKugouTimelinePoll);
        if (_kugouTimelineTimer.Interval != desiredInterval)
        {
            _kugouTimelineTimer.Interval = desiredInterval;
        }

        _kugouTimelineTimer.IsEnabled = true;
    }

    private void UpdateFoobarTimelineTimer(bool foobarNeedsTimeline, bool isPlaying)
    {
        var needsInitialRead = foobarNeedsTimeline && _foobarTimelineState is null;
        var shouldRun = !_isDisposed && foobarNeedsTimeline && _pruneLevel < MemoryPruneLevel.DisplayOff && (isPlaying || needsInitialRead);
        if (!shouldRun)
        {
            _foobarTimelineTimer.IsEnabled = false;
            return;
        }

        var desiredInterval = ResolveFallbackTimelinePollInterval(needsInitialRead, _pruneLevel, NormalFoobarTimelinePoll);
        if (_foobarTimelineTimer.Interval != desiredInterval)
        {
            _foobarTimelineTimer.Interval = desiredInterval;
        }

        _foobarTimelineTimer.IsEnabled = true;
    }

    internal static TimeSpan ResolveFallbackTimelinePollInterval(
        bool needsInitialRead,
        MemoryPruneLevel pruneLevel,
        TimeSpan normalInterval) =>
        needsInitialRead
            ? FastFallbackTimelinePoll
            : (pruneLevel >= MemoryPruneLevel.Idle ? IdleFallbackTimelinePoll : normalInterval);

    private bool? GetObservedSessionPlaying(MediaSession? selected)
    {
        if (_qqPlayback.GetPlaying(selected) is { } qqPlaying)
        {
            return qqPlaying;
        }

        if (selected is null)
        {
            return null;
        }

        var sourceId = MediaSessionGuard.GetSourceId(selected);
        var beefweb = _sourceProviders.OfType<FoobarBeefwebProvider>().FirstOrDefault();
        if (beefweb is not null &&
            beefweb.CanHandle(sourceId) &&
            _uniqueSystemProviders.Contains(beefweb) &&
            _sourceSnapshots.GetValueOrDefault(beefweb) is { IsConnected: true } sample)
        {
            return sample.IsPlaying;
        }

        return null;
    }

    private void Publish(MediaSnapshot snapshot, MediaSession? selected = null)
    {
        // Regular Apple Music events defer the fallback poll while the native feed is healthy.
        if (IsAppleMusic(snapshot.SourceId)) _appleSnapshotTimer.Stop();
        if (snapshot.IsConnected && !string.IsNullOrWhiteSpace(snapshot.Title))
        {
            _systemResyncTimer.Stop();
            _systemRetryIndex = 0;
            _waitingForManualSession = false;
        }
        if (_sessionSnapshot.SourceId == QQMusicPlaybackMonitor.SourceId && !snapshot.IsConnected)
            _qqOwner.LostSession(_sessionSnapshot, DateTimeOffset.UtcNow);
        else if (snapshot.IsConnected && snapshot.SourceId != QQMusicPlaybackMonitor.SourceId)
            _qqOwner.Complete();
        _snapshotSession = selected;
        _sessionSnapshot = snapshot;
        _qqPlayback.Select(selected, snapshot);
        if (!_qqPlayback.HasUniqueControlSession)
            _qqTrackPreview.Clear();
        foreach (var provider in _sourceProviders)
        {
            provider.UpdateSessionSnapshot(snapshot);
        }
        PublishResolved(ResolveSnapshot(snapshot));
        UpdateQQPlaybackTimer();
    }

    private MediaSnapshot ResolveSnapshot(MediaSnapshot snapshot)
    {
        _resolvedUsedSourceProvider = false;
        var web = _sourceProviders.OfType<YouTubeMusicWebProvider>().FirstOrDefault();
        var filter = SettingsManager.Current.SmtcSourceFilter;
        if (HasManualSelection)
            _standaloneSelection.Clear();

        if (_selectedProviderKey is not null)
        {
            var manualProvider = _sourceProviders
                .OfType<IControllableMediaSourceProvider>()
                .FirstOrDefault(provider => string.Equals(provider.ProviderKey, _selectedProviderKey, StringComparison.Ordinal));
            var hasMatchingNative = manualProvider is not null && snapshot.IsConnected && _uniqueSystemProviders.Contains(manualProvider) &&
                manualProvider.CanHandle(snapshot.SourceId) && MediaSourceFilterPolicy.IsAllowed(snapshot.SourceId, filter);
            if (!hasMatchingNative)
            {
                if (manualProvider is not null && _sourceSnapshots.GetValueOrDefault(manualProvider) is { IsConnected: true } manualSnapshot &&
                    MediaSourceFilterPolicy.IsAllowed(manualSnapshot.SourceId, filter))
                {
                    web?.SetSelected(ReferenceEquals(manualProvider, web));
                    return manualSnapshot;
                }

                _selectedProviderKey = null;
            }
        }

        web?.SetSelected(false);

        var baselineAllowed = snapshot.IsConnected && MediaSourceFilterPolicy.IsAllowed(snapshot.SourceId, filter);
        var provider = baselineAllowed ? _sourceProviders.FirstOrDefault(p => p.CanHandle(snapshot.SourceId)) : null;
        var providerSnapshot = ResolveMatchedProviderSnapshot(
            snapshot,
            provider,
            provider is not null && _uniqueSystemProviders.Contains(provider),
            provider is not null ? _sourceSnapshots.GetValueOrDefault(provider) : null);
        var useProviderClock = providerSnapshot is { Duration: > 0 } &&
            (provider is not NetEaseMediaProvider || snapshot.Duration <= 0 || providerSnapshot.TimelineUpdatedAt >= snapshot.TimelineUpdatedAt);
        var playing = providerSnapshot is null || provider is NetEaseMediaProvider && !useProviderClock
            ? snapshot.IsPlaying : providerSnapshot.IsPlaying;
        if (!baselineAllowed || (!_selection.IsManualSelection && _selectedProviderKey is null &&
            (MediaSourceKindPolicy.IsBrowser(snapshot.SourceId) || !playing)))
        {
            var standalone = _standaloneSelection.Resolve(_sourceProviders
                .Where(p => p != provider && p is not YouTubeMusicWebProvider)
                .Select(p => _sourceSnapshots.GetValueOrDefault(p))
                .Where(s => s is { IsConnected: true } && MediaSourceFilterPolicy.IsAllowed(s.SourceId, filter)),
                allowPausedFallback: !baselineAllowed);
            if (standalone is not null) return standalone;
        }
        else _standaloneSelection.Clear();

        if (!baselineAllowed) return MediaSnapshot.Disconnected;
        if (providerSnapshot is not { IsConnected: true }) return snapshot;
        _resolvedUsedSourceProvider = true;
        var supportsDirectTransport = NetEaseTransport.IsSource(snapshot.SourceId) || provider is IControllableMediaSourceProvider;
        var useSystemClock = snapshot.Duration > 0 && !useProviderClock;
        var useProviderRepeat = supportsDirectTransport && providerSnapshot.CanChangeRepeat && !snapshot.CanChangeRepeat;
        return providerSnapshot with
        {
            SourceId = snapshot.SourceId,
            IsPlaying = playing,
            Artwork = ResolveMergedProviderArtwork(
                snapshot,
                providerSnapshot,
                allowMismatchedFallback: provider is FoobarBeefwebProvider or NetEaseMediaProvider),
            Position = useSystemClock ? snapshot.Position : providerSnapshot.Position,
            Duration = useSystemClock ? snapshot.Duration : providerSnapshot.Duration,
            TimelineUpdatedAt = useSystemClock ? snapshot.TimelineUpdatedAt : providerSnapshot.TimelineUpdatedAt,
            CanPlayPause = snapshot.CanPlayPause || (supportsDirectTransport && providerSnapshot.CanPlayPause),
            CanSkipPrevious = snapshot.CanSkipPrevious || (supportsDirectTransport && providerSnapshot.CanSkipPrevious),
            CanSkipNext = snapshot.CanSkipNext || (supportsDirectTransport && providerSnapshot.CanSkipNext),
            CanSeek = snapshot.CanSeek || supportsDirectTransport && providerSnapshot.CanSeek,
            CanChangeRepeat = useProviderRepeat ? providerSnapshot.CanChangeRepeat : snapshot.CanChangeRepeat,
            RepeatMode = useProviderRepeat ? providerSnapshot.RepeatMode : snapshot.RepeatMode,
            PlaybackRate = useSystemClock || provider is NetEaseMediaProvider ? snapshot.PlaybackRate : providerSnapshot.PlaybackRate
        };
    }

    internal static MediaSnapshot? ResolveMatchedProviderSnapshot(
        MediaSnapshot baseline,
        IMediaSourceProvider? provider,
        bool hasUniqueSystemSession,
        MediaSnapshot? candidate)
    {
        if (provider is null || candidate is not { IsConnected: true })
            return null;

        if (provider is NetEaseMediaProvider)
        {
            // Allow merging NetEase memory clock/lyrics even when Windows lists >1 cloudmusic.exe SMTC session
            // (e.g. winrt_utils.dll + CEF), as long as the baseline carries a non-empty matching track title.
            if (!hasUniqueSystemSession && string.IsNullOrWhiteSpace(baseline.Title))
                return null;

            return NetEaseMediaProvider.MatchesSystemRecording(baseline, candidate) ? candidate : null;
        }

        return hasUniqueSystemSession ? candidate : null;
    }

    internal static ImageSource? ResolveMergedProviderArtwork(
        MediaSnapshot smtcSnapshot,
        MediaSnapshot providerSnapshot,
        bool allowMismatchedFallback)
    {
        if (providerSnapshot.Artwork is not null)
        {
            return providerSnapshot.Artwork;
        }

        if (smtcSnapshot.Artwork is null)
        {
            return null;
        }

        if (allowMismatchedFallback)
        {
            return smtcSnapshot.Artwork;
        }

        var providerTitle = providerSnapshot.Title?.Trim();
        var smtcTitle = smtcSnapshot.Title?.Trim();
        if (string.IsNullOrWhiteSpace(providerTitle) || string.IsNullOrWhiteSpace(smtcTitle))
        {
            return null;
        }

        if (string.Equals(providerTitle, smtcTitle, StringComparison.OrdinalIgnoreCase))
        {
            return smtcSnapshot.Artwork;
        }

        var normalizedProvider = TrackMetadataNormalizer.NormalizeForEnrichment(
            providerTitle,
            providerSnapshot.Artist,
            providerSnapshot.SourceId,
            null).Title;
        var normalizedSmtc = TrackMetadataNormalizer.NormalizeForEnrichment(
            smtcTitle,
            smtcSnapshot.Artist,
            smtcSnapshot.SourceId,
            null).Title;
        return !string.IsNullOrWhiteSpace(normalizedProvider) &&
               string.Equals(normalizedProvider, normalizedSmtc, StringComparison.OrdinalIgnoreCase)
            ? smtcSnapshot.Artwork
            : null;
    }

    private void PublishResolved(MediaSnapshot snapshot)
    {
        if (_isDisposed)
        {
            return;
        }
        if (_selectedProviderKey is null && _qqOwner.Waiting && (snapshot.SourceId == QQMusicPlaybackMonitor.SourceId || !snapshot.IsConnected ||
            (_selection.SelectedKey is null && !snapshot.IsPlaying && _qqOwner.Current is not null &&
             _qqOwner.WatchWithoutSession(DateTimeOffset.UtcNow) && _qqOwner.ReadCaption() is not null)))
        {
            PublishQQRecoveryPreview();
            return;
        }

        if (_qqPlayback.HasSample && string.Equals(snapshot.SourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase))
        {
            snapshot = _qqPlayback.Apply(snapshot);
        }
        if (!NetEaseTransport.IsSource(snapshot.SourceId)) _netEaseNativeReadback = null;
        if (snapshot.SourceId == NetEaseMediaProvider.MemoryPlayerSourceId && _netEaseNativeReadback is { } native)
        {
            var resolved = NetEaseTransport.MergeReadback(snapshot, native, _netEaseNativeReadAt);
            // A disagreement may also be a new action in the native player. Re-read before preferring either stale report.
            if (!ReferenceEquals(snapshot, resolved) && !_checkingNetEaseReadback &&
                DateTimeOffset.UtcNow - _netEaseNativeReadAt >= TimeSpan.FromMilliseconds(350))
                _ = CheckNetEaseReadbackAsync(native);
            snapshot = resolved;
        }
        snapshot = _playbackExpectation.Apply(snapshot, !_qqPlayback.WaitingForCommandSample, DateTimeOffset.UtcNow);
        snapshot = _qqTrackPreview.Apply(snapshot, _sessionSnapshot);
        if (!snapshot.CanSeek && GetQQSeekOwner(snapshot).HasValue)
            snapshot = snapshot with { CanSeek = true };
        PublishDisplay(snapshot);
    }

    private async Task CheckNetEaseReadbackAsync(MediaSnapshot previous)
    {
        _checkingNetEaseReadback = true;
        try
        {
            var matches = await NativeMediaTransport.FindCurrentAsync(previous.SourceId);
            var sample = matches is [var session] ? await NetEaseTransport.ReadSnapshotAsync(session) : null;
            if (_isDisposed || !ReferenceEquals(previous, _netEaseNativeReadback)) return;
            _netEaseNativeReadback = sample;
            _netEaseNativeReadAt = DateTimeOffset.UtcNow;
            PublishResolved(ResolveSnapshot(_sessionSnapshot));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            LogRefreshError("netease-readback", ex);
        }
        finally { _checkingNetEaseReadback = false; }
    }

    private readonly record struct PublishDisplayResult(
        bool ShouldInvoke,
        MediaSnapshot? Snapshot,
        CancellationTokenSource? RetiredKugouContext,
        CancellationTokenSource? RetiredFoobarTimelineContext);

    private (MediaSnapshot Owner, LyricsResult Lyrics)? _sharedLyricsOverride;
    private long _sharePlaybackGeneration;

    internal (MediaSnapshot Snapshot, long Generation) CaptureSharedLyricsContext()
    {
        lock (_publishGate)
            return (_lastResolvedSnapshot, _sharePlaybackGeneration);
    }

    internal bool ApplySharedLyrics(MediaSnapshot requestedFor, long generation, LyricsResult lyrics)
    {
        PublishDisplayResult result;
        lock (_publishGate)
        {
            var live = _lastResolvedSnapshot;
            if (_isDisposed || generation != _sharePlaybackGeneration ||
                !SodaShareLyrics.SamePlayback(requestedFor, live)) return false;
            _sharedLyricsOverride = (live, lyrics);
            result = PreparePublishDisplayLocked(live);
        }
        FinalizePublishDisplay(result);
        return true;
    }

    private void PublishDisplay(MediaSnapshot snapshot)
    {
        PublishDisplayResult result;
        lock (_publishGate)
        {
            result = PreparePublishDisplayLocked(snapshot);
        }

        FinalizePublishDisplay(result);
    }

    private PublishDisplayResult PreparePublishDisplayLocked(MediaSnapshot snapshot)
    {
        if (_isDisposed)
            return default;

        CancellationTokenSource? retiredKugou = null;
        CancellationTokenSource? retiredFoobar = null;

        // Both transport commands and later adjustments must start from the provider's original times.
        var previousLyrics = _lastResolvedSnapshot.Lyrics;
        bool spotify = snapshot.IsConnected && SpotifyTransport.IsDesktopSource(snapshot.SourceId);
        bool kugou = snapshot.IsConnected && KugouClientControls.IsSource(snapshot.SourceId);
        bool foobarNeedsTimeline = snapshot.IsConnected &&
                                   FoobarClientTimeline.IsSource(snapshot.SourceId) &&
                                   snapshot.Duration <= 0;
        UpdateAppleSnapshotTimer(snapshot);
        var playStateChanged = _lastResolvedSnapshot.IsConnected &&
                               snapshot.IsConnected &&
                               string.Equals(_lastResolvedSnapshot.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase) &&
                               _lastResolvedSnapshot.IsPlaying != snapshot.IsPlaying;
        if (_nativeModeSource != snapshot.SourceId || kugou && !IsDisplayedRecording(snapshot))
        {
            retiredKugou = _kugouContext;
            _kugouContext = kugou ? new CancellationTokenSource() : null;
            _kugouState = null;
            _kugouReadAt = default;
            _kugouNullReads = 0;
            if (kugou)
            {
                _nativeMode = MediaRepeatMode.Unavailable;
                _dispatcher.BeginInvoke(new Action(() => _ = RefreshPlaybackModeAsync()));
            }
        }
        else if (kugou && playStateChanged)
        {
            var now = DateTimeOffset.UtcNow;
            if (_kugouState is { Duration: > 0 } currentKugou)
            {
                if (!snapshot.IsPlaying)
                {
                    var elapsed = currentKugou.UpdatedAt != default ? Math.Max(0, (now - currentKugou.UpdatedAt).TotalSeconds) : 0;
                    _kugouState = currentKugou with
                    {
                        Position = Math.Clamp(currentKugou.Position + elapsed, 0, currentKugou.Duration),
                        UpdatedAt = now
                    };
                }
                else
                {
                    _kugouState = currentKugou with { UpdatedAt = now };
                }
            }
            if (snapshot.IsPlaying)
            {
                _kugouReadAt = default;
                _dispatcher.BeginInvoke(new Action(() => _ = RefreshPlaybackModeAsync()));
            }
        }
        UpdateKugouTimelineTimer(kugou, snapshot.IsPlaying);
        var foobarTrackKey = foobarNeedsTimeline
            ? $"{snapshot.SourceId}\u001f{snapshot.Title}\u001f{snapshot.Artist}"
            : null;
        var foobarTrackChanged = !string.Equals(_foobarTimelineTrackKey, foobarTrackKey, StringComparison.Ordinal);
        var foobarPlayStateChanged = foobarNeedsTimeline && _lastResolvedSnapshot.IsPlaying != snapshot.IsPlaying;
        if (!foobarNeedsTimeline || foobarTrackChanged)
        {
            retiredFoobar = _foobarTimelineContext;
            _foobarTimelineContext = foobarNeedsTimeline ? new CancellationTokenSource() : null;
            _foobarTimelineState = null;
            _foobarTimelineReadAt = default;
            _foobarNullReads = 0;
            _foobarTimelineTrackKey = foobarTrackKey;
            if (foobarNeedsTimeline)
            {
                _dispatcher.BeginInvoke(new Action(() => _ = RefreshFoobarTimelineAsync(force: true)));
            }
        }
        else if (foobarPlayStateChanged)
        {
            var now = DateTimeOffset.UtcNow;
            if (_foobarTimelineState is { Duration: > 0 } currentFoobar)
            {
                if (!snapshot.IsPlaying)
                {
                    var elapsed = currentFoobar.UpdatedAt != default ? Math.Max(0, (now - currentFoobar.UpdatedAt).TotalSeconds) : 0;
                    _foobarTimelineState = currentFoobar with
                    {
                        Position = Math.Clamp(currentFoobar.Position + elapsed, 0, currentFoobar.Duration),
                        UpdatedAt = now
                    };
                }
                else
                {
                    _foobarTimelineState = currentFoobar with { UpdatedAt = now };
                }
            }
            _dispatcher.BeginInvoke(new Action(() => _ = RefreshFoobarTimelineAsync(force: true)));
        }
        UpdateFoobarTimelineTimer(foobarNeedsTimeline, snapshot.IsPlaying);
        if (_nativeModeSource != snapshot.SourceId || spotify && !IsDisplayedRecording(snapshot))
        {
            _spotifyTrack = null;
            _spotifySeekClock = null;
            _spotifyReadAt = default;
            if (spotify && SpotifyTransport.Current.Connection?.DeviceId is not null)
                _dispatcher.BeginInvoke(new Action(() => _ = RefreshPlaybackModeAsync()));
        }
        // Raw identity comparison is allocation-free on the hot playback clock path.
        if (_lastResolvedSnapshot.IsConnected != snapshot.IsConnected ||
            (snapshot.IsConnected &&
             (!string.Equals(_lastResolvedSnapshot.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase) ||
              !string.Equals(_lastResolvedSnapshot.Title, snapshot.Title, StringComparison.Ordinal) ||
              !string.Equals(_lastResolvedSnapshot.Artist, snapshot.Artist, StringComparison.Ordinal) ||
              Math.Abs(_lastResolvedSnapshot.Duration - snapshot.Duration) > 2)))
            _sharePlaybackGeneration++;
        _lastResolvedSnapshot = snapshot;
        if (_nativeModeSource != snapshot.SourceId)
        {
            _nativeModeSource = snapshot.SourceId;
            _nativeMode = MediaRepeatMode.Unavailable;
        }
        if (MediaRepeatAvailability.UsesNativeMode(snapshot.SourceId))
            snapshot = snapshot with { RepeatMode = _nativeMode, CanChangeRepeat = _nativeMode != MediaRepeatMode.Unavailable };
        if (kugou && _kugouState is { Duration: > 0 } kugouTrack &&
            (snapshot.Duration <= 0 || (!snapshot.CanSeek && snapshot.Position <= 0.01)))
            snapshot = snapshot with
            {
                Position = kugouTrack.Position,
                Duration = kugouTrack.Duration,
                TimelineUpdatedAt = kugouTrack.UpdatedAt,
                CanSeek = snapshot.CanSeek || kugouTrack.CanSeek
            };
        if (foobarNeedsTimeline && _foobarTimelineState is { Duration: > 0 } foobarTrack)
            snapshot = snapshot with
            {
                Position = foobarTrack.Position,
                Duration = foobarTrack.Duration,
                TimelineUpdatedAt = foobarTrack.UpdatedAt,
                CanSeek = false
            };
        if (spotify && SpotifyTransport.Current.Connection?.DeviceId is not null)
        {
            if (_spotifyTrack is { } track)
            {
                if (_spotifySeekClock is { } confirmed && (!confirmed.SameItem(track) ||
                    !KeepSpotifySeekClock(snapshot, confirmed, DateTimeOffset.UtcNow)))
                    _spotifySeekClock = null;
                var clock = _spotifySeekClock is { } seek && seek.ObservedAt > track.ObservedAt ? seek : track;
                bool useConnectTimeline = clock.DurationSeconds > 0 && clock.PositionSeconds.HasValue &&
                    (snapshot.Duration <= 0 || _spotifySeekClock is not null || clock.ObservedAt > snapshot.TimelineUpdatedAt);
                snapshot = snapshot with
                {
                    RepeatMode = track.Mode, CanChangeRepeat = track.CanChangeMode,
                    CanPlayPause = track.CanPlayPause, CanSkipPrevious = track.CanSkipPrevious, CanSkipNext = track.CanSkipNext,
                    CanSeek = track.CanSeek && (snapshot.Duration > 0 || useConnectTimeline),
                    Duration = snapshot.Duration <= 0 && useConnectTimeline ? clock.DurationSeconds : snapshot.Duration,
                    Position = useConnectTimeline ? clock.PositionSeconds!.Value : snapshot.Position,
                    TimelineUpdatedAt = useConnectTimeline ? clock.ObservedAt : snapshot.TimelineUpdatedAt
                };
            }
            else snapshot = snapshot with { RepeatMode = MediaRepeatMode.Unavailable, CanChangeRepeat = false };
        }
        if (_sharedLyricsOverride is { } shared)
        {
            if (SodaShareLyrics.SamePlayback(shared.Owner, snapshot))
                snapshot = snapshot with { Lyrics = shared.Lyrics };
            else
                _sharedLyricsOverride = null;
        }

        int offset = snapshot.LyricTimingKey is { } key
            ? LyricTimingPolicy.ResolveEffectiveOffsetTenths(key, snapshot.SourceId, snapshot.SourceName)
            : 0;
        if (offset != 0)
        {
            var adjusted = ReferenceEquals(previousLyrics, snapshot.Lyrics) && _lastSnapshot.LyricTimingOffsetTenths == offset
                ? _lastSnapshot.Lyrics
                : LyricTimingPolicy.WithDisplayOffset(snapshot.Lyrics!, offset);
            snapshot = snapshot with { Lyrics = adjusted, LyricTimingOffsetTenths = offset };
        }

        if (Equals(_lastSnapshot, snapshot))
        {
            return new PublishDisplayResult(false, null, retiredKugou, retiredFoobar);
        }

        _lastSnapshot = snapshot;
        CurrentSnapshot = snapshot;
        if (snapshot.IsConnected)
        {
            _lastRefreshErrorSignature = null;
        }
        LogSnapshot(snapshot);
        return new PublishDisplayResult(true, snapshot, retiredKugou, retiredFoobar);
    }

    private void FinalizePublishDisplay(PublishDisplayResult result)
    {
        CancelAndDisposeContext(result.RetiredKugouContext);
        CancelAndDisposeContext(result.RetiredFoobarTimelineContext);

        if (result.ShouldInvoke && result.Snapshot is { } toPublish && !_isDisposed)
        {
            var nextSourceId = toPublish.IsConnected ? toPublish.SourceId : string.Empty;
            if (!string.Equals(_lastTrimmedActiveSourceId, nextSourceId, StringComparison.OrdinalIgnoreCase))
            {
                _lastTrimmedActiveSourceId = nextSourceId;
                TrimNonDisplayedProviderCaches(nextSourceId);
            }

            if (toPublish.IsConnected && toPublish.CanSeek && GetQQSeekOwner(toPublish) is { } qqOwner)
            {
                QQMusicProgress.PrewarmBarCache(toPublish, qqOwner);
            }

            SnapshotChanged?.Invoke(this, toPublish);
        }
    }

    private void TrimNonDisplayedProviderCaches(string? activeSourceId)
    {
        foreach (var provider in _sourceProviders)
        {
            if (!string.IsNullOrWhiteSpace(activeSourceId) && provider.CanHandle(activeSourceId))
            {
                continue;
            }

            if (provider is IPanelIdleMemoryPrunable prunable)
            {
                prunable.PruneAfterPanelIdle();
            }
        }
    }

    private static void CancelAndDisposeContext(CancellationTokenSource? context)
    {
        if (context is null)
        {
            return;
        }

        try
        {
            context.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            context.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// 快照的"有意义变化"指纹：不含时间戳与播放位置。
    ///
    /// 播放器每次轮询都会刷新时间轴时间戳（`TimelineUpdatedAt`），因此暂停时快照也会每 240 毫秒重新发布一次；
    /// 若按发布记录日志，文件与调试输出会被同一行"刷屏"，反而看不清真正发生了什么。轨道、播放状态、控制能力、
    /// 时长、循环、倍速与歌词来源变化才记一行；播放中另外按每秒最多一行记录进度（只在调试输出里）。
    /// Fingerprint of a snapshot's meaningful change, without the timestamp or the playback position.
    ///
    /// A player refreshes the timeline timestamp (`TimelineUpdatedAt`) on every poll, so even a paused track republishes a snapshot every
    /// 240 ms; logging per publication would flood the file and the debug output with the same line and hide what actually happened. Only a
    /// change of track, playback state, control availability, duration, repeat mode, playback rate, or lyric source gets a line, and while
    /// playing at most one progress line per second, which goes to the debug output only.
    /// </summary>
    /// <param name="snapshot">快照。/ The snapshot.</param>
    private static string BuildLogSignature(MediaSnapshot snapshot) =>
        $"{snapshot.SourceId}\u001f{snapshot.SourceName}\u001f{snapshot.Title}\u001f{snapshot.Artist}" +
        $"\u001f{snapshot.IsConnected}\u001f{snapshot.IsPlaying}\u001f{snapshot.Duration:0}" +
        $"\u001f{snapshot.CanSeek}\u001f{snapshot.CanSkipPrevious}\u001f{snapshot.CanSkipNext}" +
        $"\u001f{snapshot.RepeatMode}\u001f{snapshot.PlaybackRate:0.##}\u001f{snapshot.Lyrics?.Source}";

    /// <summary>按上面的规则记录一次快照（真正变化才写，播放中每秒最多一条进度）。/ Logs a snapshot by the rule above: only a real change is written, plus at most one progress line per second while playing.</summary>
    /// <param name="snapshot">快照。/ The snapshot.</param>
    private void LogSnapshot(MediaSnapshot snapshot)
    {
        var log = AppLogService.Current;
        if (log is null)
        {
            return;
        }

        var signature = BuildLogSignature(snapshot);
        if (!string.Equals(signature, _loggedSnapshotSignature, StringComparison.Ordinal))
        {
            _loggedSnapshotSignature = signature;
            _loggedPositionSeconds = snapshot.Position;
            log.Info(
                "Media",
                $"快照变化 / snapshot changed: {snapshot.SourceName}({snapshot.SourceId}) " +
                $"\"{snapshot.Title}\" — \"{snapshot.Artist}\" " +
                $"connected={snapshot.IsConnected} playing={snapshot.IsPlaying} " +
                $"pos={snapshot.Position:0.0}/{snapshot.Duration:0.0} rate={snapshot.PlaybackRate:0.##} " +
                $"lyrics={(snapshot.Lyrics is null ? "none" : snapshot.Lyrics.Source)}");
            log.Verbose(
                "Media",
                $"快照细节 / detail: seek={snapshot.CanSeek} prev={snapshot.CanSkipPrevious} next={snapshot.CanSkipNext} " +
                $"repeat={snapshot.RepeatMode} timelineAt={snapshot.TimelineUpdatedAt:HH:mm:ss.fff}");
            return;
        }

        // 播放中按每秒最多一条记录进度：暂停或卡住时位置不动，因此这里什么都不写——那正是"日志一直刷同一行"的来源。
        // While playing at most one progress line per second; a paused or stalled track never moves the position, so nothing is written here,
        // which is exactly what used to flood the log with the same line.
        if (!snapshot.IsPlaying || Math.Abs(snapshot.Position - _loggedPositionSeconds) < PositionLogStepSeconds)
        {
            return;
        }

        _loggedPositionSeconds = snapshot.Position;
        log.Verbose("Media", $"进度 / position: {snapshot.Position:0.0}/{snapshot.Duration:0.0}");
    }

    private static bool IsPlaying(MediaSession session)
    {
        // 会话可能在本方法执行期间被第三方库关闭，读取失败一律按“未播放”处理。
        // The third-party library may close the session while this method runs, so every read failure means "not playing".
        if (!MediaSessionGuard.IsUsable(session))
        {
            return false;
        }

        try
        {
            return session.ControlSession?.GetPlaybackInfo()?.PlaybackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch
        {
            return false;
        }
    }
}
