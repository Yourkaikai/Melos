// Copyright (c) 2024-2026 The FluentFlyout Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows.Media;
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
    private const int DefaultMaxThumbnailSize = 256;
    private const int MaxExplicitDecodePixelWidth = 512;
    private const int CacheEntryLimit = 4;
    private const int MaxThumbnailBytes = 16 * 1024 * 1024;
    // Keep compressed bytes only. Focus decodes on its worker without changing the capsule's bitmap or palette.
    private static readonly LruCache<BitmapSource, (byte[] Data, int Edge)> SleeveSources = new(3, data => data.Data.LongLength, 4 * 1024 * 1024);

    private static readonly object CacheGate = new();
    private static LruCache<int, CachedThumbnail>? _thumbnailCache;
    private static readonly ConditionalWeakTable<BitmapSource, BoxedHash> ImageHashes = new();
    private static readonly HttpClient HttpClient = new(new SocketsHttpHandler
    {
        UseCookies = false, AllowAutoRedirect = false, UseProxy = false,
        ConnectCallback = ConnectArtworkAsync, PooledConnectionLifetime = TimeSpan.FromMinutes(3),
        MaxConnectionsPerServer = 4
    })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = 16 * 1024 * 1024
    };
    private static int _currentHashCode;

    private readonly record struct CachedThumbnail(BitmapImage? Image, int DecodeCap);
    private sealed record BoxedHash(int HashCode);

    /// <summary>
    /// <see cref="BitmapImage"/> 即使在 <see cref="BitmapCacheOption.OnLoad"/> 后仍会保留 <see cref="BitmapImage.StreamSource"/> 引用，
    /// 而 <see cref="MemoryStream.Dispose"/> 不会清空底层字节数组。此借用包装仅在 <c>EndInit</c> 期间将可寻址流借给 WIC，
    /// 解码完成后立即置空底层引用，避免 LRU 缓存长期锚定数兆原始封面字节且不改变任何解码像素（来自 Draft PR #12）。
    /// BitmapImage keeps its StreamSource reference even after OnLoad, and MemoryStream.Dispose does not clear its backing array.
    /// Borrowing the seekable stream only during EndInit and detaching on Dispose lets original multi-MB buffers be GC'd without changing pixels (from Draft PR #12).
    /// </summary>
    internal sealed class ThumbnailDecodeStream(Stream source) : Stream
    {
        private Stream? _source = source;
        private Stream Source => _source ?? throw new ObjectDisposedException(nameof(ThumbnailDecodeStream));

        // WIC's stream bridge inspects CanSeek and CanWrite to choose its buffering path.
        public override bool CanRead => _source?.CanRead == true;
        public override bool CanSeek => _source?.CanSeek == true;
        public override bool CanWrite => _source?.CanWrite == true;
        public override long Length => Source.Length;
        public override long Position { get => Source.Position; set => Source.Position = value; }
        public override long Seek(long offset, SeekOrigin origin) => Source.Seek(offset, origin);
        public override int Read(byte[] buffer, int offset, int count) => Source.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => Source.Read(buffer);
        public override int ReadByte() => Source.ReadByte();
        public override void Flush() => Source.Flush();
        public override void SetLength(long value) => Source.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => Source.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => Source.Write(buffer);
        public override void WriteByte(byte value) => Source.WriteByte(value);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _source = null;
            base.Dispose(disposing);
        }
    }

    /// <summary>当前内存中缓存的缩略图条目数（仅供诊断与测试校验）。/ Number of currently cached thumbnail entries (for diagnostics and tests).</summary>
    internal static int CachedThumbnailCount
    {
        get
        {
            lock (CacheGate)
            {
                return _thumbnailCache?.Count ?? 0;
            }
        }
    }

    /// <summary>
    /// 获取当前异步上下文最近加载的缩略图哈希；上下文没有值时使用进程内最近值。
    /// Gets the most recently loaded thumbnail hash for the current async context, falling back to the process-wide latest value.
    /// </summary>
    internal static int CurrentThumbnailHash =>
        Volatile.Read(ref _currentHashCode);

    /// <summary>按当前硬件性能档位解析封面解码目标像素宽度。/ Resolves the target decode pixel width for the active performance tier.</summary>
    internal static int ResolveDecodePixelWidth() =>
        Math.Clamp(HardwarePerformanceTierPolicy.CurrentBudget.ArtworkDecodePixelWidth, 64, DefaultMaxThumbnailSize);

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
            var size = winrtStream.Size;
            if (size > MaxThumbnailBytes) return default;
            using var sourceStream = winrtStream.AsStreamForRead();
            // 跨进程 WinRT SMTC 流在多次同步回绕（SHA256 + WIC 探测 + BitmapImage 解码）下易抛 IOException，先一次性异步缓冲到内存流。
            // Cross-process WinRT SMTC streams intermittently fault on multi-pass synchronous rewinds; buffer once asynchronously into a MemoryStream first.
            using var bufferedStream = new MemoryStream((int)size);
            var chunk = new byte[32 * 1024];
            int read;
            while ((read = await sourceStream.ReadAsync(chunk, token).ConfigureAwait(false)) != 0)
            {
                if (bufferedStream.Length + read > MaxThumbnailBytes) return default;
                bufferedStream.Write(chunk, 0, read);
            }
            token.ThrowIfCancellationRequested();
            bufferedStream.Position = 0;
            var image = DecodeThumbnail(bufferedStream, ResolveDecodePixelWidth(), out var hash, token);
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
    internal static BitmapImage? DecodeThumbnailBytes(byte[] bytes, int maxThumbnailSize = 0) =>
        DecodeThumbnailBytes(bytes, maxThumbnailSize, updateCurrentHash: true, CancellationToken.None).Image;

    internal static (BitmapImage? Image, int Hash) DecodeThumbnailBytes(
        byte[] bytes,
        int maxThumbnailSize,
        bool updateCurrentHash,
        CancellationToken cancellationToken)
    {
        if (bytes is null || bytes.Length == 0 || cancellationToken.IsCancellationRequested)
            return default;

        int targetWidth = maxThumbnailSize > 0
            ? Math.Clamp(maxThumbnailSize, 32, MaxExplicitDecodePixelWidth)
            : ResolveDecodePixelWidth();
        using var stream = new MemoryStream(bytes, writable: false);
        var image = DecodeThumbnail(stream, targetWidth, out var hash, cancellationToken);
        if (image is null || cancellationToken.IsCancellationRequested)
            return default;

        if (updateCurrentHash)
            SetCurrentHash(hash);

        return (image, hash);
    }

    private static BitmapImage? DecodeThumbnail(Stream stream, int maxThumbnailSize, out int hashCode,
        CancellationToken token = default)
    {
        hashCode = 0;
        if (stream.Length == 0) return null;
        int effectiveCap = maxThumbnailSize > 0
            ? Math.Clamp(maxThumbnailSize, 32, MaxExplicitDecodePixelWidth)
            : ResolveDecodePixelWidth();

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(stream, hash);
        token.ThrowIfCancellationRequested();
        hashCode = BitConverter.ToInt32(hash);
        if (hashCode == 0)
            hashCode = 1;

        if (TryGetCachedEntry(hashCode, out var cachedEntry) && cachedEntry.DecodeCap == effectiveCap)
        {
            if (cachedEntry.Image is not null)
            {
                RememberImageHash(cachedEntry.Image, hashCode);
                SleeveSources.TryGetValue(cachedEntry.Image, out _);
            }
            return cachedEntry.Image;
        }

        try
        {
            stream.Position = 0;
            int naturalWidth = 0;
            int naturalHeight = 0;
            try
            {
                using var probeSource = new ThumbnailDecodeStream(stream);
                var probe = BitmapDecoder.Create(probeSource, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                if (probe.Frames.Count > 0)
                {
                    naturalWidth = probe.Frames[0].PixelWidth;
                    naturalHeight = probe.Frames[0].PixelHeight;
                }
            }
            catch
            {
                // Fall back to bounded decode width if header probing fails on an exotic container.
            }

            static BitmapImage DecodeBitmap(Stream source, int width, int height, int cap, bool ignoreColorProfile)
            {
                source.Position = 0;
                BitmapImage img = new();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                if (ignoreColorProfile)
                    img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                // 仅对超出像素上限的大封面在 WIC 解码期直接下采样（同时约束长宽两边，保持原始宽高比），
                // 绝不放大原本低分辨率的小缩略图，使 OnlineArtworkService.NeedsResolutionUpgrade 仍能准确识别低清封面。
                // Downscale oversized covers during WIC decode (bounding both axes while preserving aspect ratio)
                // without ever upscaling genuinely small thumbnails.
                if (width <= 0 || height <= 0)
                {
                    img.DecodePixelWidth = cap;
                }
                else if (Math.Max(width, height) > cap)
                {
                    if (width >= height)
                        img.DecodePixelWidth = cap;
                    else
                        img.DecodePixelHeight = cap;
                }

                using (var decodeSource = new ThumbnailDecodeStream(source))
                {
                    img.StreamSource = decodeSource;
                    img.EndInit();
                    img.Freeze();
                }

                return img;
            }

            BitmapImage image;
            try
            {
                image = DecodeBitmap(stream, naturalWidth, naturalHeight, effectiveCap, ignoreColorProfile: false);
            }
            catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException or NotSupportedException or FormatException)
            {
                // BUG-102: Grayscale (Gray8) JPEGs carrying an Apple RGB/P3 ICC profile (e.g. Taylor Swift "folklore")
                // fault inside WPF BitmapFrameDecode.get_ColorContexts() with WINCODEC_ERR_STREAMREAD (0x88982F72).
                // Retrying once with IgnoreColorProfile decodes the exact pixels locally in ~1 ms.
                image = DecodeBitmap(stream, naturalWidth, naturalHeight, effectiveCap, ignoreColorProfile: true);
            }

            if (token.IsCancellationRequested) return null;
            RememberImageHash(image, hashCode);
            if (Math.Max(naturalWidth, naturalHeight) > effectiveCap && stream.Length <= 2 * 1024 * 1024)
            {
                stream.Position = 0;
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                SleeveSources.Set(image, (bytes, Math.Max(naturalWidth, naturalHeight)));
            }
            SetCachedEntry(hashCode, new CachedThumbnail(image, effectiveCap));
            return image;
        }
        catch (Exception ex)
        {
            // A new payload has its own cache key. Repeated timeline events can reuse this failure.
            if (ex is IOException or NotSupportedException or FormatException)
                SetCachedEntry(hashCode, new CachedThumbnail(null, effectiveCap));
            Debug.WriteLine($"[ArtworkLoader] Failed to decode SMTC thumbnail: {ex}");
            AppLogService.Current?.Warn("Artwork", $"SMTC 封面解码失败，已回退无图 / SMTC thumbnail decode failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 对支持边缘缩图的已知音乐源封面 URL（如网易云 <c>*.music.126.net</c> 原始未裁切原图）附加有界尺寸参数，
    /// 避免每次切歌将 3000×3000 数兆原图读入托管大对象堆（LOH）。
    /// Appends bounded CDN resize parameters to known raw studio-cover URLs (such as NetEase <c>*.music.126.net</c>)
    /// so multi-megabyte 3000×3000 originals are resized at the CDN edge instead of landing on the LOH.
    /// </summary>
    internal static Uri NormalizeArtworkUri(Uri uri, int edge = 300)
    {
        if ((uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
            string.IsNullOrEmpty(uri.Query) &&
            uri.Host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase))
        {
            var builder = new UriBuilder(uri) { Query = $"param={edge}y{edge}" };
            return builder.Uri;
        }

        return uri;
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
        CancellationToken cancellationToken,
        HttpClient? client = null)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;

        try
        {
            var primaryUri = NormalizeArtworkUri(uri, 800);
            // The resize endpoint may itself redirect to the original. Never fetch a URL twice.
            HashSet<Uri> visited = [];
            using (var response = await GetPublicResponseAsync(client ?? HttpClient, primaryUri, visited, cancellationToken).ConfigureAwait(false))
            {
                if (response.IsSuccessStatusCode)
                {
                    var image = await DecodeResponseAsync(response.Content, cancellationToken).ConfigureAwait(false);
                    if (image is not null) return image;
                }
            }

            if (visited.Contains(uri)) return null;
            using var fallback = await GetPublicResponseAsync(client ?? HttpClient, uri, visited, cancellationToken).ConfigureAwait(false);
            return fallback.IsSuccessStatusCode
                ? await DecodeResponseAsync(fallback.Content, cancellationToken).ConfigureAwait(false)
                : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    internal static bool IsPublicArtworkAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();
        if (b.Length == 4)
            return b[0] is not (0 or 10 or 127) && b[0] < 224 &&
                !(b[0] == 100 && b[1] is >= 64 and <= 127) &&
                !(b[0] == 169 && b[1] == 254) &&
                !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
                !(b[0] == 192 && b[1] is 0 or 168) &&
                !(b[0] == 198 && b[1] is 18 or 19);
        return (b[0] & 0xe0) == 0x20 && !(b[0] == 0x20 && b[1] == 0x02) &&
            !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0 && b[3] == 0);
    }

    internal static bool AllowsArtworkUrl(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 &&
        !uri.IsLoopback && !uri.IsUnc && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6 &&
        (!IPAddress.TryParse(uri.IdnHost, out var address) || IsPublicArtworkAddress(address));

    // Validate the actual connected address. A second DNS resolution could return a local address.
    private static async ValueTask<Stream> ConnectArtworkAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var target = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(target.Host, token).ConfigureAwait(false);
        var allowed = addresses.Where(IsPublicArtworkAddress).ToArray();
        if (allowed.Length == 0) throw new HttpRequestException("Artwork address rejected");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, target.Port, token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    private static async Task<HttpResponseMessage> GetPublicResponseAsync(
        HttpClient client, Uri uri, HashSet<Uri> visited, CancellationToken token)
    {
        for (int redirects = 0; redirects <= 3 && AllowsArtworkUrl(uri) && visited.Add(uri); redirects++)
        {
            token.ThrowIfCancellationRequested();
            var response = await client.GetAsync(uri, token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                if (response.Headers.Location is not { } next || !Uri.TryCreate(uri, next, out var resolved) ||
                    uri.Scheme == Uri.UriSchemeHttps && resolved.Scheme != Uri.UriSchemeHttps) break;
                uri = resolved;
            }
        }
        throw new HttpRequestException("Invalid artwork location");
    }

    internal static async Task<BitmapImage?> DecodeResponseAsync(HttpContent content, CancellationToken token)
    {
        // GetAsync already buffered a bounded response. Borrow its seekable stream during
        // decode instead of copying the whole file. Only the current track may activate the hash.
        using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var image = DecodeThumbnail(stream, ResolveDecodePixelWidth(), out _, token);
        token.ThrowIfCancellationRequested();
        return image;
    }

    /// <summary>
    /// 丢弃缩略图缓存；已经交给界面的位图不受影响（界面自己持有引用），丢掉的只是"下次不用重新解码"的那一份。
    /// Drops the thumbnail cache. Bitmaps already handed to the interface stay alive because it holds its own references; what is dropped is only the
    /// copy that saved a re-decode.
    /// </summary>
    internal static BitmapSource ForFocus(BitmapSource preview)
    {
        if (!SleeveSources.TryGetValue(preview, out var data)) return preview;
        for (int attempt = 0; attempt < 2; attempt++)
        try
        {
            using var stream = new MemoryStream(data.Data, writable: false);
            using var decoder = new ThumbnailDecodeStream(stream);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (attempt != 0) image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            var longEdge = Math.Min(1024, data.Edge);
            if (preview.PixelWidth >= preview.PixelHeight) image.DecodePixelWidth = longEdge;
            else image.DecodePixelHeight = longEdge;
            image.StreamSource = decoder;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or System.Runtime.InteropServices.COMException)
        {
            if (attempt != 0) return preview;
        }
        return preview;
    }

    internal static void ClearCache()
    {
        SleeveSources.Clear();
        lock (CacheGate)
        {
            _thumbnailCache?.Clear();
            _thumbnailCache = null;
        }
    }

    /// <summary>
    /// 在浮层空闲到期后裁剪缩略图缓存，仅保留当前在播曲目的单张缩略图并淘汰所有历史曲目位图。
    /// Trims the thumbnail cache after panel idle expiry so at most the single currently active track's thumbnail remains.
    /// </summary>
    internal static void TrimCacheToActive()
    {
        int activeHash = CurrentThumbnailHash;
        if (activeHash == 0) SleeveSources.Clear();
        lock (CacheGate)
        {
            if (_thumbnailCache is null)
            {
                return;
            }

            if (activeHash != 0 && _thumbnailCache.TryGetValue(activeHash, out var active))
            {
                if (active.Image is not null) SleeveSources.TryGetValue(active.Image, out _);
                SleeveSources.TrimToCount(1);
                _thumbnailCache.TrimToCount(1);
                return;
            }

            _thumbnailCache.Clear();
            _thumbnailCache = null;
        }
    }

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
    internal static bool TryGetCachedThumbnail(int hashCode, out BitmapImage? image)
    {
        if (TryGetCachedEntry(hashCode, out var entry))
        {
            image = entry.Image;
            return true;
        }

        image = null;
        return false;
    }

    private static bool TryGetCachedEntry(int hashCode, out CachedThumbnail entry)
    {
        lock (CacheGate)
        {
            if (_thumbnailCache is not null && _thumbnailCache.TryGetValue(hashCode, out entry))
            {
                return true;
            }
        }

        entry = default;
        return false;
    }

    private static void SetCachedEntry(int hashCode, CachedThumbnail entry)
    {
        lock (CacheGate)
        {
            (_thumbnailCache ??= new LruCache<int, CachedThumbnail>(CacheEntryLimit)).Set(hashCode, entry);
        }
    }

    internal static bool TryGetThumbnailHash(ImageSource? image, out int hashCode)
    {
        if (image is BitmapSource bitmap && ImageHashes.TryGetValue(bitmap, out var boxed) && boxed.HashCode != 0)
        {
            hashCode = boxed.HashCode;
            return true;
        }

        hashCode = 0;
        return false;
    }

    private static void RememberImageHash(BitmapSource image, int hashCode)
    {
        if (hashCode != 0)
        {
            ImageHashes.AddOrUpdate(image, new BoxedHash(hashCode));
        }
    }

    internal static void SetCurrentHash(int hashCode)
    {
        Volatile.Write(ref _currentHashCode, hashCode);
    }
}
