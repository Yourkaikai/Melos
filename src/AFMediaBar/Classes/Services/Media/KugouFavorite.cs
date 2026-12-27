using Accessibility;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal static class KugouFavorite
{
    internal static bool Supports(MediaSnapshot track) =>
        track.IsConnected && KugouClientControls.IsSource(track.SourceId) && !string.IsNullOrWhiteSpace(track.Title);

    internal static Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token) =>
        Supports(track) ? KugouClientControls.ApplyFavoriteAsync(track, target, token) : Task.FromResult<bool?>(null);
}

internal static partial class KugouClientControls
{
    private sealed record Heart(nint Player, IAccessible Button, bool Liked);

    internal static async Task<bool?> ApplyFavoriteAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        if (!await Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
            return null;

        try
        {
            return await Task.Run<bool?>(async () =>
            {
                if (ReadHeart(track, token) is not { } before)
                    return null;

                try
                {
                    if (target is null || target == before.Liked)
                        return before.Liked;

                    token.ThrowIfCancellationRequested();
                    if (!IsWindowEnabled(before.Player) || HasBlockingModalPopup(before.Player) ||
                        !MatchesCaption(ReadCaption(before.Player), track.Title, track.Artist))
                        return null;
                    bool opensLevels = !target.Value && Name(before.Button) == "设置喜欢程度";
                    if (!opensLevels || !InvokeRemoveFromLevels(before.Player, track, token))
                    {
                        before.Button.accDoDefaultAction(0);
                        if (opensLevels)
                        {
                            for (int attempt = 0; attempt < 5; attempt++)
                            {
                                await Task.Delay(120, token).ConfigureAwait(false);
                                if (!IsWindowEnabled(before.Player) || HasBlockingModalPopup(before.Player))
                                    return null;
                                if (InvokeRemoveFromLevels(before.Player, track, token)) break;
                            }
                        }
                    }
                }
                catch (Exception error) when (IsAccessibilityFailure(error))
                {
                    // A button may be replaced during invocation. Read the result before deciding.
                }
                finally
                {
                    ReleaseOne(before.Button);
                }

                for (var attempt = 0; attempt < 8; attempt++)
                {
                    await Task.Delay(200, token).ConfigureAwait(false);
                    // 取消喜欢时酷狗可能弹出模态"安全验证"弹窗并禁用主窗；一旦检测到主窗禁用或阻塞模态框，
                    // 立即退出并释放 Access 锁，避免连续空转 3.4 秒饿死时间轴轮询。
                    // Unliking can trigger a modal "安全验证" dialog that disables the main window; bail out immediately
                    // to release Access instead of burning ~3.4s starving timeline polling.
                    if (!IsWindowEnabled(before.Player) || HasBlockingModalPopup(before.Player))
                        return null;
                    if (ReadHeart(track, token) is not { } after)
                        continue;
                    ReleaseOne(after.Button);
                    if (after.Player == before.Player && after.Liked == target)
                        return after.Liked;
                }
                return null;
            }, token).ConfigureAwait(false);
        }
        finally
        {
            Access.Release();
        }
    }

    private static Heart? ReadHeart(MediaSnapshot track, CancellationToken token)
    {
        var acquired = new List<IAccessible>();
        IAccessible? selected = null;
        try
        {
            var (player, _) = FindWindow(track);
            if (player == 0 || OpenAccessibility(player, acquired) is not { } root ||
                FindFooter(root, FooterSearchDepth, token, acquired) is not { } footer)
                return null;

            foreach (var group in Children(footer, acquired))
            {
                token.ThrowIfCancellationRequested();
                var groupNodes = Descendants(group, 4, 120, token, acquired).ToArray();
                if (!HasTrack(groupNodes, track))
                {
                    var clocks = groupNodes.Select(Name).Where(text => TryReadClock(text, out _, out _)).Distinct().Take(2).ToArray();
                    if (!IsDetailFooter(track.Artist, groupNodes.Any(node => Name(node) == "收起歌曲详情页"),
                        clocks.FirstOrDefault(), clocks.Length > 1 || groupNodes.Any(node =>
                            Role(node) == TextRole && !string.IsNullOrWhiteSpace(Name(node)) && !TryReadClock(Name(node), out _, out _))))
                        continue;
                }

                // This group contains the current track and clock. It excludes the lyric window,
                // recommendation list and MV controls, each of which also exposes favorite buttons.
                var buttons = groupNodes
                    .Where(item => Role(item) == ButtonRole && FavoriteState(item).HasValue)
                    .Take(2).ToArray();
                if (buttons.Length != 1 || FavoriteState(buttons[0]) is not { } liked ||
                    !MatchesCaption(ReadCaption(player), track.Title, track.Artist))
                    return null;
                selected = buttons[0];
                return new Heart(player, selected, liked);
            }
        }
        catch (Exception error) when (IsAccessibilityFailure(error))
        {
            // The client can replace its footer when the user changes tracks or skins.
        }
        finally
        {
            ReleaseAll(acquired, selected);
        }
        return null;
    }

