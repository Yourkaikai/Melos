using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal sealed record KugouClientState(
    double Position,
    double Duration,
    DateTimeOffset UpdatedAt,
    MediaRepeatMode RepeatMode,
    bool CanSeek = false);

internal static partial class KugouClientControls
{
    private const string WindowClass = "kugou_ui";
    private const int SliderRole = 51;
    private const int LinkRole = 30;
    private const int TextRole = 41;
    private const int ButtonRole = 43;
    private const int FooterSearchDepth = 6;
    private const int MaxFooterScanNodes = 200;
    private const int PointerSettleDelayMs = 15;
    private static readonly SemaphoreSlim Access = new(1, 1);

    private sealed record PlayerView(nint Handle, int ProcessId, KugouClientState State, IAccessible? ModeButton);
    private readonly record struct SliderTarget(nint TargetHwnd, int X, int Y, int Width, int ClientRight);
    internal readonly record struct WindowCandidate(nint Window, int ProcessId, bool Visible, bool Minimized, long Area);

    internal static bool IsSource(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;
        var trimmed = sourceId.Trim();
        if (string.Equals(trimmed, "kugou", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "kgmusic", StringComparison.OrdinalIgnoreCase))
            return true;

        var fileName = System.IO.Path.GetFileName(trimmed);
        return string.Equals(fileName, "KuGou.exe", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "KuGouMusic.exe", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "kgmusic.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<KugouClientState?> ReadAsync(MediaSnapshot snapshot, CancellationToken token)
    {
        if (!IsPlayable(snapshot))
            return null;

        var acquired = false;
        try
        {
            if (!Access.Wait(0, token))
                return null;
            acquired = true;
            return await Task.Run(() => ReadPlayer(snapshot, token, keepModeButton: false)?.State, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (acquired)
                Access.Release();
        }
    }

    internal static async Task<KugouClientState?> TrySeekAsync(
        MediaSnapshot snapshot,
        double positionSeconds,
        Func<bool> stillSelected,
        CancellationToken token)
    {
        if (!IsPlayable(snapshot) || !double.IsFinite(positionSeconds) || !stillSelected())
            return null;

        var acquired = false;
        try
        {
            if (!await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
                return null;
            acquired = true;

            return await Task.Run(async () =>
            {
                if (!stillSelected())
                    return null;

                var (hwnd, processId) = FindWindow(snapshot);
                if (hwnd == 0 || processId <= 0)
                    return null;

                using var background = BackgroundPlayerWindow.TryOpen(hwnd, processId);
                if (background is null)
                    return null;
                if (background.NeedsLayout)
                    await Task.Delay(95, token).ConfigureAwait(false);

                if (!stillSelected() || !BackgroundPlayerWindow.Owns(hwnd, processId) ||
                    !MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist))
                    return null;

                if (!TryReadPlayerAndSlider(hwnd, processId, snapshot, token, out var beforeState, out var slider) ||
                    beforeState is not { Duration: > 0 })
                    return null;

                var duration = beforeState.Duration;
                var target = Math.Clamp(positionSeconds, 0, duration);
                if (Math.Abs(beforeState.Position - target) < 0.75)
                    return beforeState with { UpdatedAt = DateTimeOffset.UtcNow };

                var dispatchedAt = Stopwatch.GetTimestamp();
                if (!await DispatchSliderClickAsync(processId, slider, target, duration, stillSelected, token).ConfigureAwait(false))
                    return null;

                var retried = false;
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    await Task.Delay(attempt < 8 ? 50 : 90, token).ConfigureAwait(false);
                    if (!stillSelected() || !BackgroundPlayerWindow.Owns(hwnd, processId) ||
                        !MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist))
                        return null;

                    if (ReadPlayerForWindow(hwnd, processId, snapshot, token, keepModeButton: false) is { State.Duration: > 0 } after)
                    {
                        var elapsed = Stopwatch.GetElapsedTime(dispatchedAt);
                        if (IsSeekClockConfirmed(beforeState.Position, target, after.State.Duration, snapshot.IsPlaying,
                            elapsed, after.State.Position, slider.Width))
                        {
                            return after.State;
                        }
                    }

                    // 若约 400ms 后酷狗原生时钟仍未移动，重新读取滑块坐标并静默补点一次，兜底布局刷新或首击落空。
                    // If Kugou's footer clock hasn't moved by ~400ms, re-locate the slider and retry once cleanly.
                    if (attempt == 7 && !retried)
                    {
                        retried = true;
                        if (TryReadPlayerAndSlider(hwnd, processId, snapshot, token, out var freshState, out var freshSlider) &&
                            freshState is { Duration: > 0 })
                        {
                            var elapsedSoFar = Stopwatch.GetElapsedTime(dispatchedAt);
                            if (IsSeekClockConfirmed(beforeState.Position, target, freshState.Duration, snapshot.IsPlaying,
                                elapsedSoFar, freshState.Position, freshSlider.Width))
                                return freshState;

                            slider = freshSlider;
                            duration = freshState.Duration;
                            target = Math.Clamp(positionSeconds, 0, duration);
                            dispatchedAt = Stopwatch.GetTimestamp();
                            if (!await DispatchSliderClickAsync(processId, slider, target, duration, stillSelected, token).ConfigureAwait(false))
                                return null;
                        }
                    }
                }

                return null;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (acquired)
                Access.Release();
        }
    }

    internal static bool IsSeekClockConfirmed(
        double initialPosition,
        double targetPosition,
        double duration,
        bool isPlaying,
        TimeSpan elapsed,
        double observedPosition,
        int barWidth = 300)
    {
        if (!double.IsFinite(initialPosition) || !double.IsFinite(targetPosition) ||
            !double.IsFinite(duration) || duration <= 0 || !double.IsFinite(observedPosition))
        {
            return false;
        }

        var clampedTarget = Math.Clamp(targetPosition, 0, duration);
        var elapsedSeconds = Math.Max(0, elapsed.TotalSeconds);
        var expected = Math.Clamp(clampedTarget + (isPlaying ? elapsedSeconds : 0), 0, duration);
        // Kugou's footer clock has 1-second resolution; allow pixel-step + 1s quantization margin.
        var tolerance = Math.Max(2.5, duration / Math.Max(80, barWidth) * 2.5 + 1.0);
        if (Math.Abs(observedPosition - expected) > tolerance)
            return false;

        var signedDelta = clampedTarget - initialPosition;
        var requestedDelta = Math.Abs(signedDelta);
        if (requestedDelta <= 1.25)
            return true;

        var unseekedProjected = Math.Clamp(initialPosition + (isPlaying ? elapsedSeconds : 0), 0, duration);
        var directionalMovement = (observedPosition - unseekedProjected) * Math.Sign(signedDelta);
        return directionalMovement >= Math.Min(1.5, requestedDelta * 0.4);
    }

    private static async Task<bool> DispatchSliderClickAsync(
        int processId,
        SliderTarget slider,
        double targetSeconds,
        double durationSeconds,
        Func<bool> stillSelected,
        CancellationToken token)
    {
        if (!stillSelected() || !BackgroundPlayerWindow.Owns(slider.TargetHwnd, processId) || slider.Width < 40 || durationSeconds <= 0)
            return false;

        var fraction = Math.Clamp(targetSeconds / durationSeconds, 0, 1);
        var clickX = Math.Clamp(
            slider.X + 1 + (int)Math.Round((slider.Width - 2) * fraction),
            slider.X + 1,
            Math.Min(slider.X + slider.Width, slider.ClientRight) - 1);

        _ = SendPointerWithWindowDpi(slider.TargetHwnd, 0x200, 0, clickX, slider.Y);
        await Task.Delay(PointerSettleDelayMs, token).ConfigureAwait(false);
        if (!stillSelected() || !BackgroundPlayerWindow.Owns(slider.TargetHwnd, processId))
            return false;

        var down = SendPointerWithWindowDpi(slider.TargetHwnd, 0x201, 1, clickX, slider.Y);
        await Task.Delay(PointerSettleDelayMs, token).ConfigureAwait(false);
        var up = SendPointerWithWindowDpi(slider.TargetHwnd, 0x202, 0, clickX, slider.Y);
        return down && up;
    }

    private static bool SendPointerWithWindowDpi(nint window, uint message, nint buttons, int x, int y)
    {
        var previousDpi = BackgroundPlayerWindow.SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(window));
        try
        {
            return BackgroundPlayerWindow.SendPointer(window, message, buttons, x, y);
        }
        finally
        {
            if (previousDpi != 0)
                BackgroundPlayerWindow.SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    internal static async Task<bool?> CycleModeAsync(MediaSnapshot snapshot, CancellationToken token)
    {
        if (!IsPlayable(snapshot))
            return null;

        var acquired = false;
        try
        {
            if (!await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
                return null;
            acquired = true;

            return await Task.Run(async () =>
            {
                var before = ReadPlayer(snapshot, token, keepModeButton: true);
                try
                {
                    var inputBeforeOpen = ReadInputTime();
                    if (before?.ModeButton is null || FindModeMenu(before.ProcessId) != 0 ||
                        !MatchesCaption(ReadCaption(before.Handle), snapshot.Title, snapshot.Artist))
                        return (bool?)null;

                    var (requestedMode, menuLabel) = before.State.RepeatMode switch
                    {
                        MediaRepeatMode.All => (MediaRepeatMode.Shuffle, "随机播放"),
                        MediaRepeatMode.Shuffle => (MediaRepeatMode.One, "单曲循环"),
                        MediaRepeatMode.One => (MediaRepeatMode.Once, "单曲播放"),
                        MediaRepeatMode.Once => (MediaRepeatMode.Off, "顺序播放"),
                        _ => (MediaRepeatMode.All, "列表循环")
                    };
                    nint openedMenu = 0;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        before.ModeButton.accDoDefaultAction(0);
                        for (var attempt = 0; attempt < 4; attempt++)
                        {
                            // Capture the menu before honoring cancellation so the original popup
                            // can still be dismissed if the user switched sources during this wait.
                            await Task.Delay(100).ConfigureAwait(false);
                            var menu = FindModeMenu(before.ProcessId);
                            if (openedMenu == 0) openedMenu = menu;
                            token.ThrowIfCancellationRequested();
                            if (menu == 0)
                                continue;
                            if (menu != openedMenu) return false;

                            var popupAcquired = new List<IAccessible>();
                            try
                            {
                                if (OpenAccessibility(menu, popupAcquired) is not { } popup)
                                    continue;
                                var matches = Children(popup, popupAcquired)
                                    .SelectMany(child => Children(child, popupAcquired))
                                    .Where(item =>
                                        Role(item) == ButtonRole && Name(item) == menuLabel && (Convert.ToInt32(item.get_accState(0)) & 1) == 0)
                                    .Take(2).ToArray();
                                if (matches.Length != 1 || !MatchesCaption(ReadCaption(before.Handle), snapshot.Title, snapshot.Artist))
                                    return false;

                                token.ThrowIfCancellationRequested();
                                try { matches[0].accDoDefaultAction(0); }
                                catch (COMException)
                                {
                                    // An invoked menu item can close its own accessibility object before the call returns.
                                }
                            }
                            finally
                            {
                                ReleaseAll(popupAcquired);
                            }

                            for (var check = 0; check < 3; check++)
                            {
                                await Task.Delay(120, token).ConfigureAwait(false);
                                if (ReadPlayer(snapshot, token, keepModeButton: false) is { } after && after.Handle == before.Handle &&
                                    after.State.RepeatMode == requestedMode)
                                {
                                    openedMenu = 0;
                                    return true;
                                }
                            }
                            return false;
                        }
                    }
                    catch (Exception error) when (IsAccessibilityFailure(error))
                    {
                        return false;
                    }
                    finally
                    {
                        DismissOwnedModeMenu(openedMenu, before.Handle, before.ProcessId, inputBeforeOpen, ReadInputTime());
                    }
                    return false;
                }
                finally
                {
                    ReleaseOne(before?.ModeButton);
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (acquired)
                Access.Release();
        }
    }

    private static bool IsPlayable(MediaSnapshot snapshot) =>
        snapshot.IsConnected && IsSource(snapshot.SourceId) && !string.IsNullOrWhiteSpace(snapshot.Title);

    private static PlayerView? ReadPlayer(MediaSnapshot snapshot, CancellationToken token, bool keepModeButton)
    {
        var (hwnd, processId) = FindWindow(snapshot);
        if (hwnd == 0)
            return null;

        return ReadPlayerForWindow(hwnd, processId, snapshot, token, keepModeButton);
    }

    private static PlayerView? ReadPlayerForWindow(
        nint hwnd,
        int processId,
        MediaSnapshot snapshot,
        CancellationToken token,
        bool keepModeButton)
    {
        var acquired = new List<IAccessible>();
        IAccessible? preserved = null;
        try
        {
            if (OpenAccessibility(hwnd, acquired) is not { } root)
                return null;

            var footer = FindFooter(root, FooterSearchDepth, token, acquired);
            if (footer is null)
                return null;

            var progressSlider = FindProgressSlider(footer, token, acquired);
            var modeButton = FindModeButton(footer, token, acquired);
            if (TryReadClockFromFooter(footer, snapshot, token, acquired, out var position, out var duration) &&
                MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist))
            {
                preserved = keepModeButton ? modeButton : null;
                return new PlayerView(hwnd, processId, new KugouClientState(position, duration,
                    DateTimeOffset.UtcNow,
                    modeButton is null ? MediaRepeatMode.Unavailable : ReadMode(Name(modeButton)),
                    CanSeek: progressSlider is not null), preserved);
            }
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            // Client shutdown and page replacement can invalidate accessibility objects between reads.
        }
        finally
        {
            ReleaseAll(acquired, preserved);
        }
        return null;
    }

    private static bool TryReadPlayerAndSlider(
        nint hwnd,
        int processId,
        MediaSnapshot snapshot,
        CancellationToken token,
        out KugouClientState? state,
        out SliderTarget slider)
    {
        state = null;
        slider = default;

        var previousDpi = BackgroundPlayerWindow.SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(hwnd));
        var acquired = new List<IAccessible>();
        try
        {
            var origin = new Point();
            if (!BackgroundPlayerWindow.Owns(hwnd, processId) ||
                !ClientToScreen(hwnd, ref origin) ||
                !BackgroundPlayerWindow.GetClientRect(hwnd, out var client) ||
                client.Right <= 80 || client.Bottom <= 40 ||
                OpenAccessibility(hwnd, acquired) is not { } root)
            {
                return false;
            }

            var footer = FindFooter(root, FooterSearchDepth, token, acquired);
            if (footer is null)
                return false;

            var progressSlider = FindProgressSlider(footer, token, acquired);
            if (progressSlider is null)
                return false;

            nint sliderHostHwnd = hwnd;
            try
            {
                if (WindowFromAccessibleObject(progressSlider, out var sliderHwnd) == 0 &&
                    sliderHwnd != 0 &&
                    BackgroundPlayerWindow.Owns(sliderHwnd, processId))
                {
                    sliderHostHwnd = sliderHwnd;
                }
            }
            catch (Exception error) when (IsAccessibilityFailure(error))
            {
                sliderHostHwnd = hwnd;
            }

            bool TryResolveSliderBounds(nint candidateHwnd, out SliderTarget resolvedTarget)
            {
                resolvedTarget = default;
                var prevDpi = BackgroundPlayerWindow.SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(candidateHwnd));
                try
                {
                    var candidateOrigin = new Point();
                    if (!BackgroundPlayerWindow.Owns(candidateHwnd, processId) ||
                        !ClientToScreen(candidateHwnd, ref candidateOrigin) ||
                        !BackgroundPlayerWindow.GetClientRect(candidateHwnd, out var candidateClient) ||
                        candidateClient.Right <= 40 || candidateClient.Bottom <= 0)
                    {
                        return false;
                    }

                    progressSlider.accLocation(out int barLeft, out int barTop, out int width, out int height, 0);
                    int x;
                    int y;
                    int mappedWidth;
                    bool mappedFromRoot = false;
                    if (candidateHwnd == hwnd)
                    {
                        try
                        {
                            root.accLocation(out int rootLeft, out int rootTop, out int rootWidth, out int rootHeight, 0);
                            if (rootWidth > 40 && rootHeight > 40 &&
                                (rootLeft != candidateOrigin.X || rootTop != candidateOrigin.Y ||
                                 rootWidth != candidateClient.Right || rootHeight != candidateClient.Bottom))
                            {
                                var scaleX = (double)candidateClient.Right / rootWidth;
                                var scaleY = (double)candidateClient.Bottom / rootHeight;
                                x = (int)Math.Round((barLeft - rootLeft) * scaleX);
                                y = (int)Math.Round((barTop - rootTop + height / 2.0) * scaleY);
                                mappedWidth = (int)Math.Round(width * scaleX);
                                mappedFromRoot = true;
                            }
                            else
                            {
                                x = barLeft - candidateOrigin.X;
                                y = barTop - candidateOrigin.Y + height / 2;
                                mappedWidth = width;
                            }
                        }
                        catch (COMException)
                        {
                            x = barLeft - candidateOrigin.X;
                            y = barTop - candidateOrigin.Y + height / 2;
                            mappedWidth = width;
                        }
                    }
                    else
                    {
                        x = barLeft - candidateOrigin.X;
                        y = barTop - candidateOrigin.Y + height / 2;
                        mappedWidth = width;
                    }

                    if (mappedWidth < 40 || height <= 0 || x < 0 || x + mappedWidth > candidateClient.Right + 4 || y < 0 || y >= candidateClient.Bottom)
                    {
                        if (!mappedFromRoot)
                            return false;
                        x = barLeft - candidateOrigin.X;
                        y = barTop - candidateOrigin.Y + height / 2;
                        mappedWidth = width;
                        if (mappedWidth < 40 || height <= 0 || x < 0 || x + mappedWidth > candidateClient.Right + 4 || y < 0 || y >= candidateClient.Bottom)
                            return false;
                    }

                    resolvedTarget = new SliderTarget(candidateHwnd, x, y, mappedWidth, candidateClient.Right);
                    return true;
                }
                finally
                {
                    if (prevDpi != 0)
                        BackgroundPlayerWindow.SetThreadDpiAwarenessContext(prevDpi);
                }
            }

            SliderTarget resolvedSlider = default;
            var hasSliderBounds = (sliderHostHwnd != hwnd && TryResolveSliderBounds(sliderHostHwnd, out resolvedSlider)) ||
                                  TryResolveSliderBounds(hwnd, out resolvedSlider);
            if (!hasSliderBounds)
                return false;

            var modeButton = FindModeButton(footer, token, acquired);
            if (!TryReadClockFromFooter(footer, snapshot, token, acquired, out var position, out var duration) ||
                !MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist))
            {
                return false;
            }

            slider = resolvedSlider;
            state = new KugouClientState(
                position,
                duration,
                DateTimeOffset.UtcNow,
                modeButton is null ? MediaRepeatMode.Unavailable : ReadMode(Name(modeButton)),
                CanSeek: true);
            return true;
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            return false;
        }
        finally
        {
            ReleaseAll(acquired);
            if (previousDpi != 0)
                BackgroundPlayerWindow.SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static IAccessible? FindModeButton(IAccessible footer, CancellationToken token, ICollection<IAccessible> acquired)
    {
        var groups = Children(footer, acquired);
        var volumeAdjacent = groups
            .SelectMany(group => Children(group, acquired))
            .Select(container => Children(container, acquired))
            .Where(items => items.Any(item => Role(item) == SliderRole && Name(item) == "音量"))
            .SelectMany(items => items)
            .FirstOrDefault(item => Role(item) == ButtonRole && ReadMode(Name(item)) != MediaRepeatMode.Unavailable);
        if (volumeAdjacent is not null)
            return volumeAdjacent;

        foreach (var node in Descendants(footer, 4, MaxFooterScanNodes, token, acquired))
        {
            if (Role(node) == ButtonRole && ReadMode(Name(node)) != MediaRepeatMode.Unavailable)
                return node;
        }

        return null;
    }

    private static bool TryReadClockFromFooter(
        IAccessible footer,
        MediaSnapshot snapshot,
        CancellationToken token,
        ICollection<IAccessible> acquired,
        out double position,
        out double duration)
    {
        position = 0;
        duration = 0;

        var groups = Children(footer, acquired);
        foreach (var group in groups)
        {
            token.ThrowIfCancellationRequested();
            if (Name(group) == "内嵌页")
                continue;

            var groupNodes = Descendants(group, 4, 120, token, acquired).ToArray();
            if (!HasTrack(groupNodes, snapshot))
                continue;

            foreach (var candidate in groupNodes)
            {
                if (Role(candidate) == TextRole && TryReadClock(Name(candidate), out position, out duration))
                    return true;
            }
        }

        // 兜底：若当前窗口标题已严格匹配曲目与歌手，但新版酷狗/皮肤将曲目区与时间区拆分到不同分组，
        // 只要底部控制栏中存在唯一有效的 MM:SS / MM:SS 时钟文本即可安全采用。
        // Fallback: the owning window caption already matched the track, so if a skin separates the title and clock
        // into sibling footer groups, accept the footer's clock when it is unique.
        var matchedClockCount = 0;
        double uniquePos = 0;
        double uniqueDur = 0;
        foreach (var candidate in Descendants(footer, 4, MaxFooterScanNodes, token, acquired))
        {
            if (Role(candidate) != TextRole || !TryReadClock(Name(candidate), out var pos, out var dur))
                continue;

            if (matchedClockCount == 0)
            {
                uniquePos = pos;
                uniqueDur = dur;
                matchedClockCount = 1;
            }
            else if (Math.Abs(uniquePos - pos) > 0.01 || Math.Abs(uniqueDur - dur) > 0.01)
            {
                return false;
            }
        }

        if (matchedClockCount == 1)
        {
            position = uniquePos;
            duration = uniqueDur;
            return true;
        }

        return false;
    }

    private static IEnumerable<IAccessible> Descendants(
        IAccessible root,
        int maxDepth,
        int maxNodes,
        CancellationToken token,
        ICollection<IAccessible> acquired)
    {
        var yielded = 0;
        var queue = new Queue<(IAccessible Node, int Depth)>();
        foreach (var child in Children(root, acquired))
        {
            if (Name(child) != "内嵌页")
                queue.Enqueue((child, 1));
        }

        while (queue.Count > 0 && yielded < maxNodes)
        {
            token.ThrowIfCancellationRequested();
            var (current, depth) = queue.Dequeue();
            yield return current;
            yielded++;

            if (depth >= maxDepth || Role(current) is ButtonRole or LinkRole or SliderRole or TextRole)
                continue;

            foreach (var child in Children(current, acquired))
            {
                if (Name(child) != "内嵌页")
                    queue.Enqueue((child, depth + 1));
            }
        }
    }

    private static bool IsAccessibilityFailure(Exception error) => error is COMException or InvalidComObjectException or
        InvalidOperationException or ArgumentException or Win32Exception or NotImplementedException;

    private static IAccessible? OpenAccessibility(nint hwnd, ICollection<IAccessible> acquired)
    {
        var iid = typeof(IAccessible).GUID;
        if (NetEaseClientFavorite.AccessibleObjectFromWindow(hwnd, unchecked((uint)-4), ref iid, out var value) == 0 && value is not null)
        {
            acquired.Add(value);
            return value;
        }
        return null;
    }

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex TrailingParentheticalRegex = new(
        @"\s*(?:\([^()]*\)|\[[^\[\]]*\]|【[^【】]*】)\s*$",
        RegexOptions.Compiled);
    private static readonly Regex PunctuationSpacingRegex = new(
        @"\s*([,.:;!?/\\\-'" + "\"" + @"·•])\s*",
        RegexOptions.Compiled);
    private static readonly Regex CaptionSuffixRegex = new(
        @"\s*[-–—]\s*酷狗(?:音乐|概念版)(?:\s*\d+(?:\.\d+)*)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MarqueeSuffixRegex = new(
        @"\s*[-–—]\s*酷狗(?:音乐|概念版)(?:\s*\d+(?:\.\d+)*)?[ ]*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CaptionSeparatorRegex = new(
        @"\s+[-–—]\s+",
        RegexOptions.Compiled);
    private static readonly Regex CollaborationSeparatorRegex = new(
        @"\s+(?:feat\.?|ft\.?|featuring)\s+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly char[] ArtistSeparators = ['/', '、', ',', '&', ';', '\\', '×'];

    private static bool HasTrack(IAccessible[] groupNodes, MediaSnapshot snapshot)
    {
        var labelNodes = groupNodes
            .Where(item => Role(item) is LinkRole or TextRole)
            .Select(item => (Role: Role(item), Name: Name(item)))
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
            .ToArray();

        if (labelNodes.Any(entry => MatchesBody(entry.Name, snapshot.Title, snapshot.Artist)))
            return true;

        var titleMatched = labelNodes.Any(entry => TitlesMatchLoosely(entry.Name, snapshot.Title));
        if (!titleMatched)
            return false;

        if (string.IsNullOrWhiteSpace(snapshot.Artist))
            return true;

        var artistCandidates = labelNodes
            .Where(entry => !TryReadClock(entry.Name, out _, out _))
            .Select(entry => entry.Name)
            .ToArray();
        if (artistCandidates.Any(name => ArtistsMatchLoosely(name, snapshot.Artist)))
            return true;

        var artistLinks = labelNodes
            .Where(entry => entry.Role == LinkRole && !TitlesMatchLoosely(entry.Name, snapshot.Title))
            .Select(entry => entry.Name)
            .ToArray();
        return artistLinks.Length > 1 && ArtistsMatchLoosely(string.Join("/", artistLinks), snapshot.Artist);
    }

    private static bool IsProgressSlider(IAccessible node) =>
        Role(node) == SliderRole && Name(node) is "进度" or "播放进度" or "进度条";

    private static IAccessible? FindProgressSlider(IAccessible footer, CancellationToken token, ICollection<IAccessible> acquired)
    {
        foreach (var child in Children(footer, acquired))
        {
            if (IsProgressSlider(child))
                return child;
        }

        foreach (var node in Descendants(footer, 2, 64, token, acquired))
        {
            if (IsProgressSlider(node))
                return node;
        }

        return null;
    }

    private static IAccessible? FindFooter(IAccessible node, int depth, CancellationToken token, ICollection<IAccessible> acquired)
    {
        token.ThrowIfCancellationRequested();
        var children = Children(node, acquired);
        if (children.Any(IsProgressSlider))
            return node;
        if (depth == 0)
            return null;

        foreach (var child in children.Reverse())
        {
            if (Role(child) is ButtonRole or LinkRole or SliderRole or TextRole || Name(child) == "内嵌页")
                continue;
            if (FindFooter(child, depth - 1, token, acquired) is { } footer)
                return footer;
        }
        return null;
    }

    private static IAccessible[] Children(IAccessible node, ICollection<IAccessible> acquired)
    {
        var count = Math.Min(node.accChildCount, 96);
        if (count <= 0)
            return [];
        var buffer = new object[count];
        if (AccessibleChildren(node, 0, count, buffer, out var received) < 0)
            return [];
        var items = buffer.Take(received).OfType<IAccessible>().ToArray();
        foreach (var item in items)
        {
            acquired.Add(item);
        }
        return items;
    }

    private static void ReleaseAll(List<IAccessible> acquired, IAccessible? preserve = null)
    {
        var skippedPreserved = false;
        foreach (var item in acquired)
        {
            if (preserve is not null && !skippedPreserved && ReferenceEquals(item, preserve))
            {
                skippedPreserved = true;
                continue;
            }

            ReleaseOne(item);
        }
    }

    private static void ReleaseOne(IAccessible? item)
    {
        if (item is null)
            return;
        try
        {
            if (Marshal.IsComObject(item))
                Marshal.ReleaseComObject(item);
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
        }
    }

    private static int Role(IAccessible node) => Convert.ToInt32(node.get_accRole(0), CultureInfo.InvariantCulture);
    private static string Name(IAccessible node) => node.get_accName(0) ?? string.Empty;

    private static (nint Window, int ProcessId) FindWindow(MediaSnapshot snapshot)
    {
        var candidates = new List<WindowCandidate>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            var className = new StringBuilder(32);
            if (NativeMethods.GetClassName(hwnd, className, className.Capacity) == 0 || className.ToString() != WindowClass ||
                !MatchesCaption(ReadCaption(hwnd), snapshot.Title, snapshot.Artist) ||
                NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0)
                return true;

            try
            {
                using var process = Process.GetProcessById(pid);
                if (!process.ProcessName.Equals("KuGou", StringComparison.OrdinalIgnoreCase) &&
                    !process.ProcessName.Equals("KuGouMusic", StringComparison.OrdinalIgnoreCase) &&
                    !process.ProcessName.Equals("kgmusic", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return true;
            }

            var visible = NativeMethods.IsWindowVisible(hwnd);
            var minimized = NativeMethods.IsIconic(hwnd);
            long area = BackgroundPlayerWindow.GetClientRect(hwnd, out var rect) && rect.Right > 0 && rect.Bottom > 0
                ? (long)rect.Right * rect.Bottom
                : 0;
            candidates.Add(new WindowCandidate(hwnd, pid, visible, minimized, area));
            return true;
        }, 0);
        return SelectBestWindow(CollectionsMarshal.AsSpan(candidates));
    }

    internal static (nint Window, int ProcessId) SelectBestWindow(ReadOnlySpan<WindowCandidate> candidates)
    {
        if (candidates.IsEmpty)
            return (0, 0);

        var processId = candidates[0].ProcessId;
        WindowCandidate best = candidates[0];
        var bestScore = WindowScore(best);
        for (var i = 1; i < candidates.Length; i++)
        {
            var current = candidates[i];
            // Never mix windows from two distinct KuGou client processes.
            if (current.ProcessId != processId)
                return (0, 0);

            var score = WindowScore(current);
            if (score > bestScore || (score == bestScore && current.Area > best.Area))
            {
                best = current;
                bestScore = score;
            }
        }

        return (best.Window, best.ProcessId);

        static int WindowScore(WindowCandidate candidate) =>
            candidate.Visible && !candidate.Minimized ? 2 : (candidate.Visible ? 1 : 0);
    }

    private static nint FindModeMenu(int processId)
    {
        nint menu = 0;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.GetWindowThreadProcessId(hwnd, out var pid) == 0 ||
                pid != processId || ReadCaption(hwnd) != "播放模式")
                return true;
            menu = hwnd;
            return false;
        }, 0);
        return menu;
    }

    private static uint? ReadInputTime()
    {
        var info = new NativeMethods.LastInputInfo { Size = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>() };
        return NativeMethods.GetLastInputInfo(ref info) ? info.Time : null;
    }

    internal static void DismissOwnedModeMenu(nint menu, nint player, int processId, uint? inputBeforeOpen, uint? lastInput)
    {
        // The menu is a separate top-level window. Never dismiss the player itself,
        // a modal that has disabled the player, or a popup the user may now be using.
        const int disabledStyle = 0x08000000;
        if (menu == 0 || menu == player || !inputBeforeOpen.HasValue || inputBeforeOpen != lastInput ||
            !NativeMethods.IsWindowVisible(menu) || (NativeMethods.GetWindowLong(player, NativeMethods.GWL_STYLE) & disabledStyle) != 0 ||
            !BackgroundPlayerWindow.Owns(player, processId) || !BackgroundPlayerWindow.Owns(menu, processId) ||
            NativeMethods.GetAncestor(menu, 3 /* GA_ROOTOWNER */) != player || ReadCaption(menu) != "播放模式")
            return;
        NativeMethods.SetWindowPos(menu, 0, 0, 0, 0, 0, NativeMethods.SWP_HIDEWINDOW | NativeMethods.SWP_NOACTIVATE |
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE);
    }

    private static MediaRepeatMode ReadMode(string name) => name switch
    {
        "顺序播放" => MediaRepeatMode.Off,
        "单曲播放" => MediaRepeatMode.Once,
        "列表循环" => MediaRepeatMode.All,
        "单曲循环" => MediaRepeatMode.One,
        "随机播放" => MediaRepeatMode.Shuffle,
        _ => MediaRepeatMode.Unavailable
    };

    internal static bool MatchesCaption(string caption, string title, string artist) =>
        MatchesCaptionNormalized(caption, title, artist);

    internal static bool MatchesCaptionNormalized(string caption, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(caption) || string.IsNullOrWhiteSpace(title))
            return false;

        if (TryExtractDirectCaptionBody(caption, out var directBody) && MatchesBody(directBody, title, artist))
            return true;

        return TryExtractRotatedCaptionBody(caption, out var rotatedBody) && MatchesBody(rotatedBody, title, artist);
    }

    private static bool MatchesBody(string body, string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(body))
            return false;

        if (TitlesMatchLoosely(body, title))
            return true;
        if (string.IsNullOrWhiteSpace(artist))
            return false;

        foreach (Match separator in CaptionSeparatorRegex.Matches(body))
        {
            var left = body[..separator.Index].Trim();
            var right = body[(separator.Index + separator.Length)..].Trim();
            if (left.Length == 0 || right.Length == 0)
                continue;

            if ((TitlesMatchLoosely(left, title) && ArtistsMatchLoosely(right, artist)) ||
                (ArtistsMatchLoosely(left, artist) && TitlesMatchLoosely(right, title)))
                return true;
        }

        return false;
    }

    internal static bool TitlesMatchLoosely(string candidate, string expectedTitle)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(expectedTitle))
            return false;

