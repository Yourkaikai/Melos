using System.Numerics;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 按需合并采样请求。只有采集线程碰设备，发布时仅复制小块数值。
/// Coalesces demand on one device thread. Only small value buffers cross the publication gate.
/// </summary>
internal sealed class AudioCapturePump(Action<int, AudioCapturePump.Frame> sample, Action release, int idleMilliseconds) : IDisposable
{
    // Slots 1..24 are distinct spectrum sizes, e.g. the panel and the capsule can both be visible.
    internal const int Energy = SpectrumComponentSettings.MaximumBandCount + 1;
    internal const int Music = Energy + 1;
    internal const int Kinetic = Music + 1;
    internal const int Melody = Kinetic + 1;

    internal sealed class Frame
    {
        internal readonly float[] Bands = new float[Math.Max(PanelMelodyPolicy.MelodyBandCount, SpectrumComponentSettings.MaximumBandCount)];
        internal MusicBandSample Sample;
        internal long Tick;
        internal bool Available;
    }

    private readonly object _gate = new();
    private readonly Frame?[] _published = new Frame[Melody + 1];
    private Thread? _worker;
    private uint _requests;
    private bool _reset;
    private bool _disposed;

    internal static bool IsFresh(int slot, long ageMs) =>
        ageMs >= 0 && ageMs <= (slot <= SpectrumComponentSettings.MaximumBandCount || slot == Melody ? 280 : 180);

    internal bool Read(int slot, Span<float> bands, out MusicBandSample value)
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                if (_worker is null)
                {
                    _worker = new Thread(Run) { IsBackground = true, Name = "Melos audio capture" };
                    _worker.SetApartmentState(ApartmentState.MTA);
                    _worker.Start();
                }
                if (_requests == 0) Monitor.Pulse(_gate);
                _requests |= 1u << slot;
                if (_published[slot] is { Available: true } frame && IsFresh(slot, Environment.TickCount64 - frame.Tick))
                {
                    frame.Bands.AsSpan(0, bands.Length).CopyTo(bands);
                    value = frame.Sample;
                    return true;
                }
            }
        }
        bands.Clear();
        value = default;
        return false;
    }

    internal void Reset()
    {
        lock (_gate)
        {
            Array.Clear(_published);
            _requests = 0;
            _reset = true;
            Monitor.Pulse(_gate);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Monitor.Pulse(_gate);
        }
        // Do not join a thread that may be inside a driver. Its finally owns COM teardown.
    }

    private void Run()
    {
        var scratch = new Frame();
        bool active = false;
        try
        {
            while (true)
            {
                uint requests;
                bool reset;
                lock (_gate)
                {
                    while (!_disposed && !_reset && _requests == 0)
                    {
                        if (!Monitor.Wait(_gate, active ? idleMilliseconds : Timeout.Infinite) && _requests == 0)
                            _reset = true;
                    }
                    if (_disposed) return;
                    reset = _reset;
                    _reset = false;
                    requests = _requests;
                    _requests = 0;
                    if (reset) Array.Clear(_published);
                }
                if (reset && active)
                {
                    release();
                    active = false;
                }
                while (requests != 0)
                {
                    int slot = BitOperations.TrailingZeroCount(requests);
                    requests &= requests - 1;
                    active = true;
                    scratch.Tick = Environment.TickCount64;
                    scratch.Sample = default;
                    scratch.Available = false;
                    sample(slot, scratch);
                    lock (_gate)
                    {
                        if (_disposed) return;
                        if (_reset) break;
                        var previous = _published[slot];
                        _published[slot] = scratch;
                        scratch = previous ?? new Frame();
                    }
                }
            }
        }
        finally
        {
            if (active) release();
        }
    }
}
