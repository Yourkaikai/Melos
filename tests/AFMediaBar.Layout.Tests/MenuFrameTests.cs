using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static System.Buffers.Binary.BinaryPrimitives;
using RECT = AFMediaBar.Classes.Interop.NativeMethods.RECT;

namespace AFMediaBar.Layout.Tests;

/// <summary>任务栏菜单的物理画面和单帧管道。 / Physical menu-frame coordinates and single-frame pipe boundaries.</summary>
[TestClass]
public sealed class MenuFrameTests
{
    private static RECT Box(int left, int top, int right, int bottom) =>
        new() { Left = left, Top = top, Right = right, Bottom = bottom };

    private static readonly MenuFrame Frame = new(101, 102, 301, 302, 401, 168,
        Box(-3840, -84, 0, 0), Box(-3741, -82, -3739, -80));

    private static readonly byte[] Pixels =
        [0, 0, 0, 0, 20, 32, 8, 32, 11, 14, 23, 128, 255, 0, 10, 255];

    private static byte[] Encode()
    {
        using var stream = new MemoryStream();
        Frame.Write(stream, Pixels);
        Assert.IsTrue(stream.CanWrite);
        return stream.ToArray();
    }

    private static byte[] EncodeReservation()
    {
        using var stream = new MemoryStream();
        Frame.WriteReservation(stream);
        Assert.IsTrue(stream.CanWrite);
        return stream.ToArray();
    }

    [TestMethod]
    [DataRow(96, false)]
    [DataRow(120, true)]
    [DataRow(144, false)]
    [DataRow(168, true)]
    [DataRow(192, false)]
    [DataRow(480, true)]
    public void Bug1457_MixedDpiRoundTripPreservesPhysicalPixelsAcrossMonitorOrigins(int dpi, bool vertical)
    {
        var frame = Frame with
        {
            Dpi = (uint)dpi,
            Tray = IntPtr.Size == 8 ? unchecked((nint)0x123456789abcdefL) : 101,
            TrayBounds = vertical ? Box(-120, -2160, 0, 0) : Box(-1920, 990, 1920, 1080),
            Paint = vertical ? Box(-120, -848, -16, -101) : Box(-213, 1001, 380, 1080)
        };
        Assert.IsTrue(frame.IsValid);
        Assert.AreEqual(vertical ? 104 : 593, frame.Width);
        Assert.AreEqual(vertical ? 747 : 79, frame.Height);
        Assert.AreEqual(4 * frame.Width * frame.Height, frame.ByteCount);
        var pixels = new byte[frame.ByteCount];
        Pixels.CopyTo(pixels, 0);
        Pixels.CopyTo(pixels, pixels.Length - Pixels.Length);
        using var stream = new MemoryStream();
        frame.Write(stream, pixels);
        stream.WriteByte(0x7b);
        stream.Position = 0;
        Assert.AreEqual(frame, MenuFrame.Read(stream, out var received));
        CollectionAssert.AreEqual(pixels, received);
        Assert.AreEqual(0x7b, stream.ReadByte(), "Leave later pipe messages for their owner.");
    }

    [TestMethod]
    public void Bug1457_ShortReadsFinishWithoutSeekingOrWaitingForTheOwnerToCloseStdin()
    {
        using var pipe = new FragmentedPipe(Encode());
        Assert.AreEqual(Frame, MenuFrame.Read(pipe, out var received));
        CollectionAssert.AreEqual(Pixels, received);
        Assert.IsTrue(pipe.CanRead);
    }

