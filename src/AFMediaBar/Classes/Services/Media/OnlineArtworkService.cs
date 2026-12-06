// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Utils;
using Lyricify.Lyrics.Models;
using Lyricify.Lyrics.Providers.Web.QQMusic;
using Lyricify.Lyrics.Searchers;
using Lyricify.Lyrics.Searchers.Helpers;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 当系统 SMTC 未提供封面（如 QQ 音乐 VIP/试听曲目或未嵌入封面的播放器）时，
/// 从在线音乐源（QQ 音乐、网易云等）兜底检索并下载高清专辑封面。
/// Fetches high-resolution album artwork from online music sources (QQ Music, NetEase, etc.)
/// as a fallback when the system SMTC does not provide thumbnail artwork (e.g. QQ Music VIP tracks).
/// </summary>
public sealed class OnlineArtworkService
{
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(6) };
    private readonly Api _qqApi = new();

    /// <summary>
    /// 根据曲名、歌手和专辑异步检索并下载封面图像。
    /// Retrieves and downloads album artwork asynchronously based on title, artist, and album.
    /// </summary>
    public async Task<BitmapImage?> GetArtworkAsync(
        string title,
        string artist,
        string? album,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var startedAt = Stopwatch.GetTimestamp();
        var url = await GetArtworkUrlAsync(title, artist, album, cancellationToken);
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var image = await ArtworkLoader.GetImageFromUrlAsync(url, cancellationToken);
        if (image is not null)
        {
            AppLogService.Current?.Info(
                "Artwork",
                $"在线封面命中 / online artwork hit: \"{title}\" — \"{artist}\" ({Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:0} ms)");
        }

        return image;
    }

    /// <summary>
    /// 根据曲目元数据检索在线封面 URL。
    /// Searches for an online artwork URL based on track metadata.
    /// </summary>
    public async Task<string?> GetArtworkUrlAsync(
        string title,
        string artist,
        string? album,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(title, artist);
        var queryTitle = string.IsNullOrWhiteSpace(normalized.Title) ? title : normalized.Title;
        var queryArtist = normalized.Artist;

        var track = new TrackMetadata
        {
            Title = queryTitle,
            Artist = queryArtist,
            Album = album
        };

        // 1. QQ 音乐检索
        try
        {
            var match = await LyricsSearch.MatchWithFallbackAsync(
                track,
                Searchers.QQMusic,
                CompareHelper.MatchType.Low,
                cancellationToken);

            if (match is QQMusicSearchResult qq && !string.IsNullOrWhiteSpace(qq.Id))
            {
                var song = await _qqApi.GetSong(qq.Id);
                var mid = song?.Data?.FirstOrDefault()?.Album?.Mid;
                if (!string.IsNullOrWhiteSpace(mid))
                {
                    return $"https://y.gtimg.cn/music/photo_new/T002R300x300M000{mid}.jpg";
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 失败时继续尝试下一个源
        }

        cancellationToken.ThrowIfCancellationRequested();

        // 2. 网易云音乐检索
        try
        {
            var match = await LyricsSearch.MatchWithFallbackAsync(
                track,
                Searchers.Netease,
                CompareHelper.MatchType.Low,
                cancellationToken);

            if (match is NeteaseSearchResult ne && !string.IsNullOrWhiteSpace(ne.Id))
            {
                var json = await HttpClient.GetStringAsync(
                    $"https://music.163.com/api/song/detail/?id={ne.Id}&ids=%5B{ne.Id}%5D",
                    cancellationToken);

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("songs", out var songs) &&
                    songs.GetArrayLength() > 0 &&
                    songs[0].TryGetProperty("album", out var al) &&
                    al.TryGetProperty("picUrl", out var picUrlProp))
                {
                    var picUrl = picUrlProp.GetString();
                    if (!string.IsNullOrWhiteSpace(picUrl))
                    {
                        return picUrl;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // 忽略非致命异常
        }

        return null;
    }
}
