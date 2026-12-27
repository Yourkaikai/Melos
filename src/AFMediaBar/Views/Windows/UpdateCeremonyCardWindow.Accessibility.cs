using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Services.Updates;

namespace AFMediaBar.Views.Windows;

public partial class UpdateCeremonyCardWindow
{
    private HwndSource? _displaySource;
    private readonly Dictionary<string, Brush> _paperBrushes = [];

    private nint ObserveDisplayChange(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int wmDpiChanged = 0x02E0;
        if (!_isClosing && message is NativeMethods.WM_DISPLAYCHANGE or wmDpiChanged)
            Dispatcher.BeginInvoke(RepositionAfterSizeChange, DispatcherPriority.Loaded);
        return 0;
    }

    private const double SurfaceWidth = 580;

    internal static double FitScale(Size work, double height) =>
        Math.Clamp(Math.Min((work.Width - 76) / SurfaceWidth, (work.Height - 76) / Math.Max(1, height)), 0.1, 1);

    private void FitCard(Rect work)
    {
        // Leave the unscaled shadow margins (60 DIP total) and 8 DIP on each edge.
        var previous = Math.Max(0.1, CardRoot.LayoutTransform.Value.M11);
        CardRoot.Measure(new Size(SurfaceWidth * previous + 60, double.PositiveInfinity));
        var scale = FitScale(work.Size, (CardRoot.DesiredSize.Height - 60) / previous);
        if (Math.Abs(previous - scale) > 0.001)
        {
            CardRoot.LayoutTransform = scale >= 1 ? Transform.Identity : new ScaleTransform(scale, scale);
            Width = Math.Ceiling(SurfaceWidth * scale) + 60;
            EnsureContentSizedWindow();
        }
    }

    private void ApplyContrast(bool highContrast)
    {
        if (highContrast)
        {
            foreach (var key in Resources.Keys.OfType<string>().Where(k => k.StartsWith("Update", StringComparison.Ordinal)).ToArray())
            {
                if (Resources[key] is not Brush brush) continue;
                _paperBrushes.TryAdd(key, brush);
                Resources[key] = key switch
                {
                    "UpdatePrimary" or "UpdatePrimaryHover" => SystemColors.HighlightBrush,
                    "UpdatePrimaryText" => SystemColors.HighlightTextBrush,
                    "UpdateSecondary" or "UpdatePaper" => SystemColors.WindowBrush,
                    "UpdateHoverShade" or "UpdatePressShade" => Brushes.Transparent,
                    _ => SystemColors.WindowTextBrush
                };
            }
        }
        else
        {
            foreach (var (key, brush) in _paperBrushes) Resources[key] = brush;
            _paperBrushes.Clear();
        }
        if (highContrast)
            Waveform.SetInk(SystemColors.HighlightBrush, SystemColors.GrayTextBrush, SystemColors.WindowTextBrush);
        else Waveform.SetInk((Brush)Resources["UpdateArrow"], (Brush)Resources["UpdateQuiet"],
            (Brush)Resources["UpdateHeading"]);
        CardDitherVeil.Visibility = highContrast ? Visibility.Collapsed : Visibility.Visible;
        CardVessel.BorderBrush = highContrast ? SystemColors.WindowTextBrush : null;
        CardVessel.BorderThickness = new Thickness(highContrast ? 1 : 0);
        foreach (var row in ChangelogItemsHost.Children.OfType<Grid>())
            foreach (var item in row.Children.OfType<TextBlock>())
                item.Foreground = highContrast ? SystemColors.WindowTextBrush :
                    Grid.GetColumn(item) == 0 ? TrackNumberBrush : HighlightTextBrush;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _isClosing || Dispatcher.HasShutdownStarted || _liveInstallTriggered) return;
        if (UpdateCardWindowPolicy.ResolveCloseButtonAction(_currentState.Phase, _isPreviewMode, IsPreviewProgressRunning)
            != UpdateWindowDismissAction.MinimizeToCapsule) return;
        e.Cancel = true;
        Dispatcher.BeginInvoke(MinimizeToCapsule);
    }
}