    [TestMethod]
    public void Bug1457_RejectsWrongIdentityOverflowAndEvenOnePixelOutsideTheTrayBeforeWriting()
    {
        var tray = Frame.TrayBounds;
        MenuFrame[] invalid =
        [
            default, Frame with { Tray = 0 }, Frame with { Source = 0 }, Frame with { Tray = Frame.Source },
            Frame with { OwnerProcess = 0 }, Frame with { TrayProcess = -1 },
            Frame with { OwnerProcess = Frame.TrayProcess }, Frame with { TrayThread = 0 },
            Frame with { Dpi = 0 }, Frame with { Dpi = 95 }, Frame with { Dpi = uint.MaxValue },
            Frame with { TrayBounds = default }, Frame with { Paint = default },
            Frame with { Paint = Box(-100, -50, -101, -40) },
            Frame with { Paint = Box(tray.Left - 1, -84, -3839, -82) },
            Frame with { Paint = Box(-20, tray.Top - 1, -18, -83) },
            Frame with { Paint = Box(-1, -2, tray.Right + 1, 0) },
            Frame with { Paint = Box(-2, -1, 0, tray.Bottom + 1) },
            Frame with { TrayBounds = Box(int.MinValue, -100, int.MaxValue, 100) },
            Frame with { Paint = Box(int.MaxValue, -84, int.MinValue, 0) },
            Frame with { Paint = Box(-10, int.MinValue, -5, int.MaxValue) },
            Frame with { TrayBounds = Box(0, 0, 32768, 32768), Paint = Box(0, 0, 32768, 32768) }
        ];
        using var stream = new MemoryStream();
        foreach (var frame in invalid)
        {
            Assert.IsFalse(frame.IsValid, frame.ToString());
            Assert.ThrowsException<InvalidDataException>(() => frame.Write(stream, Pixels));
            Assert.ThrowsException<InvalidDataException>(() => frame.WriteReservation(stream));
        }
        Assert.AreEqual(0L, stream.Length);
    }

    [TestMethod]
    public void Bug1457_FourMiBIsInclusiveAndSizeComesOnlyFromTheValidatedRectangle()
    {
        var tray = Box(-8193, 0, 0, 128);
        var frame = Frame with { TrayBounds = tray, Paint = Box(-8192, 0, 0, 128) };
        Assert.IsTrue(frame.IsValid);
        Assert.AreEqual(4 * 1024 * 1024, frame.ByteCount);
        Assert.IsFalse((frame with { Paint = tray }).IsValid);
        Assert.IsTrue((Frame with { Paint = Frame.TrayBounds }).IsValid);
        using var stream = new MemoryStream();
        Assert.ThrowsException<InvalidDataException>(() => Frame.Write(stream, Pixels[..^1]));
        Assert.ThrowsException<InvalidDataException>(() => Frame.Write(stream, [.. Pixels, 0]));
        Assert.AreEqual(0L, stream.Length);
    }

    [TestMethod]
    public void Bug1457_TruncationAtEveryHeaderAndPixelBoundaryIsReported()
    {
        var bytes = Encode();
        Assert.AreEqual(76 + Pixels.Length, bytes.Length);
        CollectionAssert.AreEqual("MLMF"u8.ToArray(), bytes[..4]);
        Assert.AreEqual((ushort)4, ReadUInt16LittleEndian(bytes.AsSpan(4)));
        Assert.AreEqual((ushort)2, ReadUInt16LittleEndian(bytes.AsSpan(6)));
        Assert.AreEqual(Frame.Paint.Left, ReadInt32LittleEndian(bytes.AsSpan(56)));
        Assert.AreEqual(Pixels.Length, ReadInt32LittleEndian(bytes.AsSpan(72)));
        CollectionAssert.AreEqual(Pixels, bytes[76..]);
        for (int length = 0; length < bytes.Length; length++)
        {
            using var stream = new MemoryStream(bytes, 0, length, writable: false);
            Assert.ThrowsException<EndOfStreamException>(() => MenuFrame.Read(stream, out _), $"length={length}");
        }
    }

