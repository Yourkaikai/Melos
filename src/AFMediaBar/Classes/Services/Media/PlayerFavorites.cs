using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal delegate Task<bool?> ApplyPlayerFavorite(MediaSnapshot track, bool? target, CancellationToken token);

internal static class PlayerFavorites
{
    internal static ApplyPlayerFavorite? For(MediaSnapshot track)
    {
        if (AppleMusicFavorite.Supports(track)) return AppleMusicFavorite.ApplyAsync;
        if (LxMusicFavorite.Supports(track)) return LxMusicFavorite.ApplyAsync;
        if (KugouFavorite.Supports(track)) return KugouFavorite.ApplyAsync;
        if (KuwoFavorite.Supports(track)) return KuwoFavorite.ApplyAsync;
        if (SodaFavorite.Supports(track)) return SodaFavorite.ApplyAsync;
        if (MusicPlayer2ClientControls.Supports(track)) return MusicPlayer2ClientControls.ApplyFavoriteAsync;
        return null;
    }
}
