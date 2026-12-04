// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using Windows.Storage.Streams;

namespace AFMediaBar.Classes.Utils;

/// <summary>
/// 负责媒体封面的内容哈希、加载、解码、裁剪和缩略图缓存。
/// Handles content hashing, loading, decoding, cropping, and thumbnail caching for media artwork.
/// </summary>
internal static class ArtworkLoader
{
    private const int MaxThumbnailSize = 256;
    private const int CacheEntryLimit = 5;
    private static readonly LruCache<int, BitmapImage?> ThumbnailCache = new(CacheEntryLimit);
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly AsyncLocal<int> CurrentHashCodeContext = new();
    private static int _currentHashCode;

    /// <summary>
    /// 获取当前异步上下文最近加载的缩略图哈希；上下文没有值时使用进程内最近值。
    /// Gets the most recently loaded thumbnail hash for the current async context, falling back to the process-wide latest value.
    /// </summary>
    internal static int CurrentThumbnailHash =>
        CurrentHashCodeContext.Value != 0 ? CurrentHashCodeContext.Value : _currentHashCode;

    /// <summary>
    /// 读取缩略图内容并计算稳定哈希，用于缓存键。
    /// Reads thumbnail content and computes a stable hash for cache keys.
    /// </summary>
    /// <param name="thumbnail">缩略图流引用。/ Thumbnail stream reference.</param>
    /// <returns>内容哈希；读取失败时返回对象哈希。/ Content hash, or the object hash when reading fails.</returns>
    internal static int GetStableThumbnailHash(IRandomAccessStreamReference thumbnail)
    {
        if (thumbnail == null)
            return 0;

        try
        {
            using Stream stream = thumbnail.OpenReadAsync().GetAwaiter().GetResult().AsStreamForRead();
            using SHA256 sha256 = SHA256.Create();
            byte[] hashBytes = sha256.ComputeHash(stream);
            return BitConverter.ToInt32(hashBytes, 0);
        }
        catch (Exception)
        {
            return thumbnail.GetHashCode();
        }
    }