    [TestMethod]
    public void Bug1457_MalformedHeadersAreRejectedBeforeTryingToReadAnyPayload()
    {
        foreach (var (offset, value) in new (int, int)[]
        {
            (0, 0), (4, 2), (8, 0), (16, 101), (24, 0), (28, 301), (32, 0), (36, 0),
            (40, int.MinValue), (56, -3841), (60, int.MaxValue), (64, int.MinValue), (68, 1),
            (72, -1), (72, 0), (72, 12), (72, 20), (72, int.MaxValue)
        })
        {
            var header = Encode()[..76];
            WriteInt32LittleEndian(header.AsSpan(offset), value);
            using var stream = new MemoryStream(header);
            Assert.ThrowsException<InvalidDataException>(() => MenuFrame.Read(stream, out _), $"offset={offset}");
        }
    }

    [TestMethod]
    public void Bug1457_NeitherEndpointAcceptsColorChannelsAboveAlpha()
    {
        foreach (int channel in new[] { 0, 1, 2 })
        {
            using var output = new MemoryStream();
            byte[] pixels = [.. Pixels];
            pixels[channel] = 1;
            Assert.ThrowsException<InvalidDataException>(() => Frame.Write(output, pixels));
            Assert.AreEqual(0L, output.Length);
            var bytes = Encode();
            bytes[76 + channel] = 1;
            using var input = new MemoryStream(bytes);
            Assert.ThrowsException<InvalidDataException>(() => MenuFrame.Read(input, out _));
        }
    }

    [TestMethod]
    public void Bug1461_ReservationConsumesOnlyItsHeaderAndTheNextFrameUsesCurrentBounds()
    {
        var reservation = EncodeReservation();
        Assert.AreEqual(76, reservation.Length);
        Assert.AreEqual((ushort)4, ReadUInt16LittleEndian(reservation.AsSpan(4)));
        Assert.AreEqual((ushort)1, ReadUInt16LittleEndian(reservation.AsSpan(6)));
        Assert.AreEqual(0, ReadInt32LittleEndian(reservation.AsSpan(72)));
        using var pending = new FragmentedPipe(reservation);
        Assert.AreEqual(Frame, MenuFrame.ReadReservation(pending));

        var moved = Frame with { TrayBounds = Box(10, 980, 1930, 1080), Paint = Box(400, 1001, 836, 1070) };
        var pixels = new byte[moved.ByteCount];
        Pixels.CopyTo(pixels, pixels.Length - Pixels.Length);
        using var stream = new MemoryStream();
        Frame.WriteReservation(stream);
        moved.Write(stream, pixels);
        stream.WriteByte(0x7b);
        using var pipe = new FragmentedPipe(stream.ToArray());
        var first = MenuFrame.ReadReservation(pipe);
        var next = MenuFrame.Read(pipe, out var received);
        Assert.AreEqual(Frame, first);
        Assert.AreEqual(moved, next);
        Assert.IsTrue(first.SameDock(next));
        CollectionAssert.AreEqual(pixels, received);
        Assert.AreEqual(0x7b, pipe.ReadByte());
    }

    [TestMethod]
    public void Bug1461_ReservationRejectsAnyTruncatedHeaderAndInvalidIdentityGeometryOrLength()
    {
        var bytes = EncodeReservation();
        for (int length = 0; length < bytes.Length; length++)
        {
            using var stream = new MemoryStream(bytes, 0, length, writable: false);
            Assert.ThrowsException<EndOfStreamException>(() => MenuFrame.ReadReservation(stream), $"length={length}");
        }
        foreach (var (offset, value) in new (int, int)[]
        {
            (0, 0), (8, 0), (16, 101), (24, 302), (28, 0), (32, 0), (36, 0),
            (40, int.MinValue), (56, -3841), (64, int.MinValue), (68, 1),
            (72, -1), (72, 1), (72, Pixels.Length), (72, int.MaxValue)
        })
        {
            var header = EncodeReservation();
            WriteInt32LittleEndian(header.AsSpan(offset), value);
            using var stream = new MemoryStream([.. header, .. Pixels]);
            Assert.ThrowsException<InvalidDataException>(() => MenuFrame.ReadReservation(stream), $"offset={offset}");
            Assert.AreEqual(76L, stream.Position);
        }
    }

