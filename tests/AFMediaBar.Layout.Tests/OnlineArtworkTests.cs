// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading.Tasks;
using AFMediaBar.Classes.Services;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Searchers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class OnlineArtworkTests
{
    private readonly OnlineArtworkService _service = new();

    [TestMethod]
    public async Task BlankTitleReturnsNull()
    {
        var url = await _service.GetArtworkUrlAsync(string.Empty, "Artist", null, default);
        Assert.IsNull(url);

        var image = await _service.GetArtworkAsync("   ", "Artist", null, default);
        Assert.IsNull(image);
    }

    [TestMethod]
    [DataRow("晴天", "周杰伦")]
    [DataRow("exile", "Taylor Swift/Bon Iver")]
    public async Task ArtworkSelectionPrefersTheRequestedPerformersWithoutNetwork(string title, string artist)
    {
        var track = new TrackMetadata { Title = title, Artist = artist };
        var matched = new QQMusicSearchResult(title, artist.Split('/'), "Studio", null, 200000, "101", "correct");
        var other = new QQMusicSearchResult(title, ["Unrelated"], "Studio", null, 200000, "102", "wrong");
        var result = await OnlineArtworkService.FindArtworkAsync(track,
            _ => Task.FromResult<System.Collections.Generic.List<ISearchResult>?>([other, matched]), default);
        Assert.AreSame(matched, result);
    }

    // Live catalogs sometimes return no results on a hosted worker. Retry only
    // that case. Errors and malformed URLs must still fail on the first attempt.
    private async Task<string?> LiveArtworkUrlAsync(string title, string artist)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            var url = await _service.GetArtworkUrlAsync(title, artist, null, default);
            if (url is not null) return url;
            Console.WriteLine($"No artwork result for {title} on attempt {attempt}/3.");
            if (attempt < 3) await Task.Delay(TimeSpan.FromSeconds(attempt));
        }
        return null;
    }

    [TestMethod]
    public async Task TestGetArtworkUrlForExile()
    {
        var url = await LiveArtworkUrlAsync("exile", "Taylor Swift/Bon Iver");
        Assert.IsNotNull(url);
        StringAssert.StartsWith(url, "http");
    }

    [TestMethod]
    public async Task TestGetArtworkUrlForChineseTrack()
    {
        var url = await LiveArtworkUrlAsync("晴天", "周杰伦");
        Assert.IsNotNull(url);
        StringAssert.StartsWith(url, "http");
    }
}
