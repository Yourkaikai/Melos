using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
[DoNotParallelize]
public sealed class NativeCardLyricsProbe
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly List<string> _observations = new();
    private readonly List<Shot> _shots = new();
    private string _out = "";
    private bool _candidate;
    private readonly record struct Place(string Name, double X, double Y, double Width, double Height);
    private sealed record Shot(string Name, int PixelWidth, int PixelHeight, double Dpi,
        Place[] Controls, string FilledGeometry, string HollowGeometry, string NonLyricPixelsSha256, bool HasBackplate);

    [STATestMethod]
    public void CaptureAndExerciseTheActualHiFiCardControls()
    {
        _out = Environment.GetEnvironmentVariable("MELOS_NATIVE_GLYPH_DIR") ?? throw new InvalidOperationException("Isolated QA output path required.");
        _candidate = Environment.GetEnvironmentVariable("MELOS_NATIVE_GLYPH_ROLE") == "candidate";
        Directory.CreateDirectory(_out);
        var original = SettingsManager.Current;
        SettingsManager.Current = new AppSettings();
        var app = new App();
        app.InitializeComponent();
        var startup = typeof(App).GetMethod("OnStartup", Hidden | BindingFlags.DeclaredOnly, null,
            new[] { typeof(object), typeof(StartupEventArgs) }, null)!.CreateDelegate<StartupEventHandler>(app);
        app.Startup -= startup;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var service = App.Services.GetRequiredService<MediaSessionService>();
        var now = DateTimeOffset.UtcNow;
        var track = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = false, CanPlayPause = true, CanSeek = true, CanSkipPrevious = true, CanSkipNext = true,
            Title = "潮汐备忘录", Artist = "暮港声像", SourceId = "Spotify.exe", SourceName = "Spotify",
            Artwork = Album(), Position = 32, Duration = 196, PlaybackRate = 1, TimelineUpdatedAt = now,
            Lyrics = new LyricsResult("Synthetic", LyricsTextParser.Parse("""
                [00:08.00]潮退后的暗礁
                [00:17.00]沿海慢慢亮起来
                [00:27.00]潮声落在窗沿
                [00:39.00]夜还替我留着一盏灯
                """, durationSeconds: 196, filterInfoLines: false))
        };
        var current = typeof(MediaSessionService).GetProperty(nameof(MediaSessionService.CurrentSnapshot))!;
        void Seed() => current.SetValue(service, track);
        void Apply(Window w) => w.GetType().GetMethod("ApplySnapshot", Hidden)!.Invoke(w, new object[] { track });
        bool? initialSystemAnimations = ReadWin32AnimationPreference();
        bool restoreRunnerAnimations = false;
        try
        {
            foreach (var (scale, label) in new[] { (1.0, "expanded-normal"), (0.80, "expanded-080") })
            {
                var prefs = FullPanelPresentationSettings.Default with
                    { LyricsVisible = true, PanelScale = scale, StayOpen = true, MotionIntensityPercent = 100 };
                SettingsManager.SetFullPanelPresentationSettings(prefs);
                Seed();
                var w = App.Services.GetRequiredService<TaskbarFullPanelWindow>();
                try
                {
                    Prepare(w, Apply);
                    var t = Toggle(w, "PanelLyricsToggle");
                    var ids = new[] { "PreviousButton", "PlayButton", "NextButton", "PanelLyricsToggle", "PlaybackTimeHost", "AudioPopoverButton", "PanelMoreButton" };
                    StaticShots(w, t, ids, label, visible => SettingsManager.SetFullPanelPresentationSettings(
                        SettingsManager.Current.FullPanelPresentation with { LyricsVisible = visible }));
                    if (_candidate && scale == 1)
                    {
                        // Keep all comparison captures at the same OS preference. Change it only inside the timed exercise.
                        if (Environment.GetEnvironmentVariable("MELOS_NATIVE_GLYPH_CI") == "true" &&
                            initialSystemAnimations == false && !SystemParameters.ClientAreaAnimation)
                            restoreRunnerAnimations = TrySetWin32AnimationPreference(true, "enable isolated animation capture");
                        try
                        {
                            Exercise(w, t, label, () => SettingsManager.Current.FullPanelPresentation.LyricsVisible,
                                visible => SettingsManager.SetFullPanelPresentationSettings(
                                    SettingsManager.Current.FullPanelPresentation with { LyricsVisible = visible }));
                            ExerciseReduced(w, t, prefs);
                        }
                        finally
                        {
                            if (restoreRunnerAnimations && initialSystemAnimations.HasValue)
                            {
                                bool initial = initialSystemAnimations.Value;
                                TrySetWin32AnimationPreference(initial, "restore runner animation preference before static comparisons");
                                restoreRunnerAnimations = ReadWin32AnimationPreference() != initial || SystemParameters.ClientAreaAnimation != initial;
                                Assert.IsFalse(restoreRunnerAnimations, "Must restore the matched static-capture animation preference.");
                            }
                        }
                    }
                }
                finally { w.Close(); Pump(55); }
            }

            foreach (var (style, label, name, ids) in new[]
            {
                (DesktopCardStyle.PortraitVinyl, "desktop-portrait", "LyricsToggleButton",
                    new[] { "PreviousButton", "PlayButton", "NextButton", "LyricsToggleButton", "StyleButton", "PinButton", "FocusModeButton", "CloseButton" }),
                (DesktopCardStyle.FlagshipWidescreen, "desktop-wide", "WideLyricsToggleButton",
                    new[] { "WidePrevButton", "WidePlayButton", "WideNextButton", "WideLyricsToggleButton", "WideStyleButton", "WidePinButton", "WideFocusButton", "WideCloseButton" })
            })
            {
                var prefs = DesktopCardSettings.Default with { Style = style, LyricsVisible = true, Left = 40, Top = 48, Topmost = false };
                SettingsManager.SetDesktopCardSettings(prefs);
                Seed();
                var w = App.Services.GetRequiredService<DesktopMusicCardWindow>();
                try
                {
                    w.ApplyDesktopCardSettings(prefs, reposition: false);
                    Prepare(w, Apply);
                    var t = Toggle(w, name);
                    StaticShots(w, t, ids, label, visible => SettingsManager.SetDesktopCardSettings(
                        SettingsManager.Current.DesktopCard with { LyricsVisible = visible }));
                    var sibling = (CheckBox)w.FindName(name == "LyricsToggleButton" ? "WideLyricsToggleButton" : "LyricsToggleButton");
                    CheckDesktopSpace(w, t, sibling, label);
                    if (_candidate)
                    {
                        if (style == DesktopCardStyle.PortraitVinyl)
                        {
                            // The actual hit box remains a mouse route, after returning to a confirmed unchecked state.
                            SettingsManager.SetDesktopCardSettings(SettingsManager.Current.DesktopCard with { LyricsVisible = false });
                            Pump(235);
                            Activate(w, t, label, viaKeyboard: false);
                            Assert.IsTrue(SettingsManager.Current.DesktopCard.LyricsVisible && t.IsChecked == true && sibling.IsChecked == true,
                                "Desktop click must confirm settings and synchronize the other style.");
                        }
                        Pump(250);
                        AssertGlyph(t, on: true);
                        if (style == DesktopCardStyle.FlagshipWidescreen)
                        {
                            // Existing style-popup action routes into the same persisted state, not a second optimistic setter.
                            var popupAction = (Button)w.FindName("PopLyricsToggleButton");
                            typeof(ButtonBase).GetMethod("OnClick", Hidden)!.Invoke(popupAction, null);
                            Assert.IsFalse(SettingsManager.Current.DesktopCard.LyricsVisible);
                            Assert.IsTrue(t.IsChecked == false && sibling.IsChecked == false);
                            _observations.Add(label + ": real style-popup command confirmed and synchronized both checkbox states");
                        }
                        File.WriteAllText(System.IO.Path.Combine(_out, label + "-automation.txt"), $"{Peer(t).GetAutomationControlType()} {ReadToggle(t).ToggleState}");
                    }
                }
                finally { w.Close(); Pump(55); }
            }
        }
        finally
        {
            SettingsManager.Current = original;
            if (restoreRunnerAnimations && initialSystemAnimations.HasValue)
                TrySetWin32AnimationPreference(initialSystemAnimations.Value, "restore runner animation preference");
            File.WriteAllText(System.IO.Path.Combine(_out, "rectangles-and-pixels.json"), JsonSerializer.Serialize(_shots));
            File.WriteAllLines(System.IO.Path.Combine(_out, "native-observations.txt"), _observations);
        }
    }

    private void CheckDesktopSpace(Window w, CheckBox t, CheckBox sibling, string label)
    {
        bool observed = false, consumedAtWindow = false;
        KeyEventHandler inspect = (_, args) =>
        {
            if (args.Key != Key.Space) return;
            observed = true;
            consumedAtWindow = args.Handled;
        };
        w.AddHandler(Keyboard.PreviewKeyDownEvent, inspect, handledEventsToo: true);
        try
        {
            Activate(w, t, label, viaKeyboard: true);
            bool confirmed = SettingsManager.Current.DesktopCard.LyricsVisible;
            _observations.Add($"{label}: Space preview reached={observed}, consumed by window={consumedAtWindow}, setting={confirmed}, checked={t.IsChecked}, sibling={sibling.IsChecked}");
            Assert.IsTrue(observed);
            Assert.AreEqual(!_candidate, consumedAtWindow, "V1.4.2 intercepted Space even when the lyrics checkbox had focus.");
            Assert.AreEqual(_candidate, confirmed, "Only the candidate must allow a focused lyrics checkbox to confirm Space.");
            AssertGlyph(t, on: confirmed);
            Assert.AreEqual(confirmed, sibling.IsChecked == true);
            Assert.AreSame(t, Keyboard.FocusedElement);
        }
        finally { w.RemoveHandler(Keyboard.PreviewKeyDownEvent, inspect); }
    }

    private static void Prepare(Window w, Action<Window> apply)
    {
        w.Left = 40; w.Top = 48; w.ShowActivated = true;
        w.Show(); w.Activate();
        apply(w); Pump(355); apply(w);
        w.UpdateLayout();
    }

    private static CheckBox Toggle(Window w, string name)
    {
        Assert.IsInstanceOfType<CheckBox>(w.FindName(name));
        var box = (CheckBox)w.FindName(name);
        Assert.IsTrue(box.IsVisible && box.IsEnabled, name + " real card control must be interactive.");
        box.ApplyTemplate();
        return box;
    }

    private static Path Glyph(CheckBox t, string name) => (Path)t.Template.FindName(name, t);
    private static AutomationPeer Peer(CheckBox t) =>
        UIElementAutomationPeer.CreatePeerForElement(t) ?? throw new InvalidOperationException("No WPF automation peer");
    private static IToggleProvider ReadToggle(CheckBox t) =>
        (IToggleProvider)(Peer(t).GetPattern(PatternInterface.Toggle) ?? throw new InvalidOperationException("Native toggle pattern lost"));
    private static bool Animated(Path path) => DependencyPropertyHelper.GetValueSource(path, UIElement.OpacityProperty).IsAnimated;

    private void StaticShots(Window w, CheckBox t, string[] ids, string label, Action<bool> change)
    {
        SetCursorPos(1, 1);
        change(true); Pump(220);
        AssertGlyph(t, on: true);
        bool hasPill = t.Template.FindName("CheckedPill", t) is UIElement pill && pill.Opacity > 0;
        Assert.AreEqual(!_candidate, hasPill, "Control-only positive control: V1.4.2 has the pill; candidate removes it.");
        if (_candidate)
            Assert.IsNull(t.Template.FindName("HoverSheen", t), "The glyph must not paint a mouse halo either.");
        Snapshot(w, t, ids, label + "-on", hasPill);
        change(false); Pump(240);
        AssertGlyph(t, on: false);
        Snapshot(w, t, ids, label + "-off", false);
    }

    private static void AssertGlyph(CheckBox t, bool on)
    {
        Assert.AreEqual(on, t.IsChecked == true);
        Assert.AreEqual(on ? Visibility.Visible : Visibility.Collapsed, Glyph(t, "LyricsFilledGlyph").Visibility);
        Assert.AreEqual(on ? Visibility.Collapsed : Visibility.Visible, Glyph(t, "LyricsBubble").Visibility);
        Assert.AreEqual(AutomationControlType.CheckBox, Peer(t).GetAutomationControlType());
        Assert.AreEqual(on ? ToggleState.On : ToggleState.Off, ReadToggle(t).ToggleState);
        Assert.IsNotNull(t.FocusVisualStyle, "Keep the stock keyboard focus visual.");
    }

    private void Exercise(Window w, CheckBox t, string label, Func<bool> read, Action<bool> change)
    {
        // Reject before publication, through the same actual WPF toggle entry and unchanged real readback.
        var writer = t.GetType().GetProperty("WriteVisibility", Hidden) ?? throw new InvalidOperationException("Wrong candidate control");
        object? real = writer.GetValue(t);
        int attempts = 0;
        try
        {
            writer.SetValue(t, (Action<bool>)(_ => { attempts++; throw new InvalidOperationException("Synthetic rejection"); }));
            ReadToggle(t).Toggle();
            Assert.IsFalse(read());
            AssertGlyph(t, on: false);
            Assert.IsFalse(Animated(Glyph(t, "LyricsFilledGlyph")));
            Assert.AreEqual(1, attempts);
        }
        finally { writer.SetValue(t, real); }

        // Read native WPF opacity changes, not just the fact that an animation property was assigned.
        var path = Glyph(t, "LyricsFilledGlyph");
        var opacityDescriptor = DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(Path))!;
        var stopwatch = Stopwatch.StartNew();
        var samples = new List<(double Ms, double Alpha)>();
        EventHandler observed = (_, _) => samples.Add((stopwatch.Elapsed.TotalMilliseconds, path.Opacity));
        opacityDescriptor.AddValueChanged(path, observed);
        try
        {
            ReadToggle(t).Toggle();
            Assert.IsTrue(read());
            AssertGlyph(t, on: true);
            double steady = (double)path.GetAnimationBaseValue(UIElement.OpacityProperty);
            var systemMotion = MotionPolicy.ResolveCurrent();
            bool allowsAnimation = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
            var panelMotion = (MotionProfile)w.GetType().GetMethod("ResolvePanelMotion", Hidden)!.Invoke(w, null)!;
            var inheritedStrength = AFMediaBar.Components.GlassControlMotion.GetMotionStrength(t);
            _observations.Add($"{label}: render gates loaded={t.IsLoaded}, visible={t.IsVisible}, system={systemMotion.Mode}, panel={panelMotion.Mode}, strength={inheritedStrength:F2}, intent={SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent}, glyph={path.Visibility}");
            if (allowsAnimation)
            {
                // WPF's active-property flag need not be set before the first render tick. Observe real rendered values.
                Assert.IsTrue(t.IsLoaded && t.IsVisible && systemMotion.UseTransitions && panelMotion.UseTransitions &&
                    inheritedStrength > 0, "The motion capture fixture did not reach the awake, enabled appearance.");
                var frameSamples = new List<(double Ms, double Alpha)>();
                bool captured = false;
                for (int i = 0; i < 10 && !captured; i++)
                {
                    Pump(10);
                    double current = path.Opacity;
                    frameSamples.Add((stopwatch.Elapsed.TotalMilliseconds, current));
                    // Demand actual interpolation, not just the configured start alpha or a delayed step.
                    if (current < steady - 0.04 && current > steady * 0.15)
                    {
                        Save(w, "native-confirmation-01-middle");
                        _observations.Add($"{label}: native frame at alpha={current:F3}, steady={steady:F3}");
                        captured = true;
                    }
                }
                _observations.Add($"{label}: glyphSamplesDueToNativeClock=" + string.Join(",", samples.Select(s => $"{s.Ms:F1}:{s.Alpha:F3}")));
                _observations.Add($"{label}: sampled animated opacity at dispatcher ticks=" + string.Join(",", frameSamples.Select(s => $"{s.Ms:F1}:{s.Alpha:F3}")));
                Assert.IsTrue(captured, "No interpolated native glyph frame was measured after a confirmed toggle.");
            }
            else
            {
                Assert.IsFalse(Animated(path));
                _observations.Add($"{label}: runner prohibited animation; steady state verified, animation frames not claimed");
            }
            Pump(260);
            Assert.IsFalse(Animated(path), "No animation clock may survive the finite confirm motion.");
            Save(w, "native-confirmation-02-rest");
        }
        finally { opacityDescriptor.RemoveValueChanged(path, observed); }

        // An actual native pointer and Space should work through the exact named control.
        change(false); Pump(210);
        Activate(w, t, label, viaKeyboard: false);
        Assert.IsTrue(read()); AssertGlyph(t, on: true);
        Activate(w, t, label, viaKeyboard: true);
        Assert.IsFalse(read()); AssertGlyph(t, on: false);
        Assert.AreSame(t, Keyboard.FocusedElement, "Keyboard input lost the original lyrics focus.");

        // Native checkbox explicitly accepts + and -, including the numpad; these are state requests, not blind toggles.
        if (TryKeyboard(w, t, 0x6B))
        {
            Assert.IsTrue(read(), "Native numpad + failed");
            Assert.IsTrue(TryKeyboard(w, t, 0x6D));
            Assert.IsFalse(read(), "Native numpad - failed");
            _observations.Add($"{label}: native keypad plus/minus stay explicit");
        }
        else
        {
            RouteKey(w, t, Key.Add);
            Assert.IsTrue(read(), "Routed numpad + failed");
            RouteKey(w, t, Key.Subtract);
            Assert.IsFalse(read(), "Routed numpad - failed");
            _observations.Add($"{label}: routed WPF keypad plus/minus (not native foreground injection)");
        }
    }

    private void ExerciseReduced(Window w, CheckBox t, FullPanelPresentationSettings prefs)
    {
        SettingsManager.SetFullPanelPresentationSettings(prefs with { MotionIntensityPercent = 0, LyricsVisible = false });
        Pump(250); AssertGlyph(t, on: false);
        ReadToggle(t).Toggle();
        AssertGlyph(t, on: true);
        var path = Glyph(t, "LyricsFilledGlyph");
        Assert.IsFalse(Animated(path), "Real full panel motion=0 must be instant.");
        Assert.AreEqual((double)path.GetAnimationBaseValue(UIElement.OpacityProperty), path.Opacity);
        Save(w, "native-reduced-immediate");
        _observations.Add("expanded-normal: confirmed with actual panel motion=0 without an animation clock");
        if (Environment.GetEnvironmentVariable("MELOS_NATIVE_GLYPH_CI") == "true" && SystemParameters.ClientAreaAnimation)
        {
            SettingsManager.SetFullPanelPresentationSettings(prefs with { LyricsVisible = false });
            Pump(170);
            if (TrySetWin32AnimationPreference(false, "exercise real Windows reduced motion"))
            {
                try
                {
                    Assert.IsFalse(SystemParameters.ClientAreaAnimation, "The disposable runner did not acknowledge the system setting.");
                    ReadToggle(t).Toggle();
                    AssertGlyph(t, on: true);
                    Assert.IsFalse(Animated(path), "Windows reduced motion must produce an instant stable glyph.");
                    _observations.Add("expanded-normal: Windows ClientAreaAnimation=false verified through real native toggle");
                }
                finally { TrySetWin32AnimationPreference(true, "restore pre-check runner preference"); }
            }
        }
        else if (ReadWin32AnimationPreference() == false && !SystemParameters.ClientAreaAnimation)
        {
            // Even without permission to flip the policy, keep a real reduced-motion control test at normal app strength.
            SettingsManager.SetFullPanelPresentationSettings(prefs with { MotionIntensityPercent = 100, LyricsVisible = false });
            Pump(185);
            ReadToggle(t).Toggle();
            AssertGlyph(t, on: true);
            Assert.IsFalse(Animated(path));
            _observations.Add("expanded-normal: existing Win32 ClientAreaAnimation=false at app motion=100, no glyph clock");
        }
    }

    private void Activate(Window w, CheckBox t, string label, bool viaKeyboard)
    {
        if (viaKeyboard && TryKeyboard(w, t, 0x20))
        {
            _observations.Add($"{label}: Win32 SendInput Space on the actual focused WPF checkbox");
            return;
        }
        if (!viaKeyboard && TryMouse(w, t))
        {
            _observations.Add($"{label}: Win32 SendInput left click on the actual WPF hit box");
            return;
        }
        if (viaKeyboard)
        {
            RouteKey(w, t, Key.Space);
            _observations.Add($"{label}: routed WPF Space on the actual focused checkbox (no native foreground input)");
        }
        else
        {
            typeof(ToggleButton).GetMethod("OnClick", Hidden)!.Invoke(t, null);
            Pump(65);
            _observations.Add($"{label}: native WPF OnClick fallback, not a foreground pointer/hit-test");
        }
    }

    private static bool TryMouse(Window w, CheckBox t)
    {
        if (!Foreground(w)) return false;
        var p = t.PointToScreen(new Point(t.ActualWidth / 2, t.ActualHeight / 2));
        if (!SetCursorPos((int)p.X, (int)p.Y)) return false;
        Pump(42);
        return t.IsMouseOver && Foreground(w) &&
            Send(new Input { Type = 0, Data = new Union { Mouse = new MouseInput { Flags = 0x0002 } } },
                new Input { Type = 0, Data = new Union { Mouse = new MouseInput { Flags = 0x0004 } } });
    }

    private static bool TryKeyboard(Window w, CheckBox t, ushort key)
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

    private static void RouteKey(Window w, CheckBox t, Key key)
    {
        w.Activate(); Keyboard.Focus(t);
        var source = PresentationSource.FromVisual(t) ?? throw new InvalidOperationException("Missing presentation source.");
        foreach (var (preview, routed) in new[]
        {
            (Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent), (Keyboard.PreviewKeyUpEvent, Keyboard.KeyUpEvent)
        })
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = preview, Source = t };
            t.RaiseEvent(args);
            if (args.Handled) continue;
            args.RoutedEvent = routed;
            t.RaiseEvent(args);
        }
        Pump(90);
    }

    private static bool Foreground(Window w) => new WindowInteropHelper(w).Handle is { } hwnd && hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

    private void Snapshot(Window w, CheckBox t, string[] ids, string name, bool backplate)
    {
        var bmp = Save(w, name);
        _observations.Add($"{name}: stationary capture preference: win32={ReadWin32AnimationPreference()}, wpf={SystemParameters.ClientAreaAnimation}");
        var geometry = ids.Select(id => w.FindName(id) is FrameworkElement e && e.IsVisible
            ? Relative(w, e, id) : new Place(id, 0, 0, 0, 0)).ToArray();
        var slot = Relative(w, t, t.Name);
        int stride = bmp.PixelWidth * 4;
        byte[] pixels = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(pixels, stride, 0);
        double scale = bmp.DpiX / 96;
        int left = Math.Clamp((int)Math.Floor(slot.X * scale) - 3, 0, bmp.PixelWidth);
        int right = Math.Clamp((int)Math.Ceiling((slot.X + slot.Width) * scale) + 3, 0, bmp.PixelWidth);
        int top = Math.Clamp((int)Math.Floor(slot.Y * scale) - 3, 0, bmp.PixelHeight);
        int bottom = Math.Clamp((int)Math.Ceiling((slot.Y + slot.Height) * scale) + 3, 0, bmp.PixelHeight);
        for (int row = top; row < bottom; row++) Array.Clear(pixels, row * stride + left * 4, (right - left) * 4);
        _shots.Add(new(name, bmp.PixelWidth, bmp.PixelHeight, bmp.DpiX, geometry,
            Glyph(t, "LyricsFilledGlyph").Data.ToString(CultureInfo.InvariantCulture),
            Glyph(t, "LyricsBubble").Data.ToString(CultureInfo.InvariantCulture),
            Convert.ToHexString(SHA256.HashData(pixels)), backplate));
    }

    private static Place Relative(Window root, FrameworkElement item, string name)
    {
        var rect = item.TransformToAncestor(root).TransformBounds(new Rect(new Point(0, 0), item.RenderSize));
        return new(name, Math.Round(rect.X, 3), Math.Round(rect.Y, 3), Math.Round(rect.Width, 3), Math.Round(rect.Height, 3));
    }

    private RenderTargetBitmap Save(Window w, string name)
    {
        w.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(w);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(w.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(w);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(System.IO.Path.Combine(_out, name + ".png"));
        encoder.Save(fs);
        return bmp;
    }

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

    private static bool? ReadWin32AnimationPreference() =>
        GetSystemPreference(0x1042, 0, out int value, 0) ? value != 0 : null;

    private bool TrySetWin32AnimationPreference(bool enabled, string reason)
    {
        bool ok = SetSystemPreference(0x1043, 0, new IntPtr(enabled ? 1 : 0), 2);
        int error = ok ? 0 : Marshal.GetLastWin32Error();
        Pump(140);
        bool? live = ReadWin32AnimationPreference();
        if (live == enabled && SystemParameters.ClientAreaAnimation != enabled)
        {
            // A test host can miss a broadcast. Only refresh the cached native read; never forge it.
            typeof(SystemParameters).GetMethod("InvalidateCache", BindingFlags.Static | BindingFlags.NonPublic, null,
                new[] { typeof(int) }, null)?.Invoke(null, new object[] { 0x1043 });
        }
        _observations.Add($"Win32 motion {reason}: request={enabled}, returned={ok}, error={error}, read={live}, WPF={SystemParameters.ClientAreaAnimation}, highContrast={SystemParameters.HighContrast}");
        return ok;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemPreference(uint action, uint data, IntPtr value, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPreference(uint action, uint data, out int value, uint flags);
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
