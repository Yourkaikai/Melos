using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

internal static class Desktop
{
    internal record Box(int Left,int Top,int Width,int Height,int Dpi);
    [StructLayout(LayoutKind.Sequential)] private struct POINT {public int X,Y;public POINT(int x,int y){X=x;Y=y;}}
    [StructLayout(LayoutKind.Sequential)] private struct RECT {public int L,T,R,B;}
    [StructLayout(LayoutKind.Sequential)] private struct INFO {
        public uint Size;
        public int Width,Height;
        public ushort Planes,Depth;
        public uint Compression,ImageSize;
        public int Xppm,Yppm;
        public uint Used,Important;
    }
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(POINT point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f,int x,int y,uint d,nuint e);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk,byte scan,uint flags,nuint extra);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out uint process);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd,out RECT rect);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd,out RECT rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd,ref POINT pt);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll",SetLastError=true)] static extern nint CreateDIBSection(nint dc,ref INFO header,int usage,out nint bits,nint sec,uint off);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("gdi32.dll",SetLastError=true)] static extern bool BitBlt(nint d,int x,int y,int w,int h,nint s,int sx,int sy,uint rop);

    private static bool Owned(nint window)
    {
        return window!=0 && GetWindowThreadProcessId(window,out var pid)!=0 && pid==Environment.ProcessId;
    }

    internal static async Task<bool> Click(nint owner,FrameworkElement control)
    {
        for(int i=0;i<3;i++){
            if(!Owned(owner)||!control.IsVisible||!control.IsEnabled||control.ActualWidth<=3||control.ActualHeight<=3)return false;
            var p=control.PointToScreen(new Point(control.ActualWidth/2,control.ActualHeight/2));
            int x=(int)Math.Round(p.X),y=(int)Math.Round(p.Y);
            if(!Owned(WindowFromPoint(new POINT(x,y)))||!Owned(GetForegroundWindow())) return false;
            if(!SetCursorPos(x,y))return false;
            await Task.Delay(175); // dispatch real hover and let any card-hover relocation settle
            if(!Owned(WindowFromPoint(new POINT(x,y)))||!Owned(GetForegroundWindow())||!control.IsMouseOver) continue;
            mouse_event(2,0,0,0,0);
            await Task.Delay(75); // observed Windows down/up are not tied together in one UI-thread tick
            mouse_event(4,0,0,0,0);
            return true;
        }
        return false;
    }
    internal static bool Key(nint root,byte key)
    {
        if(!Owned(root)||!IsWindowVisible(root)||GetAncestor(GetForegroundWindow(),2)!=root) return false;
        // Windows-recognized virtual keys, not a DOM event; Extended flag preserves left/right identities.
        uint f=key is 0x25 or 0x27?1u:0u;
        keybd_event(key,0,f,0);keybd_event(key,0,f|2u,0);return true;
    }
    internal static Box Geometry(nint root)
    {
        Program.Require(Owned(root)&&IsWindowVisible(root),"displayed HWND must belong to this fixture");
        if(!GetClientRect(root,out var c)||!GetWindowRect(root,out var w))throw new Win32Exception();
        var p=new POINT(0,0);
        Program.Require(ClientToScreen(root,ref p),"cannot determine original client origin");
        int wi=c.R-c.L,he=c.B-c.T,dpi=(int)GetDpiForWindow(root);
        Program.Require(wi>=400&&he>=300&&wi<=2560&&he<=1600&&dpi>0 &&
            p.X==w.L&&p.Y==w.T&&wi==w.R-w.L&&he==w.B-w.T,
            "Focus raster gate requires fully visible borderless native surface");
        return new(p.X,p.Y,wi,he,dpi);
    }
    internal static byte[] Capture(nint hwnd,Box rect)
    {
        void Verify()
        {
            Program.Require(Geometry(hwnd)==rect,"visible Focus changed screen footprint");
            for(int y=4;y<=rect.Height-4;y+=Math.Max(1,(rect.Height-8)/4))
            for(int x=4;x<=rect.Width-4;x+=Math.Max(1,(rect.Width-8)/8))
                Program.Require(GetAncestor(WindowFromPoint(new POINT(rect.Left+x,rect.Top+y)),2)==hwnd,
                    "test-owned raster is occluded; no substituted offscreen capture");
        }
        Verify();
        Marshal.ThrowExceptionForHR(DwmFlush());
        Verify();
        var screen=GetDC(0);
        Program.Require(screen!=0,"screen DC unavailable");
        nint mem=0,bitmap=0,previous=0;
        try {
            mem=CreateCompatibleDC(screen);
            Program.Require(mem!=0,"compatible screen DC unavailable");
            var header=new INFO {Size=(uint)Marshal.SizeOf<INFO>(),Width=rect.Width,Height=-rect.Height,Planes=1,Depth=32};
            bitmap=CreateDIBSection(mem,ref header,0,out var pixels,0,0);
            Program.Require(bitmap!=0&&pixels!=0,"cannot allocate test-owned raster");
            previous=SelectObject(mem,bitmap);
            Program.Require(previous!=0&&previous!=-1,"cannot bind test-owned raster");
            if(!BitBlt(mem,0,0,rect.Width,rect.Height,screen,rect.Left,rect.Top,0x40cc0020) || !GdiFlush())
                throw new Win32Exception(Marshal.GetLastWin32Error(),"visible DWM desktop readback");
            var rgb=new byte[checked(rect.Width*rect.Height*4)];
            Marshal.Copy(pixels,rgb,0,rgb.Length);
            for(int i=3;i<rgb.Length;i+=4)rgb[i]=255; // opaque composed SDR, no inferred alpha content.
            Verify();
            return rgb;
        } finally {
            if(previous!=0&&previous!=-1)SelectObject(mem,previous);
            if(bitmap!=0)DeleteObject(bitmap);
            if(mem!=0)DeleteDC(mem);
            ReleaseDC(0,screen);
        }
    }
    internal static int CountRgbChanges(byte[] a,byte[] b,int width,int height,int topRows)
    {
        Program.Require(a.Length==b.Length && a.Length==width*height*4,"wrong frame pair");
        int n=0;
        for(int i=0;i<width*topRows*4;i+=4)
            if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;
        return n;
    }
    internal static void WriteBmp(string path,int w,int h,byte[] bgra)
    {
        using var b=new BinaryWriter(File.Create(path));
        b.Write((ushort)0x4d42);b.Write(54+bgra.Length);b.Write(0);b.Write(54);
        b.Write(40);b.Write(w);b.Write(-h);b.Write((ushort)1);b.Write((ushort)32);
        b.Write(0);b.Write(bgra.Length);b.Write(0);b.Write(0);b.Write(0);b.Write(0);b.Write(bgra);
    }
}
