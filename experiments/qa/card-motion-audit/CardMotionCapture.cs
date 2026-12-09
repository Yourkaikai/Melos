using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class CardMotionCapture
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [STATestMethod]
    public void CaptureStableWindowsWithAnIdenticalFixture()
    {
        var dest = Environment.GetEnvironmentVariable("MELOS_CARD_CAPTURE_DIR") ??
            throw new InvalidOperationException("Use the isolated visual capture workflow.");
        Directory.CreateDirectory(dest);
        var notes = new List<string>();
        var app = new App();
        app.InitializeComponent();
        var startup = typeof(App).GetMethod("OnStartup", Hidden | BindingFlags.DeclaredOnly, null,
            new[] { typeof(object), typeof(StartupEventArgs) }, null)!.CreateDelegate<StartupEventHandler>(app);
        app.Startup -= startup;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var lyrics = new LyricsResult("SyntheticFixture", LyricsTextParser.Parse("""
            [00:08.00]潮退后的暗礁
            [00:17.00]沿海慢慢亮起来
            [00:27.00]潮声落在窗沿
            [00:39.00]夜还替我留着一盏灯
            [00:52.00]让远去的慢一点
            """, durationSeconds: 196, filterInfoLines: false));
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = false, CanPlayPause = true, CanSeek = true,
            CanSkipPrevious = true, CanSkipNext = true, CanChangeRepeat = true,
            Title = "潮汐备忘录", Artist = "暮港声像", SourceId = "Spotify.exe", SourceName = "Spotify",
            Artwork = MakeAlbum(), Lyrics = lyrics, Position = 32.0, Duration = 196,
            PlaybackRate = 1, TimelineUpdatedAt = DateTimeOffset.UtcNow
        };
        var service = App.Services.GetRequiredService<MediaSessionService>();
        var current = typeof(MediaSessionService).GetProperty(nameof(MediaSessionService.CurrentSnapshot))!;
        void SelectFixture() => current.SetValue(service, track with { TimelineUpdatedAt = DateTimeOffset.UtcNow });
        SelectFixture();

        Attempt("01-capsule-component-rest-and-hover", () =>
        {
            var ctl = new TaskBarMediaControl();
            var plate = new System.Windows.Controls.Border { Width = 560, Height = 54, ClipToBounds = true,
                Background = (Brush)new BrushConverter().ConvertFromString("#EEF1F4")!, Child = ctl };
            var host = new Window
            {
                Width = 560, Height = 54, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 36, Top = 56,
                Background = plate.Background, Content = plate,
            };
            try
            {
                ctl.UpdateSongInfo(track);
                host.Show();
                Pump(250);
                ctl.UpdateSongInfo(track);
                SaveWpf(plate, "01-capsule-rest");
                typeof(TaskBarMediaControl).GetMethod("ShowTaskbarHoverLayer", Hidden)?.Invoke(ctl, null);
                Pump(170);
                SaveWpf(plate, "02-capsule-hover");
                var layer = ctl.FindName("TaskbarHoverLayer") as FrameworkElement;
                notes.Add($"02 component hover WPF visual property: {layer?.Visibility} opacity={layer?.Opacity:F2} (no Explorer).");
            }
            finally { host.Close(); }
        });

        foreach (var (style, name, scale) in new (DesktopCardStyle, string, double)[]
        {
            (DesktopCardStyle.PortraitVinyl, "03-desktop-portrait", 1.0),
            (DesktopCardStyle.FlagshipWidescreen, "04-desktop-wide", 1.0),
            (DesktopCardStyle.MinimalLyricBar, "05-floating-minimal", 0.80),
            (DesktopCardStyle.SquareSleeve, "06-desktop-square", 0.84)
        })
        {
            Attempt(name, () =>
            {
                SelectFixture();
                var card = App.Services.GetRequiredService<DesktopMusicCardWindow>();
                try
                {
                    card.ApplyDesktopCardSettings(DesktopCardSettings.Default with
                        { Style = style, Scale = scale, Left = 40, Top = 48, Topmost = false }, reposition: false);
                    card.Left = 40; card.Top = 48;
                    card.Show();
                    Apply(card);
                    Pump(350);
                    Apply(card);
                    SaveWpf(card, name);
                }
                finally { card.Close(); Pump(50); }
            });
        }

        foreach (var (scale, name) in new[] { (1.0, "07-expanded-player"), (0.80, "08-expanded-compact") })
        {
            Attempt(name, () =>
            {
                SettingsManager.SetFullPanelPresentationSettings(FullPanelPresentationSettings.Default with
                    { LyricsVisible = true, PanelScale = scale });
                SelectFixture();
                var panel = App.Services.GetRequiredService<TaskbarFullPanelWindow>();
                try
                {
                    panel.Left = 40; panel.Top = 48;
                    panel.Show();
                    Apply(panel);
                    Pump(350);
                    Apply(panel);
                    SaveWpf(panel, name);
                    foreach (var id in new[] { "PreviousButton", "PlayButton", "NextButton", "DockActions", "UtilityDock" })
                    {
                        if (panel.FindName(id) is FrameworkElement e && e.IsVisible)
                        {
                            var point = e.TranslatePoint(new Point(0, 0), panel);
                            notes.Add($"{name} {id}: x={point.X:F1} y={point.Y:F1} w={e.ActualWidth:F1} h={e.ActualHeight:F1}");
                        }
                    }
                }
                finally { panel.Close(); Pump(50); }
            });
        }

        Attempt("09-focus-webview", () =>
        {
            SelectFixture();
            var focus = (FocusLyricsWindow)typeof(FocusLyricsWindow).GetConstructor(Hidden, null,
                new[] { typeof(MediaSessionService) }, null)!.Invoke(new object[] { service });
            try
            {
                focus.Width = 930; focus.Height = 574; focus.Left = 32; focus.Top = 30;
                focus.Show(); focus.Activate();
                var browser = (WebView2)typeof(FocusLyricsWindow).GetField("_browser", Hidden)!.GetValue(focus)!;
                var watch = Stopwatch.StartNew();
                while (!(bool)typeof(FocusLyricsWindow).GetField("_ready", Hidden)!.GetValue(focus)! &&
                        watch.Elapsed < TimeSpan.FromSeconds(17))
                {
                    SelectFixture();
                    Pump(100);
                }
                if (browser.CoreWebView2 is not { } core || focus.Content != browser)
                    throw new InvalidOperationException("The actual Focus WebView did not start on this runner.");
                if (!(bool)typeof(FocusLyricsWindow).GetField("_ready", Hidden)!.GetValue(focus)!)
                    throw new InvalidOperationException("No ready message from the actual Focus page.");
                SelectFixture();
                typeof(FocusLyricsWindow).GetMethod("PublishState", Hidden, null, new[] { typeof(bool) }, null)!.Invoke(focus, new object[] { true });
                Await(core.ExecuteScriptAsync("""
                    (() => {
                      const el = document.querySelector('#bilingual-toggle');
                      if (el) el.focus({ preventScroll: true });
                      document.querySelector('#dock')?.dispatchEvent(new FocusEvent('focusin', {bubbles:true}));
                      return document.body.innerText.includes('潮声落在窗沿');
                    })()
                    """));
                Pump(330);
                using var fs = File.Create(Path.Combine(dest, "09-focus-controls.png"));
                Await(core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs));
                notes.Add("09-focus-controls OK actual stable WebView; scripted focus reveals existing dock.");
            }
            finally { focus.Close(); Pump(60); }
        });

        File.WriteAllLines(Path.Combine(dest, "capture-notes.txt"), notes);
        Assert.IsTrue(Directory.GetFiles(dest, "*.png").Length >= 3, "No useful stable window capture set.");

        void Apply(Window w) => w.GetType().GetMethod("ApplySnapshot", Hidden)!.Invoke(w, new object[] { track });
        void Attempt(string name, Action body)
        {
            try { body(); }
            catch (Exception error) { notes.Add(name + " BLOCKED " + error.GetBaseException().GetType().Name + ": " + error.GetBaseException().Message); }
        }
        void SaveWpf(FrameworkElement view, string name)
        {
            view.UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(view);
            var width = Math.Clamp((int)Math.Ceiling(view.ActualWidth * dpi.DpiScaleX), 1, 2140);
            var height = Math.Clamp((int)Math.Ceiling(view.ActualHeight * dpi.DpiScaleY), 1, 1500);
            var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var fs = File.Create(Path.Combine(dest, name + ".png"));
            encoder.Save(fs);
            notes.Add($"{name} OK stable WPF render, {width}x{height}px, {dpi.PixelsPerInchX:F0}dpi; fixture track.");
        }
    }

    private static void Pump(int ms)
    {
        var f = new DispatcherFrame();
        var tick = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(ms) };
        tick.Tick += (_, _) => { tick.Stop(); f.Continue = false; };
        tick.Start();
        Dispatcher.PushFrame(f);
    }

    private static void Await(Task task)
    {
        var sw = Stopwatch.StartNew();
        while (!task.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(8)) Pump(40);
        if (!task.IsCompleted) throw new TimeoutException("Timed out capturing actual Focus.");
        task.GetAwaiter().GetResult();
    }

    private static ImageSource MakeAlbum()
    {
        var v = new DrawingVisual();
        using (DrawingContext g = v.RenderOpen())
        {
            g.DrawRectangle(new SolidColorBrush(Color.FromRgb(19, 31, 48)), null, new Rect(0, 0, 512, 512));
            g.DrawEllipse(new SolidColorBrush(Color.FromRgb(159, 61, 60)), null, new Point(252, 183), 133, 132);
            g.DrawRectangle(new SolidColorBrush(Color.FromRgb(35, 62, 88)), null, new Rect(0, 282, 512, 230));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(164, 211, 222, 218)), 3);
            for (int i = 0; i < 6; i++) g.DrawLine(pen, new Point(52 + 9 * i, 302 + i * 18), new Point(463 - 11 * i, 296 + i * 18));
            g.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(112, 226, 230, 226)), 2), new Rect(25, 25, 462, 462));
        }
        var b = new RenderTargetBitmap(512, 512, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        b.Freeze();
        return b;
    }
}
