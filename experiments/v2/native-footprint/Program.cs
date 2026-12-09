using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]

internal static unsafe partial class Program
{
    private const string Shim = "MelosV2Native.dll";
    private const int InvalidArgument = unchecked((int)0x80070057);
    private const int Aborted = unchecked((int)0x80004004);

    [StructLayout(LayoutKind.Sequential)]
    private struct Media
    {
        internal uint Abi;
        internal int Status;
        internal uint Sessions, Current;
        internal int Playback;
        internal uint MetadataRead, TitlePresent, FixtureMatched, FixturePlaying, FixturePosition5s, FixtureDuration75s;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Capsule
    {
        internal uint Abi, OwnsHwnd, WithoutActivation, RoundedRegion, Painted, Pixel, Dpi, Clicks, Destroyed;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Color
    {
        internal uint Abi;
        internal int Status;
        internal uint ColrVersion, Cpal, Glyph, Layers, CoralPixels, TealPixels;
    }
    private struct CallbackState
    {
        internal uint ProcessId, ThreadId, Count, Last, RejectAt, Rejected, Failure;
    }

    [LibraryImport(Shim, EntryPoint = "melos_spike2_abi")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint Abi();

    [LibraryImport(Shim, EntryPoint = "melos_spike2_read_media")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReadMedia(Media* result, uint bytes, char* ownFixtureTitle);

    [LibraryImport(Shim, EntryPoint = "melos_spike2_capsule")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RunCapsule(
        Capsule* result, uint bytes, uint hasMedia,
        delegate* unmanaged[Cdecl]<void*, uint, uint, uint, int> sink, void* context);

    [LibraryImport(Shim, EntryPoint = "melos_spike2_colr")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CheckColor(Color* result, uint bytes, char* fixture);
    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    // Blittable stack state has exactly the lifetime of the synchronous C ABI call. No delegate marshalling,
    // retained pointers, asynchronous completions, or object/exception propagation across the native boundary.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnEvent(void* context, uint kind, uint pid, uint tid)
    {
        if (context == null) return -1;
        var s = (CallbackState*)context;
        try
        {
            if (kind != s->Last + 1 || pid != s->ProcessId || tid != s->ThreadId || GetCurrentThreadId() != tid)
            {
                s->Failure = 1;
                return -1;
            }
            s->Last = kind;
            s->Count++;
            if (kind == s->RejectAt)
            {
                s->Rejected = 1;
                return -1;
            }
            return 0;
        }
        catch
        {
            s->Failure = 1;
            return -1;
        }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }

    private static int Main(string[] args)
    {
        try
        {
            Check(OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64,
                "entry=Program.Main; runtime Windows x64");
            Check(!RuntimeFeature.IsDynamicCodeSupported && !RuntimeFeature.IsDynamicCodeCompiled,
                "dynamic code unsupported/uncompiled (NativeAOT runtime check)");
            Check(Abi() == 2 && sizeof(Media) == 44 && sizeof(Capsule) == 36, "C ABI 2 exact blittable struct bytes 44/36");

            Media movie = default;
            movie.Abi = 123;
            Check(ReadMedia(&movie, 1, null) == InvalidArgument && movie.Abi == 223,
                "malformed size fails before touching the caller's memory");
            Check(args.Length is 2 or 3, "synthetic font inputs and optional owned media-fixture label supplied");
            int hr;
            if (args.Length == 3)
            {
                fixed (char* title = args[2])
                    hr = ReadMedia(&movie, (uint)sizeof(Media), title);
            }
            else
                hr = ReadMedia(&movie, (uint)sizeof(Media), null);
            Console.WriteLine($"SDK GSMTC RequestAsync/GetSessions/GetCurrentSession: hr=0x{hr:X8} sessions={movie.Sessions} current={movie.Current} status={movie.Playback} props={movie.MetadataRead} nonemptyTitle={movie.TitlePresent}");
            Check(hr == 0 && movie.Status == 0 && movie.Abi == 1, "native Windows SDK GSMTC read actually succeeded");
            if (args.Length == 3)
            {
                Check(movie.Sessions > 0 && movie.FixtureMatched == 1 && movie.MetadataRead == 1 && movie.TitlePresent == 1
                    && movie.FixturePlaying == 1 && movie.FixturePosition5s == 1 && movie.FixtureDuration75s == 1,
                    "native reader found the exact separate synthetic media title, playing state, and stored 5s/75s timeline");
            }
            else if (movie.Sessions == 0) Console.WriteLine("GSMTC empty-state case: no player session; positive case runs separately.");

            var state = new CallbackState { ProcessId = (uint)Environment.ProcessId, ThreadId = GetCurrentThreadId() };
            Capsule shape = default;
            Check(RunCapsule(&shape, (uint)sizeof(Capsule), (movie.Current | movie.FixtureMatched), null, &state) == InvalidArgument,
                "missing callback is rejected");
            var launched = RunCapsule(&shape, (uint)sizeof(Capsule), (movie.Current | movie.FixtureMatched), &OnEvent, &state);
            Console.WriteLine($"Native capsule: hr=0x{launched:X8} ownHWND={shape.OwnsHwnd} noActivate={shape.WithoutActivation} roundRegion={shape.RoundedRegion} WM_PAINT={shape.Painted} ownDibPixels={shape.Pixel} dpi={shape.Dpi} syntheticClick={shape.Clicks} destroyed={shape.Destroyed}");
            Check(launched == 0 && shape.Abi == 2 && shape.OwnsHwnd == 1 && shape.WithoutActivation == 1
                && shape.RoundedRegion == 1 && shape.Painted > 0 && shape.Pixel == 1 && shape.Dpi > 0 && shape.Clicks == 1
                && shape.Destroyed == 1, "real own HWND renders, handles an isolated click, and destroys cleanly");
            Check(state.Count == 3 && state.Last == 3 && state.Failure == 0,
                "three ordered synchronous callbacks arrived on owning native/.NET thread");

            var cancelState = new CallbackState
            {
                ProcessId = (uint)Environment.ProcessId, ThreadId = GetCurrentThreadId(), RejectAt = 2
            };
            var canceled = RunCapsule(&shape, (uint)sizeof(Capsule), (movie.Current | movie.FixtureMatched), &OnEvent, &cancelState);
            Check(canceled == Aborted && shape.Destroyed == 1 && cancelState.Count == 2 && cancelState.Last == 2
                && cancelState.Rejected == 1 && cancelState.Failure == 0,
                "callback rejection stays inside the ABI and still destroys the HWND, no later callback");
            Check(args.Length >= 2 && sizeof(Color) == 32, "two private DirectWrite fixtures and matching 32-byte C ABI");
            Color pixels = default;
            int colorStatus;
            fixed (char* file = args[0])
                colorStatus = CheckColor(&pixels, (uint)sizeof(Color), file);
            Console.WriteLine($"DirectWrite COLR: hr=0x{colorStatus:X8} version={pixels.ColrVersion} cpal={pixels.Cpal} glyph={pixels.Glyph} layers={pixels.Layers} coralPixels={pixels.CoralPixels} tealPixels={pixels.TealPixels}");
            Check(colorStatus == 0 && pixels.Status == 0 && pixels.Abi == 1 && pixels.ColrVersion == 0
                && pixels.Cpal == 1 && pixels.Glyph != 0 && pixels.Layers == 2 && pixels.CoralPixels > 100
                && pixels.TealPixels > 100,
                "DirectWrite COLRv0/CPAL generated two translated layers and actually painted both colors offscreen");
            Color noColor = default;
            fixed (char* file = args[1])
                colorStatus = CheckColor(&noColor, (uint)sizeof(Color), file);
            Check(colorStatus == 1 && noColor.Status == 1 && noColor.ColrVersion == uint.MaxValue
                && noColor.Layers == 0 && noColor.CoralPixels == 0 && noColor.TealPixels == 0,
                "negative grayscale control without COLR cannot count as color rendering");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"FAIL {e.GetType().Name}: {e.Message}");
            return 1;
        }
    }
}
