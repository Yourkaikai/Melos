namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 「我喜欢」歌单里的一条曲目摘要：用于同名多版本时把搜索命中回绑到用户真正收藏的那条。
/// A liked-playlist track summary: remaps a catalog search hit onto the version the user actually hearted when
/// the same title has multiple mids.
/// </summary>
/// <param name="Mid">歌曲 mid。/ Song mid.</param>
/// <param name="Id">数字 songId；缺失为 0。/ Numeric songId; 0 when missing.</param>
/// <param name="Title">曲名。/ Title.</param>
/// <param name="Artist">歌手（多歌手用 / 拼接）。/ Artist (multi-artist joined with /).</param>
/// <param name="IntervalSeconds">时长秒；未知为 null。/ Duration in seconds; null when unknown.</param>
public sealed record QQMusicFavoriteLikedTrack(
    string Mid,
    long Id,
    string Title,
    string Artist,
    int? IntervalSeconds);
