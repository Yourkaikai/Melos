using System.Diagnostics;
using AFMediaBar.Classes.Settings;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AFMediaBar.Classes.Services;

internal static class NativeMediaTransport
{
    internal static bool IsStoreAppleMusic(string? sourceId)
    {
        const string prefix = "AppleInc.AppleMusicWin_";
        if (sourceId is null || !sourceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var bang = sourceId.IndexOf('!');
        return bang > prefix.Length && sourceId[bang..].Equals("!App", StringComparison.OrdinalIgnoreCase) &&
            !sourceId.AsSpan(prefix.Length, bang - prefix.Length).ContainsAnyExcept(
                "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");
    }

    internal static bool IsAppleMusic(string? sourceId)
    {
        if (IsStoreAppleMusic(sourceId)) return true;
        if (string.IsNullOrEmpty(sourceId)) return false;
        var id = System.IO.Path.IsPathFullyQualified(sourceId) ? System.IO.Path.GetFileName(sourceId) : sourceId;
        if (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) id = id[..^4];
        return MediaSourceKindPolicy.AppleDesktopIds.Contains(id, StringComparer.OrdinalIgnoreCase);
    }

    internal static Task<Session[]> FindCurrentAsync(string sourceId, CancellationToken cancellationToken = default) =>
        FindCurrentAsync(sourceId, SettingsManager.Current.SmtcSourceFilter, cancellationToken);

    internal static async Task<Session[]> FindCurrentAsync(
        string sourceId,
        SmtcSourceFilterSettings filterSettings,
        CancellationToken cancellationToken = default)
    {
        if (!MediaSourceFilterPolicy.IsAllowed(sourceId, filterSettings)) return [];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        var token = limit.Token;
        return await MediaSessionGuard.ObserveUntilAsync(Task.Run(async () =>
        {
            var manager = await MediaSessionGuard.WaitForReadAsync(
                GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), token).ConfigureAwait(false);
            return Matches(manager, sourceId);
        }, token), token).ConfigureAwait(false);
    }

    private static Session[] Matches(GlobalSystemMediaTransportControlsSessionManager manager, string source)
    {
        var found = manager.GetSessions().Where(s => string.Equals(source, MediaSessionGuard.SourceId(s),
            StringComparison.OrdinalIgnoreCase));
        return IsAppleMusic(source) ? found.ToArray() : found.Take(2).ToArray();
    }

    // The app can leave a paused session behind on restart. Only one playing handle,
    // or a uniquely most recent paused handle, may authorize a command. Never guess
    // when the player is still changing tracks or two timelines tie.
    internal static T? SelectAppleTarget<T>(IEnumerable<T> sessions, Func<T, NativeSessionSignal> read)
        where T : class
    {
        T? active = null, paused = null;
        DateTimeOffset latest = default;
        bool tie = false;
        foreach (var row in sessions)
        {
            var signal = read(row);
            switch (signal.Playback)
            {
                case Status.Playing:
                    if (active is not null) return null;
                    active = row;
                    break;
                case Status.Paused:
                    var stamp = MediaPlaybackClaimPolicy.IsUnsetTimelineTimestamp(signal.Updated)
                        ? default : signal.Updated;
                    if (paused is null || stamp > latest)
                    {
                        paused = row;
                        latest = stamp;
                        tie = false;
                    }
                    else if (stamp == latest) tie = true;
                    break;
                case Status.Closed or Status.Stopped or Status.Opened:
                    break;
                default:
                    return null;
            }
        }
        return active ?? (tie ? null : paused);
    }

    // Multiple browser tabs can share an AUMID. Only the original selected handle still identifies the tab.
    internal static T? SelectTarget<T>(IReadOnlyList<T> matches, T? selectedOnAmbiguity) where T : class =>
        matches.Count switch { 0 => null, 1 => matches[0], _ => selectedOnAmbiguity };

    internal static bool CanSkipSoda(string name, Status? status, bool? next, bool? previous) =>
        status is not (Status.Changing or Status.Closed) && (name == "next" ? next : previous) != false;

    internal static string ResolveAction(string requested, Status? state, bool play, bool pause, bool toggle) =>
        requested switch
        {
            "toggle" when !toggle && pause && state == Status.Playing => "pause",
            "toggle" when !toggle && play && state is Status.Paused or Status.Stopped or Status.Opened => "play",
            "pause" when !pause && toggle && state == Status.Playing => "toggle",
            "play" when !play && toggle && state is Status.Paused or Status.Stopped or Status.Opened => "toggle",
            _ => requested
        };

