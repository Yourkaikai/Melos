using System.Diagnostics;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 未连接或空标题音乐播放器的诊断连接状态。
/// Diagnostic connection state of a running music player detected by Melos.
/// </summary>
public enum PlayerDiagnosticState
{
    /// <summary>播放器正在运行，当前未输出活动音频且未建立有效曲目会话。/ Player is running without active audio output or a titled media session.</summary>
    RunningWithoutSmtc = 0,

    /// <summary>播放器正在输出活动音频（WASAPI Active），但尚未向 Melos 传递歌名。/ Player is actively outputting audio (WASAPI Active) without sending a track title to Melos.</summary>
    PlayingWithoutSmtc = 1,

    /// <summary>播放器已产生会话，但被用户的来源允许列表拦截。/ Player produced a session that is excluded by the user's allow-list.</summary>
    FilteredByAllowList = 2,

    /// <summary>播放器已建立会话，但返回的曲目标题为空。/ Player is connected to a media session, but its reported track title is empty.</summary>
    ConnectedEmptyTitle = 3
}

/// <summary>
/// 描述一个正在运行、但当前未被 Melos 捕获有效歌名的本地音乐播放器及其排查建议。
/// Describes a known music player that is currently running without a titled media session in Melos,
/// together with actionable troubleshooting guidance.
/// </summary>
/// <param name="PlayerId">稳定的播放器标识（如 <c>netease</c>）。/ Stable player identifier (such as <c>netease</c>).</param>
/// <param name="DisplayName">面向用户的播放器名称。/ User-facing player display name.</param>
/// <param name="ProcessName">检测到的进程名（不含扩展名）。/ Detected process name without extension.</param>
/// <param name="IsFilteredByAllowList">是否因用户开启“来源允许列表”而被拦截。/ Whether the player is currently blocked by the SMTC allow-list.</param>
/// <param name="HasAudioSession">该播放器当前是否正在输出活动音频（WASAPI Active）。/ Whether the player currently owns an active WASAPI audio session.</param>
/// <param name="GuideKey">指向操作指南的本地化文案键。/ Localization key pointing to the player's troubleshooting guide.</param>
/// <param name="State">细分的 4 态诊断状态。/ Granular diagnostic state for UI guidance.</param>
/// <param name="SourceId">匹配的来源标识（便于“允许此来源”一键放行）。/ Matched or canonical source identifier (used for one-click allow-list recovery).</param>
public sealed record UnconnectedPlayerDiagnostic(
    string PlayerId,
    string DisplayName,
    string ProcessName,
    bool IsFilteredByAllowList,
    bool HasAudioSession,
    string GuideKey,
    PlayerDiagnosticState State = PlayerDiagnosticState.RunningWithoutSmtc,
    string SourceId = "");

/// <summary>
/// 纯策略：将运行中的进程、活动 WASAPI 音频会话和当前已连接的 SMTC/独立提供器来源交叉比对，
/// 识别“正在运行却未传出有效歌名”的音乐播放器并匹配精准排查指南。
/// Pure policy that cross-references running processes, active WASAPI audio sessions, and titled SMTC/provider sources
/// to identify running music players not yet delivering a track title to Melos and assign actionable setup guidance.
/// </summary>
public static class RunningPlayerDiagnosticPolicy
{
    internal const string FilteredByAllowListGuideKey = "Media.Diagnostic.Guide.FilteredByAllowList";

    private sealed record KnownPlayerSpec(
        string PlayerId,
        string? DisplayNameKey,
        string BrandName,
        string DefaultSourceId,
        string[] ProcessNames,
        string[] SourceTokens,
        string GuideKey);