    [TestMethod]
    public void Bug1461_NeverInterpretTheOldWireFormatOrAnotherPacketKindAsAFrame()
    {
        foreach (var (version, kind) in new (ushort, ushort)[]
        {
            (1, 0), (1, 1), // The old protocol, with and without the high-bit wait flag.
            (2, 1), (2, 2), (2, 3), (3, 1), (3, 2), (3, 3), (3, 4),
            (4, 0), (4, 5), (4, 7), (5, 1), (5, 2), (5, 3), (5, 4)
        })
        {
            var bytes = Encode();
            WriteUInt16LittleEndian(bytes.AsSpan(4), version);
            WriteUInt16LittleEndian(bytes.AsSpan(6), kind);
            using var image = new MemoryStream(bytes);
            Assert.ThrowsException<InvalidDataException>(() => MenuFrame.Read(image, out _));
            Assert.AreEqual(76L, image.Position);
            WriteInt32LittleEndian(bytes.AsSpan(72), 0);
            using var reservation = new MemoryStream(bytes);
            Assert.ThrowsException<InvalidDataException>(() => MenuFrame.ReadReservation(reservation));
            Assert.AreEqual(76L, reservation.Position);
        }
        using var swapped = new MemoryStream([.. Encode(), .. EncodeReservation()]);
        Assert.ThrowsException<InvalidDataException>(() => MenuFrame.ReadReservation(swapped));
        Assert.AreEqual(76L, swapped.Position);
        swapped.Position += Pixels.Length;
        Assert.ThrowsException<InvalidDataException>(() => MenuFrame.Read(swapped, out _));
        Assert.AreEqual(swapped.Length, swapped.Position);

        // Even a payload length matching the reader cannot override the packet kind.
        var mislabeled = Encode();
        WriteUInt16LittleEndian(mislabeled.AsSpan(6), 1);
        using var wrongImage = new MemoryStream(mislabeled);
        Assert.ThrowsException<InvalidDataException>(() => MenuFrame.Read(wrongImage, out _));
        var empty = EncodeReservation();
        WriteUInt16LittleEndian(empty.AsSpan(6), 2);
        using var wrongReservation = new MemoryStream(empty);
        Assert.ThrowsException<InvalidDataException>(() => MenuFrame.ReadReservation(wrongReservation));
    }

    [TestMethod]
    public void Bug1461_ReservationCannotTransferAcrossWindowsProcessesThreadsOrDpiChanges()
    {
        Assert.IsTrue(Frame.SameDock(Frame));
        Assert.IsFalse(default(MenuFrame).SameDock(default));
        foreach (var changed in new[]
        {
            Frame with { Tray = 103 }, Frame with { Source = 103 }, Frame with { OwnerProcess = 303 },
            Frame with { TrayProcess = 303 }, Frame with { TrayThread = 402 }, Frame with { Dpi = 192 }
        })
        {
            Assert.IsTrue(changed.IsValid);
            Assert.IsFalse(Frame.SameDock(changed));
            Assert.IsFalse(changed.SameDock(Frame));
        }
    }

    [TestMethod]
    public void Bug1464_PreparationAppliesToExactlyOneImageOnTheReservedDock()
    {
        Assert.AreEqual(320, MenuFrame.PreparationMs);
        var prepared = Frame with { AwaitMenu = true };
        Assert.IsTrue(Frame.SameDock(prepared) && prepared.SameDock(Frame));
        Assert.IsFalse(prepared.SameDock(Frame with { TrayThread = 402 }));
        using var sequence = new MemoryStream();
        Frame.WriteReservation(sequence);
        prepared.Write(sequence, Pixels);
        Frame.Write(sequence, Pixels);
        var bytes = sequence.ToArray();
        var header = bytes.AsSpan(76, 76);
        Assert.AreEqual((ushort)4, ReadUInt16LittleEndian(header[4..]));
        Assert.AreEqual((ushort)3, ReadUInt16LittleEndian(header[6..]));
        Assert.AreEqual(Pixels.Length, ReadInt32LittleEndian(header[72..]));
        using var pipe = new FragmentedPipe(bytes);
        Assert.IsFalse(MenuFrame.ReadReservation(pipe).AwaitMenu);
        var decoded = MenuFrame.Read(pipe, out var first);
        Assert.AreEqual(prepared, decoded);
        Assert.IsTrue(decoded.AwaitMenu);
        CollectionAssert.AreEqual(Pixels, first);
        Assert.IsFalse(MenuFrame.Read(pipe, out var next).AwaitMenu);
        CollectionAssert.AreEqual(Pixels, next);
    }

