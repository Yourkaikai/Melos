using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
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
/// 通过洛雪音乐（<c>lx-music-desktop</c> v2.7+）官方本地开放 API（默认 <c>127.0.0.1:23330</c>）
/// 读取精确播放进度、曲目元数据、封面与内置歌词，并支持播放控制与进度跳转。
/// 仅在检测到 <c>lx-music-desktop</c> 进程运行时才请求本地回环端口，未开启 API 时自动退避且不刷日志。
/// Reads playback state, timeline, metadata, artwork, and lyrics from LX Music Desktop's official local OpenAPI
/// (default <c>127.0.0.1:23330</c>, v2.7+), supporting transport commands and seeking.
/// Probes localhost only while <c>lx-music-desktop</c> is running and backs off silently when OpenAPI is disabled.
/// </summary>
public sealed class LxMusicMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    internal const string LxMusicSourceId = "lx-music-desktop.exe";
    internal const string LxMusicProviderKey = "provider:lx-music-desktop";
    internal const string DefaultBaseUrl = "http://127.0.0.1:23330";
    private const string ProcessName = "lx-music-desktop";

    private const int ActivePollMilliseconds = 450;
    private const int PausedPollMilliseconds = 1_500;
    private const int NotRunningPollMilliseconds = 10_000;
    private const int ApiDisabledBackoffMilliseconds = 10_000;
    private const int IdlePollMilliseconds = 2_500;
    private const int ArtworkCacheCapacity = 4;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(900) };

    private readonly Dispatcher _dispatcher;
    private readonly LyricsService _lyricsService;
    private readonly OnlineArtworkService _onlineArtworkService;
    private readonly object _artworkCacheGate = new();
    private LruCache<string, ImageSource?>? _artworkCache;
    private readonly ConcurrentDictionary<string, byte> _pendingArtwork = new(StringComparer.Ordinal);
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);

    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _lyricsLookup;
    private string? _currentTrackKey;
    private MediaSnapshot? _currentSnapshot;
    private string? _lastLiveLyricKey;
    private LyricsResult? _lastLiveLyricResult;
    private bool _hasReportedAvailability;
    private readonly Dictionary<int, long> _nonLxChromiumPids = [];
    private int _version;
    private volatile int _cachedProcessId;
    private volatile bool _isDisposed;
    private volatile int _pollIntervalMilliseconds = ActivePollMilliseconds;

    /// <summary>当洛雪音乐快照变化时触发。/ Raised when the LX Music snapshot changes.</summary>
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    /// <inheritdoc />
    public string ProviderKey => LxMusicProviderKey;

    /// <inheritdoc />
    public string PrimarySourceId => LxMusicSourceId;

    /// <inheritdoc />
    public string PruneParticipantName => "lxmusic-source";

    internal int CachedArtworkCount
    {
        get
        {
            lock (_artworkCacheGate)
            {
                return _artworkCache?.Count ?? 0;
            }
        }
    }

    /// <summary>
    /// 创建洛雪音乐官方开放 API 媒体来源提供器。
    /// Creates the LX Music official OpenAPI media-source provider.
    /// </summary>
    public LxMusicMediaProvider(LyricsService lyricsService, OnlineArtworkService? onlineArtworkService = null)
        : this(lyricsService, onlineArtworkService ?? new OnlineArtworkService(), Application.Current.Dispatcher)
    {
    }

    internal LxMusicMediaProvider(LyricsService lyricsService, OnlineArtworkService onlineArtworkService, Dispatcher dispatcher)
    {
        _lyricsService = lyricsService;
        _onlineArtworkService = onlineArtworkService;
        _dispatcher = dispatcher;
        SettingsManager.SettingsChanged += OnSettingsChanged;
    }

    /// <inheritdoc />
    public bool CanHandle(string sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.LxMusicIdFragments);

    /// <inheritdoc />
    public void UpdateSessionSnapshot(MediaSnapshot snapshot)
    {
        // LX Music OpenAPI reports complete track identity and timeline directly.
    }

    /// <inheritdoc />
    public void Start()
    {
        if (_isDisposed || _cancellation is not null)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        _ = Task.Run(() => PollAsync(cancellation, cancellation.Token), CancellationToken.None);
    }

    /// <inheritdoc />
    public void Prune(MemoryPruneLevel level)
    {
        if (_isDisposed)
        {
            return;
        }

        if (level >= MemoryPruneLevel.Idle)
        {
            ClearArtworkCache();
            CancelLyricsLookup();
            _lyricsCache.Clear();
            _lastLiveLyricKey = null;
            _lastLiveLyricResult = null;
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
        if (string.IsNullOrEmpty(activeKey) || _currentSnapshot is not { IsConnected: true })
        {
            ClearArtworkCache();
            _lyricsCache.Clear();
            _lastLiveLyricKey = null;
            _lastLiveLyricResult = null;
            return;
        }

        TrimArtworkCache(activeKey);
        _lyricsCache.TryGetValue(activeKey, out _);
        _lyricsCache.TrimToCount(1);
    }

    /// <inheritdoc />
    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        var currentPlaying = _currentSnapshot?.IsPlaying == true;
        var path = command switch
        {
            MediaTransportCommand.Play => "/play",
            MediaTransportCommand.Pause => "/pause",
            MediaTransportCommand.TogglePlayPause => currentPlaying ? "/pause" : "/play",
            MediaTransportCommand.Previous => "/skip-prev",
            MediaTransportCommand.Next => "/skip-next",
            _ => null
        };
        if (path is null || !IsProcessRunning())
        {
            return false;
        }

        try
        {
            using var response = await Http.GetAsync(DefaultBaseUrl + path, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                SignalWake();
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
        if (!double.IsFinite(positionSeconds) || positionSeconds < 0 || !IsProcessRunning() ||
            (stillSelected is not null && !stillSelected()))
        {
            return false;
        }

        var clamped = snapshot.Duration > 0
            ? Math.Clamp(positionSeconds, 0, snapshot.Duration)
            : positionSeconds;
        var query = string.Format(CultureInfo.InvariantCulture, "{0}/seek?offset={1:0.###}", DefaultBaseUrl, clamped);
        try
        {
            using var response = await Http.GetAsync(query, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                SignalWake();
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void ForceRefreshNow()
    {
        if (_isDisposed)
        {
            return;
        }

        _cachedProcessId = 0;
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
        ClearArtworkCache();
        _lyricsCache.Clear();
        _cancellation?.Cancel();
        _cancellation = null;
        _wakeSignal.Dispose();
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
        var cancellation = _cancellation;
        _cancellation = null;
        cancellation?.Cancel();
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (!LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))
        {
            return;
        }

        CancelLyricsLookup();
        _lyricsCache.Clear();
    }

    private async Task PollAsync(CancellationTokenSource cancellation, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!IsProcessRunning())
                {
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, NotRunningPollMilliseconds), token).ConfigureAwait(false);
                    continue;
                }

                string? json = null;
                var apiReachable = false;
                try
                {
                    using var response = await Http.GetAsync(
                        DefaultBaseUrl + "/status?filter=status,name,singer,albumName,duration,progress,playbackRate,picUrl,lyricLineText,lyricLineAllText",
                        token).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        apiReachable = true;
                        json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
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

                if (!apiReachable)
                {
                    ClearActiveTrack();
                    await WaitNextPollAsync(ApiDisabledBackoffMilliseconds, token).ConfigureAwait(false);
                    continue;
                }

                if (json is not null && TryParseStatusJson(json, out var status) && !status.IsStopped)
                {
                    PublishStatus(status, DateTimeOffset.UtcNow, token);
                    var delay = status.IsPlaying
                        ? ScalePollDelay(_pollIntervalMilliseconds)
                        : Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds);
                    await WaitNextPollAsync(delay, token).ConfigureAwait(false);
                }
                else
                {
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds), token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(_cancellation, cancellation))
            {
                _cancellation = null;
            }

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
        ClearArtworkCache();
        _lyricsCache.Clear();
        _lastLiveLyricKey = null;
        _lastLiveLyricResult = null;
        if (_currentTrackKey is not null || _currentSnapshot is not null)
        {
            _currentTrackKey = null;
            CancelLyricsLookup();
            PublishSnapshot(null);
        }
    }

    private bool TryGetCachedArtwork(string key, out ImageSource? artwork)
    {
        lock (_artworkCacheGate)
        {
            if (_artworkCache is not null && _artworkCache.TryGetValue(key, out artwork))
            {
                return true;
            }
        }

        artwork = null;
        return false;
    }

    private void SetCachedArtwork(string key, ImageSource? artwork)
    {
        if (_isDisposed)
        {
            return;
        }

        lock (_artworkCacheGate)
        {
            (_artworkCache ??= new LruCache<string, ImageSource?>(ArtworkCacheCapacity)).Set(key, artwork);
        }
    }

    private void ClearArtworkCache()
    {
        lock (_artworkCacheGate)
        {
            _artworkCache?.Clear();
            _artworkCache = null;
        }
    }

    private void TrimArtworkCache(string activeKey)
    {
        lock (_artworkCacheGate)
        {
            if (_artworkCache is null)
            {
                return;
            }

            if (_artworkCache.TryGetValue(activeKey, out _))
            {
                _artworkCache.TrimToCount(1);
            }
            else
            {
                _artworkCache.Clear();
                _artworkCache = null;
            }
        }
    }

    private void PublishStatus(LxMusicStatus status, DateTimeOffset sampledAt, CancellationToken token)
    {
        var trackKey = $"{status.Name}\u001f{status.Singer}\u001f{status.AlbumName}\u001f{Math.Round(status.DurationSeconds)}";
        if (!string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
        {
            _currentTrackKey = trackKey;
            _version++;
            CancelLyricsLookup();
        }

        var version = _version;
        var hasCachedArtwork = TryGetCachedArtwork(trackKey, out var artwork);
        var hasCachedLyrics = _lyricsCache.TryGetValue(trackKey, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null)
        {
            lyrics = _currentSnapshot?.Lyrics;
        }

        if (lyrics is null && !string.IsNullOrWhiteSpace(status.LyricLineText))
        {
            lyrics = BuildLiveLyricsFallback(trackKey, status);
        }

        var snapshot = new MediaSnapshot(
            IsConnected: true,
            IsPlaying: status.IsPlaying,
            CanPlayPause: true,
            CanSkipPrevious: true,
            CanSkipNext: true,
            Title: status.Name,
            Artist: status.Singer,
            SourceId: LxMusicSourceId,
            SourceName: MediaSourceNameFormatter.GetDisplayName(LxMusicSourceId, Translations.Get("Service.MediaSource.Unknown")),
            Artwork: artwork,
            Lyrics: lyrics,
            Position: status.ProgressSeconds,
            Duration: status.DurationSeconds,
            CanSeek: status.DurationSeconds > 0,
            CanChangeRepeat: false,
            RepeatMode: MediaRepeatMode.Unavailable,
            PlaybackRate: status.PlaybackRate > 0 ? status.PlaybackRate : 1,
            TimelineUpdatedAt: sampledAt);

        PublishSnapshot(snapshot);

        if (!hasCachedArtwork && _pendingArtwork.TryAdd(trackKey, 0))
        {
            _ = LoadArtworkAsync(trackKey, status, version, token);
        }

        if (!hasCachedLyrics)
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
                _ = LoadLyricsAsync(trackKey, status, lookup);
            }
        }
    }

    private LyricsResult BuildLiveLyricsFallback(string trackKey, LxMusicStatus status)
    {
        var liveKey = $"{trackKey}\u001f{status.LyricLineText}\u001f{status.LyricLineAllText}";
        if (string.Equals(_lastLiveLyricKey, liveKey, StringComparison.Ordinal) && _lastLiveLyricResult is not null)
        {
            return _lastLiveLyricResult;
        }

        var mainText = status.LyricLineText.Trim();
        string? translation = null;
        if (!string.IsNullOrWhiteSpace(status.LyricLineAllText))
        {
            var lines = status.LyricLineAllText
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length >= 2 && !string.Equals(lines[1], mainText, StringComparison.Ordinal))
            {
                translation = lines[1];
            }
        }

        var endSeconds = status.DurationSeconds > 0
            ? Math.Max(status.DurationSeconds, status.ProgressSeconds + 10d)
            : 3600d;
        var line = new LyricLine(0, endSeconds, mainText)
        {
            Translation = translation
        };
        var result = new LyricsResult("LXMusicLive", new LyricDocument([line], LyricsSyncType.LineSynced, "LXLive"), 85);
        _lastLiveLyricKey = liveKey;
        _lastLiveLyricResult = result;
        return result;
    }

    private async Task LoadArtworkAsync(string trackKey, LxMusicStatus status, int version, CancellationToken token)
    {
        try
        {
            ImageSource? image = null;
            if (!string.IsNullOrWhiteSpace(status.PicUrl))
            {
                image = await ArtworkLoader.GetImageFromUrlAsync(status.PicUrl, token).ConfigureAwait(false);
            }

            image ??= await _onlineArtworkService.GetArtworkAsync(status.Name, status.Singer, status.AlbumName, token).ConfigureAwait(false);
            if (!_isDisposed && version == _version &&
                string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
            {
                SetCachedArtwork(trackKey, image);
                if (image is not null && _currentSnapshot is { } current)
                {
                    PublishSnapshot(current with { Artwork = image });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!_isDisposed && version == _version &&
                string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal))
            {
                SetCachedArtwork(trackKey, null);
            }
        }
        finally
        {
            _pendingArtwork.TryRemove(trackKey, out _);
        }
    }

    private async Task LoadLyricsAsync(string trackKey, LxMusicStatus status, CancellationTokenSource lookup)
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
            if (IsCurrentLookup() && _currentSnapshot is { } current && !ReferenceEquals(result, current.Lyrics))
            {
                PublishSnapshot(current with { Lyrics = result });
            }
        }

        try
        {
            var settings = SettingsManager.Current;
            var request = new LyricsRequest(
                status.Name,
                status.Singer,
                status.AlbumName,
                status.DurationSeconds > 0 ? status.DurationSeconds : null,
                NetEaseSongId: null,
                MatchStrictness: settings.LyricsMatchStrictness,
                FilterInfoLines: settings.LyricsInfoLineFilterEnabled,
                SourceAppId: LxMusicSourceId,
                ArtistSeparators: settings.LyricsArtistSeparators.Separators);

            // Prefer online syllable-synced lyrics first if available; if none hit, fall back to LX Music's own /lyric-all.
            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, ShowLyrics).ConfigureAwait(false);
            if (result is null && IsCurrentLookup())
            {
                result = await TryFetchNativeLxLyricsAsync(request, lookup.Token).ConfigureAwait(false);
            }

            if (!IsCurrentLookup())
            {
                return;
            }

            _lyricsCache.Set(trackKey, result);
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
            if (IsCurrentLookup())
            {
                _lyricsCache.Set(trackKey, _currentSnapshot?.Lyrics);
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

    private static async Task<LyricsResult?> TryFetchNativeLxLyricsAsync(LyricsRequest request, CancellationToken token)
    {
        try
        {
            using var response = await Http.GetAsync(DefaultBaseUrl + "/lyric-all", token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var main = TryGetString(root, "lyric");
            if (string.IsNullOrWhiteSpace(main))
            {
                return null;
            }

            var translation = TryGetString(root, "tlyric");
            var parsed = LyricsTextParser.Parse(
                main,
                string.IsNullOrWhiteSpace(translation) ? null : translation,
                request: request,
                durationSeconds: request.DurationSeconds,
                filterInfoLines: request.FilterInfoLines);
            return parsed.Lines.Count > 0 ? new LyricsResult("LXMusic", parsed, 95) : null;
        }
        catch
        {
            return null;
        }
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

    private void PublishSnapshot(MediaSnapshot? snapshot)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (_hasReportedAvailability && snapshot is null && _currentSnapshot is null)
        {
            return;
        }

        _hasReportedAvailability = true;
        _currentSnapshot = snapshot;
        _dispatcher.BeginInvoke(
            () => SnapshotChanged?.Invoke(this, snapshot),
            DispatcherPriority.Background);
    }

    private bool IsProcessRunning()
    {
        var cachedPid = _cachedProcessId;
        if (cachedPid > 0)
        {
            try
            {
                using var cached = Process.GetProcessById(cachedPid);
                if (!cached.HasExited && string.Equals(cached.ProcessName, ProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch
            {
                // Cached process exited or became inaccessible; fall through to window scan.
            }

            _cachedProcessId = 0;
        }

        // lx-music-desktop 基于 Electron，运行期间（含最小化到托盘）始终持有 Chrome_WidgetWin_1 / Chrome_WidgetWin_0 顶层窗口；
        // 先枚举少量顶层 Chromium 窗口并缓存非洛雪 PID，避免每 10 秒调用 Process.GetProcessesByName 扫描整机进程表。
        // LX Music is Electron-based and always owns a Chrome_WidgetWin_1/0 HWND (even when tray-hidden); inspect those few HWNDs
        // with negative-PID caching instead of running full-system Process.GetProcessesByName scans every 10s.
        var nowTick = Environment.TickCount64;
        if (_nonLxChromiumPids.Count > 128)
        {
            _nonLxChromiumPids.Clear();
        }

        var checkedPids = new HashSet<int>();
        foreach (var className in new[] { "Chrome_WidgetWin_1", "Chrome_WidgetWin_0" })
        {
            var cursor = IntPtr.Zero;
            while ((cursor = NativeMethods.FindWindowEx(IntPtr.Zero, cursor, className, null)) != IntPtr.Zero)
            {
                if (NativeMethods.GetWindowThreadProcessId(cursor, out var rawPid) == 0 || rawPid == 0)
                    continue;

                var pid = unchecked((int)rawPid);
                if (pid <= 0 || pid == Environment.ProcessId || !checkedPids.Add(pid))
                    continue;

                if (_nonLxChromiumPids.TryGetValue(pid, out var expiresAt) && nowTick < expiresAt)
                    continue;

                try
                {
                    using var candidate = Process.GetProcessById(pid);
                    if (!candidate.HasExited &&
                        string.Equals(candidate.ProcessName, ProcessName, StringComparison.OrdinalIgnoreCase))
                    {
                        _cachedProcessId = pid;
                        return true;
                    }

                    _nonLxChromiumPids[pid] = nowTick + 60_000;
                }
                catch
                {
                    _nonLxChromiumPids[pid] = nowTick + 15_000;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 解析洛雪音乐 <c>/status</c> 返回的 JSON 载荷。
    /// Parses the JSON payload returned by LX Music's <c>/status</c> endpoint.
    /// </summary>
    internal static bool TryParseStatusJson(string json, out LxMusicStatus status)
    {
        status = default;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var root = doc.RootElement;
            var state = TryGetString(root, "status") ?? string.Empty;
            var name = TryGetString(root, "name")?.Trim() ?? string.Empty;
            var singer = TryGetString(root, "singer")?.Trim() ?? string.Empty;
            var album = TryGetString(root, "albumName")?.Trim() ?? string.Empty;
            var picUrl = TryGetString(root, "picUrl")?.Trim() ?? string.Empty;
            var lyricLineText = TryGetString(root, "lyricLineText")?.Trim() ?? string.Empty;
            var lyricLineAllText = TryGetString(root, "lyricLineAllText")?.Trim() ?? string.Empty;
            var duration = TryGetDouble(root, "duration");
            var progress = TryGetDouble(root, "progress");
            var playbackRate = TryGetDouble(root, "playbackRate");

            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            var isPlaying = string.Equals(state, "playing", StringComparison.OrdinalIgnoreCase);
            var isStopped = string.Equals(state, "stoped", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(state, "stopped", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(state, "error", StringComparison.OrdinalIgnoreCase);
            var safeDuration = double.IsFinite(duration) && duration > 0 ? duration : 0;
            var safeProgress = double.IsFinite(progress) && progress >= 0
                ? (safeDuration > 0 ? Math.Clamp(progress, 0, safeDuration) : progress)
                : 0;
            var safeRate = double.IsFinite(playbackRate) && playbackRate > 0 ? playbackRate : 1;

            status = new LxMusicStatus(
                Name: name,
                Singer: singer,
                AlbumName: album,
                PicUrl: picUrl,
                ProgressSeconds: safeProgress,
                DurationSeconds: safeDuration,
                PlaybackRate: safeRate,
                IsPlaying: isPlaying,
                IsStopped: isStopped,
                LyricLineText: lyricLineText,
                LyricLineAllText: lyricLineAllText);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? TryGetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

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

    internal readonly record struct LxMusicStatus(
        string Name,
        string Singer,
        string AlbumName,
        string PicUrl,
        double ProgressSeconds,
        double DurationSeconds,
        double PlaybackRate,
        bool IsPlaying,
        bool IsStopped,
        string LyricLineText = "",
        string LyricLineAllText = "");
}
