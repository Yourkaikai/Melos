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
        CurrentHashCodeContext.Value != 0 ? CurrentHashCodeContext.Value : Volatile.Read(ref _currentHashCode);

    /// <summary>按当前硬件性能档位解析封面解码目标像素宽度。/ Resolves the target decode pixel width for the active performance tier.</summary>
    internal static int ResolveDecodePixelWidth() =>
        Math.Clamp(HardwarePerformanceTierPolicy.CurrentBudget.ArtworkDecodePixelWidth, 64, MaxThumbnailSize);

    /// <summary>
    /// Reads the provider stream asynchronously so a slow player cannot hold the UI thread.
    /// </summary>
    /// <param name="thumbnail">缩略图流引用。/ Thumbnail stream reference.</param>
    /// <param name="token">Cancelled on track replacement or timeout.</param>
    internal static async Task<(BitmapImage? Image, int Hash)> ReadThumbnailAsync(
        IRandomAccessStreamReference thumbnail, CancellationToken token)
    {
        try
        {
            using var winrtStream = await thumbnail.OpenReadAsync().AsTask(token).ConfigureAwait(false);
            using var sourceStream = winrtStream.AsStreamForRead();
            token.ThrowIfCancellationRequested();
            var image = DecodeThumbnail(sourceStream, ResolveDecodePixelWidth(), out var hash, token);
            return (image, hash);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return default;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ArtworkLoader] Failed to read SMTC thumbnail: {ex}");
            AppLogService.Current?.Warn("Artwork", $"SMTC 封面读取失败，已回退无图 / SMTC thumbnail read failed: {ex.GetType().Name}: {ex.Message}");
            return default;
        }
    }

    /// <summary>
    /// 从原始图像字节计算内容哈希并解码、缓存冻结的 WPF 位图；空字节或无法解码的数据返回 null 而不抛出。
    /// Computes the content hash, decodes, and caches a frozen WPF bitmap from raw image bytes;
    /// returns null instead of throwing on empty or corrupt data.
    /// </summary>
    internal static BitmapImage? DecodeThumbnailBytes(byte[] bytes, int maxThumbnailSize = 0)
    {
        if (bytes is null || bytes.Length == 0)
            return null;

        int targetWidth = maxThumbnailSize > 0 ? maxThumbnailSize : ResolveDecodePixelWidth();
        using var stream = new MemoryStream(bytes, writable: false);
        var image = DecodeThumbnail(stream, targetWidth, out var hash);
        if (image is not null) SetCurrentHash(hash);
        return image;
    }

    private static BitmapImage? DecodeThumbnail(Stream stream, int maxThumbnailSize, out int hashCode,
        CancellationToken token = default)
    {
        hashCode = 0;
        if (stream.Length == 0) return null;
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(stream, hash);
        token.ThrowIfCancellationRequested();
        hashCode = BitConverter.ToInt32(hash);
        if (hashCode == 0)
            hashCode = 1;

        if (ThumbnailCache.TryGetValue(hashCode, out var cachedImage))
            return cachedImage;

        try
        {
            stream.Position = 0;
            int naturalWidth = 0;
            try
            {
                var probe = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (probe.Frames.Count > 0)
                    naturalWidth = probe.Frames[0].PixelWidth;
            }
            catch
            {
                // Fall back to bounded decode width if header probing fails on an exotic container.
            }

            stream.Position = 0;
            BitmapImage image = new();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            // Only downscale oversized covers; never upscale genuinely low-resolution SMTC thumbnails
            // so OnlineArtworkService.NeedsResolutionUpgrade can detect and replace blurry covers.
            if (naturalWidth <= 0 || naturalWidth > maxThumbnailSize)
                image.DecodePixelWidth = maxThumbnailSize;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();

            if (token.IsCancellationRequested) return null;
            ThumbnailCache.Set(hashCode, image);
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
            using var response = await HttpClient.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return DecodeThumbnailBytes(bytes, ResolveDecodePixelWidth());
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

    internal static void SetCurrentHash(int hashCode)
    {
        Volatile.Write(ref _currentHashCode, hashCode);
        CurrentHashCodeContext.Value = hashCode;
    }
}
