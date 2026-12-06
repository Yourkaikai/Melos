using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal static class KuwoFavorite
{
    internal static bool Supports(MediaSnapshot track) => track.IsConnected &&
        !string.IsNullOrWhiteSpace(track.Title) &&
        MediaSourceKindPolicy.MatchesSourceId(track.SourceId, MediaSourceKindPolicy.KuwoIdFragments);

    internal static Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token) =>
        !Supports(track) ? Task.FromResult<bool?>(null) : Task.Run<bool?>(() =>
        {
            if (KuwoClientControls.FindCurrent(token) is not { } current ||
                !KuwoClientControls.Matches(current.Track, track) ||
                KuwoFooter.Read(current.Window) is not { Liked: bool liked } footer) return null;
            if (!target.HasValue || target == liked) return liked;
            if (!KuwoClientControls.IsCurrent(current.Window, track, token) ||
                !KuwoFooter.Click(current.Window, footer.Heart)) return null;

            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (token.WaitHandle.WaitOne(200)) token.ThrowIfCancellationRequested();
                if (!KuwoClientControls.IsCurrent(current.Window, track, token)) return null;
                if (KuwoFooter.Read(current.Window)?.Liked == target) return target;
            }
            return null;
        }, token);
}
