using System.Text;

namespace AFMediaBar.Classes.Services.NetEaseMusic;

/// <summary>
/// 零依赖 ISO/IEC 18004 字节模式二维码编码器（支持 Version 1–6，纠错等级 M，最多 106 字节 UTF-8），
/// 并可直接输出无损 24-bit BMP 字节流供 WPF Image 显示。
/// Dependency-free ISO/IEC 18004 byte-mode QR encoder (Versions 1–6, ECC level M, up to 106 UTF-8 bytes)
/// that renders directly to lossless 24-bit BMP bytes for WPF display.
/// </summary>
public static class CompactQrCodeEncoder
{
    private readonly record struct VersionSpec(int Version, int Size, int TotalDataCodewords, int EcPerBlock, int Blocks, int[] Alignments);

    // ISO/IEC 18004 Table 9 (ECC Level M) for Versions 1..6; all have equal block sizes.
    private static readonly VersionSpec[] Specs =
    [
        new(1, 21, 16, 10, 1, []),
        new(2, 25, 28, 16, 1, [6, 18]),
        new(3, 29, 44, 26, 1, [6, 22]),
        new(4, 33, 64, 18, 2, [6, 26]),
        new(5, 37, 86, 24, 2, [6, 30]),
        new(6, 41, 108, 16, 4, [6, 34])
    ];