    private static bool? FavoriteState(IAccessible button)
    {
        var state = Convert.ToInt32(button.get_accState(0));
        if ((state & 1) != 0)
            return null;
        return Name(button) switch
        {
            "我喜欢" => (state & (0x08 | 0x10)) != 0,
            "取消喜欢" or "已喜欢" or "设置喜欢程度" => true,
            _ => null
        };
    }

    /// <summary>
    /// 检测酷狗主窗是否被模态弹窗（例如取消喜欢时触发的"安全验证"对话框）禁用或阻塞；
    /// 非模态提示（如"歌曲收藏成功"吐司）不会禁用主窗，不会被误判为阻塞。
    /// Detects whether KuGou's main window is disabled or blocked by a modal popup (such as the "安全验证" verification
    /// dialog on unlike); non-modal toasts such as "歌曲收藏成功" leave the owner enabled and are not treated as blocking.
    /// </summary>
    internal static bool HasBlockingModalPopup(nint player)
    {
        if (player == 0)
            return false;
        if (!IsWindowEnabled(player))
            return true;

        var popup = GetLastActivePopup(player);
        if (popup == 0 || popup == player || !NativeMethods.IsWindowVisible(popup))
            return false;

        return IsBlockingModalCaption(ReadCaption(popup));
    }

    /// <summary>
    /// 判断归属弹窗标题是否属于安全验证类阻塞对话框。
    /// Determines whether an owned popup caption identifies a verification modal dialog.
    /// </summary>
    internal static bool IsBlockingModalCaption(string? caption)
    {
        if (string.IsNullOrWhiteSpace(caption))
            return false;
        var trimmed = caption.Trim();
        return trimmed.Contains("安全验证", StringComparison.Ordinal) ||
               trimmed.Contains("滑块验证", StringComparison.Ordinal) ||
               trimmed.Contains("人机验证", StringComparison.Ordinal);
    }

    private static bool InvokeRemoveFromLevels(nint player, MediaSnapshot track, CancellationToken token)
    {
        var acquired = new List<IAccessible>();
        try
        {
            IAccessible? remove = null;
            NativeMethods.GetWindowThreadProcessId(player, out var processId);
            NativeMethods.EnumWindows((window, unused) =>
            {
                try
                {
                    if (window == player || !BackgroundPlayerWindow.Owns(window, processId) ||
                        !NativeMethods.IsWindowVisible(window) ||
                        NativeMethods.GetAncestor(window, 3) != player ||
                        OpenAccessibility(window, acquired) is not { } popup)
                        return true;
                    var items = Children(popup, acquired);
                    if (!items.Any(item => Role(item) == TextRole && Name(item) == "取消喜欢") ||
                        !items.Any(item => Role(item) == TextRole && Name(item) == "设置喜欢程度"))
                        return true;
                    // The three like levels are nested in a group. The removal button is
                    // the sole direct button and visually shares a column with its caption.
                    var buttons = items.Where(item => Role(item) == ButtonRole &&
                        (Convert.ToInt32(item.get_accState(0)) & 1) == 0).Take(2).ToArray();
                    if (buttons.Length != 1) return true;
                    var label = items.First(item => Role(item) == TextRole && Name(item) == "取消喜欢");
                    label.accLocation(out int lx, out int ly, out int lw, out _, 0);
                    buttons[0].accLocation(out int bx, out int by, out int bw, out int bh, 0);
                    if (bw <= 0 || bh <= 0 || lw <= 0 || bx + bw / 2 < lx || bx + bw / 2 >= lx + lw ||
                        by > ly || ly - by > bh * 3) return true;
                    remove = buttons[0];
                    return false;
                }
                catch (Exception error) when (IsAccessibilityFailure(error))
                {
                    // A transient sibling popup must not abort enumeration of the remaining windows.
                    return true;
                }
            }, 0);
            token.ThrowIfCancellationRequested();
            if (remove is null || !MatchesCaption(ReadCaption(player), track.Title, track.Artist)) return false;
            remove.accDoDefaultAction(0);
            return true;
        }
        finally { ReleaseAll(acquired); }
    }
}

