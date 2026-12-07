using System.Diagnostics;
using System.Windows;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    /// <summary>
    /// 轻量预热卡片的 XAML 模板、样式资源与布局管线（不创建屏幕外 -8192 透明分层 HWND，避免在部分 Win11 21H2 高 DPI 环境下
    /// 触发 DWM 合成器首帧挂起）。预热结束后立即释放全部事件订阅。
    /// Warms WPF's templates, styles, and layout pipeline without creating an off-screen transparent layered HWND
    /// (preventing DWM compositor hangs observed on Win11 21H2 high-DPI machines), then disposes cleanly.
    /// </summary>
    internal void WarmPresentation()
    {
        var sw = Stopwatch.StartNew();
        ShowActivated = false;
        ShowInTaskbar = false;
        IsHitTestVisible = false;
        try
        {
            ApplyTemplate();
            Measure(new Size(660, 300));
            Arrange(new Rect(0, 0, 660, 300));
            UpdateLayout();
        }
        finally
        {
            FinishPresentationWarmup(sw.ElapsedMilliseconds);
        }
    }

    private void FinishPresentationWarmup(long elapsedMs)
    {
        if (_surfaceDisposed) return;
        try
        {
            Close();
        }
        catch
        {
            // An unshown window may already be torn down; ensure event subscriptions are always released below.
        }
        if (!_surfaceDisposed)
            OnClosed(this, EventArgs.Empty);

        AFMediaBar.Classes.Services.AppLogService.Current?.Info("FullPanel",
            $"卡片首次绘制预热完成 / presentation warmup completed in {elapsedMs} ms; temporary window released");
    }
}
