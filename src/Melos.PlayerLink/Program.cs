using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;
using AFMediaBar.Classes.Services;

[assembly: AssemblyTitle("Melos Player Link")]
[assembly: AssemblyDescription("随指定播放器启动 Melos · Start Melos with the selected music player")]
[assembly: AssemblyProduct("Melos")]

namespace Melos.PlayerLinkHost;

// No WPF, audio capture, network, or settings writer. Never execute a player or a registry command.
internal static class Program
{
    private static int Main(string[] args) => Run(args, () =>
    {
        using var key = Registry.CurrentUser.OpenSubKey(PlayerLink.RunKey, writable: false);
        return key?.GetValue(PlayerLink.ValueName) as string;
    }, PlayerLink.StopEvent);

    internal static int Run(string[] args, Func<string?> readCommand, string stopEvent)
    {
        try
        {
            if (args.Length != 2 || !PlayerLink.Players.TryGetValue(args[1], out var players)) return 1;
            bool afterExit = args[0] == PlayerLink.OnExitArgument;
            if (!afterExit && args[0] != PlayerLink.WaitArgument) return 1;
            string directory = AppDomain.CurrentDomain.BaseDirectory;
            string melos = Path.Combine(directory, "AFMediaBar.exe");
            bool Enabled() => PlayerLink.ReadPlayer(readCommand(), melos) == args[1];
            if (!Enabled() || !File.Exists(melos)) return 0;

            using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, stopEvent, out var owner);
            if (!owner) return 0;
            using var self = Process.GetCurrentProcess();
            using var identity = WindowsIdentity.GetCurrent();
            int session = self.SessionId;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in players) names.Add(name + ".exe");
            var user = identity.User;
            if (user == null) return 1;

            var gate = afterExit ? null : new PlayerLaunchGate(Array.Empty<int>());
            do
            {
                if (!Enabled() || !File.Exists(melos)) return 0;
                var matches = FindPlayers(names, session, user);
                if (gate == null)
                {
                    if (matches != null) gate = new PlayerLaunchGate(matches);
                }
                else if (gate.Observe(matches))
                {
                    if (!stop.WaitOne(0) && Enabled())
                    {
                        using var launched = Process.Start(new ProcessStartInfo(melos, "--startup")
                        {
                            UseShellExecute = false,
                            WorkingDirectory = directory
                        });
                    }
                    return 0;
                }
            } while (!stop.WaitOne(2000));
            return 0;
        }
        catch (Exception) { return 1; } // No login-time dialogs or persistent logs.
    }

    // Win32 returns one snapshot for the session, without opening handles to other apps.
    // A failed read must not turn a player that is still open into a new launch.
    internal static List<int>? FindPlayers(HashSet<string> names, int session, SecurityIdentifier user)
    {
        if (!WTSEnumerateProcesses(IntPtr.Zero, 0, 1, out var block, out int count)) return null;
        try
        {
            int stride = 8 + 2 * IntPtr.Size;
            var players = new List<int>();
            for (int i = 0; i < count; i++)
            {
                var entry = IntPtr.Add(block, i * stride);
                if (Marshal.ReadInt32(entry) != session) continue;
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(entry, 8));
                if (name == null || !names.Contains(name)) continue;
                var sid = Marshal.ReadIntPtr(entry, 8 + IntPtr.Size);
                if (sid != IntPtr.Zero && user.Equals(new SecurityIdentifier(sid)))
                    players.Add(Marshal.ReadInt32(entry, 4));
            }
            return players;
        }
        finally { WTSFreeMemory(block); }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wtsapi32.dll", EntryPoint = "WTSEnumerateProcessesW", ExactSpelling = true)]
    private static extern bool WTSEnumerateProcesses(IntPtr server, int reserved, int version, out IntPtr block, out int count);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("wtsapi32.dll", ExactSpelling = true)]
    private static extern void WTSFreeMemory(IntPtr block);
}
