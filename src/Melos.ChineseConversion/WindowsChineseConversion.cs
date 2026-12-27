using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

// Lyricify 0.2.1 binds to this public contract. The mappings come entirely from
// Windows NLS. There is no vendor code, conversion table, or dictionary here.
namespace Microsoft.International.Converters.TraditionalChineseToSimplifiedConverter;

/// <summary>歌词转换方向，与调用方的数值约定一致。/ Conversion directions used by the lyric helper.</summary>
public enum ChineseConversionDirection
{
    SimplifiedToTraditional = 0,
    TraditionalToSimplified = 1,
}

/// <summary>用 Windows 语言服务转换歌词。/ Converts Chinese text through Windows NLS.</summary>
public static class ChineseConverter
{
    private const uint Simplified = 0x02000000;
    private const uint Traditional = 0x04000000;

    /// <summary>转换完整的 UTF-16 字符串。/ Map the entire UTF-16 input, including embedded nulls.</summary>
    public static string Convert(string text, ChineseConversionDirection direction)
    {
        ArgumentNullException.ThrowIfNull(text);
        uint flags = direction switch
        {
            ChineseConversionDirection.SimplifiedToTraditional => Traditional,
            ChineseConversionDirection.TraditionalToSimplified => Simplified,
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        if (text.Length == 0) return string.Empty;

        int size = LCMapStringEx("zh-CN", flags, text, text.Length, null, 0, 0, 0, 0);
        if (size <= 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        var buffer = new char[size];
        int length = LCMapStringEx("zh-CN", flags, text, text.Length, buffer, buffer.Length, 0, 0, 0);
        if (length <= 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        return text.AsSpan().SequenceEqual(buffer.AsSpan(0, length)) ? text : new string(buffer, 0, length);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int LCMapStringEx(string localeName, uint flags, string input, int inputLength,
        [Out] char[]? output, int capacity, nint version, nint reserved, nint sortHandle);
}
