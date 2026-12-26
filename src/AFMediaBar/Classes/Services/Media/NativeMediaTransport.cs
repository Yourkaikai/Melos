using System.Diagnostics;
using AFMediaBar.Classes.Settings;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AFMediaBar.Classes.Services;

internal static class NativeMediaTransport
{
    internal static bool IsAppleMusic(string? sourceId) =>
        string.Equals(sourceId, AppleMusicTimeline.SourceId, StringComparison.OrdinalIgnoreCase);

    internal static Task<Session[]> FindCurrentAsync(string sourceId, CancellationToken cancellationToken = default) =>
        FindCurrentAsync(sourceId, SettingsManager.Current.SmtcSourceFilter, cancellationToken);

    internal static async Task<Session[]> FindCurrentAsync(
        string sourceId,
        SmtcSourceFilterSettings filterSettings,
        CancellationToken cancellationToken = default)
    {
        if (!MediaSourceFilterPolicy.IsAllowed(sourceId, filterSettings)) return [];
        var request = GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var manager = cancellationToken.CanBeCanceled
            ? await request.AsTask(cancellationToken).WaitAsync(cancellationToken)
            : await request;
        return manager.GetSessions().Where(s => string.Equals(sourceId, MediaSessionGuard.SourceId(s),
            StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
    }

    // Multiple browser tabs can share an AUMID. Only the original selected handle still identifies the tab.
    internal static T? SelectTarget<T>(IReadOnlyList<T> matches, T? selectedOnAmbiguity) where T : class =>
        matches.Count switch { 0 => null, 1 => matches[0], _ => selectedOnAmbiguity };

    internal static string ResolveAction(string requested, Status? state, bool play, bool pause, bool toggle) =>
        requested switch
        {
            "toggle" when !toggle && pause && state == Status.Playing => "pause",
            "toggle" when !toggle && play && state is Status.Paused or Status.Stopped or Status.Opened => "play",
            "pause" when !pause && toggle && state == Status.Playing => "toggle",
            "play" when !play && toggle && state is Status.Paused or Status.Stopped or Status.Opened => "toggle",
            _ => requested
        };

    internal static async Task<bool> SendAsync(string name, Session selected, Func<Session, Task<bool>> send,
        Func<bool> stillSelected, Func<Session, Task> publish)
    {
        var source = selected.SourceAppUserModelId;
        if (!MediaSourceFilterPolicy.IsAllowed(source, SettingsManager.Current.SmtcSourceFilter)) return false;
        var apple = IsAppleMusic(source);
        using var discovery = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var matches = await FindCurrentAsync(source, discovery.Token);
        var session = SelectTarget(matches, apple ? null : selected);
        if (session is null || !stillSelected()) return false;
        if (matches.Length > 1)
        {
            // Its cached flags can be stale, so do not infer a second action or pick another tab for readback.
            return await MediaSessionGuard.WaitForCommandAsync(send(session));
        }
        var result = await SendAndReadBackAsync(name, session, current =>
        {
            var playback = current.GetPlaybackInfo();
            var action = !apple && playback?.Controls is { } controls
                ? ResolveAction(name, playback.PlaybackStatus, controls.IsPlayEnabled, controls.IsPauseEnabled, controls.IsPlayPauseToggleEnabled)
                : name;
            return action == name ? send(current) : action switch
            {
                "toggle" => current.TryTogglePlayPauseAsync().AsTask(),
                "play" => current.TryPlayAsync().AsTask(),
                _ => current.TryPauseAsync().AsTask()
            };
        }, stillSelected);
        if (result.Observed is { } observed && stillSelected()) await publish(observed);
        return result.Confirmed;
    }

    internal static async Task<(bool Confirmed, Session? Observed)> SendAndReadBackAsync(string name, Session session,
        Func<Session, Task<bool>> send, Func<bool> stillSelected)
    {
        var result = await SendAndReadBackWithStatusAsync(name, session, send, stillSelected).ConfigureAwait(false);
        return (result.Confirmed, result.Observed);
    }

    internal static async Task<(bool Accepted, bool Confirmed, Session? Observed)> SendAndReadBackWithStatusAsync(
        string name,
        Session session,
        Func<Session, Task<bool>> send,
        Func<bool> stillSelected)
    {
        var source = session.SourceAppUserModelId;
        if (!MediaSourceFilterPolicy.IsAllowed(source, SettingsManager.Current.SmtcSourceFilter)) return (false, false, null);
        bool skip = name is "previous" or "next";
        // Bound reads on the serialized transport queue. A stalled metadata provider
        // must not strand every later button press. Never time out and replay a write.
        var before = skip ? await MediaSessionGuard.ReadNativePropertiesAsync(session) : null;
        var position = skip ? session.GetTimelineProperties()?.Position : null;
        var playback = session.GetPlaybackInfo();
        var target = name switch
        {
            "play" => true,
            "pause" => false,
            "toggle" => playback?.PlaybackStatus != Status.Playing,
            _ => (bool?)null
        };
        if (!stillSelected()) return (false, false, null);
        bool accepted = await MediaSessionGuard.WaitForCommandAsync(send(session));
        using var readback = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var manager = await MediaSessionGuard.WaitForReadAsync(
            GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), readback.Token);
        var deadline = Stopwatch.StartNew();
        do
        {
            if (accepted) await Task.Delay(50);
            readback.Token.ThrowIfCancellationRequested();
            var fresh = SelectTarget(manager.GetSessions().Where(s =>
                string.Equals(source, MediaSessionGuard.SourceId(s), StringComparison.OrdinalIgnoreCase)).Take(2).ToArray(), null);
            if (fresh is null || !stillSelected()) return (accepted, false, null);
            var status = fresh.GetPlaybackInfo()?.PlaybackStatus;
            var confirmed = target switch
            {
                true => status == Status.Playing,
                false => status is Status.Paused or Status.Stopped,
                _ => false
            };
            if (skip && accepted)
            {
                var after = await MediaSessionGuard.ReadNativePropertiesAsync(fresh);
                // Previous can restart the same recording.
                confirmed = before is not null && after is not null && (before.Title != after.Title || before.Artist != after.Artist ||
                    before.AlbumTitle != after.AlbumTitle || before.AlbumArtist != after.AlbumArtist ||
                    before.TrackNumber != after.TrackNumber || position - fresh.GetTimelineProperties()?.Position > TimeSpan.FromSeconds(1));
            }
            if (!stillSelected()) return (accepted, false, null);
            if (!accepted || confirmed || deadline.Elapsed >= TimeSpan.FromSeconds(1.5))
            {
                AppLogService.Current?.Info("Transport", $"{source} {name} accepted={accepted} confirmed={confirmed} status={status}");
                return (accepted, confirmed && (accepted || target.HasValue), fresh);
            }
        } while (stillSelected());
        return (accepted, false, null);
    }
}
