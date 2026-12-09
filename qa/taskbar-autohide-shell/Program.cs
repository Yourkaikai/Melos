using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    args.Length!=3 || !Environment.UserInteractive || !int.TryParse(args[1],out int count) || count is <2 or >20)
    return 2;
string binary=Path.GetFullPath(args[0]), variant=args[2];
if (!File.Exists(binary) || !string.Equals(Path.GetFileName(binary),"AFMediaBar.exe",StringComparison.OrdinalIgnoreCase)) return 2;
bool dpiContext = Native.SetThreadDpiAwarenessContext(new(-4))!=0;
nint tray=Native.FindWindow("Shell_TrayWnd",null), shell=Native.GetShellWindow();
if (tray==0 || shell==0) { Emit(new {variant,actualExplorer=false,block="Missing interactive Shell_TrayWnd / shell desktop"}); return 0; }
Native.GetWindowThreadProcessId(tray,out uint trayPid);
Native.GetWindowThreadProcessId(shell,out uint shellPid);
using var explorer=Process.GetProcessById((int)trayPid);
using var owner=Process.GetCurrentProcess();
if (trayPid!=shellPid || explorer.SessionId!=owner.SessionId || !string.Equals(explorer.ProcessName,"explorer",StringComparison.OrdinalIgnoreCase))
{
    Emit(new {variant,actualExplorer=false,block="Not a real owned-session Explorer taskbar",trayPid,shellPid,name=explorer.ProcessName}); return 0;
}
var previous=Native.ReadAutoHide();
if (!Native.GetCursorPos(out var cursor)) return 2;
Process? app=null;
var result=new List<object>();
try
{
    if (!Native.GetWindowRect(tray,out var initial) ||
        !Native.TryMonitor(tray,out var screen))
        throw new InvalidOperationException("Missing real shell or monitor bounds");
    var edge=Edge.Resolve(initial,screen);
    int monitors=Native.GetSystemMetrics(80);
    Emit(new {stage="host",variant,actualExplorer=true, trayPid,explorerStart=explorer.StartTime.ToUniversalTime(),oldAutoHide=previous,
        screen,monitors,primaryTrayEdge=edge.ToString(),dpi=Native.GetDpiForWindow(tray),dpiContext});
    bool SetAutoHide(bool value)
    {
        Native.SetAutoHide(tray,value);
        for(int i=0;i<25;i++){if(Native.ReadAutoHide()==value)return true;Thread.Sleep(100);}
        return false;
    }
    Process StartApp()
    {
        return Process.Start(new ProcessStartInfo(binary,"--startup"){WorkingDirectory=Path.GetDirectoryName(binary)!,UseShellExecute=false})
            ??throw new InvalidOperationException("Portable Melos did not start");
    }
    nint FindChild(Process app)
    {
        nint found=0;
        Native.EnumChildWindows(tray,(hwnd,_)=>{
            Native.GetWindowThreadProcessId(hwnd,out var pid);
            if(pid==(uint)app.Id&&Native.GetParent(hwnd)==tray&&Native.Title(hwnd)=="TaskbarWindow"){found=hwnd;return false;}
            return true;
        },0);
        return found;
    }
    Frame? Sample(Process app)
    {
        var child=FindChild(app);
        Pt clientOrigin=default;
        if (!Native.GetWindowRect(tray,out var parentBefore) || !Native.GetClientRect(tray,out var client) ||
            !Native.ClientToScreen(tray,ref clientOrigin)) return null;
        if (child==0 || !Native.GetWindowRect(child,out var box)) return null;
        int regionType=Native.GetWindowRgnBox(child,out var region);
        if (!Native.GetWindowRect(tray,out var parentAfter)) return null;
        return new(parentBefore,parentAfter,client,clientOrigin,box,region,regionType,Native.IsWindowVisible(child),
            edge.VisibleCross(parentAfter,screen),Native.GetDpiForWindow(child),child.ToInt64());
    }
    List<Frame> Capture(Process proc,int ms)
    {
        var frames=new List<Frame>();
        var clock=Stopwatch.StartNew();
        while(clock.ElapsedMilliseconds<ms)
        {
            if(proc.HasExited) break;
            var f=Sample(proc);
            if(f is not null) frames.Add(f);
            Thread.Sleep(18);
        }
        return frames;
    }
    int mouseEvents=0, keyEvents=0;
    bool keyboardUsed=false;
    void Away()
    {
        if(keyboardUsed){keyEvents+=Native.Escape();_ = Native.SetForegroundWindow(shell);keyboardUsed=false;}
        var p=edge.Away(screen);
        mouseEvents+=Native.Move(p);
        if(!Native.GetCursorPos(out _))throw new InvalidOperationException("No interactive pointer");
    }
    void Reveal()
    {
        mouseEvents+=Native.Move(edge.Trigger(screen,12));
        Thread.Sleep(55);
        mouseEvents+=Native.Move(edge.Trigger(screen,0));
        Thread.Sleep(55);
        var edgePoint=edge.Trigger(screen,0);
        mouseEvents+=Native.Move(edge.Horizontal?edgePoint with {X=edgePoint.X+14}:edgePoint with {Y=edgePoint.Y+14});
    }
    (List<Frame> Frames,string Method) RevealAutoHidden(Process proc)
    {
        Reveal();
        var first=Capture(proc,970);
        if(first.Any(f => f.ShellVisibleCross>4))return (first,"pointer");
        // Separately verify whether actual keyboard focus (not a synthetic Explorer message) can reveal the host.
        keyEvents+=Native.TaskbarFocus();keyboardUsed=true;
        first.AddRange(Capture(proc,1250));
        return (first,"pointer-then-Win+T");
    }
    nint ObserveApp(Process proc)
    {
        var sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds<22000&&!proc.HasExited){ var h=FindChild(proc);if(h!=0)return h;Thread.Sleep(200); }
        throw new InvalidOperationException("No genuine product TaskbarWindow owned by Melos under Explorer");
    }
    void CloseApp(Process proc)
    {
        if(proc.HasExited)return;
        _=proc.CloseMainWindow();
        if(!proc.WaitForExit(2300)){proc.Kill(true);proc.WaitForExit(4500);}
        if(!proc.HasExited)throw new InvalidOperationException("Owned disposable Melos did not close");
        Thread.Sleep(400);
    }
    object Summarize(string phase,int cycle,List<Frame> away,List<Frame> reveal,string trigger="pointer")
    {
        bool fullyVisible(Frame f)=>f.ParentBefore==f.ParentAfter &&
            f.ShellVisibleCross>=Math.Min(edge.CrossSize(f.ParentAfter),edge.CrossSize(screen))-2;
        bool rendered(Frame f)=>f.ChildVisible&&f.RegionType>=2&&f.Region.Width>0&&f.Region.Height>0;
        var hidden=away.Where(f=>f.ShellVisibleCross<=4).ToArray();
        var stableShell=reveal.Where(fullyVisible).ToArray();
        var stable=stableShell.Where(rendered).ToArray();
        var offsets=stable.Select(x=>x.Child.Top-x.ClientOrigin.Y).ToArray();
        var clippedTop=stable.Select(x=>x.Child.Top+x.Region.Top-x.ParentAfter.Top).ToArray();
        var stablePairs=stable.Select(f=>new {parent=f.ParentAfter,client=f.ParentClient,clientOrigin=f.ClientOrigin,child=f.Child,region=f.Region, dpi=f.ChildDpi})
            .Distinct().Take(14).ToArray();
        var row=new { stage="cycle",variant,phase,cycle,trigger,mouseEvents,keyEvents,hideSamples=hidden.Length,hideChildVisible=hidden.Count(rendered),
            revealSamples=reveal.Count,visibleShell=stableShell.Length,visibleCapsule=stable.Length,
            parentFrames=away.Concat(reveal).Select(f=>f.ParentAfter).Distinct().Count(),
            minimumChildOffsetY=offsets.Length==0?(int?)null:offsets.Min(),maximumChildOffsetY=offsets.Length==0?(int?)null:offsets.Max(),
            minimumRegionTopRelativeToTaskbar=clippedTop.Length==0?(int?)null:clippedTop.Min(),
            maximumRegionTopRelativeToTaskbar=clippedTop.Length==0?(int?)null:clippedTop.Max(),stablePairs };
        Emit(row);return row;
    }

    Away();
    if(!SetAutoHide(false)){Emit(new {stage="blocked",variant,block="Explorer did not confirm auto-hide OFF"});return 0;}
    app=StartApp();
    nint originalChild=ObserveApp(app);
    for (int k=0;k<3;k++){Away();var away=Capture(app,350);Reveal();result.Add(Summarize("auto-hide-off",k+1,away,Capture(app,500)));}
    Away();
    if (!SetAutoHide(true)){Emit(new {stage="blocked",variant,block="Explorer did not confirm auto-hide ON via ABM_GETSTATE after ABM_SETSTATE"});return 0;}
    for(int k=0;k<count;k++)
    {
        Away();var away=Capture(app,1400);
        var (frames,trigger)=RevealAutoHidden(app);result.Add(Summarize("auto-hide-on",k+1,away,frames,trigger));
    }

    var originalPid=app.Id;
    CloseApp(app);
    app.Dispose();app=null;
    Away();
    app=StartApp();
    nint newChild=ObserveApp(app);
    Emit(new {stage="reopen",variant,oldPid=originalPid,newPid=app.Id,oldChild=originalChild.ToInt64(),newChild=newChild.ToInt64()});
    for(int k=0;k<3;k++)
    {
        Away();var away=Capture(app,1400);
        var (frames,trigger)=RevealAutoHidden(app);result.Add(Summarize("auto-hide-on-after-reopen",k+1,away,frames,trigger));
    }
    Away();
    _=SetAutoHide(false);
    result.Add(Summarize("auto-hide-off-after-reopen",1,Capture(app,700),Capture(app,2300)));
    Emit(new {stage="completed",variant,actualExplorer=true,cycles=result.Count});
    return 0;
}
catch(Exception e)
{
    Emit(new {stage="blocked",variant,actualExplorer=true,block=e.Message,type=e.GetType().Name});
    return 0;
}
finally
{
    try{if(app is not null&&!app.HasExited){_ = app.CloseMainWindow();if(!app.WaitForExit(1800))app.Kill(true);}}catch{}
    app?.Dispose();
    _=Native.SetCursorPos(cursor.X,cursor.Y);
    Native.SetAutoHide(tray,previous);
    var restoreDeadline=Stopwatch.StartNew();
    while(Native.ReadAutoHide()!=previous&&restoreDeadline.ElapsedMilliseconds<2000)Thread.Sleep(100);
    Emit(new {stage="restored",variant,autoHide=Native.ReadAutoHide(),wanted=previous});
}

