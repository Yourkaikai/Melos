using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AFMediaBar.Classes.Services.Updates;

// Pin each ancestor against rename and deletion, from volume root to package folder.
// A file-only lease cannot prevent replacement of a parent junction.
internal sealed class InstallerPathGuard : IDisposable
{
    private readonly List<SafeFileHandle> _directories = [];

    internal static InstallerPathGuard PinParents(string path)
    {
        var result = new InstallerPathGuard();
        try
        {
            var parents = new Stack<DirectoryInfo>();
            for (var d = new FileInfo(path).Directory; d?.Parent != null; d = d.Parent)
                parents.Push(d);
            foreach (var d in parents)
            {
                var handle = CreateFileW(d.FullName, 1, FileShare.ReadWrite, 0, FileMode.Open, 0x02200000, 0);
                result._directories.Add(handle);
                if (handle.IsInvalid || File.GetAttributes(d.FullName).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Installer folder cannot be pinned.");
            }
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Linked installer is not accepted.");
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    public void Dispose()
    {
        foreach (var directory in _directories) directory.Dispose();
    }
}
