using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Audio;

internal enum AudioReadPart { Devices, Volume }

internal static class AudioRefresh
{
    // Start both reads immediately. Each result returns to the caller's UI context
    // independently, including when the other driver call never completes.
    internal static Task<T> Observe<T>(Task<T> task)
    {
        // A timeout only cancels the wait, not native work that is already in flight.
        _ = task.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    internal static Task RunAsync<T>(Func<Task<IReadOnlyList<AudioDeviceOption>>> devices,
        Func<CancellationToken, T> volume, Action<IReadOnlyList<AudioDeviceOption>> applyDevices,
        Action<T> applyVolume, Action<AudioReadPart> failed, CancellationToken lifetime = default,
        TimeSpan? limit = null)
    {
        return Task.WhenAll(ReadAsync(AudioReadPart.Devices, _ => devices(), applyDevices),
            ReadAsync(AudioReadPart.Volume, token => Task.Run(() => volume(token), token), applyVolume));

        async Task ReadAsync<TResult>(AudioReadPart part, Func<CancellationToken, Task<TResult>> read, Action<TResult> apply)
        {
            if (lifetime.IsCancellationRequested) return;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            deadline.CancelAfter(limit ?? TimeSpan.FromSeconds(3));
            TResult result;
            try
            {
                result = await Observe(read(deadline.Token)).WaitAsync(deadline.Token);
            }
            catch (Exception ex)
            {
                if (lifetime.IsCancellationRequested) return;
                var reason = ex is TimeoutException or OperationCanceledException ? "timeout" : "unavailable";
                AppLogService.Current?.Warn("Audio", $"read.{part}.{reason}");
                failed(part);
                return;
            }
            if (!lifetime.IsCancellationRequested) apply(result);
        }
    }
}
