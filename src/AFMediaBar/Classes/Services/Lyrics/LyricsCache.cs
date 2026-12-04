using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>Stores recordings within the lyric memory budget and briefly suppresses repeated misses.</summary>
internal sealed class LyricsCache(TimeProvider? clock = null)
{
    internal static readonly TimeSpan MissRetryDelay = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly LruCache<string, Entry> _entries = new(64,
        entry => LyricsCacheBudgetPolicy.EstimateBytes(entry.Result?.Document),
        LyricsCacheBudgetPolicy.DefaultBudgetBytes);

    private sealed record Entry(LyricsResult? Result, long StoredAt);

    public bool TryGetValue(string key, out LyricsResult? result)
    {
        if (_entries.TryGetValue(key, out var entry) && entry is not null &&
            (entry.Result is not null || _clock.GetElapsedTime(entry.StoredAt) < MissRetryDelay))
        {
            result = entry.Result;
            return true;
        }
        result = null;
        return false;
    }

    public void Set(string key, LyricsResult? result) =>
        _entries.Set(key, new Entry(result, _clock.GetTimestamp()));

    public void Clear() => _entries.Clear();
}
