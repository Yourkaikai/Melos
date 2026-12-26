using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services.Credits;

/// <summary>
/// 贡献者头像的加载与缓存：内存 LRU（最近用过的几十张）+ 磁盘缓存（<c>%LOCALAPPDATA%\AFMediaBar\cache\avatars</c>）。
/// Loading and caching of contributor avatars: an in-memory LRU for the last few dozen plus a disk cache under
/// <c>%LOCALAPPDATA%\AFMediaBar\cache\avatars</c>.
///
/// 为什么要有磁盘缓存：名单本身缓存 24 小时，头像若每次都联网，用户每进一次「关于」页就要下载几十张图；
/// 而头像是按 URL（其中含 GitHub 的用户 id）命名的，几乎不会变。磁盘缓存条目没有过期时间，也不做数量上限——
/// 每张只有几十 KB，而"头像突然全白"比多占几兆更让人困惑。
/// Why a disk cache: the lists are cached for 24 hours, and without one every visit to the about page would download dozens of images while avatars are
/// addressed by URL — which contains the GitHub user id — and therefore almost never change. Disk entries carry no expiry and no count limit: each is a few
/// tens of kilobytes, and "every avatar suddenly blank" is far more confusing than a few megabytes on disk.
///
/// 解码后的位图一律 <c>Freeze()</c>：冻结对象可以跨线程使用，因此后台线程解码、UI 线程直接绑定，不需要再拷贝一次。
/// Every decoded bitmap is <c>Freeze()</c>d: a frozen object may be used across threads, so a background thread decodes and the UI thread binds it directly
/// without another copy.
/// </summary>
public sealed class AvatarImageLoader : IDisposable, IMemoryPrunable, IPanelIdleMemoryPrunable
{
    /// <summary>内存里按需保留的头像张数上限（与关于页展示上限对齐）。/ Upper bound on in-memory cached avatars, aligned with the About page cap.</summary>
    private const int MemoryCacheCapacity = 40;

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "credits-avatars";

    /// <summary>并发下载数上限：几十张图同时打过去只会互相拖慢。/ Upper bound on concurrent downloads: dozens of requests at once only slow each other down.</summary>
    private const int MaximumConcurrentDownloads = 4;

