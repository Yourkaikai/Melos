using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    private const string StaleBackup = """
        {"interfaceLanguage":"English","lyricsEnabled":false,"launchAtStartup":true,
         "qqMusicFavorite":{"enabled":true,"cookieCipher":"test-a"},
         "netEaseFavorite":{"enabled":true,"cookieCipher":"test-b"},
         "lyricTimingOffsets":{"A":7},"playerLyricTimingOffsets":{"PLAYER":-5},
         "quickLaunch":{"entries":[{"id":"deleted","displayName":"Removed","kind":"Executable","target":"C:/Test/Removed.exe"}]}}
        """;

    private JsonValueKind SavedStartupKind()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(_directory, "settings.json")));
        return file.RootElement.GetProperty("settings").GetProperty("launchAtStartup").ValueKind;
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public void Bug234_RecoveredBackupKeepsTimingAndPreferencesButNotRemovedAccountsOrApps(bool locked, bool registered)
    {
        var backup = SeedPreferences("settings.json.bak", StaleBackup);
        var original = File.ReadAllText(backup);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), "invalid");
        using (var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1)))
        {
            int reads = 0;
            using (locked ? File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.None) : null)
            {
                store.Initialize(() => { reads++; return registered; });
                if (locked)
                {
                    Assert.IsTrue(store.IsStartupReadPending);
                    Assert.AreEqual(0, reads);
                    SettingsManager.Current.QuickLaunch = new([new("new", "New", QuickLaunchTargetKind.Executable, "C:/Test/New.exe")]);
                    SettingsManager.Current.QQMusicFavorite = new(true, "new-placeholder");
                }
            }
            store.Flush();
            Assert.AreEqual(SettingsRecoverySource.Backup, store.RecoverySource);
            Assert.IsFalse(store.ShouldApplyStartupRegistration);
            Assert.AreEqual(1, reads);
            Assert.AreEqual(original, File.ReadAllText(backup));
        }
        using var reopened = new SettingsPersistenceService(_directory);
        reopened.Initialize();
        var s = SettingsManager.Current;
        Assert.AreEqual(SettingsRecoverySource.None, reopened.RecoverySource);
        Assert.AreEqual(InterfaceLanguage.English, s.InterfaceLanguage);
        Assert.IsFalse(s.LyricsEnabled);
        Assert.AreEqual(7, SettingsManager.GetLyricTimingOffset("A"));
        Assert.AreEqual(-5, SettingsManager.GetPlayerLyricTimingOffset("PLAYER"));
        Assert.AreEqual(registered, s.LaunchAtStartup);
        Assert.AreEqual(locked ? "new-placeholder" : null, s.QQMusicFavorite.CookieCipher);
        Assert.IsNull(s.NetEaseFavorite.CookieCipher);
        Assert.AreEqual(locked ? 1 : 0, s.QuickLaunch.Entries!.Count);
        if (locked) Assert.AreEqual("new", s.QuickLaunch.Entries.Single().Id);
    }

    [TestMethod]
    public void Bug235_NormalFirstRunAndDelayedValidPrimaryKeepTheirOwnStartupChoice()
    {
        static bool? UnexpectedRead() => throw new InvalidOperationException("An authoritative setting needs no recovery check.");
        using (var fresh = new SettingsPersistenceService(_directory))
        {
            fresh.Initialize(UnexpectedRead);
            Assert.IsTrue(fresh.IsFirstRun);
            Assert.IsTrue(fresh.ShouldApplyStartupRegistration);
            Assert.IsTrue(SettingsManager.Current.LaunchAtStartup);
            SettingsManager.Current.LaunchAtStartup = false;
            SettingsManager.Current.QQMusicFavorite = new(true, "current-placeholder");
            fresh.Flush();
        }

        using var store = new SettingsPersistenceService(_directory);
        using (File.Open(store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Initialize(UnexpectedRead);
            Assert.IsFalse(store.ShouldApplyStartupRegistration);
            Assert.IsTrue(store.IsStartupReadPending);
        }
        store.Flush();
        Assert.AreEqual(SettingsRecoverySource.None, store.RecoverySource);
        Assert.IsTrue(store.ShouldApplyStartupRegistration);
        Assert.IsFalse(SettingsManager.Current.LaunchAtStartup);
        Assert.AreEqual("current-placeholder", SettingsManager.Current.QQMusicFavorite.CookieCipher);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug235_UnverifiedStartupDoesNotBecomeConsentOnSaveResetOrAnotherLaunch(bool registered)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "settings.json"), "invalid");
        using (var unknown = new SettingsPersistenceService(_directory))
        {
            unknown.Initialize(() => null);
            Assert.AreEqual(SettingsRecoverySource.Defaults, unknown.RecoverySource);
            Assert.IsTrue(unknown.RecoveredStartupUnknown);
            Assert.IsFalse(unknown.ShouldApplyStartupRegistration);
            SettingsManager.ResetAll();
            SettingsManager.Current.LyricsEnabled = false;
            unknown.Flush();
            AssertRecoveryEnvelope(unknown.SettingsPath, pending: true, launch: false);
        }
        using (var retry = new SettingsPersistenceService(_directory))
        {
            retry.Initialize(() => registered);
            Assert.IsFalse(retry.RecoveredStartupUnknown);
            Assert.IsFalse(retry.ShouldApplyStartupRegistration);
            Assert.AreEqual(registered, SettingsManager.Current.LaunchAtStartup);
            Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
            Assert.AreEqual(registered ? JsonValueKind.True : JsonValueKind.False, SavedStartupKind());
        }
        using var settled = new SettingsPersistenceService(_directory);
        settled.Initialize(() => throw new InvalidOperationException("Already confirmed"));
        Assert.IsTrue(settled.ShouldApplyStartupRegistration);
        Assert.AreEqual(registered, SettingsManager.Current.LaunchAtStartup);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug235_UserSelectionOrConfirmedOffEndsThePendingCheck(bool explicitOn)
    {
        SeedPreferences("settings.json", """{"launchAtStartup":null,"lyricsEnabled":false}""");
        using var store = new SettingsPersistenceService(_directory);
        store.Initialize(() => null);
        Assert.IsTrue(store.RecoveredStartupUnknown);
        if (explicitOn) SettingsManager.Current.LaunchAtStartup = true;
        else store.ConfirmRecoveredStartup(false);
        store.Flush();
        Assert.IsFalse(store.RecoveredStartupUnknown);
        Assert.AreEqual(explicitOn ? JsonValueKind.True : JsonValueKind.False, SavedStartupKind());
        Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Bug236_DefaultsFailureMessageFollowsTheLanguageUntilRetrySucceeds(bool clear)
    {
        using var culture = new UiCultureCheckpoint();
        using var store = new SettingsPersistenceService(_directory);
        store.Initialize();
        using var language = new LocalizationService();
        language.Start();
        var vm = new ApplicationViewModel(store, null!, language);
        vm.SaveUserDefaults();
        Action action = clear ? vm.ClearUserDefaults : vm.SaveUserDefaults;
        string key = clear ? "About.Status.ClearDefaultsFailed" : "About.Status.SaveDefaultsFailed";
        using (File.Open(Path.Combine(_directory, "user-defaults.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            action();
            int notifications = 0;
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.DefaultsStatusText)) notifications++; };
            foreach (var choice in new[] { InterfaceLanguage.English, InterfaceLanguage.TraditionalChinese, InterfaceLanguage.SimplifiedChinese })
            {
                language.Apply(choice);
                Assert.AreEqual(Translations.Get(key), vm.DefaultsStatusText);
            }
            Assert.IsTrue(notifications >= 2);
        }
        action();
        Assert.AreEqual(string.Empty, vm.DefaultsStatusText);
    }
}