    [TestMethod]
    public void Bug1464_ReservationNeverAcceptsPreparationEvenWithNoPixels()
    {
        var prepared = Frame with { AwaitMenu = true };
        using var output = new MemoryStream();
        Assert.ThrowsException<InvalidDataException>(() => prepared.WriteReservation(output));
        Assert.ThrowsException<InvalidDataException>(() => prepared.Write(output, []));
        Assert.AreEqual(0L, output.Length);
        prepared.Write(output, Pixels);
        foreach (int length in new[] { 0, Pixels.Length })
        {
            var bytes = output.ToArray();
            WriteInt32LittleEndian(bytes.AsSpan(72), length);
            using var input = new MemoryStream(bytes);
            Assert.ThrowsException<InvalidDataException>(() => MenuFrame.ReadReservation(input));
            Assert.AreEqual(76L, input.Position);
        }
    }

    [TestMethod]
    public void Bug1464_PreparedPixelsStillRequireACompleteAndValidImage() =>
        RequireValidImage(Frame with { AwaitMenu = true });

    [TestMethod]
    public void Bug1465_RefreshRequiresACompleteAndValidImage() =>
        RequireValidImage(Frame with { IsRefresh = true });

    private static void RequireValidImage(MenuFrame frame)
    {
        using var stream = new MemoryStream();
        frame.Write(stream, Pixels);
        var bytes = stream.ToArray();
        for (int size = 0; size < bytes.Length; size++)
        {
            using var partial = new MemoryStream(bytes, 0, size, writable: false);
            Assert.ThrowsException<EndOfStreamException>(() => MenuFrame.Read(partial, out _));
        }
        foreach (var (offset, value) in new (int, int)[]
        {
            (8, 0), (36, 0), (56, -3841), (72, 0), (72, -1), (72, int.MaxValue), (76, 1)
        })
        {
            var malformed = stream.ToArray();
            WriteInt32LittleEndian(malformed.AsSpan(offset), value);
            using var input = new MemoryStream(malformed);
            Assert.ThrowsException<InvalidDataException>(() => MenuFrame.Read(input, out _), $"offset={offset}");
        }
    }

    [TestMethod]
    public void Bug1465_AdjacentRefreshesReplaceOnlyTheirOwnPixels()
    {
        var prepared = Frame with { AwaitMenu = true };
        var refresh = Frame with { IsRefresh = true };
        var images = new[] { prepared, refresh, refresh, Frame };
        using var stream = new MemoryStream();
        Frame.WriteReservation(stream);
        for (int i = 0; i < images.Length; i++)
        {
            byte[] pixels = [.. Pixels];
            pixels[^2] = (byte)(40 + i);
            images[i].Write(stream, pixels);
        }
        var bytes = stream.ToArray();
        Assert.AreEqual(76 + images.Length * (76 + Pixels.Length), bytes.Length);
        using var pipe = new FragmentedPipe(bytes);
        var dock = MenuFrame.ReadReservation(pipe);
        Assert.IsFalse(dock.IsRefresh);
        for (int i = 0; i < images.Length; i++)
        {
            int offset = 76 + i * (76 + Pixels.Length);
            ushort kind = ReadUInt16LittleEndian(bytes.AsSpan(offset + 6));
            Assert.AreEqual(new ushort[] { 3, 4, 4, 2 }[i], kind);
            var image = MenuFrame.Read(pipe, out var received);
            Assert.AreEqual(images[i], image);
            Assert.IsTrue(dock.SamePlacement(image));
            Assert.AreEqual((byte)(40 + i), received[^2]);
        }
    }

