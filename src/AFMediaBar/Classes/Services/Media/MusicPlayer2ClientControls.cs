using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 描述已定位到的 MusicPlayer2 主窗口句柄及进程上下文。
/// Describes a located MusicPlayer2 main window handle and its owning process context.
/// </summary>
/// <param name="Window">主对话框窗口句柄。/ Main dialog window handle.</param>
/// <param name="ProcessId">所属进程 ID。/ Owning process identifier.</param>
/// <param name="ExecutableDirectory">可执行文件所在目录（用于解析便携模式配置目录）。/ Executable directory used to resolve portable-mode config storage.</param>
/// <param name="Caption">当前窗口标题。/ Current window title.</param>
/// <param name="IsVisible">主窗口当前是否可见。/ Whether the main window is currently visible.</param>
/// <param name="IsMinimized">主窗口当前是否最小化。/ Whether the main window is currently minimized.</param>
internal sealed record MusicPlayer2WindowHandle(
    nint Window,
    int ProcessId,
    string? ExecutableDirectory,
    string Caption,
    bool IsVisible,
    bool IsMinimized);

/// <summary>
/// MusicPlayer2（<c>zhongyang219/MusicPlayer2</c>）来源识别与非侵入式「我喜欢」收藏适配。
///
/// MusicPlayer2 原生实现了 Windows SMTC（曲名、歌手、封面、时间线与播控已由 SMTC 管线接管），其 MFC 主对话框使用固定窗口类
/// <c>MusicPlayer_l3gwYT</c> 并在收到 <c>WM_COMMAND (ID_ADD_REMOVE_FROM_FAVOURITE = 33103)</c> 时直接切换当前曲目的收藏状态并立即保存
/// <c>playlist\favourite.playlist</c>。本模块通过只读解析 <c>favourite.playlist</c> 读取红心状态，并通过不抢焦点的
/// <c>PostMessageW</c> 投递命令、再轮询播放列表变更以确认写入结果，在窗口最小化或隐藏至托盘时同样有效。
///
/// Source recognition and non-intrusive favorite adaptation for MusicPlayer2 (<c>zhongyang219/MusicPlayer2</c>).
/// MusicPlayer2 natively implements Windows SMTC for metadata, artwork, timeline, and transport controls, while its MFC main
/// dialog (<c>MusicPlayer_l3gwYT</c>) handles <c>WM_COMMAND (ID_ADD_REMOVE_FROM_FAVOURITE = 33103)</c> to toggle the active
/// track's favorite state and immediately saves <c>playlist\favourite.playlist</c>. Reads inspect <c>favourite.playlist</c>
/// non-exclusively and writes post <c>WM_COMMAND</c> without stealing focus, then verify the playlist change on disk.
/// </summary>
public static class MusicPlayer2ClientControls
{
    /// <summary>面向用户展示的规范播放器名称。/ Canonical user-facing display name for MusicPlayer2.</summary>
    public const string DisplayName = "MusicPlayer2";

    internal const string ProcessName = "MusicPlayer2";
    internal const string MainWindowClass = "MusicPlayer_l3gwYT";
    internal const uint WmCommand = 0x0111;

    // Verified stable across MusicPlayer2 V2.73–V2.78+ in MusicPlayer2/resource.h & MusicPlayerDlg.cpp:
    // #define ID_ADD_REMOVE_FROM_FAVOURITE 33103
    // ON_COMMAND(ID_ADD_REMOVE_FROM_FAVOURITE, &CMusicPlayerDlg::OnAddRemoveFromFavourite)
    internal const int CommandIdAddRemoveFromFavourite = 33103;

