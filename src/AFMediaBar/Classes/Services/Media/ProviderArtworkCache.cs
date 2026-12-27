using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// Polling providers share one retry policy. A missing image delays only the next lookup
/// for that track. The normal poll drives recovery, without a background retry timer.
/// </summary>
internal sealed class ProviderArtworkCache(TimeProvider? timeProvider = null)
{
    private const int Capacity = 4;
    private static readonly TimeSpan MissCooldown = TimeSpan.FromSeconds(15);
    private readonly record struct Entry(ImageSource? Image, long RecordedAt);

    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<string, long> _pending = new(StringComparer.Ordinal);
    private long _generation;
    private readonly Dictionary<string, CancellationTokenSource> _loads = new(StringComparer.Ordinal);
    private string? _selected;

    internal ImageSource? Select(string key)
    {
        lock (_gate)
        {
            if (_selected is not null && _selected != key && _loads.TryGetValue(_selected, out var previous))
                _ = previous.CancelAsync();
            _selected = key;
            return Get(key);
        }
    }

    internal bool TryBeginLoad(string key, CancellationToken parent, out CancellationToken token)
    {
        lock (_gate)
        {
            token = default;
            if (key != _selected || parent.IsCancellationRequested || !TryBeginLoad(key)) return false;
            var lookup = CancellationTokenSource.CreateLinkedTokenSource(parent);
            token = lookup.Token;
            _loads.Add(key, lookup);
            return true;
        }
    }
    private LruCache<string, Entry>? _entries;

    internal int Count
    {
        get { lock (_gate) return _entries?.Count ?? 0; }
    }

    internal ImageSource? Get(string key)
    {
        lock (_gate)
            return _entries is not null && _entries.TryGetValue(key, out var entry) ? entry.Image : null;
    }

    internal bool TryBeginLoad(string key)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(key) || _pending.ContainsKey(key))
                return false;

            // Recheck under the same lock as Record. Another request may have completed
            // between preparing the snapshot and scheduling its missing artwork.
            if (_entries is not null && _entries.TryGetValue(key, out var entry) &&
                (entry.Image is not null || _clock.GetElapsedTime(entry.RecordedAt) < MissCooldown))
                return false;

            return _pending.TryAdd(key, _generation);
        }
    }

    internal bool Record(string key, ImageSource? image)
    {
        lock (_gate)
        {
            // Keep in-flight requests deduplicated across a prune, but discard their late results.
            if (_pending.TryGetValue(key, out var generation) && generation != _generation)
                return false;

            (_entries ??= new(Capacity)).Set(key, new Entry(image, _clock.GetTimestamp()));
            return true;
        }
    }

    // Always release the request. A cancellation or obsolete track must not create a miss.
    internal void EndLoad(string key)
    {
        lock (_gate)
        {
            _pending.Remove(key);
            if (_loads.Remove(key, out var lookup)) lookup.Dispose();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _generation++;
            _selected = null;
            foreach (var lookup in _loads.Values) _ = lookup.CancelAsync();
            _entries = null;
        }
    }

    internal void TrimToActive(string activeKey)
    {
        lock (_gate)
        {
            var previous = _generation++;
            if (_pending.TryGetValue(activeKey, out var generation) && generation == previous)
                _pending[activeKey] = _generation;

            if (_entries is not null && _entries.TryGetValue(activeKey, out _))
                _entries.TrimToCount(1);
            else
                _entries = null;
        }
    }
}

/// <summary>
/// Polls replace the playback sample. Async artwork and lyrics may only enrich the exact sample
/// captured before track validation. Never run the dispatcher or external handlers under this lock.
/// </summary>
internal sealed class ProviderSnapshotState
{
    private readonly object _gate = new();
    private volatile MediaSnapshot? _current;
    private bool _hasReportedAvailability;

    internal MediaSnapshot? Current => _current;

    internal bool TryCommit(MediaSnapshot? snapshot, MediaSnapshot? expected = null)
    {
        lock (_gate)
        {
            if (expected is not null && !ReferenceEquals(_current, expected))
                return false;

            // The first empty report enables SMTC fallback. Further empty polls change nothing.
            if (_hasReportedAvailability && snapshot is null && _current is null)
                return false;

            _hasReportedAvailability = true;
            _current = snapshot;
            return true;
        }
    }
}