        var left = NormalizeTrackText(candidate);
        var right = NormalizeTrackText(expectedTitle);
        if (left.Length == 0 || right.Length == 0)
            return false;

        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;

        var leftBase = StripTrailingParenthetical(left);
        var rightBase = StripTrailingParenthetical(right);
        if (string.Equals(leftBase, rightBase, StringComparison.Ordinal))
            return true;

        if (string.Equals(CollapsePunctuationSpacing(leftBase), CollapsePunctuationSpacing(rightBase), StringComparison.Ordinal))
            return true;

        return MatchesEllipsisPrefix(left, right) ||
               MatchesEllipsisPrefix(right, left) ||
               MatchesEllipsisPrefix(left, rightBase) ||
               MatchesEllipsisPrefix(right, leftBase);
    }

    internal static bool ArtistsMatchLoosely(string candidate, string expectedArtist)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(expectedArtist))
            return false;

        var left = NormalizeTrackText(candidate);
        var right = NormalizeTrackText(expectedArtist);
        if (left.Length == 0 || right.Length == 0)
            return false;

        if (string.Equals(left, right, StringComparison.Ordinal))
            return true;

        var leftTokens = SplitArtists(left);
        var rightTokens = SplitArtists(right);
        if (leftTokens.Length > 0 && leftTokens.Length == rightTokens.Length)
        {
            if (leftTokens.SequenceEqual(rightTokens, StringComparer.Ordinal))
                return true;

            var leftStripped = leftTokens.Select(StripTrailingParenthetical).ToArray();
            var rightStripped = rightTokens.Select(StripTrailingParenthetical).ToArray();
            if (leftStripped.SequenceEqual(rightStripped, StringComparer.Ordinal))
                return true;

            if (new HashSet<string>(leftStripped, StringComparer.Ordinal).SetEquals(rightStripped))
                return true;
        }

        var canonicalLeft = CanonicalizeArtistForEllipsis(left);
        var canonicalRight = CanonicalizeArtistForEllipsis(right);
        return MatchesEllipsisPrefix(canonicalLeft, canonicalRight) ||
               MatchesEllipsisPrefix(canonicalRight, canonicalLeft);
    }

    private static bool TryExtractDirectCaptionBody(string caption, out string body)
    {
        body = string.Empty;
        var trimmed = caption.Trim();
        var suffixMatch = CaptionSuffixRegex.Match(trimmed);
        if (!suffixMatch.Success)
            return false;

        body = trimmed[..suffixMatch.Index].Trim();
        return body.Length > 0;
    }

    private static bool TryExtractRotatedCaptionBody(string caption, out string body)
    {
        body = string.Empty;
        if (caption.Length < 8)
            return false;

        // KuGou scrolls its window caption one character at a time (with 0, 1, or 2 separator spaces
        // and optional edition/version suffixes such as "酷狗音乐2024"). Unrotate a single full cycle.
        var doubled = string.Concat(caption, caption);
        var match = MarqueeSuffixRegex.Match(doubled);
        if (!match.Success || match.Index >= caption.Length || caption.Length <= match.Length)
            return false;

        var duplicate = match.NextMatch();
        if (duplicate.Success && duplicate.Index < match.Index + caption.Length)
            return false;

        body = doubled.Substring(match.Index + match.Length, caption.Length - match.Length).Trim();
        return body.Length > 0;
    }

    private static string NormalizeTrackText(string value)
    {
        var normalized = value.Trim().Normalize(NormalizationForm.FormKC)
            .Replace('\u2018', '\'')
            .Replace('\u2019', '\'')
            .Replace('\u201C', '"')
            .Replace('\u201D', '"')
            .Replace('\u2013', '-')
            .Replace('\u2014', '-')
            .Replace('\u2212', '-')
            .Replace('\u2010', '-');
        return WhitespaceRegex.Replace(normalized, " ").Trim().ToLowerInvariant();
    }

    private static string StripTrailingParenthetical(string normalized)
    {
        var current = normalized;
        while (true)
        {
            var match = TrailingParentheticalRegex.Match(current);
            if (!match.Success)
                break;

            var stripped = current[..match.Index].Trim();
            if (stripped.Length == 0)
                break;

            current = stripped;
        }

        return current;
    }

    private static string CollapsePunctuationSpacing(string normalized) =>
        PunctuationSpacingRegex.Replace(normalized, "$1");

    private static string[] SplitArtists(string normalized) =>
        CollaborationSeparatorRegex.Replace(normalized, "/")
            .Split(ArtistSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string CanonicalizeArtistForEllipsis(string normalized)
    {
        var endsWithEllipsis = normalized.EndsWith("...", StringComparison.Ordinal);
        var core = endsWithEllipsis ? normalized[..^3].TrimEnd() : normalized;
        var tokens = SplitArtists(core).Select(StripTrailingParenthetical).Where(t => t.Length > 0).ToArray();
        var joined = tokens.Length > 0 ? string.Join(" / ", tokens) : core;
        return endsWithEllipsis ? joined + "..." : joined;
    }

    private static bool MatchesEllipsisPrefix(string truncatedCandidate, string fullText)
    {
        if (!truncatedCandidate.EndsWith("...", StringComparison.Ordinal))
            return false;

        var prefix = truncatedCandidate[..^3].TrimEnd();
        if (!HasSufficientTruncationPrefix(prefix))
            return false;

        return fullText.Length >= prefix.Length &&
               fullText.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static bool HasSufficientTruncationPrefix(string prefix)
    {
        if (prefix.Length == 0)
            return false;

        var letterOrDigitCount = 0;
        var hasNonAsciiLetter = false;
        foreach (var ch in prefix)
        {
            if (char.IsLetterOrDigit(ch))
                letterOrDigitCount++;
            if (ch > 0x7F && char.IsLetter(ch))
                hasNonAsciiLetter = true;
        }

        return hasNonAsciiLetter ? letterOrDigitCount >= 2 : letterOrDigitCount >= 4;
    }

    internal static bool TryReadClock(string clock, out double position, out double duration)
    {
        position = duration = 0;
        var values = clock.Split('/', StringSplitOptions.TrimEntries);
        if (values.Length != 2 || !TryReadTime(values[0], out var left) || !TryReadTime(values[1], out var right) ||
            right <= 0 || left > right)
            return false;

        (position, duration) = (left, right);
        return true;
    }

    private static bool TryReadTime(string raw, out double seconds)
    {
        seconds = 0;
        var fields = raw.Split(':');
        if (fields.Length is not (2 or 3))
            return false;
        for (var index = 0; index < fields.Length; index++)
        {
            if (!int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out var part) ||
                part < 0 || (index > 0 && part >= 60))
                return false;
            seconds = seconds * 60 + part;
        }
        return true;
    }

    private static string ReadCaption(nint hwnd)
    {
        var value = new StringBuilder(512);
        GetWindowText(hwnd, value, value.Capacity);
        return value.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    private static extern nint GetWindowDpiAwarenessContext(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder output, int length);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible container, int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int received);

    [DllImport("oleacc.dll")]
    private static extern int WindowFromAccessibleObject(IAccessible pacc, out nint phwnd);
}
