using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class YouTubeMusicFavoriteTests
{
    [TestMethod]
    public void LocalizedSmtcArtistNamesMatchOnlyTheSameRecording()
    {
        var player = MediaSnapshot.Disconnected with
        {
            Title = "BULGARIAN SLAVA FUNK (SLOWED) - BLVKZ", Artist = "ZØRO, BLVKZ", Duration = 139
        };
        var smtc = player with { Artist = "ZØRO和BLVKZ" };
        string[] artists = ["ZØRO", "BLVKZ"];
        Assert.IsTrue(YouTubeMusicFavorite.MatchesTrack(player, artists, smtc));
        Assert.IsFalse(YouTubeMusicFavorite.MatchesTrack(player, artists, smtc with { Artist = "ZØRO" }));
        Assert.IsFalse(YouTubeMusicFavorite.MatchesTrack(player, artists, smtc with { Duration = 180 }));
    }

    [TestMethod]
    public void GenericBrowserSessionAloneCannotWriteYouTubeLikes()
    {
        var track = MediaSnapshot.Disconnected with { SourceId = "Chrome" };
        Assert.IsFalse(YouTubeMusicFavorite.Supports(track));
        Assert.IsFalse(YouTubeMusicFavorite.Supports(track with { SourceId = "Chrome.music.apple.com" }));
        Assert.IsFalse(YouTubeMusicFavorite.Supports(track with { SourceId = "TIDAL.exe" }));
        Assert.IsTrue(YouTubeMusicFavorite.Supports(track with { SourceId = "YouTubeMusic.Web:chrome" }));
    }

    [TestMethod]
    public void ManuallySelectedPageMatchesOnlyItsOwnAudioProcess()
    {
        var resolver = new MediaSourceProcessResolver();
        Assert.IsTrue(resolver.Matches("YouTubeMusic.Web:ego", "YouTube Music", "ego", ""));
        Assert.IsFalse(resolver.Matches("YouTubeMusic.Web:ego", "YouTube Music", "chrome", "YouTube Music"));
    }
}
