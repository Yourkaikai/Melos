using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class MotionPolicyTests
{
    [TestMethod]
    public void AppearanceReportsTheEffectiveConstraintAndOffersBothSettingsInAllLanguages()
    {
        var cases = new[]
        {
            (MotionPolicy.ResolveLimit(false, true, true, 0, false), MotionMode.Instant, "Instant"),
            (MotionPolicy.ResolveLimit(true, true, true, 0, false), MotionMode.Reduced, "HighContrast"),
            (MotionPolicy.ResolveLimit(true, false, true, 0, false), MotionMode.Reduced, "Software"),
            (MotionPolicy.ResolveLimit(true, false, false, 0, false), MotionMode.Reduced, "NoAcceleration"),
            (MotionPolicy.ResolveLimit(true, false, false, 2, false), MotionMode.Reduced, "AutoMinimal"),
            (MotionPolicy.ResolveLimit(true, false, false, 1,
                HardwarePerformanceTierPolicy.ResolveBudget(HardwarePerformanceTier.Efficiency).AllowContinuousMotion),
                MotionMode.Full, "Full")
        };
        Assert.AreEqual("Appearance.Motion.Detail.Reduced",
            AppearanceViewModel.MotionDetailKey(MotionPolicy.Limit.Minimal, PerformanceTierPreference.Minimal));
        foreach (var language in new[] { LocalizationLanguage.SimplifiedChinese, LocalizationLanguage.TraditionalChinese, LocalizationLanguage.English })
        {
            var entries = SettingsSearchIndex.Build(language);
            foreach (var target in new[] { "About.PerformanceMode.Title", "About.SoftwareRendering.Title" })
                Assert.IsTrue(entries.Any(entry => entry.TargetKey == target));
            foreach (var (limit, mode, suffix) in cases)
            {
                Assert.AreEqual(mode, MotionPolicy.Resolve(limit).Mode);
                string key = AppearanceViewModel.MotionDetailKey(limit, PerformanceTierPreference.Auto);
                Assert.AreEqual("Appearance.Motion.Detail." + suffix, key);
                Assert.AreNotEqual(key, Translations.Get(key, language));
            }
        }
    }

    [TestMethod]
    public void Resolve_DisabledClientAnimations_IsInstant()
    {
        var profile = MotionPolicy.Resolve(clientAreaAnimation: false, highContrast: false, lowPerformance: false);

        Assert.AreEqual(MotionMode.Instant, profile.Mode);
        Assert.IsFalse(profile.UseTransitions);
        Assert.IsFalse(profile.UseDecorativeEffects);
        Assert.IsFalse(profile.UseContinuousMotion);
        Assert.AreEqual(TimeSpan.Zero, profile.PositionDuration);
    }

    [TestMethod]
    public void Resolve_HighContrast_UsesReducedMotion()
    {
        var profile = MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: true, lowPerformance: false);

        Assert.AreEqual(MotionMode.Reduced, profile.Mode);
        Assert.IsTrue(profile.UseTransitions);
        Assert.IsFalse(profile.UseDecorativeEffects);
        Assert.IsFalse(profile.UseContinuousMotion);
        Assert.AreEqual(160, profile.PositionDuration.TotalMilliseconds);
    }

    [TestMethod]
    public void Resolve_LowPerformance_UsesReducedMotion()
    {
        var profile = MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: false, lowPerformance: true);

        Assert.AreEqual(MotionMode.Reduced, profile.Mode);
        Assert.IsFalse(profile.UseDecorativeEffects);
        Assert.IsFalse(profile.UseContinuousMotion);
    }

    [TestMethod]
    public void Resolve_NormalDesktop_UsesFullMotion()
    {
        var profile = MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: false, lowPerformance: false);

        Assert.AreEqual(MotionMode.Full, profile.Mode);
        Assert.AreEqual(180, profile.StandardDuration.TotalMilliseconds);
        Assert.AreEqual(180, profile.PanelDuration.TotalMilliseconds);
        Assert.AreEqual(220, profile.PositionDuration.TotalMilliseconds);
        Assert.AreEqual(120, profile.ExitDuration.TotalMilliseconds);
        Assert.IsTrue(profile.UseDecorativeEffects);
        Assert.IsTrue(profile.UseContinuousMotion);
    }

    [TestMethod]
    public void Resolve_AllProfilesStayWithinUiMotionBudget()
    {
        var profiles = new[]
        {
            MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: false, lowPerformance: false),
            MotionPolicy.Resolve(clientAreaAnimation: true, highContrast: true, lowPerformance: false),
            MotionPolicy.Resolve(clientAreaAnimation: false, highContrast: false, lowPerformance: false)
        };

        foreach (var profile in profiles)
        {
            Assert.IsTrue(profile.FastDuration >= TimeSpan.Zero && profile.FastDuration <= TimeSpan.FromMilliseconds(300));
            Assert.IsTrue(profile.StandardDuration >= TimeSpan.Zero && profile.StandardDuration <= TimeSpan.FromMilliseconds(300));
            Assert.IsTrue(profile.PanelDuration >= TimeSpan.Zero && profile.PanelDuration <= TimeSpan.FromMilliseconds(300));
            Assert.IsTrue(profile.PositionDuration >= TimeSpan.Zero && profile.PositionDuration <= TimeSpan.FromMilliseconds(300));
            Assert.IsTrue(profile.ExitDuration >= TimeSpan.Zero && profile.ExitDuration <= TimeSpan.FromMilliseconds(300));
        }
    }
}
