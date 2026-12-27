using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 通过官方组件 <c>foo_beefweb</c>（<c>hyperblast/beefweb</c>，默认 <c>http://127.0.0.1:8880</c>）
/// 为 foobar2000 提供完整 Pro 级适配：实时精确进度、绝对拖动跳转、播放顺序（循环/随机）双向同步、
/// 播放/暂停/切歌控制、内嵌与目录封面以及在线歌词匹配，跨 DUI/CUI/皮肤与最小化到托盘全程可用。
/// 仅在检测到 <c>foobar2000</c> 进程运行时探测本机回环端口；未安装组件或接口关闭时静默退避且不刷日志。
/// Full Pro foobar2000 provider backed by official <c>foo_beefweb</c> (<c>http://127.0.0.1:8880</c>):
/// unlocks sub-second timeline, absolute seeking, bidirectional Playback Order (repeat/shuffle), transport
/// commands, embedded/folder artwork, and synced lyrics across DUI, CUI, custom skins, and tray-minimized states.
/// Probes localhost only while <c>foobar2000</c> is running and backs off silently when the component is absent.
/// </summary>
public sealed class FoobarBeefwebProvider : IControllableMediaSourceProvider, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    internal const string FoobarSourceId = "foobar2000.exe";
    internal const string FoobarProviderKey = "provider:foobar2000-beefweb";
    internal const string DefaultBaseUrl = "http://127.0.0.1:8880";
    internal const string PlayerStateQueryPath = "/api/player?columns=%25title%25,%5B%25artist%25%5D,%5B%25album%25%5D";
    private const string ProcessName = "foobar2000";
    private const string PlaybackOrderOptionId = "playbackOrder";

    private const int ActivePollMilliseconds = 450;
    private const int FallbackActivePollMilliseconds = 750;
    private const int PausedPollMilliseconds = 1_500;
    private const int NotRunningPollMilliseconds = 10_000;
    private const int ApiDisabledBackoffMilliseconds = 10_000;
    private const int IdlePollMilliseconds = 2_500;

    private static readonly HttpClient SharedHttp = new(new HttpClientHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
        { MaxResponseContentBufferSize = 16 * 1024 * 1024, Timeout = TimeSpan.FromMilliseconds(900) };

    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly Func<bool> _isProcessRunning;
    private readonly Func<bool> _hasActiveAudioSession;
    private readonly Func<FoobarWindowState?>? _readWindowFallback;
    private readonly Func<MediaTransportCommand, string?, bool>? _executeCliFallback;
    private readonly Dispatcher _dispatcher;
    private readonly LyricsService _lyricsService;
    private readonly OnlineArtworkService _onlineArtworkService;
    private readonly ProviderArtworkCache _artworkCache = new();
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);

    private readonly object _stateGate = new();
    private long _repeatGeneration;
    private CancellationTokenSource? _cancellation;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private volatile MemoryPruneLevel _pruneLevel;
    private CancellationTokenSource? _lyricsLookup;
    private string? _currentTrackKey;
    private readonly ProviderSnapshotState _snapshots = new();
    private BeefwebPlayerState? _lastState;
    private long _nextBeefwebProbeAt;
    private long _transientStopGraceUntil;
    private int _consecutiveStoppedPolls;
    private string? _lastFallbackExePath;
    private string? _lastFallbackTrackKey;
    private FoobarTimelineState? _lastFallbackTrayClock;
    private double _lastFallbackPosition = -1;
    private DateTimeOffset _lastFallbackAdvanceAt = DateTimeOffset.MinValue;
    private int _version;
    private volatile int _cachedProcessId;
    private volatile bool _hasNativeSmtcSession;
    private volatile bool _beefwebAvailable;
    private volatile bool _isDisposed;
    private volatile int _pollIntervalMilliseconds = ActivePollMilliseconds;

    /// <summary>当 foobar2000 (foo_beefweb) 快照变化时触发。/ Raised when the foobar2000 beefweb snapshot changes.</summary>
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    /// <inheritdoc />
    public string ProviderKey => FoobarProviderKey;

    /// <inheritdoc />
    public string PrimarySourceId => FoobarSourceId;

    /// <inheritdoc />
    public string PruneParticipantName => "foobar-beefweb-source";

    internal int CachedArtworkCount => _artworkCache.Count;

    /// <summary>
    /// 创建 foobar2000 媒体来源提供器（优先 <c>foo_beefweb</c> Pro 接口，无插件且系统 SMTC 未暴露会话时自动降级为只读 DUI 窗口回退）。
    /// Creates the foobar2000 media-source provider (prefers <c>foo_beefweb</c> Pro API, with plugin-free DUI window fallback when SMTC is absent).
    /// </summary>
    public FoobarBeefwebProvider(
        LyricsService lyricsService,
        OnlineArtworkService? onlineArtworkService = null,
        RunningPlayerDiagnosticService? diagnosticService = null)
        : this(
            lyricsService,
            onlineArtworkService ?? new OnlineArtworkService(),
            Application.Current.Dispatcher,
            SharedHttp,
            DefaultBaseUrl,
            isProcessRunning: null,
            hasActiveAudioSession: diagnosticService is null
                ? null
                : () => diagnosticService.HasActiveAudioSession(ProcessName),
            readWindowFallback: FoobarClientTimeline.TryReadWindowState,
            executeCliFallback: FoobarClientTimeline.TrySendCliCommand)
    {
    }

    internal FoobarBeefwebProvider(
        LyricsService lyricsService,
        OnlineArtworkService onlineArtworkService,
        Dispatcher dispatcher,
        HttpClient httpClient,
        string baseUrl = DefaultBaseUrl,
        Func<bool>? isProcessRunning = null,
        Func<bool>? hasActiveAudioSession = null,
        Func<FoobarWindowState?>? readWindowFallback = null,
        Func<MediaTransportCommand, string?, bool>? executeCliFallback = null)
    {
        _lyricsService = lyricsService;
        _onlineArtworkService = onlineArtworkService;
        _dispatcher = dispatcher;
        _http = httpClient;
        _baseUrl = baseUrl.TrimEnd('/');
        _isProcessRunning = isProcessRunning ?? IsFoobarProcessRunning;
        _hasActiveAudioSession = hasActiveAudioSession ?? (() => false);
        _readWindowFallback = readWindowFallback;
        _executeCliFallback = executeCliFallback;
        SettingsManager.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>
    /// 同步系统 SMTC 中是否存在原生 foobar2000 会话：存在时由 SMTC + L2 状态栏时间轴接管，
    /// 避免零插件窗口回退与 SMTC 重复；当 <c>foo_beefweb</c> 在线时仍优先提供完整 Pro 能力。
    /// Tracks whether Windows SMTC exposes a native foobar2000 session so the plugin-free window fallback
    /// yields cleanly whenever SMTC is present while <c>foo_beefweb</c> remains active whenever installed.
    /// </summary>
    internal void UpdateSystemSessionPresence(bool hasNativeSession)
    {
        var previous = _hasNativeSmtcSession;
        _hasNativeSmtcSession = hasNativeSession;
        if (hasNativeSession && !_beefwebAvailable)
        {
            ClearActiveTrack();
        }
        else if (previous != hasNativeSession)
        {
            SignalWake();
        }
    }

    /// <inheritdoc />
    public bool CanHandle(string sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.FoobarIdFragments);

    /// <inheritdoc />
    public void UpdateSessionSnapshot(MediaSnapshot snapshot)
    {
        // foo_beefweb reports complete track metadata, timeline, and playback order directly.
    }

    /// <inheritdoc />
    private bool CanPoll() => !_isDisposed && _pruneLevel < MemoryPruneLevel.DisplayOff &&
        MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);

    public void Start()
    {
        MediaProviderPolling.Start(ref _cancellation, CanPoll, PollAsync);
    }

    /// <inheritdoc />
    public void Prune(MemoryPruneLevel level)
    {
        _pruneLevel = level;
        if (_isDisposed)
        {
            return;
        }

        if (level >= MemoryPruneLevel.Idle)
        {
            _artworkCache.Clear();
            CancelLyricsLookup();
            _lyricsCache.Clear();
        }

        if (level >= MemoryPruneLevel.DisplayOff)
        {
            StopPolling();
            return;
        }

        _pollIntervalMilliseconds = level == MemoryPruneLevel.Idle
            ? IdlePollMilliseconds
            : ActivePollMilliseconds;
        Start();
    }

    /// <inheritdoc />
    void IPanelIdleMemoryPrunable.PruneAfterPanelIdle() => TrimCachesToActiveTrack();

    internal void TrimCachesToActiveTrack()
    {
        if (_isDisposed)
        {
            return;
        }

        var activeKey = _currentTrackKey;
        if (string.IsNullOrEmpty(activeKey) || _snapshots.Current is not { IsConnected: true })
        {
            _artworkCache.Clear();
            _lyricsCache.Clear();
            return;
        }

        _artworkCache.TrimToActive(activeKey);
        _lyricsCache.TryGetValue(activeKey, out _);
        _lyricsCache.TrimToCount(1);
    }

    /// <inheritdoc />
    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested || !CanPoll()) return false;
        if (_isDisposed || !_isProcessRunning())
        {
            return false;
        }

        if (!_beefwebAvailable && _lastState is null && !_hasNativeSmtcSession && _executeCliFallback is not null)
        {
            var dispatched = await Task.Run(() => _executeCliFallback(command, _lastFallbackExePath), cancellationToken)
                .ConfigureAwait(false);
            if (dispatched)
            {
                SignalWake();
            }

            return dispatched;
        }

        var path = command switch
        {
            MediaTransportCommand.Play => "/api/player/play",
            MediaTransportCommand.Pause => "/api/player/pause",
            MediaTransportCommand.TogglePlayPause => "/api/player/play-pause",
            MediaTransportCommand.Previous => "/api/player/previous",
            MediaTransportCommand.Next => "/api/player/next",
            _ => null
        };
        if (path is null)
        {
            return false;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + path);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                if (command is MediaTransportCommand.Next or MediaTransportCommand.Previous)
                {
                    _transientStopGraceUntil = Environment.TickCount64 + 1500;
                }

                SignalWake();
            }

            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default)
    {
        if (!CanPoll() || cancellationToken.IsCancellationRequested || !MediaProviderPolling.SameTrack(_snapshots.Current, snapshot) ||
            !double.IsFinite(positionSeconds) || positionSeconds < 0 || !_isProcessRunning() ||
            (!_beefwebAvailable && _lastState is null) ||
            (stillSelected is not null && !stillSelected()))
        {
            return false;
        }

        var clamped = snapshot.Duration > 0
            ? Math.Clamp(positionSeconds, 0, snapshot.Duration)
            : positionSeconds;
        var payload = string.Format(CultureInfo.InvariantCulture, "{{\"position\":{0:0.###}}}", clamped);
        try
        {
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(_baseUrl + "/api/player", content, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                SignalWake();
            }

            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryCycleRepeatModeAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested || !CanPoll() || !_isProcessRunning() || (!_beefwebAvailable && _lastState is null))
        {
            return false;
        }

        BeefwebPlayerState? state;
        lock (_stateGate) state = _lastState;
        if (state is null || !state.Value.HasPlaybackOrder)
        {
            BeefwebPlayerState? refreshed;
            try { refreshed = await FetchPlayerStateAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
            if (cancellationToken.IsCancellationRequested || !CanPoll()) return false;
            if (refreshed is null || !refreshed.Value.HasPlaybackOrder)
            {
                return false;
            }

            state = refreshed;
            lock (_stateGate) _lastState = state;
        }

        if (!TryResolveNextPlaybackOrderIndex(state.Value, out var nextIndex))
        {
            return false;
        }

        var payload = state.Value.UsesOptionsApi
            ? string.Format(CultureInfo.InvariantCulture, "{{\"options\":[{{\"id\":\"{0}\",\"value\":{1}}}]}}", PlaybackOrderOptionId, nextIndex)
            : string.Format(CultureInfo.InvariantCulture, "{{\"playbackMode\":{0}}}", nextIndex);

        try
        {
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(_baseUrl + "/api/player", content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            // Read back immediately so UI mode glyph/tooltip updates without waiting for the next poll cycle.
            if (await FetchPlayerStateAsync(cancellationToken).ConfigureAwait(false) is { } updated && !updated.IsStopped)
            {
                lock (_stateGate)
                {
                    if (!CanPoll() || cancellationToken.IsCancellationRequested) return false;
                    _repeatGeneration++;
                    PublishState(updated, DateTimeOffset.UtcNow, cancellationToken);
                }
            }

            SignalWake();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void ForceRefreshNow()
    {
        if (!CanPoll())
        {
            return;
        }

        _cachedProcessId = 0;
        _nextBeefwebProbeAt = 0;
        Start();
        SignalWake();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        SettingsManager.SettingsChanged -= OnSettingsChanged;
        CancelLyricsLookup();
        _artworkCache.Clear();
        _lyricsCache.Clear();
        StopPolling();
        _wakeSignal.Dispose();
    }

    internal async Task<bool> PollOnceForTestAsync(CancellationToken token = default)
    {
        if (_isDisposed || !_isProcessRunning())
        {
            _beefwebAvailable = false;
            ClearActiveTrack();
            return false;
        }

        var state = await FetchPlayerStateAsync(token).ConfigureAwait(false);
        if (state is { IsStopped: false } active)
        {
            _beefwebAvailable = true;
            PublishState(active, DateTimeOffset.UtcNow, token);
            return true;
        }

        _beefwebAvailable = state is not null;
        if (!_beefwebAvailable && !_hasNativeSmtcSession && _readWindowFallback is not null)
        {
            var win = _readWindowFallback();
            if (win is not null)
            {
                PublishWindowFallbackState(win, DateTimeOffset.UtcNow, token);
                return true;
            }
        }

        ClearActiveTrack();
        return false;
    }

    private async Task<BeefwebPlayerState?> FetchPlayerStateAsync(CancellationToken token)
    {
        try
        {
            using var response = await _http.GetAsync(_baseUrl + PlayerStateQueryPath, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return TryParsePlayerResponseJson(json, out var state) ? state : null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task PollAsync(CancellationTokenSource cancellation, CancellationToken token)
    {
        try
        {
            await _pollGate.WaitAsync().ConfigureAwait(false);
            while (ReferenceEquals(Volatile.Read(ref _cancellation), cancellation) &&
                   !token.IsCancellationRequested && CanPoll())
            {
                if (!_isProcessRunning())
                {
                    _beefwebAvailable = false;
                    _nextBeefwebProbeAt = 0;
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, NotRunningPollMilliseconds), token).ConfigureAwait(false);
                    continue;
                }

                var generation = Volatile.Read(ref _repeatGeneration);
                var now = Environment.TickCount64;
                var shouldProbeBeefweb = _beefwebAvailable || now >= _nextBeefwebProbeAt;
                BeefwebPlayerState? state = null;
                var apiReachable = _beefwebAvailable;
                if (shouldProbeBeefweb)
                {
                    apiReachable = false;
                    try
                    {
                        using var response = await _http.GetAsync(_baseUrl + PlayerStateQueryPath, token).ConfigureAwait(false);
                        if (response.IsSuccessStatusCode)
                        {
                            apiReachable = true;
                            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                            if (TryParsePlayerResponseJson(json, out var parsed))
                            {
                                state = parsed;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        apiReachable = false;
                    }

                    token.ThrowIfCancellationRequested();
                    _beefwebAvailable = apiReachable;
                    _nextBeefwebProbeAt = apiReachable
                        ? 0
                        : Environment.TickCount64 + ApiDisabledBackoffMilliseconds;
                }

                token.ThrowIfCancellationRequested();
                if (!apiReachable)
                {
                    if (_hasNativeSmtcSession || _readWindowFallback is null)
                    {
                        ClearActiveTrack();
                        await WaitNextPollAsync(ApiDisabledBackoffMilliseconds, token).ConfigureAwait(false);
                        continue;
                    }

                    var windowState = await FoobarClientTimeline.ReadBoundedAsync(_readWindowFallback, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (windowState is not null)
                    {
                        var playing = PublishWindowFallbackState(windowState, DateTimeOffset.UtcNow, token);
                        var delay = playing
                            ? ScalePollDelay(Math.Max(_pollIntervalMilliseconds, FallbackActivePollMilliseconds))
                            : Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds);
                        await WaitNextPollAsync(delay, token).ConfigureAwait(false);
                        continue;
                    }

                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds), token).ConfigureAwait(false);
                    continue;
                }

                if (state is { IsStopped: false } active)
                {
                    _consecutiveStoppedPolls = 0;
                    _transientStopGraceUntil = 0;
                    lock (_stateGate)
                    {
                        if (generation != _repeatGeneration || token.IsCancellationRequested) continue;
                        PublishState(active, DateTimeOffset.UtcNow, token);
                    }
                    var delay = active.IsPlaying
                        ? ScalePollDelay(_pollIntervalMilliseconds)
                        : Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds);
                    await WaitNextPollAsync(delay, token).ConfigureAwait(false);
                }
                else
                {
                    // foo_beefweb briefly reports "stopped" for ~100ms while switching tracks on Next/Previous;
                    // hold the current snapshot across one fast retry so Melos does not flicker to another player.
                    var inSkipGrace = _snapshots.Current is { IsConnected: true } &&
                                      (Environment.TickCount64 < _transientStopGraceUntil || _consecutiveStoppedPolls == 0);
                    _consecutiveStoppedPolls++;
                    if (inSkipGrace)
                    {
                        await WaitNextPollAsync(250, token).ConfigureAwait(false);
                        continue;
                    }

                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds), token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (_isDisposed || token.IsCancellationRequested)
        {
        }
        finally
        {
            _pollGate.Release();
            Interlocked.CompareExchange(ref _cancellation, null, cancellation);
            cancellation.Dispose();
        }
    }

    private static int ScalePollDelay(int baseMilliseconds)
    {
        double multiplier = Math.Max(1.0, HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier);
        return Math.Max(baseMilliseconds, (int)Math.Round(baseMilliseconds * multiplier));
    }

    private void ClearActiveTrack()
    {
        _lastState = null;
        _lastFallbackTrackKey = null;
        _lastFallbackTrayClock = null;
        _lastFallbackPosition = -1;
        _lastFallbackAdvanceAt = DateTimeOffset.MinValue;
        _artworkCache.Clear();
        _lyricsCache.Clear();
        if (_currentTrackKey is not null || _snapshots.Current is not null)
        {
            _currentTrackKey = null;
            CancelLyricsLookup();
            PublishSnapshot(null);
        }
    }

    private bool PublishWindowFallbackState(FoobarWindowState windowState, DateTimeOffset sampledAt, CancellationToken token)
    {
        _lastState = null;
        _lastFallbackExePath = windowState.ExecutablePath;
        var trackKey = $"win\u001f{windowState.Title}\u001f{windowState.Artist}\u001f{windowState.Album}\u001f{Math.Round(windowState.Duration)}";
        var sameTrack = string.Equals(_lastFallbackTrackKey, trackKey, StringComparison.Ordinal);
        if (sameTrack && windowState.Duration > 0 && windowState.Position > _lastFallbackPosition + 0.25)
        {
            _lastFallbackAdvanceAt = sampledAt;
        }
        else if (!sameTrack)
        {
            _lastFallbackAdvanceAt = DateTimeOffset.MinValue;
        }

        _lastFallbackTrackKey = trackKey;
        _lastFallbackPosition = windowState.Position;

        var audioActive = _hasActiveAudioSession();
        var clockRecentlyAdvanced = !audioActive && sampledAt >= _lastFallbackAdvanceAt && (sampledAt - _lastFallbackAdvanceAt) <= TimeSpan.FromSeconds(2.5);
        var isPlaying = audioActive || clockRecentlyAdvanced;

        // A hidden skin may keep reporting the same second while playback continues.
        // Reuse the SMTC supplement's clock rules only within this song and owner.
        var trayClock = windowState.TrayClock;
        if (sameTrack && isPlaying && trayClock is not null && _lastFallbackTrayClock is { } previous)
            trayClock = FoobarClientTimeline.ResolveTrayClock(previous, trayClock, true) ?? trayClock;
        _lastFallbackTrayClock = isPlaying ? trayClock : null;

        if (!string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
        {
            _currentTrackKey = trackKey;
            _version++;
            CancelLyricsLookup();
        }

        var version = _version;
        var artwork = _artworkCache.Select(trackKey);
        var hasCachedLyrics = _lyricsCache.TryGetValue(trackKey, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null)
        {
            lyrics = _snapshots.Current?.Lyrics;
        }

        var snapshot = new MediaSnapshot(
            IsConnected: true,
            IsPlaying: isPlaying,
            CanPlayPause: true,
            CanSkipPrevious: true,
            CanSkipNext: true,
            Title: windowState.Title,
            Artist: windowState.Artist,
            SourceId: FoobarSourceId,
            SourceName: MediaSourceNameFormatter.GetDisplayName(FoobarSourceId, Translations.Get("Service.MediaSource.Unknown")),
            Artwork: artwork,
            Lyrics: lyrics,
            Position: windowState.Position,
            Duration: windowState.Duration,
            CanSeek: false,
            CanChangeRepeat: false,
            RepeatMode: MediaRepeatMode.Unavailable,
            PlaybackRate: 1,
            TimelineUpdatedAt: trayClock?.UpdatedAt ?? sampledAt)
        { LyricsAlbum = windowState.Album, NormalizeLyricsMetadata = true };

        PublishSnapshot(snapshot);

        var enrichmentState = new BeefwebPlayerState(
            IsPlaying: isPlaying,
            IsStopped: false,
            Title: windowState.Title,
            Artist: windowState.Artist,
            Album: windowState.Album,
            PlaylistId: string.Empty,
            ItemIndex: -1,
            PositionSeconds: windowState.Position,
            DurationSeconds: windowState.Duration,
            HasPlaybackOrder: false,
            UsesOptionsApi: false,
            PlaybackOrderIndex: -1,
            PlaybackOrderNames: Array.Empty<string>(),
            RepeatMode: MediaRepeatMode.Unavailable);

        if (artwork is null && _artworkCache.TryBeginLoad(trackKey, token, out var artworkToken))
        {
            _ = LoadArtworkAsync(trackKey, enrichmentState, version, fetchFromBeefweb: false, artworkToken);
        }

        if (!hasCachedLyrics && !string.IsNullOrWhiteSpace(windowState.Title))
        {
            CancellationTokenSource? lookup = null;
            lock (_lookupGate)
            {
                if (_lyricsLookup is null && !_isDisposed)
                {
                    lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
                    _lyricsLookup = lookup;
                }
            }

            if (lookup is not null)
            {
                _ = LoadLyricsAsync(trackKey, enrichmentState, lookup);
            }
        }

        return isPlaying;
    }

    private void PublishState(BeefwebPlayerState state, DateTimeOffset sampledAt, CancellationToken token)
    {
        _lastState = state;
        _lastFallbackTrayClock = null;
        var trackKey = $"{state.PlaylistId}\u001f{state.ItemIndex}\u001f{state.Title}\u001f{state.Artist}\u001f{state.Album}\u001f{Math.Round(state.DurationSeconds)}";
        if (!string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
        {
            _currentTrackKey = trackKey;
            _version++;
            CancelLyricsLookup();
        }

        var version = _version;
        var artwork = _artworkCache.Select(trackKey);
        var hasCachedLyrics = _lyricsCache.TryGetValue(trackKey, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null)
        {
            lyrics = _snapshots.Current?.Lyrics;
        }

        var repeatMode = state.HasPlaybackOrder ? state.RepeatMode : MediaRepeatMode.Unavailable;
        var canChangeRepeat = state.HasPlaybackOrder && repeatMode != MediaRepeatMode.Unavailable;

        var snapshot = new MediaSnapshot(
            IsConnected: true,
            IsPlaying: state.IsPlaying,
            CanPlayPause: true,
            CanSkipPrevious: true,
            CanSkipNext: true,
            Title: state.Title,
            Artist: state.Artist,
            SourceId: FoobarSourceId,
            SourceName: MediaSourceNameFormatter.GetDisplayName(FoobarSourceId, Translations.Get("Service.MediaSource.Unknown")),
            Artwork: artwork,
            Lyrics: lyrics,
            Position: state.PositionSeconds,
            Duration: state.DurationSeconds,
            CanSeek: state.DurationSeconds > 0,
            CanChangeRepeat: canChangeRepeat,
            RepeatMode: repeatMode,
            PlaybackRate: 1,
            TimelineUpdatedAt: sampledAt)
        { LyricsAlbum = state.Album, NormalizeLyricsMetadata = true };

        PublishSnapshot(snapshot);

        if (artwork is null && _artworkCache.TryBeginLoad(trackKey, token, out var artworkToken))
        {
            _ = LoadArtworkAsync(trackKey, state, version, fetchFromBeefweb: true, artworkToken);
        }

        if (!hasCachedLyrics && !string.IsNullOrWhiteSpace(state.Title))
        {
            CancellationTokenSource? lookup = null;
            lock (_lookupGate)
            {
                if (_lyricsLookup is null && !_isDisposed)
                {
                    lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
                    _lyricsLookup = lookup;
                }
            }

            if (lookup is not null)
            {
                _ = LoadLyricsAsync(trackKey, state, lookup);
            }
        }
    }

    private async Task LoadArtworkAsync(string trackKey, BeefwebPlayerState state, int version, bool fetchFromBeefweb, CancellationToken token)
    {
        try
        {
            ImageSource? image = fetchFromBeefweb
                ? await TryFetchBeefwebArtworkAsync(state, token).ConfigureAwait(false)
                : null;
            if (image is null && !string.IsNullOrWhiteSpace(state.Title))
            {
                var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(state.Title, state.Artist, FoobarSourceId, state.Album);
                var lookupTitle = string.IsNullOrWhiteSpace(normalized.Title) ? state.Title : normalized.Title;
                image = await _onlineArtworkService.GetArtworkForSourceAsync(PrimarySourceId, lookupTitle, normalized.Artist, state.Album, token).ConfigureAwait(false);
            }

            var current = _snapshots.Current;
            if (!token.IsCancellationRequested && !_isDisposed && version == _version &&
                string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
            {
                if (_artworkCache.Record(trackKey, image) && image is not null && current is not null)
                {
                    PublishSnapshot(current with { Artwork = image }, current);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested && !_isDisposed && version == _version &&
                string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
            {
                _artworkCache.Record(trackKey, null);
            }
        }
        finally
        {
            _artworkCache.EndLoad(trackKey);
        }
    }

    private async Task<ImageSource?> TryFetchBeefwebArtworkAsync(BeefwebPlayerState state, CancellationToken token)
    {
        var path = !string.IsNullOrWhiteSpace(state.PlaylistId) && state.ItemIndex >= 0
            ? $"/api/artwork/{Uri.EscapeDataString(state.PlaylistId)}/{state.ItemIndex}"
            : "/api/artwork/current";
        try
        {
            using var response = await _http.GetAsync(_baseUrl + path, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            return ArtworkLoader.DecodeThumbnailBytes(bytes, ArtworkLoader.ResolveDecodePixelWidth(), updateCurrentHash: false, token).Image;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task LoadLyricsAsync(string trackKey, BeefwebPlayerState state, CancellationTokenSource lookup)
    {
        bool IsCurrentLookup()
        {
            lock (_lookupGate)
            {
                return !_isDisposed && ReferenceEquals(lookup, _lyricsLookup) && !lookup.IsCancellationRequested &&
                       string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal);
            }
        }

        void ShowLyrics(LyricsResult? result)
        {
            if (_snapshots.Current is { } current && IsCurrentLookup() && !ReferenceEquals(result, current.Lyrics))
            {
                PublishSnapshot(current with { Lyrics = result }, current);
            }
        }

        LyricsCache.Binding? binding = null;
        try
        {
            var settings = SettingsManager.Current;
            var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(state.Title, state.Artist, FoobarSourceId, state.Album);
            var lookupTitle = string.IsNullOrWhiteSpace(normalized.Title) ? state.Title : normalized.Title;
            var request = new LyricsRequest(
                lookupTitle,
                normalized.Artist,
                state.Album,
                state.DurationSeconds > 0 ? state.DurationSeconds : null,
                NetEaseSongId: null,
                MatchStrictness: settings.LyricsMatchStrictness,
                FilterInfoLines: settings.LyricsInfoLineFilterEnabled,
                SourceAppId: FoobarSourceId,
                ArtistSeparators: settings.LyricsArtistSeparators.Separators);

            binding = new LyricsCache.Binding(request);
            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, ShowLyrics).ConfigureAwait(false);
            if (!IsCurrentLookup())
            {
                return;
            }

            _lyricsCache.Set(trackKey, result, binding);
            if (result is not null)
            {
                ShowLyrics(result);
            }
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        catch
        {
            if (binding is not null && IsCurrentLookup())
            {
                _lyricsCache.Set(trackKey, _snapshots.Current?.Lyrics, binding);
            }
        }
        finally
        {
            lock (_lookupGate)
            {
                if (ReferenceEquals(lookup, _lyricsLookup))
                {
                    _lyricsLookup = null;
                }
            }

            lookup.Dispose();
        }
    }

    private void SignalWake()
    {
        try
        {
            if (!_isDisposed && _wakeSignal.CurrentCount == 0)
            {
                _wakeSignal.Release();
            }
        }
        catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
        {
        }
    }

    private async Task WaitNextPollAsync(int milliseconds, CancellationToken token)
    {
        try
        {
            await _wakeSignal.WaitAsync(milliseconds, token).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void StopPolling()
    {
        MediaProviderPolling.Stop(ref _cancellation);
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.SongLyricsChoices))
        {
            if (_lyricsCache.ConsumeChoiceChangeFor(_snapshots.Current))
            {
                CancelLyricsLookup();
                SignalWake();
            }
            return;
        }

        if (e.PropertyName == nameof(AppSettings.SmtcSourceFilter) ||
            e.ResetScope is SettingsResetScope.ExtraFeatures or SettingsResetScope.All)
        {
            if (!MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter))
            {
                StopPolling();
                ClearActiveTrack();
                return;
            }
            ForceRefreshNow();
        }

        if (!LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))
        {
            return;
        }

        CancelLyricsLookup();
        _lyricsCache.Clear();
        SignalWake();
    }

    private void CancelLyricsLookup()
    {
        CancellationTokenSource? previous;
        lock (_lookupGate)
        {
            previous = _lyricsLookup;
            _lyricsLookup = null;
        }

        if (previous is null)
        {
            return;
        }

        try
        {
            previous.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void PublishSnapshot(MediaSnapshot? snapshot, MediaSnapshot? expected = null)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted || !_snapshots.TryCommit(snapshot, expected))
            return;

        void Notify()
        {
            if (!_isDisposed && ReferenceEquals(_snapshots.Current, snapshot))
                SnapshotChanged?.Invoke(this, snapshot);
        }

        if (_dispatcher.CheckAccess())
            Notify();
        else
            _dispatcher.BeginInvoke(Notify, DispatcherPriority.Background);
    }

    private bool IsFoobarProcessRunning()
    {
        var cachedPid = _cachedProcessId;
        if (cachedPid > 0)
        {
            try
            {
                if (PlayerWindowAccess.MatchesProcess(cachedPid, ProcessName))
                {
                    return true;
                }
            }
            catch
            {
            }

            _cachedProcessId = 0;
        }

        // 快速路径：先做微秒级 Win32 窗口类探测（DUI / CUI 即使最小化到托盘也保留顶层 HWND），避免每 10 秒全系统扫描进程表。
        // Fast path: probe DUI / CUI top-level window classes first (~5 us, works even when tray-hidden) to avoid 10s full-OS process scans.
        var window = NativeMethods.FindWindow(FoobarClientTimeline.DefaultUiWindowClass, null);
        if (window == IntPtr.Zero)
        {
            window = NativeMethods.FindWindow(FoobarClientTimeline.ColumnsUiWindowClass, null);
        }

        if (window != IntPtr.Zero &&
            NativeMethods.GetWindowThreadProcessId(window, out var windowPid) != 0 &&
            windowPid > 0)
        {
            var pid = unchecked((int)windowPid);
            try
            {
                if (PlayerWindowAccess.MatchesProcess(pid, ProcessName))
                {
                    _cachedProcessId = pid;
                    return true;
                }
            }
            catch
            {
            }
        }

        // 若既未发现标准 foobar2000 窗口，当前系统 SMTC 也未检测到 foobar2000 会话，则直接判定未运行，跳过 Process.GetProcessesByName。
        // Skip Process.GetProcessesByName altogether unless SMTC indicates a custom-skin foobar2000 session is active.
        if (!_hasNativeSmtcSession)
        {
            return false;
        }

        var processes = Process.GetProcessesByName(ProcessName);
        var discoveredPid = 0;
        try
        {
            foreach (var process in processes)
            {
                if (discoveredPid == 0)
                {
                    try
                    {
                        if (PlayerWindowAccess.MatchesProcess(process.Id, ProcessName))
                        {
                            discoveredPid = process.Id;
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        _cachedProcessId = discoveredPid;
        return discoveredPid > 0;
    }

    /// <summary>
    /// 解析 <c>foo_beefweb</c> <c>GET /api/player</c>（或 <c>/api/query?player=true</c>）返回的 JSON 载荷。
    /// Parses the JSON payload returned by <c>foo_beefweb</c>'s <c>GET /api/player</c> (or <c>/api/query?player=true</c>).
    /// </summary>
    internal static bool TryParsePlayerResponseJson(string json, out BeefwebPlayerState state)
    {
        state = default;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("player", out var player) ||
                player.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var playbackState = TryGetString(player, "playbackState") ?? string.Empty;
            var isPlaying = string.Equals(playbackState, "playing", StringComparison.OrdinalIgnoreCase);
            var isPaused = string.Equals(playbackState, "paused", StringComparison.OrdinalIgnoreCase);
            var isStopped = !isPlaying && !isPaused;

            var title = string.Empty;
            var artist = string.Empty;
            var album = string.Empty;
            var playlistId = string.Empty;
            var itemIndex = -1;
            var position = 0d;
            var duration = 0d;

            if (player.TryGetProperty("activeItem", out var activeItem) && activeItem.ValueKind == JsonValueKind.Object)
            {
                playlistId = TryGetString(activeItem, "playlistId") ?? string.Empty;
                itemIndex = TryGetInt(activeItem, "index", -1);
                position = TryGetDouble(activeItem, "position");
                duration = TryGetDouble(activeItem, "duration");
                if (activeItem.TryGetProperty("columns", out var columns) && columns.ValueKind == JsonValueKind.Array)
                {
                    var values = new List<string>(3);
                    foreach (var col in columns.EnumerateArray())
                    {
                        values.Add(col.ValueKind == JsonValueKind.String ? col.GetString()?.Trim() ?? string.Empty : string.Empty);
                    }

                    if (values.Count > 0) title = values[0];
                    if (values.Count > 1) artist = SanitizeMissingTagPlaceholder(values[1]);
                    if (values.Count > 2) album = SanitizeMissingTagPlaceholder(values[2]);
                }
            }

            if (!isStopped && string.IsNullOrWhiteSpace(title))
            {
                return false;
            }

            var safeDuration = double.IsFinite(duration) && duration > 0 ? duration : 0;
            var safePosition = double.IsFinite(position) && position >= 0
                ? (safeDuration > 0 ? Math.Clamp(position, 0, safeDuration) : position)
                : 0;

            var (hasOrder, usesOptionsApi, orderIndex, orderNames) = ReadPlaybackOrder(player);
            var repeatMode = hasOrder
                ? MapPlaybackOrderToRepeatMode(orderNames, orderIndex)
                : MediaRepeatMode.Unavailable;

            state = new BeefwebPlayerState(
                Title: title,
                Artist: artist,
                Album: album,
                PlaylistId: playlistId,
                ItemIndex: itemIndex,
                PositionSeconds: safePosition,
                DurationSeconds: safeDuration,
                IsPlaying: isPlaying,
                IsStopped: isStopped,
                HasPlaybackOrder: hasOrder,
                UsesOptionsApi: usesOptionsApi,
                PlaybackOrderIndex: orderIndex,
                PlaybackOrderNames: orderNames,
                RepeatMode: repeatMode);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static MediaRepeatMode MapPlaybackOrderToRepeatMode(IReadOnlyList<string> orderNames, int index)
    {
        if (orderNames.Count == 0 || index < 0 || index >= orderNames.Count)
        {
            return MediaRepeatMode.Unavailable;
        }

        var name = orderNames[index].Trim().ToLowerInvariant();
        if (name.Contains("shuffle") || name.Contains("random") || name.Contains("随机") ||
            name.Contains("隨機") || name.Contains("乱序") || name.Contains("亂序"))
            return MediaRepeatMode.Shuffle;
        if (name.Contains("单曲") || name.Contains("單曲") || name.Contains("repeat") && name.Contains("track"))
            return MediaRepeatMode.One;
        if (name.Contains("repeat") || name.Contains("循环") || name.Contains("循環") ||
            name.Contains("重复") || name.Contains("重複"))
            return MediaRepeatMode.All;
        if (name.Contains("default") || name.Contains("默认") || name.Contains("預設") ||
            name.Contains("顺序") || name.Contains("順序")) return MediaRepeatMode.Off;
        return MediaRepeatMode.Unavailable;
    }

    internal static bool TryResolveNextPlaybackOrderIndex(BeefwebPlayerState state, out int targetIndex)
    {
        targetIndex = -1;
        var names = state.PlaybackOrderNames;
        if (!state.HasPlaybackOrder || names.Length < 2)
        {
            return false;
        }

        int Find(MediaRepeatMode mode) => Array.FindIndex(names, n =>
            MapPlaybackOrderToRepeatMode([n], 0) == mode);
        var defaultIdx = Find(MediaRepeatMode.Off);
        var repeatPlaylistIdx = Find(MediaRepeatMode.All);
        var repeatTrackIdx = Find(MediaRepeatMode.One);
        var shuffleIdx = FindOrderIndex(names, n => n.Contains("shuffle", StringComparison.OrdinalIgnoreCase) &&
            n.Contains("track", StringComparison.OrdinalIgnoreCase));
        if (shuffleIdx < 0) shuffleIdx = Find(MediaRepeatMode.Shuffle);
        if (state.RepeatMode == MediaRepeatMode.Unavailable) return false;

        int[] cycle = state.RepeatMode switch
        {
            MediaRepeatMode.Off => [repeatPlaylistIdx, repeatTrackIdx, shuffleIdx, defaultIdx],
            MediaRepeatMode.All => [repeatTrackIdx, shuffleIdx, defaultIdx, repeatPlaylistIdx],
            MediaRepeatMode.One => [shuffleIdx, defaultIdx, repeatPlaylistIdx, repeatTrackIdx],
            MediaRepeatMode.Shuffle => [defaultIdx, repeatPlaylistIdx, repeatTrackIdx, shuffleIdx],
            _ => [repeatPlaylistIdx, repeatTrackIdx, shuffleIdx, defaultIdx]
        };

        foreach (var candidate in cycle)
        {
            if (candidate >= 0 && candidate != state.PlaybackOrderIndex)
            {
                targetIndex = candidate;
                return true;
            }
        }

        return false;
    }

    private static int FindOrderIndex(IReadOnlyList<string> names, Func<string, bool> predicate)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (predicate(names[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static (bool HasOrder, bool UsesOptionsApi, int Index, string[] Names) ReadPlaybackOrder(JsonElement player)
    {
        // Prefer modern beefweb options[] API (id == "playbackOrder") when present.
        if (player.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            foreach (var option in options.EnumerateArray())
            {
                if (option.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = TryGetString(option, "id");
                if (!string.Equals(id, PlaybackOrderOptionId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = TryGetInt(option, "value", -1);
                var names = ReadStringArray(option, "enumNames");
                if (value >= 0 && names.Length > 0 && value < names.Length)
                {
                    return (true, true, value, names);
                }
            }
        }

        // Fallback to legacy playbackMode / playbackModes fields for older foo_beefweb versions.
        var legacyMode = TryGetInt(player, "playbackMode", -1);
        var legacyNames = ReadStringArray(player, "playbackModes");
        if (legacyMode >= 0 && legacyNames.Length > 0 && legacyMode < legacyNames.Length)
        {
            return (true, false, legacyMode, legacyNames);
        }

        return (false, false, -1, Array.Empty<string>());
    }

    private static string SanitizeMissingTagPlaceholder(string value) =>
        string.Equals(value, "?", StringComparison.Ordinal) ? string.Empty : value;

    private static string[] ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var result = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                result.Add(item.GetString() ?? string.Empty);
            }
        }

        return result.ToArray();
    }

    private static string? TryGetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int TryGetInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var value)
            ? value
            : fallback;

    private static double TryGetDouble(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var prop))
        {
            return 0;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var value))
        {
            return value;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return 0;
    }

    internal readonly record struct BeefwebPlayerState(
        string Title,
        string Artist,
        string Album,
        string PlaylistId,
        int ItemIndex,
        double PositionSeconds,
        double DurationSeconds,
        bool IsPlaying,
        bool IsStopped,
        bool HasPlaybackOrder,
        bool UsesOptionsApi,
        int PlaybackOrderIndex,
        string[] PlaybackOrderNames,
        MediaRepeatMode RepeatMode);
}
