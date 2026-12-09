using System;
using System.Runtime.InteropServices;
public static class AppleWpCardClick {
 [StructLayout(LayoutKind.Sequential)] struct Point {public int X,Y;}
 [StructLayout(LayoutKind.Sequential)] struct Mouse {public int X,Y;public uint Data,Flags,Time;public UIntPtr Info;}
 [StructLayout(LayoutKind.Explicit)] struct InputData { [FieldOffset(0)] public Mouse MouseValue; }
 [StructLayout(LayoutKind.Sequential)] struct Input {public uint Kind;public InputData Data;}
 [DllImport("user32.dll")] static extern uint SendInput(uint n,Input[] input,int size);
 [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
 [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
 public static uint OwnerAt(int x,int y){
    var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
    try{GetWindowThreadProcessId(WindowFromPoint(new Point{X=x,Y=y}),out uint pid);return pid;}
    finally{if(old!=IntPtr.Zero)SetThreadDpiAwarenessContext(old);}
 }
 public static bool Click(int x,int y){
    var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
    try{
      if(!SetCursorPos(x,y))return false;
      return SendInput(2,new[]{new Input{Data=new InputData{MouseValue=new Mouse{Flags=2}}},
          new Input{Data=new InputData{MouseValue=new Mouse{Flags=4}}}},Marshal.SizeOf<Input>())==2;
    } finally{if(old!=IntPtr.Zero)SetThreadDpiAwarenessContext(old);}
 }
}
