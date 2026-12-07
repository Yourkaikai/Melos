using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Accessibility;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using static AFMediaBar.Classes.Services.NetEaseClientFavorite;

namespace AFMediaBar.Classes.Services;

internal sealed record SodaClientReading(string Title, string Artist, double? Position, double? Duration,
    bool? IsPlaying, double? ProgressFraction = null, bool? Liked = null, bool Confirmed = false);

internal static class SodaClientControls
{
    private const int GroupRole = 20;
    private const int LinkRole = 30;
    private const int TextRole = 41;

    internal static SodaClientReading? Read(CancellationToken token) => Access(null, null, token);

    internal static SodaClientReading? Favorite(MediaSnapshot track, bool? target, CancellationToken token,
        bool? confirmation = null) =>
        Access(null, track.Title.Trim(), token, track.Artist.Trim(), target, confirmation);

    internal static bool Invoke(MediaTransportCommand command, string expectedTitle, CancellationToken token)
    {
        int button = command switch
        {
            MediaTransportCommand.Previous => 0,
            MediaTransportCommand.Play or MediaTransportCommand.Pause or MediaTransportCommand.TogglePlayPause => 1,
            MediaTransportCommand.Next => 2,
            _ => -1
        };
        return button >= 0 && !string.IsNullOrWhiteSpace(expectedTitle) &&
               Access(button, expectedTitle.Trim(), token) is not null;
    }

    private static SodaClientReading? Access(int? button, string? expectedTitle, CancellationToken token,
        string? favoriteArtist = null, bool? favoriteTarget = null, bool? confirmation = null)
    {
        var acquired = new List<IAccessible>();
        try
        {
            token.ThrowIfCancellationRequested();
            if (FindPlayer() is not { } player) return null;
            var iid = typeof(IAccessible).GUID;
            if (AccessibleObjectFromWindow(player.Renderer, unchecked((uint)-4), ref iid, out var root) != 0 ||
                root is null) return null;
            acquired.Add(root);
            // Chromium nests the application under the first child of its document wrappers. Extra
            // status nodes can be siblings. Avoid descending into recommendations or scrolling lyrics.
            var layout = new Node(root, acquired, token);
            Node? footer = null;
            for (var depth = 0; depth < 6; depth++)
            {
                footer = layout.ByClass("bottom-player");
                if (footer is not null) break;
                if (layout.At(0) is not { } inner) return null;
                layout = inner;
            }
            if (footer is null) return null;
            var controls = footer.ByClass("controls", "center")?.Children;
            if (controls is not [var previous, var toggle, var next] ||
                !IsButton(previous, false) || !IsButton(toggle, true) || !IsButton(next, false)) return null;

            var track = footer.HasClass("is-player") ? ExpandedTrack(layout) : CompactTrack(footer);
            if (track.Title.Length == 0) return null;

            if (favoriteArtist is not null)
            {
                if (track.Title != expectedTitle || track.Artist != favoriteArtist) return null;
                // The compact bar stays in the accessibility tree underneath the account dialog.
                if (layout.At(0)?.ByClass("douyin_login_new_class") is not null) return null;
                var confirmed = confirmation.HasValue && HasFavoriteConfirmation(layout, confirmation.Value);
                if (confirmation.HasValue && !confirmed)
                    return new(track.Title, track.Artist, null, null, null);
                var holder = footer.HasClass("is-player") ? ExpandedPlayerDetail(layout) : footer.ByClass("track");
                var heart = holder?.Children.Where(n => n.HasClass("button"))
                    .Select(n => n.ByClass("collect-root")).FirstOrDefault(n => n is not null);
                if (heart is null || heart.Accessible.get_accDefaultAction(0) != "click") return null;
                var liked = ReadHeart(heart, player.Host);
                if (liked.HasValue && favoriteTarget.HasValue && favoriteTarget != liked)
                {
                    token.ThrowIfCancellationRequested();
                    if (!BackgroundPlayerWindow.Owns(player.Host, player.Pid) ||
                        !BackgroundPlayerWindow.Owns(player.Renderer, player.Pid) ||
                        HasFavoriteConfirmation(layout, favoriteTarget.Value)) return null;
                    heart.Accessible.accDoDefaultAction(0);
                }
                return new(track.Title, track.Artist, null, null, null, Liked: liked, Confirmed: confirmed);
            }

            if (button is { } index)
            {
                if (!string.Equals(track.Title, expectedTitle, StringComparison.Ordinal) ||
                    !BackgroundPlayerWindow.Owns(player.Host, player.Pid) ||
                    !BackgroundPlayerWindow.Owns(player.Renderer, player.Pid)) return null;
                token.ThrowIfCancellationRequested();
                controls[index].Accessible.accDoDefaultAction(0);
                return new(track.Title, track.Artist, null, null, null);
            }

            var clock = footer.ByClass("actions-left")?.ByClass("indicator")?.Children
                .FirstOrDefault(n => n.Role == TextRole)?.Name;
            bool hasTime = KugouClientControls.TryReadClock(clock ?? string.Empty, out var position, out var duration);
            return new(track.Title, track.Artist, hasTime ? position : null, hasTime ? duration : null,
                null, ProgressFraction(footer));
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException or Win32Exception or
                                   InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            // The process or its accessibility document can disappear during a read or command.
            return null;
        }
        finally
        {
            ReleaseAccessibles(acquired);
        }
    }

