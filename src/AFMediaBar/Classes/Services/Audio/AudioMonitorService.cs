using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Settings;
using Windows.Media.Devices;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 通过 WASAPI 回环采集默认输出，并以复用缓冲区计算可变段数的 FFT 频谱。
/// Captures the default render loopback and computes a variable-count FFT spectrum with reused buffers.
/// </summary>
public sealed partial class AudioMonitorService : IDisposable, IMemoryPrunable
{
    private const int FftSize = 512;
    private const int MelodyFftSize = 2048;
    private int SampleRingSize => _sampleRing.Length;
    private const int InitialCaptureRetryMilliseconds = 100;
    private const int SecondCaptureRetryMilliseconds = 500;
    private const int ThirdCaptureRetryMilliseconds = 1_000;
    private const int MaximumCaptureRetryMilliseconds = 10_000;
    private const int CaptureIdleMilliseconds = 3_000;
    // audioclient.h / audiosessiontypes.h / mmreg.h：WASAPI 回环、隐藏会话标志、静音包和 WAVE 格式常量。
    // audioclient.h / audiosessiontypes.h / mmreg.h: WASAPI loopback, hidden-session flags, silent-buffer, and WAVE constants.
    internal const uint AudioClientStreamFlagsLoopback = 0x00020000;
    private const uint AudioClientSessionFlagsExpireWhenUnowned = 0x10000000;
    private const uint AudioClientSessionFlagsDisplayHide = 0x20000000;
    private const uint AudioClientSessionFlagsDisplayHideWhenExpired = 0x40000000;

    /// <summary>
    /// 组合回环采集与 CoreAudio 隐藏会话标志，避免系统音量合成器与 Wallpaper Engine 将本进程误判为正在发声的音频应用。
    /// Combines WASAPI loopback with CoreAudio hidden-session flags so Windows and Wallpaper Engine do not classify Melos as an active audio-playing app.
    /// </summary>
    internal const uint LoopbackHiddenSessionFlags =
        AudioClientStreamFlagsLoopback |
        AudioClientSessionFlagsExpireWhenUnowned |
        AudioClientSessionFlagsDisplayHide |
        AudioClientSessionFlagsDisplayHideWhenExpired;

    private const uint AudioCaptureBufferFlagsSilent = 0x00000002;
    private const ushort WaveFormatPcm = 0x0001;
    private const ushort WaveFormatIeeeFloat = 0x0003;
    private const ushort WaveFormatExtensibleTag = 0xFFFE;

    private static readonly Guid AudioClientId =
        new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    private static readonly Guid AudioCaptureClientId =
        new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    private static readonly Guid PcmSubFormat =
        new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid FloatSubFormat =
        new("00000003-0000-0010-8000-00AA00389B71");

    private float[] _sampleRing = new float[4096];
    // A single short FFT window. Keep the original mono samples for the light and melody meters.
    private float[] _spectrumChannels = [];
    private readonly double[] _fftReal = new double[FftSize];
    private readonly double[] _fftImaginary = new double[FftSize];
    private readonly double[] _fftWindow = CreateFftWindow(FftSize);
    private readonly double[] _melodyFftReal = new double[MelodyFftSize];
    private readonly double[] _melodyFftImaginary = new double[MelodyFftSize];
    private readonly double[] _melodyFftWindow = CreateFftWindow(MelodyFftSize);
    // 频段边界只随柱数变化，因此按柱数缓存；采样线程每帧都要读它，不能每帧重新计算等比数列。
    // Band edges change only with the bar count, so they are cached per count: the sampling thread reads them every frame
    // and must not rebuild the geometric progression each time.
    private readonly float[]?[] _edgesByCount = new float[SpectrumComponentSettings.MaximumBandCount + 1][];
    private readonly float[] _peakBySlot = new float[AudioCapturePump.Kinetic + 1];
    private readonly long[] _lastAgcBySlot = new long[AudioCapturePump.Kinetic + 1];
    private readonly float[] _kineticBandEdges = SpectrumBandPolicy.CreateBandEdges(12);
    private static readonly float[] MelodyBandEdges = PanelMelodyPolicy.CreateMelodyBandEdges(PanelMelodyPolicy.MelodyBandCount);
    private static readonly double[] MelodyBandTilts = CreateMelodyBandTilts(MelodyBandEdges);
    private static readonly FftPlan ShortFftPlan = CreateFftPlan(FftSize);
    private static readonly FftPlan MelodyFftPlan = CreateFftPlan(MelodyFftSize);
    private bool _shortFftReady;
    private bool _melodyFftReady;
    private int _consecutiveSilentFrames;
    private volatile bool _isStreamSilent;
    private long _lastDrainTick = long.MinValue;
    internal bool IsStreamSilent => _isStreamSilent;
    private double _melodyFrameRms;
    private float _melodyFramePeak;
    // 这些 COM 对象跨采样复用；切换设备或 Dispose 时必须按依赖逆序释放。
    // These COM objects span samples and must be released in reverse dependency order.
    private IMMDeviceEnumerator? _deviceEnumerator;
    private EndpointNotificationClient? _endpointNotificationClient;
    private IMMDevice? _device;
    private IAudioClient? _audioClient;
    private IAudioCaptureClient? _captureClient;
    private int _sampleWriteIndex;
    private int _sampleCount;
    private int _sampleRate;
    private int _channelCount;
    private int _blockAlign;
    private int _bitsPerSample;
    private ushort _formatTag;
    private long _lastPacketTick;
    private long _lastArrivalTick;
    private readonly AudioCapturePump _pump;
    private long _nextCaptureAttemptTick;
    private int _captureFailureCount;
    private int _defaultRenderDeviceChanged;
    private int _watchingDefaultRenderDevice;
    private readonly object _outputGate = new();
    private string? _defaultOutputId;
    private int _defaultOutputVersion;
    internal int DefaultOutputVersion => Volatile.Read(ref _defaultOutputVersion);
    internal (int Version, string? Id) DefaultOutput
    {
        get { lock (_outputGate) return (_defaultOutputVersion, _defaultOutputId); }
    }
    internal event Action? DefaultOutputChanged;
    // 低音量自动增益的峰值保持与单帧带峰值暂存（见 SpectrumAutoGainPolicy）。
    // Peak hold and per-frame band maxima scratch for the low-volume auto gain (see SpectrumAutoGainPolicy).
    private float _melodyPeakHold;
    private double _melodyRmsSmooth;
    private long _melodyLastAgcTick;
    private float[] _bandMaxima = Array.Empty<float>();
    private float[] _kineticBandMaxima = new float[12];
    private readonly float[] _melodyBandMaxima = new float[PanelMelodyPolicy.MelodyBandCount];
    private volatile bool _disposed;
    private volatile bool _displaySuspended;

    /// <summary>按需启动采集线程。/ Starts the capture thread on first demand.</summary>
    public AudioMonitorService() => _pump = new AudioCapturePump(Sample, ResetDevice, CaptureIdleMilliseconds);

    private bool Read(int slot, Span<float> bands, out MusicBandSample value)
    {
        if (!_disposed && !_displaySuspended)
            return _pump.Read(slot, bands, out value);
        bands.Clear();
        value = default;
        return false;
    }

