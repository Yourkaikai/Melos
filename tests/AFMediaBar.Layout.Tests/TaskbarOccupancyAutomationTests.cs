using System.Diagnostics;
using System.Text;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class TaskbarOccupancyAutomationTests
{
    [STATestMethod]
    public void OwnAccessibleButtonStaysInFreeRangeWhileForeignButtonOccupiesItsSlot()
    {
        // A second process owns a private HWND and a WPF button, like a Shell-owned taskbar slot.
        // Both buttons opt into the UIA on-screen flag so the fixture can live outside the desktop.
        const string fixture = """
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
            $p = [Windows.Interop.HwndSourceParameters]::new('Private taskbar')
            $p.WindowStyle = -1879048192 # WS_POPUP | WS_VISIBLE
            $p.ExtendedWindowStyle = 0x08000080 # WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            $p.SetPosition(-24000,-24000)
            $p.SetSize(800,48)
            $root = [Windows.Interop.HwndSource]::new($p)
            $p = [Windows.Interop.HwndSourceParameters]::new('Foreign slot')
            $p.ParentWindow = $root.Handle
            $p.WindowStyle = 0x50000000 # WS_CHILD | WS_VISIBLE
            $p.SetPosition(240,0)
            $p.SetSize(64,40)
            $slot = [Windows.Interop.HwndSource]::new($p)
            $button = [Windows.Controls.Button]::new()
            $button.Content = 'Foreign slot'
            [Windows.Automation.AutomationProperties]::SetIsOffscreenBehavior($button,'Onscreen')
            $slot.RootVisual = $button
            $button.UpdateLayout()
            [Console]::WriteLine($root.Handle.ToInt64())
            [Windows.Threading.Dispatcher]::Run()
            """;

        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using var host = Process.Start(new ProcessStartInfo(powershell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-STA", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(fixture)) }
        })!;

        try
        {
            var startupTimeout = TimeSpan.FromSeconds(45);
            var timeout = TimeSpan.FromSeconds(15);
            var errors = host.StandardError.ReadToEndAsync();
            var ready = host.StandardOutput.ReadLineAsync().WaitAsync(startupTimeout).GetAwaiter().GetResult();
            if (!long.TryParse(ready, out var handle))
            {
                var diagnostic = ready ?? errors.WaitAsync(timeout).GetAwaiter().GetResult();
                Assert.Fail($"Private taskbar failed to start: {diagnostic}");
            }
            var taskbar = (nint)handle;
            using var capsule = new HwndSource(new HwndSourceParameters("Capsule")
            {
                ParentWindow = taskbar, WindowStyle = 0x50000000, PositionX = 32, PositionY = 0, Width = 64, Height = 40
            });
            var ownButton = new Button { Content = "Capsule" };
            AutomationProperties.SetIsOffscreenBehavior(ownButton, IsOffscreenBehavior.Onscreen);
            capsule.RootVisual = ownButton;
            ownButton.UpdateLayout();

            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            var check = Task.Run(() => CheckSlotsAsync(taskbar, host.Id)).WaitAsync(timeout);
            _ = check.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.PushFrame(frame); // The WPF button must be able to answer the MTA's provider requests.
            check.GetAwaiter().GetResult();
        }
        finally
        {
            if (!host.HasExited) host.Kill();
            host.WaitForExit();
        }
    }

    private static async Task CheckSlotsAsync(nint taskbar, int foreignProcess)
    {
        Assert.IsTrue(NativeMethods.GetWindowRect(taskbar, out var bar));
        var buttons = AutomationElement.FromHandle(taskbar).FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>().ToList();
        var own = buttons.Single(b => b.Current.ProcessId == Environment.ProcessId);
        var foreign = buttons.Single(b => b.Current.ProcessId == foreignProcess);
        var dpiScale = NativeMethods.GetDpiForWindow(taskbar) / 96d;
        var unfiltered = new List<TaskbarPrimaryRange>();
        foreach (var button in new[] { own, foreign })
        {
            Assert.IsFalse(button.Current.IsOffscreen);
            var bounds = button.Current.BoundingRectangle;
            var previousCount = unfiltered.Count;
            TaskbarOccupiedAreaProbe.AddAutomationRange(bounds, bar, LayoutOrientation.Horizontal,
                bar.Right - bar.Left, dpiScale, unfiltered);
            Assert.AreEqual(previousCount + 1, unfiltered.Count,
                $"{button.Current.Name} at {bounds} must qualify within {bar.Left},{bar.Top}..{bar.Right},{bar.Bottom} at {dpiScale}x.");
        }

        var result = new TaskCompletionSource<IReadOnlyList<TaskbarPrimaryRange>>(TaskCreationOptions.RunContinuationsAsynchronously);
        new TaskbarOccupiedAreaProbe().Start(taskbar, bar, LayoutOrientation.Horizontal, dpiScale, 0,
            ranges => result.SetResult(ranges), () => result.SetException(new InvalidOperationException("Occupancy probe failed.")));
        var free = await result.Task;
        var ownSlot = unfiltered[0];
        var foreignSlot = unfiltered[1];
        Assert.IsTrue(free.Any(range => range.Start <= ownSlot.Start && range.End >= ownSlot.End));
        Assert.IsFalse(free.Any(range => range.Start < foreignSlot.End && range.End > foreignSlot.Start));
    }
}
