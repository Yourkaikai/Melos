using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.QQMusic;

public sealed partial class QQMusicFavoriteService
{
    private MediaSnapshot? _clientTrack;
    private ApplyPlayerFavorite? _applyPlayerFavorite;
    private System.Windows.Automation.AutomationElement? _webDocument;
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
        bool netEase = NetEaseTransport.IsSource(snapshot.SourceId);
        bool youtube = YouTubeMusicFavorite.Supports(snapshot);
        var applyFavorite = PlayerFavorites.For(snapshot);
        if (!spotify && !netEase && !youtube && applyFavorite is null)
            return false;

        // NetEase can report the same recording through SMTC and its desktop player.
        // KuGou SMTC starts at Duration=0 before MSAA timeline hydration fills in the real duration;
        // ignore duration in the resolve key so KuGou favorite state is fetched only once per track.
        var key = BuildClientFavoriteResolveKey(snapshot, spotify, netEase);
        var webPage = youtube ? _mediaSessions.SelectedYouTubePage : null;
        if (webPage is not null) key += "\u001f" + webPage.VideoId;
        if (_resolvedTrackKey == key && ReferenceEquals(_webDocument, webPage?.Document))
            return true;

        InvalidateResolutionUnlocked();
        _resolvedTrackKey = key;
        _resolveCts = new CancellationTokenSource();
        _clientTrack = snapshot;
        _webDocument = webPage?.Document;
        _applyPlayerFavorite = youtube
            ? new YouTubeMusicFavorite(webPage).ApplyAsync : applyFavorite;
        if (spotify && SpotifyTransport.Current.Connection is not { DeviceId.Length: > 0, HasLibraryScopes: true })
        {
            PublishUnlocked(new(QQMusicFavoritePhase.SpotifySetup) { ClientName = snapshot.SourceName });
            return true;
        }
        PublishUnlocked(new(QQMusicFavoritePhase.Resolving) { ClientName = snapshot.SourceName });
        StartClientFavoriteUnlocked(snapshot, null);
        return true;
    }

    /// <summary>
    /// 构造桌面客户端收藏状态解析键：网易云与酷狗忽略时长桶，避免酷狗切歌初期 <c>Duration 0 → 实际时长</c> 变更触发重复红心读取并抢占访问锁。
    /// Builds the client-favorite resolution key: NetEase and KuGou ignore the duration bucket so KuGou's initial
    /// <c>Duration 0 to actual</c> hydration does not trigger a duplicate favorite fetch and contend on the access lock.
    /// </summary>
    internal static string BuildClientFavoriteResolveKey(MediaSnapshot snapshot, bool spotify, bool netEase)
    {
        bool kugou = KugouClientControls.IsSource(snapshot.SourceId);
        return QQMusicFavoriteResolveKey.Build(
            spotify ? "Spotify" : netEase ? "CloudMusic" : snapshot.SourceId,
            snapshot.Title,
            snapshot.Artist,
            netEase || kugou ? 0 : snapshot.Duration);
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
        var applyFavorite = _applyPlayerFavorite;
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
                else if (applyFavorite is not null)
                    actual = await applyFavorite(track, target, token);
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
                    { ClientName = YouTubeMusicFavorite.Supports(track) ? "YouTube Music" : track.SourceName };
                if (target.HasValue || state != _state)
                    AppLogService.Current?.Info("ClientFavorite",
                        $"{track.SourceName} \"{track.Title}\" target={target?.ToString() ?? "read"} observed={actual?.ToString() ?? "unknown"}");
                if (state != _state)
                    PublishUnlocked(state);
            }
        });
    }
}
