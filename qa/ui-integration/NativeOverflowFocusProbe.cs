using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class NativeOverflowFocusProbe
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly List<string> _proof = new();

    [STATestMethod]
    public void ActualNarrowOverflowActionOpensTheOriginalFocusRoute()
    {
        var directory = Environment.GetEnvironmentVariable("MELOS_NATIVE_OVERFLOW_FOCUS_DIR") ??
            throw new InvalidOperationException("Isolated native focus test path is required.");
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/qa/melos-ui-integration-v142-20261209")
            throw new InvalidOperationException("Only an expendable GitHub-hosted desktop may run this test.");
        Directory.CreateDirectory(directory);
        var oldSettings = SettingsManager.Current;
        try
        {
            int monitors = GetSystemMetrics(80); // SM_CMONITORS; never provision or fake a display.
            _proof.Add($"Detected {monitors} real Windows display(s). No display or OS animation preference was changed.");
            Assert.IsTrue(monitors > 0, "No usable desktop fixture; the route cannot be certified.");
            SettingsManager.Current = new AppSettings();
            var app = new App();
            app.InitializeComponent();
            var startup = typeof(App).GetMethod("OnStartup", Hidden | BindingFlags.DeclaredOnly, null,
                [typeof(object), typeof(StartupEventArgs)], null)!.CreateDelegate<StartupEventHandler>(app);
            app.Startup -= startup;
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            App.Services.GetRequiredService<LocalizationService>().Apply(InterfaceLanguage.SimplifiedChinese);
            var service = App.Services.GetRequiredService<MediaSessionService>();
            // Match the already accepted narrow-WPF geometry witness. This is not claimed as real playback.
            var track = MediaSnapshot.Disconnected with
            {
                IsConnected = true, CanPlayPause = true, CanSeek = true, CanSkipPrevious = true, CanSkipNext = true,
                Title = "潮汐备忘录", Artist = "暮港声像", SourceId = "Spotify.exe", SourceName = "Spotify",
                Artwork = Album(), Position = 6_010_026, Duration = 9_998_262,
                PlaybackRate = 1, TimelineUpdatedAt = DateTimeOffset.UtcNow,
                Lyrics = new LyricsResult("Synthetic", LyricsTextParser.Parse("[00:00.00]留在这片潮声", durationSeconds: 196, filterInfoLines: false))
            };
            var snapshot = typeof(MediaSessionService).GetProperty(nameof(MediaSessionService.CurrentSnapshot))!;
            foreach (var byKeyboard in new[] { true, false })
            {
                string input = byKeyboard ? "keyboard" : "mouse";
                var prefs = DesktopCardSettings.Default with
                {
                    Style = DesktopCardStyle.FlagshipWidescreen, Scale = DesktopCardSettings.MinimumScale,
                    LyricsVisible = true, IsOpen = true, Left = 42, Top = 44, Topmost = false
                };
                SettingsManager.SetDesktopCardSettings(prefs);
                snapshot.SetValue(service, track);
                var card = App.Services.GetRequiredService<DesktopMusicCardWindow>();
                try
                {
                    card.ApplyDesktopCardSettings(prefs, reposition: false);
                    card.Left = 42; card.Top = 44; card.ShowActivated = true;
                    card.Show();card.Activate();
                    var apply = card.GetType().GetMethod("ApplySnapshot", Hidden)!;
                    apply.Invoke(card, [track]);Pump(380);apply.Invoke(card, [track]);Pump(340);
                    card.UpdateLayout();
                    var owner = new WindowInteropHelper(card).Handle;
                    Assert.IsTrue(owner != IntPtr.Zero && card.IsVisible && card.ActualWidth > 0, "No live card HWND.");
                    var more = (ButtonBase)card.FindName("WideStyleButton");
                    var displaced = (ButtonBase)card.FindName("WideFocusButton");
                    Assert.IsTrue(more.IsVisible && !displaced.IsVisible, "The test must really hit the overflow-only focus route.");
                    var popup = (Popup)card.FindName("StyleSwitcherPopup");
                    var focus = (ButtonBase)card.FindName("PopFocusLaunchButton");
                    Assert.IsTrue(NativeInput(card, more, byKeyboard), $"{input}: the real More button could not receive native input.");
                    Assert.IsTrue(popup.IsOpen && ReferenceEquals(popup.PlacementTarget, more) &&
                        focus.IsVisible && Equals(focus.Content, "专注模式"), $"{input}: incorrect original popup or missing action.");
                    Capture((FrameworkElement)popup.Child, Path.Combine(directory, $"{input}-actual-overflow-menu.png"));
                    _proof.Add($"{input}: native minimum-scale card ({card.ActualWidth:F0}×{card.ActualHeight:F0}); direct focus hidden; selected 专注模式 via the actual popup.");
                    Assert.IsTrue(NativeInput(card, focus, byKeyboard), $"{input}: the existing overflow action did not receive native input.");
                    Assert.IsFalse(popup.IsOpen, $"{input}: original menu did not dismiss after the action.");
                    var until = DateTime.UtcNow.AddSeconds(12);
                    do
                    {
                        var focusWindow = app.Windows.OfType<FocusLyricsWindow>().FirstOrDefault(w => w.IsVisible);
                        if (focusWindow is { } entered && FocusLyricsWindow.IsOpen &&
                            (new WindowInteropHelper(entered).Handle != IntPtr.Zero))
                        {
                            _proof.Add($"{input}: original visible FocusLyricsWindow opened ({entered.ActualWidth:F0}×{entered.ActualHeight:F0}); no render/content claim.");
                            break;
                        }
                        var picker = app.Windows.OfType<FocusDisplayTargetPickerWindow>().FirstOrDefault(w => w.IsVisible);
                        if (picker is { } displayPicker && new WindowInteropHelper(displayPicker).Handle != IntPtr.Zero)
                        {
                            _proof.Add($"{input}: reached actual visible display selector only; no Focus window claimed.");
                            Capture(displayPicker, Path.Combine(directory, $"{input}-actual-display-picker.png"));
                            break;
                        }
                        Pump(120);
                    } while (DateTime.UtcNow < until);
                    Assert.IsTrue(_proof.Any(line => line.StartsWith($"{input}: original visible") || line.StartsWith($"{input}: reached actual")),
                        $"{input}: no real display picker or visible Focus window was reached.");
                    Assert.IsTrue(card.IsVisible && card.IsLoaded && new WindowInteropHelper(card).Handle == owner,
                        $"{input}: original card did not survive the focus handoff.");
                    _proof.Add($"{input}: original desktop card HWND remained present and visible.");
                }
                finally
                {
                    FocusLyricsWindow.CloseCurrent();
                    foreach (var selector in app.Windows.OfType<FocusDisplayTargetPickerWindow>().ToList()) selector.Close();
                    if (card.IsLoaded) card.Close();
                    Pump(400);
                }
            }
        }
        finally
        {
            SettingsManager.Current = oldSettings;
            File.WriteAllLines(Path.Combine(directory,"overflow-focus-observations.txt"), _proof);
        }
    }

    private static bool NativeInput(Window card, ButtonBase button, bool keyboard)
    {
        if (!button.IsVisible || !button.IsEnabled) return false;
        var parent = new WindowInteropHelper(card).Handle;
        var source = (PresentationSource.FromVisual(button) as HwndSource)?.Handle ?? IntPtr.Zero;
        var foreground = GetForegroundWindow();
        if (parent == IntPtr.Zero || source == IntPtr.Zero || (foreground != parent && foreground != source)) return false;
        Input[] input;
        if (keyboard)
        {
            Keyboard.Focus(button); Pump(75);
            if (!button.IsKeyboardFocused) return false;
            input = [new() { Type = 1, Data = new Union { Key = new KeyInput { VKey = 0x20 } } },
                new() { Type = 1, Data = new Union { Key = new KeyInput { VKey = 0x20, Flags = 2 } } }];
        }
        else
        {
            var point = button.PointToScreen(new Point(button.ActualWidth/2,button.ActualHeight/2));
            if (!SetCursorPos((int)point.X,(int)point.Y)) return false;
            Pump(65);
            if (!button.IsMouseOver) return false;
            input = [new() { Type = 0, Data = new Union { Mouse = new MouseInput { Flags = 0x0002 } } },
                new() { Type = 0, Data = new Union { Mouse = new MouseInput { Flags = 0x0004 } } }];
        }
        var count = SendInput((uint)input.Length,input,Marshal.SizeOf<Input>());
        Assert.AreEqual((uint)input.Length,count,"Native input was not fully delivered; no routed or direct-handler substitute.");
        Pump(250);
        return true;
    }

    private static ImageSource Album()
    {
        var v=new DrawingVisual();
        using (var c=v.RenderOpen())
        {
            c.DrawRectangle(new SolidColorBrush(Color.FromRgb(30,41,54)),null,new Rect(0,0,512,512));
            c.DrawEllipse(new SolidColorBrush(Color.FromRgb(116,110,145)),null,new Point(224,222),130,130);
        }
        var bmp=new RenderTargetBitmap(512,512,96,96,PixelFormats.Pbgra32);bmp.Render(v);bmp.Freeze();return bmp;
    }

    private static void Capture(FrameworkElement element,string path)
    {
        element.UpdateLayout();
        var dpi=VisualTreeHelper.GetDpi(element);
        var image=new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth*dpi.DpiScaleX),
            (int)Math.Ceiling(element.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        image.Render(element);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(path);png.Save(output);
    }

    private static void Pump(int milliseconds)
    {
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromMilliseconds(milliseconds)};
        timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count,Input[] events,int size);
    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type;public Union Data; }
    [StructLayout(LayoutKind.Explicit)] private struct Union { [FieldOffset(0)] public MouseInput Mouse;[FieldOffset(0)] public KeyInput Key; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort VKey,Scan;public uint Flags,Time;public UIntPtr Extra; }
}
