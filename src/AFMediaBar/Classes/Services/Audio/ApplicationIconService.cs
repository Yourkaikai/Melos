using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Utils;
using DrawingIcon = System.Drawing.Icon;

namespace AFMediaBar.Classes.Services.Audio;

/// <summary>
/// 从音频会话或进程可执行文件读取应用图标，并按来源路径有界缓存原始图像字节。
/// Reads application icons from audio sessions or process executables and caches raw image bytes in a bounded LRU cache.
/// </summary>
public sealed class ApplicationIconService : IMemoryPrunable, IPanelIdleMemoryPrunable
{
    private const int MaximumCachedIcons = 12;
    private const int MaxRawBitmapFileBytes = 16 * 1024;
    private const int NormalizedIconPixelSize = 32;
    private readonly object _cacheGate = new();
    private LruCache<string, byte[]>? _cache;
    private readonly AudioProcessInfoService _processInfo;

    /// <summary>当前缓存的图标条目数（仅供诊断与测试校验）。/ Number of cached icon entries (for diagnostics and tests).</summary>
    internal int CachedIconCount
    {
        get
        {
            lock (_cacheGate)
            {
                return _cache?.Count ?? 0;
            }
        }
    }

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "audio-app-icons";

    /// <summary>
    /// 创建应用图标加载器，并复用进程信息服务解析可执行文件路径。
    /// Creates the application-icon loader and reuses process information to resolve executable paths.
    /// </summary>
    public ApplicationIconService(AudioProcessInfoService processInfo)
    {
        _processInfo = processInfo;
    }

    /// <inheritdoc />
    public void Prune(MemoryPruneLevel level)
    {
        if (level >= MemoryPruneLevel.Idle)
        {
            ClearCache();
        }
    }

    /// <inheritdoc />
    void IPanelIdleMemoryPrunable.PruneAfterPanelIdle() => ClearCache();

    internal void ClearCache()
    {
        lock (_cacheGate)
        {
            _cache?.Clear();
            _cache = null;
        }
    }

    /// <summary>按会话图标路径和进程路径依次读取图标。 / Reads an icon from the session path and then the process path.</summary>
    public byte[]? GetIconData(uint processId, string? sessionIconPath)
    {
        var candidates = (processId == 0
                ? new[]
                {
                    Path.Combine(Environment.SystemDirectory, "SndVol.exe"),
                    NormalizeIconPath(sessionIconPath)
                }
                : new[]
                {
                    NormalizeIconPath(sessionIconPath),
                    _processInfo.GetExecutablePath(processId)
                })
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            if (TryGetCachedIcon(candidate!, out var cached) && cached is not null)
            {
                return cached;
            }

            var icon = ReadIcon(candidate!);
            if (icon is null)
            {
                continue;
            }

            SetCachedIcon(candidate!, icon);
            return icon;
        }

        return null;
    }

    private bool TryGetCachedIcon(string path, out byte[]? data)
    {
        lock (_cacheGate)
        {
            if (_cache is not null && _cache.TryGetValue(path, out data))
            {
                return true;
            }
        }

        data = null;
        return false;
    }

    private void SetCachedIcon(string path, byte[] data)
    {
        lock (_cacheGate)
        {
            (_cache ??= new LruCache<string, byte[]>(MaximumCachedIcons)).Set(path, data);
        }
    }

    private static byte[]? ReadIcon(string path)
    {
        try
        {
            if (NormalizeIconPath(path) is null || new DriveInfo(path[..3]).DriveType == DriveType.Network)
            {
                return null;
            }
            path = Path.GetFullPath(path);
            for (string? part = path; part != null; part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) return null;
            if (!File.Exists(path))
            {
                return null;
            }

            var extension = Path.GetExtension(path);
            // 小体积位图文件直接原样交给 WPF 按 32px 解码；超大应用 Logo PNG/JPG 先缩放到 32×32 PNG，避免把几百 KB 原始字节常驻在缓存里。
            // Small bitmap files pass straight to WPF; oversized UWP/Electron logo assets are downscaled to 32×32 PNG so large raw byte arrays are never cached.
            if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
            {
                using var input = File.OpenRead(path);
                if (input.Length > 4 * 1024 * 1024) return null;
                var frame = System.Windows.Media.Imaging.BitmapFrame.Create(input,
                    System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                    System.Windows.Media.Imaging.BitmapCacheOption.None);
                if (frame.PixelWidth is < 1 or > 2048 || frame.PixelHeight is < 1 or > 2048) return null;
                input.Position = 0;
                var info = new FileInfo(path);
                if (info.Length <= MaxRawBitmapFileBytes)
                {
                    return File.ReadAllBytes(path);
                }

                using var sourceBitmap = new Bitmap(input);
                if (sourceBitmap.Width <= NormalizedIconPixelSize && sourceBitmap.Height <= NormalizedIconPixelSize)
                {
                    return File.ReadAllBytes(path);
                }

                using var scaled = new Bitmap(NormalizedIconPixelSize, NormalizedIconPixelSize, PixelFormat.Format32bppArgb);
                using (var graphics = Graphics.FromImage(scaled))
                {
                    graphics.Clear(Color.Transparent);
                    graphics.DrawImage(sourceBitmap, new Rectangle(0, 0, NormalizedIconPixelSize, NormalizedIconPixelSize));
                }

                using var stream = new MemoryStream();
                scaled.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }

            // .ico 与 .exe/.dll 都走图标路径：`Icon.Save` 写出的是带 AND 掩码的 DIB，WPF 读它时颜色与透明度都不可靠
            // （图标发灰、带色偏），因此先按掩码合成到 32bpp ARGB，再编码成 PNG。
            // Both .ico and .exe/.dll go through the icon path: `Icon.Save` writes a DIB with an AND mask whose colours and transparency WPF
            // does not decode reliably (icons come out grey and colour-cast), so the icon is composited onto 32bpp ARGB and encoded as PNG.
            if (extension.Equals(".ico", StringComparison.OrdinalIgnoreCase) && new FileInfo(path).Length > 1024 * 1024) return null;
            using var icon = extension.Equals(".ico", StringComparison.OrdinalIgnoreCase)
                ? new DrawingIcon(path, new System.Drawing.Size(32, 32))
                : DrawingIcon.ExtractAssociatedIcon(path);
            return icon is null ? null : EncodeIcon(icon);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 按图标自带的透明掩码合成到 32bpp ARGB 位图上并编码为 PNG：这是唯一能让 WPF 拿到正确颜色与透明度的路径。
    /// Composites an icon onto a 32bpp ARGB bitmap using its own transparency mask and encodes it as PNG: this is the only path that gives
    /// WPF the correct colours and transparency.
    /// </summary>
    /// <param name="icon">已解码的图标。/ The decoded icon.</param>
    private static byte[] EncodeIcon(DrawingIcon icon)
    {
        var width = icon.Width > 0 ? icon.Width : 32;
        var height = icon.Height > 0 ? icon.Height : 32;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);
            graphics.DrawIcon(icon, new Rectangle(0, 0, width, height));
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    internal static string? NormalizeIconPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var path = Environment.ExpandEnvironmentVariables(value.Trim().TrimStart('@').Trim('"'));
        var resourceSeparator = path.LastIndexOf(',');
        if (resourceSeparator > 0 && int.TryParse(path[(resourceSeparator + 1)..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            path = path[..resourceSeparator].Trim('"');
            if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return null;
        }

        path = path.Trim('"');
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/') || path.AsSpan(3).Contains(':')) return null;
        return Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".ico" or ".png" or ".jpg" or ".jpeg" ? path : null;
    }
}
