using System.IO;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

// One subscription for the displayed Salt Player recording. The HTTP reader
// never owns the selected player and never stores its result in the song cache.
internal sealed class SpwLyricsSubscription(Dispatcher dispatcher, Action<bool> changed) : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _connection;
    private Task? _reader;
    private SpwLyricsSettings _grant;
    private LyricsRequest? _request;
    private SpwFrame? _frame;
    private bool _disposed;
    internal SpwStatusKind Status { get; private set; }

    internal static bool IsSalt(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Contains("://", StringComparison.Ordinal) ||
            MediaSourceKindPolicy.IsBrowser(source) || MediaSourceKindPolicy.TryResolveCanonicalFamily(source) != "saltplayer")
            return false;
        var id = Path.GetFileName(source.Trim());
        return id.Split(['.', '!', '_', '-']).Any(part => part.Equals("SaltPlayer", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("SaltPlayerDesktop", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("Moriafly", StringComparison.OrdinalIgnoreCase));
    }

    private static bool Allowed(string? source, AppSettings settings) =>
        settings.SpwLyrics.Enabled && IsSalt(source) && MediaSourceFilterPolicy.IsAllowed(source, settings.SmtcSourceFilter);

    internal bool WaitForLocal(LyricsRequest incoming)
    {
        var settings = SettingsManager.Current;
        if (!Allowed(incoming.SourceAppId, settings) || SongLyricsChoice.Match(settings.SongLyricsChoices, incoming) is not null)
            return false;
        lock (_gate)
            return !_disposed && (_grant != settings.SpwLyrics || _request is null || !SameTrack(_request, incoming) ||
                Status is SpwStatusKind.Waiting or SpwStatusKind.Active);
    }

    internal bool ReplacesLookup(LyricsRequest request)
    {
        lock (_gate)
            return _frame is not null && _request is not null && SameTrack(_request, request) &&
                _grant == SettingsManager.Current.SpwLyrics &&
                SongLyricsChoice.Match(SettingsManager.Current.SongLyricsChoices, request) is null;
    }

    private static bool SameTrack(LyricsRequest a, LyricsRequest b) =>
        a.SourceAppId == b.SourceAppId && a.Title == b.Title && a.Artist == b.Artist && a.Album == b.Album &&
        LyricsRequest.DurationKey(a.DurationSeconds) == LyricsRequest.DurationKey(b.DurationSeconds);

    internal MediaSnapshot Observe(MediaSnapshot snapshot)
    {
        var settings = SettingsManager.Current;
        lock (_gate)
        {
            if (_disposed || !snapshot.IsConnected || string.IsNullOrWhiteSpace(snapshot.Title) ||
                !Allowed(snapshot.SourceId, settings))
            {
                Retire();
                return snapshot;
            }

            var current = SongLyricsChoice.Request(snapshot) with
            {
                FilterInfoLines = settings.LyricsInfoLineFilterEnabled,
                ArtistSeparators = settings.LyricsArtistSeparators.Separators
            };
            if (_grant != settings.SpwLyrics || _request is null || !SameTrack(_request, current) ||
                _request.FilterInfoLines != current.FilterInfoLines || _request.ArtistSeparators != current.ArtistSeparators)
            {
                Retire();
                _grant = settings.SpwLyrics;
                _request = current;
                _connection = new CancellationTokenSource();
                var token = _connection.Token;
                var grant = _grant;
                _reader = Task.Run(() => SpwLyricsStream.FollowAsync(grant, current,
                    (frame, status) => Deliver(token, frame, status), token), token);
            }
            if (_frame is null || snapshot.Lyrics?.TimingKey is { } entry &&
                SongLyricsChoice.Match(settings.SongLyricsChoices, current)?.Entry == entry)
                return snapshot;
            return snapshot with { Lyrics = _frame.Lyrics, SpwClock = _frame.Clock };
        }
    }

    private async Task Deliver(CancellationToken token, SpwFrame? frame, SpwStatusKind status)
    {
        if (token.IsCancellationRequested || dispatcher.HasShutdownStarted) return;
        await dispatcher.InvokeAsync(() =>
        {
            lock (_gate)
            {
                if (token.IsCancellationRequested || _disposed || _grant != SettingsManager.Current.SpwLyrics ||
                    _request is null || !Allowed(_request.SourceAppId, SettingsManager.Current) ||
                    _frame == frame && Status == status) return;
                _frame = frame;
                Status = status;
            }
            changed(frame is null);
        }, DispatcherPriority.Background, token).Task;
    }

    private void Retire()
    {
        if (_connection is null) return;
        var lifetime = _connection;
        var reader = _reader!;
        _connection = null;
        _reader = null;
        _grant = default;
        _request = null;
        _frame = null;
        Status = SpwStatusKind.Waiting;
        _ = Task.WhenAll(reader, lifetime.CancelAsync()).ContinueWith(done =>
        {
            _ = done.Exception;
            lifetime.Dispose();
        }, TaskScheduler.Default);
    }

    internal void Suspend() { lock (_gate) Retire(); }
    public void Dispose() { lock (_gate) { _disposed = true; Retire(); } }
}
