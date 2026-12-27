// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Services.Lyrics;

namespace AFMediaBar.Classes.Services;

// Keep edition names, dates and venues. A source label, missing tag or local
// file-format/disc suffix does not establish a catalog release.
internal readonly record struct RecordingAlbum(string? Name, string? Rating)
{
    private static readonly Regex LocalTag = new(@"\[(?:FLAC|APE|WAV|MP3)\](?:\s*(?:CD|Disc)\s*\d+)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Decoration = new(
        @"(?:\s+[-–—]\s+(?:Single|EP)|[\[(【]\s*(?<rating>Explicit|Clean)\s*[\])】])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static RecordingAlbum From(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return default;
        var album = TrackText.Clean(text).Normalize(NormalizationForm.FormKC);
        if (LocalTag.IsMatch(album)) return default;
        string? rating = null;
        while (Decoration.Match(album) is { Success: true } suffix)
        {
            if (suffix.Groups["rating"].Success) rating ??= suffix.Groups["rating"].Value.ToUpperInvariant();
            album = album[..suffix.Index].Trim();
        }
        if (album is ['《', .., '》']) album = album[1..^1];
        var name = Regex.Replace(album, @"\s+", "").ToUpperInvariant();
        if (name is "" or "?" or "UNKNOWNALBUM" or "未知专辑" or "未知專輯" or
            "QQ音乐" or "QQMUSIC" or "网易云音乐" or "酷狗音乐" or "酷我音乐" or
            "APPLEMUSIC" or "YOUTUBEMUSIC" or "SPOTIFY")
            return default;
        return new(name, rating);
    }

    internal static bool Conflicts(string? previous, string? current)
    {
        if (previous == current || string.IsNullOrWhiteSpace(previous) || string.IsNullOrWhiteSpace(current))
            return false;
        var prior = From(previous);
        var next = From(current);
        return prior.Name is not null && next.Name is not null && !prior.Matches(next);
    }

    internal bool Accepts(string? name, string? title = null)
    {
        if (Name is null) return true;
        var primary = From(name);
        var alternate = From(title);
        return (primary.Name is null && alternate.Name is null) || Matches(primary) || Matches(alternate);
    }

    internal bool Matches(RecordingAlbum other) =>
        other.Name is not null && (Rating is null || other.Rating is null || Rating == other.Rating) &&
        QQMusicDesktopCatalog.SameLabel(Name, other.Name, allowAlias: true);
}
