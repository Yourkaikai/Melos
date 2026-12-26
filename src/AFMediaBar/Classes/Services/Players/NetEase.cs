// Modified from https://github.com/Kxnrl/NetEase-Cloud-Music-DiscordRPC

using System.Diagnostics;
using System.IO;
using System.Text;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Win32;

namespace AFMediaBar.Classes.Services.Players;

/// <summary>
/// 从网易云音乐进程内存读取播放状态（进度、曲目 id），元数据由正在播放列表与私人FM 队列解析。
/// Reads playback state (position, song id) from the NetEase CloudMusic process memory;
/// metadata is resolved from the playing list and the private-FM queue.
/// </summary>
public sealed class NetEase : IDisposable
{
    private readonly string _playlistPath;
    private readonly string _fmQueuePath;

    private readonly int _pid;
    private readonly long _created;
    private readonly ProcessMemory _process;
    private readonly nint _audioPlayerPointer;
    private readonly nint _schedulePointer;

    // Metadata is immutable per song id: cache it so the playingList file is
    // only read (and json-parsed) when the song actually changes, instead of
    // on every poll loop.
    private string? _cachedIdentity;
    private string _cachedTitle = string.Empty;
    private string _cachedArtists = string.Empty;
    private string _cachedAlbum = string.Empty;
    private string _cachedCover = string.Empty;
    private double _cachedDuration;

    /// <summary>
    /// 已经判定为"不是当前曲目"的 id。私人FM 的 fmPlay 队列在按 id 查不到当前曲目时只作为兜底，一旦那条兜底被
    /// 曲名校验拒绝，就没有必要在 233 毫秒后的下一次轮询里再解析一遍同一份队列文件。
    /// Identity already judged not to be the current track. The private-FM queue in fmPlay only serves as a fallback when the current track
    /// cannot be found by id, and once the title check rejects it there is no point parsing the same queue file again on the next poll (233 ms
    /// later).
    /// </summary>
    private string? _rejectedIdentity;
    private string? _rejectedExpectedTitle;
    private long _retryMetadataAt;
    private string? _firstMissIdentity;
    private long _firstMissTick;
    private bool _cachedIsFallback;
    private long _nextFallbackUpgradeTick;
    private volatile bool _isAwaitingMetadataFallback;

    /// <summary>
    /// 指示内存读取器当前正处于切歌后的短暂元数据等待窗口（如 450ms 文件刷新宽限或旧 SMTC 滞留等待），
    /// 供外层轮询保持高频探测而不误落入 2 秒空闲休眠。
    /// Indicates that the memory reader is currently waiting inside a short post-track-switch metadata grace window
    /// so the outer poller keeps its fast cadence instead of sleeping for the 2-second idle interval.
    /// </summary>
    internal bool IsAwaitingMetadataFallback => _isAwaitingMetadataFallback;

    private const string AudioPlayerPattern
        = "48 8D 0D ? ? ? ? E8 ? ? ? ? 48 8D 0D ? ? ? ? E8 ? ? ? ? 90 48 8D 0D ? ? ? ? E8 ? ? ? ? 48 8D 05 ? ? ? ? 48 8D A5 ? ? ? ? 5F 5D C3 CC CC CC CC CC 48 89 4C 24 ? 55 57 48 81 EC ? ? ? ? 48 8D 6C 24 ? 48 8D 7C 24";

    private const string AudioSchedulePattern = "66 0F 2E 0D ? ? ? ? 7A ? 75 ? 66 0F 2E 15";

    public NetEase(int pid)
    {
        _pid = pid;

        var fileDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                         "NetEase",
                                         "CloudMusic",
                                         "WebData",
                                         "file");
        _playlistPath = Path.Combine(fileDirectory, "playingList");
        _fmQueuePath = Path.Combine(fileDirectory, "fmPlay");

        _created = PlayerWindowAccess.CreationTime(pid);
        if (_created == 0 || !PlayerWindowAccess.MatchesProcess(pid, "cloudmusic"))
            throw new InvalidOperationException("Player identity unavailable.");
        using var p = Process.GetProcessById(pid);
        ProcessMemory? openedProcess = null;

