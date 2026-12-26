using System.Diagnostics;
using AFMediaBar.Resources;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 硬件自适应三档性能分级策略、资源预算不变量、刷新率上限联动、设置持久化与实时探针的单元测试。
/// Unit tests for hardware-adaptive tier resolution, budget invariants, refresh-rate ceilings, settings persistence, and live probing.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class HardwarePerformanceTierTests
{
    private static readonly HardwareCapabilitySnapshot HighSpecDgpu = new(
        AdapterName: "NVIDIA GeForce RTX 4070",
        DedicatedVramMiB: 12_288,
        SharedSystemMemoryMiB: 16_384,
        IsSoftwareAdapter: false,
        TotalRamGiB: 32.0,
        LogicalCoreCount: 16,
        WpfRenderTier: 2,
        SupportsPixelShader3: true,
        IsSoftwareRendering: false,
        VendorId: 0x10DE,
        DxgiAvailable: true);

    private static readonly HardwareCapabilitySnapshot ModernIgpuLaptop = new(
        AdapterName: "Intel(R) Iris(R) Xe Graphics",
        DedicatedVramMiB: 128,
        SharedSystemMemoryMiB: 8_192,
        IsSoftwareAdapter: false,
        TotalRamGiB: 16.0,
        LogicalCoreCount: 12,
        WpfRenderTier: 2,
        SupportsPixelShader3: true,
        IsSoftwareRendering: false,
        VendorId: 0x8086,
        DxgiAvailable: true);

    private static readonly HardwareCapabilitySnapshot LowSpecIgpuLaptop = new(
        AdapterName: "Intel(R) UHD Graphics 620",
        DedicatedVramMiB: 128,
        SharedSystemMemoryMiB: 4_096,
        IsSoftwareAdapter: false,
        TotalRamGiB: 8.0,
        LogicalCoreCount: 4,
        WpfRenderTier: 2,
        SupportsPixelShader3: true,
        IsSoftwareRendering: false,
        VendorId: 0x8086,
        DxgiAvailable: true);

    private static readonly PowerProfileSnapshot AcLocal = new(
        IsOnBattery: false,
        IsBatterySaverActive: false,
        IsRemoteSession: false);

    [TestMethod]
    public void Bug571_HybridDisplayChangeUpdatesGraphicsAndRetainsUserChoice()
    {
        var laptop = HardwareCapabilityProbe.MergeGraphics(HighSpecDgpu,
            ("Intel(R) Iris(R) Xe Graphics", 128, 8192, false, 0x8086, true), (2, true, false));
        Assert.AreEqual(HighSpecDgpu.TotalRamGiB, laptop.TotalRamGiB);
        Assert.AreEqual(HighSpecDgpu.LogicalCoreCount, laptop.LogicalCoreCount);
        Assert.AreEqual(HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveEffectiveBudget(laptop, AcLocal, PerformanceTierPreference.Auto).Tier);
        var docked = HardwareCapabilityProbe.MergeGraphics(laptop,
            (HighSpecDgpu.AdapterName, 12288, 16384, false, 0x10DE, true), (2, true, false));
        Assert.AreEqual(HighSpecDgpu, docked);
        Assert.AreEqual(HardwarePerformanceTier.High,
            HardwarePerformanceTierPolicy.ResolveEffectiveBudget(docked, AcLocal, PerformanceTierPreference.Auto).Tier);
        foreach (var device in new[] { laptop, docked })
        {
            Assert.AreEqual(60, HardwarePerformanceTierPolicy.ResolveEffectiveBudget(device, AcLocal, PerformanceTierPreference.Efficiency).MaxAnimationFrameRateHz);
            Assert.AreEqual(30, HardwarePerformanceTierPolicy.ResolveEffectiveBudget(device, AcLocal, PerformanceTierPreference.Minimal).MaxAnimationFrameRateHz);
        }
    }

    [TestMethod]
    public void Bug571_DisconnectedDockKeepsDescriptionButHonorsSoftwareFallback()
    {
        var unavailable = (string.Empty, 0d, 0d, false, 0u, false);
        Assert.AreEqual(HighSpecDgpu, HardwareCapabilityProbe.MergeGraphics(HighSpecDgpu, unavailable, (2, true, false)));
        var fallback = HardwareCapabilityProbe.MergeGraphics(HighSpecDgpu, unavailable, (0, false, true));
        var budget = HardwarePerformanceTierPolicy.ResolveEffectiveBudget(fallback, AcLocal, PerformanceTierPreference.Auto);
        Assert.AreEqual(HardwarePerformanceTier.Minimal, budget.Tier);
        var forced = HardwarePerformanceTierPolicy.ResolveEffectiveBudget(fallback, AcLocal, PerformanceTierPreference.High);
        Assert.IsFalse(forced.AllowBlueNoiseDither);
        Assert.IsFalse(forced.AllowLiveSettingsScene);
    }

    [TestMethod]
    public void Bug571_AutoBatteryReducesAmbientWorkWithoutSlowingControls()
    {
        var battery = AcLocal with { IsOnBattery = true };
        var automatic = HardwarePerformanceTierPolicy.ResolveEffectiveBudget(HighSpecDgpu, battery, PerformanceTierPreference.Auto);
        var manual = HardwarePerformanceTierPolicy.ResolveEffectiveBudget(HighSpecDgpu, battery, PerformanceTierPreference.Balanced);
        Assert.AreEqual(HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.Balanced), manual);
        Assert.AreEqual(manual with { AmbientOrbTargetFps = 15, KeepLoopbackForAmbientGlow = false }, automatic);
        Assert.AreEqual(120, automatic.MaxAnimationFrameRateHz);
        Assert.AreEqual(HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.Efficiency),
            HardwarePerformanceTierPolicy.ResolveEffectiveBudget(ModernIgpuLaptop, battery, PerformanceTierPreference.Auto));
        Assert.AreEqual(HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.Efficiency),
            HardwarePerformanceTierPolicy.ResolveEffectiveBudget(HighSpecDgpu, battery with { IsBatterySaverActive = true }, PerformanceTierPreference.Auto));
    }

    [TestMethod]
    public void AutoTier_HighSpecDgpuOnAc_ResolvesHigh()
    {
        var tier = HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu, AcLocal, PerformanceTierPreference.Auto);
        Assert.AreEqual(HardwarePerformanceTier.High, tier);

        // Edge case: 16 GB machine with hardware-reserved memory reports ~15.4 GiB and 2 GB dGPU (~2048 MiB).
        var entryDgpu = HighSpecDgpu with { DedicatedVramMiB = 1536, TotalRamGiB = 15.0, LogicalCoreCount = 8 };
        Assert.AreEqual(
            HardwarePerformanceTier.High,
            HardwarePerformanceTierPolicy.ResolveTier(entryDgpu, AcLocal, PerformanceTierPreference.Auto));
    }

    [TestMethod]
    public void AutoTier_HighSpecLaptopOnBattery_DropsToBalanced()
    {
        var onBattery = new PowerProfileSnapshot(IsOnBattery: true, IsBatterySaverActive: false, IsRemoteSession: false);
        var tier = HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu, onBattery, PerformanceTierPreference.Auto);
        Assert.AreEqual(HardwarePerformanceTier.Balanced, tier);
    }

    [TestMethod]
    public void AutoTier_ModernIgpuLaptop_ResolvesEfficiency_AndModestDgpuResolvesBalanced()
    {
        // Thin-and-light iGPU laptops (DedicatedVramMiB < 1024, e.g. Intel Iris Xe 128 MiB) resolve to Efficiency (60 Hz,
        // no continuous ambient orb drift or ambient-only loopback) to avoid fan spin on both AC and battery.
        var tier = HardwarePerformanceTierPolicy.ResolveTier(ModernIgpuLaptop, AcLocal, PerformanceTierPreference.Auto);
        Assert.AreEqual(HardwarePerformanceTier.Efficiency, tier);

        var onBattery = new PowerProfileSnapshot(IsOnBattery: true, IsBatterySaverActive: false, IsRemoteSession: false);
        Assert.AreEqual(
            HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveTier(ModernIgpuLaptop, onBattery, PerformanceTierPreference.Auto));

        // Modest discrete GPUs (>= 1024 MiB dedicated VRAM, e.g. 2–4 GB dGPU with < 15 GiB RAM or < 8 cores) still auto-resolve to Balanced.
        var entryDgpuLowRam = HighSpecDgpu with
        {
            AdapterName = "NVIDIA GeForce MX450",
            DedicatedVramMiB = 2_048,
            TotalRamGiB = 8.0,
            LogicalCoreCount = 8
        };
        Assert.AreEqual(
            HardwarePerformanceTier.Balanced,
            HardwarePerformanceTierPolicy.ResolveTier(entryDgpuLowRam, AcLocal, PerformanceTierPreference.Auto));
    }

    [TestMethod]
    public void AutoTier_LowSpecIgpu_ResolvesEfficiency()
    {
        Assert.AreEqual(
            HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveTier(LowSpecIgpuLaptop, AcLocal, PerformanceTierPreference.Auto));

        // 8 GiB RAM + 8 cores + iGPU (<512 MiB VRAM) -> Efficiency
        var eightGigManyCoreIgpu = ModernIgpuLaptop with { TotalRamGiB = 8.0, LogicalCoreCount = 8 };
        Assert.AreEqual(
            HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveTier(eightGigManyCoreIgpu, AcLocal, PerformanceTierPreference.Auto));

        // 16 GiB RAM + 4 cores + iGPU (<512 MiB VRAM) -> Efficiency
        var quadCoreIgpu = ModernIgpuLaptop with { TotalRamGiB = 16.0, LogicalCoreCount = 4 };
        Assert.AreEqual(
            HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveTier(quadCoreIgpu, AcLocal, PerformanceTierPreference.Auto));
    }

    [TestMethod]
    public void AutoTier_LowRamOrDualCore_ResolvesMinimalEvenWithDedicatedVram()
    {
        var lowRam = HighSpecDgpu with { TotalRamGiB = 4.0 };
        var dualCore = HighSpecDgpu with { LogicalCoreCount = 2 };

        Assert.AreEqual(
            HardwarePerformanceTier.Minimal,
            HardwarePerformanceTierPolicy.ResolveTier(lowRam, AcLocal, PerformanceTierPreference.Auto));
        Assert.AreEqual(
            HardwarePerformanceTier.Minimal,
            HardwarePerformanceTierPolicy.ResolveTier(dualCore, AcLocal, PerformanceTierPreference.Auto));
    }

    [TestMethod]
    public void AutoTier_BatterySaverRdpAndSoftwarePaths_ResolveExpectedTiers()
    {
        var batterySaver = new PowerProfileSnapshot(IsOnBattery: true, IsBatterySaverActive: true, IsRemoteSession: false);
        var rdp = new PowerProfileSnapshot(IsOnBattery: false, IsBatterySaverActive: false, IsRemoteSession: true);

        Assert.AreEqual(
            HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu, batterySaver, PerformanceTierPreference.Auto));
        Assert.AreEqual(
            HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu, rdp, PerformanceTierPreference.Auto));
        Assert.AreEqual(
            HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu with { WpfRenderTier = 1 }, AcLocal, PerformanceTierPreference.Auto));
        Assert.AreEqual(
            HardwarePerformanceTier.Minimal,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu with { WpfRenderTier = 0 }, AcLocal, PerformanceTierPreference.Auto));
        Assert.AreEqual(
            HardwarePerformanceTier.Minimal,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu with { IsSoftwareRendering = true }, AcLocal, PerformanceTierPreference.Auto));
        Assert.AreEqual(
            HardwarePerformanceTier.Minimal,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu with { SupportsPixelShader3 = false }, AcLocal, PerformanceTierPreference.Auto));
        Assert.AreEqual(
            HardwarePerformanceTier.Minimal,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu with { IsSoftwareAdapter = true }, AcLocal, PerformanceTierPreference.Auto));
    }

    [TestMethod]
    public void ExplicitUserOverrides_HonorChoice_AndKeepSoftwareShaderSafetyGuard()
    {
        var swHw = LowSpecIgpuLaptop with { IsSoftwareRendering = true, SupportsPixelShader3 = false };
        var rdp = new PowerProfileSnapshot(false, false, IsRemoteSession: true);

        Assert.AreEqual(
            HardwarePerformanceTier.High,
            HardwarePerformanceTierPolicy.ResolveTier(swHw, rdp, PerformanceTierPreference.High));
        Assert.AreEqual(
            HardwarePerformanceTier.Balanced,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu, AcLocal, PerformanceTierPreference.Balanced));
        Assert.AreEqual(
            HardwarePerformanceTier.Efficiency,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu, AcLocal, PerformanceTierPreference.Efficiency));
        Assert.AreEqual(
            HardwarePerformanceTier.Minimal,
            HardwarePerformanceTierPolicy.ResolveTier(HighSpecDgpu, AcLocal, PerformanceTierPreference.Minimal));

        // Even if the user forces High on a software-rendered machine, hardware-only PS 3.0 shaders stay guarded off.
        var guardedHighBudget = HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.High, swHw, AcLocal);
        Assert.AreEqual(240, guardedHighBudget.MaxAnimationFrameRateHz);
        Assert.IsFalse(guardedHighBudget.AllowLiveSettingsScene, "Must keep hardware-only silk shader disabled under SW render.");
        Assert.IsFalse(guardedHighBudget.AllowBlueNoiseDither, "Must keep PS 3.0 dither disabled when PS 3.0 is unavailable.");
        Assert.IsFalse(guardedHighBudget.AllowTranslucentBackdrop, "Must fall back to solid backdrop under SW render.");
    }

    [TestMethod]
    public void Bug519_RimReflectionIsOptInOnlyOnEfficiency()
    {
        var defaults = TaskbarExperienceSettings.Default;
        Assert.IsFalse(defaults.CapsuleRimLightInEfficiency);
        Assert.IsTrue((defaults with { CapsuleRimLightInEfficiency = true }).Normalize().CapsuleRimLightInEfficiency);
        foreach (var tier in Enum.GetValues<HardwarePerformanceTier>())
        {
            var budget = HardwarePerformanceTierPolicy.ResolveBudget(tier);
            Assert.AreEqual(budget.AllowCapsuleSurfaceReflection, AFMediaBar.Components.CapsuleRimLight.AllowsSurfaceReflection(budget, false));
            Assert.AreEqual(tier != HardwarePerformanceTier.Minimal, AFMediaBar.Components.CapsuleRimLight.AllowsSurfaceReflection(budget, true));
            if (tier == HardwarePerformanceTier.Efficiency)
            {
                Assert.IsFalse(budget.KeepLoopbackForAmbientGlow);
                Assert.AreEqual(60, budget.MaxAnimationFrameRateHz);
            }
        }
    }

    [TestMethod]
    public void ResolveBudget_ConcreteInvariants_MatchTierContract()
    {
        var high = HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.High);
        var balanced = HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.Balanced);
        var efficiencyLocal = HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.Efficiency);
        var efficiencyRdp = HardwarePerformanceTierPolicy.ResolveBudget(
            HardwarePerformanceTier.Efficiency,
            isRemoteSession: true,
            isSoftwareRendering: false);
        var efficiencySw = HardwarePerformanceTierPolicy.ResolveBudget(
            HardwarePerformanceTier.Efficiency,
            isRemoteSession: false,
            isSoftwareRendering: true);

        // High
        Assert.AreEqual(240, high.MaxAnimationFrameRateHz);
        Assert.IsTrue(high.AllowAmbientOrbDrift);
        Assert.AreEqual(30, high.AmbientOrbTargetFps);
        Assert.IsTrue(high.AllowBlueNoiseDither);
        Assert.IsTrue(high.AllowCapsuleSurfaceReflection);
        Assert.IsTrue(high.AllowLiveSettingsScene);
        Assert.IsTrue(high.AllowTranslucentBackdrop);
        Assert.AreEqual(72, high.MelodyTargetFps);
        Assert.AreEqual(30, high.SpectrumMaxHz);
        Assert.IsTrue(high.KeepLoopbackForAmbientGlow);
        Assert.AreEqual(4_500, high.BackgroundSampleIntervalMs);
        Assert.AreEqual(256, high.ArtworkDecodePixelWidth);
        Assert.AreEqual(1.0, high.MediaPollIntervalMultiplier);
        Assert.AreEqual("high", high.FocusTierName);

        // Balanced
        Assert.AreEqual(120, balanced.MaxAnimationFrameRateHz);
        Assert.IsTrue(balanced.AllowAmbientOrbDrift);
        Assert.AreEqual(20, balanced.AmbientOrbTargetFps);
        Assert.IsTrue(balanced.AllowBlueNoiseDither);
        Assert.IsTrue(balanced.AllowCapsuleSurfaceReflection);
        Assert.IsFalse(balanced.AllowLiveSettingsScene);
        Assert.IsTrue(balanced.AllowTranslucentBackdrop);
        Assert.AreEqual(45, balanced.MelodyTargetFps);
        Assert.AreEqual(24, balanced.SpectrumMaxHz);
        Assert.IsTrue(balanced.KeepLoopbackForAmbientGlow);
        Assert.AreEqual(6_000, balanced.BackgroundSampleIntervalMs);
        Assert.AreEqual(256, balanced.ArtworkDecodePixelWidth);
        Assert.AreEqual(1.0, balanced.MediaPollIntervalMultiplier);
        Assert.AreEqual("balanced", balanced.FocusTierName);

        // Efficiency — always preserves smooth 60 Hz core animation floor
        Assert.AreEqual(60, efficiencyLocal.MaxAnimationFrameRateHz);
        Assert.IsFalse(efficiencyLocal.AllowAmbientOrbDrift);
        Assert.AreEqual(0, efficiencyLocal.AmbientOrbTargetFps);
        Assert.IsFalse(efficiencyLocal.AllowBlueNoiseDither);
        Assert.IsFalse(efficiencyLocal.AllowCapsuleSurfaceReflection);
        Assert.IsFalse(efficiencyLocal.AllowLiveSettingsScene);
        Assert.IsTrue(efficiencyLocal.AllowTranslucentBackdrop);
        Assert.IsFalse(efficiencyRdp.AllowTranslucentBackdrop);
        Assert.IsFalse(efficiencySw.AllowTranslucentBackdrop);
        Assert.AreEqual(30, efficiencyLocal.MelodyTargetFps);
        Assert.AreEqual(18, efficiencyLocal.SpectrumMaxHz);
        Assert.IsFalse(efficiencyLocal.KeepLoopbackForAmbientGlow);
        Assert.AreEqual(10_000, efficiencyLocal.BackgroundSampleIntervalMs);
        Assert.AreEqual(160, efficiencyLocal.ArtworkDecodePixelWidth);
        Assert.AreEqual(1.5, efficiencyLocal.MediaPollIntervalMultiplier);
        Assert.AreEqual("efficiency", efficiencyLocal.FocusTierName);
        Assert.IsTrue(efficiencyLocal.AllowContinuousMotion);

        // Minimal — 30 Hz ultra-light floor for low-spec PCs and background gaming
        var minimal = HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.Minimal);
        Assert.AreEqual(30, minimal.MaxAnimationFrameRateHz);
        Assert.IsFalse(minimal.AllowContinuousMotion);
        Assert.IsFalse(minimal.AllowAmbientOrbDrift);
        Assert.AreEqual(0, minimal.AmbientOrbTargetFps);
        Assert.IsFalse(minimal.AllowBlueNoiseDither);
        Assert.IsFalse(minimal.AllowCapsuleSurfaceReflection);
        Assert.IsFalse(minimal.AllowLiveSettingsScene);
        Assert.IsFalse(minimal.AllowTranslucentBackdrop);
        Assert.AreEqual(20, minimal.MelodyTargetFps);
        Assert.AreEqual(15, minimal.SpectrumMaxHz);
        Assert.IsFalse(minimal.KeepLoopbackForAmbientGlow);
        Assert.AreEqual(15_000, minimal.BackgroundSampleIntervalMs);
        Assert.AreEqual(128, minimal.ArtworkDecodePixelWidth);
        Assert.AreEqual(2.0, minimal.MediaPollIntervalMultiplier);
        Assert.AreEqual("minimal", minimal.FocusTierName);
    }

    [TestMethod]
    public void DisplayRefreshRatePolicy_RespectsTierCeiling()
    {
        Assert.AreEqual(240, DisplayRefreshRatePolicy.ResolveDesiredFrameRate([60, 240], 240));
        Assert.AreEqual(120, DisplayRefreshRatePolicy.ResolveDesiredFrameRate([60, 165], 120));
        Assert.AreEqual(60, DisplayRefreshRatePolicy.ResolveDesiredFrameRate([60, 165, 240], 60));
        Assert.AreEqual(30, DisplayRefreshRatePolicy.ResolveDesiredFrameRate([60, 165, 240], 30));
        Assert.AreEqual(30, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(144, 30), "Minimal 30 Hz tier must be allowed to drop below 60 Hz.");
        Assert.AreEqual(30, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(144, 15), "Ceiling must never drop below 30 Hz minimum floor.");
        Assert.AreEqual(30, DisplayRefreshRatePolicy.ResolveDesiredFrameRate(Array.Empty<int>(), 30));
    }

    [TestMethod]
    public void PerformanceModeSetting_PersistsRoundTripAndNormalizesCorruptValues()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var writer = new SettingsPersistenceService(directory))
            {
                writer.Initialize();
                Assert.AreEqual(PerformanceTierPreference.Auto, SettingsManager.Current.PerformanceMode);
                SettingsManager.SetPerformanceMode(PerformanceTierPreference.Efficiency);
                writer.Flush();
            }

            SettingsManager.ResetAll();
            Assert.AreEqual(PerformanceTierPreference.Auto, SettingsManager.Current.PerformanceMode);

            using (var reader = new SettingsPersistenceService(directory))
            {
                reader.Initialize();
                Assert.AreEqual(PerformanceTierPreference.Efficiency, SettingsManager.Current.PerformanceMode);
                StringAssert.Contains(File.ReadAllText(reader.SettingsPath), "\"Efficiency\"");
            }

            // Corrupt enum value must normalize cleanly back to Auto without quarantining the file.
            File.WriteAllText(
                Path.Combine(directory, "settings.json"),
                $"{{\"schemaVersion\":{SettingsPersistenceService.CurrentSchemaVersion},\"settings\":{{\"performanceMode\":\"nonexistent\"}}}}");
            using (var recovery = new SettingsPersistenceService(directory))
            {
                recovery.Initialize();
                Assert.AreEqual(PerformanceTierPreference.Auto, SettingsManager.Current.PerformanceMode);
            }
        }
        finally
        {
            SettingsManager.ResetAll();
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void HardwareCapabilityProbe_LiveProbe_IsFastAndSafe()
    {
        var sw = Stopwatch.StartNew();
        var hw = HardwareCapabilityProbe.Probe();
        var power = PowerStateMonitor.ReadCurrentPowerProfile();
        sw.Stop();

        Assert.IsTrue(hw.TotalRamGiB >= 1.0, $"Expected positive RAM GiB, got {hw.TotalRamGiB}.");
        Assert.IsTrue(hw.LogicalCoreCount >= 1, $"Expected positive logical cores, got {hw.LogicalCoreCount}.");
        Assert.IsTrue(sw.ElapsedMilliseconds < 2_000, $"One-shot probe should stay lightweight, took {sw.ElapsedMilliseconds} ms.");

        var resolvedTier = HardwarePerformanceTierPolicy.ResolveTier(hw, power, PerformanceTierPreference.Auto);
        var budget = HardwarePerformanceTierPolicy.ResolveBudget(resolvedTier, hw, power);
        // Minimal is a valid outcome on software-rendered or low-spec CI hosts.
        var expectedMaxAnimationFrameRateHz = resolvedTier switch
        {
            HardwarePerformanceTier.Minimal => 30,
            HardwarePerformanceTier.Efficiency => 60,
            HardwarePerformanceTier.Balanced => 120,
            HardwarePerformanceTier.High => 240,
            _ => throw new System.InvalidOperationException($"Unexpected hardware tier: {resolvedTier}.")
        };
        Assert.AreEqual(expectedMaxAnimationFrameRateHz, budget.MaxAnimationFrameRateHz,
            $"Auto resolved {resolvedTier}; WPF tier={hw.WpfRenderTier}, " +
            $"software rendering={hw.IsSoftwareRendering}, software adapter={hw.IsSoftwareAdapter}, " +
            $"PS3={hw.SupportsPixelShader3}, RAM={hw.TotalRamGiB:F2} GiB, cores={hw.LogicalCoreCount}, " +
            $"VRAM={hw.DedicatedVramMiB} MiB, battery={power.IsOnBattery}, " +
            $"battery saver={power.IsBatterySaverActive}, remote session={power.IsRemoteSession}.");

        var original = Translations.ActiveLanguage;
        try
        {
            foreach (var (language, vram, ram, cores, powerLabel) in new[]
            {
                (LocalizationLanguage.SimplifiedChinese, "显存 12 GB", "内存 32 GB", "16 线程", "节电模式"),
                (LocalizationLanguage.TraditionalChinese, "顯示記憶體 12 GB", "記憶體 32 GB", "16 執行緒", "省電模式"),
                (LocalizationLanguage.English, "12 GB VRAM", "32 GB RAM", "16 threads", "Battery Saver")
            })
            {
                Translations.SetActiveLanguage(language);
                var summary = HardwarePerformanceTierPolicy.FormatHardwareSummary(
                    HighSpecDgpu,
                    new PowerProfileSnapshot(IsOnBattery: true, IsBatterySaverActive: true, IsRemoteSession: false));
                foreach (var label in new[] { "RTX 4070", vram, ram, cores, powerLabel })
                    StringAssert.Contains(summary, label);
            }
        }
        finally { Translations.SetActiveLanguage(original); }
    }
}