    private void Sample(int slot, AudioCapturePump.Frame frame)
    {
        try
        {
            if (_disposed || _displaySuspended) return;
            if (_processSource is not null && !IsCurrentPlayer(_processSource))
            {
                ReleaseCapture();
                _nextProcessProbe = 0;
            }
            if (!EnsureCapture())
            {
                // An endpoint can refuse both loopback modes rather than deliver silent packets.
                if (_captureFailureCount > 0 && !_displaySuspended) CheckSilentLoopback();
                return;
            }
            DrainCapturePackets();
            CheckSilentLoopback();
            frame.Available = true;
            int minimum = slot == AudioCapturePump.Melody ? MelodyWindow(_sampleRate) * SpectrumStride(_sampleRate) :
                slot == AudioCapturePump.Kinetic || slot <= SpectrumComponentSettings.MaximumBandCount
                    ? FftSize * SpectrumStride(_sampleRate) : FftSize;
            if (_isStreamSilent || _sampleCount < minimum || Environment.TickCount64 - _lastPacketTick > 180)
            {
                Array.Clear(frame.Bands);
                if (slot == AudioCapturePump.Melody)
                {
                    _melodyPeakHold = 0;
                    _melodyRmsSmooth = 0;
                }
                else if (slot <= AudioCapturePump.Kinetic) _peakBySlot[slot] = 0;
                return;
            }

            switch (slot)
            {
                case AudioCapturePump.Energy:
                    MeasureMusicEnergy(out double rms, out double bass);
                    frame.Sample = new MusicBandSample(rms, bass, 0, 0);
                    break;
                case AudioCapturePump.Music:
                    frame.Sample = MeasureMusicBands();
                    break;
                case AudioCapturePump.Kinetic:
                    ComputeFftBands(frame.Bands.AsSpan(0, 12), 12, _kineticBandEdges,
                        ref _kineticBandMaxima, AudioCapturePump.Kinetic);
                    break;
                case AudioCapturePump.Melody:
                    ComputeMelodyFftBands(frame.Bands.AsSpan(0, PanelMelodyPolicy.MelodyBandCount));
                    break;
                default:
                    CalculateSpectrum(frame.Bands, slot);
                    break;
            }
        }
        catch (Exception ex)
        {
            ServiceFailureLog.Report("AudioMonitorService", ex);
            frame.Available = false;
            ReleaseCaptureAndScheduleRetry();
        }
    }

    /// <summary>
    /// 按请求的柱数填充频谱。缓冲区必须容得下全部请求的频段，因为调用方持有它并在两次采样之间复用。
    /// Fills the spectrum for the requested bar count. The buffer must hold every requested band, because the caller owns it
    /// and reuses it between samples.
    /// </summary>
    /// <param name="bands">接收归一化频段值的缓冲区（0–1）。/ Buffer receiving normalized band values, 0–1.</param>
    /// <param name="bandCount">本次要计算的频段数量；横向胶囊可以请求少于设置值的柱数。/ Number of bands to compute; the horizontal capsule can request fewer bands than the settings allow.</param>
    /// <returns>采集可用并已写入频段时为真；无采集或发生异常时为假。/ True when capture was available and the bands were written; false without capture or after a failure.</returns>
    public bool GetSpectrum(float[] bands, int bandCount)
    {
        var count = Math.Clamp(bandCount, 1, SpectrumComponentSettings.MaximumBandCount);
        if (bands.Length < count)
        {
            throw new ArgumentException($"At least {count} bands are required.", nameof(bands));
        }

        return Read(count, bands.AsSpan(0, count), out _);
    }

    public void ResetAfterEnvironmentChange()
    {
        if (_disposed)
        {
            return;
        }

        _taskbarPlayer?.ResetAfterEnvironmentChange();
        _pump.Reset();
    }

    private void ResetDevice()
    {
        Interlocked.Exchange(ref _defaultRenderDeviceChanged, 0);
        _nextProcessProbe = 0;
        ReleaseCapture();
        UnregisterEndpointNotificationClient();
        ReleaseComObject(ref _deviceEnumerator);
        _captureFailureCount = 0;
        _nextCaptureAttemptTick = 0;
    }

    /// <summary>Reads uncompressed RMS and bass energy from the shared output capture.
    /// Called on the same dispatcher as GetSpectrum; no additional device or capture is opened.</summary>
    public bool GetMusicEnergy(out double rms, out double bass)
    {
        bool available = Read(AudioCapturePump.Energy, [], out var value);
        rms = value.Rms;
        bass = value.Bass;
        return available;
    }

    /// <summary>
    /// 从共享 WASAPI 回环缓冲区一次读取总响度与低/中/高频三段能量，供多频声光剧场使用。
    /// Reads overall RMS plus bass, mid, and treble band levels in one pass from the shared loopback buffer.
    /// </summary>
    public bool GetMusicBands(out MusicBandSample sample)
    {
        return Read(AudioCapturePump.Music, [], out sample);
    }

    internal void MeasureMusicEnergy(out double rms, out double bass)
    {
        if (_sampleCount == 0)
        {
            rms = bass = 0;
            return;
        }
        // ~43 ms at 48 kHz: enough to follow a kick without introducing a beat-length delay.
        int count = Math.Min(_sampleCount, MelodyWindow(_sampleRate));
        int start = (_sampleWriteIndex - count + SampleRingSize) % SampleRingSize;
        double low = 0, sum = 0, lowSum = 0;
        double coefficient = 1 - Math.Exp(-2 * Math.PI * 180 / Math.Max(1, _sampleRate));
        for (int i = 0; i < count; i++)
        {
            double sample = _sampleRing[(start + i) % SampleRingSize];
            if (!double.IsFinite(sample)) sample = 0;
            low += coefficient * (sample - low);
            sum += sample * sample;
            lowSum += low * low;
        }
        rms = Math.Sqrt(sum / count);
        bass = Math.Sqrt(lowSum / count);
    }

    internal MusicBandSample MeasureMusicBands()
    {
        if (_sampleCount == 0) return default;
        int count = Math.Min(_sampleCount, MelodyWindow(_sampleRate));
        int start = (_sampleWriteIndex - count + SampleRingSize) % SampleRingSize;
        double sr = Math.Max(1, _sampleRate);
        double lowCoeff = 1 - Math.Exp(-2 * Math.PI * 165 / sr);
        double midLowCoeff = 1 - Math.Exp(-2 * Math.PI * 2400 / sr);
        double low = 0, midLow = 0;
        double sum = 0, bassSum = 0, midSum = 0, highSum = 0;

        for (int i = 0; i < count; i++)
        {
            double x = _sampleRing[(start + i) % SampleRingSize];
            if (!double.IsFinite(x)) x = 0;
            low += lowCoeff * (x - low);
            midLow += midLowCoeff * (x - midLow);
            double mid = midLow - low;
            double high = x - midLow;

            sum += x * x;
            bassSum += low * low;
            midSum += mid * mid;
            highSum += high * high;
        }

        return new MusicBandSample(
            Math.Sqrt(sum / count),
            Math.Sqrt(bassSum / count),
            Math.Sqrt(midSum / count),
            Math.Sqrt(highSum / count));
    }

    /// <summary>
    /// 计算多频声光剧场底部声波专用的 12 段对数频谱（独立 AGC 与边界，不干扰任务栏柱状频谱状态）。
    /// Computes the 12-band logarithmic FFT levels for the Kinetic Stage horizon wave without mutating GetSpectrum state.
    /// </summary>
    public bool GetKineticWaveBands(Span<float> bands)
    {
        const int count = 12;
        if (bands.Length < count)
        {
            throw new ArgumentException("At least 12 bands are required.", nameof(bands));
        }

        return Read(AudioCapturePump.Kinetic, bands[..count], out _);
    }

