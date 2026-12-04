using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 频谱低音量自动增益的测试。关键契约：响亮音乐增益恒 1（与升级前输出逐比特一致），
/// 安静音乐按峰值保持抬升且封顶，静音门控归零——三条路各有一个测试钉死。
/// Tests for the spectrum's low-volume auto gain. The key contract: loud music keeps a gain of exactly 1
/// (bit-for-bit the pre-feature output), quiet music lifts by the peak hold capped at the ceiling, and
/// silence gates to zero — one test pins each path.
/// </summary>
[TestClass]
public sealed class SpectrumAutoGainPolicyTests
{
    [TestMethod]
    public void LoudMusic_KeepsUnityGain()
    {
        Assert.AreEqual(1f, SpectrumAutoGainPolicy.ComputeGain(0.30f));
        Assert.AreEqual(1f, SpectrumAutoGainPolicy.ComputeGain(0.60f));
    }

    [TestMethod]
    public void QuietMusic_GainsUpToCeiling()
    {
        // 参考电平的一半 → 2 倍；极安静 → 封顶 8 倍。
        // Half the reference level → 2×; very quiet → capped at 8×.
        Assert.AreEqual(2f, SpectrumAutoGainPolicy.ComputeGain(0.14f), 0.01f);
        Assert.AreEqual(SpectrumAutoGainPolicy.MaxGain, SpectrumAutoGainPolicy.ComputeGain(0.01f));
    }

    [TestMethod]
    public void Silence_GatesToZero()
    {
        Assert.AreEqual(0f, SpectrumAutoGainPolicy.ComputeGain(0.003f));
        Assert.AreEqual(0f, SpectrumAutoGainPolicy.ComputeGain(0f));
        // 恰在门限上不算静音：放大到封顶而不是归零。
        // Exactly at the floor is not silence: amplified to the cap, not zeroed.
        Assert.AreEqual(SpectrumAutoGainPolicy.MaxGain, SpectrumAutoGainPolicy.ComputeGain(SpectrumAutoGainPolicy.SilenceFloor));
    }

    [TestMethod]
    public void PeakHold_RisesInstantlyDecaysSlowly()
    {
        // 响帧立即抬到新峰值；静帧按系数衰减而不是直接塌回。
        // A louder frame jumps straight to the new peak; a quieter frame decays by the coefficient.
        Assert.AreEqual(0.30f, SpectrumAutoGainPolicy.NextPeakHold(0.30f, 0.10f));
        Assert.AreEqual(0.30f * SpectrumAutoGainPolicy.PeakHoldDecayPerFrame,
            SpectrumAutoGainPolicy.NextPeakHold(0.02f, 0.30f), 1e-6f);
    }

    [TestMethod]
    public void QuietPassage_EarnsGainWithinAboutTwoSeconds()
    {
        // 场景：响音乐（0.30）切到安静段（0.03）。增益应在约 2 秒内达到有效抬升——
        // 峰值保持从 0.30 衰减到 0.075（4 倍增益）以内所需帧数 × 50ms 不超过 2s。
        // Scenario: loud music (0.30) drops to a quiet passage (0.03). The gain should reach a meaningful
        // lift within about two seconds — frames for the hold to decay from 0.30 to 0.075 (4× gain)
        // times 50 ms must not exceed 2 s.
        var hold = 0.30f;
        var frames = 0;
        while (hold > 0.075f && frames < 200)
        {
            hold = SpectrumAutoGainPolicy.NextPeakHold(0.03f, hold);
            frames++;
        }

        Assert.IsTrue(frames * 0.05 <= 2.0, $"took {frames} frames ({frames * 0.05:0.00}s)");
        Assert.IsTrue(SpectrumAutoGainPolicy.ComputeGain(hold) >= 3.5f);
    }
}

/// <summary>快速打开菜单条目规则。/ Quick-open menu entry rules.</summary>
[TestClass]
public sealed class QuickOpenMenuPolicyTests
{
    [TestMethod]
    public void Select_CapsAtMaximumAndKeepsOrder()
    {
        var entries = Enumerable.Range(0, 20)
            .Select(i => new QuickLaunchEntry($"id{i}", $"Entry {i}", QuickLaunchTargetKind.Executable, @"C:\x.exe"))
            .ToArray();
        var selected = QuickOpenMenuPolicy.Select(new QuickLaunchSettings(entries));

        Assert.AreEqual(QuickOpenMenuPolicy.MaximumItems, selected.Count);
        Assert.AreEqual("Entry 0", selected[0].DisplayName);
        Assert.AreEqual("Entry 11", selected[^1].DisplayName);
    }

    [TestMethod]
    public void Select_NullAndEmpty_AreSafe()
    {
        Assert.AreEqual(0, QuickOpenMenuPolicy.Select(new QuickLaunchSettings(null)).Count);
        Assert.AreEqual(0, QuickOpenMenuPolicy.Select(new QuickLaunchSettings([])).Count);
    }
}
