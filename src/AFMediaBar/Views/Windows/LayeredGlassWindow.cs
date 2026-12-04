using System.Windows;
using Wpf.Ui.Controls;

namespace AFMediaBar.Views.Windows;

/// <summary>A borderless Fluent window whose WPF content owns its per-pixel alpha and outline.</summary>
public class LayeredGlassWindow : FluentWindow
{
    protected override void OnExtendsContentIntoTitleBarChanged(bool oldValue, bool newValue) =>
        SetCurrentValue(WindowStyleProperty, WindowStyle.None);

    protected override void SetWindowChrome()
    {
        // Fluent's native title bar would replace WindowStyle.None on a layered HWND.
    }
}
