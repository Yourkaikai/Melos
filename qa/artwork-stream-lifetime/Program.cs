using System.Diagnostics;
using System.IO;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Utils;
using Windows.Storage;
using Windows.Storage.Streams;

internal static class Program
{
    private sealed record Fixture(string Name, int Width, int Height, int Dpi, uint Seed, bool Alpha)
    {
        internal bool Jpeg => Name.EndsWith(".jpg", StringComparison.Ordinal);
        internal string At(string directory) => Path.Combine(directory, Name);
    }

    private sealed record Tracked(int Hash, long Size, WeakReference<byte[]> Original, WeakReference<BitmapImage> Image);
    private sealed record Pix(int Width, int Height, double DpiX, double DpiY, string Format, string NativeSha, string BgraSha, string CropBgraSha);
    private static readonly Fixture[] Fixtures =
    [
        new("square-texture.png", 2048, 2048, 96, 7331u, false),
        new("wide-photo.jpg", 4096, 2304, 120, 5221u, false),
        new("portrait-alpha.png", 2304, 4000, 144, 1087u, true),
        new("square-photo.jpg", 3072, 3072, 96, 9931u, false)
    ];
    private static readonly Fixture Tiny = new("tiny.png", 31, 19, 96, 3011u, true);

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Check(OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64,
                "This probe needs native Windows x64 WPF");
            if (args.Length < 2) throw new ArgumentException("make|reach|perf <fixtures> [variant] [quiet|rotate]");
            string dir = Path.GetFullPath(args[1]);
            if (args is ["make", _])
            {
                Directory.CreateDirectory(dir);
                foreach (var fixture in Fixtures.Append(Tiny)) Encode(fixture, dir);
                Check(Fixtures.Sum(x => new FileInfo(x.At(dir)).Length) >= 9L * 1024 * 1024,
                    "The four unpadded inputs together must be large enough for a measurable retention test");
                return 0;
            }

            Write("ART_ENV", new
            {
                Variant = args[2], OS = RuntimeInformation.OSDescription, Runtime = RuntimeInformation.FrameworkDescription,
                Arch = RuntimeInformation.ProcessArchitecture.ToString(), ServerGC = GCSettings.IsServerGC,
                WpfFileVersion = FileVersionInfo.GetVersionInfo(typeof(BitmapImage).Assembly.Location).FileVersion,
                ProductAssemblySha256 = ShaFile(typeof(ArtworkLoader).Assembly.Location),
            });
            Warm(dir);
            if (args is ["reach", _, "baseline" or "candidate"])
                Reachability(dir, args[2]);
            else if (args is ["perf", _, "baseline" or "candidate", "quiet" or "rotate"])
                Performance(dir, args[2], args[3]);
            else throw new ArgumentException("make|reach|perf <fixtures> [baseline|candidate] [quiet|rotate]");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string ShaFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void Write<T>(string label, T value) =>
        Console.WriteLine(label + " " + JsonSerializer.Serialize(value));

