using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 酷我音乐「我喜欢」收藏状态读取与后台切换适配；与 <see cref="KuwoClientControls.Access"/> 串行同步以避免竞态。
/// Read and background toggle adapter for KuWo Music's favorite heart, synchronized on <see cref="KuwoClientControls.Access"/>.
/// </summary>
internal static class KuwoFavorite
{
    internal static bool Supports(MediaSnapshot track) => track.IsConnected &&
        !string.IsNullOrWhiteSpace(track.Title) &&
        MediaSourceKindPolicy.MatchesSourceId(track.SourceId, MediaSourceKindPolicy.KuwoIdFragments);

    internal static async Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        if (!Supports(track))
        {
            return null;
        }

        if (!await KuwoClientControls.Access.WaitAsync(TimeSpan.FromMilliseconds(800), token).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            return await Task.Run<bool?>(() =>
            {
                if (KuwoClientControls.FindCurrent(token) is not { } current ||
                    !KuwoClientControls.Matches(current.Track, track))
                {
                    return null;
                }

                // Never restore or flash a minimized window just to sample pixels for the heart glyph.
                if (NativeMethods.IsIconic(current.Window) || !NativeMethods.IsWindowVisible(current.Window))
                {
                    return null;
                }

                if (KuwoFooter.Read(current.Window) is not { Liked: bool liked } footer ||
                    footer.ClientLayout.Heart.IsEmpty)
                {
                    return null;
                }

                if (!target.HasValue || target.Value == liked)
                {
                    return liked;
                }

                if (!KuwoClientControls.IsCurrent(current.Window, track, token) ||
                    !KuwoFooter.ClickClient(current.Window, footer.ClientLayout.Heart))
                {
                    return null;
                }

                for (int attempt = 0; attempt < 10; attempt++)
                {
                    if (token.WaitHandle.WaitOne(180))
                    {
                        token.ThrowIfCancellationRequested();
                    }

                    if (!KuwoClientControls.IsCurrent(current.Window, track, token) ||
                        NativeMethods.IsIconic(current.Window) ||
                        !NativeMethods.IsWindowVisible(current.Window))
                    {
                        return null;
                    }

                    if (KuwoFooter.Read(current.Window)?.Liked == target)
                    {
                        return target;
                    }
                }

                return null;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        finally
        {
            KuwoClientControls.Access.Release();
        }
    }
}