    [TestMethod]
    public void Bug1465_RefreshCannotReserveOrPrepareAWindow()
    {
        var refresh = Frame with { IsRefresh = true };
        var ambiguous = refresh with { AwaitMenu = true };
        Assert.IsFalse(ambiguous.IsValid);
        using var stream = new MemoryStream();
        Assert.ThrowsException<InvalidDataException>(() => ambiguous.Write(stream, Pixels));
        Assert.ThrowsException<InvalidDataException>(() => refresh.WriteReservation(stream));
        Assert.ThrowsException<InvalidDataException>(() => refresh.Write(stream, []));
        Assert.ThrowsException<InvalidDataException>(() => refresh.Write(stream, [.. Pixels, 0]));
        Assert.AreEqual(0L, stream.Length);
        refresh.Write(stream, Pixels);
        foreach (int length in new[] { 0, Pixels.Length })
        {
            var bytes = stream.ToArray();
            WriteInt32LittleEndian(bytes.AsSpan(72), length);
            using var input = new MemoryStream(bytes);
            Assert.ThrowsException<InvalidDataException>(() => MenuFrame.ReadReservation(input));
            Assert.AreEqual(76L, input.Position);
        }
    }

    [TestMethod]
    public void Bug1465_RefreshCannotFollowEvenOnePixelOfPlacementDrift()
    {
        var initial = Frame with { AwaitMenu = true };
        var refresh = Frame with { IsRefresh = true };
        Assert.IsTrue(initial.SamePlacement(refresh));
        Assert.IsFalse(initial.SamePlacement(refresh with { Source = 110 }));
        Assert.IsFalse(initial.SamePlacement(refresh with { Dpi = 192 }));
        foreach (var changed in new[]
        {
            refresh with { TrayBounds = Frame.TrayBounds with { Left = -3841 } },
            refresh with { TrayBounds = Frame.TrayBounds with { Top = -85 } },
            refresh with { TrayBounds = Frame.TrayBounds with { Right = 1 } },
            refresh with { TrayBounds = Frame.TrayBounds with { Bottom = 1 } },
            refresh with { Paint = Frame.Paint with { Left = -3742 } },
            refresh with { Paint = Frame.Paint with { Top = -83 } },
            refresh with { Paint = Frame.Paint with { Right = -3738 } },
            refresh with { Paint = Frame.Paint with { Bottom = -79 } },
            refresh with { Paint = Box(-3740, -82, -3738, -80) }
        })
        {
            Assert.IsTrue(initial.SameDock(changed));
            Assert.IsFalse(initial.SamePlacement(changed));
        }
    }

    [TestMethod]
    public void Bug1465_RefreshGuardsBothSidesOfTheUploadWithoutChangingWindowState()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Classes/Services/Taskbar/MenuFrameSurface.cs");
        var code = File.ReadAllText(path).Split("internal bool Refresh(")[1].Split("private bool Upload(")[0];
        int upload = code.IndexOf("Upload(frame.Width, frame.Height, pixels)", StringComparison.Ordinal);
        Assert.IsTrue(upload > 0 && code[..upload].Contains("!IsAt(frame)") && code[upload..].Contains("IsAt(frame)"));
        foreach (string forbidden in new[] { "SetWindowPos(", "Show(", "Hide(", "Paint(", "CreateHidden(", "SendInput(" })
            Assert.IsFalse(code.Contains(forbidden), forbidden);
    }

    // No EOF after the last byte. A further read would block on the real owner pipe.
    private sealed class FragmentedPipe(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
        public override int Read(Span<byte> buffer)
        {
            int count = base.Read(buffer[..Math.Min(buffer.Length, 3)]);
            if (count == 0) Assert.Fail("Read past the end of one frame.");
            return count;
        }
    }
}
