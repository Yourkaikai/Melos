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

    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
        { MaxResponseContentBufferSize = 4 * 1024 * 1024, Timeout = TimeSpan.FromMilliseconds(900) };

    private readonly Dispatcher _dispatcher;
    private readonly LyricsService _lyricsService;
    private readonly OnlineArtworkService _onlineArtworkService;
    private readonly ProviderArtworkCache _artworkCache = new();
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);

    private CancellationTokenSource? _cancellation;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private volatile MemoryPruneLevel _pruneLevel;
    private CancellationTokenSource? _lyricsLookup;
    private string? _currentTrackKey;
    private readonly ProviderSnapshotState _snapshots = new();
    private string? _lastLiveLyricKey;
    private LyricsResult? _lastLiveLyricResult;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (long Created, long Expires)> _nonLxChromiumPids = new();
    private int _version;
    private static volatile int _cachedProcessId;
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

    internal int CachedArtworkCount => _artworkCache.Count;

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
        if (string.IsNullOrEmpty(activeKey) || _snapshots.Current is not { IsConnected: true })
        {
            _artworkCache.Clear();
            _lyricsCache.Clear();
            _lastLiveLyricKey = null;
            _lastLiveLyricResult = null;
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
        var currentPlaying = _snapshots.Current?.IsPlaying == true;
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
        if (!CanPoll() || cancellationToken.IsCancellationRequested || !MediaProviderPolling.SameTrack(_snapshots.Current, snapshot) ||
            !double.IsFinite(positionSeconds) || positionSeconds < 0 || !IsProcessRunning() ||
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
        if (!CanPoll())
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
        _artworkCache.Clear();
        _lyricsCache.Clear();
        StopPolling();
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

    private async Task PollAsync(CancellationTokenSource cancellation, CancellationToken token)
    {
        try
        {
            await _pollGate.WaitAsync().ConfigureAwait(false);
            while (ReferenceEquals(Volatile.Read(ref _cancellation), cancellation) &&
                   !token.IsCancellationRequested && CanPoll())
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

                token.ThrowIfCancellationRequested();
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
        _artworkCache.Clear();
        _lyricsCache.Clear();
        _lastLiveLyricKey = null;
        _lastLiveLyricResult = null;
        if (_currentTrackKey is not null || _snapshots.Current is not null)
        {
            _currentTrackKey = null;
            CancelLyricsLookup();
            PublishSnapshot(null);
        }
    }

    internal static string TrackKey(LxMusicStatus status) =>
        $"{status.Name}\u001f{status.Singer}\u001f{status.AlbumName}\u001f{Math.Round(status.DurationSeconds)}";

    // Share the per-recording adjustment across live and full lyrics without
    // persisting a user's song, artist or album text in the settings dictionary.
    internal static string TimingKey(string trackKey) =>
        "LXMusic:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(trackKey)));

    private void PublishStatus(LxMusicStatus status, DateTimeOffset sampledAt, CancellationToken token)
    {
        var trackKey = TrackKey(status);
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

        if ((lyrics is null || lyrics.Source == "LXMusicLive") && !string.IsNullOrWhiteSpace(status.LyricLineText))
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
            TimelineUpdatedAt: sampledAt) { LyricsAlbum = status.AlbumName };

        PublishSnapshot(snapshot);

        if (artwork is null && _artworkCache.TryBeginLoad(trackKey, token, out var artworkToken))
        {
            _ = LoadArtworkAsync(trackKey, status, version, artworkToken);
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
        var line = new LyricLine(0, endSeconds, LyricTextEncoding.DecodePlain(mainText))
        {
            Translation = translation == null ? null : LyricTextEncoding.DecodePlain(translation)
        };
        var result = new LyricsResult("LXMusicLive", new LyricDocument([line], LyricsSyncType.LineSynced, "LXLive"), 85)
            { TimingKey = TimingKey(trackKey) };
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

            image ??= await _onlineArtworkService.GetArtworkForSourceAsync(PrimarySourceId, status.Name, status.Singer, status.AlbumName, token).ConfigureAwait(false);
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
            if (_snapshots.Current is { } current && IsCurrentLookup() && !ReferenceEquals(result, current.Lyrics))
            {
                PublishSnapshot(current with { Lyrics = result }, current);
            }
        }

        LyricsCache.Binding? binding = null;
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
            binding = new LyricsCache.Binding(request);
            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, ShowLyrics).ConfigureAwait(false);
            if (result is null && IsCurrentLookup())
            {
                result = await TryFetchNativeLxLyricsAsync(trackKey, request, lookup.Token).ConfigureAwait(false);
            }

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
                _lyricsCache.Set(trackKey, _snapshots.Current?.Lyrics is { Source: not "LXMusicLive" } full ? full : null, binding);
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

    private static async Task<LyricsResult?> TryFetchNativeLxLyricsAsync(string expectedKey, LyricsRequest request, CancellationToken token)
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
            // /lyric-all has no identity. Bracket its response with the poll
            // that issued this lookup and a fresh status before accepting it.
            var statusJson = await Http.GetStringAsync(DefaultBaseUrl + "/status?filter=status,name,singer,albumName,duration", token)
                .ConfigureAwait(false);
            if (!TryParseStatusJson(statusJson, out var now) || now.IsStopped || TrackKey(now) != expectedKey) return null;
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
            return parsed.Lines.Count > 0 ? new LyricsResult("LXMusic", parsed, 95) { TimingKey = TimingKey(expectedKey) } : null;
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

    private void PublishSnapshot(MediaSnapshot? snapshot, MediaSnapshot? expected = null)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted || !_snapshots.TryCommit(snapshot, expected))
            return;

        void Notify()
        {
            if (!_isDisposed && ReferenceEquals(_snapshots.Current, snapshot))
                SnapshotChanged?.Invoke(this, snapshot);
        }

        _dispatcher.BeginInvoke(Notify, DispatcherPriority.Background);
    }

    internal static bool IsProcessRunning()
    {
        var cachedPid = _cachedProcessId;
        if (cachedPid > 0)
        {
            if (PlayerWindowAccess.MatchesProcess(cachedPid, ProcessName)) return true;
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

                long created = PlayerWindowAccess.CreationTime(pid);
                if (created > 0 && _nonLxChromiumPids.TryGetValue(pid, out var skip) &&
                    skip.Created == created && nowTick < skip.Expires) continue;
                if (PlayerWindowAccess.MatchesProcess(pid, ProcessName))
                {
                    _cachedProcessId = pid;
                    return true;
                }
                if (created > 0) _nonLxChromiumPids[pid] = (created, nowTick + 60_000);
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
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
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
