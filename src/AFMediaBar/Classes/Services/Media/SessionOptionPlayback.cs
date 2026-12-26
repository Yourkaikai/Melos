using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Windows.Media.Control;
using static WindowsMediaController.MediaManager;

namespace AFMediaBar.Classes.Services;

// BUG-623. The playback part of the published options belongs to a particular
// wrapper, not its reusable source id. Keep neither the wrapper nor a COM clock alive.
internal sealed class SessionOptionPlayback(
    Func<MediaSession, bool?> readPlaying, Func<MediaSession, DateTimeOffset> readTimeline)
{
    private sealed class PlayingClaim(bool browser)
    {
        internal readonly bool Browser = browser;
        internal long TimelineUtcTicks;
    }

    private readonly ConditionalWeakTable<MediaSession, PlayingClaim> _playing = new();
    private sealed record Reading(bool Playing, long TimelineUtcTicks);
    private readonly ConditionalWeakTable<MediaSession, PlayerPresenceProbe<Reading>> _retry = new();

    internal void Publish(MediaSession session, bool? knownPlaying, Action<MediaSession>? recovered = null)
    {
        var playing = knownPlaying ?? readPlaying(session);
        if (playing.HasValue && _retry.Remove(session, out var obsolete))
            obsolete.Dispose();
        if (playing != true)
        {
            _playing.Remove(session);
            if (!playing.HasValue && recovered is not null && !_retry.TryGetValue(session, out _))
                RetryUnknown(session, recovered);
            return;
        }

        var claim = _playing.GetOrAdd(session, static s => new(IsBrowser(s)));
        if (claim.Browser)
            Volatile.Write(ref claim.TimelineUtcTicks, readTimeline(session).UtcTicks);
    }

    private static bool IsBrowser(MediaSession session) => MediaSourceKindPolicy.IsBrowser(MediaSessionGuard.GetSourceId(session));

    // A failed first read should not hide a playing tab until the next pause. Retry only
    // that wrapper once, off the dispatcher. A newer publication supersedes the probe.
    private void RetryUnknown(MediaSession session, Action<MediaSession> recovered)
    {
        bool browser = IsBrowser(session);
        var probe = new PlayerPresenceProbe<Reading>(Dispatcher.CurrentDispatcher, () =>
        {
            bool playing = readPlaying(session) == true;
            return new Reading(playing, playing && browser ? readTimeline(session).UtcTicks : 0);
        }, notifyUnavailable: true);
        _retry.Add(session, probe);
        probe.Read(() =>
        {
            if (!_retry.TryGetValue(session, out var current) || !ReferenceEquals(probe, current)) return;
            _retry.Remove(session);
            var result = probe.Read(null);
            probe.Dispose();
            if (result is not { Playing: true }) return;
            _playing.AddOrUpdate(session, new PlayingClaim(browser) { TimelineUtcTicks = result.TimelineUtcTicks });
            recovered(session);
        });
    }

    // A browser clock can advance or expire without another playback-state event.
    // WinRT callbacks only update the timestamp, never the dispatcher-owned selection.
    internal void NoteTimeline(MediaSession session, GlobalSystemMediaTransportControlsSessionTimelineProperties? properties)
    {
        if (!_playing.TryGetValue(session, out var claim) || !claim.Browser) return;
        try { Volatile.Write(ref claim.TimelineUtcTicks, properties?.LastUpdatedTime.UtcTicks ?? 0); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    internal (bool Claimed, bool Playing) Read(MediaSession session, DateTimeOffset now)
    {
        if (!_playing.TryGetValue(session, out var claim)) return default;
        return (true, !claim.Browser || MediaPlaybackClaimPolicy.IsTimelineFresh(
            new DateTimeOffset(Volatile.Read(ref claim.TimelineUtcTicks), TimeSpan.Zero), now));
    }
}