    /// <summary>
    /// 使用 2048 点高分辨 FFT 与子频点插值，计算无歌词旋律舞台专用的 32 段音乐频谱（58 Hz–11.5 kHz），
    /// 独立维护峰值保持与缓存，不干扰任务栏频谱或声光剧场状态。
    /// Computes 32 logarithmic musical FFT bands (58 Hz–11.5 kHz) using a 2048-point Hann FFT with sub-bin interpolation
    /// for the expanded panel's melody stage without mutating GetSpectrum or GetKineticWaveBands state.
    /// </summary>
    public bool GetMelodyBands(Span<float> bands)
    {
        const int count = PanelMelodyPolicy.MelodyBandCount;
        if (bands.Length < count)
        {
            throw new ArgumentException($"At least {count} melody bands are required.", nameof(bands));
        }

        return Read(AudioCapturePump.Melody, bands[..count], out _);
    }

    /// <summary>参与者名称，只用于诊断。/ Participant name, used for diagnostics only.</summary>
    public string PruneParticipantName => "audio-capture";

    /// <summary>
    /// 停掉 WASAPI 回环采集，把音频引擎、设备与两个 client 全部还给系统。空闲档位不动它：那时频谱组件可能仍然可见，
    /// 而采集只花一点 CPU、不占内存，真正值得停的是"屏幕已经关了"的情形。
    /// Stops the WASAPI loopback capture and gives the audio engine, the device, and both clients back to the system. The idle level leaves it
    /// alone, because the spectrum component may still be visible then and capture costs a little CPU rather than memory; what is really worth
    /// stopping is a display that is already off.
    ///
    /// 这里不"记住需要重建"：下一次 <see cref="GetSpectrum"/> 会通过 <see cref="EnsureCapture"/> 自己懒建，因此恢复无需额外预热。
    /// Nothing is remembered for later: the next <see cref="GetSpectrum"/> lazily recreates through <see cref="EnsureCapture"/>, so restoring needs
    /// no warm-up.
    /// </summary>
    /// <param name="level">目标档位。/ The target level.</param>
    public void Prune(MemoryPruneLevel level)
    {
        _displaySuspended = level >= MemoryPruneLevel.DisplayOff;
        _taskbarPlayer?.Prune(level);
        if (!_disposed && _displaySuspended)
            _pump.Reset();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // Stop 必须先于 COM 释放，否则音频引擎仍可能访问 capture client。
        // Stop before releasing COM so the audio engine no longer uses the capture client.
        _disposed = true;
        _taskbarPlayer?.Dispose();
        _pump.Dispose();
        StopWatchingDefaultRenderDevice();
        GC.SuppressFinalize(this);
    }

