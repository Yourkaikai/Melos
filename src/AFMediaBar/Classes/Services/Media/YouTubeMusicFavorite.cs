using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal sealed record YouTubeMusicPage(int Window, AutomationElement Document, AutomationElement Bar,
    MediaSnapshot Track, string[] Artists, string VideoId, AutomationElement? Play, AutomationElement? Previous, AutomationElement? Next);

/// <summary>Reads the official website's accessible player bar, scoped to the browser playing the song.</summary>
internal sealed class YouTubeMusicFavorite(YouTubeMusicPage? selectedPage)
{
    private AutomationElement? _document = selectedPage?.Document;
    private string _videoId = selectedPage?.VideoId ?? "";
    internal const string WebSource = "YouTubeMusic.Web:";
    internal static readonly string[] WebBrowsers = ["chrome", "msedge", "brave", "vivaldi", "opera", "ego"];
    private static readonly PropertyCondition Documents = Type(ControlType.Document);
    private static readonly TreeWalker Raw = TreeWalker.RawViewWalker;

    internal static bool Supports(MediaSnapshot track) => IsYouTubeMusicSource(track.SourceId);

    internal static bool IsYouTubeMusicSource(string? sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.YouTubeMusicIdFragments);

    internal static string[] BrowserProcesses(string source)
    {
        if (source.StartsWith(WebSource, StringComparison.Ordinal))
        {
            var browser = source[WebSource.Length..];
            return WebBrowsers.Contains(browser) ? [browser] : [];
        }
        if (IsYouTubeMusicSource(source))
        {
            if (source.Contains("Chrome", StringComparison.OrdinalIgnoreCase)) return ["chrome"];
            if (source.Contains("Edge", StringComparison.OrdinalIgnoreCase)) return ["msedge"];
            return ["chrome", "msedge", "YouTube Music", "pear-desktop", "ytmdesktop"];
        }
        return MediaSourceKindPolicy.GetBrowserFamily(source) switch
        {
            "chrome" => ["chrome"], "msedge" or "microsoftedge" => ["msedge"],
            "brave" => ["brave"], "vivaldi" => ["vivaldi"], "opera" => ["opera"], _ => []
        };
    }

