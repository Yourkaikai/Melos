using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 酷我音乐共享内存（<c>Local\kwplayobject.section</c>）解析得到的实时播放状态与时间线快照。
/// Real-time playback state and timeline snapshot parsed from KuWo Music's shared memory (<c>Local\kwplayobject.section</c>).
/// </summary>
/// <param name="IsPlaying">当前是否处于播放状态（状态码 3 为播放，4 为暂停）。/ Whether playback is currently active (3 = Playing, 4 = Paused).</param>
/// <param name="PositionSeconds">当前播放进度（秒），已钳制在 <c>0..DurationSeconds</c> 范围内。/ Current playback position in seconds, clamped to <c>0..DurationSeconds</c>.</param>
/// <param name="DurationSeconds">已加载音频流总时长（秒）。/ Loaded stream duration in seconds.</param>
/// <param name="PlaybackRate">播放倍速（非法值默认回退为 1.0）。/ Playback rate (defaults to 1.0 when out of range).</param>
internal readonly record struct KuwoSharedPlaybackState(
    bool IsPlaying,
    double PositionSeconds,
    double DurationSeconds,
    double PlaybackRate);

/// <summary>
/// 酷我音乐（<c>kwmusic.exe</c>）只读共享内存（<c>Local\kwplayobject.section</c>）IPC 读取器。
/// 无需提权、无需 <c>PrintWindow</c>，在主窗口最小化或被 <c>VipMusicPageDlg</c> 遮挡禁用时仍可零开销读取实时播放状态、进度、时长与倍速。
/// Read-only IPC reader for KuWo Music's <c>Local\kwplayobject.section</c> shared memory.
/// Requires no elevation and no <c>PrintWindow</c>, reading playback state, position, duration, and rate even while minimized or covered by <c>VipMusicPageDlg</c>.
/// </summary>
internal static class KuwoSharedMemory
{
    internal const string PrimarySectionName = @"Local\kwplayobject.section";
    internal const string FallbackSectionName = "kwplayobject.section";
    internal const string MainWindowClass = "kwmusicmaindlg";
    internal const string ProcessName = "kwmusic";

    internal const int SectionSize = 4096;
    internal const int PlaybackRateOffset = 0x000;
    internal const int DurationMsOffset = 0x658;
    internal const int PlaybackStateOffset = 0x760;
    internal const int PositionMsOffset = 0x764;
    internal const int MinimumBufferLength = PositionMsOffset + sizeof(uint);

    internal const uint StatePlaying = 3;
    internal const uint StatePaused = 4;
    internal const uint MaxDurationMilliseconds = 24u * 3600u * 1000u;

    private const uint FileMapRead = 0x0004;

    /// <summary>
    /// 校验酷我主窗口与进程存活后，只读采样 <c>Local\kwplayobject.section</c> 并解析实时播放状态。
    /// Verifies that the KuWo main window and process are live, then reads and parses <c>Local\kwplayobject.section</c>.
    /// </summary>
    internal static bool TryRead(out KuwoSharedPlaybackState state)
    {
        state = default;
        var window = NativeMethods.FindWindow(MainWindowClass, null);
        if (window == 0 || NativeMethods.GetWindowThreadProcessId(window, out int processId) == 0 || processId <= 0)
        {
            return false;
        }

        if (!IsKuwoProcess(processId))
        {
            return false;
        }

        return TryReadLive(window, processId, out state);
    }

    /// <summary>
    /// 基于已校验的酷我主窗口句柄与进程 ID 只读读取共享内存；读取前后均校验窗口归属，防止进程退出后误信残留内存页。
    /// Reads shared memory for an already-verified KuWo main window and process ID, re-validating window ownership to guard against stale sections after exit.
    /// </summary>
    internal static bool TryReadLive(nint window, int processId, out KuwoSharedPlaybackState state)
    {
        state = default;
        if (window == 0 || processId <= 0 || !IsWindow(window) || !BackgroundPlayerWindow.Owns(window, processId))
        {
            return false;
        }

        nint mapping = OpenFileMappingW(FileMapRead, false, PrimarySectionName);
        if (mapping == 0)
        {
            mapping = OpenFileMappingW(FileMapRead, false, FallbackSectionName);
        }

        if (mapping == 0)
        {
            return false;
        }

        nint view = 0;
        byte[]? rented = null;
        try
        {
            view = MapViewOfFile(mapping, FileMapRead, 0, 0, (nuint)SectionSize);
            if (view == 0)
            {
                return false;
            }

            rented = ArrayPool<byte>.Shared.Rent(SectionSize);
            Marshal.Copy(view, rented, 0, SectionSize);

            if (!IsWindow(window) || !BackgroundPlayerWindow.Owns(window, processId))
            {
                return false;
            }

            return TryParse(rented.AsSpan(0, SectionSize), out state);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }

            if (view != 0)
            {
                UnmapViewOfFile(view);
            }

            CloseHandle(mapping);
        }
    }

    /// <summary>
    /// 从原始共享内存字节缓冲区解析酷我播放状态、进度、时长与倍速（纯函数，便于离线单元测试）。
    /// Parses KuWo playback state, position, duration, and playback rate from a raw shared-memory byte buffer.
    /// </summary>
    internal static bool TryParse(ReadOnlySpan<byte> buffer, out KuwoSharedPlaybackState state)
    {
        state = default;
        if (buffer.Length < MinimumBufferLength)
        {
            return false;
        }

        uint rawState = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(PlaybackStateOffset, sizeof(uint)));
        bool isPlaying;
        if (rawState == StatePlaying)
        {
            isPlaying = true;
        }
        else if (rawState == StatePaused)
        {
            isPlaying = false;
        }
        else
        {
            return false;
        }

        uint durationMs = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(DurationMsOffset, sizeof(uint)));
        if (durationMs > MaxDurationMilliseconds)
        {
            return false;
        }

        uint positionMs = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(PositionMsOffset, sizeof(uint)));
        double durationSeconds = durationMs / 1000d;
        double positionSeconds = durationSeconds > 0
            ? Math.Clamp(positionMs / 1000d, 0d, durationSeconds)
            : 0d;

        float rawRate = BinaryPrimitives.ReadSingleLittleEndian(buffer.Slice(PlaybackRateOffset, sizeof(float)));
        double playbackRate = float.IsFinite(rawRate) && rawRate > 0f && rawRate <= 4f
            ? rawRate
            : 1.0;

        state = new KuwoSharedPlaybackState(isPlaying, positionSeconds, durationSeconds, playbackRate);
        return true;
    }

    private static bool IsKuwoProcess(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited && process.ProcessName.Equals(ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "OpenFileMappingW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint OpenFileMappingW(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint MapViewOfFile(nint fileMappingObject, uint desiredAccess, uint fileOffsetHigh, uint fileOffsetLow, nuint bytesToMap);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnmapViewOfFile(nint baseAddress);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
}
