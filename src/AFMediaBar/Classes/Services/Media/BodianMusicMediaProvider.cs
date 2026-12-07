using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 波点音乐（<c>bodian_pc.exe</c>）独立媒体来源提供器。
/// 波点音乐 PC 端（Flutter + libmpv）未接入 Windows SMTC，隐藏至托盘时 UIA 树也会清空；本提供器通过增量读取
/// <c>bdlog\log_0.log</c> 与只读快照查询 <c>songDB.db</c> 获取曲目元数据、封面与实时播放状态，通过向主窗口投递
/// <c>WM_HOTKEY</c> 实现无焦点抢占的托盘安全播控，并复用 Melos 歌词管线（优先 QQ 音乐同曲库词源）与在线封面回退。
/// Standalone media-source provider for Bodian Music (<c>bodian_pc.exe</c>).
/// Because the Flutter + libmpv desktop client exposes no Windows SMTC session and clears its UIA tree when hidden to
/// the tray, this provider incrementally tails <c>bdlog\log_0.log</c> with a read-only <c>songDB.db</c> snapshot for
/// metadata and playback state, dispatches tray-safe <c>WM_HOTKEY</c> transport controls without stealing focus, and
/// enriches artwork and synced lyrics via Melos's online pipeline (promoting QQ Music for TME catalog alignment).
/// </summary>
public sealed class BodianMusicMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    internal const string BodianSourceId = "bodian_pc.exe";
    internal const string BodianProviderKey = "provider:bodian";

    private const int ActivePollMilliseconds = 450;
    private const int PausedPollMilliseconds = 1_500;
    private const int NotRunningPollMilliseconds = 5_000;
    private const int IdlePollMilliseconds = 2_500;
    private const int ArtworkCacheCapacity = 4;

    private readonly Dispatcher _dispatcher;
    private readonly LyricsService _lyricsService;
    private readonly OnlineArtworkService _onlineArtworkService;
    private readonly ApplicationVolumeService? _audioVolumes;
    private readonly BodianLocalStateReader _reader;
    private readonly object _artworkCacheGate = new();
    private LruCache<string, ImageSource?>? _artworkCache;
    private readonly ConcurrentDictionary<string, byte> _pendingArtwork = new(StringComparer.Ordinal);
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();

    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _lyricsLookup;
    private string? _currentTrackKey;
    private MediaSnapshot? _currentSnapshot;
    private BodianPreferences _lastPreferences = new(HotkeyOpenMedium: true, SongMode: 0);
    private bool? _lastObservedPlaying;
    private bool? _intentPlaying;
    private DateTimeOffset _intentExpiresUtc;
    private DateTimeOffset _lastAudioProbeUtc;
    private bool _cachedAudioActive;
    private bool _hasReportedAvailability;
    private int _version;
    private volatile bool _nativeActive;
    private volatile bool _isDisposed;
    private volatile int _pollIntervalMilliseconds = ActivePollMilliseconds;

    /// <summary>当波点音乐快照变化时触发。/ Raised when the Bodian Music snapshot changes.</summary>
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    /// <inheritdoc />
    public string ProviderKey => BodianProviderKey;

    /// <inheritdoc />
    public string PrimarySourceId => BodianSourceId;

    /// <inheritdoc />
    public string PruneParticipantName => "bodian-source";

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
    /// 创建波点音乐媒体来源提供器。
    /// Creates the Bodian Music media-source provider.
    /// </summary>
    public BodianMusicMediaProvider(
        LyricsService lyricsService,
        OnlineArtworkService? onlineArtworkService = null,
        ApplicationVolumeService? audioVolumes = null)
        : this(
            lyricsService,
            onlineArtworkService ?? new OnlineArtworkService(),
            audioVolumes,
            new BodianLocalStateReader(),
            Application.Current.Dispatcher)
    {
    }

    internal BodianMusicMediaProvider(
        LyricsService lyricsService,
        OnlineArtworkService onlineArtworkService,
        ApplicationVolumeService? audioVolumes,
        BodianLocalStateReader reader,
        Dispatcher dispatcher)
    {
        _lyricsService = lyricsService;
        _onlineArtworkService = onlineArtworkService;
        _audioVolumes = audioVolumes;
        _reader = reader;
        _dispatcher = dispatcher;
        SettingsManager.SettingsChanged += OnSettingsChanged;
    }

    /// <inheritdoc />
    public bool CanHandle(string sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.BodianIdFragments);

    /// <inheritdoc />
    public void UpdateSessionSnapshot(MediaSnapshot snapshot)
    {
        bool native = snapshot.IsConnected && CanHandle(snapshot.SourceId);
        if (native == _nativeActive)
        {
            return;
        }

        _nativeActive = native;
        if (native)
        {
            StopPolling();
            ClearActiveTrack();
        }
        else
        {
            Start();
            SignalWake();
        }
    }

    /// <inheritdoc />
    public void Start()
    {
        if (_isDisposed || _nativeActive || _cancellation is not null)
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
        }

        if (level >= MemoryPruneLevel.DisplayOff)
        {
            StopPolling();
            return;
        }

        _pollIntervalMilliseconds = level == MemoryPruneLevel.Idle
            ? IdlePollMilliseconds
            : ActivePollMilliseconds;
        if (!_nativeActive)
        {
            Start();
            SignalWake();
        }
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
        if (_nativeActive || string.IsNullOrEmpty(activeKey) || _currentSnapshot is not { IsConnected: true })
        {
            ClearArtworkCache();
            _lyricsCache.Clear();
            return;
        }

        TrimArtworkCache(activeKey);
        _lyricsCache.TryGetValue(activeKey, out _);
        _lyricsCache.TrimToCount(1);
    }

    /// <inheritdoc />
    public void ForceRefreshNow()
    {
        if (_isDisposed || _nativeActive)
        {
            return;
        }

        _lastAudioProbeUtc = default;
        Start();
        SignalWake();
    }

    /// <inheritdoc />
    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        if (_isDisposed || _nativeActive || _currentSnapshot is not { IsConnected: true })
        {
            return false;
        }

        CancellationTokenSource linked;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        }
        catch (ObjectDisposedException) when (_isDisposed)
        {
            return false;
        }

        using (linked)
        {
            await _commandGate.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                if (_isDisposed || _nativeActive || _currentSnapshot is not { IsConnected: true })
                {
                    return false;
                }

                bool? knownPlaying;
                bool hotkeyEnabled;
                lock (_stateGate)
                {
                    var now = DateTimeOffset.UtcNow;
                    knownPlaying = now < _intentExpiresUtc && _intentPlaying.HasValue
                        ? _intentPlaying
                        : _lastObservedPlaying ?? _currentSnapshot?.IsPlaying;
                    hotkeyEnabled = _lastPreferences.HotkeyOpenMedium;
                }

                bool? wantedPlaying = command switch
                {
                    MediaTransportCommand.Play => true,
                    MediaTransportCommand.Pause => false,
                    MediaTransportCommand.TogglePlayPause => !(knownPlaying == true),
                    _ => null
                };

                var sent = await Task.Run(
                    () => BodianClientControls.Invoke(command, knownPlaying, hotkeyEnabled, linked.Token),
                    linked.Token).ConfigureAwait(false);
                if (!sent || _isDisposed || _nativeActive)
                {
                    return false;
                }

                lock (_stateGate)
                {
                    if (wantedPlaying.HasValue)
                    {
                        _intentPlaying = wantedPlaying;
                        _intentExpiresUtc = DateTimeOffset.UtcNow.AddMilliseconds(1800);
                    }
                    else
                    {
                        // Next/Previous triggers a brief mpv playing=false while Bodian runs checkRight + stream open,
                        // then auto-plays the new track. Keep playing=true during that short switch window so
                        // StandaloneMediaSelection never flickers back to an idle paused SMTC session.
                        _intentPlaying = true;
                        _intentExpiresUtc = DateTimeOffset.UtcNow.AddMilliseconds(2200);
                    }
                }

                SignalWake();
                return true;
            }
            catch (OperationCanceledException) when (_isDisposed || cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            finally
            {
                _commandGate.Release();
            }
        }
    }

    /// <inheritdoc />
    public Task<bool> TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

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
        StopPolling();
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _lifetime.Dispose();
        _wakeSignal.Dispose();
    }

    internal static string? TryBuildJpgFallbackUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var trimmed = url.Trim();
        var queryIdx = trimmed.IndexOf('?');
        var pathPart = queryIdx >= 0 ? trimmed[..queryIdx] : trimmed;
        var queryPart = queryIdx >= 0 ? trimmed[queryIdx..] : string.Empty;
        if (!pathPart.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var jpgPath = string.Concat(pathPart.AsSpan(0, pathPart.Length - 5), ".jpg");
        // Kuwo CDN serves /star/albumcover/800/*.webp as WebP-only, while /star/albumcover/500/*.jpg returns native JPEG.
        jpgPath = jpgPath.Replace("/star/albumcover/800/", "/star/albumcover/500/", StringComparison.OrdinalIgnoreCase);
        jpgPath = jpgPath.Replace("/star/albumcover/240/", "/star/albumcover/500/", StringComparison.OrdinalIgnoreCase);
        return string.Concat(jpgPath, queryPart);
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
        var cancellation = Interlocked.Exchange(ref _cancellation, null);
        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (LyricsCacheInvalidationPolicy.ShouldClearCache(e.PropertyName, e.ResetScope))
        {
            CancelLyricsLookup();
            _lyricsCache.Clear();
            SignalWake();
        }

        if (e.PropertyName == nameof(AppSettings.SmtcSourceFilter) ||
            e.ResetScope is SettingsResetScope.ExtraFeatures or SettingsResetScope.All)
        {
            SignalWake();
        }
    }

    private async Task PollAsync(CancellationTokenSource cancellation, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && !_isDisposed && !_nativeActive)
            {
                bool allowed = MediaSourceFilterPolicy.IsAllowed(BodianSourceId, SettingsManager.Current.SmtcSourceFilter);
                if (!allowed)
                {
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds), token).ConfigureAwait(false);
                    continue;
                }

                BodianWindowHandle? player;
                try
                {
                    player = BodianClientControls.FindPlayer(token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AppLogService.Current?.Info("BodianSource", $"FindPlayer failed: {ex.GetType().Name}");
                    player = null;
                }

                if (player is null)
                {
                    _reader.Reset();
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, NotRunningPollMilliseconds), token).ConfigureAwait(false);
                    continue;
                }

                var now = DateTimeOffset.UtcNow;
                bool hasActiveAudio = ProbeActiveAudioSession(now);
                var state = _reader.Read(player.ProcessId, player.ProcessStartUtc, hasActiveAudio, now);
                if (_isDisposed || _nativeActive)
                {
                    break;
                }

                if (state.Track is not null)
                {
                    PublishState(player, state, now, token);
                    var delay = state.IsPlaying == true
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
        catch (ObjectDisposedException) when (_isDisposed)
        {
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Warn("BodianSource", $"Poll loop stopped unexpectedly: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Interlocked.CompareExchange(ref _cancellation, null, cancellation);
            cancellation.Dispose();
        }
    }

    private static int ScalePollDelay(int baseMilliseconds)
    {
        double multiplier = Math.Max(1.0, HardwarePerformanceTierPolicy.CurrentBudget.MediaPollIntervalMultiplier);
        return Math.Max(baseMilliseconds, (int)Math.Round(baseMilliseconds * multiplier));
    }

    private bool ProbeActiveAudioSession(DateTimeOffset nowUtc)
    {
        if (_audioVolumes is null)
        {
            return false;
        }

        if (_lastObservedPlaying.HasValue && nowUtc - _lastAudioProbeUtc < TimeSpan.FromSeconds(2.5))
        {
            return _cachedAudioActive;
        }

        try
        {
            var active = _audioVolumes.GetActiveAudioProcessNames();
            _cachedAudioActive = active.Contains(BodianClientControls.ProcessName, StringComparer.OrdinalIgnoreCase);
            _lastAudioProbeUtc = nowUtc;
        }
        catch
        {
            _cachedAudioActive = false;
        }

        return _cachedAudioActive;
    }

    private void ClearActiveTrack()
    {
        lock (_stateGate)
        {
            _lastObservedPlaying = null;
            _intentPlaying = null;
            _intentExpiresUtc = default;
        }

        ClearArtworkCache();
        _lyricsCache.Clear();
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
        if (_isDisposed || _nativeActive)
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

    private void PublishState(BodianWindowHandle player, BodianLocalState state, DateTimeOffset nowUtc, CancellationToken token)
    {
        var track = state.Track!;
        var trackKey = $"{track.SongId}\u001f{track.Title}\u001f{track.Artist}\u001f{track.Album}\u001f{Math.Round(track.DurationSeconds)}";
        bool trackChanged = !string.Equals(_currentTrackKey, trackKey, StringComparison.Ordinal);
        if (trackChanged)
        {
            _currentTrackKey = trackKey;
            _version++;
            CancelLyricsLookup();
        }

        bool isPlaying;
        lock (_stateGate)
        {
            var wasPlayingOrTransitioning = _lastObservedPlaying == true ||
                                            (_intentPlaying == true && nowUtc < _intentExpiresUtc);
            _lastPreferences = state.Preferences;
            _lastObservedPlaying = state.IsPlaying;
            if (trackChanged)
            {
                if (wasPlayingOrTransitioning && state.IsPlaying != true)
                {
                    _intentPlaying = true;
                    _intentExpiresUtc = nowUtc.AddMilliseconds(2200);
                }
                else
                {
                    _intentPlaying = null;
                    _intentExpiresUtc = default;
                }
            }
            else if (_intentPlaying.HasValue && (nowUtc >= _intentExpiresUtc || state.IsPlaying == _intentPlaying))
            {
                _intentPlaying = null;
                _intentExpiresUtc = default;
            }

            isPlaying = (_intentPlaying ?? state.IsPlaying) == true;
        }

        var version = _version;
        var hasCachedArtwork = TryGetCachedArtwork(trackKey, out var artwork);
        var hasCachedLyrics = _lyricsCache.TryGetValue(trackKey, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null && !trackChanged)
        {
            lyrics = _currentSnapshot?.Lyrics;
        }

        bool canHotkeys = state.Preferences.HotkeyOpenMedium;
        bool canPlayPause = canHotkeys || (player.IsVisible && !player.IsMinimized);

        var snapshot = new MediaSnapshot(
            IsConnected: true,
            IsPlaying: isPlaying,
            CanPlayPause: canPlayPause,
            CanSkipPrevious: canHotkeys,
            CanSkipNext: canHotkeys,
            Title: track.Title,
            Artist: track.Artist,
            SourceId: BodianSourceId,
            SourceName: MediaSourceNameFormatter.GetDisplayName(BodianSourceId, Translations.Get("Service.MediaSource.Bodian")),
            Artwork: artwork,
            Lyrics: lyrics,
            Position: state.PositionSeconds,
            Duration: track.DurationSeconds,
            CanSeek: false,
            CanChangeRepeat: false,
            RepeatMode: MediaRepeatMode.Unavailable,
            PlaybackRate: 1,
            TimelineUpdatedAt: state.PositionSampledAt);

        if (isPlaying || _currentSnapshot is null ||
            snapshot != (_currentSnapshot with { TimelineUpdatedAt = snapshot.TimelineUpdatedAt }))
        {
            PublishSnapshot(snapshot);
        }

        if (!hasCachedArtwork && _pendingArtwork.TryAdd(trackKey, 0))
        {
            _ = LoadArtworkAsync(trackKey, track, version, token);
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
                _ = LoadLyricsAsync(trackKey, track, lookup);
            }
        }
    }

    private async Task LoadArtworkAsync(string trackKey, BodianTrackInfo track, int version, CancellationToken token)
    {
        try
        {
            ImageSource? image = null;
            if (!string.IsNullOrWhiteSpace(track.AlbumPicUrl))
            {
                image = await ArtworkLoader.GetImageFromUrlAsync(track.AlbumPicUrl, token).ConfigureAwait(false);
                if (image is null && TryBuildJpgFallbackUrl(track.AlbumPicUrl) is { } jpgUrl)
                {
                    image = await ArtworkLoader.GetImageFromUrlAsync(jpgUrl, token).ConfigureAwait(false);
                }
            }

            image ??= await _onlineArtworkService.GetArtworkAsync(track.Title, track.Artist, track.Album, token).ConfigureAwait(false);
            if (!_isDisposed && !_nativeActive && version == _version &&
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
            if (!_isDisposed && !_nativeActive && version == _version &&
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

    private async Task LoadLyricsAsync(string trackKey, BodianTrackInfo track, CancellationTokenSource lookup)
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
                track.Title,
                track.Artist,
                track.Album,
                track.DurationSeconds > 0 ? track.DurationSeconds : null,
                NetEaseSongId: null,
                MatchStrictness: settings.LyricsMatchStrictness,
                FilterInfoLines: settings.LyricsInfoLineFilterEnabled,
                SourceAppId: BodianSourceId,
                ArtistSeparators: settings.LyricsArtistSeparators.Separators);

            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, ShowLyrics).ConfigureAwait(false);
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
}
