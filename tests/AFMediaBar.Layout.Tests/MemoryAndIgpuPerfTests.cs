using System.Globalization;
using System.IO;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 针对内存工作集收敛与核显轻薄本低功耗静音治理的回归测试，覆盖 TaskbarWindow 初始紧凑尺寸、
/// TaskbarFullPanelWindow 零 GPU BlurEffect/DropShadowEffect、辅助浮层 15 秒空闲回收、
/// 黑胶封面 24 Hz 上限与核显轻薄本静音档位分级。
/// Regression tests for Working Set reduction and iGPU thin-and-light laptop quiet budgets covering compact
/// TaskbarWindow initial bounds, zero GPU BlurEffect/DropShadowEffect in TaskbarFullPanelWindow, 15-second
/// auxiliary surface idle reclaim, <=24 Hz vinyl spin cap, and fan-safe iGPU tier resolution.
/// </summary>
[TestClass]
public sealed class MemoryAndIgpuPerfTests
{
    [TestMethod]
    public void TaskbarWindowXaml_DeclaresCompactBoundedInitialSize_AvoidsCwUseDefaultSurface()
    {
        var xamlPath = Path.Combine(
            ResolveRepoRoot(),
            "src", "AFMediaBar", "Views", "Windows", "TaskbarWindow.xaml");
        var document = XDocument.Load(xamlPath);
        var root = document.Root;
        Assert.IsNotNull(root);

        var widthAttr = (string?)root.Attribute("Width");
        var heightAttr = (string?)root.Attribute("Height");
        Assert.IsFalse(string.IsNullOrWhiteSpace(widthAttr),
            "TaskbarWindow.xaml must declare an explicit initial Width to avoid CW_USEDEFAULT layered surface allocation.");
        Assert.IsFalse(string.IsNullOrWhiteSpace(heightAttr),
            "TaskbarWindow.xaml must declare an explicit initial Height to avoid CW_USEDEFAULT layered surface allocation.");

        Assert.IsTrue(double.TryParse(widthAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out double width),
            $"TaskbarWindow Width must be a finite number, got '{widthAttr}'.");
        Assert.IsTrue(double.TryParse(heightAttr, NumberStyles.Float, CultureInfo.InvariantCulture, out double height),
            $"TaskbarWindow Height must be a finite number, got '{heightAttr}'.");

        Assert.IsTrue(double.IsFinite(width) && width > 0 && width <= 480,
            $"TaskbarWindow initial Width should stay compact (<= 480 DIP), got {width}.");
        Assert.IsTrue(double.IsFinite(height) && height > 0 && height <= 80,
            $"TaskbarWindow initial Height should stay compact (<= 80 DIP), got {height}.");
    }

    [TestMethod]
    public void TaskbarFullPanelWindowXaml_ContainsZeroGpuBlurOrDropShadowEffects()
    {
        var xamlPath = Path.Combine(
            ResolveRepoRoot(),
            "src", "AFMediaBar", "Views", "Windows", "TaskbarFullPanelWindow.xaml");
        var rawXaml = File.ReadAllText(xamlPath);
        var document = XDocument.Load(xamlPath);

        Assert.IsFalse(rawXaml.Contains("<BlurEffect", StringComparison.Ordinal),
            "TaskbarFullPanelWindow.xaml must not allocate offscreen D3D9 BlurEffect ping-pong targets.");
        Assert.IsFalse(rawXaml.Contains("<DropShadowEffect", StringComparison.Ordinal),
            "TaskbarFullPanelWindow.xaml must not allocate GPU DropShadowEffect passes.");

        var effects = document.Descendants()
            .Where(e => e.Name.LocalName is "BlurEffect" or "DropShadowEffect")
            .ToList();
        Assert.AreEqual(0, effects.Count,
            $"Expected zero BlurEffect/DropShadowEffect elements in TaskbarFullPanelWindow.xaml, found {effects.Count}.");

        // Ensure PanoramicJacket and AudioFlyoutPopup structures remain intact.
        XNamespace xNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        Assert.IsTrue(
            document.Descendants().Any(e => string.Equals((string?)e.Attribute(xNs + "Key"), "PanoramicJacket", StringComparison.Ordinal)),
            "PanoramicJacket DataTemplate must remain defined.");
        Assert.IsTrue(
            document.Descendants().Any(e => string.Equals((string?)e.Attribute(xNs + "Name"), "AudioFlyoutPopup", StringComparison.Ordinal)),
            "AudioFlyoutPopup must remain defined.");
    }

    [TestMethod]
    public void MainWindow_AuxiliarySurfaceIdleTimeout_IsShortAndStartupAvoidsEagerFullPanelWarmup()
    {
        Assert.IsTrue(
            MainWindow.AuxiliarySurfaceIdleTimeout > TimeSpan.Zero &&
            MainWindow.AuxiliarySurfaceIdleTimeout <= TimeSpan.FromSeconds(20),
            $"AuxiliarySurfaceIdleTimeout should reclaim idle hidden flyouts within <= 20s, got {MainWindow.AuxiliarySurfaceIdleTimeout}.");

        var mainWindowSource = File.ReadAllText(Path.Combine(
            ResolveRepoRoot(),
            "src", "AFMediaBar", "Views", "Windows", "MainWindow.xaml.cs"));
        Assert.IsFalse(
            mainWindowSource.Contains("WarmPresentation(", StringComparison.Ordinal),
            "MainWindow startup must not eagerly construct and discard a temporary TaskbarFullPanelWindow.");
    }

