using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>开始菜单悬停提示不会接管输入。 / Hover feedback must not take ownership of taskbar clicks.</summary>
[TestClass]
public sealed class MenuCursorTests
{
    [TestMethod]
    [DataRow(-3840, -2160)]
    [DataRow(70200, 50000)]
    [DataRow(0, 0)]
    public void Bug1467_PointsAreLocalToTheVisibleCrop(int x, int y)
    {
        RECT crop = new() { Left = x, Top = y, Right = x + 614, Bottom = y + 63 };
        int At(int dx, int dy) => MenuFrameCursor.Pixel(crop, new POINT { X = x + dx, Y = y + dy });
        Assert.AreEqual(1, At(0, 0));
        Assert.AreNotEqual(At(1, 0), At(0, 1));
        Assert.AreNotEqual(0, At(613, 62));
        Assert.AreEqual(0, At(-1, 0));
        Assert.AreEqual(0, At(614, 0));
        Assert.AreEqual(0, At(0, -1));
        Assert.AreEqual(0, At(0, 63));
        Assert.AreEqual(0, MenuFrameCursor.Pixel(crop, new POINT { X = int.MinValue, Y = int.MaxValue }));
    }

    [TestMethod]
    public void Bug1467_DelayedAndWrongWindowRepliesCannotOfferAHand()
    {
        var hover = new MenuFrameCursor.Hover();
        var first = hover.Request(81, 0);
        Assert.IsTrue(first > 0);
        Assert.AreEqual(0, hover.Request(82, 25));
        hover.Accept(first + 1, 81, 26);
        Assert.IsFalse(hover.Approved(81, 27));
        hover.Accept(first, 82, 28);
        Assert.IsFalse(hover.Approved(82, 29));
        var second = hover.Request(82, 30);
        Assert.AreNotEqual(first, second);
        hover.Accept(second, 82, 130);
        Assert.IsFalse(hover.Approved(82, 131));
        int third = hover.Request(82, 134);
        hover.Clear();
        var nextOpening = hover.Request(82, 135);
        hover.Accept(third, 82, 136);
        Assert.IsFalse(hover.Approved(82, 137));
        hover.Accept(nextOpening, 82, 138);
        Assert.IsTrue(hover.Approved(82, 139));
        Assert.IsFalse(hover.Approved(83, 140));
        Assert.IsFalse(hover.Approved(82, 255));
    }

    [TestMethod]
    public void Bug1467_StationaryPointerRechecksIfTheButtonBecameDisabled()
    {
        var hover = new MenuFrameCursor.Hover();
        int show = hover.Request(72, 0);
        hover.Accept(show, 72, 1);
        Assert.IsTrue(hover.Approved(72, 30));
        Assert.AreEqual(0, hover.Request(72, 31));
        var again = hover.Request(72, 48);
        Assert.IsTrue(again > 0);
        hover.Accept(again, 0, 49);
        Assert.IsFalse(hover.Approved(72, 50));
        Assert.IsFalse(hover.Approved(0, 50));
        int pending = hover.Request(72, 97);
        int retry = hover.Request(72, 197);
        Assert.AreNotEqual(pending, retry);
        hover.Accept(pending, 72, 198);
        Assert.IsFalse(hover.Approved(72, 199));
        hover.Accept(retry, 72, 200);
        Assert.IsTrue(hover.Approved(72, 201));
        hover.Request(0, 202);
        Assert.IsFalse(hover.Approved(72, 203));
    }

    [TestMethod]
    public void Bug1467_ShellCursorUsesOnlyTheExistingPassiveSurface()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar");
        string Read(string file) => File.ReadAllText(Path.Combine(root, file));
        string cursor = Read("Classes/Services/Taskbar/MenuFrameCursor.cs");
        string input = Read("Views/Windows/TaskbarWindow.MenuInput.cs");
        string reply = input.Split("private void ReplyToMenuCursor(")[1].Split("private MenuPress?")[0];
        StringAssert.Contains(reply, "session.OwnsSurface(surface)");
        StringAssert.Contains(reply, "GetParent(surface) != dock.Tray");
        StringAssert.Contains(reply, "MediaControl.MenuHit(");
        StringAssert.Contains(cursor, "GetAncestor(WindowFromPoint(p), GA_ROOT) != frame.Tray");
        StringAssert.Contains(cursor, "GetCapture() != 0");
        StringAssert.Contains(cursor, "GetCursor() == _arrow");
        StringAssert.Contains(cursor, "GetCursor() == _hand");
        foreach (var hazard in new[] { "SetSystemCursor", "SetCursorPos", "AttachThreadInput", "SendInput(",
                 "SendMessage(", "SetWindowsHookEx", "SetCapture(", "OverrideCursor", "InvokeMenuHit(" })
            Assert.IsFalse((cursor + reply).Contains(hazard), hazard);
    }
}
