using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Interop;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>仅读取 MusicBee IPC 插件公开的当前录音。 / Reads the active recording from the optional MusicBee IPC plugin.</summary>
internal static class MusicBeeCurrentFile
{
    // MusicBeeIPCSDK v2, get_file_url and unpack_s. This interface is separate from SMTC.
    private const string WindowTitle = "MusicBee IPC Interface";
    private const int GetFileUrl = 140, FreeResult = 900;
    private static readonly Encoding Utf16 = new UnicodeEncoding(false, false, true);

    internal static string? Read()
    {
        var hwnd = NativeMethods.FindWindowEx(0, 0, null, WindowTitle);
        if (hwnd == 0 || NativeMethods.FindWindowEx(0, hwnd, null, WindowTitle) != 0 ||
            NativeMethods.GetWindowThreadProcessId(hwnd, out int pid) == 0 || pid <= 0) return null;
        using var process = Process.GetProcessById(pid);
        if (!process.ProcessName.Equals("MusicBee", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Send(hwnd, GetFileUrl, 0, out nint result) || result == 0) return null;
        try
        {
            // The low word selects the shared map, the high word is a byte offset.
            var handle = unchecked((uint)result);
            using var map = MemoryMappedFile.OpenExisting($"mbipc_mmf_{handle & 0xffff}", MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            return DecodePath(view, handle >> 16);
        }
        finally
        {
            Send(hwnd, FreeResult, result, out _);
        }
    }

    internal static string? DecodePath(MemoryMappedViewAccessor view, long offset)
    {
        if (offset < 0 || offset > view.Capacity - 12) return null;
        long capacity = view.ReadInt64(offset);
        int length = view.ReadInt32(offset + 8);
        if (length is <= 0 or > 65534 || length % 2 != 0 || length + 4 > capacity ||
            length > view.Capacity - offset - 12) return null;
        byte[] data = new byte[length];
        if (view.ReadArray(offset + 12, data, 0, length) != length) return null;
        try { return Utf16.GetString(data); }
        catch (DecoderFallbackException) { return null; }
    }

    internal static bool IsLocalRecording(string path) =>
        MusicPlayer2ClientControls.IsAudioPath(path) && IsSafeLocalFile(path);

    internal static bool IsSafeLocalFile(string path) => IsSafeLocalPath(path, directory: false);

    internal static bool IsSafeLocalPath(string path, bool directory)
    {
        if (path.Length is < 4 or > 32767 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] != '\\' || path.AsSpan(2).ContainsAny(":/\0") ||
            new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
        foreach (string part in path[3..].Split('\\'))
        {
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "AUX" or "CON" or "NUL" or "PRN" or "CONIN$" or "CONOUT$" ||
                stem is ['C', 'O', 'M', >= '0' and <= '9'] or ['L', 'P', 'T', >= '0' and <= '9']) return false;
        }
        // A local drive can host junctions to network shares. Check parents before the file.
        int end = 3;
        while ((end = path.IndexOf('\\', end)) >= 0)
        {
            if (File.GetAttributes(path[..end]).HasFlag(FileAttributes.ReparsePoint)) return false;
            end++;
        }
        var attributes = File.GetAttributes(path);
        return attributes.HasFlag(FileAttributes.Directory) == directory &&
            (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) == 0;
    }

    private static bool Send(nint window, int command, nint arg, out nint result) =>
        SendMessageTimeoutW(window, 0x400, command, arg, 0x2 | 0x20, 120, out result) != 0;

    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nint word, nint param,
        uint flags, uint timeout, out nint result);
}
