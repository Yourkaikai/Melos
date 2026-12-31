using System.Runtime.InteropServices;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Audio;

namespace AFMediaBar.Classes.Services;

public sealed partial class AudioMonitorService
{
    // BUG-656. All routing and COM ownership stays on the capture pump. The completion callback
    // only flips a flag, so an unresponsive audio driver cannot block the WPF dispatcher.
    private const int SilentWindowMs = 2_000;
    private const int ProbeCooldownMs = 30_000;
    private readonly ApplicationVolumeService? _volumes;
    private ProcessActivation? _processProbe;
    private string? _processSource;
    private long _nextProcessProbe;

    /// <summary>默认输出持续无信号时，按当前播放器的唯一活动会话恢复采样。 / Recovers from a silent output using the selected player's unique active session.</summary>
    public AudioMonitorService(ApplicationVolumeService volumes) : this()
    {
        _volumes = volumes;
        // Taskbar windows share this service. Only the first request starts a
        // capture worker. Focus has its own lifecycle and the panel keeps the mix.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            _taskbarPlayer = CreatePlayerOnly(volumes);
    }

    private static bool IsCurrentPlayer(string source) =>
        MediaSessionService.Current?.CurrentSnapshot is { IsConnected: true, IsPlaying: true } current &&
        string.Equals(source, current.SourceId, StringComparison.OrdinalIgnoreCase);

    internal static bool ShouldProbeProcess(MediaSnapshot? current, long quietMs, bool supported, long now, long retryAt) =>
        supported && now >= retryAt && quietMs >= SilentWindowMs &&
        current is { IsConnected: true, IsPlaying: true, SourceId.Length: > 0 } &&
        CanFollowPlayer(current.SourceId);

    private void CheckSilentLoopback()
    {
        if (_disposed || _displaySuspended || _volumes is null || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)) return;
        long now = Environment.TickCount64;
        long quietMs = now - _lastPacketTick;
        if (_processSource is not null)
        {
            if (quietMs >= SilentWindowMs)
            {
                AppLogService.Current?.Info("Spectrum", "Player loopback silent, returning to default output");
                ReleaseCapture();
            }
            return;
        }

        if (_processProbe is { } probe)
        {
            bool current = IsCurrentPlayer(probe.Source);
            if (quietMs < SilentWindowMs || !current || now - probe.Started > 2500)
            {
                if (!current) _nextProcessProbe = 0;
                CancelProcessProbe();
                return;
            }
            if (!probe.Completed) return;
            _processProbe = null;
            try
            {
                if (!_volumes.TryFindPlayingProcess(probe.Source, out var currentPid))
                {
                    _nextProcessProbe = now + 125;
                    return;
                }
                if (currentPid != probe.ProcessId ||
                    _disposed || _displaySuspended || !IsCurrentPlayer(probe.Source)) return;
                var result = AdoptProcessLoopback(probe);
                AppLogService.Current?.Info("Spectrum", result == 0
                    ? "Default output silent, using player loopback"
                    : $"Player loopback unavailable (0x{result:X8}), keeping default output");
            }
            catch (Exception error)
            {
                AppLogService.Current?.Info("Spectrum", $"Player session expired (0x{error.HResult:X8})");
            }
            finally { probe.Dispose(); }
            return;
        }

