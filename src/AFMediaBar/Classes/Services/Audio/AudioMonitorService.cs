using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Settings;
using Windows.Media.Devices;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 通过 WASAPI 回环采集默认输出，并以复用缓冲区计算可变段数的 FFT 频谱。
/// Captures the default render loopback and computes a variable-count FFT spectrum with reused buffers.
/// </summary>
public sealed class AudioMonitorService : IDisposable, IMemoryPrunable
{
    private const int FftSize = 512;
    private const int MelodyFftSize = 2048;
    private const int SampleRingSize = 4096;
    private const int InitialCaptureRetryMilliseconds = 100;
    private const int SecondCaptureRetryMilliseconds = 500;
    private const int ThirdCaptureRetryMilliseconds = 1_000;
    private const int MaximumCaptureRetryMilliseconds = 3_000;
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

    private readonly float[] _sampleRing = new float[SampleRingSize];
    private readonly double[] _fftReal = new double[FftSize];
    private readonly double[] _fftImaginary = new double[FftSize];
    private readonly double[] _fftWindow = CreateFftWindow(FftSize);
    private readonly double[] _melodyFftReal = new double[MelodyFftSize];
    private readonly double[] _melodyFftImaginary = new double[MelodyFftSize];
    private readonly double[] _melodyFftWindow = CreateFftWindow(MelodyFftSize);
    // 频段边界只随柱数变化，因此按柱数缓存；采样线程每帧都要读它，不能每帧重新计算等比数列。
    // Band edges change only with the bar count, so they are cached per count: the sampling thread reads them every frame
    // and must not rebuild the geometric progression each time.
    private float[] _bandEdges = SpectrumBandPolicy.CreateBandEdges(SpectrumComponentSettings.DefaultBandCount);
    private int _bandEdgeCount = SpectrumComponentSettings.DefaultBandCount;
    private readonly float[] _kineticBandEdges = SpectrumBandPolicy.CreateBandEdges(12);
    private static readonly float[] MelodyBandEdges = PanelMelodyPolicy.CreateMelodyBandEdges(PanelMelodyPolicy.MelodyBandCount);
    private static readonly double[] MelodyBandTilts = CreateMelodyBandTilts(MelodyBandEdges);
    private static readonly FftPlan ShortFftPlan = CreateFftPlan(FftSize);
    private static readonly FftPlan MelodyFftPlan = CreateFftPlan(MelodyFftSize);
    private bool _shortFftReady;
    private bool _melodyFftReady;
    private int _consecutiveSilentFrames;
    private bool _isStreamSilent;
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
    private long _lastConsumerTick;
    private DispatcherTimer? _captureIdleTimer;
    private long _nextCaptureAttemptTick;
    private int _captureFailureCount;
    private int _defaultRenderDeviceChanged;
    private bool _watchingDefaultRenderDevice;
    // 低音量自动增益的峰值保持与单帧带峰值暂存（见 SpectrumAutoGainPolicy）。
    // Peak hold and per-frame band maxima scratch for the low-volume auto gain (see SpectrumAutoGainPolicy).
    private float _spectrumPeakHold;
    private float _kineticPeakHold;
    private float _melodyPeakHold;
    private double _melodyRmsSmooth;
    private long _melodyLastAgcTick;
    private float[] _bandMaxima = Array.Empty<float>();
    private float[] _kineticBandMaxima = new float[12];
    private readonly float[] _melodyBandMaxima = new float[PanelMelodyPolicy.MelodyBandCount];
    private bool _disposed;
    private bool _displaySuspended;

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

        if (_disposed || !EnsureCapture())
        {
            Array.Clear(bands, 0, count);
            return false;
        }

