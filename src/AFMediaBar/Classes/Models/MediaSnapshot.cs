using System.Windows.Media;

namespace AFMediaBar.Classes.Models;

internal readonly record struct AppleMusicDisplayClock(double Position, double Limit);

// The plugin only owns lyric time. It cannot grant seek permission or change transport state.
internal readonly record struct SpwLyricClock(double Position, long SampledAtMs, double Rate, double Duration)
{
    internal double At(DateTimeOffset now) => Math.Clamp(
        Position + Math.Max(0, now.ToUnixTimeMilliseconds() - SampledAtMs) / 1000d * Rate,
        0, Duration > 0 ? Duration : double.MaxValue);
}

/// <summary>媒体来源报告的循环状态。 / Repeat state reported by the media source.</summary>
public enum MediaRepeatMode
{
    Unavailable = 0,
    Off = 1,
    All = 2,
    One = 3,
    Shuffle = 4,
    Radar = 5,
    ShuffleAll = 6,
    ShuffleOne = 7,
    Once = 8
}

/// <summary>
/// 媒体快照：封装当前播放媒体的完整状态（元数据、播放状态、控制能力、歌词等）。
/// Media snapshot: encapsulates the complete state of the currently playing media
/// (metadata, playback state, control capabilities, lyrics, etc.).
///
/// 职责 Responsibilities:
/// 1. 作为 MediaSessionService 发布的统一数据结构，供 UI 消费
///    Serves as the unified data structure published by MediaSessionService for UI consumption
/// 2. 支持 SMTC 会话和网易云内存轮询两种数据源
///    Supports both SMTC session and NetEase memory polling data sources
/// 3. 携带封面、歌词、播放位置等 UI 呈现所需的全部信息
///    Carries all information needed for UI rendering: artwork, lyrics, position, etc.
///
/// ⚠️ 架构注意 Architecture Note:
/// 这是一个不可变记录类型（record），每次状态变化都会创建新实例。
/// This is an immutable record type; every state change creates a new instance.
/// </summary>
public sealed record MediaSnapshot(
    bool IsConnected,        // 是否连接到媒体会话 Whether connected to a media session
    bool IsPlaying,          // 是否正在播放 Whether currently playing
    bool CanPlayPause,       // 是否支持播放/暂停控制 Whether play/pause control is available
    bool CanSkipPrevious,    // 是否支持上一首控制 Whether skip-previous control is available
    bool CanSkipNext,        // 是否支持下一首控制 Whether skip-next control is available
    string Title,            // 曲目标题 Track title
    string Artist,           // 艺术家名称 Artist name
    string SourceId,         // 来源标识（AppUserModelId）Source identifier (AppUserModelId)
    string SourceName,       // 来源显示名称 Source display name
    ImageSource? Artwork,    // 封面图像 Artwork image
    LyricsResult? Lyrics,    // 歌词数据 Lyrics data
    double Position,         // 播放位置（秒）Playback position (seconds)
    double Duration,         // 媒体总时长（秒）Total media duration (seconds)
    bool CanSeek,            // 是否支持跳转 Whether seeking is supported
    bool CanChangeRepeat,    // 是否支持循环控制 Whether repeat control is supported
    MediaRepeatMode RepeatMode,
    double PlaybackRate,
    DateTimeOffset TimelineUpdatedAt)
{
    // Only set when the player explicitly publishes a transition. A quiet
    // passage, a paused clock or a missing cover is not evidence of buffering.
    internal bool IsPlaybackChanging { get; init; }

    public string? LyricTimingKey => IsConnected && Lyrics?.Document is
        { Lines.Count: > 0, SyncType: LyricsSyncType.LineSynced or LyricsSyncType.SyllableSynced or LyricsSyncType.MixedSynced }
        ? Lyrics.TimingKey : null;

    /// <summary>Positive tenths move the displayed lyrics earlier on the unchanged audio timeline.</summary>
    public int LyricTimingOffsetTenths { get; init; }

    // Keep the original SMTC position and publication time for transport acknowledgements.
    internal AppleMusicDisplayClock? AppleMusicClock { get; init; }
    internal SpwLyricClock? SpwClock { get; init; }

    // Process, playlist and track IDs protect seeks across a restart or a same-name recording.
    internal string? ITunesRecordingId { get; init; }

    // A seek must not follow QQ across two editions with identical names and lengths.
    internal int? QQRecordingVersion { get; init; }
    // 同名、同艺人和同时长也可能是不同录音。 / Identical labels and durations can represent different recordings.
    internal string? NetEaseRecordingId { get; init; }

    // Album/track are independent edition evidence. A title-only preview carries neither.
    internal string? QQAlbumTitle { get; init; }
    // A verified window caption can supplement lyric search but never authorizes playback controls.
    internal string? LyricsArtist { get; init; }
    internal string? LyricsAlbum { get; init; }
    // A provider can merge into a system session with a different AUMID.
    // Retain its lookup identity without rerouting playback commands.
    internal string? LyricsSourceId { get; init; }
    internal double? LyricsSourceDuration { get; init; }
    // The visible browser/file title may include an artist prefix or a channel suffix.
    internal bool NormalizeLyricsMetadata { get; init; }
    internal long QQTrackNumber { get; init; }

    // Windows may supply only a lead artist and no timeline. Keep its lookup
    // identity while the selected KuGou desktop clock supplies missing details.
    internal (string SessionId, string Album)? KugouSession { get; init; }

    // Individual performer links when the source supplies them. Punctuation can belong to a name.
    internal IReadOnlyList<string>? ArtistCredits { get; init; }

    /// <summary>
    /// 断开状态的快照：表示没有可用的媒体会话。
    /// Disconnected snapshot: indicates no available media session.
    ///
    /// 断开快照不携带固定语言文本；窗口根据当前语言资源呈现占位符或错误信息。
    /// Disconnected snapshots carry no fixed-language text; windows resolve placeholders or errors from current resources.
    /// </summary>
    public static MediaSnapshot Disconnected { get; } = new(
        false,
        false,
        false,
        false,
        false,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        null,
        null,
        0,
        0,
        false,
        false,
        MediaRepeatMode.Unavailable,
        1,
        DateTimeOffset.MinValue);
}