    private const int MaxKnownTrackCacheEntries = 32;
    private static readonly SemaphoreSlim Access = new(1, 1);
    private static readonly object KnownCacheGate = new();
    private static readonly Dictionary<string, string> KnownTrackEntries = new(StringComparer.Ordinal);
    private static readonly Queue<string> KnownTrackOrder = new();

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex LeadingTrackNumberRegex = new(
        @"^(?:\d{1,2}\s*[-–—.]\s*\d{1,3}|\d{1,3})\s*(?:[-–—.、]|(?=\s))\s*",
        RegexOptions.Compiled);
    private static readonly Regex TrailingParentheticalRegex = new(
        @"\s*(?:\([^()]*\)|\[[^\[\]]*\]|【[^【】]*】)\s*$",
        RegexOptions.Compiled);
    private static readonly Regex CaptionSeparatorRegex = new(
        @"\s+[-–—]\s+",
        RegexOptions.Compiled);
    private static readonly Regex WindowTitleSuffixRegex = new(
        @"\s*[-–—]\s*MusicPlayer2(?:\s*\([^)]*\))*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex IdleWindowTitleRegex = new(
        @"^MusicPlayer2(?:\s*\([^)]*\))*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly char[] ArtistSeparators = ['/', '、', ',', '，', '&', ';', '\\'];
    private static readonly HashSet<string> AudioFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".ape", ".wma",
        ".alac", ".wv", ".dsf", ".dff", ".aiff", ".aif", ".mpc", ".mp4", ".mka", ".tak", ".tta"
    };
    internal static bool IsAudioPath(string path) => AudioFileExtensions.Contains(Path.GetExtension(path));