    /// <summary>
    /// 同步加载并缓存 WinRT 缩略图，同时更新当前异步上下文的封面哈希。
    /// 从可定位的媒体流计算缓存键，首次命中该封面时才解码。
    /// Synchronously loads and caches a WinRT thumbnail while updating the current async context artwork hash.
    /// Hashes the seekable media stream and decodes a cache miss directly from it.
    /// </summary>
    /// <param name="thumbnail">缩略图流引用。/ Thumbnail stream reference.</param>
    /// <param name="maxThumbnailSize">最大解码宽度。/ Maximum decoded width.</param>
    /// <returns>冻结的 WPF 位图；输入无效或读取解码失败时返回 null。/ Frozen WPF bitmap, or null when invalid or unreadable.</returns>
    internal static BitmapImage? GetThumbnail(
        IRandomAccessStreamReference? thumbnail,
        int maxThumbnailSize = MaxThumbnailSize)
    {
        if (thumbnail == null)
            return null;

        try
        {
            using var winrtStream = thumbnail.OpenReadAsync().GetAwaiter().GetResult();
            using var sourceStream = winrtStream.AsStreamForRead();
            return DecodeThumbnail(sourceStream, maxThumbnailSize);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ArtworkLoader] Failed to read SMTC thumbnail: {ex}");
            AppLogService.Current?.Warn("Artwork", $"SMTC 封面读取失败，已回退无图 / SMTC thumbnail read failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 从原始图像字节计算内容哈希并解码、缓存冻结的 WPF 位图；空字节或无法解码的数据返回 null 而不抛出。
    /// Computes the content hash, decodes, and caches a frozen WPF bitmap from raw image bytes;
    /// returns null instead of throwing on empty or corrupt data.
    /// </summary>
    internal static BitmapImage? DecodeThumbnailBytes(byte[] bytes, int maxThumbnailSize = MaxThumbnailSize)
    {
        if (bytes is null || bytes.Length == 0)
            return null;

        using var stream = new MemoryStream(bytes, writable: false);
        return DecodeThumbnail(stream, maxThumbnailSize);
    }

    private static BitmapImage? DecodeThumbnail(Stream stream, int maxThumbnailSize)
    {
        if (stream.Length == 0) return null;
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(stream, hash);
        var hashCode = BitConverter.ToInt32(hash);
        if (hashCode == 0)
            hashCode = 1;

        if (ThumbnailCache.TryGetValue(hashCode, out var cachedImage))
        {
            if (cachedImage is not null) SetCurrentHash(hashCode);
            return cachedImage;
        }

        try
        {
            stream.Position = 0;
            BitmapImage image = new();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = maxThumbnailSize;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();

            ThumbnailCache.Set(hashCode, image);
            SetCurrentHash(hashCode);
            return image;
        }
        catch (Exception ex)
        {
            // A new payload has its own cache key. Repeated timeline events can reuse this failure.
            if (ex is IOException or NotSupportedException or FormatException)
                ThumbnailCache.Set(hashCode, null);
            Debug.WriteLine($"[ArtworkLoader] Failed to decode SMTC thumbnail: {ex}");
            AppLogService.Current?.Warn("Artwork", $"SMTC 封面解码失败，已回退无图 / SMTC thumbnail decode failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 从 URL 下载并解码封面；失败或非 2xx 时返回 null，取消请求继续向上传播。
    /// Downloads and decodes artwork from a URL; returns null on failure or non-2xx and propagates cancellation.
    /// </summary>
    /// <param name="url">封面 URL。/ Artwork URL.</param>
    /// <param name="cancellationToken">取消标记。/ Cancellation token.</param>
    /// <returns>冻结的 WPF 位图；下载或解码失败时返回 null。/ Frozen WPF bitmap, or null when download or decoding fails.</returns>
    internal static async Task<BitmapImage?> GetImageFromUrlAsync(
        string url,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;

        try
        {
            using var response = await HttpClient.GetAsync(uri, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = MaxThumbnailSize;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 丢弃缩略图缓存；已经交给界面的位图不受影响（界面自己持有引用），丢掉的只是"下次不用重新解码"的那一份。
    /// Drops the thumbnail cache. Bitmaps already handed to the interface stay alive because it holds its own references; what is dropped is only the
    /// copy that saved a re-decode.
    /// </summary>
    internal static void ClearCache() => ThumbnailCache.Clear();

    /// <summary>
    /// 从缩略图中心裁剪正方形区域。
    /// Crops a centered square region from a thumbnail.
    /// </summary>
    /// <param name="sourceImage">源位图。/ Source bitmap.</param>
    /// <returns>冻结的正方形位图；源为空时返回 null。/ Frozen square bitmap, or null when the source is null.</returns>
    internal static CroppedBitmap? CropToSquare(BitmapImage? sourceImage)
    {
        if (sourceImage == null)
            return null;

        var size = (int)Math.Min(sourceImage.PixelWidth, sourceImage.PixelHeight);
        var x = (sourceImage.PixelWidth - size) / 2;
        var y = (sourceImage.PixelHeight - size) / 2;
        var croppedBitmap = new CroppedBitmap(sourceImage, new Int32Rect(x, y, size, size));
        croppedBitmap.Freeze();
        return croppedBitmap;
    }

    /// <summary>
    /// 尝试读取指定哈希对应的缓存缩略图。
    /// Attempts to read the cached thumbnail associated with the specified hash.
    /// </summary>
    internal static bool TryGetCachedThumbnail(int hashCode, out BitmapImage? image) =>
        ThumbnailCache.TryGetValue(hashCode, out image);

    private static void SetCurrentHash(int hashCode)
    {
        _currentHashCode = hashCode;
        CurrentHashCodeContext.Value = hashCode;
    }
}
