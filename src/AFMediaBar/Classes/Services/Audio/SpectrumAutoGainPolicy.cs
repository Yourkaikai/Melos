namespace AFMediaBar.Classes.Services;

/// <summary>
/// 频谱的低音量自动增益（AGC）：播放音量小时 FFT 幅值整体变小，恒定映射下柱子几乎贴地——
/// 用户看到的是"频谱坏了"。增益按**近期峰值**（峰值保持 + 缓慢衰减）而非单帧峰值计算，
/// 安静的音乐整体抬升、响度起伏不会被单帧鼓点带得乱跳；长期静音（噪声以下）直接门控归零，
/// 不把底噪放大成假舞蹈。
///
/// 全部为纯函数：服务每帧（约 50 ms）喂入"本帧峰值 + 上次保持峰值"，拿回增益后套在既有的
/// 对数映射前。响亮音乐（峰值 ≥ 参考电平）增益恒为 1，行为与升级前逐比特一致——这是刻意
/// 的兼容设计：正常音量下频谱观感不变，只有安静场景被救活。
///
/// Spectrum's low-volume automatic gain control: at low playback volume the FFT magnitudes shrink
/// wholesale and, under a fixed mapping, the bars hug the floor — which reads as "the spectrum is
/// broken". The gain is derived from the **recent peak** (peak-hold with slow decay) rather than the
/// single frame's peak, so quiet music lifts as a whole while loudness wobble is not jerked around by
/// one-frame drum hits; sustained silence below the noise floor gates straight to zero instead of
/// amplifying hiss into a fake dance.
///
/// Pure functions only: each frame (~50 ms) the service feeds in "this frame's peak + the held peak"
/// and applies the returned gain ahead of the existing logarithmic mapping. Loud music (peak at or
/// above the reference level) keeps a gain of exactly 1 and is bit-for-bit identical to the
/// pre-feature behaviour — deliberate compatibility: normal-volume rendering is unchanged and only
/// the quiet case is rescued.
/// </summary>
public static class SpectrumAutoGainPolicy
{
    /// <summary>
    /// 静音门限：峰值保持低于它视为"没有在出声"（底噪、独占暂停后的残响），增益取 0。
    /// 取值依据：主音量 5% 以下的典型输出在本 FFT 窗下的峰值远低于此，而真实播放（哪怕很轻）
    /// 稳定高于它数倍。
    /// The silence gate: a held peak below this counts as "nothing is playing" (noise floor, ring-out
    /// after an exclusive-mode pause) and the gain is 0. The value sits far above the typical output of
    /// sub-5%-volume playback through this FFT window and several times below any real, audible playback.
    /// </summary>
    public const float SilenceFloor = 0.004f;

    /// <summary>
    /// 增益上限：8 倍对应把约 12% 参考音量的音乐抬到正常观感；再往上放大的是噪声与量化台阶，
    /// 不是音乐。
    /// The gain ceiling: 8× lifts music at roughly 12% of the reference loudness to a normal look;
    /// beyond that what gets amplified is noise and quantization steps, not music.
    /// </summary>
    public const float MaxGain = 8f;

    /// <summary>参考峰值：达到它的近期峰值映射为满标度观感（与恒定映射下"正常音量"的峰值一致）。
    /// The reference peak: a held peak at this level renders at the full-scale look (the peak
    /// "normal volume" produces under the fixed mapping).</summary>
    public const float ReferencePeak = 0.28f;

    /// <summary>
    /// 峰值保持的单帧衰减系数（50 ms 帧）：约 0.6 s 半衰期——快到让安静段一两秒内获得增益、
    /// 慢到不会被低音鼓点的逐帧起伏带着抽动。
    /// The per-frame decay of the peak hold (50 ms frames): roughly a 0.6 s half-life — fast enough
    /// that a quiet passage earns its gain within a second or two, slow enough that frame-by-frame
    /// bass kicks do not make it twitch.
    /// </summary>
    public const float PeakHoldDecayPerFrame = 0.92f;
    private const double ReferenceFrameRate = 20;

    /// <summary>
    /// 更新峰值保持：响帧立即抬升（新峰值直达），静帧按衰减系数缓慢回落。
    /// Updates the peak hold: a louder frame raises it instantly (straight to the new peak), a quieter
    /// frame lets it decay slowly by the coefficient.
    /// </summary>
    public static float NextPeakHold(float framePeak, float previousPeakHold) =>
        NextPeakHold(framePeak, previousPeakHold, 1d / ReferenceFrameRate);

    internal static float NextPeakHold(float framePeak, float previousPeakHold, double elapsedSeconds)
    {
        var peak = float.IsFinite(framePeak) ? Math.Max(0, framePeak) : 0;
        if (!float.IsFinite(previousPeakHold) || peak >= previousPeakHold) return peak;
        return Math.Max(peak, previousPeakHold * (float)Math.Pow(PeakHoldDecayPerFrame, double.IsFinite(elapsedSeconds) ? Math.Max(0, elapsedSeconds) * ReferenceFrameRate : 0));
    }

    /// <summary>
    /// 由峰值保持计算本帧增益：静音门控为 0；响音乐恒 1；安静音乐按参考电平比例放大、封顶 8。
    /// Computes this frame's gain from the peak hold: gated to 0 in silence; exactly 1 for loud music;
    /// proportionally amplified (capped at 8) for quiet music.
    /// </summary>
    public static float ComputeGain(float peakHold) =>
        !float.IsFinite(peakHold) || peakHold < SilenceFloor ? 0f : Math.Clamp(ReferencePeak / peakHold, 1f, MaxGain);
}
