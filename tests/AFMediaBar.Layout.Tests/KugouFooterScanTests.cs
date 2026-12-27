using System.Reflection;
using System.Runtime.InteropServices;
using Accessibility;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>用进程内无障碍树检查酷狗底栏选取顺序。/ Exercise KuGou footer selection with an in-process accessibility tree.</summary>
[TestClass]
public sealed class KugouFooterScanTests
{
    private static readonly Func<IAccessible, int, CancellationToken, ICollection<IAccessible>, IAccessible?> FindFooter =
        typeof(KugouClientControls).GetMethod("FindFooter", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<IAccessible, int, CancellationToken, ICollection<IAccessible>, IAccessible?>>();

    [STATestMethod]
    public void Bug070_SearchesVisibleSubtreesBeforeHiddenCandidatesAndVisitsThemOnlyOnMiss()
    {
        var visible = new Node(new Node { IsProgress = true });
        var hidden = new Node(new Node { IsProgress = true }) { State = 0x8001 };
        // Children are visited in reverse. Diving into the hidden node first would find a different slider.
        var acquired = new List<IAccessible>();
        var result = FindFooter(new Node(visible, hidden), 3, CancellationToken.None, acquired);
        Assert.AreSame(visible, result);
        Assert.AreEqual(0, hidden.ChildrenRead, "The hidden subtree must be skipped, not just deprioritized after reading it.");

        acquired.Clear();
        Assert.AreSame(hidden, FindFooter(new Node(new Node(), hidden), 3, CancellationToken.None, acquired));
        Assert.IsTrue(hidden.ChildrenRead > 0);
    }

    [STATestMethod]
    public void Bug1373_TransportCanExposeClockAsValueOrNestedNextToItsButtons()
    {
        var play = new Node { Role = 43, Label = "暂停" };
        var next = new Node { Role = 43, Label = "下一首" };
        var clock = new Node { Role = 41, Label = "播放时间", ClockValue = "01:13 / 03:25" };
        var ordinary = new Node { Role = 41, Label = "01:13 / 03:25" };
        var slider = new Node { IsProgress = true };
        var acquired = new List<IAccessible>();
        foreach (var panel in new[] { new Node(slider, clock), new Node(play, next, new Node(ordinary)),
            new Node(play, next, clock) })
        {
            Assert.IsTrue(KugouClientControls.TryReadCaptionPanel(new Node(panel), CancellationToken.None,
                acquired, out var position, out var duration, out var conflict));
            Assert.AreEqual(73d, position);
            Assert.AreEqual(205d, duration);
            Assert.IsFalse(conflict);
        }
        var other = new Node { Role = 41, Label = "00:22 / 04:00" };
        foreach (var panel in new[] { new Node(play, next, new Node(ordinary) { Label = "内嵌页" }),
            new Node(play, next, new Node(ordinary, other)), new Node(play, new Node(ordinary)),
            new Node(ordinary), new Node(play, next, new Node(ordinary) { Label = "播放列表" }) })
            Assert.IsFalse(KugouClientControls.TryReadCaptionPanel(new Node(panel), CancellationToken.None,
                acquired, out _, out _, out _));
    }

    [STATestMethod]
    public void Bug936_ExpandedTransportClockWithoutSliderIsReadOnlyAndNotAPlaylistTime()
    {
        var elapsed = new Node { Role = 41, Label = "01:13 / 03:25" };
        var play = new Node { Role = 43, Label = "暂停" };
        var next = new Node { Role = 43, Label = "下一首" };
        var details = new Node(play, next, elapsed);
        var acquired = new List<IAccessible>();
        var root = new Node(details, new Node(elapsed), new Node(play, elapsed));
        Assert.IsNull(FindFooter(root, 6, CancellationToken.None, acquired));
        Assert.IsTrue(KugouClientControls.TryReadCaptionPanel(root, CancellationToken.None, acquired,
            out var position, out var duration, out var conflict));
        Assert.AreEqual(73, position);
        Assert.AreEqual(205, duration);
        Assert.IsFalse(conflict);
        var sliderOnly = new Node(new Node { IsProgress = true });
        var mixed = new Node(details, sliderOnly);
        Assert.AreSame(sliderOnly, FindFooter(mixed, 6, CancellationToken.None, acquired));
        Assert.IsTrue(KugouClientControls.TryReadCaptionPanel(mixed, CancellationToken.None, acquired,
            out position, out duration, out conflict));
        Assert.AreEqual(73, position);
        Assert.AreEqual(205, duration);
        Assert.IsFalse(conflict);
        var other = new Node { Role = 41, Label = "00:51 / 03:04" };
        foreach (var nonPlayer in new[] { new Node(elapsed), new Node(play, elapsed),
            new Node(play, next, elapsed, other), new Node(details) { Label = "内嵌页" } })
            Assert.IsFalse(KugouClientControls.TryReadCaptionPanel(new Node(nonPlayer), CancellationToken.None,
                acquired, out _, out _, out _));
        Assert.IsFalse(KugouClientControls.TryReadCaptionPanel(new Node(details, new Node(play, next, elapsed, other)),
            CancellationToken.None, acquired, out _, out _, out conflict));
        Assert.IsTrue(conflict);
    }

    /// <summary>仅提供扫描所需的 MSAA 成员。/ Provide just the MSAA properties read by the footer scan.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Node(params Node[] children) : IAccessible
    {
        public int State { get; init; }
        public bool IsProgress { get; init; }
        public int Role { get; init; } = 10;
        public string Label { get; init; } = "容器";
        public int ChildrenRead { get; private set; }
        public int accChildCount { get { ChildrenRead++; return children.Length; } }
        public object get_accChild(object index) => children[(int)index - 1];
        public object get_accRole(object child) => IsProgress ? 51 : Role;
        public string get_accName(object child) => IsProgress ? "进度条" : Label;
        public object get_accState(object child) => State;
        public object accFocus => throw new NotSupportedException();
        public object accParent => throw new NotSupportedException();
        public object accSelection => throw new NotSupportedException();
        public string get_accDefaultAction(object child) => throw new NotSupportedException();
        public string get_accDescription(object child) => throw new NotSupportedException();
        public string get_accHelp(object child) => throw new NotSupportedException();
        public int get_accHelpTopic(out string file, object child) => throw new NotSupportedException();
        public string get_accKeyboardShortcut(object child) => throw new NotSupportedException();
        public string ClockValue { get; init; } = "";
        public string get_accValue(object child) => ClockValue;
        public void set_accName(object child, string value) => throw new NotSupportedException();
        public void set_accValue(object child, string value) => throw new NotSupportedException();
        public void accSelect(int flags, object child) => throw new NotSupportedException();
        public void accDoDefaultAction(object child) => throw new NotSupportedException();
        public object accNavigate(int direction, object start) => throw new NotSupportedException();
        public object accHitTest(int x, int y) => throw new NotSupportedException();
        public void accLocation(out int left, out int top, out int width, out int height, object child)
            => throw new NotSupportedException();
    }
}
