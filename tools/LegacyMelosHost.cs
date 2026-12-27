using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Melos.Development
{
    /// <summary>向旧版隐藏的主窗口请求正常退出。 / Close the hidden host on builds predating the update signal.</summary>
    public static class LegacyMelosHost
    {
        private delegate bool WindowVisitor(IntPtr window, IntPtr context);
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(int threadId);
        [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, WindowVisitor visit, IntPtr context);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int owner);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern int GetWindowTextW(IntPtr window, StringBuilder title, int length);
        [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern int GetClassNameW(IntPtr window, StringBuilder name, int length);
        [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, int msg, IntPtr wParam, IntPtr lParam);

        private static bool Matches(IntPtr window, int processId)
        {
            int owner;
            if (GetWindowThreadProcessId(window, out owner) == 0 || owner != processId || IsWindowVisible(window)) return false;
            var text = new StringBuilder(128);
            if (GetWindowTextW(window, text, text.Capacity) != 5 || text.ToString() != "Melos") return false;
            return GetClassNameW(window, text, text.Capacity) > 0 &&
                text.ToString().StartsWith("HwndWrapper[AFMediaBar", StringComparison.Ordinal);
        }

        public static bool RequestExit(Process host)
        {
            if (host.HasExited || !String.Equals(host.ProcessName, "AFMediaBar", StringComparison.OrdinalIgnoreCase)) return false;
            // Borrow the host's desktop. The build shell can be on a different desktop.
            foreach (ProcessThread thread in host.Threads)
            {
                IntPtr desk = GetThreadDesktop(thread.Id);
                if (desk == IntPtr.Zero) continue;
                IntPtr found = IntPtr.Zero;
                bool complete = EnumDesktopWindows(desk, delegate(IntPtr window, IntPtr unused)
                {
                    if (!Matches(window, host.Id)) return true;
                    if (found != IntPtr.Zero) return false;
                    found = window;
                    return true;
                }, IntPtr.Zero);
                if (found == IntPtr.Zero) continue;
                if (!complete || host.HasExited || !Matches(found, host.Id)) return false;
                return PostMessageW(found, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
            }
            return false;
        }
    }
}
