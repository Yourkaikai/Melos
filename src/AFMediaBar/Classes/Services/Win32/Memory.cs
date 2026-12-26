// Modified from https://github.com/Kxnrl/NetEase-Cloud-Music-DiscordRPC

using System.Runtime.InteropServices;

namespace AFMediaBar.Classes.Services.Win32;

/// <summary>
/// 读取外部进程内存并执行签名扫描的内部工具。
/// Internal helper for reading external process memory and scanning signatures.
/// </summary>
internal static class Memory
{
    public static bool FindPattern(string pattern, ProcessMemory memory, nint address, int imageSize, out nint pointer)
    {
        pointer = nint.Zero;
        if (!memory.IsValid || imageSize < 64 || memory.ReadInt16(address) != 0x5A4D)
        {
            return false;
        }

        var ntOffset = memory.ReadInt32(address, 0x3C);
        if (ntOffset < 64 || ntOffset > 0x10000 || ntOffset > imageSize - 26)
        {
            return false;
        }

        var ntHeader = address + ntOffset;

        if (memory.ReadInt32(ntHeader) != 0x4550 || (ushort)memory.ReadInt16(ntHeader, 4) != 0x8664)
            return false;

        // IMAGE
        var fileHeader = ntHeader + 4;
        var sections = memory.ReadInt16(ntHeader, 6);
        var sectionSize = memory.ReadInt16(fileHeader, 16);
        if (sections <= 0 || sections > 128 || sectionSize < 2 || ntOffset + 24 + sectionSize + 40 * sections > imageSize)
        {
            return false;
        }

        // OPT HEADER
        var optHeader = fileHeader + 20;
        if (memory.ReadInt16(optHeader) != 0x20B) return false;
        var sectionHeader = optHeader + sectionSize;

        var cursor = sectionHeader;

        var pStart = nint.Zero;
        byte[]? textSection = null;

        for (var i = 0; i < sections; i++)
        {
            var name = memory.ReadInt64(cursor);

            if (name == 0x747865742E)
            {
                var offset = memory.ReadInt32(cursor, 12);
                var size = memory.ReadInt32(cursor, 8);
                if (offset <= 0 || size <= 0 || size > 64 * 1024 * 1024 || offset > imageSize - size)
                {
                    return false;
                }

                pStart = address + offset;
                textSection = memory.ReadBytes(pStart, size);
                break;
            }

            cursor += 40;
        }

        if (textSection is null || textSection.Length == 0)
        {
            return false;
        }

        pointer = FindPattern(pattern, pStart, textSection);

        return pointer != nint.Zero;
    }

    internal static nint FindPattern(string pattern, nint pStart, byte[] memoryBlock)
    {
        if (pattern.Length == 0 || pStart == nint.Zero || memoryBlock.Length == 0)
        {
            return nint.Zero;
        }

        var bytes = ParseSignature(pattern);
        var first = bytes[0];
        var result = nint.Zero;

        var range = memoryBlock.Length - bytes.Length;

        for (var i = 0; i <= range; i++)
        {
            if (first != 0xFFFF)
            {
                i = Array.IndexOf(memoryBlock, (byte)first, i);

                if (i == -1 || i > range)
                {
                    break;
                }
            }

            var found = true;

            for (var j = 1; j < bytes.Length; j++)
            {
                var wildcard = bytes[j] == 0xFFFF;
                var equals = bytes[j] == memoryBlock[i + j];

                if (wildcard || equals)
                {
                    continue;
                }

                found = false;

                break;
            }

            if (!found)
            {
                continue;
            }

            if (result != 0) return 0; // ambiguous after player update
            result = nint.Add(pStart, i);
        }

        return result;
    }

    private static ushort[] ParseSignature(string signature)
    {
        var bytesStr = signature.Split(' ').AsSpan();

        var bytes = new ushort[bytesStr.Length];

        for (var i = 0; i < bytes.Length; i++)
        {
            var str = bytesStr[i];

            if (str.Contains('?'))
            {
                bytes[i] = 0xFFFF;

                continue;
            }

            bytes[i] = Convert.ToByte(str, 16);
        }

        return bytes;
    }
}

/// <summary>
/// 封装进程句柄和基础类型读取操作。
/// Encapsulates a process handle and primitive typed reads.
/// </summary>
internal sealed class ProcessMemory : IDisposable
{
    private readonly object _gate = new();
    private nint _process;
    private bool _disposed;

    public bool IsValid => !_disposed && _process != nint.Zero;

    public ProcessMemory(nint process)
        => _process = process;

    public ProcessMemory(int processId)
        => _process = OpenProcess(0x0010, false, processId);

    ~ProcessMemory() => Dispose(disposing: false);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            var handle = Interlocked.Exchange(ref _process, nint.Zero);
            if (handle != nint.Zero) CloseHandle(handle);
        }
    }

    public byte[] ReadBytes(IntPtr offset, int length)
    {
        if (length <= 0)
        {
            return Array.Empty<byte>();
        }

        var bytes = new byte[length];
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(!IsValid, this);
            if (!ReadProcessMemory(_process, offset, bytes, (nuint)length, out var count) || count != (nuint)length)
                throw new System.IO.IOException("Incomplete player state.");
            GC.KeepAlive(this);
        }
        return bytes;
    }

    public float ReadFloat(IntPtr address, int offset = 0)
        => BitConverter.ToSingle(ReadBytes(IntPtr.Add(address, offset), 4), 0);

    public double ReadDouble(IntPtr address, int offset = 0)
        => BitConverter.ToDouble(ReadBytes(IntPtr.Add(address, offset), 8), 0);

    public long ReadInt64(IntPtr address, int offset = 0)
        => BitConverter.ToInt64(ReadBytes(IntPtr.Add(address, offset), 8), 0);

    public ulong ReadUInt64(IntPtr address, int offset = 0)
        => BitConverter.ToUInt64(ReadBytes(IntPtr.Add(address, offset), 8), 0);

    public short ReadInt16(IntPtr address, int offset = 0)
        => BitConverter.ToInt16(ReadBytes(IntPtr.Add(address, offset), 2), 0);

    public int ReadInt32(IntPtr address, int offset = 0)
        => BitConverter.ToInt32(ReadBytes(IntPtr.Add(address, offset), 4), 0);

    public uint ReadUInt32(IntPtr address, int offset = 0)
        => BitConverter.ToUInt32(ReadBytes(IntPtr.Add(address, offset), 4), 0);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr pHandle, IntPtr address, [Out] byte[] buffer, nuint size, out nuint bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
