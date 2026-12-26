using System.Diagnostics;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 采样系统内存、CPU、GPU 与当前进程内存，并复用跨周期计数器状态。
/// Samples system and process metrics while reusing counters across sampling intervals.
/// </summary>
public sealed class SystemMetricsService : IDisposable
{
    private readonly Process _currentProcess = Process.GetCurrentProcess();
    private ulong _previousIdle;
    private ulong _previousKernel;
    private ulong _previousUser;
    private bool _hasPreviousCpuSample;
    private GpuUsageSampler? _gpuUsageSampler;
    private long _retryGpuAt;

    public SystemMetricsSnapshot Sample(bool includeGpu = true)
    {
        var systemMemoryPercent = ReadSystemMemoryPercent();
        var systemCpuPercent = ReadSystemCpuPercent();
        var systemGpuPercent = ReadSystemGpuPercent(includeGpu);
        _currentProcess.Refresh();
        var processMemoryMegabytes = (long)Math.Round(
            _currentProcess.WorkingSet64 / 1024d / 1024d);

        return new SystemMetricsSnapshot(
            systemMemoryPercent,
            systemCpuPercent,
            systemGpuPercent,
            processMemoryMegabytes);
    }

    private int? ResetCpuSample()
    {
        _hasPreviousCpuSample = false;
        return null;
    }

    private int? ReadSystemGpuPercent(bool includeGpu)
    {
        if (!includeGpu)
        {
            // PDH 查询持有原生句柄和非托管缓冲区，禁用 GPU 指标时立即释放。
            // PDH owns native handles and buffers; release them as soon as GPU metrics stop.
            _gpuUsageSampler?.Dispose();
            _gpuUsageSampler = null;
            return null;
        }

        if (Environment.TickCount64 < _retryGpuAt) return null;
        _gpuUsageSampler ??= new GpuUsageSampler();
        var sample = _gpuUsageSampler.Sample();
        if (_gpuUsageSampler.Failed)
        {
            ReleaseGpu();
            _retryGpuAt = Environment.TickCount64 + 3000;
        }
        return sample;
    }

    /// <summary>在没有消费者请求 GPU 时立即释放 PDH 查询。 / Releases the PDH GPU query when no consumer requests it.</summary>
    public void ReleaseGpu()
    {
        _gpuUsageSampler?.Dispose();
        _gpuUsageSampler = null;
    }

    private static int ReadSystemMemoryPercent()
    {
        var status = NativeMethods.MemoryStatusEx.Create();
        if (!NativeMethods.GlobalMemoryStatusEx(ref status) || status.TotalPhysical == 0)
        {
            return 0;
        }

        var used = status.TotalPhysical - status.AvailablePhysical;
        return (int)Math.Clamp(Math.Round(used * 100d / status.TotalPhysical), 0, 100);
    }

