using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>Reads the Soda desktop player's accessible transport when it has no active system session.</summary>
internal sealed class SodaMusicMediaProvider : IControllableMediaSourceProvider, IMemoryPrunable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly SemaphoreSlim _access = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private MediaSnapshot? _current;
    private SodaClientReading? _previous;
    private DateTimeOffset _lastRead;
    private DateTimeOffset _lastMovement;
    private DateTimeOffset _intentExpires;
    private bool? _intent;
    private bool? _playing;
    private bool _native;
    private bool _disposed;
    private MemoryPruneLevel _pruneLevel;

    public string ProviderKey => "provider:sodamusic";
    public string PrimarySourceId => "SodaMusic.exe";
    public string PruneParticipantName => "soda-source";
    public event Action<IMediaSourceProvider, MediaSnapshot?>? SnapshotChanged;

    public SodaMusicMediaProvider() => _timer.Tick += OnTick;

    public bool CanHandle(string sourceId) =>
        MediaSourceKindPolicy.MatchesSourceId(sourceId, MediaSourceKindPolicy.SodaMusicIdFragments);

    public void UpdateSessionSnapshot(MediaSnapshot snapshot)
    {
        bool native = snapshot.IsConnected && CanHandle(snapshot.SourceId);
        if (native == _native) return;
        _native = native;
        if (native)
        {
            _timer.Stop();
            Clear();
        }
        else Start();
    }

    public void Start() => ForceRefreshNow();

    public void ForceRefreshNow()
    {
        if (_disposed || _native || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
        _timer.Interval = TimeSpan.FromMilliseconds(100);
        _timer.Start();
    }

    public void Prune(MemoryPruneLevel level)
    {
        _pruneLevel = level;
        if (level >= MemoryPruneLevel.DisplayOff) _timer.Stop();
        else ForceRefreshNow();
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || !_access.Wait(0)) return;
        try
        {
            var token = _lifetime.Token;
            bool allowed = MediaSourceFilterPolicy.IsAllowed(PrimarySourceId, SettingsManager.Current.SmtcSourceFilter);
            var read = allowed
                ? await Task.Run(() => SodaClientControls.Read(token), token)
                : null;
            if (_disposed || _native || _pruneLevel >= MemoryPruneLevel.DisplayOff) return;
            var now = DateTimeOffset.UtcNow;
            if (read is not null)
            {
                _lastRead = now;
                Observe(read, now);
            }
            // The client replaces its accessible document when a song changes. Keep the selected
            // source during that brief gap. Every command still checks the live player's title.
            else if (!allowed || now - _lastRead > TimeSpan.FromSeconds(2)) Clear();
            _timer.Interval = TimeSpan.FromMilliseconds(_current is null ? 3500 : _pruneLevel == MemoryPruneLevel.Idle ? 1700 : 500);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (ObjectDisposedException) when (_disposed) { }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("SodaSource", $"Poll failed: {ex.GetType().Name}");
            if (!_disposed) _timer.Interval = TimeSpan.FromMilliseconds(3500);
        }
        finally { _access.Release(); }
    }

    private void Observe(SodaClientReading read, DateTimeOffset now)
    {
        var previous = _previous;
        bool sameTrack = previous?.Title == read.Title && previous?.Artist == read.Artist;
        if (!sameTrack)
        {
            _lastMovement = now;
            _playing = null;
            _intent = null;
        }
        else if (read.IsPlaying is null)
        {
            // Some layouts expose a whole-second clock, others only the accessible progress bar.
            double? advance = read.Position - previous!.Position ?? read.ProgressFraction - previous.ProgressFraction;
            if (advance > 0)
            {
                _lastMovement = now;
                _playing = true;
            }
            else if (advance is not null && now - _lastMovement > TimeSpan.FromSeconds(1.7))
            {
                _playing = false;
            }
        }

        if (read.IsPlaying is { } actual) _playing = actual;
        if (now >= _intentExpires || read.IsPlaying.HasValue) _intent = null;
        var playing = _intent ?? _playing;
        _previous = read;
        var snapshot = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = playing == true, CanPlayPause = playing.HasValue,
            CanSkipNext = true, CanSkipPrevious = true,
            Title = read.Title, Artist = read.Artist, SourceId = PrimarySourceId,
            SourceName = Translations.Get("Service.MediaSource.SodaMusic"),
            Position = read.Position ?? 0, Duration = read.Duration ?? 0,
            TimelineUpdatedAt = now
        };
        if (_current is not null && (_current with { TimelineUpdatedAt = now }) == snapshot) return;
        _current = snapshot;
        SnapshotChanged?.Invoke(this, snapshot);
    }

    public async Task<bool> TryExecuteCommandAsync(MediaTransportCommand command, CancellationToken cancellationToken = default)
    {
        if (_disposed) return false;
        if (!_timer.Dispatcher.CheckAccess())
            return await _timer.Dispatcher.InvokeAsync(() => TryExecuteCommandAsync(command, cancellationToken)).Task.Unwrap();
        var target = _current;
        if (_disposed || _native || target is null) return false;
        await _access.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || _native || _current?.Title != target.Title || _current.Artist != target.Artist) return false;
            bool? wanted = command switch
            {
                MediaTransportCommand.Play => true,
                MediaTransportCommand.Pause => false,
                MediaTransportCommand.TogglePlayPause => !(_intent ?? _playing),
                _ => null
            };
            if (command is MediaTransportCommand.Play or MediaTransportCommand.Pause)
            {
                var known = _intent ?? _playing;
                if (known is null) return false;
                if (known == wanted) return true;
            }
            CancellationTokenSource linked;
            try { linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token); }
            catch (ObjectDisposedException) when (_disposed) { return false; }
            using (linked)
            {
                var sent = await Task.Run(() => SodaClientControls.Invoke(command, target.Title, linked.Token), linked.Token);
                if (!sent || _disposed || _native) return false;
            }
            if (wanted.HasValue)
            {
                _intent = wanted;
                _intentExpires = DateTimeOffset.UtcNow.AddSeconds(1.7);
            }
            ForceRefreshNow();
            return true;
        }
        finally { _access.Release(); }
    }

    public Task<bool> TrySeekAsync(MediaSnapshot snapshot, double positionSeconds, Func<bool>? stillSelected = null,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    private void Clear()
    {
        _previous = null;
        _intent = null;
        _playing = null;
        if (_current is null) return;
        _current = null;
        SnapshotChanged?.Invoke(this, null);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
