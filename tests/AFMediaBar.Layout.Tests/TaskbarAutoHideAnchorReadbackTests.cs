using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class TaskbarAutoHideAnchorReadbackTests
{
    [TestMethod]
    public void StableShellAndSafeAnimatedCanvasCannotRevealBeforeNativeAlignment()
    {
        // The earlier BUG-004 tests assume the hwnd write landed. Model a stable reveal while the
        // pending WPF resize has already reported a safe canvas but the hwnd is still displaced.
        var screen = new Rect(0, 0, 1920, 1080);
        var shell = Box(0, 1032, 1920, 1080);
        var motion = TaskbarMotionPolicy.Observe(default, shell, screen, LayoutOrientation.Horizontal);
        Assert.IsFalse(motion.IsMoving);
        Assert.IsFalse(motion.IsHidden);
        Assert.AreEqual(TaskbarHostVisibility.Collapsed, Resolve(motion, safeCanvas:true, verified:false),
            "An independently unverified HWND must not be revealed by resize playback.");
        Assert.AreEqual(TaskbarHostVisibility.Visible, Resolve(motion, safeCanvas:true, verified:true),
            "Valid regular/reopened taskbar must still become visible.");
        Assert.AreEqual(TaskbarHostVisibility.Collapsed, Resolve(motion, safeCanvas:false, verified:true),
            "An aligned HWND alone does not make a layout safe.");
        Assert.AreEqual(TaskbarHostVisibility.Collapsed, Resolve(motion, safeCanvas:true, verified:true,restLayerEmpty:true));
    }

    [TestMethod]
    [DataRow("bottom", 100, 0, 0)]
    [DataRow("top", 125, -1920, -180)]
    [DataRow("left", 150, -2560, 0)]
    [DataRow("right", 175, 1920, -1440)]
    public void ModelRepeatedRevealAcrossEdgesAndDpis(string edge,int scale,int left,int top)
    {
        // Deliberately modeled physical rectangles, NOT OS DPI/monitor configuration.
        var monitor = new Rect(left, top, 1920, 1080);
        int thick = 48 * scale / 100;
        int dx = edge switch { "left" => -thick + 2, "right" => thick - 2, _ => 0 };
        int dy = edge switch { "top" => -thick + 2, "bottom" => thick - 2, _ => 0 };
        bool horizontal = dx == 0;
        var orientation = horizontal ? LayoutOrientation.Horizontal : LayoutOrientation.Vertical;
        var shown = edge switch {
            "top" => Box(left, top, left+1920, top+thick),
            "left" => Box(left, top, left+thick, top+1080),
            "right" => Box(left+1920-thick, top, left+1920, top+1080),
            _ => Box(left, top+1080-thick, left+1920, top+1080)
        };
        var hidden = Move(shown, dx, dy);
        var intermediate = Move(shown, dx/2, dy/2);
        var motion = TaskbarMotionPolicy.Observe(default, shown, monitor, orientation);
        for (int cycle = 1; cycle <= 20; cycle++)
        {
            motion = TaskbarMotionPolicy.Observe(motion, intermediate, monitor, orientation);
            Assert.AreEqual(TaskbarHostVisibility.Collapsed, Resolve(motion,true,true));
            motion = TaskbarMotionPolicy.Observe(motion, hidden, monitor, orientation);
            for (int i=0;i<TaskbarMotionPolicy.RequiredStableSamples;i++)
                motion = TaskbarMotionPolicy.Observe(motion, hidden, monitor, orientation);
            Assert.IsTrue(motion.IsHidden);
            Assert.AreEqual(TaskbarHostVisibility.Collapsed, Resolve(motion,true,false));
            motion = TaskbarMotionPolicy.Observe(motion, intermediate, monitor, orientation);
            motion = TaskbarMotionPolicy.Observe(motion, shown, monitor, orientation);
            for (int i=0;i<TaskbarMotionPolicy.RequiredStableSamples;i++)
                motion = TaskbarMotionPolicy.Observe(motion, shown, monitor, orientation);
            Assert.IsFalse(motion.IsHidden);
            Assert.IsFalse(motion.IsMoving);

            var viewport = Box(shown.Left+5, shown.Top+6, shown.Right-5, shown.Bottom-7);
            var shiftedChild = Move(viewport, 0, -8);
            Assert.IsFalse(TaskbarWindow.IsChildRectAlignedWithTaskbar(shiftedChild, viewport));
            Assert.AreEqual(TaskbarHostVisibility.Collapsed, Resolve(motion,true,false), "Old cached geometry remains unsafe on cycle "+cycle);
            Assert.IsTrue(TaskbarWindow.IsChildRectAlignedWithTaskbar(viewport, viewport));
            Assert.AreEqual(TaskbarHostVisibility.Visible, Resolve(motion,true,true));
        }
    }

    [TestMethod]
    public void NativeLocalHwndRemainsInParentClientAcrossRepeatedMovesAndReopen()
    {
        RunSta(() =>
        {
            // Native hidden HWNDs owned by this test. This is not Explorer or a physical DPI test.
            using var parent = new HwndSource(new HwndSourceParameters("Melos QA local parent")
            { Width=640, Height=120, PositionX=41, PositionY=230, WindowStyle=0x00cf0000 });
            for (int lifetime=0; lifetime<2; lifetime++)
            {
                using var child = new HwndSource(new HwndSourceParameters("Melos QA local child")
                { Width=10, Height=10, WindowStyle=0x40000000, ParentWindow=parent.Handle });
                for (int cycle=0; cycle<12; cycle++)
                {
                    int y = cycle % 2 == 0 ? 260 : 296;
                    const uint flags = SWP_NOACTIVATE | SWP_NOZORDER;
                    Assert.IsTrue(SetWindowPos(parent.Handle,0,40+cycle,y,640,120,flags));
                    Assert.IsTrue(GetClient(parent.Handle, out var area));
                    Assert.IsTrue(SetWindowPos(child.Handle,0,0,-8,area.Right,area.Bottom,flags));
                    POINT origin=default;
                    Assert.IsTrue(MapClientOrigin(parent.Handle,ref origin));
                    var viewport=Box(origin.X,origin.Y,origin.X+area.Right,origin.Y+area.Bottom);
                    Assert.IsTrue(GetWindowRect(child.Handle,out var offset));
                    Assert.IsFalse(TaskbarWindow.IsChildRectAlignedWithTaskbar(offset,viewport));
                    Assert.IsTrue(TaskbarDockService.SetWindowPositionCore(child.Handle,parent.Handle,640,120,GetClient,SetWindowPos));
                    Assert.IsTrue(GetWindowRect(child.Handle,out var observed));
                    Assert.IsTrue(TaskbarWindow.IsChildRectAlignedWithTaskbar(observed,viewport));
                    Assert.AreEqual(viewport.Top,observed.Top);
                }
            }
        });
    }

    [TestMethod]
    public void HostAndAnimationShareMeasuredClientPlacement_NotOnlyRequestedCoordinates()
    {
        string root = FindRoot();
        string source = File.ReadAllText(Path.Combine(root,"src","AFMediaBar","Views","Windows","TaskbarWindow.xaml.cs"));
        int calc = source.IndexOf("private void CalculateAndSetPosition", StringComparison.Ordinal);
        int place = source.IndexOf("RECT barRect = PositionBar(", calc, StringComparison.Ordinal);
        Assert.IsTrue(calc>=0 && place>calc);
        StringAssert.Contains(source[calc..place], "ConfirmNativeTaskbarPlacement(");
        StringAssert.Contains(source, "TaskbarHostVisibilityPolicy.ResolveForPlacement(");
        int anim = source.IndexOf("private RECT PositionBar(",StringComparison.Ordinal);
        int geometry = source.IndexOf("Canvas.SetTop(MediaControl",anim,StringComparison.Ordinal);
        Assert.IsTrue(anim>=0 && geometry>anim);
        StringAssert.Contains(source[anim..geometry], "TryGetConfirmedTaskbarViewport(");
    }

    private static TaskbarHostVisibility Resolve(TaskbarMotionState motion,bool safeCanvas,bool verified,bool restLayerEmpty=false)
    {
        // Run the same regression on exact V1.4.2. Without the new overload we invoke the old caller's
        // existing safe-canvas-only behavior; this is not an assertion that a library symbol merely exists.
        var enhanced=typeof(TaskbarHostVisibilityPolicy).GetMethod("ResolveForPlacement",BindingFlags.Static|BindingFlags.NonPublic);
        return enhanced is null
            ? (safeCanvas ? TaskbarHostVisibilityPolicy.Resolve(motion,restLayerEmpty) : TaskbarHostVisibility.Collapsed)
            : (TaskbarHostVisibility)enhanced.Invoke(null,[motion,restLayerEmpty,safeCanvas,verified])!;
    }
    private static RECT Box(int l,int t,int r,int b)=>new(){Left=l,Top=t,Right=r,Bottom=b};
    private static RECT Move(RECT x,int dx,int dy)=>Box(x.Left+dx,x.Top+dy,x.Right+dx,x.Bottom+dy);
    private static string FindRoot()
    {
        for (var d=new DirectoryInfo(AppContext.BaseDirectory);d is not null;d=d.Parent)
            if(File.Exists(Path.Combine(d.FullName,"src","AFMediaBar.slnx")))return d.FullName;
        throw new DirectoryNotFoundException("Expected source checkout.");
    }
    private static void RunSta(Action body)
    {
        ExceptionDispatchInfo? failure=null;
        var thread=new Thread(()=>{try{body();}catch(Exception e){failure=ExceptionDispatchInfo.Capture(e);}}){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(12)),"Own HWND test did not finish.");
        failure?.Throw();
    }
    [DllImport("user32.dll",EntryPoint="GetClientRect")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClient(IntPtr hwnd,out RECT rect);
    [DllImport("user32.dll",EntryPoint="ClientToScreen")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool MapClientOrigin(IntPtr hwnd,ref POINT point);
}