    private int? ReadSystemCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return null;
        }

        var currentIdle = idle.ToUInt64();
        var currentKernel = kernel.ToUInt64();
        var currentUser = user.ToUInt64();

        if (!_hasPreviousCpuSample || currentIdle < _previousIdle || currentKernel < _previousKernel || currentUser < _previousUser)
        {
            _previousIdle = currentIdle;
            _previousKernel = currentKernel;
            _previousUser = currentUser;
            _hasPreviousCpuSample = true;
            return null;
        }

        var idleDelta = currentIdle - _previousIdle;
        var kernelDelta = currentKernel - _previousKernel;
        var userDelta = currentUser - _previousUser;
        var totalDelta = kernelDelta + userDelta;

        _previousIdle = currentIdle;
        _previousKernel = currentKernel;
        _previousUser = currentUser;

        return CpuPercent(totalDelta, idleDelta);
    }

    internal static int CpuPercent(ulong totalDelta, ulong idleDelta)
    {
        if (totalDelta <= idleDelta)
        {
            return 0;
        }

        return (int)Math.Clamp(Math.Round((totalDelta - idleDelta) * 100d / totalDelta), 0, 100);
    }

    public void Dispose()
    {
        ReleaseGpu();
        _currentProcess.Dispose();
    }

    internal sealed class GpuUsageSampler : IDisposable
    {
        private const string CounterPath = @"\GPU Engine(*)\Utilization Percentage";
        private const ulong FnvOffsetBasis = 14695981039346656037UL;
        private const ulong FnvPrime = 1099511628211UL;
        private static readonly int ItemSize =
            Marshal.SizeOf<NativeMethods.PdhFmtCounterValueItem>();

        private readonly Dictionary<EngineKey, double> _engineTotals = [];
        private nint _query;
        private nint _counter;
        private nint _buffer;
        private uint _bufferCapacity;
        private bool _hasBaseline;
        internal bool Failed { get; private set; }

        private int? Fail()
        {
            Failed = true;
            return null;
        }

        internal GpuUsageSampler()
        {
            if (NativeMethods.PdhOpenQuery(null, nint.Zero, out _query) !=
                NativeMethods.ErrorSuccess)
            {
                _query = nint.Zero;
                return;
            }

            if (NativeMethods.PdhAddEnglishCounter(
                    _query,
                    CounterPath,
                    nint.Zero,
                    out _counter) == NativeMethods.ErrorSuccess)
            {
                return;
            }

            _ = NativeMethods.PdhCloseQuery(_query);
            _query = nint.Zero;
            _counter = nint.Zero;
        }

        internal int? Sample()
        {
            if (_query == nint.Zero ||
                NativeMethods.PdhCollectQueryData(_query) != NativeMethods.ErrorSuccess)
            {
                return Fail();
            }

            if (!_hasBaseline)
            {
                _hasBaseline = true;
                return null;
            }

            uint bufferSize = 0;
            uint itemCount = 0;
            var status = NativeMethods.PdhGetFormattedCounterArray(
                _counter,
                NativeMethods.PdhFmtDouble,
                ref bufferSize,
                ref itemCount,
                nint.Zero);
            if (status != NativeMethods.PdhMoreData || bufferSize is 0 or > 64 * 1024 * 1024 || itemCount == 0)
            {
                return Fail();
            }

            EnsureBufferCapacity(bufferSize);
            bufferSize = _bufferCapacity;
            status = NativeMethods.PdhGetFormattedCounterArray(
                _counter,
                NativeMethods.PdhFmtDouble,
                ref bufferSize,
                ref itemCount,
                _buffer);
            if (status != NativeMethods.ErrorSuccess || bufferSize > _bufferCapacity || itemCount > bufferSize / ItemSize)
            {
                return Fail();
            }

            _engineTotals.Clear();
            var count = checked((int)itemCount);
            for (var index = 0; index < count; index++)
            {
                var itemPointer = IntPtr.Add(_buffer, checked(index * ItemSize));
                var item = Marshal.PtrToStructure<NativeMethods.PdhFmtCounterValueItem>(
                    itemPointer);
                if (item.Value.Status is not NativeMethods.PdhStatusValidData and
                    not NativeMethods.PdhStatusNewData)
                {
                    continue;
                }

                if (!double.IsFinite(item.Value.DoubleValue) ||
                    !TryGetEngineKey(_buffer, bufferSize, checked(count * ItemSize), item.Name, out var key)) continue;
                _engineTotals.TryGetValue(key, out var total);
                _engineTotals[key] = total + Math.Max(0, item.Value.DoubleValue);
            }

            if (_engineTotals.Count == 0)
            {
                return null;
            }

            var busiestEngine = _engineTotals.Values.Max();
            return (int)Math.Clamp(Math.Round(busiestEngine), 0, 100);
        }

        private void EnsureBufferCapacity(uint requiredCapacity)
        {
            if (_buffer != nint.Zero && _bufferCapacity >= requiredCapacity)
            {
                return;
            }

            var next = Marshal.AllocHGlobal(checked((int)requiredCapacity));
            if (_buffer != nint.Zero) Marshal.FreeHGlobal(_buffer);
            _buffer = next;
            _bufferCapacity = requiredCapacity;
        }

        internal static unsafe bool TryGetEngineKey(nint buffer, uint bytes, int dataStart, nint name, out EngineKey key)
        {
            key = default;
            var offset = (nuint)name - (nuint)buffer;
            if (buffer == 0 || name == 0 || (offset & 1) != 0 || offset < (nuint)dataStart || offset >= bytes) return false;
            var text = new ReadOnlySpan<char>((void*)name, (int)((bytes - offset) / sizeof(char)));
            var end = text.IndexOf('\0');
            if (end <= 0) return false;
            text = text[..end];
            int luid = text.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            if (luid >= 0) text = text[luid..];
            var hash = FnvOffsetBasis;
            foreach (var ch in text)
                hash = unchecked((hash ^ char.ToLowerInvariant(ch)) * FnvPrime);
            key = new EngineKey(hash, text.Length);
            return true;
        }

        public void Dispose()
        {
            if (_buffer != nint.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = nint.Zero;
                _bufferCapacity = 0;
            }

            if (_query != nint.Zero)
            {
                _ = NativeMethods.PdhCloseQuery(_query);
                _query = nint.Zero;
                _counter = nint.Zero;
            }
        }

        internal readonly record struct EngineKey(ulong Hash, int Length);
    }
}
