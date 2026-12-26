using Accessibility;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal static partial class KugouClientControls
{
    internal sealed record Track(string Title, string Artist, bool Playing, bool Previous, bool Next);

    internal static bool TryReadCaptionTrack(string caption, out string title, out string artist)
    {
        title = artist = string.Empty;
        if (!TryExtractDirectCaptionBody(caption, out var body) &&
            !TryExtractRotatedCaptionBody(caption, out body)) return false;
        if (body is "桌面歌词" or "酷狗音乐" or "酷狗概念版" or "消息中心" or "播放列表" ||
            MarqueeSuffixRegex.IsMatch(body)) return false;

        // The desktop player scrolls "Artist - Title - 酷狗音乐 ". Hyphens inside
        // an artist or title are not field separators.
        var separator = CaptionSeparatorRegex.Match(body);
        if (separator.Success)
        {
            artist = body[..separator.Index].Trim();
            title = body[(separator.Index + separator.Length)..].Trim();
        }
        else title = body;
        return title.Length > 0;
    }

    // For native title-only metadata, read a clock without making this window a control target.
    private static KugouClientState? ReadCaptionLyricsClock(MediaSnapshot track, bool uniqueNativeSession,
        CancellationToken token)
    {
        if (!CanRecoverCaptionArtist(track, uniqueNativeSession)) return null;
        var (window, pid) = FindWindow(null, requireSingle: true);
        if (window == 0) return null;
        var acquired = new List<IAccessible>();
        try
        {
            var first = CaptionArtist(track.Title, ReadCaption(window));
            if (first is null || OpenAccessibility(window, acquired) is not { } root ||
                FindFooter(root, FooterSearchDepth, token, acquired) is not { } footer ||
                !TryReadUniqueClock(footer, token, acquired, out var position, out var duration) ||
                !BackgroundPlayerWindow.Owns(window, pid)) return null;
            return ConfirmCaptionClock(track, first, ReadCaption(window), position, duration, DateTimeOffset.UtcNow);
        }
        catch (Exception error) when (IsAccessibilityFailure(error)) { return null; }
        finally { ReleaseAll(acquired); }
    }

    // The native session can fill an empty artist field with the client name.
    // Only the exact brand is a placeholder. A performer may use it as a prefix.
    internal static bool IsMissingLyricsArtist(string? artist) =>
        artist?.Trim() is null or "" or "酷狗音乐" or "酷狗概念版";

    internal static bool CanRecoverCaptionArtist(MediaSnapshot track, bool uniqueNativeSession) =>
        uniqueNativeSession && track.KugouSession is not null && !track.IsPlaybackChanging &&
        IsMissingLyricsArtist(track.Artist) && IsPlayable(track);

    private static string? CaptionArtist(string title, string caption)
    {
        if (!TryReadCaptionTrack(caption, out var displayed, out var artist) ||
            IsMissingLyricsArtist(artist) || artist.Contains('…') || artist.Contains("...", StringComparison.Ordinal) ||
            displayed.Contains('…') || displayed.Contains("...", StringComparison.Ordinal)) return null;
        // The normal title matcher also accepts e.g. Studio vs Live. That is too weak here.
        return NormalizeTrackText(displayed) == NormalizeTrackText(title) ? artist : null;
    }

    internal static KugouClientState? ConfirmCaptionClock(MediaSnapshot track, string firstArtist, string caption,
        double position, double duration, DateTimeOffset now)
    {
        if (firstArtist != CaptionArtist(track.Title, caption) ||
            !double.IsFinite(duration) || duration <= 0 || !double.IsFinite(position) || position < 0 || position > duration ||
            track.Duration > 0 && Math.Abs(track.Duration - duration) >= 1.5) return null;

        // A title update can precede Windows' new timeline. Reject the old clock while the two disagree.
        if (track.Position > 0)
        {
            var elapsed = track.IsPlaying && track.TimelineUpdatedAt != default
                ? Math.Max(0, (now - track.TimelineUpdatedAt).TotalSeconds) : 0;
            var predicted = track.Position + elapsed * track.PlaybackRate;
            if (Math.Abs(position - predicted) > 2) return null;
        }
        return new KugouClientState(position, duration, now, MediaRepeatMode.Unavailable,
            CaptionLyricsArtist: firstArtist);
    }

    internal static async Task<(Track? Track, bool Busy)> DiscoverAsync(CancellationToken token)
    {
        if (!Access.Wait(0, token)) return (null, true);
        try
        {
            return (await Task.Run(() => InspectTransport(null, null, token, null), token).ConfigureAwait(false), false);
        }
        finally { Access.Release(); }
    }

    internal static async Task<bool> InvokeAsync(MediaTransportCommand command, MediaSnapshot expected,
        Func<bool> current, CancellationToken token)
    {
        if (!await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false)) return false;
        try
        {
            return await Task.Run(() => current() && InspectTransport(expected, command, token, current) is not null,
                token).ConfigureAwait(false);
        }
        finally { Access.Release(); }
    }

    // KuGou 20 hides the track label in the expanded lyrics view. The window caption
    // is still checked before and after the footer scan, including on transport requests.
    internal static bool IsDetailFooter(string artist, bool expanded, string? clock, bool ambiguous) =>
        expanded && !ambiguous && !string.IsNullOrWhiteSpace(artist) && clock is not null &&
        TryReadClock(clock, out _, out var duration) && duration > 0;

    private static Track? InspectTransport(MediaSnapshot? expected, MediaTransportCommand? command,
        CancellationToken token, Func<bool>? current)
    {
        var (window, pid) = FindWindow(expected);
        if (window == 0 || !TryReadCaptionTrack(ReadCaption(window), out var title, out var artist)) return null;
        var acquired = new List<IAccessible>();
        try
        {
            if (OpenAccessibility(window, acquired) is not { } root ||
                FindFooter(root, FooterSearchDepth, token, acquired) is not { } footer) return null;

            IAccessible? toggle = null, previous = null, next = null;
            bool playing = false, matched = false, expanded = false, ambiguous = false;
            string? clock = null;
            foreach (var node in Descendants(footer, 4, MaxFooterScanNodes, token, acquired, visibleOnly: true))
            {
                var role = Role(node);
                if (role is not (LinkRole or TextRole or ButtonRole)) continue;
                var label = Name(node);
                if (role is LinkRole or TextRole)
                {
                    if (string.IsNullOrWhiteSpace(label)) continue;
                    if (role == TextRole && TryReadClock(label, out _, out _))
                    {
                        ambiguous |= clock is not null && clock != label;
                        clock = label;
                    }
                    else if (!matched)
                    {
                        matched = MatchesBody(label, title, artist) || TitlesMatchLoosely(label, title);
                        ambiguous |= !matched;
                    }
                }
                else if ((State(node) & 1) == 0)
                {
                    switch (label)
                    {
                        case "收起歌曲详情页": expanded = true; break;
                        case "上一首": previous = node; break;
                        case "下一首": next = node; break;
                        case "播放" or "暂停": toggle = node; playing = label == "暂停"; break;
                    }
                }
                if (matched && toggle is not null && next is not null && previous is not null) break;
            }

            matched |= IsDetailFooter(artist, expanded, clock, ambiguous);
            if (!matched || toggle is null || !BackgroundPlayerWindow.Owns(window, pid) ||
                !MatchesCaption(ReadCaption(window), title, artist)) return null;
            var track = new Track(title, artist, playing, previous is not null, next is not null);
            if (command is null) return track;

            token.ThrowIfCancellationRequested();
            if (expected?.Title != title || expected.Artist != artist || !IsWindowEnabled(window) ||
                current?.Invoke() != true) return null;
            if (command == MediaTransportCommand.Play && playing ||
                command == MediaTransportCommand.Pause && !playing) return track;
            var button = command switch
            {
                MediaTransportCommand.Play or MediaTransportCommand.Pause or MediaTransportCommand.TogglePlayPause => toggle,
                MediaTransportCommand.Previous => previous,
                MediaTransportCommand.Next => next,
                _ => null
            };
            if (button is null) return null;
            button.accDoDefaultAction(0);
            return track;
        }
        catch (Exception e) when (IsAccessibilityFailure(e)) { return null; }
        finally { ReleaseAll(acquired); }
    }
}