    private static (nint Host, nint Renderer, int Pid)? FindPlayer()
    {
        (nint, nint, int)? result = null;
        nint host = 0;
        while ((host = NativeMethods.FindWindowEx(0, host, "Chrome_WidgetWin_1", "汽水音乐")) != 0)
        {
            if (NativeMethods.GetWindowThreadProcessId(host, out int pid) == 0 || pid <= 0) continue;
            using var process = Process.GetProcessById(pid);
            if (!string.Equals(process.ProcessName, "SodaMusic", StringComparison.OrdinalIgnoreCase)) continue;
            var renderer = NativeMethods.FindWindowEx(host, 0, "Chrome_RenderWidgetHostHWND", null);
            if (!BackgroundPlayerWindow.Owns(renderer, pid)) continue;
            // Two independent installations must never receive each other's transport commands.
            if (result.HasValue || NativeMethods.FindWindowEx(host, renderer, "Chrome_RenderWidgetHostHWND", null) != 0)
                return null;
            result = (host, renderer, pid);
        }
        return result;
    }

    private static bool IsButton(Node node, bool large) =>
        node.Role == GroupRole && node.HasClass("button") && node.HasClass("large") == large &&
        string.Equals(node.Accessible.get_accDefaultAction(0), "click", StringComparison.OrdinalIgnoreCase);

    private static (string Title, string Artist) CompactTrack(Node footer)
    {
        // The compact footer groups the song link and the artist links in a single row.
        var row = footer.ByClass("track")?.ByClass("marquee")?.ByClass("content");
        var title = row?.Children.FirstOrDefault(n => n.Role == LinkRole && n.HasClass("title"));
        var artists = row?.ByClass("desc");
        if (title is null) return (string.Empty, string.Empty);
        return (title.Name, ArtistNames(artists));
    }

    private static (string Title, string Artist) ExpandedTrack(Node layout)
    {
        // The expanded player moves this metadata out of the footer, alongside its cover and lyrics.
        var detail = ExpandedPlayerDetail(layout);
        var title = detail?.ByClass("marquee")?.ByClass("content")?.Children.FirstOrDefault(n => n.Role == TextRole);
        var artists = detail?.ByClass("artists");
        if (title is null) return (string.Empty, string.Empty);
        return (title.Name, ArtistNames(artists));
    }

    private static Node? ExpandedPlayerDetail(Node layout)
    {
        // A sign-in dialog inserts a top-level sibling ahead of the sidebar and the player.
        var player = layout.At(1)?.At(0)?.ByClass("fullscreen-player") ??
                     layout.At(2)?.At(0)?.ByClass("fullscreen-player");
        return player?.ByClass("player-box")?.ByClass("container");
    }

    private static bool HasFavoriteConfirmation(Node layout, bool target)
    {
        var message = target ? "已添加到“我喜欢的音乐”" : "已取消喜欢";
        return layout.Children.Where(n => n.HasClass("toast-container") || n.HasClass("toast"))
            .Any(n => n.ContainsText(message, 3));
    }

