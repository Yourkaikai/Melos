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
                    if (!MatchesCaption(ReadCaption(before.Player), track.Title, track.Artist))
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
                                if (InvokeRemoveFromLevels(before.Player, track, token)) break;
                            }
                        }
                    }
                }
                catch (System.Runtime.InteropServices.COMException)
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
                FindFooter(root, 3, token, acquired) is not { } footer)
                return null;

            foreach (var group in Children(footer, acquired))
            {
                token.ThrowIfCancellationRequested();
                var items = Children(group, acquired).SelectMany(child => Children(child, acquired)).ToArray();
                if (!HasTrack(items, track, acquired))
                    continue;

                // This group contains the current track and clock. It excludes the lyric window,
                // recommendation list and MV controls, each of which also exposes favorite buttons.
                var buttons = items.SelectMany(item => Children(item, acquired))
                    .SelectMany(item => Children(item, acquired))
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

    private static bool InvokeRemoveFromLevels(nint player, MediaSnapshot track, CancellationToken token)
    {
        var acquired = new List<IAccessible>();
        try
        {
            IAccessible? remove = null;
            NativeMethods.GetWindowThreadProcessId(player, out var processId);
            NativeMethods.EnumWindows((window, unused) =>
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
            }, 0);
            token.ThrowIfCancellationRequested();
            if (remove is null || !MatchesCaption(ReadCaption(player), track.Title, track.Artist)) return false;
            remove.accDoDefaultAction(0);
            return true;
        }
        finally { ReleaseAll(acquired); }
    }
}

