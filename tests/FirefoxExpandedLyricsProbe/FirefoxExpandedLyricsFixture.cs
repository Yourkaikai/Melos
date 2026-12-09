using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using AFMediaBar;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class FirefoxExpandedLyricsFixture
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Raw = """
        [00:00.00]Fixture opening line
        [00:04.00]Fixture middle one
        [00:08.00]Fixture middle two
        [00:12.00]Fixture middle three
        [00:16.00]Fixture final line
        """;

    [STATestMethod]
    public void FrameworkPanelConsumesExpandedLyricTrace()
    {
        // Initialize the real desktop view and resources, without running startup, updates,
        // or changing an existing user profile. The snapshots below are entirely synthetic.
        var app = new App();
        app.InitializeComponent();
        var startup = typeof(App).GetMethod("OnStartup", Hidden | BindingFlags.DeclaredOnly, null,
            new[] { typeof(object), typeof(StartupEventArgs) }, null)!.CreateDelegate<StartupEventHandler>(app);
        app.Startup -= startup;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with { LyricsVisible = true });

        var panel = App.Services.GetRequiredService<TaskbarFullPanelWindow>();
        var apply = typeof(TaskbarFullPanelWindow).GetMethod("ApplySnapshot", Hidden)!;
        var document = LyricsTextParser.Parse(Raw, durationSeconds: 20, filterInfoLines: false);
        Require(document.Lines.Count == 5, "Generated LRC must parse to five lines.");
        var row = (TextBlock)panel.FindName("PanelCurrentLyric");
        var stage = (KineticLyricPresenter)panel.FindName("KineticLyricStage");
        var stageTextField = typeof(KineticLyricPresenter).GetField("_currentText", Hidden)!;

        var baseSnapshot = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            CanPlayPause = true,
            CanSeek = true,
            Title = "Synthetic track",
            Artist = "Synthetic artist",
            SourceId = "Mozilla Firefox",
            SourceName = "Firefox",
            Lyrics = new LyricsResult("SyntheticFixture", document),
            Duration = 20,
            PlaybackRate = 1
        };

        // Feed every sample through the same ApplySnapshot and lyric control as an opened panel.
        // No QPC or refresh-rate result is inferred from this diagnostic.
        panel.Show();
        try
        {
            foreach (var (position, expected) in new (double, string)[]
            {
                (0.5, "Fixture opening line"), (4.5, "Fixture middle one"),
                (8.5, "Fixture middle two"), (12.5, "Fixture middle three"),
                (16.5, "Fixture final line"), (8.5, "Fixture middle two")
            })
                Observe("timed", baseSnapshot with { Position = position, TimelineUpdatedAt = DateTimeOffset.UtcNow }, expected);

            Observe("playing-from-valid-clock", baseSnapshot with
            {
                IsPlaying = true, Position = 0, TimelineUpdatedAt = DateTimeOffset.UtcNow.AddSeconds(-9)
            }, "Fixture middle two");

            // A separate controlled counterexample: lyric data is complete, but the source
            // withholds the transport clock and later reports the end. This is a diagnostic
            // shape, NOT a claim that Apple's site or the original reporter published it.
            var unknown = baseSnapshot with { CanSeek = false, Duration = 0, Position = 0, IsPlaying = true, TimelineUpdatedAt = default };
            Observe("no-SMTC-clock", unknown, "Fixture opening line");
            Observe("source-publishes-end", baseSnapshot with { Position = 19 }, "Fixture final line");
            Console.WriteLine("Expanded panel trace completed; no Apple account or online lyric provider was used for the fixture.");
        }
        finally
        {
            panel.Close();
        }

        void Observe(string label, MediaSnapshot snapshot, string expected)
        {
            apply.Invoke(panel, new object[] { snapshot });
            panel.UpdateLayout();
            var stageText = (string?)stageTextField.GetValue(stage);
            Console.WriteLine($"{label}; position={snapshot.Position}; duration={snapshot.Duration}; row={row.Text}; stage={stageText}; visible={stage.IsVisible}; textWidth={stage.CurrentLineWidth:F1}");
            Require(row.Text == expected && stageText == expected && stage.IsVisible && stage.CurrentLineWidth > 0,
                $"Expected '{expected}' in the active WPF lyric renderer, got '{stageText}' / '{row.Text}' for {label}.");
        }
    }

    [TestMethod]
    public void ExactPanelClockAndLineSelectorAcceptAllMiddleSamples()
    {
        var now = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
        var document = LyricsTextParser.Parse(Raw, durationSeconds: 20, filterInfoLines: false);
        Assert.AreEqual(5, document.Lines.Count);
        var snapshot = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, SourceId = "Mozilla Firefox", Title = "Synthetic track",
            Duration = 20, PlaybackRate = 1, TimelineUpdatedAt = now,
            Lyrics = new LyricsResult("SyntheticFixture", document)
        };
        var seek = new PanelSeekConfirmation();
        var presenter = new LyricLinePresenter();
        // An ordinary sparse but valid position publication can yield each middle line.
        // Both V1.2 and current use this seek/timing and line selection path in the full panel.
        foreach (var (position, index) in new (double, int)[]
        {
            (0.5, 0), (4.5, 1), (8.5, 2), (12.5, 3), (16.5, 4)
        })
        {
            var time = now.AddSeconds(position);
            var shown = presenter.Update(snapshot.Lyrics, seek.Read(snapshot, time).Position);
            Assert.AreSame(document.Lines[index], shown.CurrentLine);
            Console.WriteLine($"Projected {position:F1}s -> {shown.Text}");
        }
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
