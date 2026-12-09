using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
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
/// 通过 AIMP 官方 Remote API（<c>AIMP2_RemoteInfo</c> 内存映射文件与 <c>WM_AIMP_PROPERTY</c>/<c>WM_AIMP_COMMAND</c>）
/// 读取本地播放状态、进度与曲目元数据，并提供播放控制、跳转、歌词与在线封面补全。
/// Reads AIMP playback state, timeline, and metadata through the official AIMP Remote API
/// (<c>AIMP2_RemoteInfo</c> memory-mapped file and <c>WM_AIMP_PROPERTY</c>/<c>WM_AIMP_COMMAND</c>),
/// providing transport controls, seeking, lyrics, and online artwork without any plugin or DLL injection.
/// </summary>
public sealed class AimpMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    internal const string AimpSourceId = "AIMP.exe";
    internal const string AimpProviderKey = "provider:aimp";
    internal const string RemoteWindowClass = "AIMP2_RemoteInfo";
    internal const string RemoteMapName = "AIMP2_RemoteInfo";
    internal const int RemoteMapSize = 2048;

    internal const uint WmUser = 0x0400;
    internal const uint WmAimpCommand = WmUser + 0x75;
    internal const uint WmAimpProperty = WmUser + 0x77;

    internal const int AimpPropValueGet = 0;
    internal const int AimpPropValueSet = 1;
    internal const int AimpPropPlayerPosition = 0x20;
    internal const int AimpPropPlayerDuration = 0x30;
    internal const int AimpPropPlayerState = 0x40;

    internal const int AimpCmdPlay = 13;
    internal const int AimpCmdPlayPause = 14;
    internal const int AimpCmdPause = 15;
    internal const int AimpCmdNext = 17;
    internal const int AimpCmdPrev = 18;

    private const int ActivePollMilliseconds = 450;
    private const int PausedPollMilliseconds = 1_500;
    private const int MissingPollMilliseconds = 1_500;
    private const int IdlePollMilliseconds = 2_500;
    private const int ArtworkCacheCapacity = 4;

    private readonly Dispatcher _dispatcher;
    private readonly LyricsService _lyricsService;
    private readonly OnlineArtworkService _onlineArtworkService;
    private readonly object _artworkCacheGate = new();
    private LruCache<string, ImageSource?>? _artworkCache;
    private readonly ConcurrentDictionary<string, byte> _pendingArtwork = new(StringComparer.Ordinal);
    private readonly LyricsCache _lyricsCache = new();
    private readonly object _lookupGate = new();
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly byte[] _remoteBuffer = new byte[RemoteMapSize];

    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _lyricsLookup;
    private string? _currentTrackKey;
    private MediaSnapshot? _currentSnapshot;
    private bool _hasReportedAvailability;
    private int _version;
    private volatile bool _isDisposed;
    private volatile int _pollIntervalMilliseconds = ActivePollMilliseconds;

    /// <summary>当 AIMP 播放快照变化时触发。/ Raised when the AIMP playback snapshot changes.</summary>
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    /// <inheritdoc />
    public string ProviderKey => AimpProviderKey;

    /// <inheritdoc />
    public string PrimarySourceId => AimpSourceId;

    /// <inheritdoc />
    public string PruneParticipantName => "aimp-source";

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
    /// 创建 AIMP 官方 Remote API 媒体来源提供器。
    /// Creates the AIMP official Remote API media-source provider.
    /// </summary>
    public AimpMediaProvider(LyricsService lyricsService, OnlineArtworkService? onlineArtworkService = null)
        : this(lyricsService, onlineArtworkService ?? new OnlineArtworkService(), Application.Current.Dispatcher)
    {
    }

    internal AimpMediaProvider(LyricsService lyricsService, OnlineArtworkService onlineArtworkService, Dispatcher dispatcher)
    {
        _lyricsService = lyricsService;
        _onlineArtworkService = onlineArtworkService;
        _dispatcher = dispatcher;
        SettingsManager.SettingsChanged += OnSettingsChanged;
    }

    /// <inheritdoc />
    public bool CanHandle(string sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.AimpIdFragments);

    /// <inheritdoc />
    public void UpdateSessionSnapshot(MediaSnapshot snapshot)
    {
        // AIMP Remote API is independent from SMTC baseline metadata.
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
            return;
        }

        TrimArtworkCache(activeKey);
        _lyricsCache.TryGetValue(activeKey, out _);
        _lyricsCache.TrimToCount(1);
    }

    /// <inheritdoc />
    public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        var hwnd = NativeMethods.FindWindow(RemoteWindowClass, null);
        if (hwnd == IntPtr.Zero)
        {
            return Task.FromResult(false);
        }

        var aimpCommand = command switch
        {
            MediaTransportCommand.Play => AimpCmdPlay,
            MediaTransportCommand.Pause => AimpCmdPause,
            MediaTransportCommand.TogglePlayPause => AimpCmdPlayPause,
            MediaTransportCommand.Previous => AimpCmdPrev,
            MediaTransportCommand.Next => AimpCmdNext,
            _ => 0
        };
        if (aimpCommand == 0)
        {
            return Task.FromResult(false);
        }

        var sent = TrySendAimpMessage(hwnd, WmAimpCommand, (nint)aimpCommand, nint.Zero, out _);
        if (sent)
            SignalWake();
        return Task.FromResult(sent);
    }

    /// <inheritdoc />
    public Task<bool> TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(positionSeconds) || positionSeconds < 0 || (stillSelected is not null && !stillSelected()))
        {
            return Task.FromResult(false);
        }

        var hwnd = NativeMethods.FindWindow(RemoteWindowClass, null);
        if (hwnd == IntPtr.Zero)
        {
            return Task.FromResult(false);
        }

        var clampedSeconds = snapshot.Duration > 0
            ? Math.Clamp(positionSeconds, 0, snapshot.Duration)
            : positionSeconds;
        var positionMs = (nint)Math.Round(clampedSeconds * 1000d);
        var sent = TrySendAimpMessage(
            hwnd,
            WmAimpProperty,
            (nint)(AimpPropPlayerPosition | AimpPropValueSet),
            positionMs,
            out _);
        if (sent)
            SignalWake();
        return Task.FromResult(sent);
    }

    /// <inheritdoc />
    public void ForceRefreshNow()
    {
        if (_isDisposed)
        {
            return;
        }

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
                var hwnd = NativeMethods.FindWindow(RemoteWindowClass, null);
                if (hwnd == IntPtr.Zero)
                {
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, MissingPollMilliseconds), token).ConfigureAwait(false);
                    continue;
                }

                var readStartedAt = Stopwatch.GetTimestamp();
                if (TryReadSnapshot(hwnd, out var track))
                {
                    PublishTrack(track, DateTimeOffset.UtcNow, readStartedAt, token);
                    var delay = track.IsPlaying
                        ? ScalePollDelay(_pollIntervalMilliseconds)
                        : Math.Max(_pollIntervalMilliseconds, PausedPollMilliseconds);
                    await WaitNextPollAsync(delay, token).ConfigureAwait(false);
                }
                else
                {
                    ClearActiveTrack();
                    await WaitNextPollAsync(Math.Max(_pollIntervalMilliseconds, MissingPollMilliseconds), token).ConfigureAwait(false);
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

    private bool TryReadSnapshot(nint hwnd, out AimpRuntimeTrack track)
    {
        track = default;
        if (!TrySendAimpMessage(hwnd, WmAimpProperty, (nint)(AimpPropPlayerState | AimpPropValueGet), nint.Zero, out var stateResult))
        {
            return false;
        }

        // 0 = Stopped, 1 = Paused, 2 = Playing
        var state = unchecked((int)stateResult);
        if (state is not (1 or 2))
        {
            return false;
        }

        if (!TryReadRemoteFileInfo(out var fileInfo))
        {
            return false;
        }

        var durationSeconds = fileInfo.DurationMilliseconds / 1000d;
        if (TrySendAimpMessage(hwnd, WmAimpProperty, (nint)(AimpPropPlayerDuration | AimpPropValueGet), nint.Zero, out var durationResult))
        {
            var queriedDuration = unchecked((long)durationResult) / 1000d;
            if (queriedDuration > 0)
            {
                durationSeconds = queriedDuration;
            }
        }

        var positionSeconds = 0d;
        if (TrySendAimpMessage(hwnd, WmAimpProperty, (nint)(AimpPropPlayerPosition | AimpPropValueGet), nint.Zero, out var positionResult))
        {
            var queriedPosition = unchecked((long)positionResult) / 1000d;
            if (queriedPosition >= 0)
            {
                positionSeconds = durationSeconds > 0
                    ? Math.Clamp(queriedPosition, 0, durationSeconds)
                    : queriedPosition;
            }
        }

        var rawTitle = !string.IsNullOrWhiteSpace(fileInfo.Title)
            ? fileInfo.Title.Trim()
            : System.IO.Path.GetFileNameWithoutExtension(fileInfo.FileName ?? string.Empty).Trim();
        var rawArtist = fileInfo.Artist?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return false;
        }

        var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(rawTitle, rawArtist, AimpSourceId);
        var displayTitle = string.IsNullOrWhiteSpace(normalized.Title) ? rawTitle : normalized.Title;
        var displayArtist = string.IsNullOrWhiteSpace(rawArtist) ? normalized.Artist : rawArtist;

        track = new AimpRuntimeTrack(
            Key: $"{fileInfo.FileName}\u001f{displayTitle}\u001f{displayArtist}\u001f{Math.Round(durationSeconds)}",
            Title: displayTitle,
            Artist: displayArtist,
            Album: fileInfo.Album?.Trim() ?? string.Empty,
            PositionSeconds: positionSeconds,
            DurationSeconds: durationSeconds,
            IsPlaying: state == 2);
        return true;
    }

    private void PublishTrack(AimpRuntimeTrack track, DateTimeOffset sampledAt, long readStartedAt, CancellationToken token)
    {
        var trackChanged = !string.Equals(_currentTrackKey, track.Key, StringComparison.Ordinal);
        if (trackChanged)
        {
            _currentTrackKey = track.Key;
            _version++;
            CancelLyricsLookup();
        }

        var version = _version;
        var hasCachedArtwork = TryGetCachedArtwork(track.Key, out var artwork);
        var hasCachedLyrics = _lyricsCache.TryGetValue(track.Key, out var lyrics);
        if (!hasCachedLyrics && _lyricsLookup is not null)
        {
            lyrics = _currentSnapshot?.Lyrics;
        }

        var snapshot = new MediaSnapshot(
            IsConnected: true,
            IsPlaying: track.IsPlaying,
            CanPlayPause: true,
            CanSkipPrevious: true,
            CanSkipNext: true,
            Title: track.Title,
            Artist: track.Artist,
            SourceId: AimpSourceId,
            SourceName: MediaSourceNameFormatter.GetDisplayName(AimpSourceId, Translations.Get("Service.MediaSource.Unknown")),
            Artwork: artwork,
            Lyrics: lyrics,
            Position: track.PositionSeconds,
            Duration: track.DurationSeconds,
            CanSeek: track.DurationSeconds > 0,
            CanChangeRepeat: false,
            RepeatMode: MediaRepeatMode.Unavailable,
            PlaybackRate: 1,
            TimelineUpdatedAt: sampledAt)
        {
            AimpRemoteReadStartedAt = readStartedAt
        };

        PublishSnapshot(snapshot);

        if (!hasCachedArtwork && _pendingArtwork.TryAdd(track.Key, 0))
        {
            _ = LoadArtworkAsync(track, version, token);
        }

        if (!hasCachedLyrics && !string.IsNullOrWhiteSpace(track.Artist))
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
                _ = LoadLyricsAsync(track, lookup);
            }
        }
    }

    private async Task LoadArtworkAsync(AimpRuntimeTrack track, int version, CancellationToken token)
    {
        try
        {
            var image = await _onlineArtworkService.GetArtworkAsync(track.Title, track.Artist, track.Album, token).ConfigureAwait(false);
            if (!_isDisposed && version == _version &&
                string.Equals(_currentTrackKey, track.Key, StringComparison.Ordinal))
            {
                SetCachedArtwork(track.Key, image);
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
                string.Equals(_currentTrackKey, track.Key, StringComparison.Ordinal))
            {
                SetCachedArtwork(track.Key, null);
            }
        }
        finally
        {
            _pendingArtwork.TryRemove(track.Key, out _);
        }
    }

    private async Task LoadLyricsAsync(AimpRuntimeTrack track, CancellationTokenSource lookup)
    {
        bool IsCurrentLookup()
        {
            lock (_lookupGate)
            {
                return !_isDisposed && ReferenceEquals(lookup, _lyricsLookup) && !lookup.IsCancellationRequested &&
                    string.Equals(_currentTrackKey, track.Key, StringComparison.Ordinal);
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
            var request = new LyricsRequest(
                track.Title,
                track.Artist,
                track.Album,
                track.DurationSeconds > 0 ? track.DurationSeconds : null,
                NetEaseSongId: null,
                SourceAppId: AimpSourceId);
            var result = await _lyricsService.GetLyricsAsync(request, lookup.Token, ShowLyrics).ConfigureAwait(false);
            if (!IsCurrentLookup())
            {
                return;
            }

            _lyricsCache.Set(track.Key, result);
            ShowLyrics(result);
        }
        catch (OperationCanceledException) when (lookup.IsCancellationRequested)
        {
        }
        catch
        {
            if (IsCurrentLookup())
            {
                _lyricsCache.Set(track.Key, _currentSnapshot?.Lyrics);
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

    private bool TryReadRemoteFileInfo(out AimpRemoteFileInfo info)
    {
        info = default;
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting(RemoteMapName, MemoryMappedFileRights.Read);
            using var accessor = mmf.CreateViewAccessor(0, RemoteMapSize, MemoryMappedFileAccess.Read);
            accessor.ReadArray(0, _remoteBuffer, 0, _remoteBuffer.Length);
            return TryParseRemoteFileInfo(_remoteBuffer, out info);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 解析 AIMP 官方 <c>apiRemote.h</c> <c>TAIMPFileInfo</c>（88 字节头，字符串长度字段位于偏移 40..60，后接 24 字节保留区，
    /// UTF-16LE 字符串自偏移 88 起连续存放）。
    /// Parses the official AIMP <c>apiRemote.h</c> <c>TAIMPFileInfo</c> shared-memory block (88-byte header with 6 UTF-16 length fields
    /// at offsets 40..60, followed by 24 reserved bytes, and contiguous UTF-16LE strings starting at offset 88).
    /// </summary>
    internal static bool TryParseRemoteFileInfo(ReadOnlySpan<byte> buffer, out AimpRemoteFileInfo info)
    {
        if (TryParseWithHeaderLayout(buffer, headerSize: 88, lengthsOffset: 40, out info))
        {
            return true;
        }

        info = default;
        return false;
    }

    private static bool TryParseWithHeaderLayout(
        ReadOnlySpan<byte> buffer,
        int headerSize,
        int lengthsOffset,
        out AimpRemoteFileInfo info)
    {
        info = default;
        if (buffer.Length < headerSize)
        {
            return false;
        }

        var active = BitConverter.ToInt32(buffer.Slice(4, 4)) != 0;
        var durationMs = BitConverter.ToUInt32(buffer.Slice(16, 4));
        var albumLen = BitConverter.ToUInt32(buffer.Slice(lengthsOffset, 4));
        var artistLen = BitConverter.ToUInt32(buffer.Slice(lengthsOffset + 4, 4));
        var dateLen = BitConverter.ToUInt32(buffer.Slice(lengthsOffset + 8, 4));
        var fileNameLen = BitConverter.ToUInt32(buffer.Slice(lengthsOffset + 12, 4));
        var genreLen = BitConverter.ToUInt32(buffer.Slice(lengthsOffset + 16, 4));
        var titleLen = BitConverter.ToUInt32(buffer.Slice(lengthsOffset + 20, 4));

        const uint maxCharsPerField = 512;
        if (albumLen > maxCharsPerField || artistLen > maxCharsPerField || dateLen > maxCharsPerField ||
            fileNameLen > maxCharsPerField || genreLen > maxCharsPerField || titleLen > maxCharsPerField)
        {
            return false;
        }

        var totalChars = (ulong)albumLen + artistLen + dateLen + fileNameLen + genreLen + titleLen;
        if (totalChars == 0 || (titleLen == 0 && fileNameLen == 0))
        {
            return false;
        }

        var totalStringBytes = totalChars * 2UL;
        if ((ulong)headerSize + totalStringBytes > (ulong)buffer.Length)
        {
            return false;
        }

        var cursor = headerSize;
        var album = ReadUtf16(buffer, ref cursor, (int)albumLen);
        var artist = ReadUtf16(buffer, ref cursor, (int)artistLen);
        _ = ReadUtf16(buffer, ref cursor, (int)dateLen);
        var fileName = ReadUtf16(buffer, ref cursor, (int)fileNameLen);
        _ = ReadUtf16(buffer, ref cursor, (int)genreLen);
        var title = ReadUtf16(buffer, ref cursor, (int)titleLen);

        if (!IsPlausibleText(title) || !IsPlausibleText(artist) || !IsPlausibleText(fileName) ||
            (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(fileName)))
        {
            return false;
        }

        info = new AimpRemoteFileInfo(active, durationMs, album, artist, fileName, title);
        return true;
    }

    private static string ReadUtf16(ReadOnlySpan<byte> buffer, ref int cursor, int charCount)
    {
        if (charCount <= 0)
        {
            return string.Empty;
        }

        var byteCount = charCount * 2;
        var text = Encoding.Unicode.GetString(buffer.Slice(cursor, byteCount)).TrimEnd('\0');
        cursor += byteCount;
        return text;
    }

    private static bool IsPlausibleText(string text)
    {
        foreach (var ch in text)
        {
            if (ch == '\0' || (char.IsControl(ch) && ch is not ('\t' or '\r' or '\n')))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TrySendAimpMessage(nint hwnd, uint message, nint wParam, nint lParam, out nint result)
    {
        const uint smtoAbortIfHung = 0x0002;
        return SendMessageTimeoutW(hwnd, message, wParam, lParam, smtoAbortIfHung, 500, out result) != 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nint wParam,
        nint lParam,
        uint flags,
        uint timeout,
        out nint result);

    internal readonly record struct AimpRemoteFileInfo(
        bool Active,
        uint DurationMilliseconds,
        string Album,
        string Artist,
        string FileName,
        string Title);

    private readonly record struct AimpRuntimeTrack(
        string Key,
        string Title,
        string Artist,
        string Album,
        double PositionSeconds,
        double DurationSeconds,
        bool IsPlaying);
}
