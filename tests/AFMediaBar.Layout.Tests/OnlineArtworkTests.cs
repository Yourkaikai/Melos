// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading.Tasks;
using AFMediaBar.Classes.Services;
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
    public async Task TestGetArtworkUrlForExile()
    {
        var url = await _service.GetArtworkUrlAsync("exile", "Taylor Swift/Bon Iver", null, default);
        Assert.IsNotNull(url);
        StringAssert.StartsWith(url, "http");
    }

    [TestMethod]
    public async Task TestGetArtworkUrlForChineseTrack()
    {
        var url = await _service.GetArtworkUrlAsync("晴天", "周杰伦", null, default);
        Assert.IsNotNull(url);
        StringAssert.StartsWith(url, "http");
    }
}
