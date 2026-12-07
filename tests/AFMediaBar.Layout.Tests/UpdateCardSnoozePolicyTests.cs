using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 新版本更新邀请卡片的自动弹出与 24 小时“稍后再更”暂缓策略单测。
/// Unit tests for <see cref="UpdateCardSnoozePolicy"/> covering auto-presentation gating,
/// fullscreen suppression, 24-hour version-scoped snooze, and newer-version reactivation.
/// </summary>
[TestClass]
public sealed class UpdateCardSnoozePolicyTests
{
    private static UpdateState MakeState(
        UpdatePhase phase = UpdatePhase.Available,
        string version = "1.3.0",
        bool isSkipped = false,
        string? blockedReason = null)
    {
        var manifest = new UpdateManifest(
            Version: version,
            ReleaseDate: new DateOnly(2026, 12, 7),
            Title: "Melos " + version,
            Changelog: ["Feature A", "Feature B"],
            ReleaseNotesUrl: null,
            ReleasePageUrl: null,
            MinimumSupportedVersion: null,
            Mandatory: false,
            Packages: [new UpdatePackageAsset("https://example.com/Melos.exe", 1024, new string('a', 64))],
            Accelerators: null,
            PortableDownloadUrl: null);
        return new UpdateState(phase, "1.2.0", manifest, 0, null, null, false, isSkipped, blockedReason);
    }

    [TestMethod]
    public void ShouldPresentUpdateCard_AvailableOrReady_PresentsWhenUnblockedAndNotSnoozed()
    {
        var now = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
        Assert.IsTrue(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(UpdatePhase.Available), UpdateSettings.Default, now, isFullscreenAppActive: false, alreadyPresentedThisSession: false));
        Assert.IsTrue(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(UpdatePhase.Ready), UpdateSettings.Default, now, isFullscreenAppActive: false, alreadyPresentedThisSession: false));
    }

    [TestMethod]
    public void ShouldPresentUpdateCard_SuppressesDuringFullscreenOrAlreadyPresentedOrSkippedOrBlocked()
    {
        var now = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
        Assert.IsFalse(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(), UpdateSettings.Default, now, isFullscreenAppActive: true, alreadyPresentedThisSession: false));
        Assert.IsFalse(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(), UpdateSettings.Default, now, isFullscreenAppActive: false, alreadyPresentedThisSession: true));
        Assert.IsFalse(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(isSkipped: true), UpdateSettings.Default, now, isFullscreenAppActive: false, alreadyPresentedThisSession: false));
        Assert.IsFalse(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(blockedReason: "portable"), UpdateSettings.Default, now, isFullscreenAppActive: false, alreadyPresentedThisSession: false));
        Assert.IsFalse(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(UpdatePhase.UpToDate), UpdateSettings.Default, now, isFullscreenAppActive: false, alreadyPresentedThisSession: false));
    }

    [TestMethod]
    public void CreateSnoozedSettings_SuppressesSameVersionFor24HoursThenResumesAndAllowsNewerVersionImmediately()
    {
        var now = new DateTimeOffset(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
        var snoozed = UpdateCardSnoozePolicy.CreateSnoozedSettings(UpdateSettings.Default, "1.3.0", now);

        Assert.AreEqual("1.3.0", snoozed.SnoozedVersion);
        Assert.AreEqual(now + UpdateCardSnoozePolicy.DefaultSnoozeDuration, snoozed.SnoozedUntilUtc);

        Assert.IsFalse(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(version: "1.3.0"), snoozed, now.AddHours(12), isFullscreenAppActive: false, alreadyPresentedThisSession: false));

        Assert.IsTrue(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(version: "1.4.0"), snoozed, now.AddHours(2), isFullscreenAppActive: false, alreadyPresentedThisSession: false));

        Assert.IsTrue(UpdateCardSnoozePolicy.ShouldPresentUpdateCard(
            MakeState(version: "1.3.0"), snoozed, now.AddHours(24).AddSeconds(1), isFullscreenAppActive: false, alreadyPresentedThisSession: false));
    }

    [TestMethod]
    public void UpdateSettings_Normalize_ClearsSnoozedUntilWhenVersionBlank()
    {
        var normalized = (UpdateSettings.Default with
        {
            SnoozedVersion = "   ",
            SnoozedUntilUtc = DateTimeOffset.UtcNow.AddHours(24)
        }).Normalize();

        Assert.IsNull(normalized.SnoozedVersion);
        Assert.IsNull(normalized.SnoozedUntilUtc);
    }
}
