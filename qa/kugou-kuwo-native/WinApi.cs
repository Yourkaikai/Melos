using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class KQ {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT {public int X,Y;}
    private delegate bool Walk(IntPtr hwnd,IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Walk cb, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd,out RECT box);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd,StringBuilder txt,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd,StringBuilder txt,int count);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT pt);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags,int dx,int dy,uint data,UIntPtr extra);
    public static int Pid(IntPtr hwnd){GetWindowThreadProcessId(hwnd,out var p);return (int)p;}
    public static string Title(IntPtr hwnd){ var s=new StringBuilder(512);GetWindowText(hwnd,s,s.Capacity);return s.ToString(); }
    public static string Class(IntPtr hwnd){ var s=new StringBuilder(256);GetClassName(hwnd,s,s.Capacity);return s.ToString(); }
    public static IntPtr[] Windows(int processId) {
        var result=new List<IntPtr>();
        EnumWindows((h,_)=>{ if(Pid(h)==processId && IsWindowVisible(h) && GetWindowRect(h,out var r) && r.Right-r.Left>55 && r.Bottom-r.Top>35)result.Add(h);return true; }, IntPtr.Zero);
        return result.ToArray();
    }
    public static bool Click(IntPtr root,int x,int y){
        if(root==IntPtr.Zero || !IsWindowVisible(root))return false;
        var pt=new POINT{X=x,Y=y};var child=WindowFromPoint(pt);
        if(child==IntPtr.Zero || GetAncestor(child,2)!=root || Pid(child)!=Pid(root) || !SetCursorPos(x,y))return false;
        if(GetAncestor(WindowFromPoint(pt),2)!=root)return false;
        mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);return true;
    }
}