    [TestMethod]
    public void TaskBarMediaControl_ResolveArtworkSpinCapHz_CapsCleanlyAtOrBelow24Hz()
    {
        int[] frameRateCeilings = [240, 165, 144, 120, 90, 60, 30, 15];
        foreach (int hz in frameRateCeilings)
        {
            int cap = TaskBarMediaControl.ResolveArtworkSpinCapHz(hz);
            Assert.IsTrue(cap is >= 15 and <= 24,
                $"Artwork spin cap for {hz} Hz ceiling must stay within [15, 24] Hz, got {cap} Hz.");
        }

        Assert.AreEqual(24, TaskBarMediaControl.ResolveArtworkSpinCapHz(240));
        Assert.AreEqual(24, TaskBarMediaControl.ResolveArtworkSpinCapHz(120));
        Assert.AreEqual(20, TaskBarMediaControl.ResolveArtworkSpinCapHz(60));
        Assert.AreEqual(15, TaskBarMediaControl.ResolveArtworkSpinCapHz(30));
    }

    [TestMethod]
    public void HardwarePerformanceTierPolicy_IgpuThinAndLightLaptops_ResolveQuietFanSafeBudget()
    {
        var acLocal = new PowerProfileSnapshot(IsOnBattery: false, IsBatterySaverActive: false, IsRemoteSession: false);

        HardwareCapabilitySnapshot[] igpuLaptops =
        [
            // HONOR MagicBook / Intel thin-and-light (16 GB RAM, 16T, Iris Xe 128 MiB VRAM)
            new("Intel(R) Iris(R) Xe Graphics", 128, 8_192, false, 16.0, 16, 2, true, false, 0x8086, true),
            // Core Ultra thin-and-light (16 GB RAM, 16T, Intel Arc integrated Graphics 128 MiB VRAM)
            new("Intel(R) Arc(TM) Graphics", 128, 8_192, false, 16.0, 16, 2, true, false, 0x8086, true),
            // Ryzen thin-and-light default 512 MiB UMA (16 GB RAM, 16T, AMD Radeon(TM) Graphics)
            new("AMD Radeon(TM) Graphics", 512, 7_680, false, 16.0, 16, 2, true, false, 0x1002, true),
            // Ryzen thin-and-light with 1024 MiB BIOS UMA (16 GB RAM, 16T, Radeon 780M)
            new("AMD Radeon 780M Graphics", 1_024, 7_168, false, 16.0, 16, 2, true, false, 0x1002, true),
            // Snapdragon X integrated Adreno (16 GB RAM, 12T, 128 MiB VRAM)
            new("Qualcomm(R) Adreno(TM) X1-85 GPU", 128, 8_192, false, 16.0, 12, 2, true, false, 0x4D4F, true)
        ];

        foreach (var laptop in igpuLaptops)
        {
            var tier = HardwarePerformanceTierPolicy.ResolveTier(laptop, acLocal, PerformanceTierPreference.Auto);
            Assert.AreEqual(HardwarePerformanceTier.Efficiency, tier,
                $"Expected iGPU laptop '{laptop.AdapterName}' ({laptop.DedicatedVramMiB} MiB VRAM) to resolve to Efficiency.");

            var budget = HardwarePerformanceTierPolicy.ResolveBudget(tier, laptop, acLocal);
            Assert.IsTrue(budget.MaxAnimationFrameRateHz <= 60,
                $"iGPU laptop '{laptop.AdapterName}' must stay <= 60 Hz, got {budget.MaxAnimationFrameRateHz} Hz.");
            Assert.IsFalse(budget.AllowAmbientOrbDrift,
                $"iGPU laptop '{laptop.AdapterName}' must disable continuous ambient orb drift.");
            Assert.AreEqual(0, budget.AmbientOrbTargetFps);
            Assert.IsFalse(budget.KeepLoopbackForAmbientGlow,
                $"iGPU laptop '{laptop.AdapterName}' must disable continuous WASAPI loopback for ambient glow.");
            Assert.IsFalse(budget.AllowBlueNoiseDither,
                $"iGPU laptop '{laptop.AdapterName}' must disable full-card PS 3.0 blue-noise dither.");
            Assert.IsFalse(budget.AllowCapsuleSurfaceReflection,
                $"iGPU laptop '{laptop.AdapterName}' must disable capsule surface glass reflection.");
            Assert.IsTrue(budget.ArtworkDecodePixelWidth <= 160);
            Assert.IsTrue(budget.MediaPollIntervalMultiplier >= 1.5);
        }

        // Discrete GPUs must not be misclassified as integrated GPUs.
        HardwareCapabilitySnapshot[] discreteGpus =
        [
            new("NVIDIA GeForce RTX 4070", 12_288, 16_384, false, 32.0, 16, 2, true, false, 0x10DE, true),
            new("AMD Radeon RX 7800 XT", 16_384, 16_384, false, 32.0, 16, 2, true, false, 0x1002, true),
            new("Intel(R) Arc(TM) A750 Graphics", 8_192, 16_384, false, 32.0, 16, 2, true, false, 0x8086, true)
        ];

        foreach (var dgpu in discreteGpus)
        {
            Assert.IsFalse(HardwarePerformanceTierPolicy.IsIntegratedOrLowVramGpu(dgpu),
                $"Discrete GPU '{dgpu.AdapterName}' must not be classified as iGPU.");
            Assert.AreEqual(
                HardwarePerformanceTier.High,
                HardwarePerformanceTierPolicy.ResolveTier(dgpu, acLocal, PerformanceTierPreference.Auto));
        }
    }

    private static string ResolveRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "AFMediaBar.slnx")))
                return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing src/AFMediaBar.slnx.");
    }
}
