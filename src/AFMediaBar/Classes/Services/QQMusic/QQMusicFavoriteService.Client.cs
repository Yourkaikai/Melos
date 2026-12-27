using System.IO;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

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
    private CancellationTokenSource? _clientRead;
    private bool _playlistReadPending;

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

        bool musicPlayer2 = applyFavorite == MusicPlayer2ClientControls.ApplyFavoriteAsync;
        if (musicPlayer2 && _displayOff)
        {
            SetInactiveUnlocked(QQMusicFavoritePhase.Disabled);
            return true;
        }

        // NetEase can report the same recording through SMTC and its desktop player.
        // KuGou SMTC starts at Duration=0 before MSAA timeline hydration fills in the real duration;
        // ignore duration in the resolve key so KuGou favorite state is fetched only once per track.
        var (key, webPage) = ClientSelection(snapshot);
        if (applyFavorite == SodaFavorite.ApplyAsync && (_displayOff || !SodaFavorite.CanReadPassively(snapshot)))
        {
            // Cancel only passive work. Keep a confirmed heart for the same recording.
            if (_resolvedTrackKey != key || _state.Phase == QQMusicFavoritePhase.Resolving)
                SetInactiveUnlocked(QQMusicFavoritePhase.Disabled);
            else if (_clientReading)
            {
                _clientRead?.Cancel();
                _clientReading = false;
            }
            return true;
        }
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
        if (musicPlayer2)
        {
            var token = _resolveCts.Token;
            _ = Task.Run(() => FollowMusicPlayer2Async(snapshot, token), token);
        }
        else StartClientFavoriteUnlocked(snapshot, null, verifyAfterRead: netEase);
        return true;
    }

    // BUG-655: a NetEase footer may already display the next title while the
    // button still shows the previous song. Only re-read, never repeat a toggle.
    private async Task VerifyNetEaseHeartAsync(long operation, CancellationToken token)
    {
        try
        {
            await Task.Delay(1200, token).ConfigureAwait(false);
            lock (_gate)
            {
                if (token.IsCancellationRequested || _disposed || _displayOff || _clientReading ||
                    operation != _clientOperation || _state.IsBusy || _clientTrack is not { } track ||
                    !SettingsManager.Current.QQMusicFavorite.Enabled || !IsCurrentClientSelection()) return;
                StartClientFavoriteUnlocked(track, null);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // Subscribe before the initial read. A change during an in-flight read or explicit
    // toggle earns one trailing read, even inside the normal five-second hover throttle.
    private async Task FollowMusicPlayer2Async(MediaSnapshot track, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var player = MusicPlayer2ClientControls.FindMainWindow(track, token);
                var path = player is null ? null :
                    MusicPlayer2ClientControls.ResolveFavouritePlaylistPath(player.ExecutableDirectory);
                if (path is not null)
                    await MusicPlayer2ClientControls.WatchFavoritePlaylistAsync(path,
                        () => OnMusicPlayer2PlaylistChanged(token), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException)
            {
                // The player can create the playlist directory late or replace it at runtime.
            }

            if (token.IsCancellationRequested) return;
            OnMusicPlayer2PlaylistChanged(token);
            await Task.Delay(TimeSpan.FromSeconds(10), token);
        }
    }

    internal void OnMusicPlayer2PlaylistChanged(CancellationToken token)
    {
        lock (_gate)
        {
            if (token.IsCancellationRequested || _resolveCts?.Token != token ||
                _clientTrack is not { } track || !MusicPlayer2ClientControls.Supports(track) ||
                !SettingsManager.Current.QQMusicFavorite.Enabled || !IsCurrentClientSelection())
                return;
            if (_clientReading || _state.IsBusy)
                _playlistReadPending = true;
            else
                StartClientFavoriteUnlocked(track, null);
        }
    }

    /// <summary>
    /// 构造桌面客户端收藏状态解析键：网易云与酷狗忽略时长桶，避免酷狗切歌初期 <c>Duration 0 → 实际时长</c> 变更触发重复红心读取并抢占访问锁。
    /// Builds the client-favorite resolution key: NetEase and KuGou ignore the duration bucket so KuGou's initial
    /// <c>Duration 0 to actual</c> hydration does not trigger a duplicate favorite fetch and contend on the access lock.
    /// </summary>
    internal static string BuildClientFavoriteResolveKey(MediaSnapshot snapshot, bool spotify, bool netEase)
    {
        bool kugou = KugouClientControls.IsSource(snapshot.SourceId);
        var key = QQMusicFavoriteResolveKey.Build(
            spotify ? "Spotify" : netEase ? "CloudMusic" : snapshot.SourceId,
            snapshot.Title,
            snapshot.Artist,
            netEase || kugou ? 0 : snapshot.Duration);
        return netEase ? WithNetEaseRecording(key, snapshot) : key;
    }

    private (string Key, YouTubeMusicPage? Page) ClientSelection(MediaSnapshot snapshot)
    {
        var key = BuildClientFavoriteResolveKey(snapshot, SpotifyTransport.IsDesktopSource(snapshot.SourceId),
            NetEaseTransport.IsSource(snapshot.SourceId));
        var page = YouTubeMusicFavorite.Supports(snapshot) ? _mediaSessions.SelectedYouTubePage : null;
        return (page is null ? key : key + "\u001f" + page.VideoId, page);
    }

    private bool IsCurrentClientSelection()
    {
        if (_mediaSessions.CurrentSnapshot is not { IsConnected: true } snapshot) return false;
        var (key, page) = ClientSelection(snapshot);
        return key == _resolvedTrackKey && ReferenceEquals(_webDocument, page?.Document);
    }

    // Re-read while the panel is visible so a change made in the player also reaches Melos.
    internal void RefreshClientFavorite()
    {
        lock (_gate)
        {
            if (_clientTrack is { } track && _state.Phase != QQMusicFavoritePhase.SpotifySetup && !_clientReading && !_state.IsBusy &&
                Environment.TickCount64 >= _nextClientRead && IsCurrentClientSelection())
            {
                // A hover while paused must not wake Soda's renderer just before Play.
                // _clientTrack is the initial recording, so use the current play state.
                if (SodaFavorite.Supports(track) &&
                    (_displayOff || !SodaFavorite.CanReadPassively(_mediaSessions.CurrentSnapshot))) return;
                StartClientFavoriteUnlocked(track, null);
            }
        }
    }

    private void StartClientFavoriteUnlocked(MediaSnapshot track, bool? target, bool verifyAfterRead = false)
    {
        var operation = ++_clientOperation;
        var expectedSpotifyTrack = _clientSpotifyTrack;
        var applyFavorite = _applyPlayerFavorite;
        var selectionToken = _resolveCts!.Token;
        var token = selectionToken;
        _clientRead?.Cancel();
        _clientRead?.Dispose();
        _clientRead = null;
        _clientReading = !target.HasValue;
        if (_clientReading)
        {
            _clientRead = CancellationTokenSource.CreateLinkedTokenSource(token);
            token = _clientRead.Token;
        }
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
                {
                    // Let transient metadata settle outside the player access gate.
                    if (!target.HasValue && applyFavorite == SodaFavorite.ApplyAsync)
                        await Task.Delay(500, token).ConfigureAwait(false);
                    actual = await applyFavorite(track, target, token);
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
                if (!SettingsManager.Current.QQMusicFavorite.Enabled || !IsCurrentClientSelection())
                    return;
                _clientSpotifyTrack = spotifyTrack;
                _nextClientRead = Environment.TickCount64 + 5_000;
                var state = new QQMusicFavoriteState(
                    actual.HasValue ? QQMusicFavoritePhase.Ready : QQMusicFavoritePhase.ClientUnavailable,
                    Liked: actual, MatchedTitle: track.Title, MatchedArtist: track.Artist)
                    { ClientName = YouTubeMusicFavorite.Supports(track) ? "YouTube Music" : track.SourceName };
                if ((target.HasValue || state != _state) && applyFavorite != MusicPlayer2ClientControls.ApplyFavoriteAsync)
                    AppLogService.Current?.Info("ClientFavorite",
                        $"{track.SourceName} \"{track.Title}\" target={target?.ToString() ?? "read"} observed={actual?.ToString() ?? "unknown"}");
                if (state != _state)
                    PublishUnlocked(state);
                if (verifyAfterRead) _ = VerifyNetEaseHeartAsync(operation, selectionToken);
                if (_playlistReadPending)
                {
                    _playlistReadPending = false;
                    OnMusicPlayer2PlaylistChanged(selectionToken);
                }
            }
        });
    }
}
