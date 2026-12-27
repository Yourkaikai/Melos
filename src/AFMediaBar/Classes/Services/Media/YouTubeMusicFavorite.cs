using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 浏览器 SMTC 只读采样：供已核验的 YouTube Music 网页来源核对封面缩略图与曲末停滞状态。
/// Read-only browser SMTC sample used by verified YouTube Music web playback to verify artwork thumbnails and detect track-end stalls.
/// </summary>
internal sealed record BrowserSmtcSnapshot(
    string SourceId,
    string Title,
    string Artist,
    string Album,
    bool IsPlaying,
    double Position,
    double Duration,
    DateTimeOffset TimelineUpdatedAt,
    Windows.Storage.Streams.IRandomAccessStreamReference? Thumbnail, double PlaybackRate = 1);

internal sealed record YouTubeMusicPage(int Window, AutomationElement Document, AutomationElement Bar,
    MediaSnapshot Track, string[] Artists, string VideoId, AutomationElement? Play, AutomationElement? Previous, AutomationElement? Next, string Album = "");

internal enum YouTubeMusicControlButton
{
    None = 0,
    Pause = 1,
    Play = 2,
    Replay = 3,
    Next = 4,
    Previous = 5
}

/// <summary>Reads the official website's accessible player bar, scoped to the browser playing the song.</summary>
internal sealed class YouTubeMusicFavorite(YouTubeMusicPage? selectedPage)
{
    private AutomationElement? _document = selectedPage?.Document;
    private string _videoId = selectedPage?.VideoId ?? "";
    internal const string WebSource = "YouTubeMusic.Web:";
    internal static readonly string[] WebBrowsers = ["chrome", "msedge", "brave", "vivaldi", "opera", "ego", "egolite", "360chrome", "360chromeX"];
    private static readonly PropertyCondition Documents = Type(ControlType.Document);
    private static readonly TreeWalker Raw = TreeWalker.RawViewWalker;

    internal static bool Supports(MediaSnapshot track) => IsYouTubeMusicSource(track.SourceId);

    internal static bool IsYouTubeMusicSource(string? sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.YouTubeMusicIdFragments);

    internal static string? TryGetWebBrowserName(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || !sourceId.StartsWith(WebSource, StringComparison.Ordinal))
            return null;

