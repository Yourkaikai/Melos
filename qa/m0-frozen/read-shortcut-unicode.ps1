Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

public static class MelosUnicodeShortcut
{
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder target, int count, IntPtr unusedData, uint flags);
        [PreserveSig] int GetIDList(out IntPtr ppidl);
        [PreserveSig] int SetIDList(IntPtr pidl);
        [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder description, int count);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int count);
    }

    public sealed class Result
    {
        public string Target { get; set; } = "";
        public string Arguments { get; set; } = "";
        public string WorkingDirectory { get; set; } = "";
    }

    public static Result Read(string file)
    {
        var t = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), true);
        object instance = Activator.CreateInstance(t);
        try
        {
            ((IPersistFile)instance).Load(file, 0); // STGM_READ, never Resolve or Save.
            var link = (IShellLinkW)instance;
            var path = new StringBuilder(32768);
            var args = new StringBuilder(32768);
            var dir = new StringBuilder(32768);
            var hr = link.GetPath(path, path.Capacity, IntPtr.Zero, 0x4);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            if (hr == 1 || path.Length == 0)
            {
                hr = link.GetPath(path, path.Capacity, IntPtr.Zero, 0);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            }
            hr = link.GetArguments(args, args.Capacity);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            hr = link.GetWorkingDirectory(dir, dir.Capacity);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            return new Result { Target = path.ToString(), Arguments = args.ToString(), WorkingDirectory = dir.ToString() };
        }
        finally { Marshal.FinalReleaseComObject(instance); }
    }
}
'@