    private static readonly KnownPlayerSpec[] KnownPlayers =
    [
        new("netease", "Service.MediaSource.NetEaseCloudMusic", string.Empty, "cloudmusic",
            ["cloudmusic"], MediaSourceKindPolicy.NetEaseIdFragments, "Media.Diagnostic.Guide.NetEase"),
        new("qqmusic", "Service.MediaSource.QQMusic", string.Empty, "Tencent.QQMusic",
            ["QQMusic"], MediaSourceKindPolicy.QQMusicIdFragments, "Media.Diagnostic.Guide.QQMusic"),
        new("kugou", "Service.MediaSource.Kugou", string.Empty, "KuGou.exe",
            ["KuGou", "KuGouMusic", "kgmusic"], MediaSourceKindPolicy.KugouIdFragments, "Media.Diagnostic.Guide.Kugou"),
        new("bodian", "Service.MediaSource.Bodian", string.Empty, "bodian_pc.exe",
            ["bodian_pc"], MediaSourceKindPolicy.BodianIdFragments, "Media.Diagnostic.Guide.Bodian"),
        new("sodamusic", "Service.MediaSource.SodaMusic", string.Empty, "SodaMusic.exe",
            ["SodaMusic"], MediaSourceKindPolicy.SodaMusicIdFragments, "Media.Diagnostic.Guide.SodaMusic"),
        new("lxmusic", "Service.MediaSource.LxMusic", string.Empty, "lx-music-desktop.exe",
            ["lx-music-desktop"], MediaSourceKindPolicy.LxMusicIdFragments, "Media.Diagnostic.Guide.LxMusic"),
        new("anylisten", null, "AnyListen", "any-listen.exe",
            ["any-listen", "AnyListen"], MediaSourceKindPolicy.AnyListenIdFragments, "Media.Diagnostic.Guide.AnyListen"),
        new("aimp", null, "AIMP", "AIMP.exe",
            ["AIMP"], MediaSourceKindPolicy.AimpIdFragments, "Media.Diagnostic.Guide.Aimp"),
        new("foobar2000", null, "foobar2000", "foobar2000.exe",
            ["foobar2000"], MediaSourceKindPolicy.FoobarIdFragments, "Media.Diagnostic.Guide.Foobar2000"),
        new("musicbee", null, "MusicBee", "MusicBee.exe",
            ["MusicBee"], MediaSourceKindPolicy.MusicBeeIdFragments, "Media.Diagnostic.Guide.MusicBee"),
        new("spotify", null, "Spotify", "Spotify.exe",
            ["Spotify"], ["spotify"], "Media.Diagnostic.Guide.Spotify"),
        new("applemusic", null, "Apple Music", "AppleMusic.exe",
            ["AppleMusic"], MediaSourceKindPolicy.AppleMusicIdFragments, "Media.Diagnostic.Guide.AppleMusic"),
        new("saltplayer", "Service.MediaSource.SaltPlayer", string.Empty, "SaltPlayer.exe",
            ["SaltPlayer", "SaltPlayerDesktop"], MediaSourceKindPolicy.SaltPlayerIdFragments, "Media.Diagnostic.Guide.SaltPlayer"),
        new("potplayer", null, "PotPlayer", "PotPlayerMini64.exe",
            ["PotPlayerMini64", "PotPlayerMini", "PotPlayer64", "PotPlayer"], ["potplayer", "daum"], "Media.Diagnostic.Guide.PotPlayer"),
        new("vlc", null, "VLC", "vlc.exe",
            ["vlc"], ["vlc"], "Media.Diagnostic.Guide.Vlc"),
        new("yesplaymusic", null, "YesPlayMusic", "YesPlayMusic.exe",
            ["YesPlayMusic"], MediaSourceKindPolicy.YesPlayMusicIdFragments, "Media.Diagnostic.Guide.GenericSmtc")
    ];

    /// <summary>
    /// 根据当前运行进程、活动音频会话与已连接来源，计算需要向用户提示的未连接或空标题播放器列表。
    /// Computes the list of running music players that need user-facing troubleshooting guidance.
    /// </summary>
    public static IReadOnlyList<UnconnectedPlayerDiagnostic> Evaluate(
        IReadOnlyCollection<string> runningProcessNames,
        IReadOnlyCollection<string> audioSessionProcessNames,
        IReadOnlyCollection<string> activeSessionSourceIds,
        IReadOnlyCollection<string> discoveredSourceIds,
        SmtcSourceFilterSettings filterSettings,
        IReadOnlyCollection<string>? emptyTitleSessionSourceIds = null)
    {
        if (runningProcessNames.Count == 0)
        {
            return Array.Empty<UnconnectedPlayerDiagnostic>();
        }

        var normalizedFilter = filterSettings.Normalize();
        var runningSet = new HashSet<string>(runningProcessNames, StringComparer.OrdinalIgnoreCase);
        var audioSet = new HashSet<string>(audioSessionProcessNames, StringComparer.OrdinalIgnoreCase);
        var emptyTitleIds = emptyTitleSessionSourceIds ?? Array.Empty<string>();
        var results = new List<UnconnectedPlayerDiagnostic>();

        foreach (var spec in KnownPlayers)
        {
            var matchedProcess = spec.ProcessNames.FirstOrDefault(runningSet.Contains);
            if (matchedProcess is null)
            {
                continue;
            }

            if (activeSessionSourceIds.Any(sourceId => MediaSourceKindPolicy.MatchesSourceId(sourceId, spec.SourceTokens)))
            {
                continue;
            }

            var filteredSourceId = normalizedFilter.Enabled
                ? discoveredSourceIds.FirstOrDefault(sourceId =>
                    MediaSourceKindPolicy.MatchesSourceId(sourceId, spec.SourceTokens) &&
                    !MediaSourceFilterPolicy.IsAllowed(sourceId, normalizedFilter))
                : null;
            var filteredByAllowList = !string.IsNullOrWhiteSpace(filteredSourceId);

            var emptyTitleSourceId = emptyTitleIds.FirstOrDefault(sourceId =>
                MediaSourceKindPolicy.MatchesSourceId(sourceId, spec.SourceTokens));
            var connectedEmptyTitle = !filteredByAllowList && !string.IsNullOrWhiteSpace(emptyTitleSourceId);

            var hasActiveAudio = spec.ProcessNames.Any(audioSet.Contains);
            var state = filteredByAllowList
                ? PlayerDiagnosticState.FilteredByAllowList
                : connectedEmptyTitle
                    ? PlayerDiagnosticState.ConnectedEmptyTitle
                    : hasActiveAudio
                        ? PlayerDiagnosticState.PlayingWithoutSmtc
                        : PlayerDiagnosticState.RunningWithoutSmtc;

            var matchedSourceId = filteredSourceId
                ?? emptyTitleSourceId
                ?? discoveredSourceIds.FirstOrDefault(sourceId => MediaSourceKindPolicy.MatchesSourceId(sourceId, spec.SourceTokens))
                ?? spec.DefaultSourceId;

            var displayName = spec.DisplayNameKey is null
                ? spec.BrandName
                : ResolveLocalizedName(spec.DisplayNameKey, spec.PlayerId);

            results.Add(new UnconnectedPlayerDiagnostic(
                spec.PlayerId,
                displayName,
                matchedProcess,
                filteredByAllowList,
                hasActiveAudio,
                filteredByAllowList ? FilteredByAllowListGuideKey : spec.GuideKey,
                state,
                matchedSourceId));
        }

        return results
            .OrderByDescending(item => item.HasAudioSession)
            .ThenByDescending(item => item.IsFilteredByAllowList)
            .ThenByDescending(item => item.State == PlayerDiagnosticState.ConnectedEmptyTitle)
            .ThenBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static string ResolveLocalizedName(string key, string fallback)
    {
        var text = Translations.Get(key);
        return string.IsNullOrWhiteSpace(text) || string.Equals(text, key, StringComparison.Ordinal)
            ? fallback
            : text;
    }
}

/// <summary>
/// 使用标准 Windows 进程与 WASAPI 活动音频会话接口探测正在运行却未传出有效歌名的音乐播放器。
/// Probes running music players lacking a titled SMTC/provider session using official Windows process and active WASAPI APIs.
/// </summary>
public sealed class RunningPlayerDiagnosticService
{
    private readonly ApplicationVolumeService? _audioVolumes;