        try
        {
            DrainCapturePackets();
            if (_isStreamSilent ||
                _sampleCount < FftSize ||
                Environment.TickCount64 - _lastPacketTick > 180)
            {
                _spectrumPeakHold = 0f;
                Array.Clear(bands, 0, count);
                return true;
            }

            CalculateSpectrum(bands, count);
            return true;
        }
        catch
        {
            ReleaseCaptureAndScheduleRetry();
            Array.Clear(bands, 0, count);
            return false;
        }
    }

    public void ResetAfterEnvironmentChange()
    {
        if (_disposed)
        {
            return;
        }

        Interlocked.Exchange(ref _defaultRenderDeviceChanged, 0);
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
        rms = bass = 0;
        if (_disposed || !EnsureCapture()) return false;
        try
        {
            DrainCapturePackets();
            if (_isStreamSilent || _sampleCount < FftSize || Environment.TickCount64 - _lastPacketTick > 180)
                return true;
            MeasureMusicEnergy(out rms, out bass);
            return true;
        }
        catch
        {
            ReleaseCaptureAndScheduleRetry();
            return false;
        }
    }

    /// <summary>
    /// 从共享 WASAPI 回环缓冲区一次读取总响度与低/中/高频三段能量，供多频声光剧场使用。
    /// Reads overall RMS plus bass, mid, and treble band levels in one pass from the shared loopback buffer.
    /// </summary>
    public bool GetMusicBands(out MusicBandSample sample)
    {
        sample = default;
        if (_disposed || !EnsureCapture()) return false;
        try
        {
            DrainCapturePackets();
            if (_isStreamSilent || _sampleCount < FftSize || Environment.TickCount64 - _lastPacketTick > 180)
                return true;

            sample = MeasureMusicBands();
            return true;
        }
        catch
        {
            ReleaseCaptureAndScheduleRetry();
            return false;
        }
    }

    internal void MeasureMusicEnergy(out double rms, out double bass)
    {
        if (_sampleCount == 0)
        {
            rms = bass = 0;
            return;
        }
        // ~43 ms at 48 kHz: enough to follow a kick without introducing a beat-length delay.
        int count = Math.Min(_sampleCount, 2048);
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
        int count = Math.Min(_sampleCount, 2048);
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

        if (_disposed || !EnsureCapture())
        {
            bands[..count].Clear();
            return false;
        }

        try
        {
            DrainCapturePackets();
            if (_isStreamSilent || _sampleCount < FftSize || Environment.TickCount64 - _lastPacketTick > 180)
            {
                _kineticPeakHold = 0f;
                bands[..count].Clear();
                return true;
            }

            ComputeFftBands(bands[..count], count, _kineticBandEdges, ref _kineticBandMaxima, ref _kineticPeakHold);
            return true;
        }
        catch
        {
            ReleaseCaptureAndScheduleRetry();
            bands[..count].Clear();
            return false;
        }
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

        if (_disposed || !EnsureCapture())
        {
            bands[..count].Clear();
            return false;
        }

        try
        {
            DrainCapturePackets();
            if (_isStreamSilent || _sampleCount < MelodyFftSize || Environment.TickCount64 - _lastPacketTick > 180)
            {
                _melodyPeakHold = 0f;
                _melodyRmsSmooth = 0;
                bands[..count].Clear();
                return true;
            }

            ComputeMelodyFftBands(bands[..count]);
            return true;
        }
        catch
        {
            ReleaseCaptureAndScheduleRetry();
            bands[..count].Clear();
            return false;
        }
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
        if (!_disposed && _displaySuspended)
            ReleaseCapture();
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
        if (_watchingDefaultRenderDevice)
        {
            MediaDevice.DefaultAudioRenderDeviceChanged -= OnDefaultAudioRenderDeviceChanged;
        }
        ReleaseCapture();
        UnregisterEndpointNotificationClient();
        ReleaseComObject(ref _deviceEnumerator);
        GC.SuppressFinalize(this);
    }

    private void OnDefaultAudioRenderDeviceChanged(object? sender, DefaultAudioRenderDeviceChangedEventArgs args)
    {
        // Reopen on the sampling dispatcher, which owns the capture COM objects.
        if (args.Role is AudioDeviceRole.Default or AudioDeviceRole.Communications)
            Interlocked.Exchange(ref _defaultRenderDeviceChanged, 1);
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
            catch
            {
            }
        }

        _endpointNotificationClient = null;
    }

    private bool EnsureCapture()
    {
        if (_displaySuspended) return false;
        _lastConsumerTick = Environment.TickCount64;
        if (Volatile.Read(ref _defaultRenderDeviceChanged) != 0)
            ResetAfterEnvironmentChange();

        if (_captureClient is not null)
        {
            return true;
        }

        if (Environment.TickCount64 < _nextCaptureAttemptTick)
        {
            return false;
        }

        nint mixFormatPointer = nint.Zero;
        try
        {
            if (!_watchingDefaultRenderDevice)
            {
                MediaDevice.DefaultAudioRenderDeviceChanged += OnDefaultAudioRenderDeviceChanged;
                _watchingDefaultRenderDevice = true;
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
                catch
                {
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
            _lastPacketTick = Environment.TickCount64;
            _captureFailureCount = 0;
            _nextCaptureAttemptTick = 0;
            // All visualizers sample on this dispatcher. A quiet interval across
            // every consumer lets the shared WASAPI stream and its buffers go.
            if (_captureIdleTimer is null)
            {
                _captureIdleTimer = new DispatcherTimer(DispatcherPriority.Background)
                    { Interval = TimeSpan.FromMilliseconds(CaptureIdleMilliseconds) };
                _captureIdleTimer.Tick += ReleaseUnusedCapture;
            }
            _captureIdleTimer.Start();
            return true;
        }
        catch
        {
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
        _captureFailureCount = Math.Min(_captureFailureCount + 1, 4);
        var retryMilliseconds = _captureFailureCount switch
        {
            1 => InitialCaptureRetryMilliseconds,
            2 => SecondCaptureRetryMilliseconds,
            3 => ThirdCaptureRetryMilliseconds,
            _ => MaximumCaptureRetryMilliseconds
        };
        _nextCaptureAttemptTick = Environment.TickCount64 + retryMilliseconds;
    }

    private bool ReadMixFormat(nint formatPointer)
    {
        var format = Marshal.PtrToStructure<WaveFormatEx>(formatPointer);
        _sampleRate = checked((int)format.SamplesPerSecond);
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
        while (true)
        {
            Marshal.ThrowExceptionForHR(_captureClient!.GetNextPacketSize(out var frameCount));
            if (frameCount == 0)
                return;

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
                var frameCountInt = checked((int)frameCount);
                var packetSilent = (flags & AudioCaptureBufferFlagsSilent) != 0 || data == nint.Zero;
                if (packetSilent)
                {
                    if (_consecutiveSilentFrames < SampleRingSize)
                    {
                        var zerosToPush = Math.Min(frameCountInt, SampleRingSize - _consecutiveSilentFrames);
                        for (var frame = 0; frame < zerosToPush; frame++)
                        {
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

    private unsafe bool DecodeFrames(nint data, int frameCount)
    {
        const float DigitalSilenceEpsilon = 1e-5f;
        var hasAudibleSample = false;
        // GetBuffer owns this memory until the enclosing finally releases the packet.
        var packet = new ReadOnlySpan<byte>((void*)data, checked(frameCount * _blockAlign));
        if (_formatTag == WaveFormatIeeeFloat && _channelCount == 2 && _blockAlign == 2 * sizeof(float))
        {
            var stereo = MemoryMarshal.Cast<byte, float>(packet);
            var write = _sampleWriteIndex;
            for (int i = 0; i < stereo.Length; i += 2)
            {
                var mixed = Math.Clamp((stereo[i] + stereo[i + 1]) * 0.5f, -1f, 1f);
                if (MathF.Abs(mixed) > DigitalSilenceEpsilon)
                    hasAudibleSample = true;
                _sampleRing[write] = mixed;
                write = (write + 1) % SampleRingSize;
            }
            _sampleWriteIndex = write;
            _sampleCount = Math.Min(_sampleCount + frameCount, SampleRingSize);
            return hasAudibleSample;
        }

        var bytesPerSample = _bitsPerSample / 8;
        for (var frame = 0; frame < frameCount; frame++)
        {
            var frameOffset = frame * _blockAlign;
            var sum = 0f;
            for (var channel = 0; channel < _channelCount; channel++)
            {
                var offset = frameOffset + channel * bytesPerSample;
                sum += ReadSample(packet[offset..]);
            }

            var mono = Math.Clamp(sum / _channelCount, -1f, 1f);
            if (MathF.Abs(mono) > DigitalSilenceEpsilon)
                hasAudibleSample = true;
            PushSample(mono);
        }

        return hasAudibleSample;
    }

    private float ReadSample(ReadOnlySpan<byte> sample)
    {
        if (_formatTag == WaveFormatIeeeFloat)
        {
            return BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample));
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
        ComputeFftBands(bands.AsSpan(0, bandCount), bandCount, edges, ref _bandMaxima, ref _spectrumPeakHold);
    }

    private void ComputeFftBands(
        Span<float> bands,
        int bandCount,
        float[] edges,
        ref float[] bandMaxima,
        ref float peakHold)
    {
        // All windows read the same packet ring on the dispatcher. The kinetic wave and the
        // spectrum can share the transform while retaining their own band edges and AGC.
        if (!_shortFftReady)
        {
            var start = (_sampleWriteIndex - FftSize + SampleRingSize) % SampleRingSize;
            for (var index = 0; index < FftSize; index++)
            {
                _fftReal[index] = _sampleRing[(start + index) % SampleRingSize] * _fftWindow[index];
                _fftImaginary[index] = 0;
            }

            TransformFft();
            _shortFftReady = true;
        }
        var binWidth = _sampleRate / (double)FftSize;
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
        peakHold = SpectrumAutoGainPolicy.NextPeakHold(framePeak, peakHold);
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
    private float[] ResolveBandEdges(int bandCount)
    {
        if (bandCount == _bandEdgeCount)
            return _bandEdges;

        _bandEdges = SpectrumBandPolicy.CreateBandEdgesForCount(bandCount);
        _bandEdgeCount = bandCount;
        return _bandEdges;
    }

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
            int start = (_sampleWriteIndex - MelodyFftSize + SampleRingSize) % SampleRingSize;
            double sampleEnergySum = 0;
            for (int index = 0; index < MelodyFftSize; index++)
            {
                float rawSample = _sampleRing[(start + index) % SampleRingSize];
                if (!float.IsFinite(rawSample)) rawSample = 0;
                sampleEnergySum += rawSample * rawSample;
                _melodyFftReal[index] = rawSample * _melodyFftWindow[index];
                _melodyFftImaginary[index] = 0;
            }

            _melodyFrameRms = Math.Sqrt(sampleEnergySum / MelodyFftSize);
            _melodyFramePeak = 0f;

            if (_melodyFrameRms >= 0.00012)
            {
                TransformFftWithPlan(_melodyFftReal, _melodyFftImaginary, MelodyFftPlan);
                double binWidth = _sampleRate / (double)MelodyFftSize;
                int nyquistBin = MelodyFftSize / 2 - 1;
                double scale = 2.0 / MelodyFftSize;
                float computedPeak = 0f;

                for (int band = 0; band < count; band++)
                {
                    double lowHz = MelodyBandEdges[band];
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

    private void ReleaseUnusedCapture(object? sender, EventArgs e)
    {
        if (Environment.TickCount64 - _lastConsumerTick >= CaptureIdleMilliseconds)
            ReleaseCapture();
    }

    private void ReleaseCapture()
    {
        _captureIdleTimer?.Stop();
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
        _sampleWriteIndex = 0;
        _sampleCount = 0;
        _consecutiveSilentFrames = 0;
        _isStreamSilent = false;
        _shortFftReady = false;
        _melodyFftReady = false;
        _melodyFrameRms = 0;
        _melodyFramePeak = 0f;
        _spectrumPeakHold = 0f;
        _kineticPeakHold = 0f;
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
            Marshal.ReleaseComObject(value);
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

        public int OnDeviceAdded(string pwstrDeviceId) => 0;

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