    internal static bool AtFreshPlaybackTarget(string name, Status? state) =>
        name == "play" && state == Status.Playing || name == "pause" && state is Status.Paused or Status.Stopped;

    private static readonly PlayerOperationGate Commands = new();

    internal sealed record DisplayReadback(string SourceId,
        GlobalSystemMediaTransportControlsSessionMediaProperties Properties,
        GlobalSystemMediaTransportControlsSessionPlaybackInfo? Playback,
        GlobalSystemMediaTransportControlsSessionTimelineProperties? Timeline);

    internal static Task<DisplayReadback?> ReadDisplayAsync(string source, Session fresh) =>
        Commands.RunAsync<DisplayReadback?>(source, token => Task.Run(async () =>
        {
            if (!string.Equals(source, MediaSessionGuard.SourceId(fresh), StringComparison.OrdinalIgnoreCase)) return null;
            var properties = await MediaSessionGuard.WaitForReadAsync(fresh.TryGetMediaPropertiesAsync(), token).ConfigureAwait(false);
            if (properties is null || token.IsCancellationRequested) return null;
            return new DisplayReadback(source, properties, fresh.GetPlaybackInfo(), fresh.GetTimelineProperties());
        }, token), TimeSpan.FromSeconds(3));

    internal static Task<bool> SendDirectAsync(string source, string name, Session session,
        Func<Session, Task<bool>> send, Func<bool> canSend) =>
        Commands.RunAsync(source, token => Task.Run(async () =>
        {
            bool Current() => !token.IsCancellationRequested && canSend();
            if (!Current() || !string.Equals(source, MediaSessionGuard.SourceId(session), StringComparison.OrdinalIgnoreCase))
                return false;
            return await SendRetainedAsync(name, session, send, Current).ConfigureAwait(false);
        }, token), TimeSpan.FromSeconds(3));

    private static Task<bool> SendRetainedAsync(string name, Session session, Func<Session, Task<bool>> send, Func<bool> current)
    {
        if (name is not ("play" or "pause" or "toggle") || session.GetPlaybackInfo() is not { Controls: { } controls } playback)
            return current() ? send(session) : Task.FromResult(false);
        return SendRetainedActionAsync(name, playback.PlaybackStatus, controls.IsPlayEnabled,
            controls.IsPauseEnabled, controls.IsPlayPauseToggleEnabled, current, action => SendAction(session, name, action, send));
    }

    // A retained QQ/Spotify session may still report the target state even when
    // playback has changed. An absolute command is safe, a blind toggle is not.
    internal static Task<bool> SendRetainedActionAsync(string name, Status? state, bool play, bool pause, bool toggle,
        Func<bool> current, Func<string, Task<bool>> send)
    {
        var action = ResolveAction(name, state, play, pause, toggle);
        return current() ? send(action) : Task.FromResult(false);
    }

    private static Task<bool> SendAction(Session current, string name, string action, Func<Session, Task<bool>> send) =>
        action == name ? send(current) : action switch
        {
            "toggle" => current.TryTogglePlayPauseAsync().AsTask(),
            "play" => current.TryPlayAsync().AsTask(),
            _ => current.TryPauseAsync().AsTask()
        };

    internal static async Task<bool> SendAsync(string name, string source, Session selected, Func<Session, Task<bool>> send,
        Func<bool> stillSelected, Func<Session, Task> publish, Func<bool> canSend,
        Func<bool>? skipStillCurrent = null)
    {
        if (!MediaSourceFilterPolicy.IsAllowed(source, SettingsManager.Current.SmtcSourceFilter) || !stillSelected()) return false;
        var apple = IsAppleMusic(source);
        var soda = MediaSourceKindPolicy.MatchesSourceId(source, MediaSourceKindPolicy.SodaMusicIdFragments);
        // The full selection check and publication belong to WPF. The worker reads
        // only version flags and published snapshots, and uses one manager for both discovery and readback.
        bool sodaSkip = soda && name is ("next" or "previous");
        var result = soda
            ? await SodaClientControls.SendSystemAsync(SendOnWorkerAsync, canSend)
            : await Commands.RunAsync(source, token => Task.Run(() => SendOnWorkerAsync(token), token),
                TimeSpan.FromSeconds(5));
        if (!stillSelected()) return false;
        if (result.Observed is { } observed) await publish(observed);
        return result.Confirmed;

        async Task<(bool Confirmed, Session? Observed)> SendOnWorkerAsync(CancellationToken token)
        {
            bool Current() => !token.IsCancellationRequested && canSend();
            if (!Current() || (sodaSkip && skipStillCurrent?.Invoke() == false) ||
                !string.Equals(source, MediaSessionGuard.SourceId(selected), StringComparison.OrdinalIgnoreCase))
                return (false, null);
            var manager = await MediaSessionGuard.WaitForReadAsync(
                GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), token).ConfigureAwait(false);
            var matches = Matches(manager, source);
            var session = apple && matches.Length > 1
                ? SelectAppleTarget(matches, NativeSessionSignal.Read)
                : SelectTarget(matches, apple || soda ? null : selected);
            if (session is null || !Current()) return (false, null);
            // More than one session can share an app id. Only the selected
            // handle is safe to control, including when it only supports toggle.
            if (!apple && matches.Length > 1)
                return (await SendRetainedAsync(name, session, send, Current).ConfigureAwait(false), null);
            var sent = await SendAndReadBackWithStatusAsync(name, session,
                current => SendCurrent(current, token), Current, manager).ConfigureAwait(false);
            return (sent.Confirmed, sent.Observed);
        }

