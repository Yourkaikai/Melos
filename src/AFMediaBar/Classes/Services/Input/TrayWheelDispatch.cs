using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Settings;
using System.Diagnostics;

namespace AFMediaBar.Classes.Services;

// Only a cold cache needs a worker. A press that might be a chord can wait for its
// own hit test, never for a later scroll or a Shell call past the original deadline.
internal sealed class TrayWheelDispatch(TrayIconBoundsCache bounds, Func<bool> readShift,
    Action<Action> post, Action<TrayWheelEventArgs> publish)
{
    private const int LifetimeMs = 120;
    private sealed record Binding(GlobalInteractionSettings Settings, Func<AudioInteractionService.VolumeContext> ReadContext);
    private readonly record struct Sample(int X, int Y, int Delta, bool Shift, long Left, long Right,
        AudioInteractionService.VolumeContext Context, Binding Binding, long Version, long Deadline);

    private sealed class Batch(long version, long deadline)
    {
        internal readonly long Version = version;
        internal readonly long Deadline = deadline;
        internal readonly Sample[] Items = new Sample[32];
        internal int Count;
        internal TaskCompletionSource? Click;
    }

    private readonly object _gate = new();
    private volatile Batch? _pending;
    private volatile Binding? _binding;

    internal void Configure(GlobalInteractionSettings settings, Func<AudioInteractionService.VolumeContext> readContext) =>
        _binding = new(settings, readContext);

    internal void Observe(int x, int y, int delta, long left, long right)
    {
        var binding = _binding;
        if (binding is null || delta == 0) return;
        bool cached = bounds.TryGetCached(out var area, out long version);
        if (cached ? area?.Contains(x, y) != true : _pending is null && bounds.ReadBlocked) return;
        long now = Environment.TickCount64;
        if (_pending is { } active && (now >= active.Deadline || active.Count >= active.Items.Length)) return;
        bool shift = readShift();
        var settings = binding.Settings;
        bool chord = GlobalWheelGesturePolicy.IsChordHeld(settings, shift, (left & 1) != 0, (right & 1) != 0);
        if ((chord ? settings.TrayChordWheelAction : settings.TrayPrimaryWheelAction) == TrayWheelBehavior.Disabled) return;
        var sample = new Sample(x, y, delta, shift, left, right, binding.ReadContext(), binding, version, now + LifetimeMs);
        if (cached && _pending is null)
        {
            PostHit(sample);
            return;
        }
        if (!Monitor.TryEnter(_gate)) return;
        Batch next;
        try
        {
            if (_pending is { } batch)
            {
                if (batch.Version == version && now < batch.Deadline && batch.Count < batch.Items.Length)
                    batch.Items[batch.Count++] = sample;
                return;
            }
            next = new Batch(version, sample.Deadline);
            next.Items[next.Count++] = sample;
            _pending = next;
        }
        finally { Monitor.Exit(_gate); }
        _ = ResolveAsync(next);
    }

    private void PostHit(Sample sample) => post(() => Deliver(sample));

    private void Deliver(Sample sample)
    {
        if (!ReferenceEquals(_binding, sample.Binding) || !bounds.IsCurrent(sample.Version) ||
            Environment.TickCount64 >= sample.Deadline) return;
        publish(new TrayWheelEventArgs(sample.Delta, sample.Shift, (sample.Left & 1) != 0, (sample.Right & 1) != 0)
        {
            LeftPressId = sample.Left >> 1,
            RightPressId = sample.Right >> 1,
            VolumeContext = sample.Context
        });
    }

    private async Task ResolveAsync(Batch batch)
    {
        try
        {
            if (await bounds.ReadAsync(batch.Version, batch.Deadline).ConfigureAwait(false) is { } area)
            {
                lock (_gate)
                {
                    if (_pending != batch) return;
                    int i = 0;
                    while (i < batch.Count && !area.Contains(batch.Items[i].X, batch.Items[i].Y)) i++;
                    if (i == batch.Count)
                    {
                        Finish(batch, null);
                        return;
                    }
                }
                post(() => Finish(batch, area));
                return;
            }
        }
        catch (Exception ex) { Debug.WriteLine($"[Tray wheel] Bounds unavailable: {ex.Message}"); }
        Finish(batch, null);
    }

    private void Finish(Batch batch, TrayIconBounds? area)
    {
        lock (_gate)
        {
            if (_pending != batch) return;
            _pending = null;
        }
        try
        {
            if (area is not { } hit || Environment.TickCount64 >= batch.Deadline) return;
            for (int i = 0; i < batch.Count; i++)
            {
                var item = batch.Items[i];
                if (hit.Contains(item.X, item.Y)) Deliver(item);
            }
        }
        finally { batch.Click?.TrySetResult(); }
    }

    internal async Task WaitForPressAsync(long press, bool left)
    {
        if (press == 0 || _pending is null) return;
        Task? task = null;
        Batch? waiting = null;
        long remaining;
        lock (_gate)
        {
            if (_pending is not { } batch || (remaining = batch.Deadline - Environment.TickCount64) <= 0) return;
            for (int i = 0; i < batch.Count; i++)
            {
                var item = batch.Items[i];
                if (!ReferenceEquals(item.Binding, _binding) || !bounds.IsCurrent(item.Version) ||
                    item.Binding.Settings.Modifier != (left ? InteractionModifier.LeftMouseButton : InteractionModifier.RightMouseButton) ||
                    (left ? item.Left : item.Right) != ((press << 1) | 1)) continue;
                waiting = batch;
                task = (batch.Click ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
                break;
            }
        }
        if (task is null) return;
        try { await task.WaitAsync(TimeSpan.FromMilliseconds(remaining)).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            // WaitAsync may report timeout just before TickCount64 reaches the deadline.
            bounds.Expire(waiting!.Version, waiting.Deadline);
            Finish(waiting, null);
        }
    }

    internal void Stop()
    {
        _binding = null;
        if (_pending is { } batch) Finish(batch, null);
    }
}