        var browser = sourceId[WebSource.Length..];
        return WebBrowsers.Contains(browser, StringComparer.OrdinalIgnoreCase) ? browser : null;
    }

    internal static string[] BrowserProcesses(string source)
    {
        if (source.StartsWith(WebSource, StringComparison.Ordinal))
        {
            var browser = source[WebSource.Length..];
            if (browser == "ego") return ["ego", "egolite"];
            if (browser == "360chrome") return ["360chrome", "360chromeX"];
            return WebBrowsers.Contains(browser, StringComparer.OrdinalIgnoreCase) ? [browser] : [];
        }
        if (IsYouTubeMusicSource(source))
        {
            if (source.StartsWith("ego.", StringComparison.OrdinalIgnoreCase)) return ["ego", "egolite"];
            if (source.StartsWith("360chrome.", StringComparison.OrdinalIgnoreCase)) return ["360chrome", "360chromeX"];
            foreach (var host in WebBrowsers)
                if (source.StartsWith(host + ".", StringComparison.OrdinalIgnoreCase)) return [host];
            if (source.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return ["chrome"];
            if (source.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return ["msedge"];
            return ["chrome", "msedge", "YouTube Music", "pear-desktop", "ytmdesktop"];
        }
        return MediaSourceKindPolicy.GetBrowserFamily(source) switch
        {
            "chrome" => ["chrome"], "msedge" or "microsoftedge" => ["msedge"],
            "brave" => ["brave"], "vivaldi" => ["vivaldi"], "opera" => ["opera"], "ego" => ["ego", "egolite"],
            "360chrome" => ["360chrome", "360chromeX"], _ => []
        };
    }

    internal static bool IsValidYouTubeVideoId(string? videoId)
    {
        if (string.IsNullOrEmpty(videoId) || videoId.Length != 11)
            return false;

        foreach (var ch in videoId)
        {
            if (!((ch >= 'A' && ch <= 'Z') ||
                  (ch >= 'a' && ch <= 'z') ||
                  (ch >= '0' && ch <= '9') ||
                  ch is '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    internal static string? TryBuildYouTubeThumbnailUrl(string? videoId) =>
        IsValidYouTubeVideoId(videoId) ? $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg" : null;

    internal static YouTubeMusicControlButton ClassifyControlButton(string? name, string? id = null, string? classes = null)
    {
        if (id == "next-button" || HasClassTokens(classes, "next-button")) return YouTubeMusicControlButton.Next;
        if (id == "previous-button" || HasClassTokens(classes, "previous-button")) return YouTubeMusicControlButton.Previous;
        if (id == "play-pause-button" || HasClassTokens(classes, "play-pause-button"))
        {
            if (HasClassTokens(classes, "playing")) return YouTubeMusicControlButton.Pause;
            if (HasClassTokens(classes, "paused")) return YouTubeMusicControlButton.Play;
        }
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return YouTubeMusicControlButton.None;

        return trimmed switch
        {
            "暂停" or "暫停" or "Pause" or "暂停播放" or "暫停播放" or "Pause song" or "Pause video" or "一時停止" or "일시중지" or "Pausar" or "Пауза" or "Mettre en pause" => YouTubeMusicControlButton.Pause,
            "播放" or "Play" or "播放歌曲" or "Play song" or "Play video" or "再生" or "재생" or "Reproducir" or "Wiedergabe" or "Abspielen" or "Lire" or "Воспроизвести" => YouTubeMusicControlButton.Play,
            "重播" or "重新播放" or "Replay" => YouTubeMusicControlButton.Replay,
            "下一个" or "下一個" or "下一首" or "下一首歌曲" or "下一首曲目" or "Next" or "Next song" or "Next track" => YouTubeMusicControlButton.Next,
            "上一个" or "上一個" or "上一首" or "上一首歌曲" or "上一首曲目" or "Previous" or "Previous song" or "Previous track" => YouTubeMusicControlButton.Previous,
            _ => YouTubeMusicControlButton.None
        };
    }

    internal static bool IsLikeButtonHost(string? parentClassName, string? parentAutomationId, string? buttonAutomationId)
    {
        if (string.Equals(parentAutomationId, "like-button", StringComparison.Ordinal) ||
            string.Equals(buttonAutomationId, "like-button", StringComparison.Ordinal) ||
            string.Equals(parentAutomationId, "button-shape-like", StringComparison.Ordinal) ||
            string.Equals(buttonAutomationId, "button-shape-like", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(parentClassName))
            return false;

        var tokens = parentClassName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Contains("ytLikeButtonViewModelHost", StringComparer.Ordinal) ||
               (tokens.Contains("like", StringComparer.Ordinal) &&
                parentClassName.Contains("ytmusic-like-button-renderer", StringComparison.Ordinal));
    }

    internal static bool IsDislikeButtonHost(string? className, string? automationId) =>
        string.Equals(automationId, "button-shape-dislike", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(automationId, "dislike-button", StringComparison.OrdinalIgnoreCase) ||
        (!string.IsNullOrWhiteSpace(className) &&
         className.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("dislike", StringComparer.OrdinalIgnoreCase));

    internal static bool IsPlaybackControlsContainer(string? name, string? automationId, string? className) =>
        string.Equals(name, "PLAYBACK_CONTROLS", StringComparison.Ordinal) ||
        string.Equals(automationId, "left-controls", StringComparison.Ordinal) ||
        HasClassTokens(className, "left-controls-buttons", "ytmusic-player-bar") ||
        HasClassTokens(className, "left-controls", "ytmusic-player-bar");

    internal static bool IsPlayerBarHostCandidate(string? className, bool isToolBar, bool isPolymerAnchor)
    {
        var tokens = string.IsNullOrWhiteSpace(className)
            ? []
            : className.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (!isPolymerAnchor)
            return tokens.Contains("ytMusicMiniPlayerHost", StringComparer.Ordinal);

        // Polymer internal children inside <ytmusic-player-bar> carry "style-scope ytmusic-player-bar"
        // (e.g. content-info-wrapper, middle-controls). Skip them so we walk up to the outer player bar host.
        if (tokens.Contains("style-scope", StringComparer.Ordinal) &&
            tokens.Contains("ytmusic-player-bar", StringComparer.Ordinal))
        {
            return false;
        }

        return isToolBar ||
               tokens.Contains("ytMusicMiniPlayerHost", StringComparer.Ordinal) ||
               tokens.Contains("ytmusic-player-bar", StringComparer.Ordinal) ||
               tokens.Contains("ytmusic-app", StringComparer.Ordinal);
    }

    internal static bool IsVolumeSlider(string? automationId, string? className, string? name = null) =>
        string.Equals(automationId, "volume-slider", StringComparison.OrdinalIgnoreCase) ||
        (!string.IsNullOrWhiteSpace(className) &&
         (className.Contains("volume-slider", StringComparison.OrdinalIgnoreCase) ||
          className.Contains("volume", StringComparison.OrdinalIgnoreCase))) ||
        string.Equals(name?.Trim(), "音量", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name?.Trim(), "Volume", StringComparison.OrdinalIgnoreCase);

    internal static bool TryParsePlaybackClock(string? text, out double positionSeconds, out double durationSeconds)
    {
        positionSeconds = 0;
        durationSeconds = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var slashIndex = text.IndexOf('/');
        if (slashIndex <= 0 || slashIndex >= text.Length - 1 || text.IndexOf('/', slashIndex + 1) >= 0)
            return false;

        if (!TryParseClockComponent(text.AsSpan(0, slashIndex), out var pos) ||
            !TryParseClockComponent(text.AsSpan(slashIndex + 1), out var dur) ||
            dur <= 0)
        {
            return false;
        }

        durationSeconds = dur;
        positionSeconds = Math.Clamp(pos, 0, dur);
        return true;
    }

    private static bool TryParseClockComponent(ReadOnlySpan<char> span, out double seconds)
    {
        seconds = 0;
        span = span.Trim();
        if (span.IsEmpty)
            return false;

        var firstColon = span.IndexOf(':');
        if (firstColon <= 0 || firstColon >= span.Length - 1)
            return false;

        var rest = span[(firstColon + 1)..];
        var secondColon = rest.IndexOf(':');
        if (secondColon < 0)
        {
            if (!int.TryParse(span[..firstColon], out var mins) ||
                !int.TryParse(rest, out var secs) ||
                mins < 0 || secs < 0 || secs >= 60)
            {
                return false;
            }

            seconds = mins * 60 + secs;
            return true;
        }

        if (secondColon == 0 || secondColon >= rest.Length - 1 || rest[(secondColon + 1)..].IndexOf(':') >= 0)
            return false;

        if (!int.TryParse(span[..firstColon], out var hours) ||
            !int.TryParse(rest[..secondColon], out var minutes) ||
            !int.TryParse(rest[(secondColon + 1)..], out var secs3) ||
            hours < 0 || minutes < 0 || minutes >= 60 || secs3 < 0 || secs3 >= 60)
        {
            return false;
        }

        seconds = hours * 3600 + minutes * 60 + secs3;
        return true;
    }

    internal static (double Position, double Duration) ResolveTimelineSeconds(
        double? rangeValue,
        double? rangeMaximum,
        (double Position, double Duration)? clockText)
    {
        var hasRange = rangeMaximum is { } max && double.IsFinite(max) && max > 0 &&
                       rangeValue is { } val && double.IsFinite(val);
        var hasClock = clockText is { Duration: > 0 } ct && double.IsFinite(ct.Duration) && double.IsFinite(ct.Position);

        if (hasClock)
        {
            var clock = clockText!.Value;
            if (hasRange &&
                Math.Abs(rangeMaximum!.Value - clock.Duration) <= 2.5 &&
                Math.Abs(rangeValue!.Value - clock.Position) <= 2.5)
            {
                return (Math.Clamp(rangeValue!.Value, 0, rangeMaximum.Value), rangeMaximum.Value);
            }

            return (Math.Clamp(clock.Position, 0, clock.Duration), clock.Duration);
        }

        if (hasRange)
        {
            return (Math.Clamp(rangeValue!.Value, 0, rangeMaximum!.Value), rangeMaximum.Value);
        }

        return (0, 0);
    }

    internal static bool IsUnavailable(Exception error)
    {
        if (error is UnauthorizedAccessException)
            AppLogService.Current?.Info("YouTubeMusicWeb", "Browser denied access to its controls.");
        return error is UnauthorizedAccessException or ElementNotAvailableException or COMException or
            InvalidOperationException or ArgumentException or InvalidCastException;
    }

    internal async Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        try { return await ApplyCoreAsync(track, target, token).ConfigureAwait(false); }
        catch (Exception error) when (IsUnavailable(error)) { return null; }
    }

    private async Task<bool?> ApplyCoreAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        var bound = _document;
        var page = bound is not null ? ReadPage(bound, track.SourceId, selectedPage?.Window ?? 0) :
            !target.HasValue && !track.SourceId.StartsWith(WebSource, StringComparison.Ordinal)
                ? FindPage(BrowserProcesses(track.SourceId), track, token) : null;
        if (page is null || !Matches(page, track) || (_videoId.Length > 0 && page.VideoId.Length > 0 && _videoId != page.VideoId))
            return null;
        token.ThrowIfCancellationRequested();
        _document = page.Document;
        if (page.VideoId.Length > 0) _videoId = page.VideoId;
        var toggle = FindLike(page.Bar);
        if (toggle is null) return null;
        var before = State(toggle);
        if (target is null || before is null || before == target) return before;

        token.ThrowIfCancellationRequested();
        toggle.Toggle();
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await Task.Delay(175, token).ConfigureAwait(false);
            var current = ReadPage(page.Document, page.Track.SourceId, page.Window);
            if (current is null || !Matches(current, track) ||
                (_videoId.Length > 0 && current.VideoId.Length > 0 && _videoId != current.VideoId)) return null;
            if (FindLike(current.Bar) is { } observed && State(observed) == target) return target;
        }
        return null;
    }

    private static bool? State(TogglePattern toggle) => toggle.Current.ToggleState switch
    {
        ToggleState.On => true, ToggleState.Off => false, _ => null
    };

    private static TogglePattern? FindLike(AutomationElement bar)
    {
        var toggles = bar.FindAll(TreeScope.Descendants, new AndCondition(Type(ControlType.Button),
            new PropertyCondition(AutomationElement.IsTogglePatternAvailableProperty, true)));
        foreach (AutomationElement button in toggles)
        {
            if (!button.Current.IsEnabled) continue;
            var buttonAid = button.Current.AutomationId;
            if (IsDislikeButtonHost(button.Current.ClassName, buttonAid)) continue;

            // Walk up to 4 RawView ancestors (stopping at bar or any dislike wrapper) so intermediate Shadow/Polymer wrappers
            // between the Toggle button and button-shape-like / ytLikeButtonViewModelHost never break matching.
            var isLikeHost = false;
            var childAid = buttonAid;
            var current = Raw.GetParent(button);
            for (var depth = 0; depth < 4 && current is not null && !Automation.Compare(current, bar); depth++)
            {
                var currentClass = current.Current.ClassName;
                var currentAid = current.Current.AutomationId;
                if (IsDislikeButtonHost(currentClass, currentAid))
                {
                    isLikeHost = false;
                    break;
                }

                if (IsLikeButtonHost(currentClass, currentAid, childAid))
                {
                    isLikeHost = true;
                    break;
                }

                childAid = currentAid;
                current = Raw.GetParent(current);
            }

            if (!isLikeHost) continue;
            if (button.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle)) return (TogglePattern)toggle;
        }
        return null;
    }

    internal static YouTubeMusicPage? FindPage(string[] browsers, MediaSnapshot? expected, CancellationToken token,
        int onlyWindow = 0)
    {
        if (browsers.Length == 0) return null;
        var matches = new List<YouTubeMusicPage>();
        var captionBuffer = new StringBuilder(512);
        nint cursor = IntPtr.Zero;
        while ((cursor = NativeMethods.FindWindowEx(IntPtr.Zero, cursor, "Chrome_WidgetWin_1", null)) != IntPtr.Zero)
        {
            token.ThrowIfCancellationRequested();
            int hwnd = unchecked((int)cursor.ToInt64());
            if (onlyWindow != 0 && hwnd != onlyWindow)
                continue;
            if (!NativeMethods.IsWindowVisible(cursor))
                continue;

            // 扫描全部窗口时先用零成本 Win32 GetWindowText 过滤窗口标题，避免对无关浏览器标签页或 Electron 应用膨胀跨进程 UIA 树；
            // 已精确锁定单个已知浏览器 HWND（onlyWindow != 0）时允许直接复查文档 URL，避免曲目切歌或窗口标题本地化变化漏绑。
            // Pre-filter top-level Chromium window titles when scanning all windows; when rebinding a known single window
            // (onlyWindow != 0), inspect its Document URL directly so localized or changed track captions never block rebinding.
            if (onlyWindow == 0)
            {
                captionBuffer.Clear();
                int captionLength = GetWindowTextW(cursor, captionBuffer, captionBuffer.Capacity);
                if (captionLength <= 0)
                    continue;

                var caption = captionBuffer.ToString();
                if (!IsCandidateBrowserCaption(caption, expected, browsers is [var single] ? single : browsers.All(b => b is "ego" or "egolite") ? "ego" : null))
                    continue;
            }

            if (NativeMethods.GetWindowThreadProcessId(cursor, out var rawPid) == 0 || rawPid == 0)
                continue;

            string process;
            try
            {
                using var owner = Process.GetProcessById(unchecked((int)rawPid));
                process = owner.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                continue;
            }

            if (!browsers.Contains(process, StringComparer.OrdinalIgnoreCase))
                continue;

            try
            {
                var window = AutomationElement.FromHandle(cursor);
                foreach (AutomationElement doc in window.FindAll(TreeScope.Descendants, Documents))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var page = ReadPage(doc, WebSource + process, hwnd);
                        if (page is null || (expected is not null && !Matches(page, expected))) continue;
                        matches.Add(page);
                    }
                    catch (Exception ex) when (IsUnavailable(ex))
                    {
                        // Ignore a transient subframe/tab closing while inspecting sibling documents in the same window.
                    }
                }
            }
            catch (Exception ex) when (IsUnavailable(ex))
            {
                // Browser tab or window closed during UIA inspection.
            }
        }
        if (matches.Count == 1) return matches[0];
        if (expected is not null) return null;
        var playing = matches.Where(p => p.Track.IsPlaying).Take(2).ToArray();
        return playing.Length == 1 ? playing[0] : null;
    }

    internal static bool IsCandidateBrowserCaption(string? caption, MediaSnapshot? expected, string? onlyBrowser = null)
    {
        // Ego titles its window after the space. Only a scoped, live Ego track may bypass the caption hint.
        // The process, HTTPS document, player bar and matching track are still checked below.
        if (onlyBrowser is "ego" or "egolite" && expected is { IsPlaying: true, SourceId: "egolite" } &&
            !string.IsNullOrWhiteSpace(expected.Title) && !string.IsNullOrWhiteSpace(expected.Artist))
            return true;

        if (string.IsNullOrWhiteSpace(caption))
            return false;

        if (caption.Contains("YouTube Music", StringComparison.OrdinalIgnoreCase))
            return true;

        var expectedTitle = expected?.Title?.Trim();
        return !string.IsNullOrEmpty(expectedTitle) &&
               caption.Contains(expectedTitle, StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hWnd, StringBuilder lpString, int nMaxCount);

    private static bool Matches(YouTubeMusicPage page, MediaSnapshot expected) =>
        MatchesTrack(page.Track, page.Artists, expected);

    internal static bool MatchesSmtcTrack(YouTubeMusicPage page, BrowserSmtcSnapshot smtc) =>
        !string.IsNullOrWhiteSpace(smtc.Title) &&
        MatchesTrack(
            page.Track,
            page.Artists,
            MediaSnapshot.Disconnected with
            {
                Title = smtc.Title,
                Artist = smtc.Artist,
                Duration = smtc.Duration
            });

    internal static bool MatchesTrack(MediaSnapshot actual, string[] artists, MediaSnapshot expected)
    {
        if (!actual.Title.Equals(expected.Title.Trim(), StringComparison.OrdinalIgnoreCase) ||
            (actual.Duration > 0 && expected.Duration > 0 && Math.Abs(actual.Duration - expected.Duration) > 2.5)) return false;
        var artist = StripTopicSuffix(expected.Artist.Trim());
        var actualArtist = StripTopicSuffix(actual.Artist.Trim());
        if (actualArtist.Equals(artist, StringComparison.OrdinalIgnoreCase)) return true;
        if (artists.Length < 2) return false;
        // The page exposes individual artist links. Its Chinese SMTC metadata joins the same links with “和”.
        var prefix = artists[..^1];
        if (new[] { ", ", "、", " 및 ", " et ", " y ", " und ", " と ", " и " }.Any(joiner =>
            artist.Equals(string.Join(", ", prefix) + joiner + artists[^1], StringComparison.OrdinalIgnoreCase))) return true;
        return artist.Equals(string.Join("、", prefix) + "和" + artists[^1], StringComparison.OrdinalIgnoreCase) ||
               artist.Equals(string.Join(", ", prefix) + " & " + artists[^1], StringComparison.OrdinalIgnoreCase);
    }

    private static string StripTopicSuffix(string artist)
    {
        int start = artist.LastIndexOf(" - ", StringComparison.Ordinal);
        if (start < 0) return artist;
        var label = artist[(start + 3)..];
        return label.Equals("Topic", StringComparison.OrdinalIgnoreCase) || label is "主题" or "主題" or "トピック" or "주제"
            ? artist[..start].TrimEnd() : artist;
    }

    internal static YouTubeMusicPage? ReadPage(AutomationElement document, string sourceId, int window)
    {
        var url = document.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.Host != "music.youtube.com") return null;

        // Locate either the experimental mini-player track info or the standard desktop Polymer ytmusic-player-bar title.
        var anchor = document.FindFirst(TreeScope.Descendants, new OrCondition(
            new PropertyCondition(AutomationElement.ClassNameProperty, "ytmusicTrackInfoHost ytMusicMiniPlayerTrackInfo"),
            new AndCondition(Type(ControlType.Group), Named("Now playing")),
            new PropertyCondition(AutomationElement.ClassNameProperty, "title style-scope ytmusic-player-bar")));

        AutomationElement? bar = null;
        AutomationElement? controls = null;
        bool isPolymerBar = false;
        if (anchor is not null)
        {
            var anchorClass = anchor.Current.ClassName ?? string.Empty;
            isPolymerBar = anchorClass.Contains("ytmusic-player-bar", StringComparison.Ordinal);
            (bar, controls) = FindPlayerBarAndControls(anchor, document, isPolymerBar);
        }

        // Fallback for Polymer class variations: inspect ToolBar elements for the one hosting left-controls.
        if (bar is null)
        {
            foreach (AutomationElement toolbar in document.FindAll(TreeScope.Descendants, Type(ControlType.ToolBar)))
            {
                if (FindPlaybackControls(toolbar) is { } toolbarControls)
                {
                    bar = toolbar;
                    controls = toolbarControls;
                    isPolymerBar = true;
                    break;
                }
            }
        }

        if (bar is null || controls is null) return null;

        string? title;
        string[] artists;
        string album;
        if (isPolymerBar)
        {
            var titleElement = anchor is not null && (anchor.Current.ClassName ?? string.Empty).Contains("ytmusic-player-bar", StringComparison.Ordinal)
                ? anchor
                : FindPolymerTitleElement(bar);
            title = titleElement?.Current.Name?.Trim();
            if (string.IsNullOrEmpty(title) && titleElement is not null)
                title = titleElement.FindFirst(TreeScope.Descendants, Type(ControlType.Text))?.Current.Name?.Trim();

            var byline = FindPolymerBylineElement(bar);
            if (byline is null) return null;

            var elements = ReadBylineElements(byline, fallbackContainerName: true);
            (artists, album) = ParseByline(elements, allowPlainTextArtist: true);
        }
        else
        {
            if (anchor is null) return null;
            title = anchor.FindFirst(TreeScope.Descendants, Type(ControlType.Text))?.Current.Name?.Trim();
            var byline = anchor.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "ytmusicTrackInfoBylineItem"));
            var elements = ReadBylineElements(byline ?? anchor, fallbackContainerName: byline is not null);
            (artists, album) = ParseByline(elements, allowPlainTextArtist: byline is not null);
        }

        var artist = string.Join(", ", artists);
        if (string.IsNullOrWhiteSpace(title) || artist.Length == 0) return null;

        AutomationElement? play = null, previous = null, next = null;
        bool playing = false;
        foreach (AutomationElement button in controls.FindAll(TreeScope.Descendants, Type(ControlType.Button)))
        {
            switch (ClassifyControlButton(button.Current.Name, button.Current.AutomationId, button.Current.ClassName))
            {
                case YouTubeMusicControlButton.Pause: play = button; playing = true; break;
                case YouTubeMusicControlButton.Play:
                case YouTubeMusicControlButton.Replay: play = button; playing = false; break;
                case YouTubeMusicControlButton.Next: next = button; break;
                case YouTubeMusicControlButton.Previous: previous = button; break;
            }
        }

        var (pos, duration) = ReadPlaybackTimeline(bar, controls);
        var track = MediaSnapshot.Disconnected with
        {
            SourceId = sourceId, SourceName = "YouTube Music", Title = title, Artist = artist,
            IsConnected = true, IsPlaying = playing, CanPlayPause = play?.Current.IsEnabled == true,
            CanSkipNext = next?.Current.IsEnabled == true, CanSkipPrevious = previous?.Current.IsEnabled == true,
            Position = pos, Duration = duration, TimelineUpdatedAt = DateTimeOffset.UtcNow
        };
        string videoId = uri.AbsolutePath == "/watch"
            ? System.Web.HttpUtility.ParseQueryString(uri.Query)["v"] ?? "" : "";
        return new(window, document, bar, track, artists, videoId, play, previous, next, album);
    }

    private static (AutomationElement? Bar, AutomationElement? Controls) FindPlayerBarAndControls(
        AutomationElement start,
        AutomationElement document,
        bool isPolymerAnchor)
    {
        for (var node = Raw.GetParent(start); node is not null && !Automation.Compare(node, document); node = Raw.GetParent(node))
        {
            var isToolBar = node.Current.ControlType == ControlType.ToolBar;
            if (!IsPlayerBarHostCandidate(node.Current.ClassName, isToolBar, isPolymerAnchor))
                continue;

            var controls = FindPlaybackControls(node);
            if (controls is not null)
                return (node, controls);
        }

        return (null, null);
    }

    private static AutomationElement? FindPolymerTitleElement(AutomationElement bar)
    {
        var exact = bar.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ClassNameProperty, "title style-scope ytmusic-player-bar"));
        if (exact is not null)
            return exact;

        foreach (AutomationElement node in bar.FindAll(TreeScope.Descendants, Type(ControlType.Text)))
        {
            if (HasClassTokens(node.Current.ClassName, "title", "ytmusic-player-bar"))
                return node;
        }

        return null;
    }

    private static AutomationElement? FindPolymerBylineElement(AutomationElement bar)
    {
        var subtitle = bar.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ClassNameProperty, "subtitle style-scope ytmusic-player-bar"));
        var byline = (subtitle ?? bar).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ClassNameProperty, "byline style-scope ytmusic-player-bar complex-string"));
        if (byline is not null)
            return byline;
        if (subtitle is not null)
            return subtitle;

        AutomationElement? subtitleFallback = null;
        foreach (AutomationElement group in bar.FindAll(TreeScope.Descendants, Type(ControlType.Group)))
        {
            var cls = group.Current.ClassName;
            if (HasClassTokens(cls, "byline", "ytmusic-player-bar"))
                return group;
            if (subtitleFallback is null && HasClassTokens(cls, "subtitle", "ytmusic-player-bar"))
                subtitleFallback = group;
        }

        return subtitleFallback;
    }

    private static bool HasClassTokens(string? className, string firstToken, string? secondToken = null)
    {
        if (string.IsNullOrWhiteSpace(className))
            return false;

        var tokens = className.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Contains(firstToken, StringComparer.Ordinal) &&
               (secondToken is null || tokens.Contains(secondToken, StringComparer.Ordinal));
    }

    private static AutomationElement? FindPlaybackControls(AutomationElement bar)
    {
        // Note: In Chrome UIA2 ControlView, <div id="left-controls"> can have IsControlElement=false,
        // while its child Group "left-controls-buttons style-scope ytmusic-player-bar" is directly exposed.
        var direct = bar.FindFirst(TreeScope.Descendants, new OrCondition(
            Named("PLAYBACK_CONTROLS"),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "left-controls"),
            new PropertyCondition(AutomationElement.ClassNameProperty, "left-controls-buttons style-scope ytmusic-player-bar")));
        if (direct is not null)
            return direct;

        foreach (AutomationElement group in bar.FindAll(TreeScope.Descendants, Type(ControlType.Group)))
        {
            if (IsPlaybackControlsContainer(group.Current.Name, group.Current.AutomationId, group.Current.ClassName))
                return group;
        }

        // Last-resort fallback: if the toolbar directly hosts recognizable Play/Pause/Replay controls, treat bar itself as controls container.
        foreach (AutomationElement button in bar.FindAll(TreeScope.Descendants, Type(ControlType.Button)))
        {
            var kind = ClassifyControlButton(button.Current.Name, button.Current.AutomationId, button.Current.ClassName);
            if (kind is YouTubeMusicControlButton.Play or YouTubeMusicControlButton.Pause or YouTubeMusicControlButton.Replay)
                return bar;
        }

        return null;
    }

    private static (bool IsLink, string Text)[] ReadBylineElements(AutomationElement container, bool fallbackContainerName)
    {
        var elements = container.FindAll(TreeScope.Descendants,
            new OrCondition(Type(ControlType.Hyperlink), Type(ControlType.Button), Type(ControlType.Text)))
            .Cast<AutomationElement>()
            .Select(e => (e.Current.ControlType != ControlType.Text, e.Current.Name ?? string.Empty))
            .ToArray();

        if (elements.Length == 0 && fallbackContainerName && !string.IsNullOrWhiteSpace(container.Current.Name))
        {
            return [(false, container.Current.Name)];
        }

        return elements;
    }

    private static (double Position, double Duration) ReadPlaybackTimeline(AutomationElement bar, AutomationElement controls)
    {
        double? rangeValue = null;
        double? rangeMaximum = null;

        // 1. Prefer the explicit aid="progress-bar" element (ProgressBarControl in Polymer ytmusic-player-bar, never volume-slider).
        var progressBar = bar.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "progress-bar"));
        if (progressBar is not null)
        {
            if (progressBar.TryGetCurrentPattern(RangeValuePattern.Pattern, out var progressRange))
            {
                var current = ((RangeValuePattern)progressRange).Current;
                rangeValue = current.Value;
                rangeMaximum = current.Maximum;
            }

            if (rangeMaximum is not > 0)
            {
                foreach (AutomationElement nested in progressBar.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.IsRangeValuePatternAvailableProperty, true)))
                {
                    if (IsVolumeSlider(nested.Current.AutomationId, nested.Current.ClassName, nested.Current.Name))
                        continue;

                    if (nested.TryGetCurrentPattern(RangeValuePattern.Pattern, out var nestedRange))
                    {
                        var current = ((RangeValuePattern)nestedRange).Current;
                        if (current.Maximum > 0)
                        {
                            rangeValue = current.Value;
                            rangeMaximum = current.Maximum;
                            break;
                        }
                    }
                }
            }
        }

        // 2. Read m:ss / m:ss (or h:mm:ss / h:mm:ss) clock text.
        // In Chrome UIA2 ControlView, "0:00 / 4:33" is a sibling of left-controls-buttons directly under bar (not inside left-controls-buttons).
        (double Position, double Duration)? clockText = FindPlaybackClockText(controls);
        if (clockText is null && !Automation.Compare(controls, bar))
        {
            clockText = FindPlaybackClockText(bar);
        }

        var resolved = ResolveTimelineSeconds(rangeValue, rangeMaximum, clockText);
        if (resolved.Duration > 0)
            return resolved;

        // 3. Fallback for experimental mini-player sliders: strictly skip volume-slider (right-controls 0..100).
        foreach (AutomationElement slider in bar.FindAll(TreeScope.Descendants, Type(ControlType.Slider)))
        {
            if (IsVolumeSlider(slider.Current.AutomationId, slider.Current.ClassName, slider.Current.Name))
                continue;

            if (slider.TryGetCurrentPattern(RangeValuePattern.Pattern, out var sliderRange))
            {
                var current = ((RangeValuePattern)sliderRange).Current;
                var candidate = ResolveTimelineSeconds(current.Value, current.Maximum, null);
                if (candidate.Duration > 0)
                    return candidate;
            }
        }

        return (0, 0);
    }

    private static (double Position, double Duration)? FindPlaybackClockText(AutomationElement container)
    {
        foreach (AutomationElement textNode in container.FindAll(TreeScope.Descendants, Type(ControlType.Text)))
        {
            if (TryParsePlaybackClock(textNode.Current.Name, out var textPos, out var textDur))
                return (textPos, textDur);
        }

        return null;
    }

    // The player bar renders artists, an optional album link, and trailing metadata (release year or view/like stats).
    // Only detach an album when both delimiter and trailing release year prove that shape (supporting both merged and split text nodes).
    // When a track renders its artist as plain text (no link) inside the byline container, fall back to splitting plain text segments.
    internal static (string[] Artists, string Album) ParseByline(
        (bool IsLink, string Text)[] byline,
        bool allowPlainTextArtist = false)
    {
        var names = new List<string>();
        int lastLink = -1;
        for (var i = 0; i < byline.Length; i++)
        {
            var name = byline[i].Text?.Trim();
            if (byline[i].IsLink && !string.IsNullOrWhiteSpace(name) && !IsBylineNoiseToken(name))
            {
                names.Add(name);
                lastLink = i;
            }
        }

        if (names.Count > 1 && lastLink > 0)
        {
            var delimIndex = lastLink - 1;
            while (delimIndex >= 0 && !byline[delimIndex].IsLink && string.IsNullOrWhiteSpace(byline[delimIndex].Text))
                delimIndex--;

            if (delimIndex >= 0 &&
                !byline[delimIndex].IsLink &&
                byline[delimIndex].Text.Trim() is "•" or "·")
            {
                var tailStart = lastLink + 1;
                // Chromium UIA can emit a link's inner Text child immediately after the Hyperlink element with the same name.
                if (tailStart < byline.Length &&
                    !byline[tailStart].IsLink &&
                    string.Equals(byline[tailStart].Text?.Trim(), names[^1], StringComparison.Ordinal))
                {
                    tailStart++;
                }

                if (tailStart < byline.Length)
                {
                    var trailingOnlyText = true;
                    var tailBuilder = new StringBuilder();
                    for (var i = tailStart; i < byline.Length; i++)
                    {
                        if (byline[i].IsLink)
                        {
                            trailingOnlyText = false;
                            break;
                        }
                        tailBuilder.Append(byline[i].Text);
                    }

                    var tail = tailBuilder.ToString().Trim();
                    if (trailingOnlyText && (tail.StartsWith('•') || tail.StartsWith('·')) && IsReleaseYearToken(tail[1..]))
                    {
                        var album = names[^1];
                        names.RemoveAt(names.Count - 1);
                        return (names.ToArray(), album);
                    }
                }
            }
        }

        if (names.Count > 0 || !allowPlainTextArtist)
        {
            return (names.ToArray(), string.Empty);
        }

        var segments = new List<string>();
        foreach (var (_, rawText) in byline)
        {
            if (string.IsNullOrWhiteSpace(rawText))
                continue;

            foreach (var part in rawText.Split(['•', '·'], StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = part.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed))
                    segments.Add(trimmed);
            }
        }

        if (segments.Count == 0)
            return ([], string.Empty);

        var hasTrailingYear = segments.Count >= 2 && IsReleaseYearToken(segments[^1]);
        if (hasTrailingYear)
            segments.RemoveAt(segments.Count - 1);

        segments.RemoveAll(IsBylineNoiseToken);
        if (segments.Count == 0)
            return ([], string.Empty);

        if (hasTrailingYear && segments.Count >= 2)
        {
            var album = segments[^1];
            segments.RemoveAt(segments.Count - 1);
            return (segments.ToArray(), album);
        }

        return ([segments[0]], string.Empty);
    }

    private static bool IsReleaseYearToken(string text)
    {
        var year = text.Trim().TrimEnd('年', '년').Trim();
        return year.Length == 4 && int.TryParse(year, out var parsed) && parsed is >= 1000 and <= 2100;
    }

    internal static bool IsBylineNoiseToken(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
            return true;

        if (IsReleaseYearToken(trimmed))
            return true;

        // View/play/like counters always start with a digit (e.g. "13亿次观看", "700万 人赞", "1.2M views"),
        // avoiding false positives on real titles/albums such as "Views".
        if (!char.IsDigit(trimmed[0]))
            return false;

        return trimmed.Contains("回視聴", StringComparison.Ordinal) || trimmed.Contains("回再生", StringComparison.Ordinal) ||
               trimmed.EndsWith("조회", StringComparison.Ordinal) || trimmed.EndsWith("회", StringComparison.Ordinal) ||
               trimmed.EndsWith(" vues", StringComparison.OrdinalIgnoreCase) || trimmed.EndsWith(" Aufrufe", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(" reproducciones", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("次播放", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("次观看", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("次觀看", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("次赞", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("次讚", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("人赞", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("人讚", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("个赞", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("個讚", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("点赞", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("點讚", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("views", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("plays", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("likes", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(" view", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(" play", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(" like", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Transport(YouTubeMusicPage bound, MediaTransportCommand command)
    {
        var page = ReadPage(bound.Document, bound.Track.SourceId, bound.Window);
        if (page is null || !Matches(page, bound.Track) ||
            (bound.VideoId.Length > 0 && page.VideoId.Length > 0 && bound.VideoId != page.VideoId)) return false;
        if (command == MediaTransportCommand.Play && page.Track.IsPlaying ||
            command == MediaTransportCommand.Pause && !page.Track.IsPlaying) return true;
        var button = command switch
        {
            MediaTransportCommand.Play or MediaTransportCommand.Pause or MediaTransportCommand.TogglePlayPause => page.Play,
            MediaTransportCommand.Previous => page.Previous, MediaTransportCommand.Next => page.Next, _ => null
        };
        if (button is null || !button.Current.IsEnabled || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var action))
            return false;
        ((InvokePattern)action).Invoke();
        return true;
    }

    private static PropertyCondition Type(ControlType type) => new(AutomationElement.ControlTypeProperty, type);
    private static PropertyCondition Named(string name) => new(AutomationElement.NameProperty, name);
}
