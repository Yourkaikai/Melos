using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>Manual source for a visible YouTube Music tab when its browser has no Windows media session.</summary>
internal sealed class YouTubeMusicWebProvider : IControllableMediaSourceProvider
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource _stop = new();
    private YouTubeMusicPage? _page;
    private bool _reading;
    private bool _selected;
    private bool _disposed;
    private long _nextDiscovery;
    private long _lastSeen;

    public YouTubeMusicWebProvider() => _timer.Tick += PollSelected;
    public string ProviderKey => "provider:youtube-music-web";
    public string PrimarySourceId => _page?.Track.SourceId ?? "YouTubeMusic.Web";
    public bool CanHandle(string sourceId) => sourceId.StartsWith(YouTubeMusicFavorite.WebSource, StringComparison.Ordinal);
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;
    internal YouTubeMusicPage? SelectedPage => _selected ? _page : null;

    public void Start() { }
    public void UpdateSessionSnapshot(MediaSnapshot snapshot) { }
    public void ForceRefreshNow() => _nextDiscovery = 0;

    internal void SetSelected(bool selected)
    {
        _selected = selected;
        if (selected && !_disposed) _timer.Start();
        else _timer.Stop();
    }

    internal void Discover(IEnumerable<string> nativeIds)
    {
        if (_reading || _selected || _disposed || Environment.TickCount64 < _nextDiscovery) return;
        _nextDiscovery = Environment.TickCount64 + 5_000;
        var occupied = nativeIds.Where(YouTubeMusicFavorite.IsYouTubeMusicSource)
            .SelectMany(YouTubeMusicFavorite.BrowserProcesses).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var filter = SettingsManager.Current.SmtcSourceFilter;
        var candidates = YouTubeMusicFavorite.WebBrowsers.Where(name => !occupied.Contains(name) &&
            MediaSourceFilterPolicy.IsAllowed(YouTubeMusicFavorite.WebSource + name, filter)).ToArray();
        ReadAsync(candidates);
    }

    private void PollSelected(object? sender, EventArgs e)
    {
        if (!_disposed && !_reading && _page is not null) ReadAsync(null);
    }

    private async void ReadAsync(string[]? discover)
    {
        if (_disposed) return;
        _reading = true;
        var previous = _page;
        YouTubeMusicPage? next = null;
        try
        {
            var token = _stop.Token;
            next = await Task.Run(() => discover is not null
                ? YouTubeMusicFavorite.FindPage(discover, null, token)
                : previous is null ? null : ReadSelectedPage(previous, token), token);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException
            or OperationCanceledException or UnauthorizedAccessException) { }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("YouTubeMusicWeb", $"Read failed: {ex.GetType().Name}");
        }
        finally { _reading = false; }
        if (_disposed) return;
        // Chromium replaces its accessible document when the player tab regains focus.
        if (next is null && _selected && previous is not null && Environment.TickCount64 - _lastSeen < 2500)
            return;
        if (next is not null) _lastSeen = Environment.TickCount64;
        _page = next;
        if (next is null && previous is null) return;
        if (next is not null && previous is not null && ReferenceEquals(previous.Document, next.Document) &&
            next.Track == (previous.Track with { TimelineUpdatedAt = next.Track.TimelineUpdatedAt })) return;
        SnapshotChanged?.Invoke(this, next?.Track);
    }

    private static YouTubeMusicPage? ReadSelectedPage(YouTubeMusicPage previous, CancellationToken token)
    {
        try
        {
            var current = YouTubeMusicFavorite.ReadPage(previous.Document, previous.Track.SourceId, previous.Window);
            if (current is not null) return current;
        }
        catch (ElementNotAvailableException) { }
        // A reload can replace the document. Rebind only to this exact video in the same window.
        if (previous.VideoId.Length == 0) return null;
        var found = YouTubeMusicFavorite.FindPage(YouTubeMusicFavorite.BrowserProcesses(previous.Track.SourceId),
            previous.Track, token, previous.Window);
        return found?.VideoId == previous.VideoId ? found : null;
    }

    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        if (!_selected || _page is not { } page || _disposed) return false;
        try { return await Task.Run(() => YouTubeMusicFavorite.Transport(page, command), cancellationToken); }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException) { return false; }
    }

    public Task<bool> TrySeekAsync(MediaSnapshot track, double positionSeconds, Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= PollSelected;
        _stop.Cancel();
        _stop.Dispose();
    }
}