    // 任务栏和托盘在频谱关闭时也需要设备通知。只复用监听，不启动采集。
    // Observe the same endpoint when the spectrum is off, without opening a capture.
    internal void WatchDefaultRenderDevice()
    {
        // Never hold the UI-facing output lock across a system event subscription.
        if (_disposed || Interlocked.CompareExchange(ref _watchingDefaultRenderDevice, 1, 0) != 0) return;
        try
        {
            MediaDevice.DefaultAudioRenderDeviceChanged += OnDefaultAudioRenderDeviceChanged;
            Volatile.Write(ref _watchingDefaultRenderDevice, 2);
            if (_disposed) StopWatchingDefaultRenderDevice();
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _watchingDefaultRenderDevice, 0);
            ServiceFailureLog.Report("AudioMonitorService", exception);
        }
    }

    private void StopWatchingDefaultRenderDevice()
    {
        if (Interlocked.CompareExchange(ref _watchingDefaultRenderDevice, 0, 2) == 2)
            MediaDevice.DefaultAudioRenderDeviceChanged -= OnDefaultAudioRenderDeviceChanged;
    }

    internal void ReportDefaultOutput(string? deviceId, int? versionBeforeSwitch = null)
    {
        lock (_outputGate)
        {
            // 系统切走的通知可能还没到。若切换期间未收到事件，应用确认切回同一 ID 也属于一次新的切换。
            // A confirmed switch can return to the last reported ID before the intervening notification arrives.
            if (_defaultOutputVersion == 0 || versionBeforeSwitch == _defaultOutputVersion ||
                !string.Equals(deviceId, _defaultOutputId, StringComparison.OrdinalIgnoreCase))
            {
                _defaultOutputId = deviceId;
                Interlocked.Increment(ref _defaultOutputVersion);
            }
            else if (!versionBeforeSwitch.HasValue) return;
        }
        // WinRT may already have posted the change to a busy dispatcher. A local confirmation
        // also notifies synchronously, with the same version so each window resets at most once.
        DefaultOutputChanged?.Invoke();
    }

    private void OnDefaultAudioRenderDeviceChanged(object? sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        // Reopen on the sampling dispatcher, which owns the capture COM objects.
        if (args.Role is AudioDeviceRole.Default or AudioDeviceRole.Communications)
            Interlocked.Exchange(ref _defaultRenderDeviceChanged, 1);
        if (!_disposed && args.Role == AudioDeviceRole.Default)
            ReportDefaultOutput(args.Id);
    }

    private void NotifyMultimediaEndpointChanged()
    {
        if (!_disposed)
            Interlocked.Exchange(ref _defaultRenderDeviceChanged, 1);
    }

    private void UnregisterEndpointNotificationClient()
    {
        if (_endpointNotificationClient is not null && _deviceEnumerator is not null)
        {
            try
            {
                _ = _deviceEnumerator.UnregisterEndpointNotificationCallback(_endpointNotificationClient);
            }
            catch (Exception error)
            {
                ServiceFailureLog.Report(nameof(AudioMonitorService), error);
            }
        }

        _endpointNotificationClient = null;
    }

    private bool EnsureCapture()
    {
        if (_displaySuspended) return false;
        if (Volatile.Read(ref _defaultRenderDeviceChanged) != 0)
            ResetDevice();

        if (_captureClient is not null)
        {
            return true;
        }

        if (_processProbe is not null || Environment.TickCount64 < _nextCaptureAttemptTick)
        {
            return false;
        }

        nint mixFormatPointer = nint.Zero;
        try
        {
            WatchDefaultRenderDevice();
            if (_captureFailureCount != 0)
            {
                UnregisterEndpointNotificationClient();
                ReleaseComObject(ref _deviceEnumerator);
            }
            if (_deviceEnumerator is null)
            {
                _deviceEnumerator = (IMMDeviceEnumerator)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(
                        new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"),
                        throwOnError: true)!)!;
                try
                {
                    var sink = new EndpointNotificationClient(this);
                    if (_deviceEnumerator.RegisterEndpointNotificationCallback(sink) >= 0)
                    {
                        _endpointNotificationClient = sink;
                    }
                }
                catch (Exception error)
                {
                    ServiceFailureLog.Report(nameof(AudioMonitorService), error, operation: "RegisterEndpoint");
                }
            }

            if (_deviceEnumerator.GetDefaultAudioEndpoint(
                    EDataFlow.Render,
                    ERole.Multimedia,
                    out _device) < 0 ||
                _device is null)
            {
                return FailCaptureInitialization();
            }

            var audioClientId = AudioClientId;
            if (_device.Activate(
                    ref audioClientId,
                    ClsCtx.All,
                    nint.Zero,
                    out var clientObject) < 0 ||
                clientObject is not IAudioClient audioClient)
            {
                return FailCaptureInitialization();
            }

            _audioClient = audioClient;
            if (_audioClient.GetMixFormat(out mixFormatPointer) < 0 ||
                mixFormatPointer == nint.Zero ||
                !ReadMixFormat(mixFormatPointer))
            {
                return FailCaptureInitialization();
            }

            if (!TryInitializeLoopback(
                flags =>
                {
                    if (_audioClient is null)
                        return unchecked((int)0x80004005);

                    var sessionId = Guid.Empty;
                    return _audioClient.Initialize(
                        AudioClientShareMode.Shared,
                        flags,
                        1_000_000,
                        0,
                        mixFormatPointer,
                        ref sessionId);
                },
                onBeforeFallback: () =>
                {
                    // CoreAudio 规定同一个 IAudioClient 实例在 Initialize 失败后不可再次初始化，必须重新 Activate 新实例。
                    // CoreAudio requires a fresh IAudioClient instance after a failed Initialize call before retrying with fallback flags.
                    ReleaseComObject(ref _audioClient);
                    var retryAudioClientId = AudioClientId;
                    if (_device is not null &&
                        _device.Activate(ref retryAudioClientId, ClsCtx.All, nint.Zero, out var freshObject) >= 0 &&
                        freshObject is IAudioClient freshClient)
                    {
                        _audioClient = freshClient;
                    }
                }))
            {
                return FailCaptureInitialization();
            }

            var captureClientId = AudioCaptureClientId;
            if (_audioClient.GetService(ref captureClientId, out var captureObject) < 0 ||
                captureObject is not IAudioCaptureClient captureClient)
            {
                return FailCaptureInitialization();
            }

            _captureClient = captureClient;
            if (_audioClient.Start() < 0)
            {
                return FailCaptureInitialization();
            }

            _sampleWriteIndex = 0;
            _sampleCount = 0;
            _consecutiveSilentFrames = 0;
            _isStreamSilent = false;
            _lastDrainTick = long.MinValue;
            _lastPacketTick = Environment.TickCount64;
            _captureFailureCount = 0;
            _nextCaptureAttemptTick = 0;
            // All visualizers sample on this dispatcher. A quiet interval across
            // every consumer lets the shared WASAPI stream and its buffers go.
            return true;
        }
        catch (Exception error)
        {
            ServiceFailureLog.Report(nameof(AudioMonitorService), error);
            return FailCaptureInitialization();
        }
        finally
        {
            if (mixFormatPointer != nint.Zero)
            {
                Marshal.FreeCoTaskMem(mixFormatPointer);
            }
        }
    }

    /// <summary>
    /// 优先使用隐藏会话标志初始化 WASAPI 回环客户端；若特殊声卡驱动拒绝隐藏标志，立即回退到纯回环标志以保证采集兼容。
    /// Initializes WASAPI loopback with hidden-session flags first, falling back immediately to plain loopback if an exotic driver rejects them.
    /// </summary>
    internal static bool TryInitializeLoopback(Func<uint, int> initialize, Action? onBeforeFallback = null)
    {
        if (initialize(LoopbackHiddenSessionFlags) >= 0)
            return true;

        onBeforeFallback?.Invoke();
        return initialize(AudioClientStreamFlagsLoopback) >= 0;
    }

    private bool FailCaptureInitialization()
    {
        ReleaseCaptureAndScheduleRetry();
        return false;
    }

    private void ReleaseCaptureAndScheduleRetry()
    {
        ReleaseCapture();
        // Keep a live notification sink during backoff. Retire stale COM state before the next attempt.
        if (_captureFailureCount == 0) _lastPacketTick = Environment.TickCount64;
        _captureFailureCount = Math.Min(_captureFailureCount + 1, 9);
        _nextCaptureAttemptTick = Environment.TickCount64 + RetryDelay(_captureFailureCount);
        if (_captureFailureCount >= 4)
            ServiceFailureLog.Report(nameof(AudioMonitorService), operation: "Capture unavailable");
    }

    internal static int RetryDelay(int failures) => failures switch
    {
        <= 1 => InitialCaptureRetryMilliseconds,
        2 => SecondCaptureRetryMilliseconds,
        3 => ThirdCaptureRetryMilliseconds,
        _ => Math.Min(MaximumCaptureRetryMilliseconds, 3_000 << Math.Min(5, failures - 4))
    };

    private bool ReadMixFormat(nint formatPointer)
    {
        var format = Marshal.PtrToStructure<WaveFormatEx>(formatPointer);
        _sampleRate = checked((int)format.SamplesPerSecond);
        int capacity = 4096 * SpectrumStride(_sampleRate);
        if (_sampleRing.Length != capacity) _sampleRing = new float[capacity];
        _channelCount = format.Channels;
        _blockAlign = format.BlockAlign;
        _bitsPerSample = format.BitsPerSample;
        _formatTag = format.FormatTag;

        if (_formatTag == WaveFormatExtensibleTag && format.ExtraSize >= 22)
        {
            var extensible = Marshal.PtrToStructure<WaveFormatExtensible>(formatPointer);
            _formatTag = extensible.SubFormat == FloatSubFormat
                ? WaveFormatIeeeFloat
                : extensible.SubFormat == PcmSubFormat
                    ? WaveFormatPcm
                    : (ushort)0;
        }

        var supportedBits = _formatTag == WaveFormatIeeeFloat
            ? _bitsPerSample == 32
            : _formatTag == WaveFormatPcm && _bitsPerSample is 16 or 24 or 32;
        return _sampleRate > 0 && _channelCount is > 0 and <= 32 &&
            supportedBits && _blockAlign >= _channelCount * (_bitsPerSample / 8);
    }

    private void DrainCapturePackets()
    {
        // 同一个 1 ms 节拍内多个消费者（频谱 + 声光剧场 + 三段响度）共享一次 WASAPI 抽包，避免单帧 3 次 COM 往返。
        // Multiple consumers sampling in the same tick share one WASAPI packet drain instead of 3 redundant COM roundtrips.
        long nowTick = Environment.TickCount64;
        if (_lastDrainTick == nowTick)
            return;
        _lastDrainTick = nowTick;

        const int MaxDrainPacketsPerTick = 24;
        var drainedPackets = 0;
        while (drainedPackets < MaxDrainPacketsPerTick)
        {
            Marshal.ThrowExceptionForHR(_captureClient!.GetNextPacketSize(out var frameCount));
            if (frameCount == 0)
                return;
            drainedPackets++;

            Marshal.ThrowExceptionForHR(_captureClient.GetBuffer(
                    out var data,
                    out frameCount,
                    out var flags,
                    out _,
                    out _));
            if (frameCount == 0)
                return;

            try
            {
                _lastArrivalTick = Environment.TickCount64;
                var frameCountInt = checked((int)frameCount);
                var packetSilent = (flags & AudioCaptureBufferFlagsSilent) != 0 || data == nint.Zero;
                if (packetSilent)
                {
                    if (_consecutiveSilentFrames < SampleRingSize)
                    {
                        var zerosToPush = Math.Min(frameCountInt, SampleRingSize - _consecutiveSilentFrames);
                        for (var frame = 0; frame < zerosToPush; frame++)
                        {
                            if (_spectrumChannels.Length != 0)
                                _spectrumChannels.AsSpan(_sampleWriteIndex * _channelCount % _spectrumChannels.Length, _channelCount).Clear();
                            PushSample(0);
                        }

                        _shortFftReady = false;
                        _melodyFftReady = false;
                        _lastPacketTick = Environment.TickCount64;
                    }

                    _consecutiveSilentFrames = Math.Min(SampleRingSize, _consecutiveSilentFrames + frameCountInt);
                    if (_consecutiveSilentFrames >= SampleRingSize)
                    {
                        _isStreamSilent = true;
                    }
                }
                else
                {
                    var hasAudibleEnergy = DecodeFrames(data, frameCountInt);
                    _shortFftReady = false;
                    _melodyFftReady = false;
                    if (hasAudibleEnergy)
                    {
                        _consecutiveSilentFrames = 0;
                        _isStreamSilent = false;
                        _lastPacketTick = Environment.TickCount64;
                    }
                    else
                    {
                        if (_consecutiveSilentFrames < SampleRingSize)
                        {
                            _lastPacketTick = Environment.TickCount64;
                        }

                        _consecutiveSilentFrames = Math.Min(SampleRingSize, _consecutiveSilentFrames + frameCountInt);
                        if (_consecutiveSilentFrames >= SampleRingSize)
                        {
                            _isStreamSilent = true;
                        }
                    }
                }
            }
            finally
            {
                Marshal.ThrowExceptionForHR(_captureClient.ReleaseBuffer(frameCount));
            }
        }
    }

    /// <summary>
    /// 将交错排列的 IEEE Float 音频帧（兼容立体声与 5.1/7.1 游戏环绕声道）降混写入环形缓冲，
    /// 并在单包帧数超出环形容量时只解码尾部有效帧，避免游戏音频突发拖慢 UI 线程。
    /// Downmixes interleaved IEEE Float frames (stereo and 5.1/7.1 surround gaming audio) into the sample ring,
    /// slicing to the trailing ring capacity whenever a burst packet exceeds ring size.
    /// 可选短窗保留分声道采样，非有限值按静音处理。 / The optional short window keeps individual channels, using zero for invalid samples.
    /// </summary>
    internal static bool MixFloatInterleavedToRing(
        ReadOnlySpan<float> interleaved,
        int channelCount,
        float[] ring,
        ref int writeIndex,
        ref int sampleCount,
        float silenceEpsilon = 1e-5f,
        Span<float> spectrumChannels = default)
    {
        if (channelCount <= 0 || ring.Length == 0)
            return false;

        int totalFrames = interleaved.Length / channelCount;
        if (totalFrames <= 0)
            return false;

        int startFrame = totalFrames > ring.Length ? totalFrames - ring.Length : 0;
        int framesToDecode = totalFrames - startFrame;
        bool hasAudibleSample = false;
        bool invalid = false;
        int write = writeIndex;
        int ringSize = ring.Length;

        if (channelCount == 2)
        {
            int startIndex = startFrame * 2;
            int endIndex = startIndex + framesToDecode * 2;
            for (int i = startIndex; i < endIndex; i += 2)
            {
                float sum = interleaved[i] + interleaved[i + 1];
                if (!float.IsFinite(sum))
                {
                    invalid = true;
                    sum = FiniteSample(interleaved[i]) + FiniteSample(interleaved[i + 1]);
                }
                float mixed = Math.Clamp(sum * 0.5f, -1f, 1f);
                if (MathF.Abs(mixed) > silenceEpsilon)
                    hasAudibleSample = true;
                ring[write] = mixed;
                write = (write + 1) % ringSize;
            }
        }
        else
        {
            float invChannels = 1f / channelCount;
            int offset = startFrame * channelCount;
            for (int frame = 0; frame < framesToDecode; frame++)
            {
                float sum = 0f;
                for (int ch = 0; ch < channelCount; ch++)
                {
                    sum += interleaved[offset + ch];
                }
                if (!float.IsFinite(sum))
                {
                    invalid = true;
                    sum = 0;
                    for (int ch = 0; ch < channelCount; ch++)
                        sum += FiniteSample(interleaved[offset + ch]);
                }
                offset += channelCount;
                float mono = Math.Clamp(sum * invChannels, -1f, 1f);
                if (MathF.Abs(mono) > silenceEpsilon)
                    hasAudibleSample = true;
                ring[write] = mono;
                write = (write + 1) % ringSize;
            }
        }

        writeIndex = write;
        sampleCount = Math.Min(sampleCount + framesToDecode, ringSize);
        int capacity = spectrumChannels.Length / channelCount;
        if (capacity == 0) return hasAudibleSample;

        // Keep the short FFT tail aligned even when the packet exceeds either ring.
        int frames = Math.Min(framesToDecode, capacity);
        var tail = interleaved.Slice((totalFrames - frames) * channelCount, frames * channelCount);
        int start = (write + capacity - frames) % capacity * channelCount;
        int first = Math.Min(tail.Length, spectrumChannels.Length - start);
        tail[..first].CopyTo(spectrumChannels[start..]);
        tail[first..].CopyTo(spectrumChannels);
        if (invalid)
        {
            // A single NaN can invalidate every FFT bin and permanently poison the panel's light animation.
            // Only scrub the private copy. The capture packet belongs to the audio driver.
            for (int i = 0; i < spectrumChannels.Length; i++)
                spectrumChannels[i] = FiniteSample(spectrumChannels[i]);
        }
        if (hasAudibleSample) return true;
        foreach (float value in tail)
            if (float.IsFinite(value) && MathF.Abs(value) > silenceEpsilon) return true;
        return false;
    }

    private static float FiniteSample(float value) => float.IsFinite(value) ? value : 0f;

    private unsafe bool DecodeFrames(nint data, int frameCount)
    {
        const float DigitalSilenceEpsilon = 1e-5f;
        var hasAudibleSample = false;
        // GetBuffer owns this memory until the enclosing finally releases the packet.
        var packet = new ReadOnlySpan<byte>((void*)data, checked(frameCount * _blockAlign));
        int channelFrames = FftSize * SpectrumStride(_sampleRate);
        if (_channelCount > 1 && _spectrumChannels.Length != channelFrames * _channelCount)
            _spectrumChannels = new float[channelFrames * _channelCount];
        if (_formatTag == WaveFormatIeeeFloat && _blockAlign == _channelCount * sizeof(float))
        {
            var floatSamples = MemoryMarshal.Cast<byte, float>(packet);
            return MixFloatInterleavedToRing(
                floatSamples,
                _channelCount,
                _sampleRing,
                ref _sampleWriteIndex,
                ref _sampleCount,
                DigitalSilenceEpsilon,
                _spectrumChannels);
        }

        var startFrame = frameCount > SampleRingSize ? frameCount - SampleRingSize : 0;
        var bytesPerSample = _bitsPerSample / 8;
        for (var frame = startFrame; frame < frameCount; frame++)
        {
            var frameOffset = frame * _blockAlign;
            int channelStart = _sampleWriteIndex % channelFrames * _channelCount;
            var sum = 0f;
            for (var channel = 0; channel < _channelCount; channel++)
            {
                var offset = frameOffset + channel * bytesPerSample;
                float value = ReadSample(packet[offset..]);
                sum += value;
                if (_channelCount > 1) _spectrumChannels[channelStart + channel] = value;
                if (MathF.Abs(value) > DigitalSilenceEpsilon) hasAudibleSample = true;
            }

            PushSample(Math.Clamp(sum / _channelCount, -1f, 1f));
        }

        return hasAudibleSample;
    }

    private float ReadSample(ReadOnlySpan<byte> sample)
    {
        if (_formatTag == WaveFormatIeeeFloat)
        {
            return FiniteSample(BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample)));
        }

        return _bitsPerSample switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
            24 => ReadPcm24(sample) / 8388608f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f,
            _ => 0
        };
    }

    private static int ReadPcm24(ReadOnlySpan<byte> sample)
    {
        var value = sample[0] | sample[1] << 8 | sample[2] << 16;
        return (value & 0x00800000) != 0 ? value | unchecked((int)0xFF000000) : value;
    }

    private void PushSample(float sample)
    {
        _sampleRing[_sampleWriteIndex] = sample;
        _sampleWriteIndex = (_sampleWriteIndex + 1) % SampleRingSize;
        _sampleCount = Math.Min(_sampleCount + 1, SampleRingSize);
    }

    private void CalculateSpectrum(float[] bands, int bandCount)
    {
        var edges = ResolveBandEdges(bandCount);
        ComputeFftBands(bands.AsSpan(0, bandCount), bandCount, edges, ref _bandMaxima, bandCount);
    }

    // Recover only a near-null mix of much stronger opposing channels. Compare a whole FFT
    // window, not individual packets or samples, so the display is independent of packet sizes.
    private void RecoverCancelledSpectrum(double monoPower)
    {
        const double quiet = SpectrumAutoGainPolicy.SilenceFloor * 4;
        if (_spectrumChannels.Length == 0 || monoPower >= FftSize * quiet * quiet) return;

        Span<double> power = stackalloc double[_channelCount];
        power.Clear();
        for (int start = 0; start < _spectrumChannels.Length; start += _channelCount)
            for (int channel = 0; channel < _channelCount; channel++)
            {
                double sample = _spectrumChannels[start + channel];
                power[channel] += sample * sample;
            }

        int strongest = 0;
        for (int channel = 1; channel < power.Length; channel++)
            if (power[channel] > power[strongest]) strongest = channel;

        // A cancelling pair should read like the same pair in phase, also on 5.1 and 7.1 outputs.
        double pairScale = 2d / _channelCount;
        int frames = _spectrumChannels.Length / _channelCount;
        int stride = frames / FftSize;
        double pairRms = Math.Sqrt(power[strongest] / frames) * pairScale;
        double limit = Math.Min(quiet, pairRms / 8);
        double rms = Math.Sqrt(monoPower / FftSize);
        if (!(rms < limit)) return;

        // Fade continuously at both ends. Align polarity once for the window, never rectify samples.
        double t = 1 - rms / limit;
        double weight = t * t * (3 - 2 * t);
        int first = _sampleWriteIndex % frames;
        double ChannelAverage(int index)
        {
            double sum = 0;
            for (int j = 0; j < stride; ++j)
                sum += _spectrumChannels[(first + index * stride + j) % frames * _channelCount + strongest];
            return sum / stride;
        }
        double dot = 0;
        for (int i = 0; i < FftSize; i++)
            dot += _fftReal[i] * ChannelAverage(i);
        double scale = Math.CopySign(pairScale * weight, dot);
        for (int i = 0; i < FftSize; i++)
        {
            double sample = ChannelAverage(i);
            _fftReal[i] = _fftReal[i] * (1 - weight) + sample * scale * _fftWindow[i];
        }
    }

    private void ComputeFftBands(
        Span<float> bands,
        int bandCount,
        float[] edges,
        ref float[] bandMaxima,
        int slot)
    {
        // All windows read the same packet ring on the dispatcher. The kinetic wave and the
        // spectrum can share the transform while retaining their own band edges and AGC.
        var stride = SpectrumStride(_sampleRate);
        if (!_shortFftReady)
        {
            var start = (_sampleWriteIndex - FftSize * stride + SampleRingSize) % SampleRingSize;
            double monoPower = 0;
            for (var index = 0; index < FftSize; index++)
            {
                double sample = 0;
                for (var offset = 0; offset < stride; offset++)
                    sample += FiniteSample(_sampleRing[(start + index * stride + offset) % SampleRingSize]);
                sample /= stride;
                monoPower += sample * sample;
                _fftReal[index] = sample * _fftWindow[index];
                _fftImaginary[index] = 0;
            }

            RecoverCancelledSpectrum(monoPower);
            TransformFft();
            _shortFftReady = true;
        }
        var binWidth = _sampleRate / (double)(stride * FftSize);
        var nyquistBin = FftSize / 2 - 1;
        if (bandMaxima.Length < bandCount)
        {
            bandMaxima = new float[bandCount];
        }

        // 第一遍：各带取带内峰值，同时求本帧整体峰值供 AGC 更新峰值保持。
        // Pass 1: per-band maxima, plus the frame's overall peak to update the AGC peak hold.
        var framePeak = 0f;
        for (var band = 0; band < bandCount; band++)
        {
            if (edges[band] > nyquistBin * binWidth) { bandMaxima[band] = 0; continue; }
            var firstBin = Math.Clamp((int)Math.Ceiling(edges[band] / binWidth), 1, nyquistBin);
            var lastBin = Math.Clamp((int)Math.Floor(edges[band + 1] / binWidth), firstBin, nyquistBin);
            var maxSquared = 0d;
            for (var bin = firstBin; bin <= lastBin; bin++)
            {
                var squared = _fftReal[bin] * _fftReal[bin] + _fftImaginary[bin] * _fftImaginary[bin];
                maxSquared = Math.Max(maxSquared, squared);
            }

            var maximum = Math.Sqrt(maxSquared) * 2 / FftSize;
            bandMaxima[band] = (float)maximum;
            if (maximum > framePeak)
            {
                framePeak = (float)maximum;
            }
        }

        // 第二遍：增益套在对数映射前。响亮音乐增益恒 1（与升级前逐比特一致），安静音乐被
        // 峰值保持的增益抬起，长期静音被门控归零——判据全部在 SpectrumAutoGainPolicy。
        // Pass 2: the gain rides ahead of the logarithmic mapping. Loud music keeps a gain of exactly 1
        // (bit-for-bit the pre-feature output), quiet music is lifted by the peak-hold gain, and sustained
        // silence gates to zero — every verdict lives in SpectrumAutoGainPolicy.
        var now = Stopwatch.GetTimestamp();
        var dt = _lastAgcBySlot[slot] == 0 ? 0 : Stopwatch.GetElapsedTime(_lastAgcBySlot[slot], now).TotalSeconds;
        _lastAgcBySlot[slot] = now;
        var peakHold = _peakBySlot[slot] = SpectrumAutoGainPolicy.NextPeakHold(framePeak, _peakBySlot[slot], dt);
        var gain = SpectrumAutoGainPolicy.ComputeGain(peakHold);
        for (var band = 0; band < bandCount; band++)
        {
            bands[band] = gain <= 0
                ? 0
                : (float)Math.Clamp(
                    Math.Log10(1 + bandMaxima[band] * gain * 120) / Math.Log10(121),
                    0,
                    1);
        }
    }

    /// <summary>返回请求柱数对应的频段边界，柱数变化时重建缓存。 / Returns the band edges for the requested count, rebuilding the cache when the count changes.</summary>
    private float[] ResolveBandEdges(int bandCount) =>
        _edgesByCount[bandCount] ??= SpectrumBandPolicy.CreateBandEdgesForCount(bandCount);

    internal static int SpectrumStride(int sampleRate) => Math.Clamp(sampleRate / 44100, 1, 8);
    internal static int MelodyWindow(int sampleRate) => sampleRate <= 12000 ? 512 : sampleRate <= 24000 ? 1024 : MelodyFftSize;

    private void ComputeMelodyFftBands(Span<float> bands)
    {
        const int count = PanelMelodyPolicy.MelodyBandCount;

        long nowTick = Stopwatch.GetTimestamp();
        double dt = _melodyLastAgcTick > 0
            ? Math.Clamp((nowTick - _melodyLastAgcTick) / (double)Stopwatch.Frequency, 0.005, 0.25)
            : 0.016;
        _melodyLastAgcTick = nowTick;

        // 仅在收到新的 WASAPI 音频包时才执行 2048 点 FFT 与频段汇聚；同一包内重复采样直接复用频段结果。
        // Only run the 2048-point FFT and band accumulation when new WASAPI packets arrived; reuse results within the same packet.
        if (!_melodyFftReady)
        {
            int length = MelodyWindow(_sampleRate);
            int stride = SpectrumStride(_sampleRate);
            int start = (_sampleWriteIndex - length * stride + SampleRingSize) % SampleRingSize;
            double sampleEnergySum = 0;
            for (int index = 0; index < MelodyFftSize; index++)
            {
                float rawSample = 0;
                if (index < length)
                {
                    for (int offset = 0; offset < stride; ++offset)
                        rawSample += FiniteSample(_sampleRing[(start + index * stride + offset) % SampleRingSize]);
                    rawSample /= stride;
                }
                sampleEnergySum += rawSample * rawSample;
                _melodyFftReal[index] = index < length ? rawSample * _melodyFftWindow[index * (MelodyFftSize / length)] : 0;
                _melodyFftImaginary[index] = 0;
            }

            _melodyFrameRms = Math.Sqrt(sampleEnergySum / length);
            _melodyFramePeak = 0f;

            if (_melodyFrameRms >= 0.00012)
            {
                TransformFftWithPlan(_melodyFftReal, _melodyFftImaginary, MelodyFftPlan);
                double binWidth = _sampleRate / (double)(stride * MelodyFftSize);
                int nyquistBin = MelodyFftSize / 2 - 1;
                double scale = 2.0 / length;
                float computedPeak = 0f;

                for (int band = 0; band < count; band++)
                {
                    double lowHz = MelodyBandEdges[band];
                    if (lowHz > nyquistBin * binWidth) { _melodyBandMaxima[band] = 0; continue; }
                    double highHz = MelodyBandEdges[band + 1];
                    double lowPos = Math.Clamp(lowHz / binWidth, 1.0, nyquistBin);
                    double highPos = Math.Clamp(highHz / binWidth, lowPos, nyquistBin);

                    double magnitude;
                    int firstBin = (int)Math.Ceiling(lowPos);
                    int lastBin = (int)Math.Floor(highPos);
                    if (lastBin >= firstBin)
                    {
                        // 内层频点循环仅累加幅值平方与最大平方，将昂贵的 Math.Sqrt 提升至循环外。
                        // Accumulate squared magnitudes inside the bin loop and hoist Math.Sqrt outside.
                        double sumSq = 0;
                        double maxSq = 0;
                        int bins = lastBin - firstBin + 1;
                        for (int bin = firstBin; bin <= lastBin; bin++)
                        {
                            double re = _melodyFftReal[bin];
                            double im = _melodyFftImaginary[bin];
                            double sq = re * re + im * im;
                            sumSq += sq;
                            if (sq > maxSq) maxSq = sq;
                        }

                        // Favor peak slightly so wide high-frequency bands keep crisp harmonic sparkle
                        double peak = Math.Sqrt(maxSq) * scale;
                        double rms = Math.Sqrt(sumSq / bins) * scale;
                        magnitude = peak * 0.74 + rms * 0.26;
                    }
                    else
                    {
                        // Sub-bin linear interpolation for dense low-frequency musical bands
                        double centerPos = (lowPos + highPos) * 0.5;
                        int b0 = Math.Clamp((int)Math.Floor(centerPos), 1, nyquistBin);
                        int b1 = Math.Clamp(b0 + 1, 1, nyquistBin);
                        double frac = centerPos - b0;
                        double m0 = Math.Sqrt(_melodyFftReal[b0] * _melodyFftReal[b0] + _melodyFftImaginary[b0] * _melodyFftImaginary[b0]) * scale;
                        double m1 = Math.Sqrt(_melodyFftReal[b1] * _melodyFftReal[b1] + _melodyFftImaginary[b1] * _melodyFftImaginary[b1]) * scale;
                        magnitude = m0 + (m1 - m0) * frac;
                    }

                    // Perceptual pink-noise slope compensation (~ +2.5 dB/octave), precomputed once per band
                    float weighted = (float)(magnitude * MelodyBandTilts[band]);
                    _melodyBandMaxima[band] = weighted;
                    if (weighted > computedPeak)
                        computedPeak = weighted;
                }

                _melodyFramePeak = computedPeak;
            }

            _melodyFftReady = true;
        }

        // True digital silence gate based on frame RMS (~ -74 dBFS), resilient across very quiet desktop volume
        // while keeping sub-bass & upper harmonics balanced across 48 kHz and 96 kHz render devices.
        double frameRms = _melodyFrameRms;
        if (frameRms < 0.00012)
        {
            _melodyPeakHold *= (float)Math.Exp(-dt / 1.4);
            _melodyRmsSmooth *= Math.Exp(-dt / 1.4);
            if (_melodyPeakHold < 0.00005f) _melodyPeakHold = 0f;
            if (_melodyRmsSmooth < 0.00005) _melodyRmsSmooth = 0;
            bands[..count].Clear();
            return;
        }

        float framePeak = _melodyFramePeak;

        // Frame-rate-independent slow AGC (fast attack ~65ms, calm 2.8s release -> zero pumping on slow piano rests)
        double attackAlpha = 1.0 - Math.Exp(-dt / 0.065);
        double releaseDecay = Math.Exp(-dt / 2.8);
        _melodyPeakHold = framePeak > _melodyPeakHold
            ? (float)(_melodyPeakHold + (framePeak - _melodyPeakHold) * attackAlpha)
            : (float)(_melodyPeakHold * releaseDecay);
        double effectiveCeiling = Math.Max(_melodyPeakHold, 0.00028);

        // Preserve musical macro-dynamics (quiet solo passages stay gentler than full choruses) while supporting low desktop volume
        double rmsAlpha = frameRms > _melodyRmsSmooth
            ? 1.0 - Math.Exp(-dt / 0.14)
            : 1.0 - Math.Exp(-dt / 3.2);
        _melodyRmsSmooth += (frameRms - _melodyRmsSmooth) * rmsAlpha;
        double macroDynamics = 0.66 + 0.34 * Math.Pow(Math.Clamp(frameRms / Math.Max(_melodyRmsSmooth * 1.30, 0.00075), 0.0, 1.0), 0.55);

        // Smooth ramp-in just above true silence (0.00012 -> 0.00090) prevents abrupt gating on gentle fade-ins/outs
        double presence = Math.Clamp((frameRms - 0.00012) / 0.00078, 0.0, 1.0);
        presence = (0.28 * presence + 0.72 * Math.Sqrt(presence)) * macroDynamics;

        // Log-domain compression with a soft 6% perceptual floor knee (keeps treble alive without harsh linear floor subtraction)
        const double logScale = 8.5;
        double logNorm = Math.Log10(1.0 + logScale);
        for (int band = 0; band < count; band++)
        {
            double normalized = Math.Clamp(_melodyBandMaxima[band] / effectiveCeiling, 0.0, 1.25);
            double dbCompressed = Math.Log10(1.0 + normalized * logScale) / logNorm;
            double relieved = Math.Clamp((dbCompressed - 0.06) / 0.94, 0.0, 1.0);
            bands[band] = (float)Math.Clamp(relieved * presence, 0.0, 1.0);
        }
    }

    private void TransformFft() => TransformFftWithPlan(_fftReal, _fftImaginary, ShortFftPlan);

    private sealed record FftPlan(int Size, int[] BitReversal, double[] CosTable, double[] SinTable);

    private static FftPlan CreateFftPlan(int size)
    {
        var bitReversal = new int[size];
        var target = 0;
        for (var source = 1; source < size; source++)
        {
            var bit = size >> 1;
            while ((target & bit) != 0)
            {
                target ^= bit;
                bit >>= 1;
            }

            target ^= bit;
            bitReversal[source] = target;
        }

        var cosTable = new double[size - 1];
        var sinTable = new double[size - 1];
        for (var length = 2; length <= size; length <<= 1)
        {
            var halfLength = length >> 1;
            var baseOffset = halfLength - 1;
            var scale = -2 * Math.PI / length;
            for (var index = 0; index < halfLength; index++)
            {
                var angle = scale * index;
                cosTable[baseOffset + index] = Math.Cos(angle);
                sinTable[baseOffset + index] = Math.Sin(angle);
            }
        }

        return new FftPlan(size, bitReversal, cosTable, sinTable);
    }

    private static void TransformFftWithPlan(double[] real, double[] imaginary, FftPlan plan)
    {
        var size = plan.Size;
        var bitReversal = plan.BitReversal;
        var cosTable = plan.CosTable;
        var sinTable = plan.SinTable;

        for (var source = 1; source < size; source++)
        {
            var target = bitReversal[source];
            if (source < target)
            {
                (real[source], real[target]) = (real[target], real[source]);
                (imaginary[source], imaginary[target]) = (imaginary[target], imaginary[source]);
            }
        }

        for (var length = 2; length <= size; length <<= 1)
        {
            var halfLength = length >> 1;
            var twiddleBase = halfLength - 1;
            for (var offset = 0; offset < size; offset += length)
            {
                for (var index = 0; index < halfLength; index++)
                {
                    var rotationReal = cosTable[twiddleBase + index];
                    var rotationImaginary = sinTable[twiddleBase + index];
                    var evenIndex = offset + index;
                    var oddIndex = evenIndex + halfLength;
                    var oddReal = real[oddIndex] * rotationReal -
                        imaginary[oddIndex] * rotationImaginary;
                    var oddImaginary = real[oddIndex] * rotationImaginary +
                        imaginary[oddIndex] * rotationReal;
                    var evenReal = real[evenIndex];
                    var evenImaginary = imaginary[evenIndex];
                    real[evenIndex] = evenReal + oddReal;
                    imaginary[evenIndex] = evenImaginary + oddImaginary;
                    real[oddIndex] = evenReal - oddReal;
                    imaginary[oddIndex] = evenImaginary - oddImaginary;
                }
            }
        }
    }

    private void ReleaseCapture()
    {
        CancelProcessProbe();
        _processSource = null;
        if (_audioClient is not null)
        {
            try
            {
                _audioClient.Stop();
            }
            catch
            {
                // 切换设备时端点可能已消失。 / The endpoint may vanish during device changes.
            }
        }

        ReleaseComObject(ref _captureClient);
        ReleaseComObject(ref _audioClient);
        ReleaseComObject(ref _device);
        _spectrumChannels = [];
        _sampleWriteIndex = 0;
        _sampleCount = 0;
        _consecutiveSilentFrames = 0;
        _isStreamSilent = false;
        _lastDrainTick = long.MinValue;
        _shortFftReady = false;
        _melodyFftReady = false;
        _melodyFrameRms = 0;
        _melodyFramePeak = 0f;
        Array.Clear(_peakBySlot);
        Array.Clear(_lastAgcBySlot);
        _melodyPeakHold = 0f;
        _melodyRmsSmooth = 0;
        _melodyLastAgcTick = 0;
    }

    private static double[] CreateMelodyBandTilts(float[] edges)
    {
        int count = PanelMelodyPolicy.MelodyBandCount;
        var tilts = new double[count];
        for (int band = 0; band < count; band++)
        {
            double centerHz = Math.Sqrt(edges[band] * (double)edges[band + 1]);
            tilts[band] = Math.Clamp(Math.Pow(centerHz / 220.0, 0.42), 0.72, 4.6);
        }

        return tilts;
    }

    private static double[] CreateFftWindow(int size)
    {
        var window = new double[size];
        for (var index = 0; index < size; index++)
        {
            window[index] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * index / (size - 1));
        }

        return window;
    }

    private static void ReleaseComObject<T>(ref T? value)
        where T : class
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            try { Marshal.ReleaseComObject(value); }
            catch (InvalidComObjectException) { }
        }

        value = null;
    }

    private enum EDataFlow
    {
        Render,
        Capture,
        All
    }

    private enum ERole
    {
        Console,
        Multimedia,
        Communications
    }

    private enum AudioClientShareMode
    {
        Shared,
        Exclusive
    }

    [Flags]
    private enum ClsCtx
    {
        InprocServer = 0x1,
        InprocHandler = 0x2,
        LocalServer = 0x4,
        All = InprocServer | InprocHandler | LocalServer
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        internal ushort FormatTag;
        internal ushort Channels;
        internal uint SamplesPerSecond;
        internal uint AverageBytesPerSecond;
        internal ushort BlockAlign;
        internal ushort BitsPerSample;
        internal ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatExtensible
    {
        internal WaveFormatEx Format;
        internal ushort ValidBitsPerSample;
        internal uint ChannelMask;
        internal Guid SubFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        internal Guid FormatId;
        internal int PropertyId;
    }

    private sealed class EndpointNotificationClient(AudioMonitorService owner) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string deviceId, int newState)
        {
            owner.NotifyMultimediaEndpointChanged();
            return 0;
        }

        public int OnDeviceAdded(string pwstrDeviceId)
        {
            owner.NotifyMultimediaEndpointChanged();
            return 0;
        }

        public int OnDeviceRemoved(string deviceId)
        {
            owner.NotifyMultimediaEndpointChanged();
            return 0;
        }

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
        {
            if (flow == EDataFlow.Render && role is ERole.Console or ERole.Multimedia)
            {
                owner.NotifyMultimediaEndpointChanged();
            }

            return 0;
        }

        public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) => 0;
    }

    [ComImport]
    [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
    }

    // COM 声明来自 Windows Core Audio SDK；顺序和封送类型必须与 ABI 一致。
    // COM declarations mirror the Core Audio SDK; method order and marshaling are ABI-sensitive.
    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, int stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback([MarshalAs(UnmanagedType.Interface)] IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback([MarshalAs(UnmanagedType.Interface)] IMMNotificationClient client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(
            ref Guid interfaceId,
            ClsCtx classContext,
            nint activationParameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
        [PreserveSig] int OpenPropertyStore(int accessMode, out nint properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(
            AudioClientShareMode shareMode,
            uint streamFlags,
            long bufferDuration,
            long periodicity,
            nint format,
            ref Guid audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint bufferFrameCount);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint paddingFrameCount);
        [PreserveSig] int IsFormatSupported(AudioClientShareMode shareMode, nint format, out nint closestMatch);
        [PreserveSig] int GetMixFormat(out nint deviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(nint eventHandle);
        [PreserveSig] int GetService(
            ref Guid interfaceId,
            [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(
            out nint data,
            out uint frameCount,
            out uint flags,
            out ulong devicePosition,
            out ulong performanceCounterPosition);
        [PreserveSig] int ReleaseBuffer(uint frameCount);
        [PreserveSig] int GetNextPacketSize(out uint frameCount);
    }
}