    private static void Encode(Fixture fixture, string dir)
    {
        int stride = fixture.Width * 4;
        byte[] pixels = new byte[checked(stride * fixture.Height)];
        uint state = fixture.Seed;
        for (int y = 0; y < fixture.Height; y++)
        for (int x = 0; x < fixture.Width; x++)
        {
            int i = y * stride + x * 4;
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            bool grain = (((x >> 6) + 3 * (y >> 6)) & 3) == 0;
            pixels[i] = grain ? unchecked((byte)state) : unchecked((byte)(21 + x / 11 + (y >> 7)));
            pixels[i + 1] = grain ? unchecked((byte)(state >> 8)) : unchecked((byte)(40 + y / 13 + (x >> 7)));
            pixels[i + 2] = grain ? unchecked((byte)(state >> 16)) : unchecked((byte)(60 + (x + y) / 19));
            pixels[i + 3] = fixture.Alpha ? (byte)(24 + ((x + 3 * y) % 232)) : byte.MaxValue;
        }
        var bitmap = BitmapSource.Create(fixture.Width, fixture.Height, fixture.Dpi, fixture.Dpi,
            PixelFormats.Bgra32, null, pixels, stride);
        BitmapEncoder encoder = fixture.Jpeg ? new JpegBitmapEncoder { QualityLevel = 94 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (FileStream file = File.Create(fixture.At(dir))) encoder.Save(file);
        // The file is read by both variants unchanged. Independently verify the actual
        // encoded dimensions rather than relying on the generator's input size.
        using (FileStream file = File.OpenRead(fixture.At(dir)))
        {
            var header = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            Check(header.PixelWidth == fixture.Width && header.PixelHeight == fixture.Height,
                "Fixture encoder produced the wrong dimensions: " + fixture.Name);
        }
        Write("ART_FIXTURE", new { fixture.Name, fixture.Width, fixture.Height, fixture.Alpha,
            Bytes = new FileInfo(fixture.At(dir)).Length, SourceSha256 = ShaFile(fixture.At(dir)) });
    }

    private static void Warm(string dir)
    {
        var image = ArtworkLoader.DecodeThumbnailBytes(File.ReadAllBytes(Tiny.At(dir)), 256)
            ?? throw new InvalidOperationException("Cannot warm WIC with a tiny synthetic fixture");
        Check(image.IsFrozen && image.PixelWidth == Tiny.Width && image.PixelHeight == Tiny.Height,
            "Tiny image must not be upscaled");
        ArtworkLoader.ClearCache();
        ArtworkLoader.SetCurrentHash(0);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Tracked LoadFresh(Fixture fixture, string dir, int cap)
    {
        byte[] bytes = File.ReadAllBytes(fixture.At(dir));
        var (image, hash) = ArtworkLoader.DecodeThumbnailBytes(bytes, cap, updateCurrentHash: true, CancellationToken.None);
        if (image is null) throw new InvalidOperationException("Decode failed: " + fixture.Name);
        Check(image.IsFrozen && image.StreamSource is { CanRead: false }, "Result must remain a frozen OnLoad bitmap with a closed input");
        Check(ArtworkLoader.TryGetThumbnailHash(image, out int remembered) && remembered == hash && hash != 0,
            "Artwork identity not available on the original bitmap");
        CheckGeometry(image, fixture, cap);
        return new(hash, bytes.LongLength, new(bytes), new(image));
    }

    private static Tracked[] LoadFour(string dir, int cap, int expectedDistinctCacheEntries = 4)
    {
        var tracked = new Tracked[Fixtures.Length];
        for (int i = 0; i < tracked.Length; i++) tracked[i] = LoadFresh(Fixtures[i], dir, cap);
        Check(tracked.Select(x => x.Hash).Distinct().Count() == Fixtures.Length
            && ArtworkLoader.CachedThumbnailCount == expectedDistinctCacheEntries,
            "Not four different artwork keys in the real LRU");
        return tracked;
    }

    private static BitmapImage Get(int hash) => ArtworkLoader.TryGetCachedThumbnail(hash, out var bitmap) && bitmap is not null
        ? bitmap : throw new InvalidOperationException("Expected thumbnail is no longer in cache");

    private static void CheckGeometry(BitmapSource bitmap, Fixture source, int cap)
    {
        int natural = Math.Max(source.Width, source.Height);
        int max = Math.Min(natural, cap);
        Check(Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) == max &&
            Math.Abs(bitmap.PixelWidth - source.Width * (double)max / natural) <= 1 &&
            Math.Abs(bitmap.PixelHeight - source.Height * (double)max / natural) <= 1,
            "Unexpected crop, upscale, quality cap or source aspect: " + source.Name);
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        int stride = checked((bitmap.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8);
        var bytes = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(bytes, stride, 0);
        return bytes;
    }

    private static byte[] Bgra(BitmapSource bitmap) => Pixels(bitmap.Format == PixelFormats.Bgra32
        ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0));

    private static Pix Witness(BitmapImage bitmap, bool hasAlpha)
    {
        var crop = ArtworkLoader.CropToSquare(bitmap)
            ?? throw new InvalidOperationException("Actual production square crop failed");
        Check(crop.IsFrozen && crop.PixelWidth == Math.Min(bitmap.PixelWidth, bitmap.PixelHeight) &&
            crop.PixelHeight == crop.PixelWidth, "Square crop is not preserving the configured image");
        byte[] bgra = Bgra(bitmap);
        int alphaMin = 255, alphaMax = 0;
        for (int i = 3; i < bgra.Length; i += 4)
        {
            alphaMin = Math.Min(alphaMin, bgra[i]);
            alphaMax = Math.Max(alphaMax, bgra[i]);
        }
        Check(hasAlpha ? alphaMax > alphaMin && alphaMax > 0 && alphaMin < 255 : alphaMin == 255 && alphaMax == 255,
            "Renderer did not retain fixture alpha characteristics");
        Check(bgra.Where((_, i) => (i & 3) != 3).Distinct().Skip(5).Any(), "Decoded pixels lack the fixture's visual detail");
        // Cloning a frozen cached bitmap must remain safe after closing the input.
        Check(bgra.AsSpan().SequenceEqual(Bgra(bitmap.CloneCurrentValue())), "WPF clone changed pixels after source close");
        return new(bitmap.PixelWidth, bitmap.PixelHeight, bitmap.DpiX, bitmap.DpiY, bitmap.Format.ToString(),
            Sha(Pixels(bitmap)), Sha(bgra), Sha(Bgra(crop)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CollectOnlyForReachability()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Originals, long OriginalBytes, int Images) Alive(Tracked[] entries)
    {
        int originals = 0, images = 0;
        long bytes = 0;
        foreach (var e in entries)
        {
            if (e.Original.TryGetTarget(out _)) { originals++; bytes += e.Size; }
            if (e.Image.TryGetTarget(out _)) images++;
        }
        return (originals, bytes, images);
    }

    private static void CheckAlive(string phase, Tracked[] entries, int wantImages, int wantOriginals)
    {
        var alive = Alive(entries);
        Write("ART_REACH", new { Phase = phase, CacheCount = ArtworkLoader.CachedThumbnailCount,
            alive.Images, alive.Originals, alive.OriginalBytes });
        Check(alive.Images == wantImages && alive.Originals == wantOriginals,
            "Reachability control did not classify the original buffers as expected at " + phase);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckActiveThroughTrim(Tracked[] entries)
    {
        var active = Get(entries[^1].Hash);
        var expected = Witness(active, Fixtures[^1].Alpha);
        ArtworkLoader.SetCurrentHash(entries[^1].Hash);
        ArtworkLoader.TrimCacheToActive();
        Check(ArtworkLoader.CachedThumbnailCount == 1 && ReferenceEquals(active, Get(entries[^1].Hash)),
            "Idle trim failed to keep the correct active artwork identity");
        Check(expected == Witness(active, Fixtures[^1].Alpha), "Idle trim changed visible pixels");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void EmitPixels(Tracked[] entries, string variantName, int cap)
    {
        for (int i = 0; i < entries.Length; i++)
        {
            var fixture = Fixtures[i];
            Write("ART_PIXELS", new { variantName, fixture.Name, Cap = cap, Pix = Witness(Get(entries[i].Hash), fixture.Alpha) });
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UpDownAndTiny(string dir, Tracked[] before)
    {
        var oldImages = before.Select(x => Get(x.Hash)).ToArray();
        var small = LoadFour(dir, 64);
        EmitPixels(small, "bytes", 64);
        var bigger = LoadFour(dir, 512);
        EmitPixels(bigger, "bytes", 512);
        for (int i = 0; i < bigger.Length; i++)
        {
            Check(before[i].Hash == small[i].Hash && small[i].Hash == bigger[i].Hash &&
                !ReferenceEquals(oldImages[i], Get(bigger[i].Hash)), "Changed-size decode lost cache identity rules");
            CheckGeometry(oldImages[i], Fixtures[i], 256);
            _ = Witness(oldImages[i], Fixtures[i].Alpha); // prior bitmap still readable while UI retains it
        }
        var tiny = LoadFresh(Tiny, dir, 512);
        Write("ART_PIXELS", new { variantName = "bytes", Tiny.Name, Cap = 512, Pix = Witness(Get(tiny.Hash), Tiny.Alpha) });
        Check(ArtworkLoader.CachedThumbnailCount == 4 && !ArtworkLoader.TryGetCachedThumbnail(bigger[0].Hash, out _),
            "Fifth distinct cover did not evict only the LRU entry");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReadSmtcFixtures(string dir, bool baseline)
    {
        ArtworkLoader.ClearCache();
        foreach (var fixture in Fixtures)
        {
            // Exercise the real expandable buffered stream through the WinRT API using a local synthetic file.
            var (image, hash) = Task.Run(async () =>
            {
                var file = await StorageFile.GetFileFromPathAsync(fixture.At(dir));
                var thumbnail = RandomAccessStreamReference.CreateFromFile(file);
                return await ArtworkLoader.ReadThumbnailAsync(thumbnail, CancellationToken.None);
            }).GetAwaiter().GetResult();
            if (image is null) throw new InvalidOperationException("WinRT artwork decode failed: " + fixture.Name);
            int cap = ArtworkLoader.ResolveDecodePixelWidth();
            CheckGeometry(image, fixture, cap);
            Check(image.IsFrozen && ReferenceEquals(image, Get(hash)), "Buffered source did not use the production LRU");
            if (baseline)
            {
                // The expandable MemoryStream remains observable even after Dispose. Capture
                // its true buffer length, not the result of ToArray (which would make a copy).
                Check(image.StreamSource is MemoryStream ms && !ms.CanRead &&
                    ms.TryGetBuffer(out var segment) && segment.Count == new FileInfo(fixture.At(dir)).Length,
                    "Baseline buffered bytes are not visibly retained");
                var closed = (MemoryStream)image.StreamSource;
                Write("ART_BUFFERED_BASELINE", new { fixture.Name, EncodedBytes = new FileInfo(fixture.At(dir)).Length,
                    RetainedCapacityBytes = closed.GetBuffer().LongLength });
            }
            else Check(image.StreamSource is { CanRead: false } && image.StreamSource is not MemoryStream,
                "Candidate did not detach the buffered input");
            Write("ART_PIXELS", new { variantName = "WinRT file reference", fixture.Name, Cap = cap, Pix = Witness(image, fixture.Alpha) });
        }
    }

    private static void Reachability(string dir, string variant)
    {
        bool baseline = variant == "baseline";
        var entries = LoadFour(dir, 256);
        CollectOnlyForReachability();
        CheckAlive("four-cached", entries, 4, baseline ? 4 : 0);
        EmitPixels(entries, "bytes", 256);
        UpDownAndTiny(dir, entries);
        ArtworkLoader.ClearCache();
        entries = LoadFour(dir, 256);
        CheckActiveThroughTrim(entries);
        CollectOnlyForReachability();
        CheckAlive("only-active", entries, 1, baseline ? 1 : 0);
        ArtworkLoader.ClearCache();
        CollectOnlyForReachability();
        CheckAlive("cleared", entries, 0, 0);
        ReadSmtcFixtures(dir, baseline);
        ArtworkLoader.ClearCache();
        Check(ArtworkLoader.DecodeThumbnailBytes([0x00, 0x01, 0x02, 0xFF, 0xFE, 0x42, 0x43, 0x44]) is null, "Corrupt input unexpectedly decoded");
        var cancelled = ArtworkLoader.DecodeThumbnailBytes(File.ReadAllBytes(Tiny.At(dir)), 256,
            updateCurrentHash: true, new CancellationToken(canceled: true));
        Check(cancelled.Image is null && cancelled.Hash == 0, "Pre-cancelled request unexpectedly inserted");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long SimulateCachedProviderRead(string dir, Fixture fixture, Tracked entry)
    {
        var expected = Get(entry.Hash);
        var input = File.ReadAllBytes(fixture.At(dir));
        var (image, hash) = ArtworkLoader.DecodeThumbnailBytes(input, 256, updateCurrentHash: true, CancellationToken.None);
        Check(hash == entry.Hash && ReferenceEquals(image, expected), "Matched repeat was not a real cache hit");
        return input.LongLength;
    }

    private static void Snapshot(Process process, string variant, string mode, int at, Stopwatch clock,
        Tracked[] entries, int reads, long repeatBytes)
    {
        process.Refresh();
        var alive = Alive(entries);
        Write("ART_SAMPLE", new
        {
            Variant = variant, Mode = mode, AtSeconds = at, ActualMs = clock.Elapsed.TotalMilliseconds,
            PrivateBytes = process.PrivateMemorySize64, WorkingSetBytes = process.WorkingSet64,
            ManagedEstimateBytes = GC.GetTotalMemory(forceFullCollection: false),
            Gen0 = GC.CollectionCount(0), Gen1 = GC.CollectionCount(1), Gen2 = GC.CollectionCount(2),
            CacheCount = ArtworkLoader.CachedThumbnailCount, alive.Originals, alive.OriginalBytes,
            RepeatReads = reads, RepeatBytes = repeatBytes
        });
    }

    private static void Performance(string dir, string variant, string mode)
    {
        // This process does not call GC.Collect, alter collection modes, or empty working sets.
        using var process = Process.GetCurrentProcess();
        var clock = Stopwatch.StartNew();
        Snapshot(process, variant, mode, -1, clock, [], 0, 0);
        double loadsStartingAt = clock.Elapsed.TotalMilliseconds;
        var entries = LoadFour(dir, 256);
        Write("ART_LOAD", new { LoadMs = clock.Elapsed.TotalMilliseconds - loadsStartingAt,
            OriginalBytes = entries.Sum(x => x.Size) });
        clock.Restart();
        int reads = 0;
        long readBytes = 0;
        Snapshot(process, variant, mode, 0, clock, entries, reads, readBytes);
        foreach (int at in new[] { 1, 10, 60 })
        {
            while (clock.ElapsedMilliseconds < at * 1000)
            {
                // Fixed trace: unchanged covers chosen round-robin every 3s. Folder
                // and bytes are identical, no network/CDN, cache size unchanged.
                int next = mode == "rotate" ? 3000 * (reads + 1) : int.MaxValue;
                if (next < at * 1000 && clock.ElapsedMilliseconds >= next)
                {
                    int i = reads % entries.Length;
                    readBytes += SimulateCachedProviderRead(dir, Fixtures[i], entries[i]);
                    reads++;
                }
                else
                {
                    long wake = Math.Min(next < at * 1000 ? next : int.MaxValue, at * 1000);
                    Thread.Sleep((int)Math.Clamp(wake - clock.ElapsedMilliseconds, 1, 100));
                }
            }

            int expectedReads = mode == "rotate" ? (at * 1000 - 1) / 3000 : 0;
            Check(reads == expectedReads && ArtworkLoader.CachedThumbnailCount == 4,
                "Perf trace diverged; memory samples cannot be compared");
            Check(clock.ElapsedMilliseconds <= at * 1000 + 500, "Perf sampling deadline missed");
            Snapshot(process, variant, mode, at, clock, entries, reads, readBytes);
        }
        ArtworkLoader.TrimCacheToActive();
        Snapshot(process, variant, mode, 61, clock, entries, reads, readBytes);
        Check(ArtworkLoader.CachedThumbnailCount == 1, "Post-measurement cache trim failed");
    }
}
