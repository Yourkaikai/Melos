using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class FlyoutMotionTests
{
    [STATestMethod]
    public void ReopeningAtPartialOpacityCancelsThePendingHideWithoutFlashing()
    {
        var surface = new Border { Opacity = 0.58 };
        var scale = new ScaleTransform(0.99, 0.99);
        surface.RenderTransform = scale;
        using var host = new HwndSource(new HwndSourceParameters("Flyout animation test")
        {
            Width = 1, Height = 1, PositionX = -32000, PositionY = -32000,
            WindowStyle = unchecked((int)0x90000000), // WS_VISIBLE | WS_POPUP
            ExtendedWindowStyle = 0x08000080 // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
        });
        host.RootVisual = surface;
        var motion = MotionPolicy.Resolve(true, false, false);
        var hidden = false;
        FlyoutMotion.SetOpen(surface, scale, motion, false, () => hidden = true);
        var interruptedOpacity = surface.Opacity;
        FlyoutMotion.SetOpen(surface, scale, motion, true);
        Assert.AreEqual(interruptedOpacity, surface.Opacity, 0.002);
        Assert.IsTrue(surface.Opacity > 0 && surface.Opacity < 1);

        var frame = new DispatcherFrame();
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            if ((surface.HasAnimatedProperties || scale.HasAnimatedProperties) && elapsed.Elapsed < TimeSpan.FromSeconds(3)) return;
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);

        Assert.IsFalse(hidden);
        Assert.AreEqual(1d, surface.Opacity);
        Assert.AreEqual(1d, scale.ScaleX);
        Assert.IsFalse(surface.HasAnimatedProperties || scale.HasAnimatedProperties);
    }

    [STATestMethod]
    public void ReducedMotionOnlyFadesAndInstantModeCompletesSynchronously()
    {
        var surface = new Border();
        var scale = new ScaleTransform();
        var reduced = MotionPolicy.Resolve(true, true, false);
        FlyoutMotion.PrepareEntrance(surface, scale, reduced);
        Assert.AreEqual(0d, surface.Opacity);
        Assert.AreEqual(1d, scale.ScaleX);
        FlyoutMotion.SetOpen(surface, scale, reduced, true);
        Assert.IsTrue(surface.HasAnimatedProperties);
        Assert.IsFalse(scale.HasAnimatedProperties);

        var instant = MotionPolicy.Resolve(false, false, false);
        FlyoutMotion.PrepareEntrance(surface, scale, instant);
        Assert.AreEqual(1d, surface.Opacity);
        var hidden = false;
        FlyoutMotion.SetOpen(surface, scale, instant, false, () => hidden = true);
        Assert.IsTrue(hidden);
        Assert.AreEqual(0d, surface.Opacity);
        Assert.IsFalse(surface.HasAnimatedProperties || scale.HasAnimatedProperties);
    }
}
