using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>Kuwo desktop playback when the client doesn't publish a Windows media session.</summary>
internal sealed class KuwoMusicMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly SemaphoreSlim _access = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private MediaSnapshot? _current;
    private MemoryPruneLevel _pruneLevel;
    private bool _native, _disposed;

    public string ProviderKey => "provider:kuwo";
    public string PrimarySourceId => "KwMusic.exe";
    public string PruneParticipantName => "kuwo-source";
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;
    public KuwoMusicMediaProvider() => _timer.Tick += Poll;

    public bool CanHandle(string sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.KuwoIdFragments);

    public void Start() => ForceRefreshNow();
    public void ForceRefreshNow()
    {
        if (_disposed || _native || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
        _timer.Interval = TimeSpan.FromMilliseconds(120);
        _timer.Start();
    }

    public void UpdateSessionSnapshot(MediaSnapshot snapshot)
    {
        bool native = snapshot.IsConnected && CanHandle(snapshot.SourceId);
        if (native == _native) return;
        _native = native;
        if (native) { _timer.Stop(); Publish(null); }
        else ForceRefreshNow();
    }

    public void Prune(MemoryPruneLevel level)
    {
        _pruneLevel = level;
        if (level >= MemoryPruneLevel.DisplayOff) _timer.Stop();
        else ForceRefreshNow();
    }

    private async void Poll(object? sender, EventArgs e)
    {
        if (_disposed || !_access.Wait(0)) return;
        try
        {
            bool allowed = MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);
            var token = _stop.Token;
            var reading = allowed ? await Task.Run(() => KuwoClientControls.Read(token), token) : null;
            if (_disposed || _native || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
            var next = reading is null ? null : MediaSnapshot.Disconnected with
            {
                SourceId = PrimarySourceId, SourceName = Translations.Get("Service.MediaSource.Kuwo"),
                IsConnected = true, Title = reading.Title, Artist = reading.Artist,
                IsPlaying = reading.Playing == true, CanPlayPause = reading.Playing.HasValue,
                CanSkipPrevious = reading.Playing.HasValue, CanSkipNext = reading.Playing.HasValue,
                TimelineUpdatedAt = DateTimeOffset.UtcNow
            };
            Publish(next);
            _timer.Interval = TimeSpan.FromMilliseconds(next is null ? 3500 : _pruneLevel == MemoryPruneLevel.Idle ? 1800 : 600);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (ObjectDisposedException) when (_disposed) { }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("KuwoSource", $"Poll failed: {ex.GetType().Name}");
            if (!_disposed) _timer.Interval = TimeSpan.FromMilliseconds(3500);
        }
        finally { _access.Release(); }
    }

    private void Publish(MediaSnapshot? next)
    {
        if (next is null ? _current is null : _current is not null &&
            next == (_current with { TimelineUpdatedAt = next.TimelineUpdatedAt })) return;
        _current = next;
        SnapshotChanged?.Invoke(this, next);
    }

    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        if (_disposed) return false;
        if (!_timer.Dispatcher.CheckAccess())
            return await _timer.Dispatcher.InvokeAsync(() => TryExecuteCommandAsync(command, cancellationToken)).Task.Unwrap();
        var expected = _current;
        if (_disposed || _native || expected is null) return false;
        CancellationTokenSource linked;
        try { linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token); }
        catch (ObjectDisposedException) when (_disposed) { return false; }
        using (linked)
        {
            await _access.WaitAsync(linked.Token);
            try
            {
                if (_disposed || _native || _current?.Title != expected.Title || _current?.Artist != expected.Artist) return false;
                var sent = await Task.Run(() => KuwoClientControls.Invoke(command, expected, linked.Token), linked.Token);
                if (sent) ForceRefreshNow();
                return sent;
            }
            finally { _access.Release(); }
        }
    }

    public Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= Poll;
        _stop.Cancel();
        _stop.Dispose();
    }
}
