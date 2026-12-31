using System.IO;
using System.Text.Json;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

public sealed partial class SettingsPersistenceServiceTests
{
    [TestMethod]
    public void SpwLyricsAndMultipleFoldersSurviveAnActualLegacySettingsUpgrade()
    {
        string path = SeedPreferences("settings.json", """{"lyricsFolder":"C:\\Old","preferEmbeddedLyrics":true}""");
        using (var store = new SettingsPersistenceService(_directory))
        {
            store.Initialize();
            CollectionAssert.AreEqual(new[] { @"C:\Old" }, SettingsManager.Current.LyricsFolders.ToArray());
            Assert.IsTrue(SettingsManager.Current.PreferEmbeddedLyrics);
            SettingsManager.Current.LyricsFolders = [@"C:\Old", @"D:\Other"];
            Assert.IsFalse(SettingsManager.Current.PreferEmbeddedLyrics);
            SettingsManager.Current.SpwLyrics = SpwLyricsSettings.Connect(47831, "synthetic-test-secret");
            store.Flush();
        }
        var json = File.ReadAllText(path);
        Assert.IsFalse(json.Contains("synthetic-test-secret"));
        using var envelope = JsonDocument.Parse(json);
        Assert.AreEqual(@"C:\Old", envelope.RootElement.GetProperty("settings").GetProperty("lyricsFolder").GetString());
        using var reader = new SettingsPersistenceService(_directory);
        reader.Initialize();
        Assert.AreEqual("synthetic-test-secret", SettingsManager.Current.SpwLyrics.ReadToken());
        CollectionAssert.AreEqual(new[] { @"C:\Old", @"D:\Other" }, SettingsManager.Current.LyricsFolders.ToArray());
        SettingsManager.Current.SpwLyrics = SpwLyricsSettings.Default;
        reader.Flush();
        using var after = JsonDocument.Parse(File.ReadAllText(path));
        var configured = after.RootElement.GetProperty("settings").GetProperty("spwLyrics");
        Assert.IsFalse(configured.GetProperty("enabled").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, configured.GetProperty("tokenCipher").ValueKind);
    }

    [TestMethod]
    public void SpwLyricsRecoveryKeepsGrantAndPortTogetherAndMergesOnlyExplicitFolderEdits()
    {
        var grant = SpwLyricsSettings.Connect(48321, "test-saved");
        string path = SeedPreferences("settings.json", $$"""
            { "lyricsFolder": "C:\\Other", "preferEmbeddedLyrics": true, "spwLyrics": {{JsonSerializer.Serialize(grant)}} }
            """);
        using var store = new SettingsPersistenceService(_directory, TimeSpan.FromMinutes(1));
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Initialize();
            SettingsManager.Current.LyricsFolders = [@"D:\Added"];
            SettingsManager.Current.PreferEmbeddedLyrics = true;
            SettingsManager.Current.SpwLyrics = SpwLyricsSettings.Connect(47831, "test-edited");
        }
        store.Flush();
        var restored = SettingsManager.Current;
        CollectionAssert.AreEqual(new[] { @"C:\Other", @"D:\Added" }, restored.LyricsFolders.ToArray());
        Assert.IsFalse(restored.PreferEmbeddedLyrics);
        Assert.AreEqual("test-edited", restored.SpwLyrics.ReadToken());
        Assert.AreEqual(47831, restored.SpwLyrics.Port);
    }
}
