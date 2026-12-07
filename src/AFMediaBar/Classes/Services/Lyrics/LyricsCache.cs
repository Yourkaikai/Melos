using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>Stores recordings within the lyric memory budget and briefly suppresses repeated misses.</summary>
internal sealed class LyricsCache(TimeProvider? clock = null)
{
    internal const int MaxEntryCapacity = 12;
    internal static readonly TimeSpan MissRetryDelay = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private LruCache<string, Entry>? _entries;

    private sealed record Entry(LyricsResult? Result, long StoredAt);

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
        Entry? entry = null;
        lock (_gate)
        {
            _entries?.TryGetValue(key, out entry);
        }

        if (entry is not null &&
            (entry.Result is not null || _clock.GetElapsedTime(entry.StoredAt) < MissRetryDelay))
        {
            result = entry.Result;
            return true;
        }
        result = null;
        return false;
    }

    public void Set(string key, LyricsResult? result)
    {
        var entry = new Entry(result, _clock.GetTimestamp());
        lock (_gate)
        {
            (_entries ??= new LruCache<string, Entry>(
                MaxEntryCapacity,
                static item => LyricsCacheBudgetPolicy.EstimateBytes(item.Result?.Document),
                LyricsCacheBudgetPolicy.DefaultBudgetBytes)).Set(key, entry);
        }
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
        }
    }
}