    private static bool? ReadHeart(Node heart, nint host)
    {
        // The compact player exposes its solid and outline SVGs in that order.
        if (heart.ByClass("container")?.Children is [var solid, var outline] &&
            solid.HasClass("icon") && outline.HasClass("icon") && solid.HasClass("show") != outline.HasClass("show"))
            return solid.HasClass("show");
        if (heart.ByClass("collect-container")?.ByClass("collect-heart") is null) return null;
        heart.Accessible.accLocation(out var x, out var y, out var width, out var height, 0);
        return SodaFavorite.ReadPlayerIcon(host, x, y, width, height);
    }

    private static string ArtistNames(Node? artists) =>
        string.Join(", ", (artists?.Children ?? []).Where(n => n.Role == LinkRole && n.HasClass("artist-link"))
            .Select(n => n.Name).Where(name => name.Length != 0));

    private static double? ProgressFraction(Node footer)
    {
        var track = footer.ByClass("progress")?.ByClass("slider-track");
        var fill = track?.ByClass("slider-fill");
        if (track is null || fill is null) return null;
        try
        {
            track.Accessible.accLocation(out _, out _, out int width, out _, 0);
            fill.Accessible.accLocation(out _, out _, out int filled, out _, 0);
            return width > 0 && filled >= 0 && filled <= width ? (double)filled / width : null;
        }
        catch (COMException)
        {
            // Chromium can withhold geometry while the player is hidden.
            return null;
        }
    }

    private sealed class Node(IAccessible accessible, List<IAccessible> acquired, CancellationToken token)
    {
        private Node[]? children;
        private string[]? classes;
        internal IAccessible Accessible => accessible;
        internal int Role => NetEaseClientFavorite.Role(accessible);
        internal string Name => NetEaseClientFavorite.Name(accessible).Trim();
        internal Node[] Children => children ??= ReadChildren();
        internal Node? At(int index) => Children.ElementAtOrDefault(index);
        internal bool HasClass(string name) => (classes ??= ReadClasses(accessible)).Contains(name);
        internal Node? ByClass(string name, string? second = null) =>
            Children.FirstOrDefault(n => n.HasClass(name) && (second is null || n.HasClass(second)));
        internal bool ContainsText(string text, int remainingDepth) =>
            Role == TextRole && Name == text || remainingDepth > 0 && Children.Any(n => n.ContainsText(text, remainingDepth - 1));

        private Node[] ReadChildren()
        {
            token.ThrowIfCancellationRequested();
            int count = accessible.accChildCount;
            if (count is <= 0 or > 32) return [];
            var items = new object[count];
            if (AccessibleChildren(accessible, 0, count, items, out int obtained) < 0) return [];
            var nodes = items.Take(obtained).OfType<IAccessible>().ToArray();
            acquired.AddRange(nodes);
            // Chromium exposes full objects for these controls. Preserve their sibling indices.
            return nodes.Length == count ? nodes.Select(n => new Node(n, acquired, token)).ToArray() : [];
        }
    }

    private static string[] ReadClasses(IAccessible accessible)
    {
        if (accessible is not IComServiceProvider provider) return [];
        var service = typeof(IAccessible).GUID;
        var iid = new Guid("E89F726E-C4F4-4C19-BB19-B647D7FA8478"); // IAccessible2
        if (provider.QueryService(ref service, ref iid, out var ia2) < 0 || ia2 == 0) return [];
        try
        {
            // IAccessible2 derives from IAccessible (28 slots). get_attributes is its 18th method.
            nint method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(ia2), 45 * IntPtr.Size);
            var getAttributes = Marshal.GetDelegateForFunctionPointer<GetIA2Attributes>(method);
            var status = getAttributes(ia2, out var value);
            try
            {
                if (status < 0 || value == 0) return [];
                var attributes = Marshal.PtrToStringBSTR(value).Split(';');
                // The player names its regions and buttons on divs, and its title and artists on links.
                if (!attributes.Contains("tag:div") && !attributes.Contains("tag:a") && !attributes.Contains("tag:svg")) return [];
                var css = attributes.FirstOrDefault(attribute => attribute.StartsWith("class:", StringComparison.Ordinal));
                return css is null ? [] : css[6..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            }
            finally
            {
                if (value != 0) Marshal.FreeBSTR(value);
            }
        }
        finally
        {
            Marshal.Release(ia2);
        }
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IComServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out nint result);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIA2Attributes(nint self, out nint attributes);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible parent, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int obtained);
}