static void Emit(object report)=>Console.WriteLine(JsonSerializer.Serialize(report));

record Frame(Box ParentBefore,Box ParentAfter,Box ParentClient,Pt ClientOrigin,Box Child,Box Region,int RegionType,bool ChildVisible,
    int ShellVisibleCross,uint ChildDpi,long ChildHandle);
[StructLayout(LayoutKind.Sequential)] record struct Pt(int X,int Y);
[StructLayout(LayoutKind.Sequential)] record struct Box(int Left,int Top,int Right,int Bottom)
{
    public int Width=>Right-Left;
    public int Height=>Bottom-Top;
}
enum Side {Bottom,Top,Left,Right}
record Edge(Side Location)
{
    public static Edge Resolve(Box rect,Box screen)=>rect.Width>=rect.Height?
        new(rect.Top<=screen.Top+screen.Height/2?Side.Top:Side.Bottom):
        new(rect.Left<=screen.Left+screen.Width/2?Side.Left:Side.Right);
    public bool Horizontal=>Location is Side.Bottom or Side.Top;
    public int CrossSize(Box r)=>Horizontal?r.Height:r.Width;
    public int VisibleCross(Box t,Box s)=>Horizontal?
        Math.Max(0,Math.Min(t.Bottom,s.Bottom)-Math.Max(t.Top,s.Top)):
        Math.Max(0,Math.Min(t.Right,s.Right)-Math.Max(t.Left,s.Left));
    public Pt Away(Box s)=>new(s.Left+s.Width/2,s.Top+s.Height/2);
    public Pt Trigger(Box s,int inset=0)=>Location switch {
        Side.Top=>new(s.Left+s.Width/3,s.Top+inset),
        Side.Bottom=>new(s.Left+s.Width/3,s.Bottom-1-inset),
        Side.Left=>new(s.Left+inset,s.Top+s.Height/3),
        _=>new(s.Right-1-inset,s.Top+s.Height/3)};
}
static class Native
{
    [StructLayout(LayoutKind.Sequential)] struct AppBar { public uint Size; public nint Handle; public uint Message,Edge;public Box Rect;public nint Param; }
    [StructLayout(LayoutKind.Sequential)] struct Monitor { public uint Size; public Box Full,Work;public uint Flags; }
    [DllImport("shell32.dll")] static extern nuint SHAppBarMessage(uint kind,ref AppBar d);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern nint FindWindow(string type,string? title);
    [DllImport("user32.dll")] public static extern nint GetShellWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint w,out uint p);
    [DllImport("user32.dll")] public static extern nint GetParent(nint hwnd);
    [DllImport("user32.dll")] public static extern nint SetThreadDpiAwarenessContext(nint ctx);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hwnd,out Box rect);
    [DllImport("user32.dll")] public static extern bool GetClientRect(nint hwnd,out Box rect);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(nint hwnd,ref Pt point);
    [DllImport("user32.dll")] public static extern int GetWindowRgnBox(nint hwnd,out Box rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Pt p);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint hwnd);
    [StructLayout(LayoutKind.Sequential)] struct NativeInput { public uint Kind; public InputPayload Payload; }
    [StructLayout(LayoutKind.Explicit)] struct InputPayload {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyInput Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int X,Y;public uint Data,Flags,Time;public nuint Info; }
    [StructLayout(LayoutKind.Sequential)] struct KeyInput { public ushort Key,Scan;public uint Flags,Time;public nuint Info; }
    [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint count,NativeInput[] inputs,int size);
    public static int Move(Pt p)
    {
        int left=GetSystemMetrics(76),top=GetSystemMetrics(77),width=GetSystemMetrics(78),height=GetSystemMetrics(79);
        if(width<2||height<2)return 0;
        var mouse=new MouseInput{X=(int)((long)(p.X-left)*65535/(width-1)),Y=(int)((long)(p.Y-top)*65535/(height-1)),
            Flags=0x8000 | 0x4000 | 1};
        return (int) SendInput(1,[new NativeInput{Kind=0,Payload=new InputPayload{Mouse=mouse}}],Marshal.SizeOf<NativeInput>());
    }
    static NativeInput Key(ushort key,bool up=false)=>new(){Kind=1,Payload=new InputPayload{Keyboard=new KeyInput{Key=key,Flags=up?2u:0u}}};
    public static int TaskbarFocus()=>(int)SendInput(4,[Key(0x5b),Key(0x54),Key(0x54,true),Key(0x5b,true)],Marshal.SizeOf<NativeInput>());
    public static int Escape()=>(int)SendInput(2,[Key(0x1b),Key(0x1b,true)],Marshal.SizeOf<NativeInput>());
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(nint monitor,ref Monitor result);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint hwnd,StringBuilder title,int max);
    public delegate bool EnumWindowsProc(nint wnd,nint arg);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(nint owner,EnumWindowsProc callback,nint arg);
    public static string Title(nint hwnd){var b=new StringBuilder(80);GetWindowText(hwnd,b,b.Capacity);return b.ToString();}
    public static bool TryMonitor(nint hwnd,out Box output)
    {
        var info=new Monitor{Size=(uint)Marshal.SizeOf<Monitor>()};
        var success=GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info);
        output=info.Full;
        return success;
    }
    public static bool ReadAutoHide(){var d=new AppBar{Size=(uint)Marshal.SizeOf<AppBar>()};return (SHAppBarMessage(4,ref d)&1)!=0;}
    public static void SetAutoHide(nint tray,bool value)
    {
        // Documented ABM_SETSTATE; validate via ABM_GETSTATE rather than trusting its unconditional return.
        var d=new AppBar{Size=(uint)Marshal.SizeOf<AppBar>(),Handle=tray,Param=value?1:0};_=SHAppBarMessage(10,ref d);
    }
}
