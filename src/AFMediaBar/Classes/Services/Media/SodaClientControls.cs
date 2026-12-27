using System.ComponentModel;
using System.Runtime.InteropServices;
using Accessibility;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;
using static AFMediaBar.Classes.Services.NetEaseClientFavorite;

namespace AFMediaBar.Classes.Services;

internal sealed record SodaClientReading(string Title, string Artist, double? Position, double? Duration,
    bool? IsPlaying, double? ProgressFraction = null, bool? Liked = null, bool Confirmed = false,
    IReadOnlyList<string>? ArtistCredits = null);

// BUG-1376: a Chromium host can answer WM_NULL while its first document is still loading.
// Observations are serialized by SharedAccess. Use wall time only once per process.
internal sealed class SodaStartupGuard(long melosCreated)
{
    private const int StartupMs = 5000;
    private const int RendererSettleMs = 1000;
    private (nint Host, nint Renderer, int Pid) _window;
    private long _created;
    private long _processReadyAt;
    private long _readyAt;
    private bool _traceFirst;

    internal int Observe((nint Host, nint Renderer, int Pid) window, long created, long utcFileTime, long now)
    {
        bool newProcess = window.Pid != _window.Pid || created != _created;
        if (newProcess)
        {
            long ageMs = Math.Clamp((utcFileTime - created) / TimeSpan.TicksPerMillisecond, 0, StartupMs);
            _processReadyAt = now + StartupMs - ageMs;
            _created = created;
        }
        if (newProcess || window != _window)
        {
            // An already running player need not wait when Melos opens.
            bool warm = newProcess && created < melosCreated && now >= _processReadyAt;
            _readyAt = warm ? now : Math.Max(_processReadyAt, now + RendererSettleMs);
            _window = window;
            _traceFirst = true;
            if (_readyAt > now)
                AppLogService.Current?.Info("SodaSource", $"Startup: defer footer for {_readyAt - now} ms");
        }
        return (int)Math.Max(0, _readyAt - now);
    }

    internal bool TakeFirstProbe()
    {
        bool first = _traceFirst;
        _traceFirst = false;
        return first;
    }
}

internal static class SodaClientControls
{
    private const int GroupRole = 20;
    private const int LinkRole = 30;
    private const int TextRole = 41;

    internal static readonly SemaphoreSlim SharedAccess = new(1, 1);
    private static readonly SodaStartupGuard Startup = new(PlayerWindowAccess.CreationTime(Environment.ProcessId));
    private static long _passiveReadAfter;

    // Releasing the command slot is not evidence that Chromium has repainted.
    // A queued passive heart scan must not immediately issue PrintWindow.
    internal static int PassiveReadDelay() =>
        (int)Math.Clamp(Volatile.Read(ref _passiveReadAfter) - Environment.TickCount64, 0, 500);

    private static void LetRendererSettle() =>
        Volatile.Write(ref _passiveReadAfter, Environment.TickCount64 + 500);

    // BUG-937: a native session can appear while the standalone reader is still inside
    // Chromium. Keep the permit until the *actual* WinRT operation completes, even if
    // the caller timed out. Never enqueue a second write or fall back to a blind click.
    internal static Task<T> SendSystemAsync<T>(Func<CancellationToken, Task<T>> send, Func<bool> canSend, TimeSpan? budget = null) where T : struct =>
        PlayerWindowAccess.ReadBoundedAsync<T>(SharedAccess,
            async deadline =>
            {
                if (deadline.IsCancellationRequested || !canSend()) return default;
                try { return await send(deadline).ConfigureAwait(false); }
                finally { LetRendererSettle(); }
            },
            CancellationToken.None, budget ?? TimeSpan.FromSeconds(5));

    internal static SodaClientReading? Read(CancellationToken token, Action<int> deferRead) =>
        Access(null, null, token, deferRead: deferRead);

    internal static SodaClientReading? Favorite(MediaSnapshot track, bool? target, CancellationToken token,
        bool? confirmation = null, Action<int>? deferRead = null) =>
        Access(null, track, token, target, confirmation, deferRead: deferRead);

    internal static bool CanUseSkipButton(object? state)
    {
        const int unavailable = 0x1, busy = 0x800;
        return state is not int flags || (flags & (unavailable | busy)) == 0;
    }

    internal static bool Invoke(MediaTransportCommand command, MediaSnapshot track, CancellationToken token, Func<bool> canSend)
    {
        int button = command switch
        {
            MediaTransportCommand.Previous => 0,
            MediaTransportCommand.Play or MediaTransportCommand.Pause or MediaTransportCommand.TogglePlayPause => 1,
            MediaTransportCommand.Next => 2,
            _ => -1
        };
        return button >= 0 && !string.IsNullOrWhiteSpace(track.Title) && canSend() &&
               Access(button, track, token, canSend: canSend) is not null;
    }

