using System.Runtime.InteropServices;
using Accessibility;
using AFMediaBar.Classes.Interop;
using Rect = System.Drawing.Rectangle;

namespace AFMediaBar.Classes.Services;

internal static class QQMusicRemovalConfirmation
{
    internal const string Prompt = "确定删除歌单歌曲？若由于误操作删除歌曲，可以通过右键点击【恢复歌单】按钮进行恢复。";
    private const int TextRole = 41;
    private const int ButtonRole = 43;

    internal sealed record Element(IAccessible Node, int ChildId)
    {
        internal Rect Bounds()
        {
            Node.accLocation(out var x, out var y, out var width, out var height, ChildId);
            return new(x, y, width, height);
        }
    }

    internal sealed record Button(Element Confirm, Element Cancel, Element Root)
    {
        internal bool TryInvoke(nint hwnd, Func<bool> stillOurRequest)
        {
            try
            {
                if (!stillOurRequest()) return false;
                try { Confirm.Node.accDoDefaultAction(Confirm.ChildId); }
                catch (Exception ex) when (ex is NotImplementedException || ex.HResult == unchecked((int)0x80004001))
                {
                    // QQ 22.82 supplies real MSAA text and button geometry but returns E_NOTIMPL
                    // for its default action and no element from accHitTest.
                    if (!GetClientRect(hwnd, out var area) ||
                        !TryGetClientPoint(Root.Bounds(), Confirm.Bounds(), Cancel.Bounds(),
                            area.Right, area.Bottom, out var point) || !stillOurRequest()) return false;
                    int xy = point.X | (point.Y << 16);
                    PostMessage(hwnd, 0x0200, 0, xy);
                    if (!PostMessage(hwnd, NativeMethods.WM_LBUTTONDOWN, 1, xy)) return false;
                    return PostMessage(hwnd, NativeMethods.WM_LBUTTONUP, 0, xy);
                }
                return true;
            }
            catch (Exception ex) when (IsProviderError(ex))
            {
                return false;
            }
        }
    }

    internal static bool TryGetClientPoint(Rect root, Rect confirm, Rect cancel,
        int clientWidth, int clientHeight, out NativeMethods.POINT point)
    {
        point = default;
        if (root.Width <= 0 || root.Height <= 0 || clientWidth <= 0 || clientHeight <= 0 ||
            clientWidth > short.MaxValue || clientHeight > short.MaxValue ||
            confirm.Width <= 0 || confirm.Height <= 0 || cancel.Width <= 0 || cancel.Height <= 0 ||
            !root.Contains(confirm) || !root.Contains(cancel) || confirm.IntersectsWith(cancel)) return false;

        // Both axes must agree on the scaling between the accessibility provider and
        // this HWND's client rectangle, allowing one pixel of rounding at each edge.
        if (Math.Abs((double)clientWidth * root.Height / root.Width - clientHeight) > 2) return false;
        point.X = (int)Math.Round((confirm.Left - root.Left + confirm.Width / 2d) * clientWidth / root.Width);
        point.Y = (int)Math.Round((confirm.Top - root.Top + confirm.Height / 2d) * clientHeight / root.Height);
        return point.X >= 0 && point.X < clientWidth && point.Y >= 0 && point.Y < clientHeight;
    }

    // QQ's UIA tree is empty. In MSAA the confirmation is a child ID of its
    // container, while the prompt text can be an accessible object of its own.
    internal static Button? FindButton(nint hwnd)
    {
        var iid = typeof(IAccessible).GUID;
        try
        {
            if (AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var root) != 0 || root is null)
                return null;
            bool exactPrompt = false;
            var buttons = new List<Element>();
            Element? cancel = null;
            Visit(root, 0, 0, null);
            return exactPrompt && cancel != null && buttons.Count == 1 ? new(buttons[0], cancel, new(root, 0)) : null;

            void Visit(IAccessible node, int id, int depth, Element? parentButton)
            {
                if (depth > 16) return;
                var role = Convert.ToInt32(node.get_accRole(id));
                if (role == ButtonRole) parentButton = new(node, id);
                if (role is TextRole or ButtonRole)
                {
                    string? name;
                    try { name = node.get_accName(id); }
                    catch (NotImplementedException) { name = null; }
                    if (role == TextRole && name == Prompt) exactPrompt = true;
                    if (name == "取消") cancel = parentButton;
                    if (role == ButtonRole && name == "确定" &&
                        (Convert.ToInt32(node.get_accState(id)) & 1) == 0)
                        buttons.Add(new(node, id));
                }
                if (id != 0 || node.accChildCount is not (> 0 and <= 64)) return;
                var children = new object[node.accChildCount];
                if (AccessibleChildren(node, 0, children.Length, children, out var count) < 0) return;
                foreach (var child in children.Take(count))
                {
                    if (child is IAccessible accessible) Visit(accessible, 0, depth + 1, parentButton);
                    else if (child is int childId && childId > 0) Visit(node, childId, depth + 1, parentButton);
                }
            }
        }
        catch (Exception ex) when (IsProviderError(ex))
        {
            return null;
        }
    }

    private static bool IsProviderError(Exception ex) =>
        ex is COMException or InvalidComObjectException or NotImplementedException or ArgumentException or
            UnauthorizedAccessException or InvalidCastException;

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint hwnd, uint objectId, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IAccessible? accessible);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int received);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out NativeMethods.RECT rect);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint hwnd, int message, nint wParam, nint lParam);
}
