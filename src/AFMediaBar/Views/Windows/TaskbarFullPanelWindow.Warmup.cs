using System.Windows.Threading;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    /// <summary>Warm WPF's templates, native surface and drawing/JIT once, outside
    /// the virtual desktop. This disposable window never receives focus or input.</summary>
    internal void WarmPresentation()
    {
        ShowActivated = false;
        ShowInTaskbar = false;
        Left = SystemParameters.VirtualScreenLeft - Width - 128;
        Top = SystemParameters.VirtualScreenTop - 8192;
        IsHitTestVisible = false;
        ContentRendered += WarmPresentation_Rendered;
        try
        {
            Show();
            // An off-screen HWND can be compositor-throttled. Cleanup must not
            // depend on receiving a second frame or leave a hidden player alive.
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(FinishPresentationWarmup));
        }
        catch
        {
            FinishPresentationWarmup();
            throw;
        }
    }

    private void WarmPresentation_Rendered(object? sender, EventArgs e) => FinishPresentationWarmup();

    private void FinishPresentationWarmup()
    {
        ContentRendered -= WarmPresentation_Rendered;
        if (_surfaceDisposed) return;
        Close();
        AFMediaBar.Classes.Services.AppLogService.Current?.Info("FullPanel",
            "卡片首次绘制预热完成 / presentation warmup completed; temporary window released");
    }
}