    internal async Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token)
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
            var parent = Raw.GetParent(button);
            if (parent is null || !button.Current.IsEnabled) continue;
            // Unlike the adjacent thumbs-down control, this group owns the thumbs-up button.
            if (!parent.Current.ClassName.Split(' ').Contains("ytLikeButtonViewModelHost") &&
                parent.Current.AutomationId != "like-button" && button.Current.AutomationId != "like-button") continue;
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

            // 先用零成本 Win32 GetWindowText 过滤窗口标题，避免对无关浏览器标签页或 Electron 应用（如 IDE/聊天软件）膨胀整棵跨进程 UIA 树。
            // Pre-filter top-level Chromium window titles via Win32 GetWindowText before inflating cross-process UIA Descendants trees.
            captionBuffer.Clear();
            int captionLength = GetWindowTextW(cursor, captionBuffer, captionBuffer.Capacity);
            if (captionLength <= 0)
                continue;

            var caption = captionBuffer.ToString();
            if (!IsCandidateBrowserCaption(caption, expected))
                continue;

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
                    var page = ReadPage(doc, WebSource + process, hwnd);
                    if (page is null || (expected is not null && !Matches(page, expected))) continue;
                    matches.Add(page);
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException)
            {
                // Browser tab or window closed during UIA inspection.
            }
        }
        if (matches.Count == 1) return matches[0];
        if (expected is not null) return null;
        var playing = matches.Where(p => p.Track.IsPlaying).Take(2).ToArray();
        return playing.Length == 1 ? playing[0] : null;
    }

    internal static bool IsCandidateBrowserCaption(string? caption, MediaSnapshot? expected)
    {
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

    internal static bool MatchesTrack(MediaSnapshot actual, string[] artists, MediaSnapshot expected)
    {
        if (!actual.Title.Equals(expected.Title.Trim(), StringComparison.OrdinalIgnoreCase) ||
            (actual.Duration > 0 && expected.Duration > 0 && Math.Abs(actual.Duration - expected.Duration) > 2)) return false;
        var artist = expected.Artist.Trim();
        if (actual.Artist.Equals(artist, StringComparison.OrdinalIgnoreCase)) return true;
        if (artists.Length < 2) return false;
        // The page exposes individual artist links. Its Chinese SMTC metadata joins the same links with “和”.
        var prefix = artists[..^1];
        return artist.Equals(string.Join("、", prefix) + "和" + artists[^1], StringComparison.OrdinalIgnoreCase) ||
               artist.Equals(string.Join(", ", prefix) + " & " + artists[^1], StringComparison.OrdinalIgnoreCase);
    }

    internal static YouTubeMusicPage? ReadPage(AutomationElement document, string sourceId, int window)
    {
        var url = document.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.Host != "music.youtube.com") return null;

        var info = document.FindFirst(TreeScope.Descendants, new OrCondition(
            new PropertyCondition(AutomationElement.ClassNameProperty, "ytmusicTrackInfoHost ytMusicMiniPlayerTrackInfo"),
            new AndCondition(Type(ControlType.Group), Named("Now playing"))));
        if (info is null) return null;
        var title = info.FindFirst(TreeScope.Descendants, Type(ControlType.Text))?.Current.Name.Trim();
        var artists = info.FindAll(TreeScope.Descendants, new OrCondition(Type(ControlType.Hyperlink), Type(ControlType.Button)))
            .Cast<AutomationElement>().Select(e => e.Current.Name.Trim()).Where(s => s.Length > 0).ToArray();
        var artist = string.Join(", ", artists);
        if (string.IsNullOrWhiteSpace(title) || artist.Length == 0) return null;

        for (var bar = Raw.GetParent(info); bar is not null && !Automation.Compare(bar, document); bar = Raw.GetParent(bar))
        {
            var classes = bar.Current.ClassName.Split(' ');
            if (!classes.Contains("ytMusicMiniPlayerHost") && !classes.Contains("ytmusic-player-bar")) continue;
            var controls = bar.FindFirst(TreeScope.Descendants, Named("PLAYBACK_CONTROLS"));
            if (controls is null) return null;
            AutomationElement? play = null, previous = null, next = null;
            bool playing = false;
            foreach (AutomationElement button in controls.FindAll(TreeScope.Descendants, Type(ControlType.Button)))
            {
                switch (button.Current.Name)
                {
                    case "暂停": case "暫停": case "Pause": play = button; playing = true; break;
                    case "播放": case "Play": play = button; break;
                    case "下一个": case "下一個": case "下一首": case "Next": next = button; break;
                    case "上一个": case "上一個": case "上一首": case "Previous": previous = button; break;
                }
            }
            double pos = 0, duration = 0;
            var slider = bar.FindFirst(TreeScope.Descendants, Type(ControlType.Slider));
            if (slider?.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range) == true)
            {
                var current = ((RangeValuePattern)range).Current;
                pos = current.Value; duration = current.Maximum;
            }
            var track = MediaSnapshot.Disconnected with
            {
                SourceId = sourceId, SourceName = "YouTube Music", Title = title, Artist = artist,
                IsConnected = true, IsPlaying = playing, CanPlayPause = play?.Current.IsEnabled == true,
                CanSkipNext = next?.Current.IsEnabled == true, CanSkipPrevious = previous?.Current.IsEnabled == true,
                Position = pos, Duration = duration, TimelineUpdatedAt = DateTimeOffset.UtcNow
            };
            string videoId = uri.AbsolutePath == "/watch"
                ? System.Web.HttpUtility.ParseQueryString(uri.Query)["v"] ?? "" : "";
            return new(window, document, bar, track, artists, videoId, play, previous, next);
        }
        return null;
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
