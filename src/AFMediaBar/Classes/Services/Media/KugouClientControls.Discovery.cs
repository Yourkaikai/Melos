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

    // The full-screen player can have a clock beside transport buttons but no exposed slider.
    // Only the passive reader may use this layout. Never turn it into a seek or repeat target.
    private static bool HasTransportPair(IAccessible[] children)
    {
        bool toggle = false, transport = false;
        foreach (var child in children)
        {
            if (Role(child) != ButtonRole) continue;
            var name = Name(child);
            toggle |= name is "播放" or "暂停";
            transport |= name is "上一首" or "下一首" or "收起歌曲详情页";
            if (toggle && transport) return true;
        }
        return false;
    }

    internal static bool TryReadCaptionPanel(IAccessible root, CancellationToken token,
        ICollection<IAccessible> acquired, out double position, out double duration, out bool conflict)
    {
        double pos = 0, length = 0;
        bool ambiguous = false;
        bool Accept(IAccessible node, IAccessible[] children)
        {
            // Some layouts put the time in a child group beside the buttons.
            bool hasSlider = children.Any(IsProgressSlider);
            if (!hasSlider && !HasTransportPair(children)) return false;
            // A slider without a clock can be a sibling of the full-screen controls.
            // A conflicting clock is different: stop immediately and reject the read.
            return TryReadUniqueClock(node, token, acquired, out pos, out length, out ambiguous, maxDepth: hasSlider ? 4 : 2) || ambiguous;
        }
        var panel = FindFooterCore(root, FooterSearchDepth, true, token, acquired, Accept) ??
                    FindFooterCore(root, FooterSearchDepth, false, token, acquired, Accept);
        (position, duration, conflict) = (pos, length, ambiguous);
        return panel is not null && !conflict;
    }

    private static KugouClientState? ReadCaptionLyricsClock(MediaSnapshot track, bool uniqueNativeSession,
        CancellationToken token, KugouClientState? previous, out string miss)
    {
        // Log only the failed stage, never the caption, track, PID or window handle.
        miss = "session-not-ready";
        if (!CanReadCaptionClock(track, uniqueNativeSession)) return null;
        miss = "no-unique-window";
        var (window, pid) = FindWindow(null, requireSingle: true);
        if (window == 0) return null;
        miss = "caption-mismatch";
        var first = CaptionArtist(track, ReadCaption(window));
        if (first is null) return null;

        bool conflict = false, hasClock = false;
        double position = 0, duration = 0;
        var acquired = new List<IAccessible>();
        try
        {
            miss = "window-inaccessible";
            if (BackgroundPlayerWindow.Responsive(window, pid) && OpenAccessibility(window, acquired) is { } root)
            {
                hasClock = TryReadCaptionPanel(root, token, acquired, out position, out duration, out conflict);
                miss = conflict ? "ambiguous-clock" : hasClock ? "clock-mismatch" : "no-player-clock";
            }
        }
        catch (Exception error) when (IsAccessibilityFailure(error)) { /* Tray windows may drop MSAA. */ }
        finally { ReleaseAll(acquired); }

        token.ThrowIfCancellationRequested();
        if (conflict || !BackgroundPlayerWindow.Owns(window, pid)) return null;
        var caption = ReadCaption(window);
        var now = DateTimeOffset.UtcNow;
        if (!hasClock)
            return ConfirmHiddenClock(track, first, caption, now, previous, window, pid);
        var state = ConfirmCaptionClock(track, first, caption, position, duration, now);
        return state is null ? null : state with { ClockWindow = window, ClockProcessId = pid };
    }

    internal static KugouClientState? ConfirmHiddenClock(MediaSnapshot track, string firstArtist,
        string caption, DateTimeOffset now, KugouClientState? previous, nint window, int pid)
    {
        if (track.IsPlaybackChanging || track.KugouSession is null || !IsPlayable(track) ||
            firstArtist != CaptionArtist(track, caption) || window == 0 || pid <= 0) return null;

        // Windows can supply real elapsed time without an end time. Keep its timestamp
        // and allow lyrics to use the verified caption without inventing a track length.
        if (track.Position > 0 || !MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(track.TimelineUpdatedAt))
        {
            if (!double.IsFinite(track.Position) || track.Position < 0 ||
                !double.IsFinite(track.Duration) || track.Duration < 0 ||
                (track.Duration > 0 ? track.Position > track.Duration : track.Position == 0) ||
                track.TimelineUpdatedAt > now || !MediaPlaybackClaimPolicy.IsTimelineFresh(track.TimelineUpdatedAt, now))
                return null;
            return new KugouClientState(track.Position, track.Duration, track.TimelineUpdatedAt,
                MediaRepeatMode.Unavailable, CaptionLyricsArtist: firstArtist);
        }

        // No SMTC clock. The song-scoped cancellation token guards this sample across
        // track changes. No re-stamping: the display projects from the original anchor.
        if (previous is not { Duration: > 0, Position: >= 0, UsesPercentFallback: false } ||
            previous.ClockWindow != window || previous.ClockProcessId != pid ||
            previous.UpdatedAt == default || previous.UpdatedAt > now ||
            (track.Duration > 0 && Math.Abs(track.Duration - previous.Duration) >= 1.5) ||
            (previous.CaptionLyricsArtist ?? track.Artist) != firstArtist) return null;
        var elapsed = track.IsPlaying ? (now - previous.UpdatedAt).TotalSeconds : 0;
        var rate = track.PlaybackRate > 0 && double.IsFinite(track.PlaybackRate) ? track.PlaybackRate : 1;
        if (previous.Position + elapsed * rate >= previous.Duration) return null;
        return previous with
        {
            CaptionLyricsArtist = firstArtist, CaptionVerifiedAt = now,
            RepeatMode = MediaRepeatMode.Unavailable, CanSeek = false
        };
    }

    // The native session can fill an empty artist field with the client name.
    // Only the exact brand is a placeholder. A performer may use it as a prefix.
    internal static bool IsMissingLyricsArtist(string? artist) =>
        artist?.Trim() is null or "" or "酷狗音乐" or "酷狗概念版";

    private static bool CanReadCaptionClock(MediaSnapshot track, bool uniqueNativeSession) =>
        uniqueNativeSession && track.KugouSession is not null && !track.IsPlaybackChanging && IsPlayable(track);

    internal static bool CanRecoverCaptionArtist(MediaSnapshot track, bool uniqueNativeSession) =>
        CanReadCaptionClock(track, uniqueNativeSession) && IsMissingLyricsArtist(track.Artist);

    private static string? CaptionArtist(MediaSnapshot track, string caption)
    {
        if (!TryReadCaptionTrack(caption, out var displayed, out var artist) ||
            IsMissingLyricsArtist(artist) || artist.Contains('…') || artist.Contains("...", StringComparison.Ordinal) ||
            displayed.Contains('…') || displayed.Contains("...", StringComparison.Ordinal)) return null;
        // The normal title matcher also accepts e.g. Studio vs Live. That is too weak here.
        return NormalizeTrackText(displayed) == NormalizeTrackText(track.Title) &&
            (IsMissingLyricsArtist(track.Artist) || NormalizeTrackText(artist) == NormalizeTrackText(track.Artist))
            ? artist : null;
    }

    internal static KugouClientState? ConfirmCaptionClock(MediaSnapshot track, string firstArtist, string caption,
        double position, double duration, DateTimeOffset now)
    {
        if (firstArtist != CaptionArtist(track, caption) ||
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

    // A completed scan may have no track. Only a timed-out scan returns no outcome.
    internal readonly record struct Discovery(Track? Track, bool Busy = false);

    internal static Task<Discovery?> DiscoverAsync(CancellationToken token) =>
        DiscoverAsync(Access, deadline => InspectTransport(null, null, deadline, null), TimeSpan.FromSeconds(2), token);

    internal static Task<Discovery?> DiscoverAsync(SemaphoreSlim access, Func<CancellationToken, Track?> inspect,
        TimeSpan budget, CancellationToken token) =>
        PlayerWindowAccess.ReadBoundedAsync<Discovery?>(access, deadline =>
        {
            var track = inspect(deadline);
            deadline.ThrowIfCancellationRequested();
            return Task.FromResult<Discovery?>(new Discovery(track));
        }, token, budget, waitForAccess: false, busyResult: new Discovery(null, Busy: true));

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
