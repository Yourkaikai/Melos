using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class LyricTimingSettingsTests
{
    private string _directory = string.Empty;

    [TestInitialize]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "AFMediaBarTests", Guid.NewGuid().ToString("N"));
        SettingsManager.SetUserDefaults(null);
        SettingsManager.ResetAll();
    }

    [TestCleanup]
    public void TearDown()
    {
        SettingsManager.SetUserDefaults(null);
        SettingsManager.ResetAll();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    [TestMethod]
    public void ExistingSettingsLoadAndTimingChangesRoundTrip()
    {
        Directory.CreateDirectory(_directory);
        using (var persistence = new SettingsPersistenceService(_directory))
        {
            File.WriteAllText(persistence.SettingsPath, $$$"""
                {"schemaVersion": {{{SettingsPersistenceService.CurrentSchemaVersion}}}, "settings": {"lyricsEnabled": false}}
                """);
            persistence.Initialize();

            Assert.IsFalse(SettingsManager.Current.LyricsEnabled);
            Assert.AreEqual(0, SettingsManager.GetLyricTimingOffset("track1:source1"));
            SettingsManager.SetLyricTimingOffset("track1:source1", 17);
            SettingsManager.SetLyricTimingOffset("track1:source2", -12);
            SettingsManager.SetLyricTimingOffset("track2:source1", 6);
            persistence.Flush();
        }

        using (var persistence = new SettingsPersistenceService(_directory))
        {
            persistence.Initialize();

            Assert.AreEqual(17, SettingsManager.GetLyricTimingOffset("track1:source1"));
            Assert.AreEqual(-12, SettingsManager.GetLyricTimingOffset("track1:source2"));
            Assert.AreEqual(6, SettingsManager.GetLyricTimingOffset("track2:source1"));
            SettingsManager.SetLyricTimingOffset("track1:source1", 0);
            persistence.Flush();
        }

        using var reloaded = new SettingsPersistenceService(_directory);
        reloaded.Initialize();

        Assert.IsFalse(SettingsManager.Current.LyricTimingOffsets.ContainsKey("track1:source1"));
        Assert.AreEqual(-12, SettingsManager.GetLyricTimingOffset("track1:source2"));
    }

    [TestMethod]
    public void NormalizedOffsetsKeepSnapshotsIndependentAndSkipNoOpWrites()
    {
        var input = new Dictionary<string, int> { ["track:source"] = int.MinValue, [" "] = 9, ["zero"] = 0 };
        SettingsManager.Replace(new AppSettings { LyricTimingOffsets = input });
        var snapshot = SettingsManager.Current.Clone();
        input["track:source"] = 19;

        var changed = new List<string?>();
        EventHandler<SettingsChangedEventArgs> collect = (_, args) => changed.Add(args.PropertyName);
        SettingsManager.SettingsChanged += collect;
        try
        {
            SettingsManager.SetLyricTimingOffset("track:source", int.MinValue);
            SettingsManager.SetLyricTimingOffset("unknown", 0);
            SettingsManager.SetLyricTimingOffset(" ", 6);

            Assert.AreEqual(LyricTimingAdjustment.MinimumTenths, SettingsManager.GetLyricTimingOffset("track:source"));
            Assert.AreEqual(1, SettingsManager.Current.LyricTimingOffsets.Count);
            Assert.AreEqual(0, changed.Count);

            SettingsManager.SetLyricTimingOffset("track:source", int.MaxValue);
            Assert.AreEqual(LyricTimingAdjustment.MaximumTenths, SettingsManager.GetLyricTimingOffset("track:source"));
            Assert.AreEqual(LyricTimingAdjustment.MinimumTenths, snapshot.LyricTimingOffsets["track:source"]);
            CollectionAssert.AreEqual(new[] { nameof(AppSettings.LyricTimingOffsets) }, changed);
        }
        finally
        {
            SettingsManager.SettingsChanged -= collect;
        }
    }

    [TestMethod]
    public void LyricsAndAllResetsUseEffectiveDefaults()
    {
        SettingsManager.SetLyricTimingOffset("track:source", -7);
        SettingsManager.ResetLyrics();
        Assert.AreEqual(0, SettingsManager.GetLyricTimingOffset("track:source"));

        SettingsManager.SetUserDefaults(new AppSettings
        {
            LyricTimingOffsets = new Dictionary<string, int> { ["track:source"] = 4 }
        });
        SettingsManager.SetLyricTimingOffset("track:source", 16);
        SettingsManager.ResetLyrics();
        Assert.AreEqual(4, SettingsManager.GetLyricTimingOffset("track:source"));

        SettingsManager.SetLyricTimingOffset("track:source", 20);
        SettingsManager.ResetAll();
        Assert.AreEqual(4, SettingsManager.GetLyricTimingOffset("track:source"));
    }
}
