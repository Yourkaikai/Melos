using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using Forms = System.Windows.Forms;

internal static class Program
{
    private const string AllowedRef = "refs/heads/qa/melos-v2-real-taskbar-20261209";
    private static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
    private static readonly int Session = Process.GetCurrentProcess().SessionId;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    [STAThread]
    private static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS") != "Windows" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != AllowedRef ||
            !Environment.UserInteractive || Session == 0 ||
            args.Length != 3 || !int.TryParse(args[2],out var cycles) || cycles is < 1 or > 2)
            return 90;
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? "");
        string exe = Path.GetFullPath(args[0]), variant=args[1];
        if(!exe.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(exe)!="AFMediaBar.exe" || !File.Exists(exe) || !File.Exists(Explorer) ||
            Environment.GetEnvironmentVariable("MELOS_QA_SHELL_VERIFIED") != Path.GetFullPath(Explorer))
            return 91;

        var readContext = Native.SetThreadDpiAwarenessContext(new(-4))!=0;
        var registered = Native.RegisterWindowMessage("TaskbarCreated");
        if(registered == 0 || !Native.GetCursorPos(out var cursor)) return 92;
        using var ordinary = new Receipt(registered,false);
        using var msg = new Receipt(registered,true);
        if(Native.IsWindowVisible(ordinary.Handle)||Native.IsWindowVisible(msg.Handle)||ordinary.Handle==0||msg.Handle==0) return 93;

        Process? app=null;
        bool restore=false,oldAutoHide=false;
        try
        {
            var shell=Until(ReadShell,8000) ?? throw new InvalidOperationException("No active signed-path same-session interactive Explorer shell and taskbar.");
            oldAutoHide=Native.ReadAutoHide();
            restore=true;
            Native.SetAutoHide(shell.Tray,false);
            Check(Until(() => Native.ReadAutoHide() ? (object?)null : new object(),2500)!=null,"Explorer did not confirm auto-hide off");
            Emit(new {stage="initial",variant,hostArchitecture=RuntimeInformation.OSArchitecture.ToString(),
                processArchitecture=RuntimeInformation.ProcessArchitecture.ToString(),build=Environment.OSVersion.Version.ToString(),
                primaryDpi=Native.GetDpiForWindow(shell.Tray),monitors=Native.GetSystemMetrics(80),readContext,session=Session,oldAutoHide,shell=Describe(shell)});
            app=Process.Start(new ProcessStartInfo(exe,"--startup"){WorkingDirectory=Path.GetDirectoryName(exe)!,UseShellExecute=false});
            Check(app is not null,"Exact packaged executable did not launch");
            using var continuing = Process.GetProcessById(app!.Id);
            var created=continuing.StartTime.ToUniversalTime();
            var frame=WaitStableCapsule(shell,continuing,22000) ?? throw new InvalidOperationException("No actual visible scoped Melos capsule before restart; no restart attempted.");
            var pre=TestMenu(frame,continuing.Id,shell);
            Emit(new {stage="before",variant,appPid=continuing.Id,appCreated=created,shell=Describe(shell),capsule=Describe(frame),menu=pre});
            int menuOpens=0,menuDismissals=0;

            for(int cycle=1;cycle<=cycles;cycle++)
            {
                var prior = shell;
                var priorApp = frame;
                int beforeNormal=ordinary.Count, beforeOnly=msg.Count;
                long started=Clock.ElapsedMilliseconds;
                using var verifiedOld=Process.GetProcessById(prior.Pid);
                Check(ReadShell() is { } current && current==prior && verifiedOld.StartTime.ToUniversalTime()==prior.Since &&
                    checked((int)Native.Pid(prior.Tray))==prior.Pid,"Shell changed during validation; refuse to terminate.");
                // Only this previously witnessed Explorer process on this fresh disposable guest.
                verifiedOld.Kill(entireProcessTree:false);
                Check(verifiedOld.WaitForExit(5000),"Old Explorer did not exit.");
                bool oldTrayGone=Native.Pid(prior.Tray)!=prior.Pid;
                Check(oldTrayGone,"Old taskbar is still owned by terminated Explorer.");
                Emit(new {stage="old-exited",variant,cycle,pid=prior.Pid,startedUtc=prior.Since,oldTrayGone,elapsed=Clock.ElapsedMilliseconds-started});
                var newShell=Until(() => NewShell(prior),750);
                bool restartedManually=newShell is null;
                if(restartedManually)
                {
                    using var launched=Process.Start(new ProcessStartInfo(Explorer){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(Explorer)!});
                }
                shell=newShell??Until(() => NewShell(prior),20000)??throw new InvalidOperationException("New, responsive true Explorer/taskbar did not appear.");
                long shellReadyMs=Clock.ElapsedMilliseconds-started;
                if(Native.ReadAutoHide())
                {
                    Native.SetAutoHide(shell.Tray,false);
                    Check(Until(() => Native.ReadAutoHide() ? (object?)null : new object(),2500)!=null,
                        "New Explorer did not confirm requested auto-hide off");
                }
                Check(!continuing.HasExited&&continuing.StartTime.ToUniversalTime()==created,"Melos did not remain the same process.");
                frame=WaitStableCapsule(shell,continuing,24000)??throw new InvalidOperationException("New Explorer exists, but the same Melos process did not yield a proven visible new capsule.");
                int verifiedFrames=0;
                for(int i=0;i<8;i++){Pump(85);if(ReadCapsule(shell,continuing) is { } again&&again.Child==frame.Child)verifiedFrames++;}
                var post=TestMenu(frame,continuing.Id,shell);
                if(post.Opened)menuOpens++;
                if(post.Dismissed)menuDismissals++;
                Pump(350);
                Emit(new {stage="after",variant,cycle,prior=Describe(prior),shell=Describe(shell),oldTrayGone,restartedManually,
                    oldCapsuleHwnd=priorApp.Child.ToInt64(),appPid=continuing.Id,sameMelosProcess=continuing.StartTime.ToUniversalTime()==created,
                    capsule=Describe(frame),frameCount=verifiedFrames,menu=post,shellReadyMs,totalMs=Clock.ElapsedMilliseconds-started,
                    ordinaryRealTaskbarCreated=ordinary.Count-beforeNormal,messageOnlyRealTaskbarCreated=msg.Count-beforeOnly});
                Check(verifiedFrames>=7&&Native.Responsive(shell.Tray)&&Native.Responsive(shell.Desktop),
                    "Visible rebinding or Shell responsiveness failed after restart.");
            }
            bool directClickCompared=pre.Opened&&pre.Dismissed&&menuOpens==cycles&&menuDismissals==cycles;
            Emit(new{stage=directClickCompared?"passed":"geometry-only",variant,cycles,
                menuBefore=pre.Opened,menuDismissedBefore=pre.Dismissed,menuOpens,menuDismissals,
                ordinaryTotal=ordinary.Count,messageOnlyTotal=msg.Count});
            return directClickCompared?0:4;
        }
        catch(Exception e){Emit(new{stage="blocked-or-failed",variant,issue=e.Message,type=e.GetType().Name}); return 3;}
        finally
        {
            if(app is not null)
            {
                try{if(!app.HasExited){_ =app.CloseMainWindow(); if(!app.WaitForExit(1800)){app.Kill(entireProcessTree:false);_=app.WaitForExit(2500);}}}
                catch(Exception cleanup){Emit(new{stage="cleanup-app",variant,issue=cleanup.Message});}
                app.Dispose();
            }
            if(restore)
            {
                try
                {
                    var exitShell=Until(ReadShell,1500);
                    if(exitShell is null)
                    {
                        using var launched=Process.Start(new ProcessStartInfo(Explorer){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(Explorer)!});
                        exitShell=Until(ReadShell,15000);
                    }
                    if(exitShell is not null)
                    {
                        Native.SetAutoHide(exitShell.Tray,oldAutoHide);
                        _=Until(() => Native.ReadAutoHide()==oldAutoHide ? new object() : null,2000);
                    }
                    Emit(new{stage="restored",variant,shell=exitShell is not null,autoHideRestored=Native.ReadAutoHide()==oldAutoHide});
                }
                catch(Exception cleanup){Emit(new{stage="cleanup-shell",variant,issue=cleanup.Message});}
            }
            _=Native.SetCursorPos(cursor.X,cursor.Y);
        }
    }

    private static Shell? ReadShell()
    {
        var tray = Native.FindWindow("Shell_TrayWnd",null);
        var desktop = Native.GetShellWindow();
        if(tray==0||desktop==0||!Native.IsWindowVisible(tray)||!Native.Responsive(tray)||!Native.Responsive(desktop)) return null;
        uint pid=Native.Pid(tray);
        if(pid==0||pid!=Native.Pid(desktop)) return null;
        try
        {
            using var p=Process.GetProcessById((int)pid);
            if(p.HasExited||p.SessionId!=Session||!string.Equals(p.ProcessName,"explorer",StringComparison.OrdinalIgnoreCase)||
                !string.Equals(p.MainModule?.FileName,Explorer,StringComparison.OrdinalIgnoreCase)) return null;
            return new((int)pid,p.StartTime.ToUniversalTime(),tray,desktop);
        }
        catch(ArgumentException){return null;}
        catch(System.ComponentModel.Win32Exception){return null;}
        catch(InvalidOperationException){return null;}
    }

    private static Shell? NewShell(Shell before) =>
        ReadShell() is { } now && now.Pid!=before.Pid && now.Since>before.Since ? now : null;

    private static Frame? ReadCapsule(Shell shell,Process p)
    {
        if(p.HasExited || Native.Pid(shell.Tray)!=shell.Pid ||
            !Native.GetWindowRect(shell.Tray,out var outerA)||!Native.GetClientRect(shell.Tray,out var client)) return null;
        Point origin=default;
        if(!Native.ClientToScreen(shell.Tray,ref origin)) return null;
        var child=IntPtr.Zero;
        int found=0;
        Native.EnumChildWindows(shell.Tray,(h,unused)=>{
            if(Native.Pid(h)==p.Id&&Native.GetParent(h)==shell.Tray&&Native.Title(h)=="TaskbarWindow"){child=h;found++;}
            return true;
        },0);
        if(found!=1||child==0||!Native.IsWindowVisible(child)||!Native.GetWindowRect(child,out var rect)||
            Native.GetWindowRgnBox(child,out var paint)<2||paint.Width<=0||paint.Height<=0||
            !Native.GetWindowRect(shell.Tray,out var outerB)||outerA!=outerB) return null;
        var viewport=new Box(origin.X,origin.Y,origin.X+client.Width,origin.Y+client.Height);
        if(Math.Abs(rect.Left-viewport.Left)>2||Math.Abs(rect.Top-viewport.Top)>2||
            Math.Abs(rect.Width-client.Width)>4||Math.Abs(rect.Height-client.Height)>4) return null;
        var center = new Point(rect.Left+(paint.Left+paint.Right)/2,rect.Top+(paint.Top+paint.Bottom)/2);
        if(center.X<=viewport.Left||center.X>=viewport.Right||center.Y<=viewport.Top||center.Y>=viewport.Bottom) return null;
        return new Frame(child,viewport,rect,paint,center);
    }

    private static Frame? WaitStableCapsule(Shell shell,Process app,int deadline)
    {
        Frame? previous=null;
        long kept=0;
        return Until(() =>
        {
            var next=ReadCapsule(shell,app);
            if(next!=previous){previous=next;kept=Clock.ElapsedMilliseconds;}
            return next is not null&&Clock.ElapsedMilliseconds-kept>=480?next:null;
        },deadline);
    }

    private static Menu TestMenu(Frame app,int pid,Shell shell)
    {
        var before=FindMenu(pid);
        if(before is not null) return new(false,false,0,0,"A Melos popup was already present");
        string hitFailure="No sampled interior point hit the same Melos taskbar child";
        bool openedInput=false;
        int clicks=0;
        // Retry independent interior points only through genuine normal pointer movement, guarded by
        // the actual point and owning HWND. A paint region alone is not an input receipt.
        foreach(int percent in new[]{50,64,36,75,25,86,14})
        {
            int x=app.Bounds.Left+app.Paint.Left+app.Paint.Width*percent/100;
            var target = new Point(x,app.Center.Y);
            if(target.X<=app.Viewport.Left||target.X>=app.Viewport.Right||Native.Move(target)!=1) continue;
            Pump(95);
            if(!Native.GetCursorPos(out var actual)||Math.Abs(actual.X-target.X)>2||Math.Abs(actual.Y-target.Y)>2)
            {
                hitFailure="Pointer movement was not observed at the requested point";
                continue;
            }
            var hit=Native.WindowFromPoint(actual);
            if(hit!=app.Child||Native.Pid(hit)!=pid)continue;
            clicks=Native.RightClick();
            openedInput=clicks==2;
            break;
        }
        if(!openedInput)return new(false,false,clicks,0,hitFailure);
        var seen=Until(() => FindMenu(pid),4000);
        if(seen is null)return new(false,false,clicks,0,"No new scoped WPF popup matched actual menu items");
        int escape=Native.Escape();
        bool dismissed=escape==2&&Until(() => !Native.IsWindowVisible(seen.Hwnd) ? new object() : null,1100)!=null;
        if(!dismissed)
        {
            // Some no-activate child hosts do not own keyboard focus. An ordinary single click
            // on unobstructed Explorer desktop, outside both taskbar and popup, is the fallback.
            if(Native.GetWindowRect(shell.Desktop,out var screen))
            {
                foreach(var part in new[]{3,5,7})
                {
                    var target=new Point(screen.Left+screen.Width*part/10,screen.Top+screen.Height/4);
                    if(seen.Bounds.Contains(target)||app.Viewport.Contains(target)||Native.Move(target)!=1)continue;
                    Pump(90);
                    if(!Native.GetCursorPos(out var actual)||Math.Abs(actual.X-target.X)>2||Math.Abs(actual.Y-target.Y)>2)continue;
                    var under=Native.WindowFromPoint(actual);
                    var cls=Native.Class(under);
                    if(Native.Pid(under)!=shell.Pid||cls is not ("WorkerW" or "Progman" or "SHELLDLL_DefView" or "SysListView32"))continue;
                    if(Native.LeftClick()!=2)break;
                    dismissed=Until(() => !Native.IsWindowVisible(seen.Hwnd) ? new object() : null,2000)!=null;
                    break;
                }
            }
        }
        return new(true,dismissed,clicks,escape,seen.Ids);
    }

    private static MenuWindow? FindMenu(int pid)
    {
        var own=new List<IntPtr>();
        Native.EnumWindows((h,unused)=>{if(Native.Pid(h)==pid&&Native.IsWindowVisible(h)) own.Add(h); return true;},0);
        foreach(var h in own)
        {
            try
            {
                if(!Native.GetWindowRect(h,out var bounds)||bounds.Width<45||bounds.Height<70)continue;
                var center=new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
                if(Native.Pid(Native.WindowFromPoint(center))!=pid)continue;
                var window=AutomationElement.FromHandle(h);
                if(window is null||window.Current.ProcessId!=pid) continue;
                var menulist=window.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.MenuItem));
                var ids=new HashSet<string>();
                foreach(AutomationElement item in menulist)
                {
                    var id=item.Current.AutomationId;
                    var name=item.Current.Name;
                    if(id is "DesktopCardMenuItem" or "CapsuleStageMenuItem" or "CapsuleAlbumBgMenuItem" or "SessionsMenuItem")
                        ids.Add(id);
                    else if(name is "Settings" or "设置" or "Exit" or "退出" or "Reload taskbar host" or "重新加载任务栏宿主")
                        ids.Add(name);
                }
                if(ids.Count>=2) return new(h,bounds,string.Join(",",ids.Order()));
            }
            catch(ElementNotAvailableException){}
            catch(InvalidOperationException){}
            catch(COMException){}
        }
        return null;
    }

    private static T? Until<T>(Func<T?> observe,int ms) where T:class
    {
        long deadline=Clock.ElapsedMilliseconds+ms;
        do {Forms.Application.DoEvents(); var value=observe(); if(value is not null) return value; Thread.Sleep(90);}
        while(Clock.ElapsedMilliseconds<deadline);
        return null;
    }
    private static void Pump(int ms)
    {
        long deadline=Clock.ElapsedMilliseconds+ms;
        do{Forms.Application.DoEvents();Thread.Sleep(12);}while(Clock.ElapsedMilliseconds<deadline);
    }
    private static void Check(bool yes,string reason){if(!yes)throw new InvalidOperationException(reason);}
    private static void Emit<T>(T row)=>Console.WriteLine(JsonSerializer.Serialize(row));
    private static object Describe(Shell s)=>new{s.Pid,s.Since,tray=s.Tray.ToInt64(),desktop=s.Desktop.ToInt64(),responsive=Native.Responsive(s.Tray)};
    private static object Describe(Frame f)=>new{hwnd=f.Child.ToInt64(),f.Viewport,f.Bounds,f.Paint,visible=Native.IsWindowVisible(f.Child),f.Center};

    private sealed record Shell(int Pid,DateTime Since,IntPtr Tray,IntPtr Desktop);
    private sealed record Frame(IntPtr Child,Box Viewport,Box Bounds,Box Paint,Point Center);
    private sealed record Menu(bool Opened,bool Dismissed,int PointerEvents,int EscapeEvents,string Witness);
    private sealed record MenuWindow(IntPtr Hwnd,Box Bounds,string Ids);
    private sealed class Receipt : Forms.NativeWindow, IDisposable
    {
        private readonly uint message;
        public int Count { get; private set; }
        public Receipt(uint message,bool only)
        {
            this.message=message;
            CreateHandle(new Forms.CreateParams{Parent=only?new(-3):IntPtr.Zero,Style=only?0:unchecked((int)0x80000000),ExStyle=only?0:0x08000080,Width=1,Height=1});
        }
        protected override void WndProc(ref Forms.Message m){if((uint)m.Msg==message)Count++;base.WndProc(ref m);}
        public void Dispose()=>DestroyHandle();
    }
}

