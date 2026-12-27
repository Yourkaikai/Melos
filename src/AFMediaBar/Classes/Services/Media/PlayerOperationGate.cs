namespace AFMediaBar.Classes.Services;

/// <summary>
/// 每个播放器单独串行。超时只释放调用者，已进入原生代码的操作真正结束才交还该播放器的执行权。
/// Serialize per player. A deadline releases the caller, never a worker still inside native code.
/// </summary>
internal sealed class PlayerOperationGate
{
    private sealed class Lane
    {
        internal readonly SemaphoreSlim Access = new(1, 1);
        internal int Users;
    }

    private readonly Dictionary<string, Lane> _lanes = new(StringComparer.OrdinalIgnoreCase);

    internal async Task<T> RunAsync<T>(string source, Func<CancellationToken, Task<T>> operation,
        TimeSpan budget, CancellationToken cancellation = default, bool queue = false)
    {
        if (cancellation.IsCancellationRequested) return default!;
        Lane lane;
        lock (_lanes)
        {
            if (!_lanes.TryGetValue(source, out lane!)) _lanes.Add(source, lane = new());
            else if (!queue) return default!;
            lane.Users++;
        }

        var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(budget);
        var token = limit.Token;
        try
        {
            return await MediaSessionGuard.ObserveUntilAsync(OwnAsync(), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return default!; }

        async Task<T> OwnAsync()
        {
            // Preserve the caller's context for UI state. RPC work explicitly uses Task.Run.
            try
            {
                await lane.Access.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var value = await operation(token).ConfigureAwait(false);
                    return token.IsCancellationRequested ? default! : value;
                }
                finally { lane.Access.Release(); }
            }
            finally
            {
                limit.Dispose();
                lock (_lanes)
                {
                    if (--lane.Users == 0)
                    {
                        _lanes.Remove(source);
                        lane.Access.Dispose();
                    }
                }
            }
        }
    }
}
