using System.IO;
using static System.Buffers.Binary.BinaryPrimitives;
using RECT = AFMediaBar.Classes.Interop.NativeMethods.RECT;

namespace AFMediaBar.Classes.Services;

// Control bytes 1–4 are reserved for the watchdog. Send only fixed stages,
// never Win32 payloads, exception messages or screenshot contents.
internal enum MenuFrameFailure : byte
{
    Unknown = 5, CreateDenied, Create, InitialBounds, Paint, PaintBounds, Uncovered, Show, DisplayBounds
}

/// <summary>
/// 菜单在场时原位显示的一帧。两矩形都用屏幕物理像素，DPI 仅用于核对显示环境。
/// An in-place menu frame. Both rectangles are in physical screen pixels. DPI identifies the display environment.
/// </summary>
internal readonly record struct MenuFrame(nint Tray, nint Source, int OwnerProcess, int TrayProcess,
    uint TrayThread, uint Dpi, RECT TrayBounds, RECT Paint)
{
    // Little-endian, fixed-width handles, no runtime-specific struct padding.
    private const ushort Version = 4;
    private enum Packet : ushort { Reservation = 1, Pixels = 2, PreparedPixels = 3, Refresh = 4 }
    private const int HeaderSize = 76;
    private const int MaxBytes = 4 * 1024 * 1024;

    // A press can prepare pixels briefly. It never authorizes showing them without confirmed coverage.
    internal const int PreparationMs = 320;
    internal bool AwaitMenu { get; init; }
    internal bool IsRefresh { get; init; }

    private static int Extent(int start, int end)
    {
        long length = (long)end - start;
        return length is > 0 and <= 32768 ? (int)length : 0;
    }

    internal int Width => Extent(Paint.Left, Paint.Right);
    internal int Height => Extent(Paint.Top, Paint.Bottom);
    internal int ByteCount
    {
        get
        {
            long bytes = (long)Width * Height * 4;
            return bytes <= MaxBytes ? (int)bytes : 0;
        }
    }

    internal bool IsValid =>
        !(AwaitMenu && IsRefresh) && Tray != 0 && Source != 0 && Tray != Source &&
        OwnerProcess > 0 && TrayProcess > 0 && OwnerProcess != TrayProcess &&
        TrayThread != 0 && Dpi is >= 96 and <= 480 &&
        Extent(TrayBounds.Left, TrayBounds.Right) > 0 && Extent(TrayBounds.Top, TrayBounds.Bottom) > 0 &&
        Paint.Left >= TrayBounds.Left && Paint.Top >= TrayBounds.Top &&
        Paint.Right <= TrayBounds.Right && Paint.Bottom <= TrayBounds.Bottom && ByteCount > 0;

    // Placement can change between reserving a dock and sampling its current pixels.
    // The receiver validates the new geometry against the live windows separately.
    internal bool SameDock(MenuFrame other) =>
        IsValid && other.IsValid && Tray == other.Tray && Source == other.Source &&
        OwnerProcess == other.OwnerProcess && TrayProcess == other.TrayProcess &&
        TrayThread == other.TrayThread && Dpi == other.Dpi;

    // A refresh can replace only the pixels already displayed in the same crop.
    internal bool SamePlacement(MenuFrame other) =>
        SameDock(other) && SameRect(TrayBounds, other.TrayBounds) && SameRect(Paint, other.Paint);

    private static bool SameRect(RECT a, RECT b) =>
        a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    internal void WriteReservation(Stream output)
    {
        if (AwaitMenu || IsRefresh) throw new InvalidDataException("A menu frame reservation cannot carry pixels.");
        WritePacket(output, Packet.Reservation, []);
    }

    internal void Write(Stream output, byte[] pixels) =>
        WritePacket(output, IsRefresh ? Packet.Refresh : AwaitMenu ? Packet.PreparedPixels : Packet.Pixels, pixels);

    private void WritePacket(Stream output, Packet kind, ReadOnlySpan<byte> pixels)
    {
        if (!IsValid || pixels.Length != (kind == Packet.Reservation ? 0 : ByteCount))
            throw new InvalidDataException("Invalid menu frame size or identity.");
        ValidatePixels(pixels);
        Span<byte> header = stackalloc byte[HeaderSize];
        "MLMF"u8.CopyTo(header);
        WriteUInt16LittleEndian(header[4..], Version);
        WriteUInt16LittleEndian(header[6..], (ushort)kind);
        WriteInt64LittleEndian(header[8..], Tray);
        WriteInt64LittleEndian(header[16..], Source);
        WriteInt32LittleEndian(header[24..], OwnerProcess);
        WriteInt32LittleEndian(header[28..], TrayProcess);
        WriteUInt32LittleEndian(header[32..], TrayThread);
        WriteUInt32LittleEndian(header[36..], Dpi);
        WriteRect(header[40..], TrayBounds);
        WriteRect(header[56..], Paint);
        WriteInt32LittleEndian(header[72..], pixels.Length);
        output.Write(header);
        if (!pixels.IsEmpty) output.Write(pixels);
    }

    internal static MenuFrame ReadReservation(Stream input) => ReadHeader(input, reservation: true);

    private static MenuFrame ReadHeader(Stream input, bool reservation)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        input.ReadExactly(header);
        var kind = (Packet)ReadUInt16LittleEndian(header[6..]);
        bool validKind = reservation ? kind == Packet.Reservation :
            kind is Packet.Pixels or Packet.PreparedPixels or Packet.Refresh;
        if (!validKind || !header[..4].SequenceEqual("MLMF"u8) || ReadUInt16LittleEndian(header[4..]) != Version)
            throw new InvalidDataException("Unknown menu frame format.");
        var frame = new MenuFrame(ReadHandle(header[8..]), ReadHandle(header[16..]),
            ReadInt32LittleEndian(header[24..]), ReadInt32LittleEndian(header[28..]),
            ReadUInt32LittleEndian(header[32..]), ReadUInt32LittleEndian(header[36..]),
            ReadRect(header[40..]), ReadRect(header[56..]))
        {
            AwaitMenu = kind == Packet.PreparedPixels,
            IsRefresh = kind == Packet.Refresh
        };
        if (!frame.IsValid || ReadInt32LittleEndian(header[72..]) != (reservation ? 0 : frame.ByteCount))
            throw new InvalidDataException("Invalid menu frame size or identity.");
        return frame;
    }

    internal static MenuFrame Read(Stream input, out byte[] pixels)
    {
        var frame = ReadHeader(input, reservation: false);
        // The pipe remains open to signal owner lifetime. Never wait for EOF or consume a following message.
        byte[] payload = new byte[frame.ByteCount];
        input.ReadExactly(payload);
        ValidatePixels(payload);
        pixels = payload;
        return frame;
    }

    private static nint ReadHandle(ReadOnlySpan<byte> bytes)
    {
        long value = ReadInt64LittleEndian(bytes);
        var handle = unchecked((nint)value);
        if (handle != value) throw new InvalidDataException("Invalid menu frame handle.");
        return handle;
    }

    private static void WriteRect(Span<byte> bytes, RECT rect)
    {
        WriteInt32LittleEndian(bytes, rect.Left);
        WriteInt32LittleEndian(bytes[4..], rect.Top);
        WriteInt32LittleEndian(bytes[8..], rect.Right);
        WriteInt32LittleEndian(bytes[12..], rect.Bottom);
    }

    private static RECT ReadRect(ReadOnlySpan<byte> bytes) => new()
    {
        Left = ReadInt32LittleEndian(bytes),
        Top = ReadInt32LittleEndian(bytes[4..]),
        Right = ReadInt32LittleEndian(bytes[8..]),
        Bottom = ReadInt32LittleEndian(bytes[12..])
    };

    private static void ValidatePixels(ReadOnlySpan<byte> pixels)
    {
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte alpha = pixels[i + 3];
            if (pixels[i] > alpha || pixels[i + 1] > alpha || pixels[i + 2] > alpha)
                throw new InvalidDataException("Expected premultiplied BGRA pixels.");
        }
    }
}
