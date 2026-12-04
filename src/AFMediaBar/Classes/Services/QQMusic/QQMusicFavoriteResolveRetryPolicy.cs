namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 红心曲目识别的重试节奏。QQ 搜索接口会偶发返回空列表（风控/限流/瞬断），若把一次空结果当成
/// 「曲库没有这首歌」并锁死去重键，红心会整首歌发灰——即使下一秒再搜就能 Perfect 命中。
/// Retry cadence for heart track resolution. The QQ search endpoint occasionally returns an empty list (risk control,
/// rate limits, blips); treating one empty reply as "not in the catalog" and locking the dedup key greys the heart for
/// the whole track — even when the next search would hit Perfect a second later.
/// </summary>
public static class QQMusicFavoriteResolveRetryPolicy
{
    /// <summary>同一次评估内、发布 NoMatch 前的最大搜索次数（含首次）。/ Max searches inside one evaluation before publishing NoMatch (including the first).</summary>
    public const int ImmediateAttemptCount = 3;

    /// <summary>同一去重键上，NoMatch 之后允许再开一轮评估的次数。/ How many fresh evaluations a single dedup key may get after NoMatch.</summary>
    public const int DeferredRetryCount = 2;

    /// <summary>立即重试之间的间隔。/ Delay between immediate retries.</summary>
    public static readonly TimeSpan ImmediateRetryDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>发布 NoMatch 后，清键再搜之前的等待。/ Wait after NoMatch before clearing the key and searching again.</summary>
    public static readonly TimeSpan DeferredRetryDelay = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 是否还应在本次评估内再搜一次：已用次数 &lt; <see cref="ImmediateAttemptCount"/>。
    /// Whether another search should run inside this evaluation: attempts so far &lt; <see cref="ImmediateAttemptCount"/>.
    /// </summary>
    public static bool ShouldRetryImmediately(int attemptsSoFar) =>
        attemptsSoFar > 0 && attemptsSoFar < ImmediateAttemptCount;

    /// <summary>
    /// 是否还应在 NoMatch 之后安排延迟再搜：已安排次数 &lt; <see cref="DeferredRetryCount"/>。
    /// Whether a deferred re-resolve should be scheduled after NoMatch: scheduled so far &lt; <see cref="DeferredRetryCount"/>.
    /// </summary>
    public static bool ShouldScheduleDeferredRetry(int deferredRetriesSoFar) =>
        deferredRetriesSoFar >= 0 && deferredRetriesSoFar < DeferredRetryCount;
}
