using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.ViewModels.Windows;
using Microsoft.Extensions.DependencyInjection;
using AFMediaBar.Views.Pages;
using AFMediaBar.Resources;

internal static class Program
{
    private static readonly TimeSpan NegativeDwell = TimeSpan.FromMilliseconds(2080);
    private const string Song = "Melos QA stationery media";
    private const string Version = "wheel-hover-native";
    private sealed record Observation(string Label, bool Open, bool Native, int OpenCount, string? Text,
        bool OwnerEnabled, int Delay, long ObservedMs, bool RetainedHover);
    private static void Say(string label, object v) => Console.WriteLine("WHEEL_QA " + JsonSerializer.Serialize(new { label, v }));
    private static void Check(bool b, string why)
    {
        if (!b) throw new InvalidOperationException(why);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" || args.Length != 1 ||
            Environment.GetEnvironmentVariable("AFMEDIABAR_DATA_DIR") is not { Length: > 0 })
            return 2;
        var app = new App();
        app.InitializeComponent();
        const BindingFlags own = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        app.Startup -= typeof(App).GetMethod("OnStartup", own)!.CreateDelegate<StartupEventHandler>(app);
        app.Exit -= typeof(App).GetMethod("OnExit", own)!.CreateDelegate<ExitEventHandler>(app);
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            int result = 0;
            try { await Run(args[0]); }
            catch (Exception x) { Console.Error.WriteLine(x); result = 1; }
            finally { app.Shutdown(result); }
        }), DispatcherPriority.Normal);
        return app.Run();
    }

    private static async Task Run(string mode)
    {
        bool stock = mode == "stock", restartedOff = mode == "restart-off", restartedOn = mode == "restart-on";
        Check(stock || mode is "live" or "tray" || restartedOff || restartedOn, "Unknown QA mode");
        using var persist = new SettingsPersistenceService();
        persist.Initialize();
        using var localization = new LocalizationService();
        localization.Apply(InterfaceLanguage.SimplifiedChinese);
        var vm = new InteractionViewModel(localization);
        Check(vm.WheelHintsEnabled == !restartedOff, "Persisted setting or missing-value default did not reconstruct correctly");
        SettingsManager.Current.TaskbarExperience = SettingsManager.Current.TaskbarExperience with
        {
            HoverLayerEnabled = false
        };
        SettingsManager.SetInteractionSettings(SettingsManager.Current.Interaction with
        {
            PrimaryWheelAction = WheelAction.PreviousNext,
            ChordWheelAction = WheelAction.SwitchMediaSource,
            Modifier = InteractionModifier.Shift
        });
        var page = new InteractionPage(vm);
        var frame = new Frame { NavigationUIVisibility = System.Windows.Navigation.NavigationUIVisibility.Hidden, Content = page };
        var settingsWindow = NewWindow("Melos actual interaction page", frame, 350, 38, 615, 618);
        settingsWindow.Show();
        await settingsWindow.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        foreach (var group in LogicalDescendants<SettingsGroup>(page))
        {
            group.ApplyTemplate();
            if (group.Template?.FindName("GroupExpander", group) is Expander foldout) foldout.IsExpanded = true;
        }
        settingsWindow.UpdateLayout();
        var toggle = LogicalDescendants<ToggleButton>(page).SingleOrDefault(t =>
            BindingOperations.GetBindingExpression(t, ToggleButton.IsCheckedProperty)?.ParentBinding.Path.Path == "ViewModel.WheelHintsEnabled")
            ?? throw new InvalidOperationException("Missing the released interaction settings toggle");
        var row = LogicalDescendants<SettingsRow>(page).FirstOrDefault(x => ReferenceEquals(x.Content, toggle));
        Check(row?.Title == Translations.Get("Interaction.Row.WheelHints.Title"), "Incorrect settings row");
        toggle.BringIntoView();
        await settingsWindow.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        Check(toggle.IsLoaded && toggle.IsEnabled && toggle.IsChecked == vm.WheelHintsEnabled, "Released settings toggle did not render/bind");
        Say("settings-page", new { mode, row = row!.Title, toggle = toggle.GetType().FullName, value = toggle.IsChecked, os = Environment.OSVersion.VersionString, version=Version });

        if (mode == "tray")
        {
            await CheckTray(settingsWindow, toggle, vm);
            return;
        }

        var media = new TaskBarMediaControl();
        var host = NewWindow("Melos original capsule in owned Win32 window", media, 20, 80, 320, 360);
        host.Show();
        host.Activate();
        media.UpdateSongInfo(Connected());
        media.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
        await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        await Task.Delay(420);
        var art = Element(media, "SongImageBorder");
        var title = Element(media, "SongInfoStackPanel");
        var handle = new WindowInteropHelper(host).Handle;
        var initialWidth = media.ActualWidth;
        Check(handle != 0 && IsWindowVisible(handle) && initialWidth > 0, "Hosted capsule did not render");
        var primary = WheelTooltipPolicy.BuildHint(WheelGestureSlot.Primary, InteractionModifier.Shift,
            WheelTooltipPolicy.BuildActionName(WheelAction.PreviousNext));
        var chord = WheelTooltipPolicy.BuildHint(WheelGestureSlot.Chord, InteractionModifier.Shift,
            WheelTooltipPolicy.BuildActionName(WheelAction.SwitchMediaSource));

        if (restartedOff || restartedOn)
        {
            await ExpectWheel(host, title, primary, restartedOn, "restart-title");
            await ExpectWheel(host, art, primary, restartedOn, "restart-artwork");
            if (restartedOff)
            {
                await Flip(toggle, vm, true);
                persist.Flush();
                Check(File.Exists(persist.SettingsPath), "Expected normal settings file after re-enabling");
            }
            return;
        }

        await ExpectWheel(host, title, primary, true, "taskbar-title-on");
        await ExpectWheel(host, art, primary, true, "taskbar-art-on");
        // Change the real XAML ToggleButton by its automation provider without moving the mouse;
        // this independently observes what happens to the already visible artwork bubble.
        var before = Cursor();
        var previousTip = (ToolTip)art.ToolTip;
        var originalPopup = NativePopup(previousTip);
        Check(originalPopup != 0 && originalPopup != handle, "Did not witness a separate native popup before live disable");
        await Flip(toggle, vm, false);
        Check(Cursor().Equals(before) && art.IsMouseOver, "Live flip moved out of the original artwork target");
        await Task.Delay(180);
        Say("off-while-pointer-stays", new { native = NativeOpen(previousTip), originalPopupVisible = IsWindowVisible(originalPopup), previousTip.IsOpen, art.IsMouseOver });
        if (!stock)
        {
            var limit = Stopwatch.StartNew();
            while (IsWindowVisible(originalPopup) && limit.ElapsedMilliseconds < 250) await Task.Delay(20);
            Check(!previousTip.IsOpen && !IsWindowVisible(originalPopup), "The native wheel popup survived disabling");
        }
        await ExpectWheel(host, title, primary, stock, "taskbar-title-off");
        await ExpectWheel(host, art, primary, stock, "taskbar-art-off");
        persist.Flush();
        Check(File.Exists(persist.SettingsPath), "Normal SettingsPersistenceService did not create a profile");
        if (stock)
        {
            Say("stock-reproduced", new { mode, positiveControl = "normal pointer hover opens despite the real toggle now off" });
            return;
        }

        // A normal pointer enter schedules a 1,500 ms popup. Disable with the pointer still
        // parked before that deadline; the real framework Opening event must be handled.
        await Flip(toggle, vm, true);
        await MoveAway(host);
        var armClock = Stopwatch.StartNew();
        var armedPoint = await Park(host, art);
        Check(!((ToolTip)art.ToolTip).IsOpen && armClock.ElapsedMilliseconds < 1000, "Could not arm a pending native hover");
        int nativeRequests = 0;
        bool aborted = false;
        void ObserveLateRequest(object _, ToolTipEventArgs e) { nativeRequests++; aborted |= e.Handled; }
        var lateRequest = new ToolTipEventHandler(ObserveLateRequest);
        art.AddHandler(ToolTipService.ToolTipOpeningEvent, lateRequest, handledEventsToo: true);
        try
        {
            await Flip(toggle, vm, false);
            Check(armClock.ElapsedMilliseconds < 1300 && Cursor().Equals(armedPoint), "The settings change missed the queued hover");
            var waiting = await ObserveParked(art, "queued-native-hover-off", NegativeDwell);
            Check(nativeRequests == 1 && aborted && waiting.OpenCount == 0 && !waiting.Native && waiting.RetainedHover,
                "A tooltip queued by the real pointer escaped the late owner gate");
            Say("queued-native-hover-cancelled", new { nativeRequests, aborted, dwellMs=waiting.ObservedMs });
        }
        finally { art.RemoveHandler(ToolTipService.ToolTipOpeningEvent, lateRequest); }

        await MoveAway(host);
        await Park(host, art);
        KeyShift(down: true);
        try
        {
            var protectedOff = await ObserveParked(art, "chord-off", NegativeDwell);
            Check(!protectedOff.Native && !protectedOff.Open, "Real Shift re-opened a disabled hint");
        }
        finally { KeyShift(down: false); }

        int wheelEvents = 0;
        media.WheelRequested += (_, e) => { if (e.Delta != 0) wheelEvents++; };
        await MoveAway(host);
        await Park(host, art);
        MouseWheel();
        await Task.Delay(200);
        Check(wheelEvents == 1, "Disabling hints blocked the actual unrelated wheel gesture");
        Say("actual-wheel-still-works", new { wheelEvents, hintOff = SettingsManager.Current.Interaction.DisableWheelHints });

        await Flip(toggle, vm, true);
        await ExpectWheel(host, art, primary, true, "live-again-artwork");
        await MoveAway(host);
        await Park(host, art);
        KeyShift(down: true);
        try
        {
            var chordOn = await ObserveParked(art, "chord-on", NegativeDwell);
            Check(chordOn.Native && chordOn.Text == chord, "Enabled chord no longer showed its bound text");
        }
        finally { KeyShift(down: false); }

        // The disconnected note's click/setting hint is not a wheel-action tooltip.
        await Flip(toggle, vm, false);
        await MoveAway(host);
        media.UpdateSongInfo(MediaSnapshot.Disconnected);
        await WaitLayout(host);
        await ExpectWheel(host, art, Translations.Get("Taskbar.Idle.Tooltip"), true, "generic-idle-note-off");
        await Flip(toggle, vm, true);
        await ExpectWheel(host, art, Translations.Get("Taskbar.Idle.Tooltip"), true, "generic-idle-note-on");

        // Verify the very same production control in two more released layout paths.
        await MoveAway(host);
        media.UpdateSongInfo(Connected());
        media.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical, 100, 56);
        await WaitLayout(host);
        Check(!title.IsVisible, "The narrow vertical fixture did not select the artwork-only branch");
        await ExpectContains(host, art, Song, "compact-metadata-on");
        await Flip(toggle, vm, false);
        await ExpectContains(host, art, Song, "compact-metadata-off");
        await MoveAway(host);
        media.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical, 100, 120);
        await WaitLayout(host);
        Check(title.IsVisible, "Wide vertical fixture did not expose the title");
        await ExpectWheel(host, title, primary, false, "wide-vertical-title-off");
        await ExpectWheel(host, art, primary, false, "wide-vertical-art-off");
        await Flip(toggle, vm, true);
        await ExpectWheel(host, title, primary, true, "wide-vertical-title-on");
        await ExpectWheel(host, art, primary, true, "wide-vertical-art-on");

        await MoveAway(host);
        media.ApplyLayout(WindowMode.DynamicIsland, LayoutOrientation.Horizontal, 100, 100);
        await WaitLayout(host);
        await ExpectWheel(host, title, primary, true, "dynamic-island-title-on");
        await ExpectWheel(host, art, primary, true, "dynamic-island-art-on");
        await Flip(toggle, vm, false);
        await ExpectWheel(host, title, primary, false, "dynamic-island-title-off");
        await ExpectWheel(host, art, primary, false, "dynamic-island-art-off");
        persist.Flush();
        Check(File.Exists(persist.SettingsPath) && !vm.WheelHintsEnabled, "Settings file wasn't left off for a new process");
        Say("candidate-pass", new { mode, noDesktopShellHosting = true, physicalInput = "OS cursor hit tests and real native popup HWND" });
    }

    private static async Task OpenOwnTrayOverflow(nint shell, XY nativeBoundsCenter)
    {
        XY? overflow = null;
        string[] witness=[];
        try
        {
            (overflow, witness) = await Task.Run(() => FindOverflow(shell, nativeBoundsCenter)).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception e) when (e is TimeoutException or COMException or ElementNotAvailableException)
        {
            Say("tray-overflow", new { openedAttempt=false, reason=e.GetType().Name });
        }

        if (overflow is not XY button)
        {
            Say("tray-overflow", new { openedAttempt=false, uia=witness });
            return;
        }
        _ = GetWindowThreadProcessId(shell, out uint wantPid);
        _ = GetWindowThreadProcessId(WindowFromPoint(button), out uint atPoint);
        if (wantPid == 0 || atPoint != wantPid || !SetCursorPos(button.X, button.Y) || !Cursor().Equals(button))
        {
            Say("tray-overflow", new { openedAttempt=false, uia=witness, reason="The actual Explorer button was not the native cursor target" });
            return;
        }
        var clicks = new []
        {
            new NativeInput { Type=0, U=new() { Mouse=new() { Flags=2 } } },
            new NativeInput { Type=0, U=new() { Mouse=new() { Flags=4 } } },
        };
        Check(SendInput(2, clicks, Marshal.SizeOf<NativeInput>()) == 2, "Could not click Explorer's verified hidden-icons button");
        await Task.Delay(520);
        Say("tray-overflow", new { openedAttempt=true, uia=witness, point=button });
    }

    private static (XY? Target, string[] Witness) FindOverflow(nint shell, XY initial)
    {
        string[] names = ["Show hidden icons", "Show hidden notification icons", "Hidden icons", "显示隐藏的图标", "顯示隱藏的圖示"];
        var under = AutomationElement.FromPoint(new Point(initial.X, initial.Y));
        var glimpse = new List<string>();
        for (int i=0; under is not null && i<4; i++)
        {
            var n = under.Current;
            glimpse.Add(n.Name + "|" + n.AutomationId + "|" + n.ClassName);
            if (names.Any(name=>string.Equals(n.Name,name,StringComparison.OrdinalIgnoreCase)) && !n.BoundingRectangle.IsEmpty)
                return (Midpoint(n.BoundingRectangle),glimpse.ToArray());
            under = TreeWalker.ControlViewWalker.GetParent(under);
        }

        // Only choose the stock activation control by known accessibility labels, never by a
        // guessed tray coordinate or an unrelated icon that happens to share the hit region.
        var root = AutomationElement.FromHandle(shell);
        if (root is null) return (null,glimpse.ToArray());
        var query = new OrCondition(names.Select(n=>(System.Windows.Automation.Condition)new PropertyCondition(AutomationElement.NameProperty,n)).ToArray());
        var exact = root.FindFirst(TreeScope.Descendants,query);
        if (exact is null || exact.Current.IsOffscreen || exact.Current.BoundingRectangle.IsEmpty) return (null,glimpse.ToArray());
        glimpse.Add(exact.Current.Name + "|" + exact.Current.ClassName);
        return (Midpoint(exact.Current.BoundingRectangle),glimpse.ToArray());
    }

    private static XY Midpoint(Rect rect) => new((int)Math.Round(rect.Left+rect.Width/2),(int)Math.Round(rect.Top+rect.Height/2));

    private static XY? ReadExactTrayIcon(uint pid, string registered)
    {
        var root = AutomationElement.RootElement;
        var process = new PropertyCondition(AutomationElement.ProcessIdProperty,(int)pid);
        var names = new PropertyCondition(AutomationElement.NameProperty, registered);
        var kinds = new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.MenuItem));
        var filter = new AndCondition(process,names,kinds);
        var found = root.FindAll(TreeScope.Children,process).Cast<AutomationElement>()
            .Select(w => w.FindFirst(TreeScope.Descendants,filter))
            .Where(x=>x is not null && !x.Current.IsOffscreen && !x.Current.BoundingRectangle.IsEmpty)
            .Select(x=>x!.Current.BoundingRectangle)
            .Where(r=>r.Width<=100 && r.Height<=100)
            .Distinct().ToArray();
        return found.Length==1 ? Midpoint(found[0]) : null;
    }

    private static async Task CheckTray(Window settingsWindow, ToggleButton toggle, InteractionViewModel vm)
    {
        using var tray = App.Services.GetRequiredService<ShellTrayIconService>();
        using var audio = App.Services.GetRequiredService<AudioControlViewModel>();
        var shell = FindWindow("Shell_TrayWnd", null);
        _ = GetWindowThreadProcessId(shell, out uint shellPid);
        var textField = typeof(ShellTrayIconService).GetField("_tooltipText",
            BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Missing real Shell tooltip state");
        string? Registered() => (string?)textField.GetValue(tray);
        int seen = 0;
        tray.TooltipOpening += (_, _) => seen++;
        var shellHint = WheelTooltipPolicy.BuildHint(WheelGestureSlot.Primary, InteractionModifier.Shift,
            WheelTooltipPolicy.BuildActionName(TrayWheelBehavior.AdjustVolume));
        async Task Sample(string label, bool on)
        {
            var expected = on ? shellHint : "Melos";
            Check(Registered()?.StartsWith(expected, StringComparison.Ordinal) == true,
                "The production Shell icon was not given the correct tooltip for " + label + ": " + Registered());
            await MoveAway(settingsWindow);
            tray.InvalidateBoundsCache();
            if (!tray.TryGetBounds(out var b) || b.Right-b.Left < 6 || b.Bottom-b.Top < 6)
            {
                Say("tray-tooltip-limit", new { label, registeredText=Registered(), reason="Explorer did not expose physical bounds for the notification icon" });
                return;
            }
            var fromShell = new XY((b.Left+b.Right)/2,(b.Top+b.Bottom)/2);
            XY? exactIcon = null;
            if (shellPid != 0)
            {
                var registered = Registered() ?? expected;
                try { exactIcon = await Task.Run(() => ReadExactTrayIcon(shellPid, registered)).WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (Exception e) when (e is TimeoutException or COMException or ElementNotAvailableException) { }
            }
            var xy = exactIcon ?? fromShell;
            int prev = seen;
            var under = WindowFromPoint(xy);
            _ = GetWindowThreadProcessId(under, out uint pid);
            if (pid != shellPid || shellPid == 0 || !SetCursorPos(xy.X, xy.Y))
            {
                Say("tray-tooltip-limit", new { label, registeredText=Registered(), reason="Explorer notification icon is hidden or obscured", bounds=b });
                return;
            }
            await Task.Delay(NegativeDwell);
            Check(Cursor().Equals(xy), "Tray witness pointer moved before reading");
            Check(Registered()?.StartsWith(expected, StringComparison.Ordinal) == true,
                "An asynchronous tray update restored an incorrect wheel hint");
            string[] observed = [];
            try { observed = await Task.Run(() => ReadShellTooltipNames(shellPid)).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (Exception e) when (e is TimeoutException or COMException or ElementNotAvailableException) { }
            bool native = seen > prev;
            bool visibleText = native && observed.Any(n => n.StartsWith(expected, StringComparison.Ordinal));
            Say("tray-tooltip", new { label, registeredText=Registered(), nativeShellOpenCallback=native, renderTextWitnessed=visibleText,
                trayShellTooltipNames=observed, shellHit=true, exactAccessibleIcon=exactIcon.HasValue, bounds=b, exactPoint=xy });
        }
        var safeShellCenter = tray.TryGetBounds(out var initialBounds)
            ? new XY((initialBounds.Left+initialBounds.Right)/2,(initialBounds.Top+initialBounds.Bottom)/2)
            : Cursor();
        if (shell != 0 && tray.TryGetBounds(out _))
            await OpenOwnTrayOverflow(shell, safeShellCenter);
        await Sample("tray-on", true);
        await Flip(toggle, vm, false);
        await Sample("tray-off", false);
        await Flip(toggle, vm, true);
        await Sample("tray-on-again", true);
    }

    private static string[] ReadShellTooltipNames(uint pid)
    {
        if (pid == 0) return [];
        var filter = new AndCondition(
            new PropertyCondition(AutomationElement.ProcessIdProperty, (int)pid),
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolTip));
        return AutomationElement.RootElement.FindAll(TreeScope.Children, filter).Cast<AutomationElement>()
            .Select(x => x.Current.Name).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static MediaSnapshot Connected()
    {
        byte[] px = new byte[16 * 16 * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = 51; px[i + 1] = 119; px[i + 2] = 208; px[i + 3] = 255; }
        var bmp = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, px, 64);
        bmp.Freeze();
        return MediaSnapshot.Disconnected with
        {
            IsConnected = true, CanSkipPrevious = true, CanSkipNext = true, CanPlayPause = true, CanSeek = true,
            Title = Song, Artist = "Local QA", SourceId = "Melos.QA.Synthetic", SourceName = "QA fixture",
            Duration = 180, Position = 30, Artwork = bmp, TimelineUpdatedAt = DateTimeOffset.UtcNow
        };
    }

    private static Window NewWindow(string title, object content, double x, double y, double w, double h) =>
        new() { Title = title, Content = content, WindowStartupLocation = WindowStartupLocation.Manual, Left = x, Top = y,
            Width = w, Height = h, Background = Brushes.DarkSlateGray, Topmost = true, ShowInTaskbar = false };

    private static FrameworkElement Element(FrameworkElement root, string name) =>
        root.FindName(name) as FrameworkElement ?? throw new InvalidOperationException("Missing original WPF owner: "+name);
    private static async Task WaitLayout(Window host)
    {
        host.UpdateLayout();
        await host.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        await Task.Delay(260);
    }

    private static IEnumerable<T> LogicalDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) yield return found;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var foundChild in LogicalDescendants<T>(child))
                yield return foundChild;
    }

    private static async Task Flip(ToggleButton toggle, InteractionViewModel vm, bool on)
    {
        if (toggle.IsChecked == on) return;
        var peer = new ToggleButtonAutomationPeer(toggle);
        var provider = peer.GetPattern(PatternInterface.Toggle) as IToggleProvider
            ?? throw new InvalidOperationException("The actual toggle has no WPF toggle provider");
        provider.Toggle();
        await toggle.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        Check(toggle.IsChecked == on && vm.WheelHintsEnabled == on &&
            SettingsManager.Current.Interaction.DisableWheelHints == !on,
            "The released settings switch did not update the real backed property");
        Say("real-settings-binding-changed", new { on, persistedDirection = SettingsManager.Current.Interaction.DisableWheelHints });
    }

    private static async Task ExpectWheel(Window host, FrameworkElement surface, string expected, bool visible, string label)
    {
        await MoveAway(host);
        var hit = await Park(host, surface);
        var observed = await ObserveParked(surface, label, NegativeDwell);
        Check(Cursor().Equals(hit) && observed.RetainedHover, "Not a stationary on-target native hover: " + label);
        Check(observed.Native == visible && (visible ? observed.Text == expected : observed.OpenCount == 0 && !observed.Open),
            $"Wrong native bubble under {label}, expected open={visible}, text={expected}; saw {observed}");
    }

    private static async Task ExpectContains(Window host, FrameworkElement surface, string expectedFragment, string label)
    {
        await MoveAway(host);
        _ = await Park(host, surface);
        var w = await ObserveParked(surface, label, NegativeDwell);
        Check(w.Native && w.RetainedHover && w.Text?.Contains(expectedFragment, StringComparison.Ordinal) == true &&
            !w.Text.Contains("滚轮", StringComparison.Ordinal), "Original compact metadata was hidden or replaced with wheel text");
    }

    private static async Task<Observation> ObserveParked(FrameworkElement surface, string label, TimeSpan dwell)
    {
        if (surface.ToolTip is not ToolTip tip) throw new InvalidOperationException("Wrong original tooltip instance on "+surface.Name);
        int opened = 0;
        void OnOpened(object? _, RoutedEventArgs __) => opened++;
        tip.Opened += OnOpened;
        try
        {
            var timer = Stopwatch.StartNew();
            bool seenNative = NativeOpen(tip);
            do
            {
                await Task.Delay(35);
                seenNative |= NativeOpen(tip);
            } while (timer.Elapsed < dwell);
            var o = new Observation(label, tip.IsOpen, seenNative, opened, tip.Content?.ToString(),
                ToolTipService.GetIsEnabled(surface), ToolTipService.GetInitialShowDelay(surface),
                timer.ElapsedMilliseconds, surface.IsMouseOver);
            Say("native-tooltip", o);
            return o;
        }
        finally { tip.Opened -= OnOpened; }
    }

    private static nint NativePopup(ToolTip tip) =>
        PresentationSource.FromVisual(tip) is HwndSource hwnd ? hwnd.Handle : 0;

    private static bool NativeOpen(ToolTip tip) => tip.IsOpen && NativePopup(tip) is var hwnd &&
        hwnd != 0 && IsWindowVisible(hwnd);

    private static async Task MoveAway(Window host)
    {
        var point = host.PointToScreen(new Point(host.ActualWidth-22, host.ActualHeight-52));
        Check(SetCursorPos((int)point.X, (int)point.Y), "Could not move owned cursor away");
        await Task.Delay(570);   // Exceed the intermediate WPF between-tooltip delay.
    }

    private static async Task<XY> Park(Window host, FrameworkElement item)
    {
        Check(item.IsVisible && item.ActualWidth >= 6 && item.ActualHeight >= 6,
            $"Released WPF hover owner is not visible: {item.Name} {item.ActualWidth}x{item.ActualHeight}");
        // Use the real control midpoint, not a posted MouseEnter or a guessed desktop coordinate.
        var p = item.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2));
        var spot = new XY((int)Math.Round(p.X), (int)Math.Round(p.Y));
        Check(SetCursorPos(spot.X, spot.Y), "Automatic Win32 pointer move failed");
        await Task.Delay(80);
        Check(WindowFromPoint(spot) == new WindowInteropHelper(host).Handle && item.IsMouseOver && Cursor().Equals(spot),
            "The real native pointer did not hit the intended original WPF owner "+item.Name);
        return spot;
    }

    private static XY Cursor() => GetCursorPos(out var point) ? point : throw new InvalidOperationException("No cursor witness");
    private static void MouseWheel()
    {
        var e = new NativeInput { Type = 0, U = new() { Mouse = new() { Flags = 0x0800, Data = 120 } } };
        Check(SendInput(1, [e], Marshal.SizeOf<NativeInput>()) == 1, "Windows refused the real wheel event");
    }
    private static void KeyShift(bool down)
    {
        var e = new NativeInput { Type = 1, U = new() { Key = new() { Vk = 0x10, Flags = down ? 0u : 2u } } };
        Check(SendInput(1, [e], Marshal.SizeOf<NativeInput>()) == 1, "Windows refused the real Shift key event");
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct XY(int X,int Y);
    [StructLayout(LayoutKind.Sequential)] private struct NativeInput { public uint Type; public NativeUnion U; }
    [StructLayout(LayoutKind.Explicit)] private struct NativeUnion { [FieldOffset(0)] public NativeMouse Mouse; [FieldOffset(0)] public NativeKey Key; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeMouse { public int X,Y; public uint Data,Flags,Time; public nint Tag; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeKey { public ushort Vk,Scan; public uint Flags,Time; public nint Tag; }
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out XY xy);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(XY xy);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string className, string? windowName);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, NativeInput[] entries, int nativeSize);
}