    /// <summary>
    /// 创建运行中播放器诊断服务。
    /// Creates the running-player diagnostic service.
    /// </summary>
    public RunningPlayerDiagnosticService(ApplicationVolumeService? audioVolumes = null)
    {
        _audioVolumes = audioVolumes;
    }

    /// <summary>
    /// 扫描当前运行中的音乐播放器并返回尚未传出有效歌名的诊断条目。
    /// Scans currently running music players and returns diagnostics for those not delivering a track title to Melos.
    /// </summary>
    public IReadOnlyList<UnconnectedPlayerDiagnostic> Diagnose(
        IReadOnlyCollection<string> activeSessionSourceIds,
        IReadOnlyCollection<string> discoveredSourceIds,
        SmtcSourceFilterSettings filterSettings,
        IReadOnlyCollection<string>? emptyTitleSessionSourceIds = null)
    {
        var runningProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(process.ProcessName))
                        {
                            runningProcesses.Add(process.ProcessName);
                        }
                    }
                    catch
                    {
                        // Process may exit during enumeration.
                    }
                }
            }
        }
        catch
        {
            return Array.Empty<UnconnectedPlayerDiagnostic>();
        }

        var audioProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_audioVolumes is not null)
        {
            try
            {
                foreach (var processName in _audioVolumes.GetActiveAudioProcessNames())
                {
                    if (!string.IsNullOrWhiteSpace(processName))
                    {
                        audioProcesses.Add(processName);
                    }
                }
            }
            catch
            {
                // Core Audio enumeration is best-effort for diagnostic prioritization.
            }
        }

        return RunningPlayerDiagnosticPolicy.Evaluate(
            runningProcesses,
            audioProcesses,
            activeSessionSourceIds,
            discoveredSourceIds,
            filterSettings,
            emptyTitleSessionSourceIds);
    }

    /// <summary>
    /// 返回当前持有活动（<c>AudioSessionStateActive</c>）WASAPI 音频会话的进程名集合；无音频服务或枚举失败时返回空集合。
    /// Returns process names currently holding an active (<c>AudioSessionStateActive</c>) WASAPI audio session, or an empty collection on failure.
    /// </summary>
    internal IReadOnlyCollection<string> GetActiveAudioProcessNames()
    {
        if (_audioVolumes is null)
        {
            return Array.Empty<string>();
        }

        try
        {
            return _audioVolumes.GetActiveAudioProcessNames();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// 判断指定进程名当前是否存在处于活动输出状态（<c>AudioSessionStateActive</c>）的 WASAPI 音频会话。
    /// Checks whether the specified process currently holds an active (<c>AudioSessionStateActive</c>) Windows Core Audio session.
    /// </summary>
    public bool HasActiveAudioSession(string processName)
    {
        if (_audioVolumes is null || string.IsNullOrWhiteSpace(processName))
        {
            return false;
        }

        try
        {
            return _audioVolumes.GetActiveAudioProcessNames()
                .Any(name => string.Equals(name, processName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 兼容入口：判断指定进程名当前是否存在活动的 WASAPI 音频会话。
    /// Compatibility alias for <see cref="HasActiveAudioSession"/>.
    /// </summary>
    public bool HasAudioSession(string processName) => HasActiveAudioSession(processName);
}
