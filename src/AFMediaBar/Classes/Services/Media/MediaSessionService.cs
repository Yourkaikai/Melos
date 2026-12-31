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
    private readonly KugouMusicMediaProvider? _kugouProvider;
    private readonly ITunesMediaProvider? _itunesProvider;
    private readonly SodaMusicMediaProvider? _sodaProvider;
    private readonly MediaSourceActivationService _sourceActivator;
    private readonly PlayerPresenceProbe<RunningPlayerDiagnosticService.Presence>? _diagnosticProbe;
    private readonly BrowserPlaybackProbe? _browserProbe;
    private readonly Dispatcher _dispatcher;
    private readonly SpwLyricsSubscription? _spwLyrics;
    internal event Action? SpwStatusChanged;
    internal SpwStatusKind SpwStatus => _spwLyrics?.Status ?? SpwStatusKind.Waiting;
    private readonly object _publishGate = new();
    private readonly ProviderSnapshotDispatcher _providerUpdates;
    private string? _selectedProviderKey;
    private readonly StandaloneMediaSelection _standaloneSelection = new();
    private IReadOnlyList<MediaSessionOption> _lastSessionOptions = Array.Empty<MediaSessionOption>();
    private readonly SessionOptionPlayback _optionPlayback = new(ReadPlaying, MediaSessionSelectionService.TryGetTimelineLastUpdated);
    private long _optionsSampledAt;
    private IReadOnlyList<MediaSourceDescriptor> _lastDiscoveredSources = Array.Empty<MediaSourceDescriptor>();
    private string[] _lastDiscoveredSourceIds = Array.Empty<string>();
    private MediaSnapshot _sessionSnapshot = MediaSnapshot.Disconnected;
    private readonly Dictionary<IMediaSourceProvider, MediaSnapshot?> _sourceSnapshots = new();
    private readonly HashSet<IMediaSourceProvider> _uniqueSystemProviders = [];
    private DateTimeOffset _retiredNetEaseLyricClockAt;
    private bool _resolvedUsedSourceProvider;
    private MediaSnapshot _lastResolvedSnapshot = MediaSnapshot.Disconnected;
    private MediaSnapshot _lastSnapshot = MediaSnapshot.Disconnected;
    private readonly DispatcherTimer _systemResyncTimer;
    private readonly DispatcherTimer _appleSnapshotTimer;
    private int _appleTitleRetryIndex;
    private DispatcherTimer? _appleArtworkTimer;
    private bool _appleArtworkRetryAvailable;
    private DateTimeOffset _lastAppleNativeEventAt;
    private static readonly TimeSpan[] SystemRetryDelays =
        [TimeSpan.FromMilliseconds(1200), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6)];
    private int _systemRetryIndex;
    private bool _waitingForManualSession;
    private readonly NativeSnapshotReads _nativeSnapshotReads = new();
    private MediaSession? _nativeCommandSession;
    private DateTimeOffset _nativeCommandSessionUntilUtc;
    private static readonly TimeSpan NativeCommandReadbackWindow = TimeSpan.FromSeconds(2.5);
    internal sealed record NetEaseReadback(MediaSnapshot Native, DateTimeOffset ObservedAt, long CommandAt, int SourceVersion);
    private NetEaseReadback? _netEaseNativeReadback;
    private readonly QQMusicPlaybackMonitor _qqPlayback;
    private readonly QQMusicProcessRecovery _qqOwner = new();
    private long _lastQQRescan;
    private long _lastQQRefreshTimestamp;
    private readonly QQMusicTrackPreview _qqTrackPreview = new();
    private readonly DispatcherTimer _qqPlaybackTimer;
    private readonly MediaPlaybackExpectation _playbackExpectation = new();
    private readonly DispatcherTimer _playbackConfirmationTimer;
    private readonly PanelAudioCommandQueue _transportCommands = new();
    private readonly PlayerOperationGate _playerCommands = new();
    private volatile int _transportSourceVersion;
    private CancellationTokenSource? _sourceCommands;
    private readonly HashSet<IMediaSourceProvider> _nativeBackgroundProviders = [];

    private CancellationToken SourceCommandToken()
    {
        if (_isDisposed) return new CancellationToken(true);
        var commands = LazyInitializer.EnsureInitialized(ref _sourceCommands);
        try { return commands.Token; }
        catch (ObjectDisposedException) { return new CancellationToken(true); }
    }

    private async Task RetireSourceCommandsAsync()
    {
        var retired = Interlocked.Exchange(ref _sourceCommands, null);
        if (retired is null) return;
        try { await retired.CancelAsync().ConfigureAwait(false); }
        catch (AggregateException ex) { Debug.WriteLine(ex); }
        finally { retired.Dispose(); }
    }

    internal int TransportSourceVersion => _transportSourceVersion;
    private readonly MediaSeekCoordinator _seekRequests = new();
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
    // Explorer and docked children can share pending input. WPF defers Input and
    // below in that case. Keep only coalesced media work at the lowest foreground priority.
    private const DispatcherPriority MediaRefreshPriority = DispatcherPriority.Loaded;
    private int _pendingRefresh;
    private int _artworkRefreshNeeded = 1;
    private string? _netEaseMetadataMismatchKey;
    private int _netEaseMetadataMismatchAttempts;
    private long _lastNetEaseMetadataRefreshTick;
    private MemoryPruneLevel _pruneLevel = MemoryPruneLevel.None;
    private DateTimeOffset _lastWakeUtc;

    internal static MediaSnapshot RebaseExpiredClock(MediaSnapshot snapshot, DateTimeOffset wake) =>
        RebaseExpiredClock(snapshot, wake, DateTimeOffset.UtcNow);

    internal static MediaSnapshot RebaseExpiredClock(MediaSnapshot snapshot, DateTimeOffset wake, DateTimeOffset now)
    {
        // Preserve genuine elapsed playback during display-off. Do not project stale playback through
        // the entire sleep interval when that would already exhaust the track before resume.
        if (!snapshot.IsPlaying || wake == default || wake > now || snapshot.TimelineUpdatedAt == default ||
            snapshot.TimelineUpdatedAt >= wake || snapshot.Duration <= 0 || snapshot.Position >= snapshot.Duration ||
            TaskbarExperiencePolicy.GetPosition(snapshot, wake) < snapshot.Duration) return snapshot;
        return snapshot with { TimelineUpdatedAt = wake };
    }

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
    internal bool SystemMediaServiceDisabled { get; private set; }
    internal event Action? SystemMediaAvailabilityChanged;
    // Name-only menus do not need to rebuild when a background player changes tracks.
    internal event Action<string>? StandaloneTitleChanged;

    // Paired inside the serialized command, including a native seek that outlives its UI wait.
    internal event Action<bool>? SeekDispatchChanged;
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

                // Another published player can be active while the selected one is paused.
                // A missed pause event must not keep an old playing claim alive indefinitely.
                return _optionsSampledAt != 0 && Stopwatch.GetElapsedTime(_optionsSampledAt) < MemoryPrunePolicy.EvaluationInterval &&
                       CurrentSessionOptions.Any(option => option.IsClaimedPlaying || option.IsPlaying);
            }
        }
    }

    /// <summary>
    /// 指示当前媒体来源是否由用户手动锁定（手动选定了某个 SMTC 会话或独立提供器）。
    /// Indicates whether the current media source is manually pinned by the user.
    /// </summary>
    public bool HasManualSelection => _selectedProviderKey is not null || _selection.IsManualSelection;
    internal TimeSpan BrowserRecheckDelay => _selection.BrowserRecheckDelay;
    internal bool IsWaitingForManualBrowser => _selection is { IsManualSelection: true, IsMissingSessionGraceActive: true };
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

        var resumed = _pruneLevel >= MemoryPruneLevel.DisplayOff && level < MemoryPruneLevel.DisplayOff;
        _pruneLevel = level;
        if (level >= MemoryPruneLevel.DisplayOff)
        {
            _spwLyrics?.Suspend();
            _systemResyncTimer.Stop();
            _playbackConfirmationTimer.Stop();
            _playbackExpectation.Clear();
        }
        if (resumed)
        {
            _systemRetryIndex = 0;
            _catalog.InvalidateNativeSessionCache();
            _lastWakeUtc = DateTimeOffset.UtcNow;
            _kugouReadAt = _spotifyReadAt = _foobarTimelineReadAt = default;
            _kugouMisses = _foobarMisses = 0;
            _spotifySeekClock = null;
            _sessionMetadata.Clear();
            _snapshotBuilder.ResetSelectedLyrics();
            Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
            _ = RequestSystemReconnectAsync();
            _ = RefreshPlaybackModeAsync();
            _ = RefreshFoobarTimelineAsync(force: true);
            ScheduleSessionsRefresh();
        }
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
        _kugouProvider = _sourceProviders.OfType<KugouMusicMediaProvider>().FirstOrDefault();
        _itunesProvider = _sourceProviders.OfType<ITunesMediaProvider>().FirstOrDefault();
        _sodaProvider = _sourceProviders.OfType<SodaMusicMediaProvider>().FirstOrDefault();
        _sourceActivator = sourceActivator;
        _dispatcher = Application.Current.Dispatcher;
        _snapshotBuilder.SpwLyrics = _spwLyrics = new SpwLyricsSubscription(_dispatcher, OnSpwChanged);
        if (_sourceProviders.OfType<YouTubeMusicWebProvider>().FirstOrDefault() is { } youtubeWeb)
        {
            _browserProbe = new(_dispatcher, () => _catalog.ConnectionVersion,
                _catalog.GetPlayingBrowserFamilies, OnBrowserPlaybackReady);
            youtubeWeb.StallRecoveryDue += OnBrowserPlaybackReady;
        }
        if (diagnosticService is not null)
            _diagnosticProbe = new(_dispatcher, diagnosticService.Scan);
        _providerUpdates = new ProviderSnapshotDispatcher(_dispatcher, OnSourceSnapshotChanged);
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
        _selection.AudioPresenceReady += OnAudioPresenceReady;
        _snapshotBuilder.EnrichmentCompleted += OnSnapshotEnrichmentCompleted;
        SpotifyTransport.Current.ConnectionChanged += OnSpotifyConnectionChanged;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        Translations.LanguageChanged += OnSourceLanguageChanged;
        HardwarePerformanceTierPolicy.TierChanged += OnPerformanceTierChanged;
        foreach (var provider in _sourceProviders)
        {
            provider.SnapshotChanged += _providerUpdates.Publish;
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
        if (_isDisposed || string.IsNullOrWhiteSpace(sourceId) || MediaSourceKindPolicy.IsAlwaysBlockedSource(sourceId))
        {
            return Task.CompletedTask;
        }

        var trimmed = sourceId.Trim();
        var current = SettingsManager.Current.SmtcSourceFilter.Normalize();
        var needsOtherSources = !MediaSourceKindPolicy.IsSupportedMusicSource(trimmed) && !current.AllowOtherMediaSources;
        var next = needsOtherSources ? current with { AllowOtherMediaSources = true } : current;
        if (next.Enabled && !MediaSourceFilterPolicy.IsAllowed(trimmed, next))
        {
            var updated = (next.AllowedSourceIds ?? []).Append(trimmed).ToArray();
            next = (next with { AllowedSourceIds = updated }).Normalize();
        }
        else if (needsOtherSources)
        {
            next = next.Normalize();
        }

        if (next != current)
        {
            SettingsManager.SetSmtcSourceFilterSettings(next);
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
    /// 系统状态未就绪时先返回空列表，完成后通知调用方重新读取。
    /// Returns an empty list while collecting system state. On completion, titlesReady can re-read current sessions.
    /// </summary>
    public IReadOnlyList<UnconnectedPlayerDiagnostic> GetUnconnectedPlayerDiagnostics(Action? titlesReady = null)
    {
        if (_isDisposed || _diagnosticProbe is null)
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

        return _diagnosticProbe.Read(titlesReady)?.Evaluate(
            activeTitledIds,
            discoveredIds,
            SettingsManager.Current.SmtcSourceFilter,
            emptyTitleIds,
            _itunesProvider?.BridgeStatus) ?? [];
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
            _snapshotBuilder.ResetSelectedLyrics();
            _nativeCommandSession = null;
            _systemResyncTimer.Stop();
            Publish(MediaSnapshot.Disconnected);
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
    public async Task<bool> SetPlaybackAsync(bool play)
    {
        var request = ++_absoluteRequest;
        _absoluteTarget = play;
        try
        {
            return await SendTransportAsync(play ? "play" : "pause",
                s => play ? s.TryPlayAsync().AsTask() : s.TryPauseAsync().AsTask(), play);
        }
        finally
        {
            if (_absoluteRequest == request) _absoluteTarget = null;
        }
    }

    private bool? _absoluteTarget;
    private int _absoluteRequest;

    internal Task<bool> ToggleDisplayedPlaybackAsync(bool displayedPlaying) =>
        SetPlaybackAsync(!(_absoluteTarget ?? displayedPlaying));

    private async Task<bool> SendTransportAsync(string name, Func<GlobalSystemMediaTransportControlsSession, Task<bool>> send,
        bool? expectedPlaying = null)
    {
        var sourceVersion = _transportSourceVersion;
        var displayed = CurrentSnapshot is null ? _sessionSnapshot : _lastResolvedSnapshot;
        var key = _selection.SelectedKey;
        var pinnedProviderKey = _selectedProviderKey;
        var standaloneProvider = GetActiveDisplayedStandaloneProvider(displayed);
        bool standaloneMode = standaloneProvider is not null;
        bool publishedBrowserState = false;
        bool sodaSkip = name is ("next" or "previous") &&
            MediaSourceKindPolicy.MatchesSourceId(displayed.SourceId, MediaSourceKindPolicy.SodaMusicIdFragments);
        if (sodaSkip)
            AppLogService.Current?.Info("Transport", $"Soda {name} requested standalone={standaloneMode} " +
                $"changing={displayed.IsPlaybackChanging} playing={displayed.IsPlaying} " +
                $"atEnd={displayed.Duration > 0 && displayed.Position >= displayed.Duration - 0.5} " +
                $"accessBusy={SodaClientControls.SharedAccess.CurrentCount == 0}");
        bool publishedSodaTrack = false;
        bool SameSkipTarget() => !sodaSkip || CanSkipDisplayedSodaTrack(displayed, CurrentSnapshot);
        var sourceId = standaloneMode ? displayed.SourceId : _selection.SelectedSourceId;
        bool netEase = standaloneProvider is NetEaseMediaProvider || NetEaseTransport.IsSource(sourceId);
        var netEaseSessionId = netEase && _selectedProviderKey is null && NetEaseTransport.IsSource(_selection.SelectedSourceId)
            ? _selection.SelectedSourceId : null;
        if (!TryGetSelectedControlSession(out var controlSession) && !standaloneMode && !netEase)
        {
            if (SpotifyTransport.IsDesktopSource(sourceId)) ScheduleSessionsRefresh(refreshArtwork: false);
            return false;
        }
        bool qq = !standaloneMode && sourceId == QQMusicPlaybackMonitor.SourceId;
        bool apple = !standaloneMode && NativeMediaTransport.IsAppleMusic(sourceId);
        bool nativeReadback = !standaloneMode && !qq && !netEase &&
            !(SpotifyTransport.IsDesktopSource(sourceId) && SpotifyTransport.Current.Connection?.DeviceId is not null);
        if (qq && CheckQQProcess()) return false;
        var ownerGeneration = _qqOwner.Generation;
        if (qq && _qqOwner.Waiting) return false;
        int intent = name is "previous" or "next" ? _playbackIntent : Interlocked.Increment(ref _playbackIntent);
        var connectionVersion = _catalog.ConnectionVersion;
        if (expectedPlaying is { } play)
        {
            if (!nativeReadback && !netEase) ArmPlaybackExpectation(displayed, play);
            else _playbackExpectation.Clear();
        }
        bool StillSelected() => !_isDisposed && sourceVersion == _transportSourceVersion &&
            (name is "previous" or "next" || intent == Volatile.Read(ref _playbackIntent)) &&
            (netEase
                ? _selection.SelectedKey == key && _selectedProviderKey == pinnedProviderKey &&
                  NetEaseTransport.IsSource(CurrentSnapshot?.SourceId)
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
                if (!SameSkipTarget())
                {
                    route = "soda-stale-skip";
                    return false;
                }
                if (netEase)
                {
                    _netEaseNativeReadback = null;
                    route = "netease-smtc";
                    bool NativeCurrent() => !_isDisposed && sourceVersion == _transportSourceVersion &&
                        _catalog.ConnectionVersion == connectionVersion &&
                        (name is "previous" or "next" || intent == Volatile.Read(ref _playbackIntent));
                    var native = await NetEaseTransport.TrySendSystemAsync(netEaseSessionId, name, expectedPlaying, send,
                        NativeCurrent, fresh => PublishNetEaseReadbackAsync(fresh, StillSelected, startedAt));
                    if (native.HasValue || !StillSelected())
                        return native == true;

                    // When NetEase SMTC is absent, duplicated (3.1.44 winrt_utils + CEF), rejected, or unconfirmed on an
                    // idempotent play/pause command, fall back to NetEaseMediaProvider's non-activating background MSAA
                    // transport even in merged SMTC mode. Accepted-but-unconfirmed next/previous returns false to avoid double-skips.
                    var netEaseFallback = standaloneProvider as NetEaseMediaProvider
                        ?? _sourceProviders.OfType<NetEaseMediaProvider>().FirstOrDefault();
                    if (netEaseFallback is null)
                        return false;

                    if (expectedPlaying is { } desired && intent == _playbackIntent) ArmPlaybackExpectation(displayed, desired);
                    standaloneProvider = netEaseFallback;
                }
                if (!standaloneMode && !netEase &&
                    !string.Equals(sourceId, displayed.SourceId, StringComparison.OrdinalIgnoreCase))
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
                    if (directProvider is SodaMusicMediaProvider or KugouMusicMediaProvider or NetEaseMediaProvider or ITunesMediaProvider)
                    {
                        // Workers use versions and the published immutable snapshot. Selection stays on the dispatcher.
                        bool CanSend() => CanSendTransport(command, sourceVersion, intent);
                        if (!StillSelected()) return false;
                        if (directProvider is NetEaseMediaProvider netEaseProvider)
                            return await netEaseProvider.TryExecuteCommandAsync(command, CanSend).ConfigureAwait(false);
                        if (directProvider is ITunesMediaProvider itunes)
                            return await itunes.TryExecuteCommandAsync(command, CanSend).ConfigureAwait(false);
                        if (directProvider is KugouMusicMediaProvider kugou)
                            return await _playerCommands.RunAsync(directProvider.PrimarySourceId,
                                deadline => kugou.TryExecuteCommandAsync(command,
                                    () => !deadline.IsCancellationRequested && CanSend()),
                                TimeSpan.FromSeconds(3), SourceCommandToken());
                        var soda = (SodaMusicMediaProvider)directProvider;
                        return await soda.TryExecuteCommandAsync(command, StillSelected, () => CanSend() && SameSkipTarget()).ConfigureAwait(false);
                    }
                    var token = SourceCommandToken();
                    if (!StillSelected() || !CanSendTransport(command, sourceVersion, intent)) return false;
                    if (directProvider is KuwoMusicMediaProvider or BodianMusicMediaProvider)
                        return await _playerCommands.RunAsync(directProvider.PrimarySourceId,
                            deadline => directProvider.TryExecuteCommandAsync(command, deadline),
                            TimeSpan.FromSeconds(3), token) && StillSelected();
                    return await directProvider.TryExecuteCommandAsync(command, token) && StillSelected();
                }
                if (qq && name is ("previous" or "next") && _qqPlayback.HasUniqueControlSession)
                {
                    var before = _qqTrackPreview.Begin(key!, _sessionSnapshot, DateTimeOffset.UtcNow, QQMusicTrackPreviewWindow.Bind(
                        QQMusicTrackPreview.Track.From(_sessionSnapshot.Title, _sessionSnapshot.Artist)));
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
                    bool SpotifyCurrent() => StillSelected() && IsDisplayedRecording(displayed) &&
                        CanSendTransport(command, sourceVersion, intent);
                    var controls = controlSession.GetPlaybackInfo()?.Controls;
                    bool nativeEnabled = controls is not null && name switch
                    {
                        "next" => controls.IsNextEnabled,
                        "previous" => controls.IsPreviousEnabled,
                        "play" => controls.IsPlayEnabled || controls.IsPlayPauseToggleEnabled,
                        "pause" => controls.IsPauseEnabled || controls.IsPlayPauseToggleEnabled,
                        "toggle" => controls.IsPlayPauseToggleEnabled || (displayed.IsPlaying
                            ? controls.IsPauseEnabled : controls.IsPlayEnabled),
                        _ => false
                    };
                    var spotifyTransport = SpotifyTransport.Current;
                    bool sampleAudio = nativeEnabled && displayed.IsPlaying &&
                        !spotifyTransport.HasLocalPlayback(displayed, name, _spotifyTrack);
                    bool audible = sampleAudio && _dispatcher.CheckAccess() && _selection.HasRecentSpotifyAudio();
                    bool desktop = nativeEnabled && spotifyTransport.CanSendDirectly(displayed, name, _spotifyTrack, audible);

                    if (!desktop && await SpotifyTransport.TrySendAsync(displayed, name, SpotifyCurrent, _spotifyTrack,
                        preferWindows: nativeEnabled, audibleHere: sampleAudio ? SpotifyAudibleHereAsync : null) is { } spotify)
                    {
                        route = "spotify-connect";
                        return spotify;
                    }

                    // Recheck the exact native session after Connect's asynchronous preflight.
                    route = "spotify-smtc";
                    if (!SpotifyCurrent() || !HasUniqueSpotifySession || !TryGetSelectedControlSession(out var current) ||
                        !ReferenceEquals(current, controlSession)) return false;
                }
                if (!StillSelected()) return false;
                if (nativeReadback)
                {
                    route = apple ? "apple-smtc" : "selected-smtc";
                    bool SameSession() => StillSelected() && TryGetSelectedControlSession(out var current) &&
                        ReferenceEquals(current, controlSession);
                    return await NativeMediaTransport.SendAsync(name, displayed.SourceId, controlSession, send, SameSession,
                        async fresh =>
                        {
                            if (!await TryPublishNativeReadbackAsync(fresh, SameSession)) return;
                            publishedBrowserState = MediaSourceKindPolicy.IsBrowser(displayed.SourceId);
                            publishedSodaTrack = sodaSkip && HasNewSodaTrack(displayed, CurrentSnapshot);
                        }, () => CanSendTransport(command, sourceVersion, intent) &&
                                 _catalog.ConnectionVersion == connectionVersion, SameSkipTarget);
                }
                return await NativeMediaTransport.SendDirectAsync(displayed.SourceId, name, controlSession,
                    send, () => CanSendTransport(command, sourceVersion, intent) &&
                        _catalog.ConnectionVersion == connectionVersion &&
                        (!qq || _qqOwner.Generation == ownerGeneration));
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
            if (SpotifyTransport.IsDesktopSource(sourceId))
            {
                AppLogService.Current?.Warn("Transport", $"Spotify {name} interrupted route={route} error={ex.GetType().Name}");
                ScheduleSessionsRefresh(refreshArtwork: false);
            }
            RecoverDisconnectedManager(ex);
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
        else if (accepted && !standaloneMode && !publishedSodaTrack && ShouldRefreshAfterNativeReadback(name, publishedBrowserState))
            ScheduleRefresh();

        if (accepted && !standaloneMode && name is ("next" or "previous") && SpotifyTransport.IsDesktopSource(sourceId))
        {
            int skip = Interlocked.Increment(ref _spotifySkip);
            _ = ReadAfterSpotifySkipAsync(skip, displayed, StillSelected);
        }
        return accepted;
    }

    internal static bool CanSkipDisplayedSodaTrack(MediaSnapshot before, MediaSnapshot? current) =>
        current is { IsConnected: true, IsPlaybackChanging: false } && PlaybackIdentity.Matches(before, current);

    internal static bool HasNewSodaTrack(MediaSnapshot before, MediaSnapshot? current) =>
        current is { IsConnected: true, IsPlaybackChanging: false } && current.SourceId == before.SourceId &&
        !string.IsNullOrWhiteSpace(current.Title) && current.Title != before.Title;

    private int _spotifySkip;

    // Some Spotify builds acknowledge a skip without sending a metadata event.
    // Refresh just the selected session while the old recording is still displayed.
    private async Task ReadAfterSpotifySkipAsync(int skip, MediaSnapshot before, Func<bool> current)
    {
        try
        {
            foreach (var delay in new[] { 160, 440, 1000 })
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (_dispatcher.HasShutdownStarted || skip != Volatile.Read(ref _spotifySkip)) return;
                if (!await _dispatcher.InvokeAsync(() =>
                {
                    if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff || skip != _spotifySkip ||
                        !current() || !HasUniqueSpotifySession || !IsDisplayedRecording(before)) return false;
                    RefreshSnapshot(refreshMetadata: true);
                    return true;
                }, MediaRefreshPriority)) return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            ServiceFailureLog.Report("Spotify", ex);
        }
    }

    internal bool CanSendTransport(MediaTransportCommand command, int sourceVersion, int intent) =>
        !_isDisposed && sourceVersion == _transportSourceVersion &&
        (command is MediaTransportCommand.Previous or MediaTransportCommand.Next || intent == Volatile.Read(ref _playbackIntent));

    // BUG-447: a selected browser's long-lived handle can still have the pre-command status.
    // A published play/pause result is authoritative. Skips still need fresh track metadata.
    internal static bool ShouldRefreshAfterNativeReadback(string command, bool published) =>
        !published || command is not ("play" or "pause" or "toggle");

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
    internal MediaSeekCoordinator.Request BeginSeekRequest() => _seekRequests.Begin();

    internal Task<SeekDispatchResult> SeekWithReadbackAsync(double positionSeconds, Func<bool>? isCurrentRequest = null,
        MediaSeekCoordinator.Request? request = null, CancellationToken cancellation = default,
        bool allowNetEaseWindow = false, bool dismissNetEasePromotion = false)
    {
        if ((allowNetEaseWindow && dismissNetEasePromotion) ||
            !double.IsFinite(positionSeconds) || CurrentSnapshot is not { IsConnected: true, CanSeek: true } displayed ||
            cancellation.IsCancellationRequested || isCurrentRequest?.Invoke() == false || _isDisposed)
            return Task.FromResult(SeekDispatchResult.Failed);

        return _seekRequests.RunAsync(request ?? BeginSeekRequest(), isCurrentRequest,
            async current =>
            {
                SeekDispatchChanged?.Invoke(true);
                try
                {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation, SourceCommandToken());
                limit.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    return await MediaSessionGuard.ObserveUntilAsync(DispatchSeekAsync(displayed, positionSeconds,
                        () => current() && !limit.IsCancellationRequested, allowNetEaseWindow, dismissNetEasePromotion, limit.Token), limit.Token);
                }
                catch (OperationCanceledException) when (limit.IsCancellationRequested) { return SeekDispatchResult.Failed; }
                }
                finally
                {
                    SeekDispatchChanged?.Invoke(false);
                }
            }, cancellation);
    }

    private async Task<bool> SpotifyAudibleHereAsync() =>
        !_dispatcher.HasShutdownStarted &&
        await _dispatcher.InvokeAsync(_selection.AwaitSpotifyAudioAsync, MediaRefreshPriority).Task.Unwrap();

    private async Task<SeekDispatchResult> DispatchSeekAsync(MediaSnapshot displayed, double positionSeconds,
        Func<bool> isCurrentRequest, bool allowNetEaseWindow, bool dismissNetEasePromotion, CancellationToken cancellationToken)
    {
        if (((allowNetEaseWindow || dismissNetEasePromotion) && !NetEaseTransport.IsSource(displayed.SourceId)) ||
            !isCurrentRequest() || CurrentSnapshot is not { CanSeek: true } selected ||
            !PanelSeekConfirmation.SameTrack(displayed, selected))
            return SeekDispatchResult.Failed;
        var key = _selection.SelectedKey;
        var connectionVersion = _catalog.ConnectionVersion;
        var standaloneProvider = GetActiveDisplayedStandaloneProvider(displayed);
        var pinnedKey = _selectedProviderKey;
        bool StillSelected() => isCurrentRequest() && IsDisplayedRecording(displayed) &&
            (standaloneProvider is NetEaseMediaProvider netEase
                ? RetainsNetEaseSeekOwner(netEase, key, pinnedKey)
                : (standaloneProvider is not null || connectionVersion == _catalog.ConnectionVersion) &&
                  key == _selection.SelectedKey);
        async Task<SeekDispatchResult> SeekProviderAsync(IControllableMediaSourceProvider provider)
        {
            if (!StillSelected()) return SeekDispatchResult.Failed;
            if (provider is not KuwoMusicMediaProvider kuwo)
                return await provider.TrySeekAsync(displayed, positionSeconds, StillSelected, cancellationToken)
                    ? SeekDispatchResult.PendingAsync : SeekDispatchResult.Failed;

            MediaSnapshot? confirmed = null;
            if (!await kuwo.SeekWithReadbackAsync(displayed, positionSeconds, StillSelected, cancellationToken,
                    sample => confirmed = sample) || confirmed is null || !StillSelected()) return SeekDispatchResult.Failed;
            lock (_publishGate)
            {
                if (_sourceSnapshots.TryGetValue(kuwo, out var newer) && newer is not null &&
                    newer.TimelineUpdatedAt > confirmed.TimelineUpdatedAt)
                {
                    if (!PanelSeekConfirmation.SameTrack(newer, confirmed)) return SeekDispatchResult.Failed;
                    confirmed = newer;
                }
                _sourceSnapshots[kuwo] = confirmed;
            }
            PublishResolved(_lastResolvedSnapshot with { Position = confirmed.Position, TimelineUpdatedAt = confirmed.TimelineUpdatedAt });
            return CurrentSnapshot?.TimelineUpdatedAt == confirmed.TimelineUpdatedAt
                ? SeekDispatchResult.Verified : SeekDispatchResult.PendingAsync;
        }

        if (GetQQSeekOwner(displayed) is { } owner && TryGetSelectedControlSession(out var qqSession))
        {
            bool SameQQTrack() => StillSelected() && GetQQSeekOwner(displayed) == owner;
            // Lock-free fast predicate for the background polling loop: avoids 30+ synchronous UI-thread Dispatcher.Invoke hops per seek.
            bool StillSelectedFast() => !_isDisposed && !_dispatcher.HasShutdownStarted &&
                isCurrentRequest() &&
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
            // A native miss may use SMTC only for the very same QQ recording and process.
            if (!SameQQTrack()) return SeekDispatchResult.Failed;
        }
        if (SpotifyTransport.IsDesktopSource(displayed.SourceId) && SpotifyTransport.Current.Connection?.DeviceId is not null)
            return await SeekSpotifyAsync(displayed, positionSeconds, StillSelected);
        if (KugouClientControls.IsSource(displayed.SourceId) &&
            (standaloneProvider is KugouMusicMediaProvider || !_sessionSnapshot.CanSeek))
        {
            if (!TryAcquireKugouToken(out var kugouContext, out var kugouToken))
                return SeekDispatchResult.Failed;
            bool StillSelectedFast() => !_isDisposed && !_dispatcher.HasShutdownStarted &&
                !kugouToken.IsCancellationRequested &&
                isCurrentRequest() &&
                (standaloneProvider is not null || connectionVersion == _catalog.ConnectionVersion) &&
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
                _kugouNullReads = _kugouMisses = 0;
                _kugouState = confirmed;
                _kugouReadAt = confirmed.UpdatedAt;
                _nativeMode = confirmed.RepeatMode;
                kugouPublish = PreparePublishDisplayLocked(_lastResolvedSnapshot);
            }
            FinalizePublishDisplay(kugouPublish);
            return SeekDispatchResult.Verified;
        }
        if (standaloneProvider is ITunesMediaProvider itunes)
        {
            int version = _transportSourceVersion;
            bool CanSend() => !_isDisposed && version == _transportSourceVersion && isCurrentRequest();
            // A successful automation property write still needs a fresh player clock to confirm the seek.
            return StillSelected() && await itunes.TrySeekAsync(displayed, positionSeconds, CanSend) && StillSelected()
                ? SeekDispatchResult.PendingAsync : SeekDispatchResult.Failed;
        }
        if (standaloneProvider is NetEaseMediaProvider standaloneNetEase)
        {
            return await TrySeekNetEaseAsync(standaloneNetEase, displayed, positionSeconds, StillSelected, allowNetEaseWindow, dismissNetEasePromotion, cancellationToken, isCurrentRequest);
        }
        if (standaloneProvider is not null)
        {
            return await SeekProviderAsync(standaloneProvider);
        }
        if (!StillSelected()) return SeekDispatchResult.Failed;
        if (NetEaseTransport.IsSource(displayed.SourceId))
        {
            var netEasePlayer = _sourceProviders.OfType<NetEaseMediaProvider>().FirstOrDefault();
            // 网易云会「接受」SMTC 跳转指令却从不真的跳（3.1.44 实测：TryChangePlaybackPosition 返回成功，
            // 时间轴仍是 0:00 / 0:00，播放位置原样不动），所以跳转必须用播放器的实际时钟确认。
            // NetEase 3.1.44 accepts SMTC seeks without moving. Only a verified player clock can confirm one.
            return netEasePlayer is not null && StillSelected()
                ? await TrySeekNetEaseAsync(netEasePlayer, displayed, positionSeconds, StillSelected, allowNetEaseWindow, dismissNetEasePromotion, cancellationToken, isCurrentRequest)
                : SeekDispatchResult.Failed;
        }
        if (!StillSelected()) return SeekDispatchResult.Failed;
        if (!_sessionSnapshot.CanSeek && FindMatchingControlProvider(displayed, sample => sample.CanSeek) is { } provider)
        {
            return await SeekProviderAsync(provider);
        }
        var systemAccepted = await SeekSystemAsync(positionSeconds);
        if (!systemAccepted)
        {
            if (StillSelected() && FindMatchingControlProvider(displayed, sample => sample.CanSeek) is { } fallbackProvider)
            {
                return await SeekProviderAsync(fallbackProvider);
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
                try
                {
                    await _dispatcher.InvokeAsync(async () =>
                    {
                        if (!_isDisposed && _qqPlayback.IsSelected && StillSelected() && await _qqPlayback.RefreshAsync() &&
                            !_isDisposed && StillSelected())
                            PublishResolved(ResolveSnapshot(_sessionSnapshot));
                    }).Task.Unwrap().ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { LogRefreshError("qq-seek", ex); }
            });
        }
        return SeekDispatchResult.PendingAsync;
    }

    // BUG-610: a different player's SMTC key may arrive during standalone playback.
    // Keep the command only while the same provider owns the displayed recording.
    internal bool RetainsNetEaseSeekOwner(NetEaseMediaProvider owner, string? systemKey, string? pinnedKey) =>
        pinnedKey == _selectedProviderKey && (!_selection.IsManualSelection || systemKey == _selection.SelectedKey) &&
        ReferenceEquals(GetActiveDisplayedStandaloneProvider(CurrentSnapshot), owner);

    private async Task<SeekDispatchResult> TrySeekNetEaseAsync(
        NetEaseMediaProvider player,
        MediaSnapshot displayed,
        double positionSeconds,
        Func<bool> stillSelected,
        bool allowNetEaseWindow, bool dismissNetEasePromotion, CancellationToken cancellationToken, Func<bool> isCurrentRequest)
    {
        int version = _transportSourceVersion;
        bool Current() => !_isDisposed && !cancellationToken.IsCancellationRequested &&
            version == _transportSourceVersion && isCurrentRequest();
        MediaSnapshot? confirmedSnapshot = null;
        var result = await player.TrySeekAsync(
            displayed,
            positionSeconds,
            Current,
            confirmed => confirmedSnapshot = confirmed,
            allowNetEaseWindow, dismissNetEasePromotion, cancellationToken);
        AppLogService.Current?.Info("Transport",
            $"NetEase seek target={positionSeconds:F2} native={result} " +
            $"readback={(confirmedSnapshot is { } readback ? readback.Position.ToString("F2") : "none")}");
        if (result != SeekDispatchResult.Verified)
            return stillSelected() ? result : SeekDispatchResult.Failed;
        if (confirmedSnapshot is null || !stillSelected())
            return SeekDispatchResult.Failed;

        lock (_publishGate)
        {
            // A new poll or an artwork notification may already have replaced this readback.
            if (player.CurrentReadback(confirmedSnapshot) is not { } latest) return SeekDispatchResult.Failed;
            _sourceSnapshots[player] = latest;
        }

        PublishResolved(ResolveSnapshot(_sessionSnapshot));
        return SeekDispatchResult.Verified;
    }

    private QQMusicProcessRecovery.Owner? GetQQSeekOwner(MediaSnapshot displayed) =>
        displayed.SourceId == QQMusicPlaybackMonitor.SourceId && displayed.Duration > 0 &&
        !_qqOwner.Waiting && _qqPlayback.HasUniqueControlSession && _snapshotBuilder.QQTimeline.CanSeek(displayed.Duration) &&
        _qqOwner.Current is { } owner && QQMusicProgress.Supports(owner) ? owner : null;

    private async Task<SeekDispatchResult> SeekSpotifyAsync(MediaSnapshot displayed, double positionSeconds,
        Func<bool> stillSelected)
    {
        if (!HasUniqueSpotifySession || !stillSelected() || !double.IsFinite(positionSeconds))
            return SeekDispatchResult.Failed;
        var spotify = SpotifyTransport.Current;
        bool native = _sessionSnapshot.CanSeek;
        bool audible = native && displayed.IsPlaying && _dispatcher.CheckAccess() && _selection.HasRecentSpotifyAudio();
        bool desktop = native && spotify.CanSendDirectly(displayed, "seek", _spotifyTrack, audible);
        SpotifyTrackState? readback = null;
        bool? result = desktop ? null : await spotify.SeekAsync(displayed, positionSeconds,
            () => stillSelected() && HasUniqueSpotifySession, _spotifyTrack,
            sample => readback = sample, audibleHere: SpotifyAudibleHereAsync, preferWindows: native);
        if (result is null)
        {
            bool Current() => HasUniqueSpotifySession && _sessionSnapshot.CanSeek && stillSelected();
            if (!native || !Current()) return SeekDispatchResult.Failed;
            _spotifySeekClock = null;
            bool accepted = await SeekSystemAsync(positionSeconds, Current);
            AppLogService.Current?.Info("Transport", $"Spotify seek route=spotify-smtc accepted={accepted}");
            return accepted && Current() ? SeekDispatchResult.PendingAsync : SeekDispatchResult.Failed;
        }
        if (result != true || readback is null || !stillSelected() || !HasUniqueSpotifySession)
            return SeekDispatchResult.Failed;
        _spotifySeekClock = readback;
        PublishSpotifyTrack(displayed, readback);
        _ = RefreshSpotifySeekAfterGraceAsync(readback);
        return CurrentSnapshot?.TimelineUpdatedAt == readback.ObservedAt
            ? SeekDispatchResult.Verified
            : SeekDispatchResult.PendingAsync;
    }

    private async Task<bool> SeekSystemAsync(double positionSeconds, Func<bool>? stillSelected = null)
    {
        var accepted = false;
        await ExecuteOnSelectedAsync(async controlSession =>
        {
            var controls = controlSession.GetPlaybackInfo()?.Controls;
            var timeline = controlSession.GetTimelineProperties();
            if (timeline is null || controls?.IsPlaybackPositionEnabled != true)
                return;
            var duration = MediaSessionGuard.Duration(timeline.StartTime, timeline.EndTime);
            if (duration <= 0 || (_qqPlayback.IsSelected && !_snapshotBuilder.QQTimeline.CanSeek(duration)))
            {
                return;
            }

            if (!double.IsFinite(positionSeconds)) return;
            var target = positionSeconds >= duration ? timeline.EndTime :
                timeline.StartTime + TimeSpan.FromSeconds(Math.Max(0, positionSeconds));
            if (stillSelected?.Invoke() == false) return;
            accepted = await MediaSessionGuard.WaitForCommandAsync(controlSession.TryChangePlaybackPositionAsync(target.Ticks).AsTask());
            if (accepted)
                ScheduleRefresh();
        });
        return accepted;
    }

    private async Task<bool> CycleSystemRepeatModeAsync(MediaSnapshot? spotify = null, Func<bool>? stillSelected = null)
    {
        bool dispatched = false;
        await ExecuteOnSelectedAsync(async controlSession =>
        {
            var playback = controlSession.GetPlaybackInfo();
            if (playback is null) return;
            var current = SystemPlaybackModePolicy.From(playback.AutoRepeatMode, playback.IsShuffleActive);
            bool repeat = playback.Controls?.IsRepeatEnabled == true && playback.AutoRepeatMode.HasValue;
            bool shuffle = playback.Controls?.IsShuffleEnabled == true && playback.IsShuffleActive.HasValue;
            var next = spotify is null ? SystemPlaybackModePolicy.Next(current, repeat, shuffle)
                : SpotifyTransport.Current.DesktopModeTarget(spotify, _spotifyTrack, current, repeat, shuffle,
                    _dispatcher.CheckAccess() && _selection.HasRecentSpotifyAudio()) ?? current;
            if (next == current || stillSelected?.Invoke() == false) return;
            dispatched = true;
            if (spotify is not null) Interlocked.Increment(ref _spotifyRevision);
            var command = SystemPlaybackModePolicy.IsShuffle(next) != SystemPlaybackModePolicy.IsShuffle(current)
                ? controlSession.TryChangeShuffleActiveAsync(SystemPlaybackModePolicy.IsShuffle(next))
                : controlSession.TryChangeAutoRepeatModeAsync(SystemPlaybackModePolicy.Repeat(next));
            var accepted = await MediaSessionGuard.WaitForCommandAsync(command.AsTask());
            if (spotify is not null)
            {
                AppLogService.Current?.Info("Transport", $"Spotify mode route=spotify-smtc accepted={accepted}");
                for (int i = 0; accepted && i < 12 && stillSelected?.Invoke() == true; i++)
                {
                    var info = controlSession.GetPlaybackInfo();
                    if (SystemPlaybackModePolicy.From(info?.AutoRepeatMode, info?.IsShuffleActive) == next) break;
                    await Task.Delay(40);
                }
            }
            if (accepted && stillSelected?.Invoke() != false) ScheduleRefresh();
        });
        // Once submitted, even a failed or unconfirmed change must not be replayed.
        return dispatched;
    }

    /// <summary>
    /// 尝试激活当前媒体来源对应的前台窗口，不存在可用进程时保持无操作。
    /// Attempts to activate the foreground window for the selected media source and becomes a no-op when no process is available.
    /// </summary>
    public void ActivateSelectedSource()
    {
        var id = SelectedSourceId;
        var page = _sourceProviders.OfType<YouTubeMusicWebProvider>().FirstOrDefault()?.SelectedPage;
        _sourceActivator.Activate(id, page is not null && page.Track.SourceId == id ? page.Window : 0);
    }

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
            _spwLyrics?.Dispose();
            _ = RetireSourceCommandsAsync();
            _seekRequests.Invalidate();
            _diagnosticProbe?.Dispose();
            _browserProbe?.Dispose();
            _providerUpdates.Dispose();
            if (ReferenceEquals(Current, this))
                Current = null;
            retiredKugou = _kugouContext;
            _kugouContext = null;
            retiredFoobar = _foobarTimelineContext;
            _foobarTimelineContext = null;
        }

        CancelAndDisposeContext(retiredKugou);
        CancelAndDisposeContext(retiredFoobar);
        _nativeSnapshotReads.Invalidate();
        ObserveAlternateTrack(null);
        _sessionMetadata.Clear();
        _appleSnapshotTimer.Stop();
        _appleSnapshotTimer.Tick -= OnAppleSnapshotTick;
        if (_appleArtworkTimer is { } artworkTimer)
        {
            artworkTimer.Stop();
            artworkTimer.Tick -= OnAppleArtworkTick;
            _appleArtworkTimer = null;
        }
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
        _selection.AudioPresenceReady -= OnAudioPresenceReady;
        _snapshotBuilder.EnrichmentCompleted -= OnSnapshotEnrichmentCompleted;
        _snapshotBuilder.DisposeStandaloneLyrics();
        _snapshotBuilder.Build(null, false, null);
        SpotifyTransport.Current.ConnectionChanged -= OnSpotifyConnectionChanged;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        Translations.LanguageChanged -= OnSourceLanguageChanged;
        HardwarePerformanceTierPolicy.TierChanged -= OnPerformanceTierChanged;
        foreach (var provider in _sourceProviders)
        {
            if (provider is YouTubeMusicWebProvider youtubeWeb)
                youtubeWeb.StallRecoveryDue -= OnBrowserPlaybackReady;
            provider.SnapshotChanged -= _providerUpdates.Publish;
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

        // A title-less system bridge may own the source key while the desktop client supplies the whole song.
        if (displayed.ITunesRecordingId is not null && _itunesProvider is not null &&
            _sourceSnapshots.GetValueOrDefault(_itunesProvider)?.ITunesRecordingId == displayed.ITunesRecordingId)
            return _itunesProvider;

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
            string.Equals(_sessionSnapshot.SourceId, displayed.SourceId, StringComparison.OrdinalIgnoreCase) &&
            !_sourceProviders.OfType<IControllableMediaSourceProvider>().Any(p =>
                _uniqueSystemProviders?.Contains(p) == false && ReferenceEquals(_sourceSnapshots.GetValueOrDefault(p), displayed)))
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
        if (_selection.IsBrowserReconnectPending ||
            (_qqOwner.Waiting && _selection.SelectedSourceId == QQMusicPlaybackMonitor.SourceId))
        {
            controlSession = null!;
            return false;
        }
        if (_catalog.TryGetSnapshot(out var sessions))
        {
            var selected = FilterSessions(sessions).FirstOrDefault(session =>
                string.Equals(session.Id, _selection.SelectedKey, StringComparison.Ordinal));

            // Capture once. A concurrent retirement can clear the row's control reference.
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

    /// <summary>
    /// 按播放态、后台剪枝与硬件性能档位倍率解析 Apple Music 失活兜底看门狗周期（健康 SMTC 事件流期间不触发跨进程元数据重读）。
    /// Resolves the Apple Music stalled-feed watchdog interval scaled by performance tier; healthy SMTC events suppress redundant cross-process metadata reads.
    /// </summary>
    internal static TimeSpan ResolveAppleSnapshotPollInterval(bool isPlaying, MemoryPruneLevel pruneLevel, double tierMultiplier)
    {
        double scale = double.IsFinite(tierMultiplier) ? Math.Clamp(tierMultiplier, 1.0, 4.0) : 1.0;
        double baseMs = isPlaying && pruneLevel < MemoryPruneLevel.Idle ? 12000.0 : 20000.0;
        return TimeSpan.FromMilliseconds(Math.Round(baseMs * scale));
    }

    /// <summary>
    /// 判断 Apple Music 原生 SMTC 事件流是否已经超过看门狗窗口未活动，仅在真正失活时才触发兜底跨进程元数据读取。
    /// Determines whether Apple Music native SMTC activity has gone quiet past the watchdog window so fallback metadata IPC only runs on true stalls.
    /// </summary>
    internal static bool ShouldRunAppleWatchdogRefresh(
        DateTimeOffset now,
        DateTimeOffset lastNativeActivityAt,
        TimeSpan watchdogInterval) =>
        lastNativeActivityAt == default || now < lastNativeActivityAt || now - lastNativeActivityAt >= watchdogInterval;

    /// <summary>
    /// 按命令窗口、空闲/暂停态与硬件性能档位倍率解析 QQ 音乐轮询间隔（遵循 RULE-05：空闲降频但永不停止）。
    /// Resolves the QQ Music poll interval respecting the command window and hardware tier multiplier while never stopping under Idle (RULE-05).
    /// </summary>
    internal static TimeSpan ResolveQQPollInterval(bool inCommandWindow, bool idleOrPaused, double tierMultiplier)
    {
        if (inCommandWindow)
            return CommandQQPoll;

        double scale = double.IsFinite(tierMultiplier) ? Math.Clamp(tierMultiplier, 1.0, 4.0) : 1.0;
        double baseMs = idleOrPaused ? PausedQQPoll.TotalMilliseconds : NormalQQPoll.TotalMilliseconds;
        return TimeSpan.FromMilliseconds(Math.Round(baseMs * scale));
    }

    private void OnPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted)
            return;

        if (!_dispatcher.CheckAccess())
        {
            _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_isDisposed)
                    return;
                UpdateQQPlaybackTimer();
                UpdateAppleSnapshotTimer(CurrentSnapshot ?? _lastResolvedSnapshot);
            }));
            return;
        }

        UpdateQQPlaybackTimer();
        UpdateAppleSnapshotTimer(CurrentSnapshot ?? _lastResolvedSnapshot);
    }

    // BUG-938. An empty title is cacheable, so ordinary timeline events cannot repair
    // it. Use the existing Apple watchdog for one finite burst per gap, never in
    // addition to the system's initial metadata retries.
    private static bool MissingAppleTitle(MediaSnapshot snapshot) =>
        snapshot.IsConnected && snapshot.IsPlaying && IsAppleMusic(snapshot.SourceId) &&
        string.IsNullOrWhiteSpace(snapshot.Title);

    private void UpdateAppleSnapshotTimer(MediaSnapshot snapshot)
    {
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff || !IsAppleMusic(snapshot.SourceId))
        {
            _appleTitleRetryIndex = 0;
            _appleSnapshotTimer.Stop();
            // Only the one-shot thumbnail check is shared. Keep the periodic watchdog Apple-only.
            if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff ||
                (_appleArtworkTimer is { IsEnabled: true } && !NetEaseTransport.IsSource(snapshot.SourceId) &&
                 !MediaSourceKindPolicy.IsBrowser(snapshot.SourceId)))
                _appleArtworkTimer?.Stop();
            return;
        }
        var missing = MissingAppleTitle(snapshot);
        if (!missing) _appleTitleRetryIndex = 0;
        else if (_systemResyncTimer.IsEnabled) _appleTitleRetryIndex = SystemRetryDelays.Length;
        var interval = missing && _appleTitleRetryIndex < SystemRetryDelays.Length
            ? SystemRetryDelays[_appleTitleRetryIndex]
            : ResolveAppleSnapshotPollInterval(
                snapshot.IsPlaying,
                _pruneLevel,
                HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier);
        if (_appleSnapshotTimer.Interval != interval) _appleSnapshotTimer.Interval = interval;
        // Timeline-only publishes can arrive every second. They must not restart
        // the watchdog. Only metadata activity suppresses its next read.
        if (!_appleSnapshotTimer.IsEnabled) _appleSnapshotTimer.Start();
    }

    internal static bool NeedsAppleArtworkCheck(MediaSnapshot previous, MediaSnapshot current) =>
        IsAppleMusic(previous.SourceId) && IsAppleMusic(current.SourceId) && current.IsConnected &&
        !string.IsNullOrWhiteSpace(current.Title) &&
        (previous.Title != current.Title || previous.Artist != current.Artist || previous.LyricsAlbum != current.LyricsAlbum);

    internal static bool MatchesAppleArtworkReadback(MediaSnapshot current, string? title, string? artist, string? album = null) =>
        IsAppleMusic(current.SourceId) && current.IsConnected && !string.IsNullOrWhiteSpace(title) &&
        current.Title == title && current.Artist == (artist ?? string.Empty) &&
        (string.IsNullOrWhiteSpace(current.LyricsAlbum) || current.LyricsAlbum == album);

    internal static bool NeedsNetEaseArtworkCheck(MediaSnapshot previous, MediaSnapshot current) =>
        NetEaseTransport.IsSource(current.SourceId) && previous.SourceId == current.SourceId &&
        current.IsConnected && !string.IsNullOrWhiteSpace(current.Title) &&
        !NetEaseMediaProvider.NeedsTrackRecovery(current.SourceId, current.Title, current.Artist, current.LyricsAlbum, current.Duration) &&
        (previous.Title != current.Title || previous.Artist != current.Artist || previous.LyricsAlbum != current.LyricsAlbum);

    internal static bool MatchesNetEaseArtworkReadback(MediaSnapshot current, string? title, string? artist, string? album) =>
        NetEaseTransport.IsSource(current.SourceId) && current.IsConnected && !string.IsNullOrWhiteSpace(title) &&
        current.Title == title && current.Artist == (artist ?? string.Empty) &&
        (string.IsNullOrWhiteSpace(current.LyricsAlbum) || current.LyricsAlbum == album);

    // BUG-928: browsers can replace a site icon without another MediaPropertiesChanged event.
    // Only a new track or a selected session replacement schedules a read. Never poll from timeline ticks.
    internal static bool NeedsBrowserArtworkCheck(MediaSnapshot previous, MediaSnapshot current, bool sessionChanged) =>
        current.IsConnected && !string.IsNullOrWhiteSpace(current.Title) &&
        (sessionChanged || !previous.IsConnected || previous.SourceId != current.SourceId ||
         previous.Title != current.Title || previous.Artist != current.Artist || previous.LyricsAlbum != current.LyricsAlbum) &&
        MediaSourceKindPolicy.IsBrowser(current.SourceId);

    internal static bool MatchesBrowserArtworkReadback(MediaSnapshot current, string? title, string? artist, string? album) =>
        current.IsConnected && MediaSourceKindPolicy.IsBrowser(current.SourceId) && !string.IsNullOrWhiteSpace(title) &&
        current.Title == title && current.Artist == (artist ?? string.Empty) &&
        (current.LyricsAlbum ?? string.Empty) == (album ?? string.Empty);

    internal static bool NeedsSpotifyArtworkCheck(MediaSnapshot previous, MediaSnapshot current) =>
        current.IsConnected && previous.IsConnected && current.SourceId == previous.SourceId &&
        SpotifyTransport.IsDesktopSource(current.SourceId) && !string.IsNullOrWhiteSpace(current.Title) &&
        (previous.Title != current.Title || previous.Artist != current.Artist ||
         previous.LyricsAlbum != current.LyricsAlbum ||
         previous.Duration > 0 && current.Duration > 0 && Math.Abs(previous.Duration - current.Duration) > 2);

    internal static bool MatchesSpotifyArtworkReadback(MediaSnapshot current, string? title, string? artist, string? album) =>
        current.IsConnected && SpotifyTransport.IsDesktopSource(current.SourceId) && !string.IsNullOrWhiteSpace(title) &&
        current.Title == title && current.Artist == (artist ?? string.Empty) &&
        (current.LyricsAlbum ?? string.Empty) == (album ?? string.Empty);

    // BUG-566 / BUG-655 / BUG-928: share one delayed verification across the selected sources.
    private void ScheduleArtworkCheck(bool browser)
    {
        if (_appleArtworkTimer is null)
        {
            _appleArtworkTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
            _appleArtworkTimer.Tick += OnAppleArtworkTick;
        }
        _appleArtworkTimer.Stop();
        _appleArtworkTimer.Interval = TimeSpan.FromMilliseconds(browser ? 1600 : 1200);
        _appleArtworkRetryAvailable = true;
        _appleArtworkTimer.Start();
    }

    private void OnAppleArtworkTick(object? sender, EventArgs args)
    {
        _appleArtworkTimer?.Stop();
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff || !_catalog.IsStarted ||
            _snapshotSession is not { } selected || !_sessionSnapshot.IsConnected ||
            _selection.SelectedKey != selected.Id || !MediaSessionGuard.IsUsable(selected)) return;
        var source = IsAppleMusic(selected.Id) ? "apple" : NetEaseTransport.IsSource(selected.Id) ? "netease"
            : SpotifyTransport.IsDesktopSource(_sessionSnapshot.SourceId) && HasUniqueSpotifySession ? "spotify"
            : MediaSourceKindPolicy.IsBrowser(_sessionSnapshot.SourceId) ? "browser" : null;
        if (source is null) return;

        // Coalesce with outstanding reads. A track event or a newer command still wins.
        AppLogService.Current?.Info("Artwork", $"{source}.verify.requested");
        _ = RefreshNativeSnapshotAsync(selected, refreshMetadata: true, appleTimerPoll: true, verifyArtwork: true);
    }

    private void OnAppleSnapshotTick(object? sender, EventArgs args)
    {
        if (!IsAppleMusic(_selection.SelectedSourceId))
        {
            _appleSnapshotTimer.Stop();
            return;
        }

        if (_appleTitleRetryIndex < SystemRetryDelays.Length && MissingAppleTitle(_lastResolvedSnapshot))
        {
            _appleTitleRetryIndex++;
            UpdateAppleSnapshotTimer(_lastResolvedSnapshot);
            if (_systemResyncTimer.IsEnabled) return;
        }
        else if (!ShouldRunAppleWatchdogRefresh(DateTimeOffset.UtcNow, _lastAppleNativeEventAt, _appleSnapshotTimer.Interval))
            return;

        RefreshSnapshot(refreshMetadata: true, appleTimerPoll: true);
    }

    private void ArmPlaybackExpectation(MediaSnapshot displayed, bool play)
    {
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
        _playbackExpectation.Arm(displayed, play, DateTimeOffset.UtcNow);
        _playbackConfirmationTimer.Stop();
        _playbackConfirmationTimer.Start();
    }

    private void OnPlaybackConfirmationTimeout(object? sender, EventArgs args)
    {
        _playbackConfirmationTimer.Stop();
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff || !_playbackExpectation.IsActive) return;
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

    private void NotifyYouTubeWebBrowserActivity(MediaSession? session, bool allowRediscover = true, bool metadataChanged = false)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted || session is null)
            return;

        var family = MediaSourceKindPolicy.GetBrowserFamily(MediaSessionGuard.GetSourceId(session));
        if (family is null || !YouTubeMusicFavorite.WebBrowsers.Contains(family, StringComparer.OrdinalIgnoreCase))
            return;

        _browserProbe?.Invalidate();
        void NotifyOnDispatcher()
        {
            if (_isDisposed) return;
            var web = _sourceProviders.OfType<YouTubeMusicWebProvider>().FirstOrDefault();
            if (web is null) return;
            web.NotifyBrowserActivity(family, allowCooldownClear: allowRediscover, metadataChanged: metadataChanged);
            // QueueMediaChange skips generic browsers when AllowOtherMediaSources is off; if YouTubeMusicWebProvider
            // recently dropped from this browser on a track transition, a live metadata/play event re-triggers discovery
            // while ordinary unrelated browser sessions stay behind their full 5s/15s/tier cooldown.
            if (allowRediscover && web.IsRecentDisconnectedBrowser(family) && !web.IsTrackingBrowser(family) &&
                web.CanDiscover && !HasManualSelection && !_selection.IsMissingSessionGraceActive &&
                (_selection.SelectedKey is null || !_sessionSnapshot.IsPlaying))
            {
                var eligible = _catalog.TryGetSnapshot(out var sessions) ? FilterSessions(sessions) : [];
                DiscoverPlayingBrowsers(eligible);
            }
        }

        if (_dispatcher.CheckAccess())
        {
            NotifyOnDispatcher();
            return;
        }

        _ = _dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(NotifyOnDispatcher));
    }

    private void OnAnyPlaybackStateChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo)
    {
        bool isPlaying = playbackInfo?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        if (string.Equals(MediaSessionGuard.GetSourceId(session), QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase))
            _qqPlayback.ResumeAfterActivity();
        NotifyYouTubeWebBrowserActivity(session, allowRediscover: isPlaying);
        if (isPlaying && (!ReferenceEquals(session, _snapshotSession) || !_sessionSnapshot.IsPlaying))
            NotifyNetEaseTrackAvailable(session);
        ScheduleSessionsRefresh(refreshArtwork: false);
    }

    private void OnAnySessionOpened(MediaSession session)
    {
        NotifyYouTubeWebBrowserActivity(session, allowRediscover: true);
        NotifyNetEaseTrackAvailable(session);
        ScheduleSessionsRefresh();
    }

    private void OnAnySessionClosed(MediaSession session)
    {
        // 会话关闭时立刻移除其缓存的 WinRT MediaProperties 与缩略图流引用，避免长时挂机 COM 对象在 Gen2 堆积。
        // Immediately drop cached WinRT MediaProperties and thumbnail references on close so COM RCWs do not accumulate in Gen2.
        _sessionMetadata.Remove(session);
        if (_observedAlternate != null && ReferenceEquals(_snapshotSession, session) && !_dispatcher.HasShutdownStarted)
            _dispatcher.BeginInvoke(MediaRefreshPriority, new Action(() =>
            {
                if (ReferenceEquals(_snapshotSession, session)) ObserveAlternateTrack(null);
            }));
        NotifyYouTubeWebBrowserActivity(session, allowRediscover: false);
        ScheduleSessionsRefresh();
    }

    private void OnFallbackTitleReady() => ScheduleSessionsRefresh(refreshArtwork: false);

    internal static bool CanSuppressNativeFallback(bool uniqueMatchingSession, string? title) =>
        uniqueMatchingSession && !string.IsNullOrWhiteSpace(title) &&
        !string.Equals(title.Trim().TrimEnd('.', '…'), "Loading", StringComparison.OrdinalIgnoreCase) &&
        title.Trim().TrimEnd('.', '…') is not ("加载中" or "載入中" or "");

    private void OnFocusedSessionChanged(MediaSession? session) => ScheduleSessionsRefresh();

    private void OnAnyTimelinePropertyChanged(
        MediaSession session,
        GlobalSystemMediaTransportControlsSessionTimelineProperties properties)
    {
        _optionPlayback.NoteTimeline(session, properties);
        ScheduleRefresh();
    }

    private void OnSelectionRefreshRequested() => ScheduleSessionsRefresh();
    private void OnAudioPresenceReady() => ScheduleSessionsRefresh(refreshArtwork: false);

    private bool ClearExpiredBrowserDisplay()
    {
        if (!_selection.MissingBrowserDisplayExpired || !_sessionSnapshot.IsConnected ||
            !MediaSourceKindPolicy.IsBrowser(_sessionSnapshot.SourceId)) return false;
        _snapshotBuilder.ResetSelectedLyrics();
        Publish(MediaSnapshot.Disconnected);
        return true;
    }

    private void OnSnapshotEnrichmentCompleted() => ScheduleRefresh();

    private void OnSpwChanged(bool needFallback)
    {
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
        if (!needFallback) _snapshotBuilder.StopSupersededSaltLookup();
        PublishDisplay(_lastResolvedSnapshot);
        SpwStatusChanged?.Invoke();
        if (needFallback) ScheduleRefresh();
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.SmtcSourceFilter) && _spwLyrics is not null &&
            !MediaSourceFilterPolicy.IsAllowed(_lastResolvedSnapshot.SourceId, SettingsManager.Current.SmtcSourceFilter))
            _spwLyrics.Suspend();
        if (e.PropertyName == nameof(AppSettings.SpwLyrics))
        {
            if (_dispatcher.CheckAccess()) OnSpwChanged(true);
            else if (!_dispatcher.HasShutdownStarted) _dispatcher.BeginInvoke(() => OnSpwChanged(true));
            return;
        }
        bool choiceChanged = false;
        if (e.PropertyName != nameof(AppSettings.SongLyricsChoices) &&
            LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))
        {
            lock (_publishGate)
            {
                choiceChanged = _sharedLyrics.HasActiveChoice;
                _sharedLyrics.InvalidateChoice();
            }
        }
        if (choiceChanged || e.PropertyName == nameof(AppSettings.LyricTimingOffsets) ||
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
        // An unrelated allow-list edit must not turn a manual choice back into automatic following.
        var pinnedSourceId = _selection.IsManualSelection ? _selection.SelectedSourceId
            : _selectedProviderKey is not null ? CurrentSnapshot?.SourceId : null;
        if (e.ResetScope is not null || !string.IsNullOrWhiteSpace(pinnedSourceId) && !MediaSourceFilterPolicy.IsAllowed(pinnedSourceId, SettingsManager.Current.SmtcSourceFilter))
        {
            _selectedProviderKey = null;
            _selection.ClearSelection();
        }
        _standaloneSelection.Clear();
        // A filter change must also wake providers that deliberately stopped
        // their timers, even when the Windows directory is unavailable.
        if (_dispatcher is { HasShutdownStarted: false })
            _dispatcher.BeginInvoke(() =>
            {
                if (_isDisposed) return;
                foreach (var provider in _sourceProviders)
                    if (provider is ITunesMediaProvider or KugouMusicMediaProvider or SodaMusicMediaProvider)
                        provider.Start();
            });
        ScheduleSessionsRefresh();
    }

    private void OnSourceSnapshotChanged(IMediaSourceProvider provider, MediaSnapshot? snapshot)
    {
        MediaSnapshot? previous;
        lock (_publishGate)
        {
            if (_isDisposed) return;
            _sourceSnapshots.TryGetValue(provider, out previous);
            if (provider is not YouTubeMusicWebProvider && previous is { IsConnected: true } && snapshot is { IsConnected: true } &&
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

        // A paused player can release the followed track without changing its connection or playback state.
        var previousSourceVersion = TransportSourceVersion;
        PublishResolved(ResolveSnapshot(_sessionSnapshot));
        if (topologyOrStateChanged && !HasManualSelection && SettingsManager.Current.SmtcSourceFilter.CanAutoFollowBrowser)
            ScheduleSessionsRefresh(refreshArtwork: false);
        if ((topologyOrStateChanged || previousSourceVersion != TransportSourceVersion) &&
            (_catalog.TryGetSnapshot(out var sessions) || !_catalog.IsStarted))
        {
            if (topologyOrStateChanged) PublishDiscoveredSources(sessions);
            PublishSessions(FilterSessions(sessions));
        }
        else if (provider is IControllableMediaSourceProvider standalone && snapshot is { IsConnected: true } &&
                 previous?.Title != snapshot.Title)
        {
            UpdateStandaloneTitle(standalone.ProviderKey, snapshot);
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

    private void ScheduleSessionsRefresh(bool refreshArtwork = true)
    {
        if (refreshArtwork)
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
        _dispatcher.BeginInvoke(MediaRefreshPriority, new Action(() =>
        {
            var refresh = Interlocked.Exchange(ref _pendingRefresh, 0);
            if (refresh == 2)
                RefreshSessionList();
            else if (refresh == 1)
                RefreshSnapshot();
        }));
    }

    // App-specific providers can play without any system media session. Their audio outranks generic tabs.
    internal bool MayFollowBrowser(SmtcSourceFilterSettings filter)
    {
        if (!filter.CanAutoFollowBrowser || HasManualSelection) return false;
        foreach (var (provider, snapshot) in _sourceSnapshots)
        {
            if (snapshot is not { IsConnected: true, IsPlaying: true } ||
                _nativeBackgroundProviders?.Contains(provider) == true ||
                !MediaSourceFilterPolicy.IsAllowed(snapshot.SourceId, filter)) continue;
            if (provider is not YouTubeMusicWebProvider web || web.CanAutoConnect(snapshot, _lastResolvedSnapshot, filter))
                return false;
        }
        return true;
    }

    private void OnBrowserPlaybackReady()
    {
        // Only consume a hint. A full list refresh also reads native controls
        // for unrelated players. Check the latest selection without doing that.
        if (_isDisposed || HasManualSelection || _selection.IsMissingSessionGraceActive ||
            (_selection.SelectedKey is not null && _sessionSnapshot.IsPlaying) ||
            !_catalog.TryGetSnapshot(out var sessions)) return;
        DiscoverPlayingBrowsers(FilterSessions(sessions));
    }

    private void DiscoverPlayingBrowsers(IEnumerable<MediaSession> eligible)
    {
        if (!HasManualSelection &&
            _sourceProviders.OfType<YouTubeMusicWebProvider>().FirstOrDefault() is { CanDiscover: true } web &&
            _browserProbe?.Read() is { Count: > 0 } playing)
            web.Discover(eligible.Select(MediaSessionGuard.GetSourceId), playing);
    }

    private void RefreshSessionList(bool systemConnectionChanged = false)
    {
        if (_isDisposed) return;
        try
        {
            if (!_catalog.TryGetSnapshot(out var sessions) && !systemConnectionChanged)
            {
                // Standalone sources still work without Windows. Leave any recovering system selection alone.
                if (!_catalog.IsStarted && !_sessionSnapshot.IsConnected && _selection.SelectedKey is null &&
                    _sourceSnapshots.Values.Any(source => source is { IsConnected: true }))
                {
                    PublishResolved(ResolveSnapshot(_sessionSnapshot));
                    PublishDiscoveredSources([]);
                    PublishSessions([]);
                }
                return;
            }

            _uniqueSystemProviders.Clear();
            _nativeBackgroundProviders.Clear();
            foreach (var provider in _sourceProviders)
            {
                var matching = Array.Find(sessions, s => provider.CanHandle(MediaSessionGuard.GetSourceId(s)));
                var present = matching is not null;
                var session = provider is NetEaseMediaProvider || present
                    ? _catalog.GetUniqueNativeSession(id => id is not null && provider.CanHandle(id))
                    : null;
                if (session is not null) _uniqueSystemProviders.Add(provider);
                // A shell with no title (or multiple native handles) cannot replace the
                // independent player's background clock. Re-evaluate after the actual read.
                if (session is not null && matching is not null && provider is INativeSessionFallback &&
                    MediaSourceFilterPolicy.IsAllowed(matching.Id, SettingsManager.Current.SmtcSourceFilter) &&
                    CanSuppressNativeFallback(ReferenceEquals(session, matching.ControlSession),
                        TryReadSessionTitle(matching, OnFallbackTitleReady)))
                    _nativeBackgroundProviders.Add(provider);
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
            if (KeepStandaloneSelection(eligible)) return;
            if (ShouldWaitForManualSession(eligible))
            {
                PublishSessions(eligible);
                return;
            }
            if (eligible.Count == 0)
            {
                // 浏览器可能是唯一的 SMTC 会话；其重建期间空列表也必须启动恢复缓冲。
                // The browser may be the only SMTC session; an empty eligible list must also start the recovery grace period.
                if (_selection.IsManualSelection && _selection.TryHoldMissingSession())
                {
                    ClearExpiredBrowserDisplay();
                    PublishSessions(eligible);
                    return;
                }

                _selection.ClearSelection();
                // No eligible generic browser remains. Allow independent discovery of verified YouTube Music pages.
                // The provider verifies the YouTube Music document before it can publish a snapshot.
                DiscoverPlayingBrowsers([]);
                Publish(MediaSnapshot.Disconnected);
                PublishSessions(eligible);
                return;
            }

            var filter = SettingsManager.Current.SmtcSourceFilter;
            var selected = _selection.Resolve(eligible, filter.AllowOtherMediaSources, MayFollowBrowser(filter));
            if (selected is null && _selection.IsMissingSessionGraceActive)
            {
                ClearExpiredBrowserDisplay();
                PublishSessions(eligible);
                return;
            }

            if (!HasManualSelection && (selected is null || !IsPlaying(selected)))
                DiscoverPlayingBrowsers(eligible);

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
        // A scan dispatched by the old manager can start during reconnection,
        // after the generation changed but before the new directory was ready.
        _browserProbe?.Invalidate();
        // Session events only schedule a reread. Include any already queued events in this
        // refresh, including when Windows has no session or sends no new song-change event.
        Interlocked.Exchange(ref _pendingRefresh, 0);
        Interlocked.Exchange(ref _artworkRefreshNeeded, 1);
        // Availability can change while the session list and snapshot both stay empty.
        bool changed = SystemMediaServiceDisabled != _catalog.SystemMediaServiceDisabled;
        SystemMediaServiceDisabled = _catalog.SystemMediaServiceDisabled;
        RefreshSessionList(systemConnectionChanged: true);
        if (changed) SystemMediaAvailabilityChanged?.Invoke();

        ScheduleSystemRetry();
    }

    private void OnSystemConnectionChanging()
    {
        if (_isDisposed) return;
        ObserveAlternateTrack(null);
        _sessionMetadata.Clear();
        _nativeCommandSession = null;
        _nativeCommandSessionUntilUtc = default;
        _netEaseNativeReadback = null;
        _nativeSnapshotReads.Invalidate();
        _systemResyncTimer.Stop();
        _waitingForManualSession = _selectedProviderKey is null && _selection.IsManualSelection && _systemRetryIndex < SystemRetryDelays.Length;
        if (GetActiveDisplayedStandaloneProvider(CurrentSnapshot) is null)
            _playbackExpectation.Clear();
        _qqTrackPreview.Clear();
        _snapshotBuilder.Build(null, false, null);
        _uniqueSystemProviders.Clear();
        _nativeBackgroundProviders.Clear();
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
        var readDirectory = _catalog.TryGetSnapshot(out var sessions);
        var hasSessions = readDirectory && sessions.Length != 0;
        if (readDirectory && _catalog.IsStarted && !hasSessions && !_waitingForManualSession)
            return MediaSessionRecoveryPolicy.Retry.None;
        var eligible = FilterSessions(sessions);
        return MediaSessionRecoveryPolicy.NextRetry(hasSessions, ShouldWaitForManualSession(eligible),
            eligible.Any(session => session.Id == _selection.SelectedKey),
            _sessionSnapshot.IsConnected && !string.IsNullOrWhiteSpace(_sessionSnapshot.Title));
    }

    private void ScheduleSystemRetry()
    {
        _systemResyncTimer.Stop();
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff ||
            _systemRetryIndex >= SystemRetryDelays.Length || GetSystemRetry() == MediaSessionRecoveryPolicy.Retry.None)
            return;
        _systemResyncTimer.Interval = SystemRetryDelays[_systemRetryIndex];
        _systemResyncTimer.Start();
    }

    private void OnSystemResyncTick(object? sender, EventArgs e)
    {
        _systemResyncTimer.Stop();
        if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
        var retry = GetSystemRetry();
        if (retry == MediaSessionRecoveryPolicy.Retry.None) return;
        _systemRetryIndex++;
        if (retry == MediaSessionRecoveryPolicy.Retry.ReconnectDirectory)
        {
            _ = _catalog.ReconnectAsync();
            return;
        }
        // A delayed native read must survive the initial 1.2s retry tick.
        RefreshSnapshot(refreshMetadata: true, appleTimerPoll: IsAppleMusic(_selection.SelectedSourceId));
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
            if (ReferenceEquals(sender, _qqPlaybackTimer) &&
                !_qqOwner.Waiting &&
                !_playbackExpectation.IsActive &&
                _lastQQRefreshTimestamp != 0)
            {
                bool inCommandWindow = _lastQQCommand != 0 && Stopwatch.GetElapsedTime(_lastQQCommand) < TimeSpan.FromSeconds(1);
                if (!inCommandWindow &&
                    Stopwatch.GetElapsedTime(_lastQQRefreshTimestamp).TotalMilliseconds < _qqPlaybackTimer.Interval.TotalMilliseconds * 0.75)
                {
                    return;
                }
            }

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
            _lastQQRefreshTimestamp = Stopwatch.GetTimestamp();
            var changed = await _qqPlayback.RefreshAsync();
            if (_isDisposed || (!changed && !_playbackExpectation.IsActive))
                return;

            if (changed && (_qqPlayback.NeedsTrackRefresh || _qqPlayback.HasFreshArtwork))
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
                ScheduleSessionsRefresh(refreshArtwork: false);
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
        var caption = _qqOwner.ReadCaption(_qqPlayback.Latest is { } expected
            ? QQMusicTrackPreview.Track.From(expected.Title, expected.Artist) : null);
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

    private long _lastRpcReconnect;

    private void RecoverDisconnectedManager(Exception error)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted ||
            error.HResult is not (unchecked((int)0x80010108) or unchecked((int)0x800706BA) or
                unchecked((int)0x800706BE) or unchecked((int)0x80010007))) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_isDisposed || _pruneLevel >= MemoryPruneLevel.DisplayOff ||
                _lastRpcReconnect != 0 && Stopwatch.GetElapsedTime(_lastRpcReconnect) < MediaSessionRecoveryPolicy.MinimumInterval) return;
            _lastRpcReconnect = Stopwatch.GetTimestamp();
            _ = RequestSystemReconnectAsync();
        });
    }

    private void LogRefreshError(string stage, Exception ex)
    {
        RecoverDisconnectedManager(ex);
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

    private async Task RefreshNativeSnapshotAsync(MediaSession selected, bool refreshMetadata, bool appleTimerPoll,
        bool verifyArtwork = false)
    {
        // 严格遵守 RULE-01：被动刷新与时间轴回调绝不调用 RequestAsync()，始终复用 _catalog 长生命周期会话句柄。
        // RULE-01: passive refreshes and timeline callbacks must never call RequestAsync(); reuse the long-lived catalog session handle.
        var current = GetCurrentControlSession(selected);
        if (current is null)
            return;

        // 常规时间轴跳动（~1 Hz）直接复用已缓存的 MediaProperties 同步读取 PlaybackInfo + TimelineProperties，
        // 避免每秒跨进程 TryGetMediaPropertiesAsync() 与缩略图流封送造成 Apple Music + NPSMSvc + Melos 三方 CPU 飙高。
        // Routine timeline ticks (~1 Hz) reuse cached MediaProperties and read PlaybackInfo/TimelineProperties synchronously,
        // preventing cross-process TryGetMediaPropertiesAsync() / thumbnail marshaling storms across Apple Music, NPSMSvc, and Melos.
        var metadata = _sessionMetadata.GetValue(selected, static _ => new());
        bool netEaseArtwork = verifyArtwork && NetEaseTransport.IsSource(selected.Id);
        bool browserArtwork = verifyArtwork && MediaSourceKindPolicy.IsBrowser(_sessionSnapshot.SourceId);
        bool spotifyArtwork = verifyArtwork && SpotifyTransport.IsDesktopSource(_sessionSnapshot.SourceId);
        var artworkSource = browserArtwork ? "browser" : netEaseArtwork ? "netease" : spotifyArtwork ? "spotify" : "apple";
        if (netEaseArtwork)
        {
            if (metadata.PendingNetEaseTrack) return;
            current = metadata.AlternateControl ?? current;
        }
        if (!refreshMetadata && !appleTimerPoll && metadata.Value is { } cachedProperties)
        {
            if (!BuildNativeSnapshot(selected, current, cachedProperties))
            {
                _catalog.InvalidateNativeSessionCache();
                _catalog.TryRecoverReplacedSession(selected);
            }
            return;
        }

        var revision = metadata.Revision;
        var ticket = metadata.IsReading ? null :
            _nativeSnapshotReads.TryBeginSnapshot(metadata, refreshMetadata, appleTimerPoll);
        if (ticket is not { } read)
        {
            // BUG-572: a coalesced metadata refresh does not carry verifyArtwork.
            // Defer once, without superseding the command already in flight.
            if (verifyArtwork && _appleArtworkRetryAvailable && ReferenceEquals(_snapshotSession, selected))
            {
                _appleArtworkRetryAvailable = false;
                _appleArtworkTimer?.Start();
                AppLogService.Current?.Info("Artwork", $"{artworkSource}.verify.deferred");
            }
            return;
        }
        var connection = _catalog.ConnectionVersion;
        try
        {
            var properties = await MediaSessionGuard.ReadNativePropertiesAsync(current);
            if (_isDisposed || !_nativeSnapshotReads.IsCurrent(read) || connection != _catalog.ConnectionVersion ||
                _selection.SelectedKey != selected.Id ||
                !_sessionMetadata.TryGetValue(selected, out var live) || !ReferenceEquals(live, metadata) ||
                !metadata.IsCurrent(revision)) return;
            // A thumbnail check is not a track change. Reject a stale native response
            // before it can overwrite even the cached metadata (including on display-off).
            if (verifyArtwork && (properties is null || _pruneLevel >= MemoryPruneLevel.DisplayOff ||
                !ReferenceEquals(_snapshotSession, selected) ||
                (spotifyArtwork
                    ? !HasUniqueSpotifySession || !MatchesSpotifyArtworkReadback(_sessionSnapshot, properties.Title, properties.Artist, properties.AlbumTitle)
                    : browserArtwork
                    ? !MatchesBrowserArtworkReadback(_sessionSnapshot, properties.Title, properties.Artist, properties.AlbumTitle)
                    : netEaseArtwork
                    ? !MatchesNetEaseArtworkReadback(_sessionSnapshot, properties.Title, properties.Artist, properties.AlbumTitle)
                    : !MatchesAppleArtworkReadback(_sessionSnapshot, properties.Title, properties.Artist, properties.AlbumTitle))))
            {
                AppLogService.Current?.Info("Artwork", $"{artworkSource}.verify.stale");
                return;
            }
            if (verifyArtwork)
                AppLogService.Current?.Info("Artwork", $"{artworkSource}.verify.matched");
            if (properties is not null)
            {
                var readAt = DateTimeOffset.UtcNow;
                if (verifyArtwork && properties.Thumbnail is null) return;
                if (!metadata.SeedFromExternalRead(properties, readAt, revision, thumbnailOnly: netEaseArtwork || browserArtwork || spotifyArtwork)) return;
                if (IsAppleMusic(selected.Id))
                    _lastAppleNativeEventAt = readAt;
            }
            if (properties is null || !BuildNativeSnapshot(selected, current, properties, verifyArtwork))
            {
                _catalog.InvalidateNativeSessionCache();
                _catalog.TryRecoverReplacedSession(selected);
            }
        }
        catch (Exception ex)
        {
            if (ex is COMException or InvalidOperationException)
                _catalog.InvalidateNativeSessionCache();
            LogRefreshError("native-snapshot", ex);
        }
        finally { _nativeSnapshotReads.End(read); }
    }

    private async Task PublishNetEaseReadbackAsync(GlobalSystemMediaTransportControlsSession fresh, Func<bool> stillSelected,
        long commandAt)
    {
        var published = await TryPublishNativeReadbackAsync(fresh, stillSelected);
        if (!stillSelected()) return;
        if (!published && CurrentSnapshot?.SourceId == NetEaseMediaProvider.MemoryPlayerSourceId &&
            Stopwatch.GetElapsedTime(commandAt) < NativeCommandReadbackWindow)
        {
            var snapshot = await NetEaseTransport.ReadSnapshotAsync(fresh);
            if (snapshot is null || !stillSelected()) return;
            _netEaseNativeReadback = new(snapshot, DateTimeOffset.UtcNow, commandAt, _transportSourceVersion);
            PublishResolved(ResolveSnapshot(_sessionSnapshot));
        }
        _sourceProviders.OfType<NetEaseMediaProvider>().FirstOrDefault()?.ForceRefreshNow();
    }

    private async Task<bool> TryPublishNativeReadbackAsync(GlobalSystemMediaTransportControlsSession fresh, Func<bool>? stillSelected = null)
    {
        if (!_catalog.TryGetSnapshot(out var sessions) ||
            sessions.FirstOrDefault(s => s.Id == _selection.SelectedKey) is not { } selected ||
            selected.ControlSession is null)
            return false;

        // NetEase needs the normal pending-track and alternate-session logic
        // on every subsequent tick, including the post-command window.
        // A command can advance from a song into a film. Never seed the native
        // fast path with unclassified metadata from a mixed-media player.
        if (MyPlayerGoAudio.IsSource(selected.Id))
        {
            QueueMediaChange(selected);
            return false;
        }
        bool netEase = NetEaseTransport.IsSource(selected.Id);
        if (!netEase)
        {
            _nativeCommandSession = selected;
            _nativeCommandSessionUntilUtc = DateTimeOffset.UtcNow + NativeCommandReadbackWindow;
        }
        var metadata = _sessionMetadata.GetValue(selected, static _ => new());
        var revision = metadata.Revision;
        var read = _nativeSnapshotReads.Begin(metadata);
        var connection = _catalog.ConnectionVersion;
        try
        {
            NativeMediaTransport.DisplayReadback? readback;
            try
            {
                readback = await NativeMediaTransport.ReadDisplayAsync(selected.Id, fresh);
            }
            catch (Exception ex)
            {
                LogRefreshError("native-readback", ex);
                return false;
            }
            if (_isDisposed || !_nativeSnapshotReads.IsCurrent(read) || connection != _catalog.ConnectionVersion ||
                _selection.SelectedKey != selected.Id || (stillSelected is not null && !stillSelected()) ||
                readback?.Properties is not { } properties || !_sessionMetadata.TryGetValue(selected, out var live) ||
                !ReferenceEquals(live, metadata) || !metadata.IsCurrent(revision))
                return false;
            if (netEase && NetEaseMediaProvider.NeedsTrackRecovery(selected.Id, properties.Title,
                    properties.Artist, properties.AlbumTitle, 0))
            {
                // The direct readback might be a placeholder. Re-evaluate its
                // own clock and sibling sessions before publishing or caching.
                metadata.Invalidate();
                GetMetadata(selected, fresh);
                return true;
            }
            bool accepted = metadata.SeedFromExternalRead(properties, DateTimeOffset.UtcNow, revision);
            var apple = IsAppleMusic(selected.Id);
            if (!accepted && (netEase || apple)) return false;
            return BuildNativeSnapshot(selected, fresh, properties, verifyArtwork: apple, readback);
        }
        finally { _nativeSnapshotReads.End(read); }
    }

    private bool BuildNativeSnapshot(
        MediaSession selected,
        GlobalSystemMediaTransportControlsSession fresh,
        GlobalSystemMediaTransportControlsSessionMediaProperties properties, bool verifyArtwork = false,
        NativeMediaTransport.DisplayReadback? readback = null)
    {
        bool artwork = Volatile.Read(ref _artworkRefreshNeeded) != 0 || verifyArtwork;
        if (_snapshotBuilder.BuildCore(selected, _catalog.IsStarted, properties, fresh, artwork, false, readback) is not { } snapshot) return false;
        Interlocked.Exchange(ref _artworkRefreshNeeded, 0);
        Publish(snapshot, selected);
        TryRequestFallbackLyrics();
        return true;
    }

    // A manually selected standalone source may acquire its own Windows session.
    // A session belonging to another player must not restart its monitoring.
    private bool KeepStandaloneSelection(IReadOnlyList<MediaSession> sessions)
    {
        if (_selectedProviderKey is null) return false;
        var pinned = _sourceProviders.OfType<IControllableMediaSourceProvider>()
            .FirstOrDefault(p => p.ProviderKey == _selectedProviderKey);
        if (pinned is null || _uniqueSystemProviders.Contains(pinned) &&
            sessions.Any(s => pinned.CanHandle(MediaSessionGuard.GetSourceId(s)))) return false;
        _selection.ClearSelection();
        if (_snapshotSession is not null || _sessionSnapshot.IsConnected) Publish(MediaSnapshot.Disconnected);
        else PublishResolved(ResolveSnapshot(MediaSnapshot.Disconnected));
        PublishSessions(sessions);
        return _selectedProviderKey is not null;
    }

    private void RefreshSnapshot(IReadOnlyList<MediaSession> sessions, bool refreshMetadata = false, bool appleTimerPoll = false)
    {
        if (_isDisposed || KeepStandaloneSelection(sessions) || ShouldWaitForManualSession(sessions))
        {
            return;
        }

        try
        {
            var filter = SettingsManager.Current.SmtcSourceFilter;
            var followBrowser = MayFollowBrowser(filter);
            var beforeSelectedKey = _selection.SelectedKey;
            var selected = _selection.Resolve(sessions, filter.AllowOtherMediaSources, followBrowser);
            if (selected is null && _selection.IsMissingSessionGraceActive)
            {
                ClearExpiredBrowserDisplay();
                PublishSessions(sessions);
                return;
            }

            if (_selection.TryAutoSwitchToPlaying(sessions, GetObservedSessionPlaying(selected), filter.AllowOtherMediaSources, followBrowser))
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

            if (!ReferenceEquals(selected, _nativeCommandSession) || DateTimeOffset.UtcNow >= _nativeCommandSessionUntilUtc ||
                _nativeCommandSessionUntilUtc - DateTimeOffset.UtcNow > NativeCommandReadbackWindow)
            {
                _nativeCommandSession = null;
                _nativeCommandSessionUntilUtc = default;
            }
            if (selected is not null && _catalog.IsStarted && (IsAppleMusic(selected.Id) || _nativeCommandSession is not null))
            {
                if (IsAppleMusic(selected.Id) && !_appleSnapshotTimer.IsEnabled)
                    UpdateAppleSnapshotTimer(CurrentSnapshot is { } cur && IsAppleMusic(cur.SourceId)
                        ? cur
                        : MediaSnapshot.Disconnected with { SourceId = selected.Id });
                _ = RefreshNativeSnapshotAsync(selected, refreshMetadata, appleTimerPoll && IsAppleMusic(selected.Id));
                return;
            }

            var control = GetCurrentControlSession(selected);
            bool pendingNetEaseTrack = false;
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
                    pendingNetEaseTrack = metadata.PendingNetEaseTrack;
                    // Metadata, playback state, artwork and timeline must describe
                    // the same stream. Keep transport selection on the original owner.
                    control = metadata.AlternateControl ?? control;
                }
            }
            var refreshArtwork = Volatile.Read(ref _artworkRefreshNeeded) != 0;
            var snapshot = _snapshotBuilder.Build(selected, _catalog.IsStarted, properties, control, refreshArtwork, pendingNetEaseTrack);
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

            Interlocked.Exchange(ref _artworkRefreshNeeded, 0);
            Publish(snapshot, selected);
            TryRequestFallbackLyrics();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[MediaSessionService] Failed to refresh snapshot: {ex}");
            LogRefreshError("snapshot", ex);
        }
    }

    private void UpdateStandaloneTitle(string key, MediaSnapshot snapshot)
    {
        // Reuse the title already received on the UI thread and keep previously published lists immutable.
        for (var i = 0; i < _lastSessionOptions.Count; i++)
        {
            var option = _lastSessionOptions[i];
            if (option.Key != key || option.SourceId != snapshot.SourceId) continue;
            var title = snapshot.Title?.Trim() ?? string.Empty;
            if (option.TrackTitle == title) return;
            var updated = _lastSessionOptions.ToArray();
            updated[i] = option with { TrackTitle = title };
            _lastSessionOptions = updated;
            if (!option.IsSelected)
                StandaloneTitleChanged?.Invoke(option.SourceId);
            return;
        }
    }

    private void PublishSessions(IReadOnlyList<MediaSession> sessions)
    {
        // Playback is sampled only for a normal session publication. Opening a
        // panel/menu or completing a title lookup must not poll every player.
        foreach (var session in sessions)
            _optionPlayback.Publish(session, _qqPlayback.GetPlaying(session), OnPlaybackOptionRecovered);
        _optionsSampledAt = Stopwatch.GetTimestamp();
        PublishCachedSessions(sessions);
    }

    private void OnPlaybackOptionRecovered(MediaSession session)
    {
        if (!_isDisposed && _catalog.TryGetSnapshot(out var sessions) &&
            sessions.Any(current => ReferenceEquals(current, session)))
            PublishCachedSessions(FilterSessions(sessions));
    }

    private void PublishCachedSessions(IReadOnlyList<MediaSession> sessions)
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
            var (rawPlaying, isPlaying) = _qqPlayback.GetPlaying(session) is { } qq ? (qq, qq) : _optionPlayback.Read(session, now);
            string trackTitle;
            if (includeTrackTitles)
            {
                trackTitle = isSelected && CurrentSnapshot is { IsConnected: true } displayed &&
                             (activeStandalone is not null || ReferenceEquals(session, _snapshotSession) && displayed.SourceId == _sessionSnapshot.SourceId) &&
                             !string.IsNullOrWhiteSpace(displayed.Title)
                    ? displayed.Title
                    : TryReadSessionTitle(session, titlesReady) ?? string.Empty;
            }
            else
            {
                trackTitle = _sessionMetadata.TryGetValue(session, out var known)
                    ? known.Value?.Title?.Trim() ?? string.Empty : string.Empty;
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
                snapshot.Title?.Trim() ?? string.Empty,
                IsBrowser: MediaSourceKindPolicy.IsBrowser(snapshot.SourceId),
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
        return usable.Where(session => MediaSourceFilterPolicy.IsAllowed(
            MediaSessionGuard.GetSourceId(session),
            settings) && IsEligibleMedia(session)).ToArray();
    }

    private bool IsEligibleMedia(MediaSession session)
    {
        if (!MyPlayerGoAudio.IsSource(session.Id)) return true;
        if (session.ControlSession is not { } control) return false;
        if (!_dispatcher.CheckAccess())
            return _sessionMetadata.TryGetValue(session, out var existing) && existing.Value is not null;

        return GetMetadata(session, control).Value is not null;
    }

    private void OnSourceLanguageChanged(object? sender, EventArgs e)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted) return;
        _ = _dispatcher.BeginInvoke(() =>
        {
            if (_isDisposed) return;
            _lastDiscoveredSourceIds = [];
            var sessions = _catalog.TryGetSnapshot(out var current) ? current : [];
            PublishDiscoveredSources(sessions);
            PublishCachedSessions(FilterSessions(sessions));
            if (_lastResolvedSnapshot.IsConnected) Publish(_lastResolvedSnapshot);
        });
    }

    private void PublishDiscoveredSources(IReadOnlyList<MediaSession> sessions)
    {
        var allowOtherMediaSources = SettingsManager.Current.SmtcSourceFilter.AllowOtherMediaSources;
        var sourceIds = sessions
            .Select(MediaSessionGuard.GetSourceId)
            .Concat(GetActiveStandaloneProviders(sessions, applyFilter: false).Select(entry => entry.Snapshot.SourceId))
            .Where(sourceId => !string.IsNullOrWhiteSpace(sourceId) && !MediaSourceKindPolicy.IsBlockedSource(sourceId, allowOtherMediaSources))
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

        var desiredInterval = ResolveQQPollInterval(
            inCommandWindow,
            _pruneLevel >= MemoryPruneLevel.Idle || qqPaused,
            HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier);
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

        var desiredInterval = needsInitialRead && _kugouMisses >= 3
            ? TimelineProbeDelay(_kugouMisses, isPlaying, _pruneLevel >= MemoryPruneLevel.Idle)
            : ResolveFallbackTimelinePollInterval(needsInitialRead, _pruneLevel, NormalKugouTimelinePoll);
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

        var desiredInterval = needsInitialRead && _foobarMisses >= 3
            ? TimelineProbeDelay(_foobarMisses, isPlaying, _pruneLevel >= MemoryPruneLevel.Idle)
            : ResolveFallbackTimelinePollInterval(needsInitialRead, _pruneLevel, NormalFoobarTimelinePoll);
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

    // A background artwork refresh can still come from an older browser clock after the command.
    internal static MediaSnapshot PreserveNewerBrowserClock(MediaSnapshot previous, MediaSnapshot incoming)
    {
        if (!incoming.IsConnected || incoming.TimelineUpdatedAt == default ||
            incoming.TimelineUpdatedAt >= previous.TimelineUpdatedAt || string.IsNullOrWhiteSpace(incoming.Title) ||
            !PlaybackIdentity.Matches(previous, incoming) ||
            !MediaSourceKindPolicy.IsBrowser(incoming.SourceId))
            return incoming;

        return incoming with
        {
            IsPlaying = previous.IsPlaying,
            Position = previous.Position,
            TimelineUpdatedAt = previous.TimelineUpdatedAt
        };
    }

    private void Publish(MediaSnapshot snapshot, MediaSession? selected = null)
    {
        if (selected is not null && ReferenceEquals(selected, _snapshotSession))
            snapshot = PreserveNewerBrowserClock(_sessionSnapshot, snapshot);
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
        bool sessionChanged = !ReferenceEquals(_snapshotSession, selected);
        if (sessionChanged) _appleTitleRetryIndex = 0;
        if (sessionChanged || !snapshot.IsConnected || string.IsNullOrWhiteSpace(snapshot.Title))
            _appleArtworkTimer?.Stop();
        if (selected is not null && !_isDisposed && _pruneLevel < MemoryPruneLevel.DisplayOff)
        {
            if (NeedsBrowserArtworkCheck(_sessionSnapshot, snapshot, sessionChanged))
                ScheduleArtworkCheck(browser: true);
            else if (!sessionChanged &&
                     (NeedsAppleArtworkCheck(_sessionSnapshot, snapshot) || NeedsNetEaseArtworkCheck(_sessionSnapshot, snapshot) ||
                      NeedsSpotifyArtworkCheck(_sessionSnapshot, snapshot)))
                ScheduleArtworkCheck(browser: false);
        }
        _snapshotSession = selected;
        _sessionSnapshot = snapshot;
        if (_observedAlternate != null || NetEaseTransport.IsSource(snapshot.SourceId))
            ObserveAlternateTrack(selected is not null && _sessionMetadata.TryGetValue(selected, out var state)
                ? state.AlternateControl : null);
        _qqPlayback.Select(selected, snapshot);
        if (!_qqPlayback.HasUniqueControlSession)
            _qqTrackPreview.Clear();
        foreach (var provider in _sourceProviders)
        {
            if (provider is INativeSessionFallback fallback && _nativeBackgroundProviders.Contains(provider) &&
                (!snapshot.IsConnected || !provider.CanHandle(snapshot.SourceId)))
                fallback.SetNativeSessionActive(true);
            else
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
                .Where(p => p is not YouTubeMusicWebProvider && _nativeBackgroundProviders?.Contains(p) != true &&
                    (p != provider || providerSnapshot is null && !_uniqueSystemProviders.Contains(p)))
                .Select(p => _sourceSnapshots.GetValueOrDefault(p))
                .Where(s => s is { IsConnected: true } && MediaSourceFilterPolicy.IsAllowed(s.SourceId, filter)),
                allowPausedFallback: !baselineAllowed);
            // Keep our memory of a paused provider for when the tab stops, without letting it obscure a playing tab.
            if (standalone is not null && (standalone.IsPlaying || !playing || !baselineAllowed))
            {
                web?.SetSelected(false);
                return standalone;
            }
        }
        else _standaloneSelection.Clear();

        if (!HasManualSelection && web is not null &&
            _sourceSnapshots.GetValueOrDefault(web) is { IsConnected: true } verified &&
            (!baselineAllowed || !playing || verified.IsPlaying && MediaSourceKindPolicy.IsBrowser(snapshot.SourceId)) &&
            web.CanAutoConnect(verified, _lastResolvedSnapshot, filter))
        {
            web.SetSelected(true);
            return verified;
        }

        web?.SetSelected(false);
        if (!baselineAllowed) return MediaSnapshot.Disconnected;
        // BUG-096: the NetEase desktop client ignores SMTC seeks, so without its memory-clock provider the slider must not pretend.
        if (providerSnapshot is not { IsConnected: true })
            return NetEaseTransport.IsSource(snapshot.SourceId) && snapshot.CanSeek ? snapshot with { CanSeek = false } : snapshot;
        _resolvedUsedSourceProvider = true;
        // An untitled bridge has no recording to match. Keep the verified desktop
        // song, clock and capabilities together even if multiple bridges are open.
        if (provider is ITunesMediaProvider || provider is not NetEaseMediaProvider &&
            !CanMergeProviderClock(snapshot, providerSnapshot)) return providerSnapshot;
        var supportsDirectTransport = NetEaseTransport.IsSource(snapshot.SourceId) || provider is IControllableMediaSourceProvider;
        var useSystemClock = !useProviderClock && (snapshot.Duration > 0 ||
            provider is NetEaseMediaProvider && snapshot.Duration == 0 && _uniqueSystemProviders.Contains(provider) &&
            CanUseNetEaseLyricClock(snapshot, providerSnapshot));
        var useProviderRepeat = supportsDirectTransport && providerSnapshot.CanChangeRepeat && !snapshot.CanChangeRepeat;
        return providerSnapshot with
        {
            LyricsSourceId = providerSnapshot.SourceId == snapshot.SourceId ? null : providerSnapshot.SourceId,
            LyricsSourceDuration = useSystemClock && providerSnapshot.Duration > 0 && providerSnapshot.Duration != snapshot.Duration
                ? providerSnapshot.Duration : null,
            SourceId = snapshot.SourceId,
            IsPlaying = playing,
            Artwork = ResolveMergedProviderArtwork(snapshot, providerSnapshot),
            Position = useSystemClock ? snapshot.Position : providerSnapshot.Position,
            Duration = useSystemClock ? snapshot.Duration : providerSnapshot.Duration,
            TimelineUpdatedAt = useSystemClock ? snapshot.TimelineUpdatedAt : providerSnapshot.TimelineUpdatedAt,
            CanPlayPause = snapshot.CanPlayPause || (supportsDirectTransport && providerSnapshot.CanPlayPause),
            CanSkipPrevious = snapshot.CanSkipPrevious || (supportsDirectTransport && providerSnapshot.CanSkipPrevious),
            CanSkipNext = snapshot.CanSkipNext || (supportsDirectTransport && providerSnapshot.CanSkipNext),
            CanSeek = provider is NetEaseMediaProvider
                ? providerSnapshot.CanSeek && (!useSystemClock ||
                    NetEaseMediaProvider.SeekDurationsAgree(snapshot.Duration, providerSnapshot.Duration))
                : snapshot.CanSeek || supportsDirectTransport && providerSnapshot.CanSeek,
            CanChangeRepeat = useProviderRepeat ? providerSnapshot.CanChangeRepeat : snapshot.CanChangeRepeat,
            RepeatMode = useProviderRepeat ? providerSnapshot.RepeatMode : snapshot.RepeatMode,
            PlaybackRate = useSystemClock || provider is NetEaseMediaProvider ? snapshot.PlaybackRate : providerSnapshot.PlaybackRate
        };
    }

    // NetEase can publish a position without an end time while the local reader
    // knows the song but has no clock. Preserve those seconds for lyrics only.
    private bool CanUseNetEaseLyricClock(MediaSnapshot system, MediaSnapshot player)
    {
        var now = DateTimeOffset.UtcNow;
        var previous = _lastResolvedSnapshot;
        bool same = false;
        if (previous is { IsConnected: true } && NetEaseTransport.IsSource(previous.SourceId))
        {
            same = previous.NetEaseRecordingId == player.NetEaseRecordingId && CanMergeProviderClock(previous, player);
            // A delayed player callback and its subsequent artwork update can both
            // predate the last system clock. Retire that clock across both callbacks.
            if (!same && previous.TimelineUpdatedAt > _retiredNetEaseLyricClockAt && previous.TimelineUpdatedAt <= now)
                _retiredNetEaseLyricClockAt = previous.TimelineUpdatedAt;
        }

        if (player.Duration != 0 || player.Position != 0 || !double.IsFinite(system.Position) || system.Position <= 0 ||
            system.IsPlaybackChanging || player.IsPlaybackChanging || system.IsPlaying != player.IsPlaying ||
            string.IsNullOrWhiteSpace(player.NetEaseRecordingId) ||
            player.NetEaseRecordingId.StartsWith(NetEaseMediaProvider.CaptionIdentityPrefix, StringComparison.Ordinal) ||
            system.NetEaseRecordingId is not null && system.NetEaseRecordingId != player.NetEaseRecordingId ||
            string.IsNullOrWhiteSpace(system.Artist) || string.IsNullOrWhiteSpace(player.Artist) ||
            !CanMergeProviderClock(system, player)) return false;

        if (system.TimelineUpdatedAt <= _retiredNetEaseLyricClockAt ||
            system.TimelineUpdatedAt > now || player.TimelineUpdatedAt > now ||
            !MediaPlaybackClaimPolicy.IsTimelineFresh(system.TimelineUpdatedAt, now) ||
            !MediaPlaybackClaimPolicy.IsTimelineFresh(player.TimelineUpdatedAt, now)) return false;

        // A second local poll can reuse an already paired position, never renew
        // its timestamp or copy it into a new recording with identical credits.
        if (!same) return system.TimelineUpdatedAt >= player.TimelineUpdatedAt;
        return system.TimelineUpdatedAt > previous!.TimelineUpdatedAt ||
            system.TimelineUpdatedAt == previous.TimelineUpdatedAt &&
            previous.Position == system.Position && previous.IsPlaying == system.IsPlaying;
    }

    internal static bool CanMergeProviderClock(MediaSnapshot system, MediaSnapshot player) =>
        !string.IsNullOrWhiteSpace(system.Title) &&
        string.Equals(system.Title.Trim(), player.Title?.Trim(), StringComparison.OrdinalIgnoreCase) &&
        (string.IsNullOrWhiteSpace(system.Artist) || string.IsNullOrWhiteSpace(player.Artist) ||
            string.Equals(system.Artist.Trim(), player.Artist.Trim(), StringComparison.OrdinalIgnoreCase)) &&
        (system.Duration <= 0 || player.Duration <= 0 || Math.Abs(system.Duration - player.Duration) <= 2) &&
        !RecordingAlbum.Conflicts(system.QQAlbumTitle ?? system.LyricsAlbum, player.QQAlbumTitle ?? player.LyricsAlbum);

    internal static MediaSnapshot? ResolveMatchedProviderSnapshot(
        MediaSnapshot baseline,
        IMediaSourceProvider? provider,
        bool hasUniqueSystemSession,
        MediaSnapshot? candidate)
    {
        if (provider is null || candidate is not { IsConnected: true })
            return null;

        if (provider is ITunesMediaProvider)
            return provider.CanHandle(baseline.SourceId) && string.IsNullOrWhiteSpace(baseline.Title) &&
                candidate.ITunesRecordingId is not null && !string.IsNullOrWhiteSpace(candidate.Title)
                ? candidate : null;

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
        MediaSnapshot providerSnapshot)
    {
        if (providerSnapshot.Artwork is not null)
        {
            return providerSnapshot.Artwork;
        }

        if (smtcSnapshot.Artwork is null)
        {
            return null;
        }

        // BUG-628: even a unique system session may still describe the previous song.
        if (smtcSnapshot.Duration > 0 && providerSnapshot.Duration > 0 &&
            Math.Abs(smtcSnapshot.Duration - providerSnapshot.Duration) > 2)
            return null;

        var providerTitle = providerSnapshot.Title?.Trim();
        var smtcTitle = smtcSnapshot.Title?.Trim();
        if (string.IsNullOrWhiteSpace(providerTitle) || string.IsNullOrWhiteSpace(smtcTitle))
        {
            return null;
        }

        // Validate the recording even when two editions share the exact title and artist.
        if (NetEaseTransport.IsSource(providerSnapshot.SourceId) && NetEaseTransport.IsSource(smtcSnapshot.SourceId))
            return NetEaseMediaProvider.MatchesSystemRecording(smtcSnapshot, providerSnapshot) ? smtcSnapshot.Artwork : null;

        if (string.Equals(providerTitle, smtcTitle, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(providerSnapshot.Artist, smtcSnapshot.Artist, StringComparison.OrdinalIgnoreCase))
        {
            return smtcSnapshot.Artwork;
        }

        var normalizedProvider = TrackMetadataNormalizer.NormalizeForEnrichment(
            providerTitle,
            providerSnapshot.Artist,
            providerSnapshot.SourceId,
            null);
        var normalizedSmtc = TrackMetadataNormalizer.NormalizeForEnrichment(
            smtcTitle,
            smtcSnapshot.Artist,
            smtcSnapshot.SourceId,
            null);
        return !string.IsNullOrWhiteSpace(normalizedProvider.Title) &&
               string.Equals(normalizedProvider.Title, normalizedSmtc.Title, StringComparison.OrdinalIgnoreCase) &&
               TrackMetadataNormalizer.HaveCompatibleArtists(normalizedSmtc.Artist, normalizedProvider.Artist)
            ? smtcSnapshot.Artwork
            : null;
    }

    private void PublishResolved(MediaSnapshot snapshot)
    {
        if (_isDisposed)
        {
            return;
        }
        if (snapshot.IsConnected && snapshot.SourceId != QQMusicPlaybackMonitor.SourceId &&
            (snapshot.IsPlaying || _selectedProviderKey is not null)) _qqOwner.Complete();
        if (_selectedProviderKey is null && _qqOwner.Waiting && (snapshot.SourceId == QQMusicPlaybackMonitor.SourceId || !snapshot.IsConnected ||
            (_selection.SelectedKey is null && !snapshot.IsPlaying && _qqOwner.Current is not null &&
             _qqOwner.WatchWithoutSession(DateTimeOffset.UtcNow) && _qqOwner.ReadCaption() is not null)))
        {
            PublishQQRecoveryPreview();
            return;
        }

        if (snapshot.SourceId.StartsWith(YouTubeMusicFavorite.WebSource, StringComparison.Ordinal))
            snapshot = _sourceProviders.OfType<YouTubeMusicWebProvider>().FirstOrDefault()?.EnrichSelectedSnapshot(snapshot) ?? snapshot;

        if (_qqPlayback.HasSample && string.Equals(snapshot.SourceId, QQMusicPlaybackMonitor.SourceId, StringComparison.OrdinalIgnoreCase))
        {
            snapshot = _qqPlayback.Apply(snapshot);
        }
        if (_netEaseNativeReadback is not null)
            snapshot = ApplyNetEaseReadback(snapshot, ref _netEaseNativeReadback, _transportSourceVersion, Stopwatch.GetTimestamp());
        snapshot = _playbackExpectation.Apply(snapshot, !_qqPlayback.WaitingForCommandSample, DateTimeOffset.UtcNow);
        snapshot = _qqTrackPreview.Apply(snapshot, _sessionSnapshot);
        if (!snapshot.CanSeek && GetQQSeekOwner(snapshot).HasValue)
            snapshot = snapshot with { CanSeek = true };
        PublishDisplay(snapshot);
    }

    internal static MediaSnapshot ApplyNetEaseReadback(MediaSnapshot snapshot, ref NetEaseReadback? pending,
        int sourceVersion, long now)
    {
        // BUG-619: the provider polls independently. Never renew a command from a passive system read.
        if (pending is not { } readback) return snapshot;
        var resolved = snapshot.IsConnected && snapshot.SourceId == NetEaseMediaProvider.MemoryPlayerSourceId &&
            readback.SourceVersion == sourceVersion && Stopwatch.GetElapsedTime(readback.CommandAt, now) < NativeCommandReadbackWindow
            ? NetEaseTransport.MergeReadback(snapshot, readback.Native, readback.ObservedAt) : snapshot;
        if (ReferenceEquals(resolved, snapshot)) pending = null;
        return resolved;
    }

    private readonly record struct PublishDisplayResult(
        bool ShouldInvoke,
        MediaSnapshot? Snapshot,
        CancellationTokenSource? RetiredKugouContext,
        CancellationTokenSource? RetiredFoobarTimelineContext);

    private readonly SharedLyricsPlayback _sharedLyrics = new();

    // Display offsets can replace the published LyricsResult without expiring the underlying share.
    internal bool HasActiveSharedLyrics
    {
        get { lock (_publishGate) return _sharedLyrics.HasActiveShare; }
    }

    internal LyricsRequest? ActiveLyricsChoice
    {
        get { lock (_publishGate) return _sharedLyrics.ActiveChoice; }
    }

    internal (MediaSnapshot Snapshot, long Generation) CaptureSharedLyricsContext()
    {
        lock (_publishGate)
            return _sharedLyrics.Capture();
    }

    internal bool IsSharedLyricsContextCurrent(long generation)
    {
        lock (_publishGate)
            return !_isDisposed && _sharedLyrics.IsCurrent(generation);
    }

    internal bool ApplySharedLyrics(MediaSnapshot requestedFor, long generation, LyricsResult lyrics, bool isChoice = false)
    {
        PublishDisplayResult result;
        lock (_publishGate)
        {
            if (_isDisposed || !_sharedLyrics.TryApply(requestedFor, generation, lyrics, isChoice)) return false;
            // Rebuild from the provider so transport clocks and lyric offsets are applied exactly once.
            result = PreparePublishDisplayLocked(_lastResolvedSnapshot);
        }
        FinalizePublishDisplay(result);
        return true;
    }

    internal bool RestoreAutomaticLyrics(MediaSnapshot requestedFor, long generation)
    {
        PublishDisplayResult result;
        lock (_publishGate)
        {
            if (_isDisposed || !_sharedLyrics.TryRestore(requestedFor, generation)) return false;
            result = PreparePublishDisplayLocked(_lastResolvedSnapshot);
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

    internal static MediaSnapshot WithKugouTimeline(MediaSnapshot snapshot, KugouClientState? track)
    {
        if (track is not { Duration: > 0, Position: >= 0 } || !double.IsFinite(track.Duration) ||
            track.Position > track.Duration) return snapshot;
        if (snapshot.Duration > 0)
        {
            if (snapshot.Position > 0.01 || Math.Abs(snapshot.Duration - track.Duration) >= 1.5) return snapshot;

            // Seek support is a command capability. A zero without an SMTC timestamp
            // cannot advance lyrics. A timestamped zero, however, can be a real seek.
            // In the tray the same window can still verify the recording long after
            // the original clock sample. Never use that check as a new position time.
            var verified = track.CaptionVerifiedAt > track.UpdatedAt ? track.CaptionVerifiedAt : track.UpdatedAt;
            if (snapshot.CanSeek && (!snapshot.IsPlaying || snapshot.IsPlaybackChanging || snapshot.Position != 0 ||
                !MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(snapshot.TimelineUpdatedAt) ||
                !MediaPlaybackClaimPolicy.IsTimelineFresh(verified, DateTimeOffset.UtcNow))) return snapshot;
        }

        return snapshot with
        {
            Position = snapshot.Duration > 0 ? Math.Min(track.Position, snapshot.Duration) : track.Position,
            // Keep the native recording length stable when footer seconds are rounded.
            Duration = snapshot.Duration > 0 ? snapshot.Duration : track.Duration,
            TimelineUpdatedAt = track.UpdatedAt,
            CanSeek = snapshot.CanSeek || track.CanSeek
        };
    }

    internal static bool MustRestartKugouRead(MediaSnapshot previous, MediaSnapshot incoming, MediaSnapshot? shown) =>
        // Compare raw credits. The displayed snapshot can contain extra names from the caption.
        previous.KugouSession != incoming.KugouSession || previous.Title != incoming.Title || previous.Artist != incoming.Artist ||
        // Never let the footer sample from before a return to zero override that seek.
        previous.Position > 0 && incoming is { CanSeek: true, Position: 0 } ||
        shown is null || shown.Duration > 0 && incoming.Duration > 0 && Math.Abs(shown.Duration - incoming.Duration) >= 2;

    private PublishDisplayResult PreparePublishDisplayLocked(MediaSnapshot snapshot)
    {
        if (_isDisposed)
            return default;

        CancellationTokenSource? retiredKugou = null;
        CancellationTokenSource? retiredFoobar = null;

        // Both transport commands and later adjustments must start from the provider's original times.
        var previousLyrics = _sharedLyrics.CurrentLyrics;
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
        if (_nativeModeSource != snapshot.SourceId || kugou &&
            MustRestartKugouRead(_lastResolvedSnapshot, snapshot, CurrentSnapshot))
        {
            retiredKugou = _kugouContext;
            _kugouContext = kugou ? new CancellationTokenSource() : null;
            _kugouState = null;
            _kugouReadAt = default;
            _kugouNullReads = _kugouMisses = 0;
            if (kugou)
            {
                _nativeMode = MediaRepeatMode.Unavailable;
                _dispatcher.BeginInvoke(new Action(() => _ = RefreshPlaybackModeAsync()));
            }
        }
        else if (kugou && playStateChanged)
        {
            UpdateKugouClockForPlayback(snapshot.IsPlaying, DateTimeOffset.UtcNow);
            if (snapshot.IsPlaying)
                _dispatcher.BeginInvoke(new Action(() => _ = RefreshPlaybackModeAsync()));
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
            _foobarNullReads = _foobarMisses = 0;
            _foobarTimelineTrackKey = foobarTrackKey;
            if (foobarNeedsTimeline)
            {
                _dispatcher.BeginInvoke(new Action(() => { if (_pruneLevel < MemoryPruneLevel.DisplayOff) _ = RefreshFoobarTimelineAsync(force: true); }));
            }
        }
        else if (foobarPlayStateChanged)
        {
            var now = DateTimeOffset.UtcNow;
            if (_foobarTimelineState is { Duration: > 0 } currentFoobar)
            {
                if (!snapshot.IsPlaying)
                {
                    var clock = _lastResolvedSnapshot with
                    {
                        Position = currentFoobar.Position,
                        Duration = currentFoobar.Duration,
                        TimelineUpdatedAt = currentFoobar.UpdatedAt
                    };
                    _foobarTimelineState = currentFoobar with
                    {
                        Position = TaskbarExperiencePolicy.GetPosition(clock, now),
                        UpdatedAt = now
                    };
                }
                else
                {
                    _foobarTimelineState = currentFoobar with { UpdatedAt = now };
                }
            }
            _dispatcher.BeginInvoke(new Action(() => { if (_pruneLevel < MemoryPruneLevel.DisplayOff) _ = RefreshFoobarTimelineAsync(force: true); }));
        }
        UpdateFoobarTimelineTimer(foobarNeedsTimeline, snapshot.IsPlaying);
        if (_nativeModeSource != snapshot.SourceId || spotify && !IsDisplayedRecording(snapshot))
        {
            Interlocked.Increment(ref _spotifyRevision);
            _spotifyTrack = null;
            _spotifySeekClock = null;
            _spotifyReadAt = default;
            if (spotify && SpotifyTransport.Current.Connection?.DeviceId is not null)
                _dispatcher.BeginInvoke(new Action(() => _ = RefreshPlaybackModeAsync()));
        }
        if (snapshot.IsConnected)
        {
            var name = MediaSourceNameFormatter.Localize(snapshot.SourceId, snapshot.SourceName);
            if (name != snapshot.SourceName) snapshot = snapshot with { SourceName = name };
        }
        _lastResolvedSnapshot = snapshot;
        if (_nativeModeSource != snapshot.SourceId)
        {
            _nativeModeSource = snapshot.SourceId;
            // Standalone desktop cards do not run the expanded panel's playback-mode timer.
            if (_pruneLevel < MemoryPruneLevel.DisplayOff && snapshot.IsConnected &&
                (NetEaseTransport.IsSource(snapshot.SourceId) || MediaRepeatAvailability.IsQQMusic(snapshot.SourceId)))
                _dispatcher.BeginInvoke(new Action(() => _ = RefreshPlaybackModeAsync()));
            _nativeMode = MediaRepeatMode.Unavailable;
        }
        if (MediaRepeatAvailability.UsesNativeMode(snapshot.SourceId))
            snapshot = snapshot with { RepeatMode = _nativeMode, CanChangeRepeat = _nativeMode != MediaRepeatMode.Unavailable };
        if (kugou)
        {
            snapshot = WithKugouTimeline(snapshot, _kugouState);
            if (snapshot.KugouSession is not null)
                snapshot = _snapshotBuilder.EnrichKugouSession(snapshot, _kugouState);
        }
        if (_kugouProvider is not null)
            snapshot = _kugouProvider.EnrichSelected(snapshot);
        if (_itunesProvider is not null)
            snapshot = _itunesProvider.EnrichSelected(snapshot);
        if (_sodaProvider is not null)
            snapshot = _sodaProvider.EnrichSelected(snapshot);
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
                snapshot = track.FillMissingPlayback(snapshot, _spotifySeekClock);
            }
        }
        // Share validation must see the same recording duration as the player, including client clocks.
        var clockNow = DateTimeOffset.UtcNow;
        if (_lastWakeUtc > clockNow) _lastWakeUtc = default;
        snapshot = RebaseExpiredClock(snapshot, _lastWakeUtc, clockNow);
        if (_spwLyrics is not null && _pruneLevel < MemoryPruneLevel.DisplayOff)
            snapshot = _spwLyrics.Observe(snapshot);
        snapshot = _sharedLyrics.Observe(snapshot);
        if (snapshot.SpwClock.HasValue && snapshot.Lyrics?.Source != "SPW Lyrics")
            snapshot = snapshot with { SpwClock = null };

        int offset = snapshot.IsConnected && snapshot.Lyrics?.Document is
            { Lines.Count: > 0, SyncType: LyricsSyncType.LineSynced or LyricsSyncType.SyllableSynced or LyricsSyncType.MixedSynced }
            ? LyricTimingPolicy.ResolveEffectiveOffsetTenths(snapshot.LyricTimingKey, snapshot.SourceId, snapshot.SourceName)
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

        // Source changes retire queued controls even if the same provider returns before dispatch.
        // A new song in the same player must still accept repeated Next/Previous clicks.
        if (CurrentSnapshot is not { } previous || previous.IsConnected != snapshot.IsConnected ||
            !string.Equals(previous.SourceId, snapshot.SourceId, StringComparison.OrdinalIgnoreCase))
        {
            _transportSourceVersion++;
            _absoluteTarget = null;
            _ = RetireSourceCommandsAsync();
        }

        // Invalidate before publishing the next recording. Going A → B → A cannot revive A's old command.
        if (!snapshot.CanSeek || CurrentSnapshot is not { } prior || !PanelSeekConfirmation.SameTrack(prior, snapshot))
            _seekRequests.Invalidate();
        _lastSnapshot = snapshot;
        CurrentSnapshot = snapshot;
        Utils.ArtworkLoader.TryGetThumbnailHash(snapshot.Artwork, out var selectedHash);
        Utils.ArtworkLoader.SetCurrentHash(selectedHash);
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

    private static bool IsPlaying(MediaSession session) => ReadPlaying(session) == true;

    private static bool? ReadPlaying(MediaSession session)
    {
        // Never retry a closed wrapper. A transient failure on a live session is different from a pause.
        if (!MediaSessionGuard.IsUsable(session))
        {
            return false;
        }

        try
        {
            return MediaSessionGuard.ReadPlaying(session);
        }
        catch
        {
            return null;
        }
    }
}
