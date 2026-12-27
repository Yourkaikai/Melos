using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>Stores recordings within the lyric memory budget and briefly suppresses repeated misses.</summary>
internal sealed class LyricsCache(TimeProvider? clock = null)
{
    internal const int MaxEntryCapacity = 12;
    internal static readonly TimeSpan MissRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxMissRetryDelay = TimeSpan.FromMinutes(2);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private LruCache<string, Entry>? _entries;
    private Entry? _activeMiss;
    private TimeSpan _retryDelay = MissRetryDelay;
    private IReadOnlyList<SongLyricsChoice> _observedChoices = SettingsManager.Current.SongLyricsChoices;

    // The displayed lyrics can come from a temporary choice even when the
    // original automatic entry remains valid. Waking and eviction are separate.
    internal bool ConsumeChoiceChange(LyricsRequest? request)
    {
        var current = SettingsManager.Current.SongLyricsChoices;
        var previous = Interlocked.Exchange(ref _observedChoices, current);
        return request is not null && !ReferenceEquals(previous, current) &&
            SongLyricsChoice.Changed(SongLyricsChoice.Match(previous, request), SongLyricsChoice.Match(current, request));
    }

    internal bool ConsumeChoiceChangeFor(MediaSnapshot? track) => ConsumeChoiceChange(
        track is { IsConnected: true } ? SongLyricsChoice.Request(track) : null);

    // Capture preferences at lookup start, not completion. A user can pick another
    // row while an earlier automatic lookup is still in flight.
    internal sealed class Binding(LyricsRequest request)
    {
        private IReadOnlyList<SongLyricsChoice> _records = SettingsManager.Current.SongLyricsChoices;
        private SongLyricsChoice? _selected;
        private SongLyricsChoice? _original;
        private bool _resolved;

        internal bool Changed(out SongLyricsChoice? replacement)
        {
            var current = SettingsManager.Current.SongLyricsChoices;
            if (!ReferenceEquals(_records, current))
            {
                if (!_resolved) _original = SongLyricsChoice.Match(_records, request);
                _resolved = true;
                _selected = SongLyricsChoice.Match(current, request);
                _records = current;
            }
            // An overlay-only match lacks recording-length evidence. The provider must
            // recheck its entry ID before this cache can serve the new preference.
            replacement = request.DurationSeconds is > 0 and < 86400 ||
                request.ChoiceDurationSeconds is > 0 and < 86400 || !string.IsNullOrEmpty(request.NetEaseSongId)
                ? _selected : null;
            return SongLyricsChoice.Changed(_original, _selected);
        }
    }

    private sealed record Entry(LyricsResult? Result, long StoredAt, Binding? Selection);

    internal int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries?.Count ?? 0;
            }
        }
    }

    public bool TryGetValue(string key, out LyricsResult? result)
    {
        lock (_gate)
        {
            Entry? entry = null;
            _entries?.TryGetValue(key, out entry);
            if (entry?.Selection is { } binding && binding.Changed(out var selected))
            {
                if (selected is not null && selected.TryGetApplied(out result) && result?.TimingKey == selected.Entry)
                    return true;
                // An expired choice or explicit restore invalidates this key only.
                _entries?.Remove(key);
                entry = null;
            }
            // Only uninterrupted playback of the same recording earns a longer pause.
            // Once another key is selected, even a return to this song uses the normal delay.
            if (!ReferenceEquals(entry, _activeMiss))
                _activeMiss = null;
            result = entry?.Result;
            return result is not null || (entry is not null &&
                _clock.GetElapsedTime(entry.StoredAt) < (_activeMiss is null ? MissRetryDelay : _retryDelay));
        }
    }

    public void Set(string key, LyricsResult? result, Binding? selection = null)
    {
        lock (_gate)
        {
            _entries ??= new LruCache<string, Entry>(
                MaxEntryCapacity,
                static item => LyricsCacheBudgetPolicy.EstimateBytes(item.Result?.Document),
                LyricsCacheBudgetPolicy.DefaultBudgetBytes);
            var entry = new Entry(result, _clock.GetTimestamp(), selection);
            // Keep the first retry at 30s. Back off to 60s and 120s only for consecutive
            // failed lookups, never for a stale entry left over from a previous session.
            var nextDelay = MissRetryDelay;
            if (result is null && _activeMiss is not null &&
                _entries.TryGetValue(key, out var previous) && ReferenceEquals(previous, _activeMiss))
            {
                var elapsed = _clock.GetElapsedTime(_activeMiss.StoredAt, entry.StoredAt);
                if (elapsed < _retryDelay) return; // A duplicate completion is not a retry.
                if (elapsed <= _retryDelay + MissRetryDelay)
                    nextDelay = TimeSpan.FromTicks(Math.Min(_retryDelay.Ticks * 2, MaxMissRetryDelay.Ticks));
            }
            _retryDelay = nextDelay;
            _activeMiss = result is null ? entry : null;
            _entries.Set(key, entry);
        }
    }

    internal void Remove(string key)
    {
        lock (_gate) _entries?.Remove(key);
    }

    public void TrimToCount(int maxEntries)
    {
        lock (_gate)
        {
            if (_entries is null)
            {
                return;
            }

            if (maxEntries <= 0)
            {
                _entries.Clear();
                _entries = null;
                _activeMiss = null;
                return;
            }

            _entries.TrimToCount(maxEntries);
            if (_entries.Count == 0)
            {
                _entries = null;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries?.Clear();
            _entries = null;
            _activeMiss = null;
        }
    }
}
