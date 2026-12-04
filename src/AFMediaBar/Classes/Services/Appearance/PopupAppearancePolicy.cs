namespace AFMediaBar.Classes.Services;

/// <summary>
/// 定义 Popup 菜单的命中测试安全外观策略。
/// Defines the hit-test-safe appearance policy for Popup menus.
/// </summary>
public static class PopupAppearancePolicy
{
    /// <summary>
    /// 菜单由 WPF 分层窗口绘制，确保菜单留白也能拦截点击。
    /// The WPF layered surface receives clicks throughout the menu, including its padding.
    /// </summary>
    public static bool AllowsNativeBackdrop => false;

    /// <summary>
    /// 返回菜单背景资源键。
    /// Returns the menu background resource key.
    /// </summary>
    public static string BackgroundResourceKey => "AppMenuBackgroundBrush";
}
