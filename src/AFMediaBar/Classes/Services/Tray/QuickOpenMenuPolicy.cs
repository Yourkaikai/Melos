namespace AFMediaBar.Classes.Services;

using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;

/// <summary>
/// 「快速打开」菜单的条目规则：托盘菜单与媒体栏右键菜单共用。绑定项超过上限时截断——
/// 菜单是扫一眼就点的界面，塞进几十项会把"快速"变成"翻找"；上限之外的项仍在设置页可用。
/// Entry rules for the quick-open menu, shared by the tray menu and the media bar's context menu.
/// Entries beyond the cap are truncated — a context menu is glance-and-click, and dozens of items turn
/// "quick" into "digging"; capped-out entries stay usable on the settings page.
/// </summary>
public static class QuickOpenMenuPolicy
{
    /// <summary>菜单最多展示的条目数。/ Maximum entries shown in the menu.</summary>
    public const int MaximumItems = 12;

    internal static string DescribeFailure(QuickLaunchResult result) =>
        Translations.Get(result == QuickLaunchResult.InvalidTarget
            ? "Shell.QuickLaunch.Status.InvalidTarget"
            : "Shell.QuickLaunch.Status.Failed");

    /// <summary>按设置顺序取前 N 项；null/空安全。/ Takes the first N entries in settings order; null/empty safe.</summary>
    public static IReadOnlyList<QuickLaunchEntry> Select(QuickLaunchSettings settings) =>
        (settings.Entries ?? []).Take(MaximumItems).ToArray();
}
