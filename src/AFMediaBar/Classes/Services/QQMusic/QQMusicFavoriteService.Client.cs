using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.QQMusic;

public sealed partial class QQMusicFavoriteService
{
    private MediaSnapshot? _clientTrack;
    private SpotifyTrackState? _clientSpotifyTrack;
    private long _clientOperation;
    private long _nextClientRead;
    private bool _clientReading;

    private void OnSpotifyAuthorizationChanged() => _dispatcher.BeginInvoke(() =>
    {
        if (SpotifyTransport.IsDesktopSource(_mediaSessions.CurrentSnapshot?.SourceId))
            ResetAndRefresh();
    });

    private bool EvaluateClientFavoriteUnlocked(MediaSnapshot snapshot)
    {
        bool spotify = SpotifyTransport.IsDesktopSource(snapshot.SourceId);
        if (!spotify && !NetEaseTransport.IsSource(snapshot.SourceId))
            return false;

        // NetEase can report the same recording through SMTC and its desktop player.
        var key = QQMusicFavoriteResolveKey.Build(spotify ? "Spotify" : "CloudMusic", snapshot.Title, snapshot.Artist,
            spotify ? snapshot.Duration : 0);
        if (_resolvedTrackKey == key)
            return true;

        InvalidateResolutionUnlocked();
        _resolvedTrackKey = key;
        _resolveCts = new CancellationTokenSource();
        _clientTrack = snapshot;
        if (spotify && SpotifyTransport.Current.Connection is not { DeviceId.Length: > 0, HasLibraryScopes: true })
        {
            PublishUnlocked(new(QQMusicFavoritePhase.SpotifySetup) { ClientName = snapshot.SourceName });
            return true;
        }
        PublishUnlocked(new(QQMusicFavoritePhase.Resolving) { ClientName = snapshot.SourceName });
        StartClientFavoriteUnlocked(snapshot, null);
        return true;
    }

    // Re-read while the panel is visible so a change made in the player also reaches Melos.
    internal void RefreshClientFavorite()
    {
        lock (_gate)
        {
            if (_clientTrack is { } track && _state.Phase != QQMusicFavoritePhase.SpotifySetup && !_clientReading && !_state.IsBusy &&
                Environment.TickCount64 >= _nextClientRead)
                StartClientFavoriteUnlocked(track, null);
        }
    }

    private void StartClientFavoriteUnlocked(MediaSnapshot track, bool? target)
    {
        var operation = ++_clientOperation;
        var expectedSpotifyTrack = _clientSpotifyTrack;
        var token = _resolveCts!.Token;
        _clientReading = !target.HasValue;
        if (target.HasValue)
            PublishUnlocked(_state with { IsBusy = true });

        _ = Task.Run(async () =>
        {
            bool? actual = null;
            SpotifyTrackState? spotifyTrack = null;
            try
            {
                token.ThrowIfCancellationRequested();
                if (SpotifyTransport.IsDesktopSource(track.SourceId))
                {
                    if (_mediaSessions.HasUniqueSpotifySession)
                    {
                        spotifyTrack = target.HasValue ? expectedSpotifyTrack : await SpotifyTransport.Current.ReadTrackAsync(track);
                        if (spotifyTrack is not null && !token.IsCancellationRequested)
                            actual = target is bool save
                                ? await SpotifyTransport.Current.SetFavoriteAsync(track, spotifyTrack, save,
                                    () => !token.IsCancellationRequested && _mediaSessions.HasUniqueSpotifySession)
                                : await SpotifyTransport.Current.ReadFavoriteAsync(track, spotifyTrack);
                    }
                }
                else actual = target is bool liked
                    ? await NetEaseClientFavorite.SetAsync(track, liked, token)
                    : await NetEaseClientFavorite.ReadAsync(track, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                AppLogService.Current?.Info("ClientFavorite", $"{track.SourceName}: {ex.GetType().Name}");
            }

            lock (_gate)
            {
                if (token.IsCancellationRequested || operation != _clientOperation)
                    return;
                _clientReading = false;
                _clientSpotifyTrack = spotifyTrack;
                _nextClientRead = Environment.TickCount64 + 5_000;
                var state = new QQMusicFavoriteState(
                    actual.HasValue ? QQMusicFavoritePhase.Ready : QQMusicFavoritePhase.ClientUnavailable,
                    Liked: actual, MatchedTitle: track.Title, MatchedArtist: track.Artist)
                    { ClientName = track.SourceName };
                if (target.HasValue || state != _state)
                    AppLogService.Current?.Info("ClientFavorite",
                        $"{track.SourceName} \"{track.Title}\" target={target?.ToString() ?? "read"} observed={actual?.ToString() ?? "unknown"}");
                if (state != _state)
                    PublishUnlocked(state);
            }
        });
    }
}
