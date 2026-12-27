// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;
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
    /// <summary>
    /// 认为 SMTC 缩略图清晰可用的最小长边像素阈值；低于此值的低清封面应尝试在线补全高清封面。
    /// Minimum acceptable long-edge pixel dimension for an SMTC thumbnail; lower-resolution covers should be upgraded from online sources.
    /// </summary>
    public const int MinimumAcceptableThumbnailPixels = 200;

    private static HttpClient HttpClient => LyricsHttpClients.Catalog;
    private readonly Api _qqApi = new();

    /// <summary>
    /// 按当前性能档位的封面解码像素上限计算实际生效的低清判定阈值：
    /// 当节能档将封面解码上限限制在 160 px 时，不再要求已按上限解码的封面达到 200 px，避免每次切歌都触发无谓的在线封面升级请求。
    /// Resolves the effective minimum acceptable thumbnail dimension for the active decode cap,
    /// preventing Efficiency tier (160 px decode cap) from firing redundant online artwork lookups on every track.
    /// </summary>
    /// <param name="activeDecodeCap">当前生效的封面解码像素上限（像素）。/ Active artwork decode pixel width cap.</param>
    public static int ResolveMinimumAcceptableThumbnailPixels(int activeDecodeCap) =>
        activeDecodeCap > 0
            ? Math.Min(MinimumAcceptableThumbnailPixels, activeDecodeCap)
            : MinimumAcceptableThumbnailPixels;

    /// <summary>
    /// 判断给定像素尺寸的缩略图是否过糊（小于 <see cref="MinimumAcceptableThumbnailPixels"/>）需要高清升级。
    /// Determines whether a thumbnail of the given pixel dimensions is too low-resolution (below <see cref="MinimumAcceptableThumbnailPixels"/>) and should be upgraded.
    /// </summary>
    /// <param name="pixelWidth">像素宽度。/ Pixel width.</param>
    /// <param name="pixelHeight">像素高度。/ Pixel height.</param>
    public static bool IsLowResolutionThumbnail(int pixelWidth, int pixelHeight) =>
        IsLowResolutionThumbnail(pixelWidth, pixelHeight, MinimumAcceptableThumbnailPixels);

    /// <summary>
    /// 在给定当前封面解码像素上限的条件下，判断缩略图是否过糊需要高清升级。
    /// Determines whether a thumbnail of the given pixel dimensions is too low-resolution for the active decode cap and should be upgraded.
    /// </summary>
    /// <param name="pixelWidth">像素宽度。/ Pixel width.</param>
    /// <param name="pixelHeight">像素高度。/ Pixel height.</param>
    /// <param name="activeDecodeCap">当前生效的封面解码像素上限（像素）。/ Active artwork decode pixel width cap.</param>
    public static bool IsLowResolutionThumbnail(int pixelWidth, int pixelHeight, int activeDecodeCap) =>
        pixelWidth <= 0 || pixelHeight <= 0 || Math.Max(pixelWidth, pixelHeight) < ResolveMinimumAcceptableThumbnailPixels(activeDecodeCap);

    /// <summary>
    /// 判断现有封面是否缺失或低于当前性能档位的清晰度阈值，需要从在线封面服务升级高清版本。
    /// Determines whether an existing artwork image is missing or below the active performance tier's sharpness threshold and should be upgraded via online lookup.
    /// </summary>
    /// <param name="artwork">当前已加载的封面图像。/ Currently loaded artwork image.</param>
    public static bool NeedsResolutionUpgrade(ImageSource? artwork) =>
        NeedsResolutionUpgrade(artwork, HardwarePerformanceTierPolicy.CurrentBudget.ArtworkDecodePixelWidth);

    /// <summary>
    /// 在指定封面解码像素上限下，判断现有封面是否缺失或分辨率过低，需要从在线封面服务升级高清版本。
    /// Determines whether an existing artwork image is missing or too low-resolution for the specified decode cap and should be upgraded via online lookup.
    /// </summary>
    /// <param name="artwork">当前已加载的封面图像。/ Currently loaded artwork image.</param>
    /// <param name="activeDecodeCap">当前生效的封面解码像素上限（像素）。/ Active artwork decode pixel width cap.</param>
    public static bool NeedsResolutionUpgrade(ImageSource? artwork, int activeDecodeCap) => artwork switch
    {
        null => true,
        BitmapSource bitmap => IsLowResolutionThumbnail(bitmap.PixelWidth, bitmap.PixelHeight, activeDecodeCap),
        _ => false
    };

    /// <summary>
    /// 当现有封面缺失或分辨率低于 <see cref="MinimumAcceptableThumbnailPixels"/> 时，异步检索高清在线封面；
    /// 已有清晰封面时直接返回 <see langword="null"/>，避免无谓网络请求。
    /// Fetches a higher-resolution online cover when the existing artwork is missing or below
    /// <see cref="MinimumAcceptableThumbnailPixels"/>; returns <see langword="null"/> immediately when the existing cover is already sharp.
    /// </summary>
    /// <param name="existingArtwork">当前 SMTC 封面。/ Existing SMTC artwork.</param>
    /// <param name="title">曲名。/ Track title.</param>
    /// <param name="artist">歌手。/ Track artist.</param>
    /// <param name="album">专辑名。/ Album title.</param>
    /// <param name="cancellationToken">取消标记。/ Cancellation token.</param>
    public Task<BitmapImage?> UpgradeLowResolutionArtworkAsync(
        ImageSource? existingArtwork,
        string title,
        string artist,
        string? album,
        CancellationToken cancellationToken)
    {
        if (!NeedsResolutionUpgrade(existingArtwork))
        {
            return Task.FromResult<BitmapImage?>(null);
        }

        return GetArtworkAsync(title, artist, album, cancellationToken);
    }

    /// <summary>
    /// 根据曲名、歌手和专辑异步检索并下载封面图像。
    /// Retrieves and downloads album artwork asynchronously based on title, artist, and album.
    /// </summary>
    public Task<BitmapImage?> GetArtworkAsync(
        string title,
        string artist,
        string? album,
        CancellationToken cancellationToken) =>
        GetArtworkForSourceAsync(null, title, artist, album, cancellationToken);

    internal async Task<BitmapImage?> GetArtworkForSourceAsync(string? sourceId,
        string title, string artist, string? album, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var startedAt = Stopwatch.GetTimestamp();
        var url = await GetArtworkUrlAsync(title, artist, album, cancellationToken, sourceId).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var image = await ArtworkLoader.GetImageFromUrlAsync(url, cancellationToken).ConfigureAwait(false);
        if (image is not null)
        {
            AppLogService.Current?.Info(
                "Artwork",
                $"在线封面命中 / online artwork hit: \"{title}\" — \"{artist}\" ({Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds:0} ms)");
        }

        return image;
    }

    // A conflicting hit must not stop the next (album-free) query or hide a better
    // result in the same page. Check the recording and album independently.
    internal static async Task<ISearchResult?> FindArtworkAsync(
        TrackMetadata track, Func<string, Task<List<ISearchResult>?>> search, CancellationToken token)
    {
        var requested = RecordingAlbum.From(track.Album);
        ISearchResult? fallback = null;
        const CompareHelper.MatchType minimum = CompareHelper.MatchType.Low;
        var match = await LyricsSearch.FindAsync(track, SearchReleaseAsync,
            minimum, token, boundedArtwork: true).ConfigureAwait(false);
        return match ?? fallback;

        async Task<List<ISearchResult>?> SearchReleaseAsync(string keyword)
        {
            var candidates = await search(keyword).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (candidates is not { Count: > 0 }) return candidates;

            var matches = new List<ISearchResult>();
            var missing = new List<ISearchResult>();
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate.Title)) continue;
                if (string.IsNullOrWhiteSpace(track.Artist))
                {
                    if (!string.Equals(track.Title?.Trim(), candidate.Title.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;
                }
                else
                {
                    // Release matching below handles translated names, EP suffixes and album ratings.
                    var recording = new TrackMetadata { Title = track.Title, Artist = track.Artist, Album = candidate.Album };
                    if (LyricsMatchPolicy.Evaluate(recording, candidate) < CompareHelper.MatchType.High) continue;
                }
                if (requested.Name is null) { matches.Add(candidate); continue; }
                var album = RecordingAlbum.From(candidate.Album);
                if (album.Name is null) missing.Add(candidate);
                else if (requested.Matches(album)) matches.Add(candidate);
            }

            // A missing album can outscore a differently formatted exact release. Keep
            // that copy as a fallback while checking the remaining queries for proof.
            if (missing.Count == candidates.Count && fallback is null) return missing;
            if (missing.Count > 0)
                Interlocked.CompareExchange(ref fallback, LyricsSearch.SelectRecording(track, missing, minimum, out _), null);
            if (fallback is not null)
            {
                var song = new TrackMetadata { Title = track.Title, Artist = track.Artist };
                matches.RemoveAll(item => CompareHelper.CompareTrack(song, item) < CompareHelper.MatchType.VeryHigh);
            }
            return matches;
        }
    }

    /// <summary>
    /// 根据曲目元数据检索在线封面 URL。
    /// Searches for an online artwork URL based on track metadata.
    /// </summary>
    public Task<string?> GetArtworkUrlAsync(
        string title,
        string artist,
        string? album,
        CancellationToken cancellationToken) =>
        GetArtworkUrlAsync(title, artist, album, cancellationToken, null);

    private async Task<string?> GetArtworkUrlAsync(string title, string artist, string? album,
        CancellationToken parent, string? sourceId)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(parent);
        budget.CancelAfter(TimeSpan.FromSeconds(7));
        try { return await ResolveUrlAsync(title, artist, album, sourceId, budget.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!parent.IsCancellationRequested && budget.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<string?> ResolveUrlAsync(string title, string artist, string? album, string? sourceId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var normalized = TrackMetadataNormalizer.NormalizeForEnrichment(title, artist, sourceId, album);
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
            var match = await FindArtworkAsync(track, Searchers.QQMusic.GetSearcher().SearchForResults,
                cancellationToken).ConfigureAwait(false);

            if (match is QQMusicSearchResult qq && qq.Id is { Length: > 0 and <= 48 } && qq.Id.All(char.IsAsciiLetterOrDigit))
            {
                LyricifyHttpTimeoutConfig.EnsureConfigured(_qqApi);
                var song = await LyricifyHttpTimeoutConfig
                    .AwaitObservingFaultAsync(_qqApi.GetSong(qq.Id), cancellationToken)
                    .ConfigureAwait(false);
                var release = song?.Data?.FirstOrDefault()?.Album;
                var mid = release?.Mid;
                if (mid is { Length: > 0 and <= 48 } && mid.All(char.IsAsciiLetterOrDigit) && RecordingAlbum.From(album).Accepts(release?.Name, release?.Title))
                {
                    return $"https://y.gtimg.cn/music/photo_new/T002R800x800M000{mid}.jpg";
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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
            var match = await FindArtworkAsync(track, Searchers.Netease.GetSearcher().SearchForResults,
                cancellationToken).ConfigureAwait(false);

            if (match is NeteaseSearchResult ne && ne.Id is { Length: > 0 and <= 20 } && ne.Id.All(char.IsAsciiDigit))
            {
                var json = await HttpClient.GetStringAsync(
                    $"https://music.163.com/api/song/detail/?id={ne.Id}&ids=%5B{ne.Id}%5D",
                    cancellationToken).ConfigureAwait(false);

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("songs", out var songs) &&
                    songs.GetArrayLength() > 0 &&
                    songs[0].TryGetProperty("album", out var al) &&
                    (!al.TryGetProperty("name", out var name) || RecordingAlbum.From(album).Accepts(name.GetString())) &&
                    al.TryGetProperty("picUrl", out var picUrlProp))
                {
                    var picUrl = picUrlProp.GetString();
                    if (!string.IsNullOrWhiteSpace(picUrl))
                    {
                        return Uri.TryCreate(picUrl, UriKind.Absolute, out var picUri)
                            ? ArtworkLoader.NormalizeArtworkUri(picUri, 800).AbsoluteUri
                            : picUrl;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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