    private static SodaClientReading? Access(int? button, MediaSnapshot? expected, CancellationToken token,
        bool? favoriteTarget = null, bool? confirmation = null, Func<bool>? canSend = null, Action<int>? deferRead = null)
    {
        var acquired = new List<IAccessible>();
        try
        {
            token.ThrowIfCancellationRequested();
            if (FindPlayer(out long created) is not { } player || !PlayerWindowAccess.CanControl(player.Pid))
                return null;
            int wait = Startup.Observe(player, created, DateTime.UtcNow.ToFileTimeUtc(), Environment.TickCount64);
            if (wait > 0)
            {
                // Return the slot immediately. Never queue an action for a later song.
                deferRead?.Invoke(wait);
                return null;
            }
            token.ThrowIfCancellationRequested();
            if (!Responsive(player) || PlayerWindowAccess.CreationTime(player.Pid) != created) return null;
            token.ThrowIfCancellationRequested();
            var iid = typeof(IAccessible).GUID;
            bool first = Startup.TakeFirstProbe();
            long start = Environment.TickCount64;
            if (first) AppLogService.Current?.Info("SodaSource", "First footer accessibility request");
            int status = AccessibleObjectFromWindow(player.Renderer, unchecked((uint)-4), ref iid, out var root);
            if (root is not null) acquired.Add(root);
            if (first) AppLogService.Current?.Info("SodaSource",
                $"First footer accessibility returned in {Environment.TickCount64 - start} ms, status={status}");
            if (status != 0 || root is null) return null;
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

            if (expected is not null && (track.Title != expected.Title.Trim() || track.Artist != expected.Artist.Trim()))
                return null;
            if (button is null && expected is not null)
            {
                // The compact bar stays in the accessibility tree underneath the account dialog.
                if (layout.At(0)?.ByClass("douyin_login_new_class") is not null) return null;
                var confirmed = confirmation.HasValue && HasFavoriteConfirmation(layout, confirmation.Value);
                if (confirmation.HasValue && !confirmed)
                    return new(track.Title, track.Artist, null, null, null);
                var holder = footer.HasClass("is-player") ? ExpandedPlayerDetail(layout) : footer.ByClass("track");
                var heart = holder?.Children.Where(n => n.HasClass("button"))
                    .Select(n => n.ByClass("collect-root")).FirstOrDefault(n => n is not null);
                if (heart is null || heart.Accessible.get_accDefaultAction(0) != "click") return null;
                var liked = ReadHeart(heart, player.Host, player.Pid, token);
                if (liked.HasValue && favoriteTarget.HasValue && favoriteTarget != liked)
                {
                    token.ThrowIfCancellationRequested();
                    if (HasFavoriteConfirmation(layout, favoriteTarget.Value) || !Responsive(player)) return null;
                    token.ThrowIfCancellationRequested();
                    if (!PlayerWindowAccess.CanControl(player.Pid)) return null;
                    token.ThrowIfCancellationRequested();
                    heart.Accessible.accDoDefaultAction(0);
                }
                return new(track.Title, track.Artist, null, null, null, Liked: liked, Confirmed: confirmed);
            }

            if (button is { } index)
            {
                if (!Responsive(player) || canSend?.Invoke() != true) return null;
                token.ThrowIfCancellationRequested();
                if (index is 0 or 2 && !CanUseSkipButton(controls[index].Accessible.get_accState(0))) return null;
                if (!PlayerWindowAccess.CanControl(player.Pid) || !canSend()) return null;
                if (index is 0 or 2)
                    AppLogService.Current?.Info("Transport", $"Soda {(index == 2 ? "next" : "previous")} dispatch=footer");
                token.ThrowIfCancellationRequested();
                if (!canSend()) return null;
                try { controls[index].Accessible.accDoDefaultAction(0); }
                finally { LetRendererSettle(); }
                return new(track.Title, track.Artist, null, null, null);
            }

            var clock = footer.ByClass("actions-left")?.ByClass("indicator")?.Children
                .FirstOrDefault(n => n.Role == TextRole)?.Name;
            bool hasTime = KugouClientControls.TryReadClock(clock ?? string.Empty, out var position, out var duration);
            return new(track.Title, track.Artist, hasTime ? position : null, hasTime ? duration : null,
                null, ProgressFraction(footer), ArtistCredits: track.Credits);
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

    internal static bool Responsive((nint Host, nint Renderer, int Pid) player) =>
        BackgroundPlayerWindow.Responsive(player.Host, player.Pid) &&
        BackgroundPlayerWindow.Responsive(player.Renderer, player.Pid);

    private static (nint Host, nint Renderer, int Pid)? FindPlayer(out long created)
    {
        created = 0;
        (nint, nint, int)? result = null;
        nint host = 0;
        while ((host = NativeMethods.FindWindowEx(0, host, "Chrome_WidgetWin_1", "汽水音乐")) != 0)
        {
            if (NativeMethods.GetWindowThreadProcessId(host, out int pid) == 0 || pid <= 0) continue;
            long started;
            try
            {
                started = PlayerWindowAccess.CreationTime(pid);
                if (started == 0 || !PlayerWindowAccess.MatchesProcess(pid, "SodaMusic")) continue;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
            {
                continue;
            }
            var renderer = NativeMethods.FindWindowEx(host, 0, "Chrome_RenderWidgetHostHWND", null);
            if (!BackgroundPlayerWindow.Owns(renderer, pid) ||
                NativeMethods.FindWindowEx(host, renderer, "Chrome_RenderWidgetHostHWND", null) != 0) continue;
            if (result is { } previous)
            {
                if (previous.Item3 != pid) return null;
                if (PlayerWindowAccess.Area(previous.Item1) >= PlayerWindowAccess.Area(host)) continue;
            }
            created = started;
            result = (host, renderer, pid);
        }
        return result;
    }

    private static bool IsButton(Node node, bool large) =>
        node.Role == GroupRole && node.HasClass("button") && node.HasClass("large") == large &&
        string.Equals(node.Accessible.get_accDefaultAction(0), "click", StringComparison.OrdinalIgnoreCase);

    private static (string Title, string Artist, string[] Credits) CompactTrack(Node footer)
    {
        // The compact footer groups the song link and the artist links in a single row.
        var row = footer.ByClass("track")?.ByClass("marquee")?.ByClass("content");
        var title = row?.Children.FirstOrDefault(n => n.Role == LinkRole && n.HasClass("title"));
        return ReadCredits(title, row?.ByClass("desc"));
    }

    private static (string Title, string Artist, string[] Credits) ExpandedTrack(Node layout)
    {
        // The expanded player moves this metadata out of the footer, alongside its cover and lyrics.
        var detail = ExpandedPlayerDetail(layout);
        var title = detail?.ByClass("marquee")?.ByClass("content")?.Children.FirstOrDefault(n => n.Role == TextRole);
        return ReadCredits(title, detail?.ByClass("artists"));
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

    private static bool? ReadHeart(Node heart, nint host, int pid, CancellationToken token)
    {
        // The compact player exposes its solid and outline SVGs in that order.
        if (heart.ByClass("container")?.Children is [var solid, var outline] &&
            solid.HasClass("icon") && outline.HasClass("icon") && solid.HasClass("show") != outline.HasClass("show"))
            return solid.HasClass("show");
        if (heart.ByClass("collect-container")?.ByClass("collect-heart") is null) return null;
        heart.Accessible.accLocation(out var x, out var y, out var width, out var height, 0);
        token.ThrowIfCancellationRequested();
        return SodaFavorite.ReadPlayerIcon(host, x, y, width, height, pid, token);
    }

    private static (string Title, string Artist, string[] Credits) ReadCredits(Node? title, Node? artists)
    {
        if (title is null) return (string.Empty, string.Empty, []);
        var credits = (artists?.Children ?? []).Where(n => n.Role == LinkRole && n.HasClass("artist-link"))
            .Select(n => n.Name).Where(name => name.Length != 0).ToArray();
        return (title.Name, string.Join(", ", credits), credits);
    }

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
        internal IAccessible Accessible
        {
            get { token.ThrowIfCancellationRequested(); return accessible; }
        }
        internal int Role => NetEaseClientFavorite.Role(Accessible);
        internal string Name => NetEaseClientFavorite.Name(Accessible).Trim();
        internal Node[] Children => children ??= ReadChildren();
        internal Node? At(int index) => Children.ElementAtOrDefault(index);
        internal bool HasClass(string name) => (classes ??= ReadClasses(accessible, token)).Contains(name);
        internal Node? ByClass(string name, string? second = null) =>
            Children.FirstOrDefault(n => n.HasClass(name) && (second is null || n.HasClass(second)));
        internal bool ContainsText(string text, int remainingDepth) =>
            Role == TextRole && Name == text || remainingDepth > 0 && Children.Any(n => n.ContainsText(text, remainingDepth - 1));

        private Node[] ReadChildren()
        {
            token.ThrowIfCancellationRequested();
            int count = accessible.accChildCount;
            if (count is <= 0 or > 32) return [];
            token.ThrowIfCancellationRequested();
            var items = new object[count];
            if (AccessibleChildren(accessible, 0, count, items, out int obtained) < 0) return [];
            var nodes = items.Take(obtained).OfType<IAccessible>().ToArray();
            acquired.AddRange(nodes);
            // Chromium exposes full objects for these controls. Preserve their sibling indices.
            return nodes.Length == count ? nodes.Select(n => new Node(n, acquired, token)).ToArray() : [];
        }
    }

    private static string[] ReadClasses(IAccessible accessible, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ia2 = ChromiumAccessibility.AcquireAccessible2(accessible);
        if (ia2 == 0) return [];
        try
        {
            // IAccessible2 derives from IAccessible (28 slots). get_attributes is its 18th method.
            nint method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(ia2), 45 * IntPtr.Size);
            var getAttributes = Marshal.GetDelegateForFunctionPointer<GetIA2Attributes>(method);
            token.ThrowIfCancellationRequested();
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

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIA2Attributes(nint self, out nint attributes);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible parent, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int obtained);
}