[StructLayout(LayoutKind.Sequential)] internal record struct Point(int X,int Y);
[StructLayout(LayoutKind.Sequential)] internal record struct Box(int Left,int Top,int Right,int Bottom)
{
    public int Width=>Right-Left;
    public int Height=>Bottom-Top;
    public bool Contains(Point p)=>p.X>=Left&&p.Y>=Top&&p.X<Right&&p.Y<Bottom;
}
internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] private struct AppBar { public uint Size; public IntPtr Handle; public uint Message,Edge; public Box R; public IntPtr Param; }
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Kind;public Payload Data; }
    [StructLayout(LayoutKind.Explicit)] private struct Payload { [FieldOffset(0)] public Mouse Mouse; [FieldOffset(0)] public Key Key; }
    [StructLayout(LayoutKind.Sequential)] private struct Mouse { public int X,Y; public uint Wheel,Flags,Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Key { public ushort Code,Scan; public uint Flags,Time; public nuint Extra; }
    [DllImport("shell32")] private static extern nuint SHAppBarMessage(uint kind,ref AppBar d);
    [DllImport("user32")] private static extern uint SendInput(uint count,Input[] inputs,int size);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr h,StringBuilder text,int max);
    [DllImport("user32",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr h,StringBuilder text,int max);
    [DllImport("user32",SetLastError=true)] private static extern IntPtr SendMessageTimeoutW(IntPtr h,uint m,UIntPtr w,IntPtr l,uint flags,uint ms,out UIntPtr r);
    [DllImport("user32",CharSet=CharSet.Unicode)] public static extern uint RegisterWindowMessage(string text);
    [DllImport("user32",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls,string? title);
    [DllImport("user32")] public static extern IntPtr GetShellWindow();
    [DllImport("user32")] public static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32")] public static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr policy);
    [DllImport("user32")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32")] public static extern int GetSystemMetrics(int kind);
    [DllImport("user32")] public static extern bool GetClientRect(IntPtr h,out Box b);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h,out Box b);
    [DllImport("user32")] public static extern int GetWindowRgnBox(IntPtr h,out Box b);
    [DllImport("user32")] public static extern bool ClientToScreen(IntPtr h,ref Point p);
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] public static extern bool GetCursorPos(out Point p);
    [DllImport("user32")] public static extern bool SetCursorPos(int x,int y);
    internal delegate bool EnumProc(IntPtr h,IntPtr value);
    [DllImport("user32")] public static extern bool EnumWindows(EnumProc f,IntPtr data);
    [DllImport("user32")] public static extern bool EnumChildWindows(IntPtr p,EnumProc f,IntPtr data);

    public static bool Responsive(IntPtr h)=>h!=0&&SendMessageTimeoutW(h,0,UIntPtr.Zero,IntPtr.Zero,3,160,out _)!=0;
    public static uint Pid(IntPtr h){_=GetWindowThreadProcessId(h,out uint p);return p;}
    public static string Title(IntPtr h){var b=new StringBuilder(70);_=GetWindowText(h,b,b.Capacity);return b.ToString();}
    public static string Class(IntPtr h){var b=new StringBuilder(70);_=GetClassName(h,b,b.Capacity);return b.ToString();}
    public static bool ReadAutoHide(){var d=new AppBar{Size=(uint)Marshal.SizeOf<AppBar>()};return (SHAppBarMessage(4,ref d)&1)!=0;}
    public static void SetAutoHide(IntPtr tray,bool enabled){var d=new AppBar{Size=(uint)Marshal.SizeOf<AppBar>(),Handle=tray,Param=enabled?1:0};_=SHAppBarMessage(10,ref d);}
    private static int Send(params Input[] a)=>(int)SendInput((uint)a.Length,a,Marshal.SizeOf<Input>());
    private static Input MouseEvent(uint flag,int x=0,int y=0)=>new(){Kind=0,Data=new Payload{Mouse=new Mouse{Flags=flag,X=x,Y=y}}};
    private static Input KeyEvent(ushort code,uint flags)=>new(){Kind=1,Data=new Payload{Key=new Key{Code=code,Flags=flags}}};
    public static int Move(Point p)
    {
        int x=GetSystemMetrics(76),y=GetSystemMetrics(77),w=GetSystemMetrics(78),h=GetSystemMetrics(79);
        if(w<=1||h<=1||p.X<x||p.X>=x+w||p.Y<y||p.Y>=y+h)return 0;
        return Send(MouseEvent(0xc001,(int)Math.Round((double)(p.X-x)*65535/(w-1)),(int)Math.Round((double)(p.Y-y)*65535/(h-1))));
    }
    public static int RightClick()=>Send(MouseEvent(8),MouseEvent(16));
    public static int LeftClick()=>Send(MouseEvent(2),MouseEvent(4));
    public static int Escape()=>Send(KeyEvent(0x1b,0),KeyEvent(0x1b,2));
}
