namespace AFMediaBar.Classes.Services;

/// <summary>
/// Serializes audio mutations. A caller timing out must not release the native command's slot early:
/// COM can keep running after its UI wait is cancelled. Queued stale/cancelled intents never reach the API.
/// </summary>
public sealed class PanelAudioCommandQueue
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<bool> RunAsync(Func<Task<bool>> action, Func<bool> isCurrent, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!isCurrent())
                return false;
            return await action();
        }
        finally { _gate.Release(); }
    }
}
