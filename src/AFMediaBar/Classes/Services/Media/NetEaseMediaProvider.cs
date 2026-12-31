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
    internal const string CaptionIdentityPrefix = "caption:";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(233);
    private const int ActiveReadRetries = 2;
    internal static TimeSpan TrackReadWindow => TimeSpan.FromMilliseconds(
        ActiveReadRetries * ScalePollDelay((int)PollInterval.TotalMilliseconds) + 200);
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
        "网易云音乐电脑版",
        "網易雲音樂電腦版",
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

    private readonly Dispatcher _dispatcher;
    private readonly LyricsService _lyricsService;
    private readonly OnlineArtworkService _onlineArtworkService;
    private readonly RunningPlayerDiagnosticService? _diagnosticService;
    private readonly ProviderArtworkCache _artworkCache = new();
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly object _memoryGate = new();
    private int _resetRetry;
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private CancellationTokenSource? _lyricsLookup;
    private CancellationTokenSource? _cancellation;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private volatile MemoryPruneLevel _pruneLevel;
    private NetEase? _memoryPlayer;
    private int _memoryPlayerId;
    private int _failedMemoryPlayerId;
    private long _failedMemoryCreation;
    private int _memoryFailureCount;
    private long _nextMemoryRetryAt;
    private bool _canSendTransport;
    private sealed record SystemControls(bool Play, bool Pause, bool Previous, bool Next);
    private volatile SystemControls? _systemControls;
    // PlayerInfo is a multi-field value type. Polls, readbacks and pruning run on different threads.
    private readonly Lock _infoGate = new();
    private PlayerInfo? _currentInfo;
    private PlayerInfo? _identifiedTrack;
    private string? _trackCacheKey;
    private volatile string? _retryTrackKey;
    private int _trackReadRetriesLeft;
    private PlayerInfo? CurrentInfo
    {
        get { lock (_infoGate) return _currentInfo; }
        set
        {
            lock (_infoGate)
            {
                _currentInfo = value;
                if (value is null)
                {
                    _identifiedTrack = null;
                    _trackCacheKey = null;
                }
            }
        }
    }
    private string? _lastResolvedTitle;
    private readonly ProviderSnapshotState _snapshots = new();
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
                CurrentInfo = null;
                CancelLyricsLookup();
                _lyricsCache.Clear();
                _artworkCache.Clear();
                PublishSnapshot(null);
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

    /// <summary>
    /// 判断来源标识是否属于网易云音乐。
    /// Determines whether the source identifier belongs to NetEase Cloud Music.
    /// </summary>
    public bool CanHandle(string sourceId) =>
        NetEaseTransport.IsSource(sourceId);

    internal static bool MatchesSystemRecording(MediaSnapshot system, MediaSnapshot sample)
    {
        if (!TitlesMatch(system.Title, sample.Title) || RecordingAlbum.Conflicts(system.LyricsAlbum, sample.LyricsAlbum))
            return false;
        return TrackMetadataNormalizer.HaveCompatibleArtists(system.Artist, sample.Artist);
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
    public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default) =>
        TryExecuteCommandAsync(command, static () => true, cancellationToken);

    internal async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, Func<bool> canSend,
        CancellationToken cancellationToken = default)
    {
        var verb = command switch
        {
            MediaTransportCommand.Play => "play",
            MediaTransportCommand.Pause => "pause",
            MediaTransportCommand.TogglePlayPause => _snapshots.Current?.IsPlaying == true ? "pause" : "play",
            MediaTransportCommand.Previous => "previous",
            MediaTransportCommand.Next => "next",
            _ => null
        };
        if (verb is null)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        bool Current() => !_isDisposed && !cancellationToken.IsCancellationRequested && canSend();
        if (!Current()) return false;
        var playerId = ResolveLivePlayerId();
        return playerId > 0 && await NetEaseTransport.TrySendAsync(verb, playerId, Current).ConfigureAwait(false) == true;
    }

    internal void PrewarmSeekTarget()
    {
        var playerId = ResolveLivePlayerId();
        if (playerId > 0)
            NetEaseProgress.PrewarmBarCache(playerId);
    }

    /// <summary>
    /// 确保指定网易云主进程已挂上内存读取器；轮询线程因重启、剪枝竞态或瞬时读取失败而释放读取器后，跳转路径可在此就地重连。
    /// Ensures a memory reader is attached to the given NetEase main process so the seek path can recover when the poller
    /// released it after a restart, prune race, or transient read failure.
    /// </summary>
    private bool TryEnsureMemoryReader(int processId, out string? failure)
    {
        failure = null;
        lock (_memoryGate)
        {
            if (_memoryPlayer is not null && _memoryPlayer.Validate(processId))
            {
                _memoryPlayerId = processId;
                return true;
            }

            try
            {
                var reader = new NetEase(processId);
                _memoryPlayer?.Dispose();
                _memoryPlayer = reader;
                _memoryPlayerId = processId;
                _failedMemoryPlayerId = 0;
                _memoryFailureCount = 0;
                _nextMemoryRetryAt = default;
                _canSendTransport = NetEaseTransport.CanSend(processId);
                return true;
            }
            catch (Exception ex)
            {
                failure = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }
    }

    private int ResolveLivePlayerId()
    {
        var playerId = _memoryPlayerId;
        if (playerId > 0 && NetEaseTransport.FindHostWindow(playerId) != 0)
            return playerId;

        var hwnd = NetEaseTransport.FindPrimaryHost();
        if (hwnd != IntPtr.Zero && NativeMethods.GetWindowThreadProcessId(hwnd, out var livePid) != 0 && livePid > 0)
            return livePid;

        return playerId;
    }

    async Task<bool> IControllableMediaSourceProvider.TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool>? stillSelected,
        CancellationToken cancellationToken) =>
        await TrySeekAsync(snapshot, positionSeconds, stillSelected).ConfigureAwait(false) == SeekDispatchResult.Verified;

    internal const double SeekDurationToleranceSeconds = 5.0;

    internal static bool SeekDurationsAgree(double displayed, double memory) =>
        memory > 0 && displayed > 0 && Math.Abs(memory - displayed) < SeekDurationToleranceSeconds;

    internal static bool CanDispatchSeek(
        MediaSnapshot snapshot,
        double positionSeconds,
        PlayerInfo? expectedInfo,
        MediaSnapshot? currentSnapshot,
        bool isDisposed = false) =>
        !isDisposed &&
        double.IsFinite(positionSeconds) &&
        snapshot.IsConnected && snapshot.CanSeek &&
        NetEaseTransport.IsSource(snapshot.SourceId) &&
        expectedInfo is { } expected &&
        !string.IsNullOrWhiteSpace(expected.Identity) &&
        !expected.Identity.StartsWith(CaptionIdentityPrefix, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(expected.Title) &&
        double.IsFinite(expected.Duration) &&
        expected.Duration > 0 &&
        currentSnapshot is { IsConnected: true, CanSeek: true, Duration: > 0 } current &&
        double.IsFinite(current.Duration) &&
        snapshot.NetEaseRecordingId == current.NetEaseRecordingId &&
        current.NetEaseRecordingId == expected.Identity &&
        NetEaseTransport.IsSource(current.SourceId) &&
        !string.IsNullOrWhiteSpace(snapshot.Title) &&
        !string.IsNullOrWhiteSpace(current.Title) &&
        double.IsFinite(snapshot.Duration) &&
        snapshot.Duration > 0 &&
        string.Equals(expected.Title, current.Title, StringComparison.Ordinal) &&
        string.Equals(expected.Artists, current.Artist, StringComparison.Ordinal) &&
        Math.Abs(expected.Duration - current.Duration) < 1.0 &&
        MatchesSystemRecording(snapshot, current) &&
        SeekDurationsAgree(snapshot.Duration, current.Duration);

    internal async Task<SeekDispatchResult> TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool>? stillSelected = null,
        Action<MediaSnapshot>? onConfirmed = null,
        bool allowPlayerWindow = false, bool dismissPromotion = false, CancellationToken cancellationToken = default)
    {
        var expectedSnapshot = CurrentInfo;
        var currentSnapshot = _snapshots.Current;
        if (!CanDispatchSeek(snapshot, positionSeconds, expectedSnapshot, currentSnapshot, _isDisposed))
        {
            AppLogService.Current?.Info("Transport",
                $"NetEase seek gate blocked: finite={double.IsFinite(positionSeconds)} connected={snapshot.IsConnected} " +
                $"source={snapshot.SourceId} info={expectedSnapshot is not null} " +
                $"current={currentSnapshot?.IsConnected}/{currentSnapshot?.CanSeek}/{currentSnapshot?.Duration:F2} " +
                $"snapshotDur={snapshot.Duration:F2}");
            return SeekDispatchResult.Failed;
        }

        var expected = expectedSnapshot!.Value;
        var current = currentSnapshot!;

        bool IsUiStillSelected() => !_dispatcher.HasShutdownStarted && !cancellationToken.IsCancellationRequested &&
            (stillSelected?.Invoke() ?? true);

        if (!IsUiStillSelected())
        {
            AppLogService.Current?.Info("Transport", "NetEase seek gate blocked: selection superseded before dispatch");
            return SeekDispatchResult.Failed;
        }

        var playerId = ResolveLivePlayerId();
        if (playerId <= 0)
        {
            AppLogService.Current?.Info("Transport",
                $"NetEase seek gate blocked: no live player id (memory={_memoryPlayerId})");
            return SeekDispatchResult.Failed;
        }

        // The memory clock is the only trustworthy readback for NetEase (its SMTC position is ignored on seek).
        // Re-attach on demand when the poller left the reader detached (restart, prune race, transient read failure).
        if (!TryEnsureMemoryReader(playerId, out var attachFailure))
        {
            AppLogService.Current?.Info("Transport",
                $"NetEase seek gate blocked: memory reader unavailable (pid={playerId}, reason={attachFailure})");
            return SeekDispatchResult.Failed;
        }

        var memoryPlayerId = playerId;
        var target = Math.Clamp(positionSeconds, 0, current.Duration);

        bool TryReadClock(out double pos, out double dur, out bool paused)
        {
            lock (_memoryGate)
            {
                if (_memoryPlayerId == memoryPlayerId && _memoryPlayer is not null &&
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
        {
            AppLogService.Current?.Info("Transport",
                $"NetEase seek gate blocked: no live clock for the displayed track (pid={memoryPlayerId}, id={expected.Identity})");
            return SeekDispatchResult.Failed;
        }

        var seekResult = await NetEaseProgress.TrySeekAsync(
            playerId,
            target,
            current.Duration,
            initialPosition,
            IsSameTrack,
            TryReadClock,
            _canSendTransport,
            allowPlayerWindow, dismissPromotion, cancellationToken).ConfigureAwait(false);

        if (!seekResult.Confirmed)
            return UnconfirmedSeekResult(seekResult, _canSendTransport, allowPlayerWindow || dismissPromotion, IsSameTrack());

        // The poller owns CurrentInfo. Update only the clock on the latest sample, retaining artwork
        // and lyrics which may have arrived while the player was processing the seek.
        MediaSnapshot? confirmed;
        lock (_infoGate)
        {
            confirmed = CommitSeekReadback(_snapshots, snapshot, _currentInfo, seekResult, _isDisposed);
        }
        if (confirmed is null) return SeekDispatchResult.Failed;
        if (onConfirmed is null) NotifySnapshot(confirmed);
        else onConfirmed(confirmed);
        return SeekDispatchResult.Verified;
    }

    internal static SeekDispatchResult UnconfirmedSeekResult(NetEaseSeekResult result, bool canSendTransport,
        bool explicitRetry, bool stillSelected)
    {
        if (!stillSelected || explicitRetry || result.Confirmed ||
            (result.Dispatched && !result.FollowedNaturalClock)) return SeekDispatchResult.Failed;
        if (result.PromotionBlocked) return SeekDispatchResult.NetEasePromotionBlocked;
        return canSendTransport
            ? SeekDispatchResult.NetEaseWindowRequired
            : SeekDispatchResult.Failed;
    }

    internal static MediaSnapshot? CommitSeekReadback(
        ProviderSnapshotState samples, MediaSnapshot displayed, PlayerInfo? info, NetEaseSeekResult result, bool disposed)
    {
        var latest = samples.Current;
        if (!result.Confirmed || latest is null ||
            !CanDispatchSeek(displayed, result.PositionSeconds, info, latest, disposed) ||
            !SeekDurationsAgree(result.DurationSeconds, latest.Duration))
            return null;

        var updated = latest with
        {
            Position = result.PositionSeconds,
            Duration = result.DurationSeconds,
            IsPlaying = !result.IsPaused,
            TimelineUpdatedAt = result.ObservedAt
        };
        // The poller can run while CEF is returning to its minimized layout. Keep its
        // newer sample only when it corroborates an already confirmed live readback.
        if (latest.TimelineUpdatedAt > result.ObservedAt)
            return FollowsConfirmedClock(latest, updated) ? latest : null;

        return samples.TryCommit(updated, latest) ? updated : null;
    }

    internal MediaSnapshot? CurrentReadback(MediaSnapshot confirmed)
    {
        var latest = _snapshots.Current;
        return !_isDisposed && latest is not null && !string.IsNullOrWhiteSpace(confirmed.NetEaseRecordingId) &&
            latest.NetEaseRecordingId == confirmed.NetEaseRecordingId && latest.SourceId == confirmed.SourceId &&
            latest.Title == confirmed.Title && latest.Artist == confirmed.Artist && FollowsConfirmedClock(latest, confirmed)
            ? latest : null;
    }

    private static bool FollowsConfirmedClock(MediaSnapshot latest, MediaSnapshot confirmed)
    {
        var elapsed = latest.TimelineUpdatedAt - confirmed.TimelineUpdatedAt;
        if (elapsed < TimeSpan.Zero || elapsed > PollInterval || !latest.IsConnected || !latest.CanSeek ||
            latest.IsPlaying != confirmed.IsPlaying || latest.Duration != confirmed.Duration)
            return false;
        if (elapsed == TimeSpan.Zero || !latest.IsPlaying)
            return latest.Position == confirmed.Position;

        // Bound clock quantization, never accept a reversal or a second jump.
        var advance = latest.Position - confirmed.Position;
        return advance >= 0 && Math.Abs(advance - elapsed.TotalSeconds) <= 0.08;
    }

    /// <summary>
    /// 幂等启动来源轮询；重复调用不会创建额外计时器。
    /// Idempotently starts source polling without creating additional timers on repeated calls.
    /// </summary>
    private bool CanPoll() => !_isDisposed && _pruneLevel < MemoryPruneLevel.DisplayOff &&
        MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);

    public void Start()
    {
        MediaProviderPolling.Start(ref _cancellation, CanPoll, PollAsync);
    }

    /// <inheritdoc />
    public void ForceRefreshNow()
    {
        if (!CanPoll())
        {
            return;
        }

        Interlocked.Exchange(ref _resetRetry, 1);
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

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "netease-source";

    internal int CachedArtworkCount => _artworkCache.Count;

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
        _pruneLevel = level;
        if (_isDisposed)
        {
            return;
        }

        if (level != MemoryPruneLevel.None) _retryTrackKey = null;
        if (level == MemoryPruneLevel.Idle) TrimCachesToActiveTrack();

        if (level >= MemoryPruneLevel.DisplayOff)
        {
            StopPolling();
            _artworkCache.Clear();
            CancelLyricsLookup();
            _lyricsCache.Clear();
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
    void IPanelIdleMemoryPrunable.PruneAfterPanelIdle()
    {
        // A disconnected publication also calls this hook. The bounded retry
        // already trimmed to its recording before publishing null.
        if (_retryTrackKey is null || _pruneLevel != MemoryPruneLevel.None) TrimCachesToActiveTrack();
    }

    internal void TrimCachesToActiveTrack()
    {
        if (_isDisposed)
        {
            return;
        }

        if (CurrentInfo is not { } currentInfo || _snapshots.Current is not { IsConnected: true })
        {
            _artworkCache.Clear();
            _lyricsCache.Clear();
            return;
        }

        TrimCachesToTrack(currentInfo, TrackCacheKey(currentInfo));
    }

    private void TrimCachesToTrack(PlayerInfo currentInfo, string trackKey)
    {
        var artworkKey = ArtworkKey(currentInfo, trackKey);
        if (!string.IsNullOrWhiteSpace(artworkKey))
        {
            _artworkCache.TrimToActive(artworkKey);
        }
        else
        {
            _artworkCache.Clear();
        }

        if (_lyricsCache.TryGetValue(trackKey, out _)) _lyricsCache.TrimToCount(1);
        else _lyricsCache.Clear();
    }

    /// <summary>
    /// 停止轮询并释放内存读取器，保留提供器本身可再次启动。
    /// Stops polling and releases the memory reader while keeping the provider restartable.
    /// </summary>
    private void StopPolling()
    {
        _retryTrackKey = null;
        MediaProviderPolling.Stop(ref _cancellation);
    }

    private async Task PollAsync(CancellationTokenSource cancellation, CancellationToken token)
    {
        try
        {
            await _pollGate.WaitAsync().ConfigureAwait(false);
            while (ReferenceEquals(Volatile.Read(ref _cancellation), cancellation) &&
                   !token.IsCancellationRequested && CanPoll())
            {
                int delay;
                {
                    if (Interlocked.Exchange(ref _resetRetry, 0) != 0)
                    {
                        lock (_memoryGate)
                        {
                            _failedMemoryPlayerId = 0;
                            _memoryFailureCount = 0;
                            _nextMemoryRetryAt = default;
                        }
                    }
                    if (token.IsCancellationRequested) break;
                    if (!ReferenceEquals(Volatile.Read(ref _cancellation), cancellation)) break;
                    var previousReader = _memoryPlayer;
                    bool retryCaption = false;
                    PlayerInfo? playerInfo = null;
                    try
                    {
                        playerInfo = ReadMemoryPlayerInfo(token, out retryCaption);
                    }
                    catch (Exception error) when (!token.IsCancellationRequested)
                    {
                        if (_memoryPlayerId > 0)
                            DelayMemoryRetry(_memoryPlayerId, PlayerWindowAccess.CreationTime(_memoryPlayerId), error);
                        ResetMemoryPlayer();
                    }

                    if (token.IsCancellationRequested) break;
                    if (!ReferenceEquals(Volatile.Read(ref _cancellation), cancellation)) break;
                    if (playerInfo is { } info)
                    {
                        _lastResolvedTitle = info.Title;
                        PublishPlayerInfo(info, DateTimeOffset.UtcNow, token);
                        delay = !info.Pause
                            ? ScalePollDelay(_pollIntervalMilliseconds)
                            : Math.Max(_pollIntervalMilliseconds, PausedPollIntervalMilliseconds);
                    }
                    else
                    {
                        delay = PublishMissingTrack(retryCaption ||
                            previousReader is not null && ReferenceEquals(previousReader, _memoryPlayer),
                            _memoryPlayer?.IsAwaitingMetadataFallback == true);
                    }
                }
                await WaitNextPollAsync(delay, token).ConfigureAwait(false);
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
            ResetMemoryPlayer(clearFailureBackoff: _isDisposed);
            _pollGate.Release();
            Interlocked.CompareExchange(ref _cancellation, null, cancellation);
            cancellation.Dispose();
        }
    }

    internal int PublishMissingTrack(bool sameReader, bool awaitingMetadata)
    {
        // The verified reader can briefly lose its track during a handoff. Retire
        // the transport immediately. Two normal reads cover the player's 450 ms
        // metadata rewrite even when the first retry is also empty.
        bool canRetry = sameReader && _pruneLevel == MemoryPruneLevel.None;
        if (canRetry && _retryTrackKey is not null && _trackReadRetriesLeft > 0)
        {
            _trackReadRetriesLeft--;
            return ScalePollDelay(_pollIntervalMilliseconds);
        }
        var previous = canRetry &&
            _snapshots.Current is { IsConnected: true, IsPlaying: true } ? CurrentInfo : null;
        var retryKey = previous is { Pause: false } playing ? TrackCacheKey(playing) : null;
        _retryTrackKey = retryKey;
        CurrentInfo = null;
        if (retryKey is not null && previous is { } last)
        {
            _trackReadRetriesLeft = ActiveReadRetries - 1;
            TrimCachesToTrack(last, retryKey);
        }
        else
        {
            _artworkCache.Clear();
            _lyricsCache.Clear();
        }
        CancelLyricsLookup();
        PublishSnapshot(null);
        return retryKey is not null || awaitingMetadata
            ? ScalePollDelay(_pollIntervalMilliseconds)
            : Math.Max(_pollIntervalMilliseconds, IdlePollIntervalMilliseconds);
    }

    private static int ScalePollDelay(int baseMilliseconds)
    {
        double multiplier = Math.Max(1.0, HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier);
        return Math.Max(baseMilliseconds, (int)Math.Round(baseMilliseconds * multiplier));
    }

    private PlayerInfo? ReadMemoryPlayerInfo(CancellationToken token, out bool retryCaption)
    {
        retryCaption = false;
        var hwnd = NetEaseTransport.FindPrimaryHost();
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

        var now = Environment.TickCount64;
        lock (_memoryGate)
        {
            token.ThrowIfCancellationRequested();
            if (_memoryPlayer is null || !_memoryPlayer.Validate(processId))
            {
                var created = PlayerWindowAccess.CreationTime(processId);
                if (_failedMemoryPlayerId == processId && created == _failedMemoryCreation && now < _nextMemoryRetryAt)
                {
                    var fallback = TryReadWindowCaptionFallback(hwnd, processId, out var unavailable);
                    retryCaption = unavailable && created > 0 && processId == _memoryPlayerId;
                    return fallback;
                }

                _memoryPlayer?.Dispose();
                _memoryPlayer = null;
                try
                {
                    _memoryPlayer = new NetEase(processId);
                    _memoryPlayerId = processId;
                    _canSendTransport = NetEaseTransport.CanSend(processId);
                }
                catch (Exception ex)
                {
                    DelayMemoryRetry(processId, created, ex);
                    return TryReadWindowCaptionFallback(hwnd, processId, out _);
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
            PlayerInfo? memorySample;
            try
            {
                memorySample = _memoryPlayer.GetPlayerInfo(expectedTitle, expectedArtist,
                    string.Equals(expectedTitle, _sessionSnapshot.Title, StringComparison.OrdinalIgnoreCase) ? _sessionSnapshot.LyricsAlbum : null);
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                // Keep the failed reader's backoff. A verified, audible caption
                // can take over now, without waiting for the idle poll or inventing a clock.
                DelayMemoryRetry(processId, PlayerWindowAccess.CreationTime(processId), error);
                ResetMemoryPlayer();
                if (error is UnauthorizedAccessException || NativeMethods.GetWindowThreadProcessId(hwnd, out var owner) == 0 ||
                    owner != processId) return null;
                return TryReadWindowCaptionFallback(hwnd, processId, out _, requireActiveAudio: true);
            }
            // Some player builds can open the memory reader but give no usable track. A verified
            // caption plus active local audio can still connect this source without inventing a clock.
            _failedMemoryPlayerId = 0;
            _memoryFailureCount = 0;
            _nextMemoryRetryAt = default;
            return memorySample ?? (string.IsNullOrWhiteSpace(caption) || _memoryPlayer.IsAwaitingMetadataFallback
                ? null
                : TryReadWindowCaptionFallback(hwnd, processId, out _, requireActiveAudio: true, knownCaption: caption));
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
        nint hwnd, int processId, out bool audioUnavailable, bool requireActiveAudio = false, string? knownCaption = null)
    {
        audioUnavailable = false;
        var session = _sessionSnapshot;
        if (HasTitledNetEaseSession(session))
            return null;

        var caption = knownCaption ?? ReadWindowCaption(hwnd);
        if (string.IsNullOrWhiteSpace(caption) || StaticWindowTitles.Contains(caption.Trim()))
            return null;

        var audio = _diagnosticService?.CheckPlayerAudio("cloudmusic");
        audioUnavailable = _diagnosticService is not null && audio is null;
        if (audioUnavailable) return null;
        var info = CreateCaptionFallback(session, caption, audio == true, requireActiveAudio);
        if (info is null)
            return null;

        _memoryPlayerId = processId;
        _canSendTransport = NetEaseTransport.CanSend(processId);
        return info;
    }

    // A real song can be named Loading. Never discard a track with a clock,
    // album or credited artist, or classify a different player's metadata.
    internal static bool IsLoadingShell(string? source, string? title, string? artist, string? album, double duration)
    {
        if (duration > 0 || string.IsNullOrWhiteSpace(title) || !NetEaseTransport.IsSource(source)) return false;
        var name = title.Trim().TrimEnd('.', '…', '。').TrimEnd();
        return (name.Equals("Loading", StringComparison.OrdinalIgnoreCase) || name is "加载中" or "載入中") &&
            MissingCredit(artist) && MissingCredit(album);

        static bool MissingCredit(string? value) =>
            string.IsNullOrWhiteSpace(value) || StaticWindowTitles.Contains(value.Trim());
    }

    // A missing title is also a reason to recover. Do not label it a song or
    // query an empty title, even if Windows has already published the clock.
    internal static bool NeedsTrackRecovery(string? source, string? title, string? artist, string? album, double duration) =>
        NetEaseTransport.IsSource(source) &&
        (string.IsNullOrWhiteSpace(title) || IsLoadingShell(source, title, artist, album, duration));

    private static bool HasTitledNetEaseSession(MediaSnapshot session) =>
        session.IsConnected && NetEaseTransport.IsSource(session.SourceId) &&
        !string.IsNullOrWhiteSpace(session.Title) &&
        !IsLoadingShell(session.SourceId, session.Title, session.Artist, null, session.Duration);

    internal static PlayerInfo? CreateCaptionFallback(
        MediaSnapshot session, string? caption, bool isActivelyPlaying, bool requireActiveAudio)
    {
        if (HasTitledNetEaseSession(session) || (requireActiveAudio && !isActivelyPlaying)) return null;
        if (!TryParseWindowCaption(caption, out var title, out var artist))
        {
            if (!isActivelyPlaying || string.IsNullOrWhiteSpace(caption) ||
                StaticWindowTitles.Contains(caption.Trim()) || caption.Contains(" - ", StringComparison.Ordinal) ||
                IsLoadingShell(MemoryPlayerSourceId, caption, null, null, 0)) return null;
            title = caption.Trim();
            artist = string.Empty;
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

    private void DelayMemoryRetry(int pid, long created, Exception error)
    {
        bool first = pid != _failedMemoryPlayerId || created != _failedMemoryCreation;
        _failedMemoryPlayerId = pid;
        _failedMemoryCreation = created;
        _memoryFailureCount = first ? 1 : Math.Min(_memoryFailureCount + 1, MemoryRetryBackoff.Length);
        var delay = MemoryRetryBackoff[_memoryFailureCount - 1];
        _nextMemoryRetryAt = Environment.TickCount64 + (long)delay.TotalMilliseconds;
        if (first)
            AppLogService.Current?.Warn("NetEase", $"Player state unavailable, retry in {delay.TotalSeconds:0}s ({error.GetType().Name}).");
    }

    private void ResetMemoryPlayer(bool clearFailureBackoff = false)
    {
        lock (_memoryGate)
        {
            _memoryPlayer?.Dispose();
            _memoryPlayer = null;
            _memoryPlayerId = 0;
            _canSendTransport = false;
            _retryTrackKey = null;
            CurrentInfo = null;
            _lastResolvedTitle = null;
            if (clearFailureBackoff)
            {
                _failedMemoryPlayerId = 0;
                _memoryFailureCount = 0;
                _nextMemoryRetryAt = default;
            }
        }
        CancelLyricsLookup();
        _version++;
    }

    // BUG-655: SMTC fallback labels can advance before the desktop player changes its ID.
    // Do not lend the previous recording to lyrics, favorites, artwork or seek during that gap.
    internal static PlayerInfo ResolveRecording(PlayerInfo identified, PlayerInfo sample)
    {
        if (sample.HasCatalogMetadata || identified.Identity != sample.Identity) return sample;
        bool differentAlbum = identified.Album != sample.Album && !string.IsNullOrWhiteSpace(identified.Album) &&
            !string.IsNullOrWhiteSpace(sample.Album) &&
            !string.Equals(identified.Album.Trim(), sample.Album.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!differentAlbum &&
            ((identified.Title == sample.Title && identified.Artists == sample.Artists) ||
             (TitlesMatch(identified.Title, sample.Title) &&
              TrackMetadataNormalizer.HaveCompatibleArtists(identified.Artists, sample.Artists))))
            return sample;

        return sample with
        {
            Identity = $"{CaptionIdentityPrefix}{sample.Title}\u001f{sample.Artists}",
            Cover = sample.Cover == identified.Cover ? string.Empty : sample.Cover,
            Url = string.Empty
        };
    }

    internal static string TrackCacheKey(PlayerInfo item) =>
        string.Join('\u001f', item.Identity, item.Title, item.Artists, item.Album);

    private static string ArtworkKey(PlayerInfo item, string trackKey) =>
        !string.IsNullOrWhiteSpace(item.Cover) ? item.Cover : trackKey;

    private static bool SameTrack(PlayerInfo left, PlayerInfo right) =>
        left.Identity == right.Identity && left.Title == right.Title &&
        left.Artists == right.Artists && left.Album == right.Album;

    internal void PublishPlayerInfo(PlayerInfo info, DateTimeOffset sampledAt, CancellationToken token)
    {
        bool changed;
        int version;
        string trackKey;
        lock (_infoGate)
        {
            if (token.IsCancellationRequested || _isDisposed) return;
            if (info.HasCatalogMetadata || _identifiedTrack is not { } identified || info.Identity != identified.Identity)
                _identifiedTrack = info;
            else
                info = ResolveRecording(identified, info);
            changed = _currentInfo is not { } previous || !SameTrack(previous, info);
            if (changed || _currentInfo?.Cover != info.Cover) _version++;
            version = _version;
            _currentInfo = info;
            if (changed) _trackCacheKey = null;
            trackKey = _trackCacheKey ??= TrackCacheKey(info);
        }
        if (changed) CancelLyricsLookup();

        if (_retryTrackKey is { } retryKey && retryKey != trackKey)
        {
            _artworkCache.Clear();
            _lyricsCache.Clear();
        }
        var artworkKey = ArtworkKey(info, trackKey);
        var artwork = _artworkCache.Select(artworkKey);
        var hasCachedLyrics = _lyricsCache.TryGetValue(trackKey, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null)
            lyrics = _snapshots.Current?.Lyrics;
        PublishSnapshot(CreateSnapshot(info, sampledAt, artwork, lyrics));
        _retryTrackKey = null;
        if (artwork is null && _artworkCache.TryBeginLoad(artworkKey, token, out var artworkToken))
            _ = LoadArtworkAsync(artworkKey, info, version, artworkToken);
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
                _ = LoadLyricsAsync(info, trackKey, lookup);
            }
        }
    }

    private MediaSnapshot CreateSnapshot(PlayerInfo info, DateTimeOffset sampledAt, ImageSource? artwork, LyricsResult? lyrics)
    {
        var controls = _systemControls;
        var playerId = ResolveLivePlayerId();
        var isForeground = _canSendTransport && NetEaseProgress.IsMainWindowForeground(playerId);
        var directTransport = NetEaseTransport.CanControlBackground(playerId) || isForeground;
        var canPlayPause = (controls is not null && (info.Pause ? controls.Play : controls.Pause)) || directTransport;
        var canSkipPrevious = (controls?.Previous == true) || directTransport;
        var canSkipNext = (controls?.Next == true) || directTransport;
        return new(
            true,
            !info.Pause,
            canPlayPause,
            canSkipPrevious,
            canSkipNext,
            info.Title,
            info.Artists,
            MemoryPlayerSourceId,
            MediaSourceNameFormatter.GetDisplayName(MemoryPlayerSourceId, Translations.Get("Service.MediaSource.Unknown")),
            artwork,
            lyrics,
            info.Schedule,
            info.Duration,
            CanReportSeekable(info.Duration, NetEaseProgress.CanSeek(playerId), _canSendTransport,
                hasRecordingId: !string.IsNullOrWhiteSpace(info.Identity) &&
                    !info.Identity.StartsWith(CaptionIdentityPrefix, StringComparison.Ordinal)),
            false,
            MediaRepeatMode.Unavailable,
            1,
            sampledAt) { NetEaseRecordingId = info.Identity, LyricsAlbum = info.Album };
    }

    internal static bool CanReportSeekable(
        double duration,
        bool rendererSeekable,
        bool canSendTransport,
        bool hasRecordingId) =>
        double.IsFinite(duration) && duration > 0 && hasRecordingId &&
        (rendererSeekable || canSendTransport);

    private void PublishSnapshot(MediaSnapshot? snapshot, MediaSnapshot? expected = null)
    {
        if (_isDisposed || _dispatcher.HasShutdownStarted || !_snapshots.TryCommit(snapshot, expected))
            return;

        NotifySnapshot(snapshot);
    }

    private void NotifySnapshot(MediaSnapshot? snapshot)
    {
        if (_dispatcher.HasShutdownStarted) return;
        void Notify()
        {
            if (!_isDisposed && ReferenceEquals(_snapshots.Current, snapshot))
                SnapshotChanged?.Invoke(this, snapshot);
        }

        _dispatcher.BeginInvoke(Notify, DispatcherPriority.Background);
    }

    private async Task LoadArtworkAsync(string artworkKey, PlayerInfo info, int version, CancellationToken token)
    {
        try
        {
            ImageSource? artwork = !string.IsNullOrWhiteSpace(info.Cover)
                ? await ArtworkLoader.GetImageFromUrlAsync(info.Cover, token)
                : null;
            artwork ??= await _onlineArtworkService.GetArtworkForSourceAsync(PrimarySourceId, info.Title, info.Artists, info.Album, token);
            var current = _snapshots.Current;
            if (!token.IsCancellationRequested && !_isDisposed && version == _version &&
                CurrentInfo is { } currentInfo &&
                SameTrack(currentInfo, info) && currentInfo.Cover == info.Cover)
            {
                if (_artworkCache.Record(artworkKey, artwork) && artwork is not null && current is not null)
                {
                    PublishSnapshot(current with { Artwork = artwork }, current);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch
        {
            if (!token.IsCancellationRequested && !_isDisposed && version == _version &&
                CurrentInfo is { } currentInfo &&
                SameTrack(currentInfo, info) && currentInfo.Cover == info.Cover)
            {
                _artworkCache.Record(artworkKey, null);
            }
        }
        finally
        {
            _artworkCache.EndLoad(artworkKey);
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

    private async Task LoadLyricsAsync(PlayerInfo info, string trackKey, CancellationTokenSource lookup)
    {
        bool IsCurrentLookup()
        {
            lock (_lookupGate)
            {
                return !_isDisposed && ReferenceEquals(lookup, _lyricsLookup) && !lookup.IsCancellationRequested &&
                    CurrentInfo is { } current && SameTrack(current, info);
            }
        }

        void ShowLyrics(LyricsResult? result)
        {
            if (_snapshots.Current is { } current && IsCurrentLookup() && !ReferenceEquals(result, current.Lyrics))
                PublishSnapshot(current with { Lyrics = result }, current);
        }

        LyricsCache.Binding? binding = null;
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
            binding = new LyricsCache.Binding(request);
            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, ShowLyrics);
            if (!IsCurrentLookup()) return;

            _lyricsCache.Set(trackKey, result, binding);
            ShowLyrics(result);
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        catch
        {
            if (binding is not null && IsCurrentLookup())
                _lyricsCache.Set(trackKey, _snapshots.Current?.Lyrics, binding);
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