        try
        {
            foreach (ProcessModule module in p.Modules)
            {
                if (!"cloudmusic.dll".Equals(module.ModuleName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                openedProcess = new ProcessMemory(pid);
                if (!openedProcess.IsValid)
                {
                    throw new UnauthorizedAccessException("Failed to open NetEase process memory");
                }

                var address = module.BaseAddress;

                if (Memory.FindPattern(AudioPlayerPattern, openedProcess, address, module.ModuleMemorySize, out var app))
                {
                    var textAddress = nint.Add(app, 3);
                    var displacement = openedProcess.ReadInt32(textAddress);

                    _audioPlayerPointer = textAddress + displacement + sizeof(int);
                }

                if (Memory.FindPattern(AudioSchedulePattern, openedProcess, address, module.ModuleMemorySize, out var asp))
                {
                    var textAddress = nint.Add(asp, 4);
                    var displacement = openedProcess.ReadInt32(textAddress);
                    _schedulePointer = textAddress + displacement + sizeof(int);
                }

                bool Inside(nint ptr, int size) =>
                    ptr >= address && ptr - address <= module.ModuleMemorySize - size;
                if (!Inside(_audioPlayerPointer, 0xB0) || !Inside(_schedulePointer, sizeof(double)) || !Validate(pid))
                    throw new InvalidDataException("Unexpected player layout.");
                break;
            }

            if (openedProcess is null)
            {
                throw new EntryPointNotFoundException("Failed to find cloudmusic.dll");
            }

            if (_audioPlayerPointer == nint.Zero)
            {
                throw new EntryPointNotFoundException("Failed to find AudioPlayer");
            }

            if (_schedulePointer == nint.Zero)
            {
                throw new EntryPointNotFoundException("Failed to find Scheduler");
            }

            _process = openedProcess;
            openedProcess = null;
        }
        finally
        {
            openedProcess?.Dispose();
        }
    }

    public void Dispose() => _process.Dispose();

    public bool Validate(int pid)
        => pid == _pid && _created != 0 && _created == PlayerWindowAccess.CreationTime(pid);

    /// <summary>
    /// 读取当前曲目信息；元数据先查正在播放列表，未命中再回退到私人FM 队列，
    /// 若两者均缺失（如 3.1.44 相似歌曲推荐或心动模式）则在短暂宽限后采用 SMTC 元数据兜底以保留内存 song id 与实时进度。
    /// Reads the current track; metadata comes from the playing list first, then the private-FM queue,
    /// and falls back to SMTC metadata after a brief grace window when absent from both files
    /// (such as 3.1.44 similar-track recommendations or Heartbeat mode), preserving the live song id and clock.
    /// </summary>
    /// <param name="expectedTitle">
    /// SMTC 报出的曲名，用于校验私人FM 队列条目以及双文件均未命中时的 SMTC 元数据兜底；为空时跳过。
    /// The title SMTC reports, used to verify private-FM fallback entries and build SMTC fallback metadata when both files miss; empty skips both.
    /// </param>
    /// <param name="expectedArtist">SMTC 报出的歌手，仅用于 SMTC 兜底元数据。/ Artist reported by SMTC, used only for SMTC fallback metadata.</param>
    /// <param name="expectedAlbum">SMTC 报出的专辑名，仅用于 SMTC 兜底元数据。/ Album name reported by SMTC, used only for SMTC fallback metadata.</param>
    public PlayerInfo? GetPlayerInfo(
        string? expectedTitle = null,
        string? expectedArtist = null,
        string? expectedAlbum = null)
    {
        _isAwaitingMetadataFallback = false;
        var status = GetPlayerStatus();

        if (status is not (PlayStatus.Playing or PlayStatus.Paused))
        {
            return null;
        }

        var identity = GetCurrentSongId();

        if (string.IsNullOrEmpty(identity))
        {
            return null;
        }

        var duration = GetSongDuration();
        var position = GetSchedule();
        var hasValidDuration = double.IsFinite(duration) && duration > 0 && double.IsFinite(position);

        var normalizedExpectedTitle = string.IsNullOrWhiteSpace(expectedTitle) ? null : expectedTitle.Trim();
        var normalizedExpectedArtist = string.IsNullOrWhiteSpace(expectedArtist) ? null : expectedArtist.Trim();
        var normalizedExpectedAlbum = string.IsNullOrWhiteSpace(expectedAlbum) ? null : expectedAlbum.Trim();
        var nowTick = Environment.TickCount64;

        if (string.Equals(identity, _cachedIdentity, StringComparison.Ordinal))
        {
            if (_cachedIsFallback)
            {
                if (nowTick >= _nextFallbackUpgradeTick)
                {
                    if (!TryLoadFromPlayingList(identity) &&
                        !TryLoadFromFmQueue(identity, normalizedExpectedTitle, normalizedExpectedArtist))
                    {
                        _nextFallbackUpgradeTick = nowTick + 2000;
                    }
                }

                if (_cachedIsFallback &&
                    NetEaseTrackMetadataReader.TryCreateSmtcFallbackMetadata(
                        normalizedExpectedTitle,
                        normalizedExpectedArtist,
                        normalizedExpectedAlbum,
                        out var refreshedFallback) &&
                    (!string.Equals(_cachedTitle, refreshedFallback.Title, StringComparison.Ordinal) ||
                     !string.Equals(_cachedArtists, refreshedFallback.Artists, StringComparison.Ordinal) ||
                     !string.Equals(_cachedAlbum, refreshedFallback.Album, StringComparison.Ordinal)))
                {
                    _cachedTitle = refreshedFallback.Title;
                    _cachedArtists = refreshedFallback.Artists;
                    _cachedAlbum = refreshedFallback.Album;
                }
            }
        }
        else
        {
            if (string.Equals(identity, _rejectedIdentity, StringComparison.Ordinal) &&
                string.Equals(normalizedExpectedTitle, _rejectedExpectedTitle, StringComparison.OrdinalIgnoreCase) &&
                nowTick < _retryMetadataAt)
            {
                return null;
            }

            if (!TryLoadFromPlayingList(identity) &&
                !TryLoadFromFmQueue(identity, normalizedExpectedTitle, normalizedExpectedArtist))
            {
                if (!string.Equals(_firstMissIdentity, identity, StringComparison.Ordinal))
                {
                    _firstMissIdentity = identity;
                    _firstMissTick = nowTick;
                    // the player rewrites playingList asynchronously, so right after a song
                    // switch the new id may not be in the file yet; wait briefly before falling back.
                    _isAwaitingMetadataFallback = true;
                    return null;
                }

                if (nowTick - _firstMissTick < 450)
                {
                    _isAwaitingMetadataFallback = true;
                    return null;
                }

                if (hasValidDuration &&
                    NetEaseTrackMetadataReader.TryCreateSmtcFallbackMetadata(
                        normalizedExpectedTitle,
                        normalizedExpectedArtist,
                        normalizedExpectedAlbum,
                        out var smtcFallback))
                {
                    if (IsStalePreviousTrackSmtcFallback(
                            _cachedIdentity,
                            _cachedTitle,
                            _cachedArtists,
                            _cachedDuration,
                            identity,
                            smtcFallback.Title,
                            smtcFallback.Artists,
                            duration,
                            nowTick - _firstMissTick))
                    {
                        _isAwaitingMetadataFallback = true;
                        return null;
                    }

                    ApplyMetadata(identity, smtcFallback, isFallback: true, nextFallbackUpgradeTick: nowTick + 2000);
                    _cachedDuration = duration;
                    AppLogService.Current?.Info(
                        "NetEase",
                        $"SMTC 兜底曲目元数据 / SMTC fallback track metadata: id={identity} name=\"{smtcFallback.Title}\" artists=\"{smtcFallback.Artists}\"");
                }
                else
                {
                    if (normalizedExpectedTitle is null)
                    {
                        _rejectedIdentity = identity;
                        _rejectedExpectedTitle = normalizedExpectedTitle;
                        _retryMetadataAt = nowTick + 2000;
                    }

                    return null;
                }
            }
        }

        if (!hasValidDuration)
            duration = position = 0;
        else
            _cachedDuration = duration;
        return new PlayerInfo
        {
            Identity = identity,
            HasCatalogMetadata = !_cachedIsFallback,
            Title = _cachedTitle,
            Artists = _cachedArtists,
            Album = _cachedAlbum,
            Cover = _cachedCover,
            Duration = duration,
            Schedule = Math.Clamp(position, 0, duration),
            Pause = status == PlayStatus.Paused,

            // lock
            Url = $"https://music.163.com/#/song?id={identity}",
        };
    }

    /// <summary>
    /// 从正在播放列表（playingList）里按 id 取元数据。
    /// Reads metadata for one id out of the playing list (playingList).
    /// </summary>
    /// <param name="identity">曲目 id。/ Track id.</param>
    /// <returns>是否命中。/ Whether the id was found.</returns>
    /// <summary>
    /// 判断切歌后 SMTC 兜底元数据是否仍滞留在上一首歌（防止网易云 3.1.44 相似歌曲切歌时 SMTC 延迟数秒更新而把旧歌名贴到新 song id 上）。
    /// Determines whether SMTC fallback metadata is still stale from the previous track after a song ID switch,
    /// preventing NetEase 3.1.44's multi-second SMTC title lag on Similar Songs from stamping the old title onto the new track ID.
    /// </summary>
    internal static bool IsStalePreviousTrackSmtcFallback(
        string? previousIdentity,
        string? previousTitle,
        string? previousArtists,
        double previousDuration,
        string nextIdentity,
        string nextSmtcTitle,
        string nextSmtcArtists,
        double nextDuration,
        long elapsedMissMs)
    {
        if (string.IsNullOrEmpty(previousIdentity) ||
            string.Equals(previousIdentity, nextIdentity, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(previousTitle))
        {
            return false;
        }

        if (!string.Equals(previousTitle.Trim(), nextSmtcTitle.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.IsNullOrWhiteSpace(previousArtists) &&
            !string.IsNullOrWhiteSpace(nextSmtcArtists) &&
            !string.Equals(previousArtists.Trim(), nextSmtcArtists.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool durationDiverged = double.IsFinite(previousDuration) && previousDuration > 0 &&
            double.IsFinite(nextDuration) && nextDuration > 0 &&
            Math.Abs(previousDuration - nextDuration) > 2.0;
        long staleGraceWindowMs = durationDiverged ? 12000 : 1500;
        return elapsedMissMs < staleGraceWindowMs;
    }

    private static string ReadSharedState(string path)
    {
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    private bool TryLoadFromPlayingList(string identity)
    {
        string? json;
        try
        {
            json = File.Exists(_playlistPath) ? ReadSharedState(_playlistPath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 客户端正在写这个文件（共享冲突）：临时的，下一次轮询再试。
            // The client is writing the file right now (a sharing violation): transient, retried on the next poll.
            return false;
        }

        if (!NetEaseTrackMetadataReader.TryReadFromPlayingList(json, identity, out var metadata))
        {
            return false;
        }

        ApplyMetadata(identity, metadata);
        return true;
    }

    /// <summary>
    /// 从私人FM 队列（fmPlay）里取元数据 —— 播放私人FM 时客户端不写正在播放列表，只有这个队列知道当前曲目。
    /// Reads metadata out of the private-FM queue (fmPlay): the client does not write the playing list while private FM plays, so this queue is
    /// the only place that knows the current track.
    /// </summary>
    /// <param name="identity">内存里读到的曲目 id。/ Track id read from memory.</param>
    /// <param name="expectedTitle">SMTC 报出的曲名；为空时不做校验。/ Title SMTC reports; empty skips the check.</param>
    /// <returns>是否命中。/ Whether metadata was resolved.</returns>
    private bool TryLoadFromFmQueue(string identity, string? expectedTitle, string? expectedArtist)
    {
        string? json;
        try
        {
            json = File.Exists(_fmQueuePath) ? ReadSharedState(_fmQueuePath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        if (!NetEaseTrackMetadataReader.TryReadFromFmQueue(json, identity, expectedTitle, out var metadata, expectedArtist))
        {
            return false;
        }

        ApplyMetadata(identity, metadata);

        // 命中来源写进日志：排查"私人FM 有没有被认出来"时，这一行就是唯一证据（内存 id 与 fmPlay 各自长什么样）。
        // The hit path goes to the log: when "was private FM recognized" is the question, this line is the only evidence
        // (it shows what the memory id and fmPlay each look like).
        AppLogService.Current?.Info(
            "NetEase",
            $"私人FM 曲目元数据 / private-FM track metadata: id={identity} name=\"{metadata.Title}\" artists=\"{metadata.Artists}\"");
        return true;
    }

    /// <summary>
    /// 写入元数据缓存；只有在这一步，一次成功解析才真正生效。
    /// Fills the metadata cache; a successful lookup only takes effect here.
    /// </summary>
    private void ApplyMetadata(
        string identity,
        in NetEaseTrackMetadata metadata,
        bool isFallback = false,
        long nextFallbackUpgradeTick = 0)
    {
        _cachedIdentity = identity;
        _cachedIsFallback = isFallback;
        _nextFallbackUpgradeTick = isFallback ? nextFallbackUpgradeTick : 0;
        _firstMissIdentity = null;
        _firstMissTick = 0;
        _rejectedIdentity = null;
        _rejectedExpectedTitle = null;
        _cachedTitle = metadata.Title;
        _cachedArtists = metadata.Artists;
        _cachedAlbum = metadata.Album;
        _cachedCover = metadata.Cover;
    }

    /// <summary>
    /// 轻量读取当前曲目的实时内存进度与时长并校验曲目身份未变化，供进度拖动后的即时回读确认使用。
    /// Lightweight read of the live memory position and duration while confirming track identity, used for immediate seek readback confirmation.
    /// </summary>
    internal bool TryReadLiveClock(string expectedIdentity, out double positionSeconds, out double durationSeconds, out bool isPaused)
    {
        positionSeconds = 0;
        durationSeconds = 0;
        isPaused = false;

        if (string.IsNullOrEmpty(expectedIdentity))
        {
            return false;
        }

        var status = GetPlayerStatus();
        if (status is not (PlayStatus.Playing or PlayStatus.Paused))
        {
            return false;
        }

        var identity = GetCurrentSongId();
        if (!string.Equals(identity, expectedIdentity, StringComparison.Ordinal))
        {
            return false;
        }

        var duration = GetSongDuration();
        var position = GetSchedule();
        if (!double.IsFinite(duration) || duration <= 0 || !double.IsFinite(position))
        {
            return false;
        }

        durationSeconds = duration;
        positionSeconds = Math.Clamp(position, 0, duration);
        isPaused = status == PlayStatus.Paused;
        return true;
    }

    #region Unsafe

    private enum PlayStatus
    {
        Waiting,
        Playing,
        Paused,
        Unknown3,
        Unknown4,
    }

    private double GetSchedule()
        => _process.ReadDouble(_schedulePointer);

    private PlayStatus GetPlayerStatus()
        => (PlayStatus)_process.ReadInt32(_audioPlayerPointer, 0x60);

    private float GetPlayerVolume()
        => _process.ReadFloat(_audioPlayerPointer, 0x64);

    private float GetCurrentVolume()
        => _process.ReadFloat(_audioPlayerPointer, 0x68);

    private double GetSongDuration()
        => _process.ReadDouble(_audioPlayerPointer, 0xa8);

    private string GetCurrentSongId()
    {
        var audioPlayInfo = _process.ReadInt64(_audioPlayerPointer, 0x50);

        if (audioPlayInfo < 0x10000 || audioPlayInfo > long.MaxValue - 0x30) return string.Empty;

        var strPtr = (nint)(audioPlayInfo + 0x10);
        var length = _process.ReadInt64(strPtr, 0x10);
        var capacity = _process.ReadInt64(strPtr, 0x18);
        if (!TryStringLayout(length, capacity, out bool inline)) return string.Empty;
        var address = inline ? strPtr : (nint)_process.ReadInt64(strPtr);
        if (address < 0x10000 || address > long.MaxValue - length) return string.Empty;

        var data = _process.ReadBytes(address, (int)length);
        if (_process.ReadInt64(_audioPlayerPointer, 0x50) != audioPlayInfo ||
            _process.ReadInt64(strPtr, 0x10) != length || _process.ReadInt64(strPtr, 0x18) != capacity ||
            (!inline && _process.ReadInt64(strPtr) != address)) return string.Empty;
        return DecodeSongIdentity(data);
    }

    internal static bool TryStringLayout(long length, long capacity, out bool inline)
    {
        inline = capacity == 15;
        return length is > 0 and <= 512 && capacity is >= 15 and <= int.MaxValue && length <= capacity;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static string DecodeSongIdentity(byte[] data)
    {
        string value;
        try { value = StrictUtf8.GetString(data); }
        catch (DecoderFallbackException) { return string.Empty; }
        int separator = value.IndexOf('_');
        var id = separator < 0 ? value : value[..separator];
        return id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? id : string.Empty;
    }

    #endregion
}
