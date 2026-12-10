using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.Players;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 读取网易云客户端内存（或在其内存签名不可用时回退到窗口标题）并提供更精确的进度、歌曲标识、封面和歌词。
/// Reads NetEase client memory (or falls back to the window caption when the memory signature is unavailable)
/// and provides precise progress, song identity, artwork, and lyrics.
/// </summary>
public sealed class NetEaseMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    internal const string MemoryPlayerSourceId = "cloudmusic";
    internal const string NetEaseProviderKey = "provider:cloudmusic";
    internal const string NetEaseWindowClass = "OrpheusBrowserHost";
    private const string CaptionIdentityPrefix = "caption:";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(233);
    private static readonly TimeSpan[] MemoryRetryBackoff =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(60)
    ];

    private static readonly HashSet<string> StaticWindowTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "网易云音乐",
        "網易雲音樂",
        "NetEase Cloud Music",
        "CloudMusic",
        "迷你播放器"
    };

    /// <summary>
    /// 空闲档位的轮询周期。空闲意味着已经有五分钟没有媒体、十分钟没有用户操作：此时连"有没有在放"都不需要每秒问四次，
    /// 两秒一次足够在用户按下播放后很快跟上，而内存读取频率降到原来的十二分之一。
    /// The poll period at the idle level. Idle means no media for five minutes and no user input for ten, so "is anything playing" does not need to be
    /// asked four times a second: once every two seconds still follows a play press closely while cutting memory reads to a twelfth.
    /// </summary>
    private const int PausedPollIntervalMilliseconds = 1_500;
    private const int IdlePollIntervalMilliseconds = 2_000;

    /// <summary>
    /// 封面缓存的容量：每张封面解码后约 256 KB，无界字典会随播放曲目数一直涨（长时间播放是一条稳定的内存增长曲线）。
    /// 只留最后几首的封面足够：封面总与当前曲目一起出现，切回上一首时重新下载一次的代价远小于常驻几十兆。
    /// Capacity of the artwork cache: one decoded cover is about 256 KB, and an unbounded dictionary grows with the number of played
    /// tracks, which is a steady memory climb over a long session. Keeping the last few covers is enough: a cover only appears together
    /// with its track, and re-downloading one beats keeping tens of megabytes resident.
    /// </summary>
    private const int ArtworkCacheCapacity = 4;

    private readonly Dispatcher _dispatcher;
    private readonly LyricsService _lyricsService;
    private readonly OnlineArtworkService _onlineArtworkService;
    private readonly RunningPlayerDiagnosticService? _diagnosticService;
    private readonly object _artworkCacheGate = new();
    private LruCache<string, ImageSource?>? _artworkCache;
    private readonly ConcurrentDictionary<string, byte> _pendingArtwork = new(StringComparer.OrdinalIgnoreCase);
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly object _memoryGate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private CancellationTokenSource? _lyricsLookup;
    private CancellationTokenSource? _cancellation;
    private NetEase? _memoryPlayer;
    private int _memoryPlayerId;
    private int _failedMemoryPlayerId;
    private int _memoryFailureCount;
    private DateTimeOffset _nextMemoryRetryAtUtc;
    private bool _canSendTransport;
    private sealed record SystemControls(bool Play, bool Pause, bool Previous, bool Next);
    private volatile SystemControls? _systemControls;
    private PlayerInfo? _currentInfo;
    private string? _lastResolvedTitle;
    private MediaSnapshot? _currentSnapshot;
    private bool _hasReportedAvailability;
    private MediaSnapshot _sessionSnapshot = MediaSnapshot.Disconnected;
    private int _version;
    private volatile bool _isDisposed;

    /// <summary>
    /// 轮询周期。剪枝会改写它，而轮询线程在另一个线程上读取，因此这是一个 volatile 字段而不是配置常量。
    /// The poll period. Pruning rewrites it and the polling thread reads it from another thread, so it is a volatile field rather than a constant.
    /// </summary>
    private volatile int _pollIntervalMilliseconds = (int)PollInterval.TotalMilliseconds;

    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    /// <inheritdoc />
    public string ProviderKey => NetEaseProviderKey;

    /// <inheritdoc />
    public string PrimarySourceId => MemoryPlayerSourceId;

    /// <summary>
    /// 创建网易云来源提供器；实际进程读取在显式启动后进行，并由本实例负责释放。
    /// Creates the NetEase source provider; process reading begins only after explicit start and is owned by this instance.
    /// </summary>
    public NetEaseMediaProvider(
        LyricsService lyricsService,
        OnlineArtworkService? onlineArtworkService = null,
        RunningPlayerDiagnosticService? diagnosticService = null)
        : this(lyricsService, Application.Current.Dispatcher, onlineArtworkService, diagnosticService) { }

    internal NetEaseMediaProvider(
        LyricsService lyricsService,
        Dispatcher dispatcher,
        OnlineArtworkService? onlineArtworkService = null,
        RunningPlayerDiagnosticService? diagnosticService = null)
    {
        _dispatcher = dispatcher;
        _lyricsService = lyricsService;
        _onlineArtworkService = onlineArtworkService ?? new OnlineArtworkService();
        _diagnosticService = diagnosticService;
        SettingsManager.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>
    /// 取词相关设置变化时清空缓存：本提供器每 233 毫秒轮询一次，因此下一次轮询会用新设置重新取词。
    /// Clears the cache after a retrieval-related settings change: this provider polls every 233 ms, so the next poll refetches with
    /// the new settings.
    /// </summary>
    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (!LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))
        {
            return;
        }

        CancelLyricsLookup();
        _lyricsCache.Clear();
    }

    /// <summary>
    /// 判断来源标识是否属于网易云音乐。
    /// Determines whether the source identifier belongs to NetEase Cloud Music.
    /// </summary>
    public bool CanHandle(string sourceId) =>
        NetEaseTransport.IsSource(sourceId);

    private static readonly string[] ArtistSplitSeparators = [",", "，", "、", "/", ";", " & ", " · "];

    internal static bool MatchesSystemRecording(MediaSnapshot system, MediaSnapshot sample)
    {
        if (!TitlesMatch(system.Title, sample.Title))
            return false;
        return ArtistsMatch(system.Artist, sample.Artist);
    }

    private static bool TitlesMatch(string? systemTitle, string? sampleTitle)
    {
        var normalizedSystem = NormalizeTitleForMatch(systemTitle);
        if (normalizedSystem.Length == 0)
            return true;

        var normalizedSample = NormalizeTitleForMatch(sampleTitle);
        if (normalizedSample.Length == 0)
            return false;

        if (string.Equals(normalizedSystem, normalizedSample, StringComparison.OrdinalIgnoreCase))
            return true;

        // Tolerate explicit bracketed alias/translation/edition suffixes such as "明知故犯 (You know that I feel bad)"
        // or "Song (Live)" while strictly rejecting unrelated titles like "Song" vs "Song Two".
        return HasBracketedSuffix(normalizedSystem, normalizedSample) ||
               HasBracketedSuffix(normalizedSample, normalizedSystem);
    }

    private static string NormalizeTitleForMatch(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var trimmed = title.Trim();
        var builder = new StringBuilder(trimmed.Length);
        var previousWhitespace = false;
        foreach (var ch in trimmed)
        {
            var mapped = ch switch
            {
                '（' => '(',
                '）' => ')',
                '【' => '[',
                '】' => ']',
                '\u3000' => ' ',
                _ => ch
            };
            if (char.IsWhiteSpace(mapped))
            {
                if (!previousWhitespace)
                {
                    builder.Append(' ');
                    previousWhitespace = true;
                }
            }
            else
            {
                // CJK fullwidth brackets ("淡想（Memories）") omit spaces before the bracket whereas halfwidth ("淡想 (Memories)") usually include one.
                if (mapped is '(' or '[' && previousWhitespace && builder.Length > 0 && builder[^1] == ' ')
                    builder.Length--;
                builder.Append(mapped);
                previousWhitespace = false;
            }
        }

        return builder.ToString();
    }

    private static bool HasBracketedSuffix(string longer, string shorter)
    {
        if (longer.Length <= shorter.Length ||
            !longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var tail = longer.AsSpan(shorter.Length).TrimStart();
        return tail.Length > 0 && tail[0] is '(' or '[';
    }

    private static bool ArtistsMatch(string? systemArtist, string? sampleArtist)
    {
        if (string.IsNullOrWhiteSpace(systemArtist) || string.IsNullOrWhiteSpace(sampleArtist))
            return true;

        var sys = systemArtist.Trim();
        var smp = sampleArtist.Trim();
        if (string.Equals(sys, smp, StringComparison.OrdinalIgnoreCase))
            return true;

        // Check raw leading-artist prefix BEFORE splitting so single artists whose name itself contains
        // a comma or slash (e.g. "Tyler, The Creator" vs "Tyler, The Creator,Kali Uchis") still match.
        if (IsRawLeadingArtistPrefix(sys, smp) || IsRawLeadingArtistPrefix(smp, sys))
            return true;

        const StringSplitOptions options = StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries;
        var sysTokens = sys.Split(ArtistSplitSeparators, options);
        var smpTokens = smp.Split(ArtistSplitSeparators, options);
        if (sysTokens.Length == 0 || smpTokens.Length == 0)
            return true;

        if (sysTokens.SequenceEqual(smpTokens, StringComparer.OrdinalIgnoreCase))
            return true;

        // NetEase 3.1.44 SMTC (app.chunk `fe`) reports only `artists[0].name`, while playingList joins all artists.
        if (sysTokens.Length == 1 && string.Equals(sysTokens[0], smpTokens[0], StringComparison.OrdinalIgnoreCase))
            return true;
        if (smpTokens.Length == 1 && string.Equals(smpTokens[0], sysTokens[0], StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool IsRawLeadingArtistPrefix(string shorter, string longer)
    {
        if (longer.Length <= shorter.Length ||
            !longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var tail = longer.AsSpan(shorter.Length).TrimStart();
        return tail.Length > 0 && tail[0] is ',' or '，' or '、' or '/' or ';' or '&' or '·';
    }

    /// <summary>
    /// 更新 SMTC 基线快照，供来源专用数据合并时保持媒体身份一致。
    /// Updates the SMTC baseline snapshot used to preserve media identity during source-specific enrichment.
    /// </summary>
    public void UpdateSessionSnapshot(MediaSnapshot snapshot)
    {
        _sessionSnapshot = snapshot;
    }

    // Session topology and playback events refresh these flags even when the card
    // is displaying the standalone provider. Avoid enumerating SMTC on timeline ticks.
    internal void UpdateSystemControls(GlobalSystemMediaTransportControlsSession? session)
    {
        try
        {
            var controls = session?.GetPlaybackInfo()?.Controls;
            _systemControls = controls is null ? null : new(
                controls.IsPlayEnabled || controls.IsPlayPauseToggleEnabled,
                controls.IsPauseEnabled || controls.IsPlayPauseToggleEnabled,
                controls.IsPreviousEnabled, controls.IsNextEnabled);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            _systemControls = null;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        var verb = command switch
        {
            MediaTransportCommand.Play => "play",
            MediaTransportCommand.Pause => "pause",
            MediaTransportCommand.TogglePlayPause => _currentSnapshot?.IsPlaying == true ? "pause" : "play",
            MediaTransportCommand.Previous => "previous",
            MediaTransportCommand.Next => "next",
            _ => null
        };
        if (verb is null)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await NetEaseTransport.TrySendAsync(verb, _memoryPlayerId).ConfigureAwait(false) == true;
    }

    internal void PrewarmSeekTarget()
    {
        var playerId = _memoryPlayerId;
        if (playerId > 0)
            NetEaseProgress.PrewarmBarCache(playerId);
    }

    async Task<bool> IControllableMediaSourceProvider.TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool>? stillSelected,
        CancellationToken cancellationToken) =>
        await TrySeekAsync(snapshot, positionSeconds, stillSelected).ConfigureAwait(false) == true;

    internal async Task<bool?> TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool>? stillSelected = null,
        Action<MediaSnapshot>? onConfirmed = null)
    {
        if (!double.IsFinite(positionSeconds) || !snapshot.IsConnected || !NetEaseTransport.IsSource(snapshot.SourceId) ||
            _currentInfo is not { } expected || _currentSnapshot is not { IsConnected: true, CanSeek: true, Duration: > 0 } current ||
            !double.IsFinite(current.Duration) ||
            (string.IsNullOrWhiteSpace(snapshot.Title) && !string.IsNullOrWhiteSpace(current.Title)) ||
            !MatchesSystemRecording(snapshot, current) ||
            (snapshot.Duration > 0 && Math.Abs(current.Duration - snapshot.Duration) >= 2))
            return null;

        var playerId = _memoryPlayerId;
        var target = Math.Clamp(positionSeconds, 0, current.Duration);

        bool IsUiStillSelected()
        {
            if (stillSelected is null)
                return true;
            if (_dispatcher.CheckAccess())
                return stillSelected();
            return !_dispatcher.HasShutdownStarted && _dispatcher.Invoke(stillSelected);
        }

        bool TryReadClock(out double pos, out double dur, out bool paused)
        {
            lock (_memoryGate)
            {
                if (_memoryPlayerId == playerId && _memoryPlayer is not null &&
                    _memoryPlayer.TryReadLiveClock(expected.Identity, out pos, out dur, out paused))
                {
                    return true;
                }
            }

            pos = 0;
            dur = 0;
            paused = false;
            return false;
        }

        // Keep memory reads off the UI dispatcher to avoid blocking UI ticks on _memoryGate.
        bool IsSameTrack() => TryReadClock(out _, out _, out _) && IsUiStillSelected();

        if (!TryReadClock(out var initialPosition, out _, out _))
            return null;

        var seekResult = await NetEaseProgress.TrySeekAsync(
            playerId,
            target,
            current.Duration,
            initialPosition,
            IsSameTrack,
            TryReadClock).ConfigureAwait(false);

        // Only fall back to foreground orpheus:// --webcmd when NetEase is already the foreground window
        // and direct CEF renderer seek was skipped or unconfirmed.
        if (!seekResult.Confirmed && _canSendTransport && NetEaseProgress.IsMainWindowForeground(playerId))
        {
            var protocolResult = await NetEaseTransport.TrySeekAsync(
                target,
                playerId,
                () => NetEaseProgress.IsMainWindowForeground(playerId) && IsSameTrack()).ConfigureAwait(false);
            if (protocolResult == true)
            {
                seekResult = await NetEaseProgress.PollSeekConfirmationAsync(
                    initialPosition,
                    target,
                    IsSameTrack,
                    TryReadClock).ConfigureAwait(false);
            }
            else if (protocolResult.HasValue && !seekResult.Dispatched)
            {
                seekResult = NetEaseSeekResult.Unconfirmed;
            }
        }

        if (seekResult.Confirmed)
        {
            var updatedInfo = expected with
            {
                Schedule = seekResult.PositionSeconds,
                Duration = seekResult.DurationSeconds,
                Pause = seekResult.IsPaused
            };
            _currentInfo = updatedInfo;
            var confirmedSnapshot = CreateSnapshot(updatedInfo, seekResult.ObservedAt, current.Artwork, current.Lyrics);
            _currentSnapshot = confirmedSnapshot;
            if (onConfirmed is not null)
                onConfirmed(confirmedSnapshot);
            else
                PublishSnapshot(confirmedSnapshot);
            return true;
        }

        return seekResult.Dispatched ? false : null;
    }

    /// <summary>
    /// 幂等启动来源轮询；重复调用不会创建额外计时器。
    /// Idempotently starts source polling without creating additional timers on repeated calls.
    /// </summary>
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
    public void ForceRefreshNow()
    {
        if (_isDisposed)
        {
            return;
        }

        lock (_memoryGate)
        {
            _failedMemoryPlayerId = 0;
            _memoryFailureCount = 0;
            _nextMemoryRetryAtUtc = default;
        }

        Start();
        SignalWake();
    }

    /// <summary>
    /// 停止轮询并释放当前播放器读取器，阻止释放后继续发布快照。
    /// Stops polling and disposes the active player reader so no snapshots are published after disposal.
    /// </summary>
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
        ResetMemoryPlayer(clearFailureBackoff: true);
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

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "netease-source";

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
    /// 按档位丢弃封面与歌词缓存，并放慢或停掉内存轮询。
    /// Drops the artwork and lyric caches for the level and slows down or stops the memory poll.
    ///
    /// 两级处理是有区别的：空闲档位只是"没人看，别那么勤快"，而显示器关闭或系统睡眠时连"看看有没有在放"都不必做——恢复由媒体事件驱动，
    /// 协调器一收到播放状态变化就会把档位调回常规，本提供器随即被重新启动。
    /// The two levels differ on purpose: the idle level only says "nobody is looking, so do not be so eager", while a closed display or a suspending
    /// system does not even need the "is anything playing" check, because the restore is driven by media events: the coordinator drops back to the
    /// ordinary level the moment a playback state changes, which restarts this provider.
    /// </summary>
    /// <param name="level">目标档位。/ The target level.</param>
    public void Prune(MemoryPruneLevel level)
    {
        if (_isDisposed)
        {
            return;
        }

        if (level >= MemoryPruneLevel.Idle)
        {
            // 缓存清掉不会让界面变空：正在显示的那张封面由快照自己持有，这里丢掉的只是"下次再要时不用重新下载"的那一份。
            // Clearing the caches does not blank the interface: the cover on screen is held by the snapshot itself, and what is dropped here is only
            // the copy that saved a re-download.
            ClearArtworkCache();
            CancelLyricsLookup();
            _lyricsCache.Clear();
        }

        if (level >= MemoryPruneLevel.DisplayOff)
        {
            StopPolling();
            return;
        }

        _pollIntervalMilliseconds = level == MemoryPruneLevel.Idle
            ? IdlePollIntervalMilliseconds
            : (int)PollInterval.TotalMilliseconds;

        // 从 L2/L3 回到 L0/L1 时轮询是停着的，这里按需重启（Start 自身幂等）。
        // Coming back from L2/L3 the poll is stopped, so it is restarted here on demand; Start is idempotent by itself.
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

        if (_currentInfo is not { } currentInfo || _currentSnapshot is not { IsConnected: true })
        {
            ClearArtworkCache();
            _lyricsCache.Clear();
            return;
        }

        var artworkKey = !string.IsNullOrWhiteSpace(currentInfo.Cover) ? currentInfo.Cover : currentInfo.Identity;
        if (!string.IsNullOrWhiteSpace(artworkKey))
        {
            TrimArtworkCache(artworkKey);
        }
        else
        {
            ClearArtworkCache();
        }

        _lyricsCache.TryGetValue(currentInfo.Identity, out _);
        _lyricsCache.TrimToCount(1);
    }

    /// <summary>
    /// 停止轮询并释放内存读取器，保留提供器本身可再次启动。
    /// Stops polling and releases the memory reader while keeping the provider restartable.
    /// </summary>
    private void StopPolling()
    {
        var cancellation = _cancellation;
        _cancellation = null;
        cancellation?.Cancel();
        ResetMemoryPlayer();
    }

    private async Task PollAsync(CancellationTokenSource cancellation, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                PlayerInfo? playerInfo = null;
                try
                {
                    playerInfo = ReadMemoryPlayerInfo();
                }
                catch
                {
                    ResetMemoryPlayer();
                }

                if (_isDisposed)
                {
                    return;
                }

                if (playerInfo is { } info)
                {
                    _lastResolvedTitle = info.Title;
                    PublishPlayerInfo(info, DateTimeOffset.UtcNow, token);
                    var delay = !info.Pause
                        ? ScalePollDelay(_pollIntervalMilliseconds)
                        : Math.Max(_pollIntervalMilliseconds, PausedPollIntervalMilliseconds);
                    await WaitNextPollAsync(delay, token).ConfigureAwait(false);
                }
                else
                {
                    var awaitingMetadataFallback = _memoryPlayer?.IsAwaitingMetadataFallback == true;
                    _currentInfo = null;
                    ClearArtworkCache();
                    _lyricsCache.Clear();
                    CancelLyricsLookup();
                    PublishSnapshot(null);
                    var missDelay = awaitingMetadataFallback
                        ? ScalePollDelay(_pollIntervalMilliseconds)
                        : Math.Max(_pollIntervalMilliseconds, IdlePollIntervalMilliseconds);
                    await WaitNextPollAsync(missDelay, token).ConfigureAwait(false);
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

    private PlayerInfo? ReadMemoryPlayerInfo()
    {
        var hwnd = NativeMethods.FindWindow(NetEaseWindowClass, null);
        if (hwnd == IntPtr.Zero)
        {
            ResetMemoryPlayer(clearFailureBackoff: true);
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
        if (processId <= 0)
        {
            ResetMemoryPlayer(clearFailureBackoff: true);
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        lock (_memoryGate)
        {
            if (_memoryPlayer is null || !_memoryPlayer.Validate(processId))
            {
                if (_failedMemoryPlayerId == processId && now < _nextMemoryRetryAtUtc)
                {
                    return TryReadWindowCaptionFallback(hwnd, processId);
                }

                _memoryPlayer?.Dispose();
                _memoryPlayer = null;
                try
                {
                    _memoryPlayer = new NetEase(processId);
                    _memoryPlayerId = processId;
                    _failedMemoryPlayerId = 0;
                    _memoryFailureCount = 0;
                    _nextMemoryRetryAtUtc = default;
                    _canSendTransport = NetEaseTransport.CanSend(processId);
                }
                catch (Exception ex)
                {
                    var firstFailureForPid = _failedMemoryPlayerId != processId;
                    _failedMemoryPlayerId = processId;
                    _memoryFailureCount = firstFailureForPid ? 1 : Math.Min(_memoryFailureCount + 1, MemoryRetryBackoff.Length);
                    var delay = MemoryRetryBackoff[Math.Clamp(_memoryFailureCount - 1, 0, MemoryRetryBackoff.Length - 1)];
                    _nextMemoryRetryAtUtc = now + delay;
                    if (firstFailureForPid)
                    {
                        AppLogService.Current?.Warn(
                            "NetEase",
                            $"网易云内存读取初始化失败，已启用退避与窗口标题回退 / memory reader unavailable (pid={processId}, retry in {delay.TotalSeconds:0}s): {ex.GetType().Name}: {ex.Message}");
                    }

                    return TryReadWindowCaptionFallback(hwnd, processId);
                }
            }

            // SMTC 报出的曲名与歌手随基线快照一起传进去：既用于校验私人FM fmPlay 队列按 currentIndex 取出的曲目，
            // 也用于在 3.1.44 相似歌曲推荐或心动模式（playingList 与 fmPlay 均未收录当前 song id）时兜底构造元数据；
            // 当 SMTC 关闭或事件滞留在上一首而主窗口标题已切换为新曲时，优先采纳主窗口标题以消除数秒延迟。
            // The title and artist SMTC reports travel with the baseline snapshot: used both to verify private-FM currentIndex
            // entries and as fallback metadata for 3.1.44 similar-track/Heartbeat queues absent from playingList and fmPlay.
            // When SMTC is disabled or lagging behind on the previous track while the live main-window caption has already switched,
            // prefer the live caption to eliminate multi-second stalls.
            var caption = ReadWindowCaption(hwnd);
            var hasCaption = TryParseWindowCaption(caption, out var captionTitle, out var captionArtist);
            var (expectedTitle, expectedArtist) = ResolveExpectedTrackMetadata(
                _sessionSnapshot,
                hasCaption,
                captionTitle,
                captionArtist,
                _lastResolvedTitle);
            var memorySample = _memoryPlayer.GetPlayerInfo(expectedTitle, expectedArtist);
            // Some player builds can open the memory reader but give no usable track. A verified
            // caption plus active local audio can still connect this source without inventing a clock.
            return memorySample ?? (!hasCaption || _memoryPlayer.IsAwaitingMetadataFallback
                ? null
                : TryReadWindowCaptionFallback(hwnd, processId, requireActiveAudio: true, knownCaption: caption));
        }
    }

    internal static (string? Title, string? Artist) ResolveExpectedTrackMetadata(
        MediaSnapshot session,
        bool hasCaption,
        string captionTitle,
        string captionArtist,
        string? lastResolvedTitle)
    {
        if (HasTitledNetEaseSession(session))
        {
            if (hasCaption &&
                !string.IsNullOrWhiteSpace(lastResolvedTitle) &&
                !string.IsNullOrWhiteSpace(session.Title) &&
                TitlesMatch(session.Title, lastResolvedTitle) &&
                !TitlesMatch(captionTitle, lastResolvedTitle))
            {
                return (captionTitle, captionArtist);
            }

            return (session.Title, session.Artist);
        }

        return hasCaption
            ? (captionTitle, captionArtist)
            : (null, null);
    }

    private PlayerInfo? TryReadWindowCaptionFallback(
        nint hwnd, int processId, bool requireActiveAudio = false, string? knownCaption = null)
    {
        var session = _sessionSnapshot;
        if (HasTitledNetEaseSession(session))
            return null;

        var caption = knownCaption ?? ReadWindowCaption(hwnd);
        if (!TryParseWindowCaption(caption, out _, out _))
            return null;

        var info = CreateCaptionFallback(
            session, caption, _diagnosticService?.HasActiveAudioSession("cloudmusic") == true, requireActiveAudio);
        if (info is null)
            return null;

        _memoryPlayerId = processId;
        _canSendTransport = NetEaseTransport.CanSend(processId);
        return info;
    }

    private static bool HasTitledNetEaseSession(MediaSnapshot session) =>
        session.IsConnected && NetEaseTransport.IsSource(session.SourceId) &&
        !string.IsNullOrWhiteSpace(session.Title);

    internal static PlayerInfo? CreateCaptionFallback(
        MediaSnapshot session, string? caption, bool isActivelyPlaying, bool requireActiveAudio)
    {
        if (HasTitledNetEaseSession(session) || (requireActiveAudio && !isActivelyPlaying) ||
            !TryParseWindowCaption(caption, out var title, out var artist))
        {
            return null;
        }

        // An empty SMTC shell is not metadata. Use the validated title and the audio state,
        // but leave duration and position unknown rather than fabricating a timeline.
        return new PlayerInfo
        {
            Identity = $"{CaptionIdentityPrefix}{title}\u001f{artist}",
            Title = title,
            Artists = artist,
            Album = string.Empty,
            Cover = string.Empty,
            Duration = 0,
            Schedule = 0,
            Pause = !isActivelyPlaying,
            Url = string.Empty
        };
    }

    /// <summary>
    /// 从网易云主窗口标题（<c>曲名 - 歌手</c>）中安全解析曲目信息；静态应用标题一律返回 <see langword="false"/>。
    /// Safely parses track metadata from a NetEase main-window caption (<c>Title - Artist</c>), rejecting static app titles.
    /// </summary>
    internal static bool TryParseWindowCaption(string? caption, out string title, out string artist)
    {
        title = string.Empty;
        artist = string.Empty;
        if (string.IsNullOrWhiteSpace(caption))
        {
            return false;
        }

        var trimmed = caption.Trim();
        if (StaticWindowTitles.Contains(trimmed))
        {
            return false;
        }

        var separatorIndex = trimmed.LastIndexOf(" - ", StringComparison.Ordinal);
        if (separatorIndex <= 0 || separatorIndex + 3 >= trimmed.Length)
        {
            return false;
        }

        var left = trimmed[..separatorIndex].Trim();
        var right = trimmed[(separatorIndex + 3)..].Trim();
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right) || StaticWindowTitles.Contains(right))
        {
            return false;
        }

        title = left;
        artist = right;
        return true;
    }

    private static string ReadWindowCaption(nint hwnd)
    {
        var buffer = new StringBuilder(512);
        return GetWindowText(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : string.Empty;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder output, int length);

    private void ResetMemoryPlayer(bool clearFailureBackoff = false)
    {
        lock (_memoryGate)
        {
            _memoryPlayer?.Dispose();
            _memoryPlayer = null;
            _memoryPlayerId = 0;
            _canSendTransport = false;
            _currentInfo = null;
            _lastResolvedTitle = null;
            if (clearFailureBackoff)
            {
                _failedMemoryPlayerId = 0;
                _memoryFailureCount = 0;
                _nextMemoryRetryAtUtc = default;
            }
        }
        CancelLyricsLookup();
        _version++;
    }

    internal void PublishPlayerInfo(PlayerInfo info, DateTimeOffset sampledAt, CancellationToken token)
    {
        var version = _currentInfo is { } current &&
            string.Equals(current.Identity, info.Identity, StringComparison.Ordinal) &&
            string.Equals(current.Cover, info.Cover, StringComparison.Ordinal)
                ? _version
                : ++_version;
        if (_currentInfo?.Identity != info.Identity)
            CancelLyricsLookup();
        _currentInfo = info;

        var artworkKey = !string.IsNullOrWhiteSpace(info.Cover) ? info.Cover : info.Identity;
        var hasCachedArtwork = TryGetCachedArtwork(artworkKey, out var artwork);
        var hasCachedLyrics = _lyricsCache.TryGetValue(info.Identity, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null)
            lyrics = _currentSnapshot?.Lyrics;
        PublishSnapshot(CreateSnapshot(info, sampledAt, artwork, lyrics));
        if (!hasCachedArtwork && !string.IsNullOrWhiteSpace(artworkKey) && _pendingArtwork.TryAdd(artworkKey, 0))
            _ = LoadArtworkAsync(artworkKey, info, version, token);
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
                _ = LoadLyricsAsync(info, lookup);
            }
        }
    }

    private MediaSnapshot CreateSnapshot(PlayerInfo info, DateTimeOffset sampledAt, ImageSource? artwork, LyricsResult? lyrics)
    {
        var controls = _systemControls;
        var directTransport = controls is null &&
            (NetEaseTransport.CanControlBackground(_memoryPlayerId) ||
             (_canSendTransport && NetEaseProgress.IsMainWindowForeground(_memoryPlayerId)));
        return new(
            true,
            !info.Pause,
            controls is null ? directTransport : info.Pause ? controls.Play : controls.Pause,
            controls?.Previous ?? directTransport,
            controls?.Next ?? directTransport,
            info.Title,
            info.Artists,
            MemoryPlayerSourceId,
            MediaSourceNameFormatter.GetDisplayName(MemoryPlayerSourceId, Translations.Get("Service.MediaSource.Unknown")),
            artwork,
            lyrics,
            info.Schedule,
            info.Duration,
            double.IsFinite(info.Duration) && info.Duration > 0 && NetEaseProgress.CanSeek(_memoryPlayerId),
            false,
            MediaRepeatMode.Unavailable,
            1,
            sampledAt);
    }

    private void PublishSnapshot(MediaSnapshot? snapshot)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        // The first empty report enables SMTC lyric fallback. Further empty polls
        // leave the provider state unchanged until a real track appears.
        if (_hasReportedAvailability && snapshot is null && _currentSnapshot is null)
            return;
        _hasReportedAvailability = true;
        _currentSnapshot = snapshot;
        _dispatcher.BeginInvoke(
            () => SnapshotChanged?.Invoke(this, snapshot),
            DispatcherPriority.Background);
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

    private async Task LoadArtworkAsync(string artworkKey, PlayerInfo info, int version, CancellationToken token)
    {
        try
        {
            ImageSource? artwork = !string.IsNullOrWhiteSpace(info.Cover)
                ? await ArtworkLoader.GetImageFromUrlAsync(info.Cover, token)
                : await _onlineArtworkService.GetArtworkAsync(info.Title, info.Artists, info.Album, token);
            if (!_isDisposed && version == _version &&
                _currentInfo is { } currentInfo &&
                string.Equals(currentInfo.Identity, info.Identity, StringComparison.Ordinal))
            {
                SetCachedArtwork(artworkKey, artwork);
                if (artwork is not null && _currentSnapshot is { } current)
                {
                    PublishSnapshot(current with { Artwork = artwork });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!_isDisposed && version == _version &&
                _currentInfo is { } currentInfo &&
                string.Equals(currentInfo.Identity, info.Identity, StringComparison.Ordinal))
            {
                SetCachedArtwork(artworkKey, null);
            }
        }
        finally
        {
            _pendingArtwork.TryRemove(artworkKey, out _);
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

    private async Task LoadLyricsAsync(PlayerInfo info, CancellationTokenSource lookup)
    {
        bool IsCurrentLookup()
        {
            lock (_lookupGate)
            {
                return !_isDisposed && ReferenceEquals(lookup, _lyricsLookup) && !lookup.IsCancellationRequested &&
                    _currentInfo?.Identity == info.Identity;
            }
        }

        void ShowLyrics(LyricsResult? result)
        {
            if (IsCurrentLookup() && _currentSnapshot is { } current && !ReferenceEquals(result, current.Lyrics))
                PublishSnapshot(current with { Lyrics = result });
        }

        try
        {
            var isCaptionFallback = info.Identity.StartsWith(CaptionIdentityPrefix, StringComparison.Ordinal);
            var request = new LyricsRequest(
                info.Title,
                info.Artists,
                info.Album,
                info.Duration > 0 ? info.Duration : null,
                isCaptionFallback ? null : info.Identity,
                SourceAppId: MemoryPlayerSourceId);
            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, ShowLyrics);
            if (!IsCurrentLookup()) return;

            _lyricsCache.Set(info.Identity, result);
            ShowLyrics(result);
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        catch
        {
            if (IsCurrentLookup())
                _lyricsCache.Set(info.Identity, _currentSnapshot?.Lyrics);
        }
        finally
        {
            lock (_lookupGate)
            {
                if (ReferenceEquals(lookup, _lyricsLookup)) _lyricsLookup = null;
            }
            lookup.Dispose();
        }
    }
}