        if (quietMs < SilentWindowMs || now < _nextProcessProbe) return;
        var snapshot = MediaSessionService.Current?.CurrentSnapshot;
        if (!ShouldProbeProcess(snapshot, quietMs, true, now, _nextProcessProbe)) return;
        _nextProcessProbe = now + ProbeCooldownMs;
        try
        {
            string source = snapshot!.SourceId;
            if (!_volumes.TryFindPlayingProcess(source, out uint pid))
            {
                _nextProcessProbe = now + 125;
                return;
            }
            if (pid != 0 && IsCurrentPlayer(source))
                _processProbe = ProcessActivation.Begin(source, pid);
        }
        catch (Exception error)
        {
            AppLogService.Current?.Info("Spectrum", $"Player loopback activation unavailable (0x{error.HResult:X8})");
        }
    }

    private void CancelProcessProbe()
    {
        _processProbe?.Dispose();
        _processProbe = null;
    }

    private unsafe int AdoptProcessLoopback(ProcessActivation probe)
    {
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        try
        {
            client = probe.GetClient();
            // The virtual process device has no endpoint mix format. Request stereo PCM and
            // let the audio engine resample. Keep polling on demand like the default stream.
            var format = new WaveFormatEx
            {
                FormatTag = WaveFormatPcm, Channels = 2, SamplesPerSecond = 44100,
                AverageBytesPerSecond = 176400, BlockAlign = 4, BitsPerSample = 16
            };
            const uint AutoConvertPcm = 0x80000000;
            var session = Guid.Empty;
            Marshal.ThrowExceptionForHR(client.Initialize(AudioClientShareMode.Shared,
                AudioClientStreamFlagsLoopback | AutoConvertPcm, 1_000_000, 0, (nint)(&format), ref session));
            var id = AudioCaptureClientId;
            Marshal.ThrowExceptionForHR(client.GetService(ref id, out var service));
            capture = (IAudioCaptureClient)service;
            Marshal.ThrowExceptionForHR(client.Start());

            // Do not discard the endpoint if activation, format negotiation or Start failed.
            ReleaseCapture();
            _audioClient = client;
            _captureClient = capture;
            client = null;
            capture = null;
            ReadMixFormat((nint)(&format));
            _processSource = probe.Source;
            _captureFailureCount = 0;
            _nextCaptureAttemptTick = 0;
            _lastArrivalTick = _lastPacketTick = Environment.TickCount64;
            _nextProcessProbe = 0;
            return 0;
        }
        catch (Exception error) { return error.HResult; }
        finally
        {
            ReleaseComObject(ref capture);
            ReleaseComObject(ref client);
        }
    }

    // mmdeviceapi.h and audioclientactivationparams.h. VT_BLOB data is copied during activation.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessParameters
    {
        internal uint Type, ProcessId, Mode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationVariant
    {
        internal ushort Type, Reserved1, Reserved2, Reserved3;
        internal uint Size;
        internal nint Data;
    }

    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivationCompleted
    {
        [PreserveSig] int ActivateCompleted(nint operation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivationOperation
    {
        [PreserveSig] int GetActivateResult(out int status, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ActivateAudioInterfaceAsync(string device, in Guid iid, in ActivationVariant parameters,
        IActivationCompleted completion, out IActivationOperation? operation);

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class ProcessActivation(string source, uint processId) : IActivationCompleted, IDisposable
    {
        private IActivationOperation? _operation;
        internal readonly string Source = source;
        internal readonly uint ProcessId = processId;
        internal readonly long Started = Environment.TickCount64;
        internal volatile bool Completed;

        internal static unsafe ProcessActivation Begin(string source, uint processId)
        {
            var request = new ProcessActivation(source, processId);
            var parameters = new ProcessParameters { Type = 1, ProcessId = processId, Mode = 0 };
            var blob = new ActivationVariant { Type = 65, Size = (uint)sizeof(ProcessParameters), Data = (nint)(&parameters) };
            int hr = ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", AudioClientId, blob, request, out request._operation);
            if (hr < 0)
            {
                request.Dispose();
                Marshal.ThrowExceptionForHR(hr);
            }
            return request;
        }

        public int ActivateCompleted(nint operation)
        {
            Completed = true;
            return 0;
        }

        internal IAudioClient GetClient()
        {
            Marshal.ThrowExceptionForHR(_operation!.GetActivateResult(out int hr, out var instance));
            if (hr >= 0 && instance is IAudioClient client) return client;
            ReleaseComObject(ref instance);
            Marshal.ThrowExceptionForHR(hr);
            throw new InvalidCastException();
        }

        public void Dispose() => ReleaseComObject(ref _operation);
    }
}