    private readonly string _directoryPath;
    private const int MaxBytes = 2 * 1024 * 1024;
    private readonly HttpClient _httpClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxBytes };
    private readonly object _memoryGate = new();
    private LruCache<string, BitmapImage?>? _memory;
    private readonly SemaphoreSlim _concurrency = new(MaximumConcurrentDownloads, MaximumConcurrentDownloads);
    private volatile bool _disposed;

    internal int CachedAvatarCount
    {
        get
        {
            lock (_memoryGate)
            {
                return _memory?.Count ?? 0;
            }
        }
    }

    /// <summary>
    /// 创建头像加载器。
    /// Creates the avatar loader.
    /// </summary>
    /// <param name="directoryPath">磁盘缓存目录；省略时按 <see cref="SettingsPersistenceService.ResolveDefaultDataDirectory"/> 解析 <c>cache\avatars</c>。/ Disk cache directory, defaulting to <c>cache\avatars</c> under <see cref="SettingsPersistenceService.ResolveDefaultDataDirectory"/>.</param>
    public AvatarImageLoader(string? directoryPath = null)
    {
        _directoryPath = directoryPath ?? Path.Combine(
            SettingsPersistenceService.ResolveDefaultDataDirectory(),
            "cache",
            "avatars");
    }

    /// <summary>
    /// 取一张头像；失败一律返回 null，绝不抛出（头像只是装饰）。
    /// Gets one avatar, always returning null on failure and never throwing: an avatar is decoration only.
    /// </summary>
    /// <param name="avatarUrl">头像地址。/ The avatar address.</param>
    /// <param name="cancellationToken">取消标记。/ Cancellation token.</param>
    /// <returns>冻结的位图，或 null。/ A frozen bitmap, or null.</returns>
    public async Task<BitmapImage?> LoadAsync(string? avatarUrl, CancellationToken cancellationToken)
    {
        var requestUrl = CreditsPresentationPolicy.ResolveAvatarRequestUrl(avatarUrl);
        if (_disposed || !IsAvatarSource(requestUrl))
        {
            return null;
        }

        if (TryGetMemoryCached(requestUrl, out var cached))
        {
            return cached;
        }

        var cacheFile = Path.Combine(_directoryPath, CreditsPresentationPolicy.ResolveCacheFileName(requestUrl) + ".img");

        var fromDisk = await Task.Run(() => TryReadFromDisk(cacheFile), cancellationToken).ConfigureAwait(false);
        if (fromDisk is not null)
        {
            SetMemoryCached(requestUrl, fromDisk);
            return fromDisk;
        }

        var acquired = false;
        try
        {
            await _concurrency.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;
            if (_disposed)
            {
                return null;
            }

            var bytes = await DownloadAsync(requestUrl, cancellationToken).ConfigureAwait(false);
            if (bytes is null)
            {
                // 失败也记进内存缓存（值为 null）：同一次会话里不会为同一张图反复重试。
                // A failure is cached in memory as null as well, so the same image is not retried repeatedly within one session.
                SetMemoryCached(requestUrl, null);
                return null;
            }

            var image = Decode(bytes);
            SetMemoryCached(requestUrl, image);
            if (image is not null && !_disposed)
            {
                TryWriteToDisk(cacheFile, bytes);
            }

            return image;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
        finally
        {
            if (acquired)
            {
                try
                {
                    _concurrency.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    /// <summary>
    /// 空闲或息屏时释放内存中的头像位图缓存；磁盘缓存保持完整，再次打开关于页时可直接从磁盘恢复而无需重新联网。
    /// Releases in-memory decoded avatar bitmaps when idle or display-off while preserving the disk cache for instant reload.
    /// </summary>
    /// <param name="level">目标剪枝档位。/ Target memory-prune level.</param>
    public void Prune(MemoryPruneLevel level)
    {
        if (_disposed || level < MemoryPruneLevel.Idle)
        {
            return;
        }

        ClearMemoryCache();
    }

    /// <inheritdoc />
    void IPanelIdleMemoryPrunable.PruneAfterPanelIdle()
    {
        if (!_disposed)
        {
            ClearMemoryCache();
        }
    }

    internal void ClearMemoryCache()
    {
        lock (_memoryGate)
        {
            _memory?.Clear();
            _memory = null;
        }
    }

    private bool TryGetMemoryCached(string key, out BitmapImage? image)
    {
        lock (_memoryGate)
        {
            if (_memory is not null && _memory.TryGetValue(key, out image))
            {
                return true;
            }
        }

        image = null;
        return false;
    }

    private void SetMemoryCached(string key, BitmapImage? image)
    {
        if (_disposed)
        {
            return;
        }

        lock (_memoryGate)
        {
            (_memory ??= new LruCache<string, BitmapImage?>(MemoryCacheCapacity)).Set(key, image);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClearMemoryCache();
        _concurrency.Dispose();
        _httpClient.Dispose();
    }

    internal static bool IsAvatarSource(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.IdnHost.Equals("avatars.githubusercontent.com", StringComparison.OrdinalIgnoreCase);

    private static BitmapImage? TryReadFromDisk(string path)
    {
        try
        {
            return new FileInfo(path) is { Exists: true, Length: > 0 and <= MaxBytes } ? Decode(File.ReadAllBytes(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"[Credits] Avatar cache unreadable: {exception.Message}");
            return null;
        }
    }

    private static BitmapImage? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            // DecodePixelWidth 让解码时就缩到列表需要的大小：原图可能是 460×460，按原尺寸留着只是白占内存。
            // DecodePixelWidth scales during decoding to what the list needs: the source can be 460×460, and keeping it at that size only wastes memory.
            image.DecodePixelWidth = CreditsPresentationPolicy.AvatarPixelSize;
            using var decoder = new ArtworkLoader.ThumbnailDecodeStream(stream);
            image.StreamSource = decoder;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is NotSupportedException or IOException or ArgumentException)
        {
            // 内容不是图片（例如代理返回了一段 HTML）时只记一行，不让它变成异常冒到界面。
            // Content that is not an image, such as an HTML page from a proxy, only gets a debug line instead of an exception reaching the interface.
            Debug.WriteLine($"[Credits] Avatar decode failed: {exception.Message}");
            return null;
        }
    }

    private async Task<byte[]?> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("AFMediaBar-Credits");
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            Debug.WriteLine($"[Credits] Avatar download failed ({url}): {exception.Message}");
            return null;
        }
    }

    private void TryWriteToDisk(string path, byte[] bytes)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(_directoryPath);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
            foreach (var old in new DirectoryInfo(_directoryPath).EnumerateFiles("*.img")
                .Where(f => f.Name.Length == Path.GetFileName(path).Length &&
                    Path.GetFileNameWithoutExtension(f.Name).All(Uri.IsHexDigit))
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(128))
                old.Delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 写不进磁盘只是下次还要再下一次，不影响本次显示。
            // A failed disk write only means the next run downloads again; this display is unaffected.
            Debug.WriteLine($"[Credits] Avatar cache write failed: {exception.Message}");
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"[Credits] Could not delete temporary avatar file: {cleanup.Message}");
            }
        }
    }
}
