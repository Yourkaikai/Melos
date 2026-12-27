using System.Windows.Interop;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>跨屏移动不能让被动窗口接管键盘。 / Passive windows must not take the keyboard when moving across screens.</summary>
[TestClass]
public sealed class PassiveWindowDpiTests
{
    private static string Source(string path) => File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "../../../../../src/AFMediaBar", path));

    [TestMethod]
    public void Bug992_TheEnlargedDeckClosesBeforeASettingsMove()
    {
        var source = Source("Views/Windows/DesktopMusicCardWindow.xaml.cs");
        int start = source.IndexOf("bool shouldReposition =", StringComparison.Ordinal);
        int close = source.IndexOf("if (shouldReposition) CloseTurntableZoom();", start, StringComparison.Ordinal);
        int move = source.IndexOf("RestorePosition(settings);", start, StringComparison.Ordinal);
        Assert.IsTrue(start > 0 && close > start && move > close);
    }

    [STATestMethod]
    public void Bug965_ResizeAndZoomReassertTheWholeTargetWithoutShowingTheWindow()
    {
        using var hidden = new HwndSource(new HwndSourceParameters("hidden card bounds", 858, 450)
        {
            WindowStyle = unchecked((int)0x80000000), PositionX = -382, PositionY = 200
        });
        Assert.IsTrue(DesktopCardNativePlacement.Apply(hidden.Handle, new System.Windows.Rect(-382, 200, 382, 200)));
        Assert.IsTrue(NativeMethods.GetWindowRect(hidden.Handle, out var bounds));
        Assert.AreEqual(-382, bounds.Left);
        Assert.AreEqual(0, bounds.Right);
        Assert.AreEqual(200, bounds.Bottom - bounds.Top);
        Assert.IsFalse(NativeMethods.IsWindowVisible(hidden.Handle));
        var zoom = Source("Views/Windows/DesktopMusicCardWindow.TurntableZoom.cs");
        var stage = Source("Views/Windows/DesktopCardResizeStageWindow.cs");
        StringAssert.Contains(zoom, "WindowHelper.SetNoActivate(host)");
        StringAssert.Contains(stage, "WindowHelper.SetNoActivate(this)");
        StringAssert.Contains(zoom, "DesktopCardNativePlacement.Apply(");
        StringAssert.Contains(stage, "DesktopCardNativePlacement.Apply(");
    }

    [TestMethod]
    public void Bug929_StartupNeverActivatesTheTrayHostOrRestoredDesktopCard()
    {
        var host = System.Xml.Linq.XElement.Parse(Source("Views/Windows/MainWindow.xaml"));
        Assert.AreEqual("False", host.Attribute("ShowActivated")?.Value);
        var startup = Source("Views/Windows/MainWindow.xaml.cs");
        StringAssert.Contains(startup, "SyncDesktopMusicCardWindow(SettingsManager.Current.DesktopCard, onStartup: true)");
        StringAssert.Contains(startup, "card.ShowCard(onStartup)");
        var card = Source("Views/Windows/DesktopMusicCardWindow.xaml.cs");
        int restoring = card.IndexOf("_restoringOnStartup = true", StringComparison.Ordinal);
        Assert.IsTrue(restoring > 0);
        int passive = card.IndexOf("ShowActivated = false", restoring, StringComparison.Ordinal);
        int show = card.IndexOf("Show();", restoring, StringComparison.Ordinal);
        int clear = card.IndexOf("_restoringOnStartup = false", restoring, StringComparison.Ordinal);
        Assert.IsTrue(passive > restoring && passive < show && show < clear);
        StringAssert.Contains(card, "ShowActivated = !pass && !_isAutoSecondarySession && !_restoringOnStartup");
    }

    [TestMethod]
    public void Bug183_OnlyThePassiveWindowsActivationMayBeVetoed()
    {
        const int activate = 5;
        Assert.IsTrue(WindowHelper.IsPassiveActivation(activate, 12, 12));
        Assert.IsFalse(WindowHelper.IsPassiveActivation(activate, 13, 12));
        Assert.IsFalse(WindowHelper.IsPassiveActivation(activate, 0, 0));
        foreach (int code in new[] { -1, 0, 1, 2, 3, 4, 6, 7, 8, 9 })
            Assert.IsFalse(WindowHelper.IsPassiveActivation(code, 12, 12));
    }

    [TestMethod]
    public void Bug183_DpiProtectionIsLocalToTheCurrentDispatchAndDoesNotInterceptInput()
    {
        string helper = Source("Classes/Utils/WindowHelper.cs");
        StringAssert.Contains(helper, "source.DpiChanged += OnPassiveWindowDpiChanged");
        StringAssert.Contains(helper, "GetWindowLong(target, GWL_EXSTYLE) & WS_EX_NOACTIVATE");
        StringAssert.Contains(helper, "SetWindowsHookEx(whCbt, callback, 0, GetCurrentThreadId())");
        StringAssert.Contains(helper, "CallNextHookEx(0, code, window, data)");
        StringAssert.Contains(helper, "UnhookWindowsHookEx(pending)");
        StringAssert.Contains(helper, "InvokeAsync(Release, DispatcherPriority.Send)");
        StringAssert.Contains(helper, "cleanup.Aborted +=");
        StringAssert.Contains(Source("Views/Windows/TrackChangeNotificationWindow.xaml.cs"), "WindowHelper.SetNoActivate(this)");
    }

    [TestMethod]
    public void Bug589_TrayAndCapsulePreviewsShareTheDpiActivationGuard()
    {
        var host = Source("Views/Windows/TrayTrackPreview.cs");
        var factory = host[host.IndexOf("internal static Window CreateWindow(", StringComparison.Ordinal)..];
        int guard = factory.IndexOf("WindowHelper.SetNoActivate(window)", StringComparison.Ordinal);
        Assert.IsTrue(guard > 0 && guard < factory.IndexOf("return window;", StringComparison.Ordinal));
        StringAssert.Contains(host, "WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT");
        foreach (string file in new[] { "TaskbarWindow.CardPull.cs", "TaskbarWindow.CapsuleGuide.cs" })
            StringAssert.Contains(Source("Views/Windows/" + file), "TrayTrackPreview.CreateWindow(");
    }

    [TestMethod]
    public void Bug184_SecondaryCardInstallsProtectionBeforeItsFirstMixedDpiMove()
    {
        string card = Source("Views/Windows/DesktopMusicCardWindow.xaml.cs");
        string opening = card[card.IndexOf("private void ShowAutoSecondary(", StringComparison.Ordinal)..];
        int handle = opening.IndexOf("interop.EnsureHandle()", StringComparison.Ordinal);
        int passive = opening.IndexOf("ApplyDesktopInteraction()", StringComparison.Ordinal);
        int auto = opening.IndexOf("_isAutoSecondarySession = true", StringComparison.Ordinal);
        Assert.IsTrue(auto >= 0 && auto < handle);
        StringAssert.Contains(card, "ResolveDesktopInputStyle(current, pass, _isAutoSecondarySession)");
        StringAssert.Contains(card, "ShowActivated = !pass && !_isAutoSecondarySession");
        int placement = opening.IndexOf("ApplyDesktopCardSettings(", StringComparison.Ordinal);
        int show = opening.IndexOf("Show();", StringComparison.Ordinal);
        Assert.IsTrue(handle > 0 && handle < passive && passive < placement && placement < show);
        Assert.IsFalse(opening[..handle].Contains("PlaceForAutoSecondarySession(", StringComparison.Ordinal));
        StringAssert.Contains(opening[..handle], "ShowActivated = false");
        StringAssert.Contains(card, "source.DpiChanged += WindowHelper.OnPassiveWindowDpiChanged");
        StringAssert.Contains(card, "_hwndSource.DpiChanged -= WindowHelper.OnPassiveWindowDpiChanged");
        var promote = opening[opening.IndexOf("internal void PromoteAutoSecondaryToUserOwned", StringComparison.Ordinal)..];
        int owned = promote.IndexOf("_isAutoSecondarySession = false", StringComparison.Ordinal);
        Assert.IsTrue(owned > 0 && owned < promote.IndexOf("ApplyDesktopInteraction()", StringComparison.Ordinal));
    }
}