    private static readonly HashSet<string> UnknownArtistPlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "<未知艺术家>", "未知艺术家", "<unknown artist>", "unknown artist", "<unknown>", "unknown"
    };

    /// <summary>
    /// 判断给定的 SMTC 来源标识或显示名称是否对应 MusicPlayer2（大小写不敏感，带词边界校验以避免误匹配无关应用）。
    /// Determines whether the supplied SMTC source identifier or display name represents MusicPlayer2
    /// (case-insensitive with token-boundary checks to avoid matching unrelated apps).
    /// </summary>
    public static bool IsMusicPlayer2Source(string? sourceId, string? displayName = null) =>
        ContainsMusicPlayer2Token(sourceId) || ContainsMusicPlayer2Token(displayName);

    /// <summary>
    /// 判断当前媒体快照是否可交由 MusicPlayer2 客户端收藏管线处理。
    /// Determines whether the given media snapshot should route through MusicPlayer2's favorite pipeline.
    /// </summary>
    internal static bool Supports(MediaSnapshot track) =>
        track.IsConnected &&
        !string.IsNullOrWhiteSpace(track.Title) &&
        IsMusicPlayer2Source(track.SourceId, track.SourceName);

    // One bounded signal for a burst of create/truncate/write/rename notifications.
    // Do not walk playlists, touch the player window, or read on a file callback thread.
    internal static async Task WatchFavoritePlaylistAsync(string path, Action read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;
        using var watcher = new FileSystemWatcher(directory, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        var changes = Channel.CreateBounded<bool>(1);
        void Signal(object sender, FileSystemEventArgs args) => changes.Writer.TryWrite(true);
        watcher.Changed += Signal;
        watcher.Created += Signal;
        watcher.Deleted += Signal;
        watcher.Renamed += Signal;
        watcher.Error += (_, _) => changes.Writer.TryComplete();
        watcher.EnableRaisingEvents = true;
        read();
        while (await changes.Reader.WaitToReadAsync(token).ConfigureAwait(false))
        {
            await Task.Delay(150, token).ConfigureAwait(false);
            changes.Reader.TryRead(out _);
            read();
        }
    }

    /// <summary>
    /// 读取或切换 MusicPlayer2 当前曲目的收藏状态；<paramref name="target"/> 为 <see langword="null"/> 时只读不写。
    /// Reads or toggles MusicPlayer2's favorite state for the active track; a <see langword="null"/> <paramref name="target"/> performs a read-only check.
    /// </summary>
    internal static async Task<bool?> ApplyFavoriteAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        if (!Supports(track) || !await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            return await Task.Run<bool?>(async () =>
            {
                token.ThrowIfCancellationRequested();
                var player = FindMainWindow(track, token);
                if (player is null)
                {
                    return null;
                }

                var playlistPath = ResolveFavouritePlaylistPath(player.ExecutableDirectory);
                if (playlistPath is null)
                {
                    return null;
                }

                var beforeLines = await ReadPlaylistLinesAsync(playlistPath, token).ConfigureAwait(false);
                var currentlyLiked = IsTrackInPlaylist(beforeLines, track, player.Caption);
                if (!target.HasValue || target.Value == currentlyLiked)
                {
                    return currentlyLiked;
                }

                token.ThrowIfCancellationRequested();
                if (!OwnsWindow(player.Window, player.ProcessId) || !IsWindowEnabled(player.Window))
                {
                    return null;
                }

                var liveCaption = ReadWindowText(player.Window);
                if (TryExtractWindowTrackCaption(liveCaption, out _) &&
                    !MatchesWindowTitle(liveCaption, track.Title, track.Artist))
                {
                    return null;
                }

                if (!PlayerWindowAccess.CanControl(player.ProcessId)) return null;
                if (!PostMessageW(player.Window, WmCommand, (nint)CommandIdAddRemoveFromFavourite, 0))
                {
                    PlayerWindowAccess.Warn($"MusicPlayer2 WM_COMMAND failed ({Marshal.GetLastWin32Error()})", player.ProcessId);
                    return null;
                }

                for (var attempt = 0; attempt < 10; attempt++)
                {
                    await Task.Delay(160, token).ConfigureAwait(false);
                    if (!OwnsWindow(player.Window, player.ProcessId))
                    {
                        return null;
                    }

                    var afterLines = await ReadPlaylistLinesAsync(playlistPath, token).ConfigureAwait(false);
                    var (added, removed) = ComputePlaylistDiff(beforeLines, afterLines);
                    if (added.Count == 1 && removed.Count == 0)
                    {
                        RememberTrackEntry(track.Title, track.Artist, added[0]);
                        return true;
                    }

                    if (removed.Count == 1 && added.Count == 0)
                    {
                        RememberTrackEntry(track.Title, track.Artist, removed[0]);
                        return false;
                    }

                    var observed = IsTrackInPlaylist(afterLines, track, liveCaption);
                    if (observed == target.Value)
                    {
                        return target.Value;
                    }
                }

                return null;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            Access.Release();
        }
    }

    /// <summary>
    /// 查找正在运行的 MusicPlayer2 主窗口（支持常规、最小化及隐藏至系统托盘状态，不抢占焦点）。
    /// Locates the running MusicPlayer2 main window across visible, minimized, and tray-hidden states without stealing focus.
    /// </summary>
    internal static MusicPlayer2WindowHandle? FindMainWindow(MediaSnapshot? track, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var candidates = new List<MusicPlayer2WindowHandle>();
        var seenHandles = new HashSet<nint>();

        // 快速路径：按 MusicPlayer2 固定 MFC 对话框类名查找，支持托盘隐藏窗口且无需全进程枚举。
        // Fast path: locate the fixed MFC dialog class directly, which includes tray-hidden windows without enumerating all processes.
        nint cursor = IntPtr.Zero;
        while ((cursor = NativeMethods.FindWindowEx(IntPtr.Zero, cursor, MainWindowClass, null)) != IntPtr.Zero)
        {
            token.ThrowIfCancellationRequested();
            if (NativeMethods.GetWindowThreadProcessId(cursor, out int pid) == 0 || pid <= 0)
            {
                continue;
            }

            if (!TryInspectMusicPlayer2Process(pid, out var exeDir))
            {
                continue;
            }

            if (seenHandles.Add(cursor))
            {
                candidates.Add(CreateWindowHandle(cursor, pid, exeDir));
            }
        }

        // 回退路径：若兼容分支更改了窗口类名，则按进程名 MusicPlayer2 定位顶层窗口。
        // Fallback path: if a fork or legacy build changed the dialog class name, locate top-level windows owned by MusicPlayer2.exe.
        if (candidates.Count == 0)
        {
            var processDirectories = new Dictionary<int, string?>();
            var processes = Process.GetProcessesByName(ProcessName);
            try
            {
                foreach (var process in processes)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (process.HasExited)
                        {
                            continue;
                        }

                        var exeDir = TryGetProcessDirectory(process);
                        processDirectories[process.Id] = exeDir;
                        var mainHandle = process.MainWindowHandle;
                        if (mainHandle != IntPtr.Zero && seenHandles.Add(mainHandle))
                        {
                            candidates.Add(CreateWindowHandle(mainHandle, process.Id, exeDir));
                        }
                    }
                    catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException)
                    {
                        // Process exited while inspecting.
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

            if (candidates.Count == 0 && processDirectories.Count > 0)
            {
                NativeMethods.EnumWindows((hwnd, _) =>
                {
                    if (NativeMethods.GetWindowThreadProcessId(hwnd, out int pid) == 0 ||
                        !processDirectories.TryGetValue(pid, out var exeDir))
                    {
                        return true;
                    }

                    var caption = ReadWindowText(hwnd);
                    if (string.IsNullOrWhiteSpace(caption) ||
                        !ContainsMusicPlayer2Token(caption))
                    {
                        return true;
                    }

                    if (seenHandles.Add(hwnd))
                    {
                        candidates.Add(new MusicPlayer2WindowHandle(
                            Window: hwnd,
                            ProcessId: pid,
                            ExecutableDirectory: exeDir,
                            Caption: caption,
                            IsVisible: NativeMethods.IsWindowVisible(hwnd),
                            IsMinimized: NativeMethods.IsIconic(hwnd)));
                    }

                    return true;
                }, IntPtr.Zero);
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        if (track is null || string.IsNullOrWhiteSpace(track.Title))
        {
            return null;
        }

        var matching = candidates
            .Where(item => MatchesWindowTitle(item.Caption, track.Title, track.Artist))
            .Take(2)
            .ToArray();
        return matching.Length == 1 ? matching[0] : null;
    }

    /// <summary>
    /// 按 MusicPlayer2 的便携模式/AppData 规则解析其配置目录。
    /// Resolves MusicPlayer2's active config directory following its portable-mode and AppData rules.
    /// </summary>
    internal static string? ResolveConfigDirectory(
        string? executableDirectory,
        string? appDataRoot = null,
        bool rejectTempPortableDirectory = true)
    {
        var resolvedAppDataRoot = string.IsNullOrWhiteSpace(appDataRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)
            : appDataRoot;
        var appDataConfigDir = string.IsNullOrWhiteSpace(resolvedAppDataRoot)
            ? null
            : Path.Combine(resolvedAppDataRoot, DisplayName);

        if (!string.IsNullOrWhiteSpace(executableDirectory) && Directory.Exists(executableDirectory))
        {
            var globalCfgPath = Path.Combine(executableDirectory, "global_cfg.ini");
            var portableMode = TryReadPortableMode(globalCfgPath);
            var allowPortableInExecutableDir = !rejectTempPortableDirectory || !IsUnderTempDirectory(executableDirectory);
            if (portableMode == true && allowPortableInExecutableDir)
            {
                if (HasMusicPlayer2Data(executableDirectory))
                {
                    return executableDirectory;
                }

                if (appDataConfigDir is not null && HasMusicPlayer2Data(appDataConfigDir))
                {
                    return appDataConfigDir;
                }

                return executableDirectory;
            }

            if (portableMode == false || (portableMode == true && !allowPortableInExecutableDir))
            {
                if (appDataConfigDir is not null && HasMusicPlayer2Data(appDataConfigDir))
                {
                    return appDataConfigDir;
                }

                if (allowPortableInExecutableDir && HasMusicPlayer2Data(executableDirectory))
                {
                    return executableDirectory;
                }

                return appDataConfigDir is not null && Directory.Exists(appDataConfigDir) ? appDataConfigDir : null;
            }

            // Mirrors CMusicPlayerApp::LoadGlobalConfig when global_cfg.ini is absent:
            // portable mode defaults to !File.Exists(%APPDATA%\MusicPlayer2\config.ini).
            if (appDataConfigDir is not null && File.Exists(Path.Combine(appDataConfigDir, "config.ini")))
            {
                return appDataConfigDir;
            }

            if (allowPortableInExecutableDir && HasMusicPlayer2Data(executableDirectory))
            {
                return executableDirectory;
            }
        }

        if (appDataConfigDir is not null && HasMusicPlayer2Data(appDataConfigDir))
        {
            return appDataConfigDir;
        }

        return null;
    }

    /// <summary>
    /// 解析 MusicPlayer2「我喜欢」播放列表文件（<c>playlist\favourite.playlist</c>）路径。
    /// Resolves MusicPlayer2's "My Favourite" playlist file path (<c>playlist\favourite.playlist</c>).
    /// </summary>
    internal static string? ResolveFavouritePlaylistPath(
        string? executableDirectory,
        string? appDataRoot = null,
        bool rejectTempPortableDirectory = true)
    {
        var configDir = ResolveConfigDirectory(executableDirectory, appDataRoot, rejectTempPortableDirectory);
        if (string.IsNullOrWhiteSpace(configDir))
        {
            return null;
        }

        var playlistDir = Path.Combine(configDir, "playlist");
        var favouritePath = Path.Combine(playlistDir, "favourite.playlist");
        if (File.Exists(favouritePath) || Directory.Exists(playlistDir) || File.Exists(Path.Combine(configDir, "config.ini")))
        {
            return favouritePath;
        }

        return null;
    }

    /// <summary>
    /// 从 MusicPlayer2 主窗口标题中提取当前曲目部分（去除 <c>- MusicPlayer2</c> 及播放内核后缀）。
    /// Extracts the track portion from MusicPlayer2's main window title, stripping <c>- MusicPlayer2</c> and audio-core suffixes.
    /// </summary>
    internal static bool TryExtractWindowTrackCaption(string? caption, out string trackCaption)
    {
        trackCaption = string.Empty;
        if (string.IsNullOrWhiteSpace(caption))
        {
            return false;
        }

        var trimmed = caption.Trim();
        if (IdleWindowTitleRegex.IsMatch(trimmed))
        {
            return false;
        }

        var match = WindowTitleSuffixRegex.Match(trimmed);
        if (!match.Success)
        {
            return false;
        }

        trackCaption = trimmed[..match.Index].Trim();
        return trackCaption.Length > 0;
    }

    /// <summary>
    /// 校验 MusicPlayer2 窗口标题是否与当前 SMTC 曲目一致。
    /// Verifies whether a MusicPlayer2 window caption matches the active SMTC track.
    /// </summary>
    internal static bool MatchesWindowTitle(string? caption, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(title) || !TryExtractWindowTrackCaption(caption, out var trackCaption))
        {
            return false;
        }

        var candidate = StripAudioExtensionIfKnown(trackCaption);
        return MatchesTrackText(candidate, title, artist);
    }

    /// <summary>
    /// 判断 <c>favourite.playlist</c> 中的单行条目（普通音频路径或 CUE/URL 管道分隔行）是否对应指定曲目。
    /// Determines whether a single line in <c>favourite.playlist</c> (local path or pipe-delimited CUE/URL entry) matches the track.
    /// </summary>
    internal static bool MatchesPlaylistEntry(
        string entryLine,
        string title,
        string artist,
        string? windowTrackCaption = null)
    {
        if (string.IsNullOrWhiteSpace(entryLine) || string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        var trimmed = entryLine.Trim();
        var pipeIndex = trimmed.IndexOf('|');
        if (pipeIndex > 0)
        {
            var parts = trimmed.Split('|');
            if (parts.Length >= 6)
            {
                var cueTitle = parts[4].Trim();
                var cueArtist = parts[5].Trim();
                if (!string.IsNullOrWhiteSpace(cueTitle))
                {
                    if (!TitlesMatch(cueTitle, title))
                    {
                        return false;
                    }

                    if (string.IsNullOrWhiteSpace(artist) || IsUnknownArtist(artist) ||
                        string.IsNullOrWhiteSpace(cueArtist) || IsUnknownArtist(cueArtist))
                    {
                        return true;
                    }

                    return ArtistsMatch(cueArtist, artist);
                }
            }

            trimmed = parts[0].Trim();
            if (trimmed.Length == 0)
            {
                return false;
            }
        }

        var fileName = ExtractFileName(trimmed);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(stem))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(windowTrackCaption))
        {
            var normalizedWindowCaption = windowTrackCaption.Trim();
            if (string.Equals(fileName, normalizedWindowCaption, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(stem, StripAudioExtensionIfKnown(normalizedWindowCaption), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return MatchesTrackText(stem, title, artist);
    }

    /// <summary>
    /// 判断曲目是否存在于给定 <c>favourite.playlist</c> 行集合中（结合本会话已确认的路径缓存）。
    /// Checks whether the track is present in the supplied <c>favourite.playlist</c> lines, honoring session-learned exact paths.
    /// </summary>
    internal static bool IsTrackInPlaylist(
        IReadOnlyList<string> playlistLines,
        MediaSnapshot track,
        string? windowCaption = null)
    {
        if (playlistLines.Count == 0 || string.IsNullOrWhiteSpace(track.Title))
        {
            return false;
        }

        var rememberedEntry = TryGetRememberedTrackEntry(track.Title, track.Artist);
        if (rememberedEntry is not null &&
            playlistLines.Any(line => string.Equals(line.Trim(), rememberedEntry, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        TryExtractWindowTrackCaption(windowCaption, out var windowTrackCaption);
        foreach (var line in playlistLines)
        {
            if (MatchesPlaylistEntry(line, track.Title, track.Artist, windowTrackCaption))
            {
                return true;
            }
        }

        return false;
    }

    internal static (List<string> Added, List<string> Removed) ComputePlaylistDiff(
        IReadOnlyList<string> beforeLines,
        IReadOnlyList<string> afterLines)
    {
        var beforeSet = new HashSet<string>(
            beforeLines.Select(static line => line.Trim()).Where(static line => line.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        var afterSet = new HashSet<string>(
            afterLines.Select(static line => line.Trim()).Where(static line => line.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        var added = afterSet.Where(line => !beforeSet.Contains(line)).ToList();
        var removed = beforeSet.Where(line => !afterSet.Contains(line)).ToList();
        return (added, removed);
    }

    private static bool ContainsMusicPlayer2Token(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        const string token = "musicplayer2";
        var searchFrom = 0;
        while (searchFrom < value.Length)
        {
            var index = value.IndexOf(token, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return false;
            }

            var end = index + token.Length;
            var leftBoundaryOk = index == 0 || !char.IsLetterOrDigit(value[index - 1]);
            var rightBoundaryOk = end == value.Length || !char.IsLetterOrDigit(value[end]);
            if (leftBoundaryOk && rightBoundaryOk)
            {
                return true;
            }

            searchFrom = index + 1;
        }

        return false;
    }

    private static bool MatchesTrackText(string candidate, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        var trimmed = candidate.Trim();
        var withoutTrackNumber = StripLeadingTrackNumber(trimmed);
        var variants = string.Equals(trimmed, withoutTrackNumber, StringComparison.Ordinal)
            ? new[] { trimmed }
            : new[] { trimmed, withoutTrackNumber };

        foreach (var variant in variants)
        {
            if (TitlesMatch(variant, title))
            {
                return true;
            }

            var separators = CaptionSeparatorRegex.Matches(variant);
            if (separators.Count == 0)
            {
                continue;
            }

            foreach (Match separator in separators)
            {
                var left = variant[..separator.Index].Trim();
                var right = variant[(separator.Index + separator.Length)..].Trim();
                if (left.Length == 0 || right.Length == 0)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(artist) || IsUnknownArtist(artist))
                {
                    if (TitlesMatch(left, title) || TitlesMatch(right, title))
                    {
                        return true;
                    }
                }
                else if ((TitlesMatch(left, title) && ArtistsMatch(right, artist)) ||
                         (ArtistsMatch(left, artist) && TitlesMatch(right, title)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TitlesMatch(string leftRaw, string rightRaw)
    {
        var left = NormalizeText(leftRaw);
        var right = NormalizeText(rightRaw);
        if (left.Length == 0 || right.Length == 0)
        {
            return false;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return true;
        }

        return string.Equals(StripTrailingParenthetical(left), StripTrailingParenthetical(right), StringComparison.Ordinal);
    }

    private static bool ArtistsMatch(string leftRaw, string rightRaw)
    {
        var left = NormalizeText(leftRaw);
        var right = NormalizeText(rightRaw);
        if (left.Length == 0 || right.Length == 0)
        {
            return false;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return true;
        }

        var leftTokens = SplitArtists(left);
        var rightTokens = SplitArtists(right);
        if (leftTokens.Length == 0 || leftTokens.Length != rightTokens.Length)
        {
            return false;
        }

        return leftTokens.SequenceEqual(rightTokens, StringComparer.Ordinal) ||
               new HashSet<string>(leftTokens, StringComparer.Ordinal).SetEquals(rightTokens);
    }

    private static string NormalizeText(string value)
    {
        var normalized = value.Trim().Normalize(NormalizationForm.FormKC)
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'')
            .Replace('\u201C', '"')
            .Replace('\u201D', '"')
            .Replace('\u2013', '-')
            .Replace('\u2014', '-')
            .Replace('\u2212', '-')
            .Replace('\u2010', '-');
        return WhitespaceRegex.Replace(normalized, " ").Trim().ToLowerInvariant();
    }

    private static string StripLeadingTrackNumber(string value)
    {
        var stripped = LeadingTrackNumberRegex.Replace(value, string.Empty).Trim();
        return stripped.Length > 0 ? stripped : value;
    }

    private static string StripTrailingParenthetical(string value)
    {
        var current = value;
        while (true)
        {
            var match = TrailingParentheticalRegex.Match(current);
            if (!match.Success)
            {
                break;
            }

            var stripped = current[..match.Index].Trim();
            if (stripped.Length == 0)
            {
                break;
            }

            current = stripped;
        }

        return current;
    }

    private static string[] SplitArtists(string normalized) =>
        normalized.Split(ArtistSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static bool IsUnknownArtist(string artist) =>
        UnknownArtistPlaceholders.Contains(artist.Trim());

    private static string StripAudioExtensionIfKnown(string text)
    {
        var ext = Path.GetExtension(text);
        if (!string.IsNullOrEmpty(ext) && AudioFileExtensions.Contains(ext))
        {
            var stem = text[..^ext.Length].Trim();
            if (stem.Length > 0)
            {
                return stem;
            }
        }

        return text;
    }

    private static string ExtractFileName(string pathOrUrl)
    {
        var normalized = pathOrUrl.Replace('/', '\\');
        var slashIndex = normalized.LastIndexOf('\\');
        return slashIndex >= 0 && slashIndex < normalized.Length - 1
            ? normalized[(slashIndex + 1)..]
            : normalized;
    }

    private static bool? TryReadPortableMode(string globalCfgPath)
    {
        if (!File.Exists(globalCfgPath))
        {
            return null;
        }

        try
        {
            var inConfigSection = false;
            using var stream = new FileStream(globalCfgPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } rawLine)
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line[0] is ';' or '#')
                {
                    continue;
                }

                if (line[0] == '[' && line[^1] == ']')
                {
                    inConfigSection = string.Equals(line[1..^1].Trim(), "config", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inConfigSection)
                {
                    continue;
                }

                var eqIndex = line.IndexOf('=');
                if (eqIndex <= 0)
                {
                    continue;
                }

                var key = line[..eqIndex].Trim();
                if (!string.Equals(key, "portable_mode", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = line[(eqIndex + 1)..].Trim();
                if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1")
                {
                    return true;
                }

                if (value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "0")
                {
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore unreadable global_cfg.ini and fall back to presence detection.
        }

        return null;
    }

    private static bool HasMusicPlayer2Data(string directory) =>
        Directory.Exists(Path.Combine(directory, "playlist")) ||
        File.Exists(Path.Combine(directory, "config.ini"));

    private static bool IsUnderTempDirectory(string directory)
    {
        try
        {
            var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var target = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return target.Equals(tempRoot, StringComparison.OrdinalIgnoreCase) ||
                   target.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Never block the player's save. A sharing violation is not proof of an empty library.
    internal static async Task<string[]> ReadPlaylistLinesAsync(string playlistPath, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var lines = new List<string>();
                using var stream = new FileStream(playlistPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                while (reader.ReadLine() is { } line)
                {
                    token.ThrowIfCancellationRequested();
                    var trimmed = line.Trim();
                    if (trimmed.Length > 0)
                        lines.Add(trimmed);
                }
                return lines.ToArray();
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return [];
            }
            catch (IOException) when (attempt < 3)
            {
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }
    }

    private static string BuildTrackCacheKey(string title, string artist) =>
        $"{NormalizeText(title)}\u001f{NormalizeText(artist)}";

    private static void RememberTrackEntry(string title, string artist, string entryLine)
    {
        var key = BuildTrackCacheKey(title, artist);
        var trimmedEntry = entryLine.Trim();
        if (key.Length <= 1 || trimmedEntry.Length == 0)
        {
            return;
        }

        lock (KnownCacheGate)
        {
            if (!KnownTrackEntries.ContainsKey(key))
            {
                while (KnownTrackEntries.Count >= MaxKnownTrackCacheEntries && KnownTrackOrder.TryDequeue(out var oldest))
                {
                    KnownTrackEntries.Remove(oldest);
                }

                KnownTrackOrder.Enqueue(key);
            }

            KnownTrackEntries[key] = trimmedEntry;
        }
    }

    private static string? TryGetRememberedTrackEntry(string title, string artist)
    {
        var key = BuildTrackCacheKey(title, artist);
        lock (KnownCacheGate)
        {
            return KnownTrackEntries.TryGetValue(key, out var entry) ? entry : null;
        }
    }

    internal static void ClearKnownTrackCache()
    {
        lock (KnownCacheGate)
        {
            KnownTrackEntries.Clear();
            KnownTrackOrder.Clear();
        }
    }

    internal static void TrimKnownTrackCache(int maxEntries)
    {
        lock (KnownCacheGate)
        {
            if (maxEntries <= 0)
            {
                KnownTrackEntries.Clear();
                KnownTrackOrder.Clear();
                return;
            }

            while (KnownTrackEntries.Count > maxEntries && KnownTrackOrder.TryDequeue(out var oldest))
            {
                KnownTrackEntries.Remove(oldest);
            }
        }
    }

    private static bool TryInspectMusicPlayer2Process(int pid, out string? executableDirectory)
    {
        executableDirectory = null;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited || !string.Equals(process.ProcessName, ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            executableDirectory = TryGetProcessDirectory(process);
            return !string.IsNullOrWhiteSpace(executableDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? TryGetProcessDirectory(Process process)
    {
        try
        {
            var filePath = PlayerWindowAccess.Executable(process.Id);
            return string.IsNullOrWhiteSpace(filePath) ? null : Path.GetDirectoryName(filePath);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static MusicPlayer2WindowHandle CreateWindowHandle(nint hwnd, int pid, string? exeDir) =>
        new(
            Window: hwnd,
            ProcessId: pid,
            ExecutableDirectory: exeDir,
            Caption: ReadWindowText(hwnd),
            IsVisible: NativeMethods.IsWindowVisible(hwnd),
            IsMinimized: NativeMethods.IsIconic(hwnd));

    private static bool OwnsWindow(nint hwnd, int expectedPid) =>
        hwnd != IntPtr.Zero &&
        expectedPid > 0 &&
        NativeMethods.GetWindowThreadProcessId(hwnd, out int pid) != 0 &&
        pid == expectedPid;

    private static string ReadWindowText(nint hwnd)
    {
        var buffer = new StringBuilder(512);
        return GetWindowTextW(hwnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : string.Empty;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint hWnd);
}