    /// <summary>将文本编码为二维码黑白矩阵（true 表示深色模块）。/ Encodes text into a boolean QR module matrix (true = dark).</summary>
    public static bool[,] EncodeMatrix(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        var payload = Encoding.UTF8.GetBytes(text);
        VersionSpec? chosen = null;
        foreach (var spec in Specs)
        {
            // Byte mode overhead: 4-bit mode + 8-bit count = 12 bits (2 bytes)
            if (payload.Length <= spec.TotalDataCodewords - 2)
            {
                chosen = spec;
                break;
            }
        }

        if (chosen is not { } version)
        {
            throw new ArgumentOutOfRangeException(nameof(text), $"QR payload too long ({payload.Length} bytes, max 106).");
        }

        var codewords = BuildInterleavedCodewords(payload, version);
        var size = version.Size;
        var isFunction = new bool[size, size];
        var baseModules = new bool[size, size];

        DrawFunctionPatterns(baseModules, isFunction, version);
        PlaceDataBits(baseModules, isFunction, codewords, size);

        // Evaluate all 8 standard masks and pick the lowest ISO penalty score.
        bool[,]? best = null;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])baseModules.Clone();
            ApplyMask(candidate, isFunction, size, mask);
            DrawFormatBits(candidate, size, mask);
            var penalty = ComputePenalty(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                best = candidate;
            }
        }

        return best!;
    }

    /// <summary>
    /// 将文本编码为可直接喂给 WPF <c>BitmapImage</c> 的无损 BMP 图片字节数组（含 4 模块静音区）。
    /// Encodes text into a lossless 24-bit BMP image byte array (with a 4-module quiet zone) ready for WPF <c>BitmapImage</c>.
    /// </summary>
    public static byte[] EncodeBmp(string text, int pixelsPerModule = 6, int quietZoneModules = 4)
    {
        var matrix = EncodeMatrix(text);
        return RenderBmp(matrix, pixelsPerModule, quietZoneModules);
    }

    internal static byte[] RenderBmp(bool[,] matrix, int pixelsPerModule = 6, int quietZoneModules = 4)
    {
        var modules = matrix.GetLength(0);
        var totalModules = modules + quietZoneModules * 2;
        var width = totalModules * pixelsPerModule;
        var height = width;
        var rowStride = ((width * 3 + 3) / 4) * 4;
        var pixelDataSize = rowStride * height;
        var fileSize = 54 + pixelDataSize;
        var bmp = new byte[fileSize];

        // BITMAPFILEHEADER (14 bytes)
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        WriteInt32(bmp, 2, fileSize);
        WriteInt32(bmp, 10, 54);

        // BITMAPINFOHEADER (40 bytes)
        WriteInt32(bmp, 14, 40);
        WriteInt32(bmp, 18, width);
        WriteInt32(bmp, 22, height); // bottom-up DIB
        bmp[26] = 1; // planes
        bmp[28] = 24; // bpp
        WriteInt32(bmp, 34, pixelDataSize);

        // Fill white background
        Array.Fill(bmp, (byte)0xFF, 54, pixelDataSize);

        for (var my = 0; my < modules; my++)
        {
            for (var mx = 0; mx < modules; mx++)
            {
                if (!matrix[my, mx])
                {
                    continue;
                }

                var startX = (mx + quietZoneModules) * pixelsPerModule;
                var startY = (my + quietZoneModules) * pixelsPerModule;
                for (var dy = 0; dy < pixelsPerModule; dy++)
                {
                    var yTop = startY + dy;
                    var bmpRow = height - 1 - yTop;
                    var rowOffset = 54 + bmpRow * rowStride;
                    for (var dx = 0; dx < pixelsPerModule; dx++)
                    {
                        var offset = rowOffset + (startX + dx) * 3;
                        bmp[offset] = 0x18;     // B
                        bmp[offset + 1] = 0x18; // G
                        bmp[offset + 2] = 0x18; // R
                    }
                }
            }
        }

        return bmp;
    }

    private static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
        buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
    }

    private static byte[] BuildInterleavedCodewords(byte[] payload, VersionSpec spec)
    {
        var bits = new List<bool>(spec.TotalDataCodewords * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode indicator
        AppendBits(bits, payload.Length, 8); // Character count indicator (Versions 1..9 use 8 bits)
        foreach (var b in payload)
        {
            AppendBits(bits, b, 8);
        }

        var capacityBits = spec.TotalDataCodewords * 8;
        var terminatorLen = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminatorLen);
        while (bits.Count % 8 != 0)
        {
            bits.Add(false);
        }

        var dataBytes = new byte[spec.TotalDataCodewords];
        var byteIndex = 0;
        for (var i = 0; i < bits.Count; i += 8)
        {
            byte val = 0;
            for (var j = 0; j < 8; j++)
            {
                val = (byte)((val << 1) | (bits[i + j] ? 1 : 0));
            }
            dataBytes[byteIndex++] = val;
        }

        byte[] padBytes = [0xEC, 0x11];
        var padIdx = 0;
        while (byteIndex < dataBytes.Length)
        {
            dataBytes[byteIndex++] = padBytes[padIdx++ & 1];
        }

        var blockDataLen = spec.TotalDataCodewords / spec.Blocks;
        var dataBlocks = new byte[spec.Blocks][];
        var eccBlocks = new byte[spec.Blocks][];
        var generator = ComputeReedSolomonGenerator(spec.EcPerBlock);

        for (var b = 0; b < spec.Blocks; b++)
        {
            var block = new byte[blockDataLen];
            Array.Copy(dataBytes, b * blockDataLen, block, 0, blockDataLen);
            dataBlocks[b] = block;
            eccBlocks[b] = ComputeReedSolomonRemainder(block, generator);
        }

        var result = new byte[spec.TotalDataCodewords + spec.Blocks * spec.EcPerBlock];
        var pos = 0;
        for (var i = 0; i < blockDataLen; i++)
        {
            for (var b = 0; b < spec.Blocks; b++)
            {
                result[pos++] = dataBlocks[b][i];
            }
        }
        for (var i = 0; i < spec.EcPerBlock; i++)
        {
            for (var b = 0; b < spec.Blocks; b++)
            {
                result[pos++] = eccBlocks[b][i];
            }
        }

        return result;
    }

    private static void AppendBits(List<bool> bits, int value, int length)
    {
        for (var i = length - 1; i >= 0; i--)
        {
            bits.Add(((value >> i) & 1) != 0);
        }
    }

    private static byte[] ComputeReedSolomonGenerator(int degree)
    {
        var poly = new byte[degree];
        poly[degree - 1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                poly[j] = GfMultiply(poly[j], root);
                if (j + 1 < degree)
                {
                    poly[j] ^= poly[j + 1];
                }
            }
            root = GfMultiply(root, 0x02);
        }
        return poly;
    }

    private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] generator)
    {
        var rem = new byte[generator.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, rem.Length - 1);
            rem[^1] = 0;
            for (var i = 0; i < generator.Length; i++)
            {
                rem[i] ^= GfMultiply(generator[i], factor);
            }
        }
        return rem;
    }

    private static byte GfMultiply(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private static void DrawFunctionPatterns(bool[,] modules, bool[,] isFunction, VersionSpec spec)
    {
        var size = spec.Size;

        // Timing patterns
        for (var i = 0; i < size; i++)
        {
            SetFunction(modules, isFunction, 6, i, (i & 1) == 0);
            SetFunction(modules, isFunction, i, 6, (i & 1) == 0);
        }

        // 3 Finder patterns + separators
        DrawFinder(modules, isFunction, 3, 3, size);
        DrawFinder(modules, isFunction, size - 4, 3, size);
        DrawFinder(modules, isFunction, 3, size - 4, size);

        // Alignment patterns
        var pos = spec.Alignments;
        for (var i = 0; i < pos.Length; i++)
        {
            for (var j = 0; j < pos.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == pos.Length - 1) || (i == pos.Length - 1 && j == 0))
                {
                    continue;
                }
                DrawAlignment(modules, isFunction, pos[i], pos[j]);
            }
        }

        // Reserve format info areas (and fixed dark module)
        for (var i = 0; i <= 8; i++)
        {
            if (i != 6)
            {
                SetFunction(modules, isFunction, 8, i, false);
                SetFunction(modules, isFunction, i, 8, false);
            }
        }
        for (var i = size - 8; i < size; i++)
        {
            SetFunction(modules, isFunction, 8, i, false);
            SetFunction(modules, isFunction, i, 8, false);
        }
        SetFunction(modules, isFunction, 8, size - 8, true); // Dark module
    }

    private static void DrawFinder(bool[,] modules, bool[,] isFunction, int cx, int cy, int size)
    {
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                var x = cx + dx;
                var y = cy + dy;
                if (x < 0 || x >= size || y < 0 || y >= size)
                {
                    continue;
                }
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                var dark = dist != 2 && dist != 4;
                SetFunction(modules, isFunction, x, y, dark);
            }
        }
    }

    private static void DrawAlignment(bool[,] modules, bool[,] isFunction, int cx, int cy)
    {
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunction(modules, isFunction, cx + dx, cy + dy, dist != 1);
            }
        }
    }

    private static void SetFunction(bool[,] modules, bool[,] isFunction, int x, int y, bool dark)
    {
        modules[y, x] = dark;
        isFunction[y, x] = true;
    }

    private static void PlaceDataBits(bool[,] modules, bool[,] isFunction, byte[] codewords, int size)
    {
        var bitIndex = 0;
        var totalBits = codewords.Length * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }
            var upward = ((right + 1) & 2) == 0;
            for (var vert = 0; vert < size; vert++)
            {
                var y = upward ? size - 1 - vert : vert;
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    if (isFunction[y, x])
                    {
                        continue;
                    }
                    var dark = false;
                    if (bitIndex < totalBits)
                    {
                        dark = ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        bitIndex++;
                    }
                    modules[y, x] = dark;
                }
            }
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int size, int mask)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (isFunction[y, x])
                {
                    continue;
                }
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    7 => ((x + y) % 2 + x * y % 3) % 2 == 0,
                    _ => false
                };
                if (invert)
                {
                    modules[y, x] = !modules[y, x];
                }
            }
        }
    }

    private static void DrawFormatBits(bool[,] modules, int size, int mask)
    {
        // Format data for ECC Level M (00) + 3-bit mask
        var data = (0b00 << 3) | (mask & 7);
        var rem = data;
        for (var i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }
        var bits = ((data << 10) | rem) ^ 0x5412;

        // First copy (around top-left finder)
        for (var i = 0; i <= 5; i++) modules[i, 8] = ((bits >> i) & 1) != 0;
        modules[7, 8] = ((bits >> 6) & 1) != 0;
        modules[8, 8] = ((bits >> 7) & 1) != 0;
        modules[8, 7] = ((bits >> 8) & 1) != 0;
        for (var i = 9; i < 15; i++) modules[8, 14 - i] = ((bits >> i) & 1) != 0;

        // Second copy (top-right and bottom-left)
        for (var i = 0; i < 8; i++) modules[8, size - 1 - i] = ((bits >> i) & 1) != 0;
        for (var i = 8; i < 15; i++) modules[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
        modules[size - 8, 8] = true; // Fixed dark module
    }

    private static int ComputePenalty(bool[,] modules, int size)
    {
        var penalty = 0;
        // Rule 1: runs of 5+ same color in rows and columns
        for (var y = 0; y < size; y++)
        {
            var runColor = modules[y, 0];
            var runLen = 1;
            for (var x = 1; x < size; x++)
            {
                if (modules[y, x] == runColor)
                {
                    runLen++;
                    if (runLen == 5) penalty += 3;
                    else if (runLen > 5) penalty++;
                }
                else
                {
                    runColor = modules[y, x];
                    runLen = 1;
                }
            }
        }
        for (var x = 0; x < size; x++)
        {
            var runColor = modules[0, x];
            var runLen = 1;
            for (var y = 1; y < size; y++)
            {
                if (modules[y, x] == runColor)
                {
                    runLen++;
                    if (runLen == 5) penalty += 3;
                    else if (runLen > 5) penalty++;
                }
                else
                {
                    runColor = modules[y, x];
                    runLen = 1;
                }
            }
        }

        // Rule 2: 2x2 blocks of same color
        for (var y = 0; y < size - 1; y++)
        {
            for (var x = 0; x < size - 1; x++)
            {
                var c = modules[y, x];
                if (c == modules[y, x + 1] && c == modules[y + 1, x] && c == modules[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        // Rule 4: dark/light balance
        var darkCount = 0;
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                if (modules[y, x]) darkCount++;
        var total = size * size;
        var k = Math.Abs(darkCount * 20 - total * 10) / total;
        penalty += k * 10;
        return penalty;
    }
}