        Task<bool> SendCurrent(Session current, CancellationToken deadline)
        {
            var playback = current.GetPlaybackInfo();
            // Check again after the asynchronous pre-skip metadata read. A successful
            // skip must still be allowed to read the *new* track back.
            if (sodaSkip && (!CanSkipSoda(name, playback?.PlaybackStatus, playback?.Controls?.IsNextEnabled,
                    playback?.Controls?.IsPreviousEnabled) || skipStillCurrent?.Invoke() == false))
            {
                AppLogService.Current?.Info("Transport", $"Soda {name} withheld status={playback?.PlaybackStatus}");
                return Task.FromResult(false);
            }
            var action = !apple && playback?.Controls is { } controls
                ? ResolveAction(name, playback.PlaybackStatus, controls.IsPlayEnabled, controls.IsPauseEnabled, controls.IsPlayPauseToggleEnabled)
                : name;
            // The player may have woken, or the user switched songs, during GetPlaybackInfo.
            if (deadline.IsCancellationRequested || !canSend()) return Task.FromResult(false);
            if (AtFreshPlaybackTarget(name, playback?.PlaybackStatus))
                return Task.FromResult(true);
            if (sodaSkip) AppLogService.Current?.Info("Transport", $"Soda {name} dispatch=system status={playback?.PlaybackStatus}");
            return SendAction(current, name, action, send);
        }
    }

    internal static async Task<(bool Accepted, bool Confirmed, Session? Observed)> SendAndReadBackWithStatusAsync(
        string name,
        Session session,
        Func<Session, Task<bool>> send,
        Func<bool> stillSelected,
        GlobalSystemMediaTransportControlsSessionManager manager)
    {
        var source = session.SourceAppUserModelId;
        if (!MediaSourceFilterPolicy.IsAllowed(source, SettingsManager.Current.SmtcSourceFilter)) return (false, false, null);
        bool skip = name is "previous" or "next";
        // Bound reads on the serialized transport queue. A stalled metadata provider
        // must not strand every later button press. Never time out and replay a write.
        var before = skip ? await MediaSessionGuard.ReadNativePropertiesAsync(session) : null;
        var position = skip ? session.GetTimelineProperties()?.Position : null;
        var target = name switch
        {
            "play" => true,
            "pause" => false,
            "toggle" => session.GetPlaybackInfo()?.PlaybackStatus != Status.Playing,
            _ => (bool?)null
        };
        if (!stillSelected()) return (false, false, null);
        // The outer player lane bounds the caller. Keep the lane until the real write completes.
        bool accepted = await send(session).ConfigureAwait(false);
        if (!stillSelected() || (!accepted && skip &&
            MediaSourceKindPolicy.MatchesSourceId(source, MediaSourceKindPolicy.SodaMusicIdFragments)))
            return (accepted, false, null);
        var deadline = Stopwatch.StartNew();
        do
        {
            if (accepted) await Task.Delay(120).ConfigureAwait(false);
            if (!stillSelected()) return (accepted, false, null);
            var matches = Matches(manager, source);
            var fresh = SelectTarget(matches, IsAppleMusic(source) && Array.Exists(matches, s => ReferenceEquals(s, session))
                ? session : null);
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
            if (!accepted || confirmed || deadline.Elapsed >= TimeSpan.FromSeconds(target == true ? 2.5 : 1.5))
            {
                AppLogService.Current?.Info("Transport", $"{source} {name} accepted={accepted} confirmed={confirmed} status={status}");
                return (accepted, confirmed && (accepted || target.HasValue), fresh);
            }
        } while (stillSelected());
        return (accepted, false, null);
    }
}
