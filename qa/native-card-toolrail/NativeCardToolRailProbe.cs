using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NativeCardToolRailProbe
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly List<Shot> _shots = new();
    private readonly List<string> _notes = new();
    private string _dir = "";
    private bool _candidate;

    private sealed record Box(string Name, double X, double Y, double Width, double Height)
    {
        public Rect Bounds => new(X, Y, Width, Height);
        public double CenterY => Y + Height * 0.5;
        public double Right => X + Width;
    }

    private sealed record Shot(string Name, int Width, int Height, double Dpi, Box[] Preserve, Box[] Tools, Box[] Text);
    private static readonly string[] PanelPreserve = ["PreviousButton", "PlayButton", "NextButton", "FavoriteButton", "RepeatButton", "ProgressSlider",
        "HeroDeck", "PanelPrevLyric", "PanelCurrentLyric", "PanelNextLyric"];
    private static readonly string[] WidePreserve = ["WidePrevButton", "WidePlayButton", "WideNextButton", "WideFavoriteButton", "WideRepeatButton", "WideProgressSlider",
        "WideArtworkStageHost", "WideCompactTrackHeader"];
    private static readonly string[] PortraitPreserve = ["PreviousButton", "PlayButton", "NextButton", "RepeatButton", "ProgressSlider", "ArtworkStageHost",
        "TrackHeaderGrid", "SourceNameText", "PositionText", "DurationText"];

    [STATestMethod]
    public void SameNativeCardActionEntryAndGeometryUnderRealWindows()
    {
        _dir = Environment.GetEnvironmentVariable("MELOS_NATIVE_TOOLRAIL_DIR") ?? throw new InvalidOperationException("Isolated output is required.");
        _candidate = Environment.GetEnvironmentVariable("MELOS_NATIVE_TOOLRAIL_ROLE") == "candidate";
        Directory.CreateDirectory(_dir);
        var original = SettingsManager.Current;
        SettingsManager.Current = new AppSettings();
        var app = new App();
        app.InitializeComponent();
        var startup = typeof(App).GetMethod("OnStartup", Hidden | BindingFlags.DeclaredOnly, null,
            [typeof(object), typeof(StartupEventArgs)], null)!.CreateDelegate<StartupEventHandler>(app);
        app.Startup -= startup;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        // Reproduce the real composition root's language resources without starting tray, update or media workers.
        App.Services.GetRequiredService<LocalizationService>().Apply(InterfaceLanguage.SimplifiedChinese);
        Assert.AreEqual("关闭", app.FindResource("Loc.Common.Close"));
        var service = App.Services.GetRequiredService<MediaSessionService>();
        var property = typeof(MediaSessionService).GetProperty(nameof(MediaSessionService.CurrentSnapshot))!;
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = false, CanPlayPause = true, CanSeek = true, CanSkipPrevious = true, CanSkipNext = true,
            Title = "潮汐备忘录", Artist = "暮港声像", SourceId = "Spotify.exe", SourceName = "Spotify",
            Artwork = Album(), Position = 32, Duration = 196, PlaybackRate = 1, TimelineUpdatedAt = DateTimeOffset.UtcNow,
            Lyrics = new LyricsResult("Synthetic", LyricsTextParser.Parse("""
                [00:08.00]潮退后的暗礁
                [00:17.00]沿海慢慢亮起来
                [00:27.00]潮声落在窗沿
                [00:39.00]夜还替我留着一盏灯
                """, durationSeconds: 196, filterInfoLines: false))
        };
        void Seed(MediaSnapshot snapshot) => property.SetValue(service, snapshot);
        void Apply(Window w, MediaSnapshot snapshot) => w.GetType().GetMethod("ApplySnapshot", Hidden)!.Invoke(w, [snapshot]);
        void Prepare(Window w, MediaSnapshot snapshot)
        {
            w.Left = 40; w.Top = 42; w.ShowActivated = true;
            w.Show(); w.Activate(); Apply(w, snapshot); Pump(355); Apply(w, snapshot);
            SetCursorPos(1, 1); Pump(350); w.UpdateLayout();
        }

        try
        {
            foreach (var (scale, noMedia, label) in new[]
            {
                (1.00, false, "panel-100"), (0.80, false, "panel-080"), (0.80, true, "panel-080-settings-only"),
                (0.80, false, "panel-square-sleeve")
            })
            {
                bool square = label == "panel-square-sleeve";
                var exp = SettingsManager.Current.TaskbarExperience;
                var full = exp.FullPanel;
                SettingsManager.SetTaskbarExperienceSettings(exp with { FullPanel = full with
                    { MediaControlsVisible = !noMedia, AudioControlsVisible = !noMedia } });
                var prefs = FullPanelPresentationSettings.Default with
                    { LyricsVisible = !square, SquareSleeve = square, PanelScale = scale, StayOpen = true, MotionIntensityPercent = 0 };
                SettingsManager.SetFullPanelPresentationSettings(prefs);
                Seed(track);
                var w = App.Services.GetRequiredService<TaskbarFullPanelWindow>();
                try
                {
                    Prepare(w, track);
                    var more = Get<ButtonBase>(w, "PanelMoreButton");
                    var moreBox = Measure(w, more);
                    var grips = new[]{"Top","Bottom","Left","Right","TopLeft","TopRight","BottomLeft","BottomRight"}
                        .Select(edge => "PanelResizeGrip" + edge).Append("ProgressSlider");
                    foreach (var protectedBox in Present(w, grips))
                        Assert.IsFalse(IntersectsArea(moreBox, protectedBox), label + ": settings conflicts with " + protectedBox.Name);
                    if (noMedia)
                    {
                        TakeShot(w, label, PanelPreserve, ["PanelMoreButton"], []);
                        Assert.IsTrue(more.IsVisible && more.IsEnabled, "Settings must not disappear with both sections off.");
                    }
                    else
                    {
                        foreach (bool lyricsOn in square ? new[] { false } : new[] { true, false })
                        {
                            SettingsManager.SetFullPanelPresentationSettings(prefs with { LyricsVisible = lyricsOn });
                            Pump(355);
                            string snapped = label + (lyricsOn ? "-on" : "-off");
                            TakeShot(w, snapped, PanelPreserve, ["PanelLyricsToggle", "AudioPopoverButton", "PanelMoreButton"],
                                ["PlaybackTimeHost"]);
                            if (_candidate && !square) AssertRail(w, ["PanelLyricsToggle", "AudioPopoverButton", "PanelMoreButton"],
                                PanelPreserve.Take(5).Append("PlaybackTimeHost").Append("ProgressSlider"));
                            if (square)
                            {
                                // Preserve this distinct style rather than introducing the observed 3.2 px audio/settings hit-box overlap.
                                Box currentMore = Measure(w, more);
                                var existingAudio = Measure(w, Get<ButtonBase>(w, "AudioPopoverButton"));
                                Assert.IsTrue(currentMore.Y + 60 < existingAudio.Y);
                                Assert.IsFalse(IntersectsArea(currentMore,existingAudio));
                                _notes.Add(label + ": independent square layout retains original settings and audio hit boxes");
                            }
                            else if (!_candidate && lyricsOn)
                                Assert.IsTrue(moreBox.Y + 60 < Measure(w, Get<ButtonBase>(w, "AudioPopoverButton")).Y,
                                    "The pre-change reference must really have the settings button in a different corner.");
                        }
                        SettingsManager.SetFullPanelPresentationSettings(prefs);
                        Pump(270);
                    }

                    if (_candidate && scale == 1)
                    {
                        // Keep the already meaningful update badge, separate from any toggle visualization.
                        w.GetType().GetMethod("ApplyUpdateBadge", Hidden)!.Invoke(w,
                            [UpdateState.Initial("1.4.2") with { Phase = UpdatePhase.Available }]);
                        Assert.IsTrue(Get<FrameworkElement>(w, "UpdateBadgeDot").IsVisible, "Moving settings must preserve the existing update cue.");
                        Assert.IsTrue(Measure(w, more).Bounds.Contains(Measure(w, Get<FrameworkElement>(w, "UpdateBadgeDot")).Bounds));
                        Save(w, "panel-existing-update-notice");
                        w.GetType().GetMethod("ApplyUpdateBadge", Hidden)!.Invoke(w,[UpdateState.Initial("1.4.2")]);

                        var volume = Get<ButtonBase>(w, "AudioPopoverButton");
                        Activate(w, volume, "panel volume", keyboard: false);
                        var audio = Get<Popup>(w, "AudioFlyoutPopup");
                        Assert.IsTrue(audio.IsOpen, "Moved volume must reach the existing device and volume popup.");
                        audio.IsOpen = false;
                        Pump(145);
                    }

                    if (_candidate && (scale == 1 || noMedia))
                    {
                        Activate(w, more, label + " settings", keyboard: noMedia);
                        var settings = Application.Current.Windows.OfType<FullPanelPreferencesWindow>().SingleOrDefault(x => x.IsVisible);
                        Assert.IsNotNull(settings, "The actual moved settings button must open the existing settings sheet.");
                        _notes.Add(label + ": original WPF settings sheet opened");
                        settings!.Close(); Pump(145);
                    }
                }
                finally { w.Close(); Pump(95); }
            }

            foreach (var (style, scale, longTime, label) in new[]
            {
                (DesktopCardStyle.FlagshipWidescreen, 1.0, false, "desktop-wide"),
                (DesktopCardStyle.FlagshipWidescreen, DesktopCardSettings.MinimumScale, true, "desktop-wide-min-long"),
                (DesktopCardStyle.PortraitVinyl, 1.0, false, "desktop-vinyl"),
                (DesktopCardStyle.PortraitVinyl, DesktopCardSettings.MinimumScale, false, "desktop-vinyl-min")
            })
            {
                bool wide = style == DesktopCardStyle.FlagshipWidescreen;
                var prefs = DesktopCardSettings.Default with { Style = style, Scale = scale, LyricsVisible = true, IsOpen = true, Left = 40, Top = 42, Topmost = false };
                SettingsManager.SetDesktopCardSettings(prefs);
                var snapshot = longTime ? track with { Position = 6_010_026, Duration = 9_998_262 } : track;
                Seed(snapshot);
                var w = App.Services.GetRequiredService<DesktopMusicCardWindow>();
                bool closed = false;
                w.Closed += (_, _) => closed = true;
                try
                {
                    w.ApplyDesktopCardSettings(prefs, reposition: false);
                    Prepare(w, snapshot);
                    var safe = wide ? WidePreserve : PortraitPreserve;
                    string[] text = wide ? ["WidePositionText", "WideDurationText"] : ["PositionText", "DurationText"];
                    var more = Get<ButtonBase>(w, wide ? "WideStyleButton" : "StyleButton");
                    if (_candidate) Assert.AreEqual("更多卡片操作", more.ToolTip);
                    string[] tools = wide
                        ? (_candidate ? ["WideLyricsToggleButton", "WidePinButton", "WideFocusButton", "WideStyleButton"] :
                            ["WideStyleButton", "WidePinButton", "WideFocusButton", "WideCloseButton", "WideLyricsToggleButton"])
                        : (_candidate ? ["LyricsToggleButton", "StyleButton"] :
                            ["StyleButton", "PinButton", "FocusModeButton", "CloseButton", "LyricsToggleButton"]);
                    TakeShot(w, label, safe, tools, text);
                    if (!_candidate)
                    {
                        string key = wide ? "WideLyricsToggleButton" : "LyricsToggleButton";
                        Assert.IsTrue(Measure(w, more).Y + 60 < Measure(w, Get<ButtonBase>(w, key)).Y,
                            "The old card must really have its style icon above the lyrics tool.");
                        continue;
                    }

                    var live = tools.Where(k => Get<FrameworkElement>(w,k).IsVisible).ToArray();
                    _notes.Add($"{label}: visible tools " + string.Join(",",live));
                    if (wide && longTime)
                        Assert.IsTrue(live.Length is 2 or 3, "An extreme clock must defer at least one extra named action to the menu.");
                    else
                        Assert.AreEqual(wide ? 4 : 2, live.Length, label + ": direct tools differ from the accepted assignment.");
                    Assert.IsFalse(w.FindName(wide ? "WideCloseButton" : "CloseButton") is FrameworkElement { IsVisible: true });
                    AssertRail(w, live, safe.Take(wide ? 5 : 4).Concat(text));
                    foreach (var id in text)
                        Assert.IsTrue(Get<TextBlock>(w, id).Text.Contains(':'), "Clock must still be readable text.");
                    var popup = Get<Popup>(w, "StyleSwitcherPopup");
                    Activate(w, more, label + " card actions", keyboard: wide);
                    Assert.IsTrue(popup.IsOpen && popup.Placement == PlacementMode.Top && Equals(popup.PlacementTarget, more),
                        "The bottom More hit box must open the original sheet, upwards from itself.");
                    Assert.IsTrue(Get<FrameworkElement>(w, "PopFocusLaunchButton").IsVisible &&
                        Get<FrameworkElement>(w, "PopCloseCardButton").IsVisible && Get<FrameworkElement>(w, "PopPinCardButton").IsVisible,
                        "An overflowed action was lost instead of remaining in the original menu.");
                    Assert.AreEqual("始终置顶卡片", Get<ButtonBase>(w,"PopPinCardButton").Content);
                    Assert.AreEqual("关闭", Get<ButtonBase>(w,"PopCloseCardButton").Content);
                    Assert.AreEqual("专注模式", Get<ButtonBase>(w,"PopFocusLaunchButton").Content);
                    Save((FrameworkElement)popup.Child, label + "-actual-menu");
                    bool keyboardInMenu = ((FrameworkElement)popup.Child).IsKeyboardFocusWithin;
                    _notes.Add($"{label}: actual menu keyboard subtree after opening={keyboardInMenu}");
                    if (wide)
                        Assert.IsTrue(keyboardInMenu, "Opening from a focused wide card button must put keyboard focus in the menu.");
                    var popPin = Get<ButtonBase>(w, "PopPinCardButton");
                    InvokeClick(popPin);
                    Assert.IsTrue(w.Topmost && SettingsManager.Current.DesktopCard.Topmost, "Moved pin must still use the real settings action.");
                    InvokeClick(popPin);
                    Assert.IsFalse(w.Topmost || SettingsManager.Current.DesktopCard.Topmost);
                    if (label == "desktop-vinyl-min")
                    {
                        InvokeClick(Get<ButtonBase>(w,"PopCloseCardButton"));
                        Pump(100);
                        Assert.IsTrue(closed && !SettingsManager.Current.DesktopCard.IsOpen, "Hidden top Close is still reachable from the new menu.");
                    }
                    else
                    {
                        if (TryPopupEscape(w, popup))
                        {
                            Assert.IsFalse(popup.IsOpen, "Native Esc must dismiss the relocated menu.");
                            Assert.IsTrue(more.IsKeyboardFocused, "Native Esc must return to the moved button.");
                            _notes.Add(label + ": native menu Escape returned keyboard focus");
                        }
                        else
                        {
                            popup.IsOpen = false;
                            _notes.Add(label + ": no foreground popup keyboard injection; did not claim native Escape");
                        }
                    }
                    _notes.Add(label + ": existing sheet with original style, focus, pin and close available");
                }
                finally { if (!closed) w.Close(); Pump(95); }
            }
        }
        finally
        {
            SettingsManager.Current = original;
            File.WriteAllText(System.IO.Path.Combine(_dir, "toolrail-geometry.json"), JsonSerializer.Serialize(_shots));
            File.WriteAllLines(System.IO.Path.Combine(_dir, "toolrail-observations.txt"), _notes);
        }
    }

    private static T Get<T>(Window w, string name) where T : FrameworkElement =>
        w.FindName(name) as T ?? throw new InvalidOperationException("Missing actual element " + name);
    private static void InvokeClick(ButtonBase button) => typeof(ButtonBase).GetMethod("OnClick",Hidden)!.Invoke(button,null);

    private void Activate(Window w, ButtonBase t, string label, bool keyboard)
    {
        Assert.IsTrue(t.IsVisible && t.IsEnabled);
        bool sent = keyboard ? TryKeyboard(w, t, 0x20) : TryMouse(w,t);
        if (!sent) { InvokeClick(t); Pump(95); }
        _notes.Add(label + (sent ? (keyboard ? ": real Win32 focused Space" : ": real Win32 hit-box click") :
            ": actual WPF OnClick fallback (no foreground injection)"));
    }

    private static bool TryPopupEscape(Window owner, Popup popup)
    {
        if (popup.Child is not FrameworkElement child || PresentationSource.FromVisual(child) is not HwndSource hwnd ||
            hwnd.Handle == IntPtr.Zero || (!Foreground(owner) && GetForegroundWindow() != hwnd.Handle))
            return false;
        return Send(new Input { Type = 1, Data = new Union { Key = new KeyInput { VirtualKey = 0x1B } } },
            new Input { Type = 1, Data = new Union { Key = new KeyInput { VirtualKey = 0x1B, Flags = 2 } } });
    }

    private static Box Measure(Window w, FrameworkElement e)
    {
        var r = e.TransformToAncestor(w).TransformBounds(new Rect(new Point(0,0), e.RenderSize));
        return new(e.Name,Math.Round(r.Left,3),Math.Round(r.Top,3),Math.Round(r.Width,3),Math.Round(r.Height,3));
    }

    private static IEnumerable<Box> Present(Window w, IEnumerable<string> ids) =>
        ids.Select(i => w.FindName(i)).OfType<FrameworkElement>().Where(x => x.IsVisible && x.ActualWidth > 0 && x.ActualHeight > 0)
            .Select(e => Measure(w,e));

    private static bool IntersectsArea(Box a, Box b)
    {
        var r = Rect.Intersect(a.Bounds,b.Bounds);
        return !r.IsEmpty && r.Width > 0.5 && r.Height > 0.5;
    }

    private void AssertRail(Window w, string[] direct, IEnumerable<string> protectedIds)
    {
        Box[] items = Present(w,direct).ToArray();
        Assert.AreEqual(direct.Length,items.Length);
        var keep = Present(w,protectedIds).ToArray();
        foreach (var b in items)
        {
            Assert.IsTrue(b.X > w.ActualWidth * 0.52 && b.CenterY > w.ActualHeight * 0.68 &&
                b.Right <= w.ActualWidth && b.Y + b.Height <= w.ActualHeight,
                $"Tool {b.Name} is not in the bottom-right card or is clipped: {b}");
            foreach (var a in keep)
                Assert.IsFalse(IntersectsArea(b,a),
                    $"{b.Name} intrudes on {a.Name}: {b.Bounds} vs {a.Bounds}");
        }
        for (int i=1; i<items.Length; i++)
        {
            Assert.IsTrue(items[i].X >= items[i-1].Right - 0.5, "Adjacent utility hit boxes overlap or are reordered.");
            Assert.IsTrue(Math.Abs(items[i].CenterY-items[0].CenterY) < 0.9, "Utilities are not on a shared optical row.");
        }
    }

    private void TakeShot(Window w, string key, string[] preserve, string[] tools, string[] text)
    {
        var image = Save(w,key);
        _shots.Add(new(key,image.PixelWidth,image.PixelHeight,image.DpiX,
            Present(w,preserve).ToArray(),Present(w,tools).ToArray(),Present(w,text).ToArray()));
    }

    private RenderTargetBitmap Save(FrameworkElement e, string name)
    {
        e.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(e);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth*dpi.DpiScaleX),
            (int)Math.Ceiling(e.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bmp.Render(e);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var output = File.Create(System.IO.Path.Combine(_dir,name+".png"));
        encoder.Save(output);
        return bmp;
    }

    private static bool TryMouse(Window w, ButtonBase t)
    {
        if (!Foreground(w)) return false;
        var p = t.PointToScreen(new Point(t.ActualWidth / 2, t.ActualHeight / 2));
        if (!SetCursorPos((int)p.X, (int)p.Y)) return false;
        Pump(42);
        return t.IsMouseOver && Foreground(w) &&
            Send(new Input { Type = 0, Data = new Union { Mouse = new MouseInput { Flags = 0x0002 } } },
                new Input { Type = 0, Data = new Union { Mouse = new MouseInput { Flags = 0x0004 } } });
    }

    private static bool TryKeyboard(Window w, ButtonBase t, ushort key)
    {
        if (!Foreground(w)) return false;
        Keyboard.Focus(t);
        Pump(35);
        return t.IsKeyboardFocused &&
            Send(new Input { Type = 1, Data = new Union { Key = new KeyInput { VirtualKey = key } } },
                new Input { Type = 1, Data = new Union { Key = new KeyInput { VirtualKey = key, Flags = 2 } } });
    }

    private static bool Send(params Input[] inputs)
    {
        uint count = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (count == 0) return false;
        Assert.AreEqual((uint)inputs.Length, count, "Native input was only partially delivered; do not mask this with fallback.");
        Pump(90);
        return true;
    }

    private static bool Foreground(Window w) => new WindowInteropHelper(w).Handle is { } hwnd && hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

    private static ImageSource Album()
    {
        var v = new DrawingVisual();
        using (var d = v.RenderOpen())
        {
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(19, 31, 48)), null, new Rect(0, 0, 512, 512));
            d.DrawEllipse(new SolidColorBrush(Color.FromRgb(159, 61, 60)), null, new Point(252, 183), 133, 132);
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(35, 62, 88)), null, new Rect(0, 282, 512, 230));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(164, 211, 222, 218)), 3);
            for (int i = 0; i < 6; i++) d.DrawLine(pen, new Point(52 + 9 * i, 302 + i * 18), new Point(463 - 11 * i, 296 + i * 18));
        }
        var b = new RenderTargetBitmap(512, 512, 96, 96, PixelFormats.Pbgra32); b.Render(v); b.Freeze(); return b;
    }

    private static void Pump(int ms)
    {
        var f = new DispatcherFrame();
        var tick = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(ms) };
        tick.Tick += (_, _) => { tick.Stop(); f.Continue = false; };
        tick.Start(); Dispatcher.PushFrame(f);
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] events, int size);
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public Union Data; }
    [StructLayout(LayoutKind.Explicit)] private struct Union
    { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput
    { public int Dx, Dy; public uint MouseData, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput
    { public ushort VirtualKey, Scan; public uint Flags, Time; public IntPtr Extra; }
}
