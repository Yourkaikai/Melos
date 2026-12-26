using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Shell;
using Wpf.Ui.Controls;

namespace AFMediaBar.Views.Windows;

/// <summary>A borderless Fluent window whose WPF content owns its per-pixel alpha and outline.</summary>
public class LayeredGlassWindow : FluentWindow
{
    public LayeredGlassWindow()
    {
        // Avoid FluentWindow's opaque ClientAreaBorder around our per-pixel surface.
        var root = new FrameworkElementFactory(typeof(AdornerDecorator));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentSourceProperty, "Content");
        root.AppendChild(presenter);
        Template = new ControlTemplate(typeof(LayeredGlassWindow)) { VisualTree = root };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!AllowsTransparency || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        ClearValue(WindowChrome.WindowChromeProperty);
        int disabled = 1; // DWMNCRP_DISABLED
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 2, ref disabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    protected override void OnExtendsContentIntoTitleBarChanged(bool oldValue, bool newValue) =>
        SetCurrentValue(WindowStyleProperty, WindowStyle.None);

    protected override void SetWindowChrome()
    {
        // Fluent's native title bar would replace WindowStyle.None on a layered HWND.
    }
}
