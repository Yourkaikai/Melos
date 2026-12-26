namespace AFMediaBar.Views.Pages;

using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;
using Wpf.Ui.Controls;

internal static class SettingsResetDialog
{
    internal static string TitleKey => SettingsManager.UserDefaults is null
        ? "Common.ResetDialog.Title" : "Common.ResetDialog.Personal";

    internal static string Describe(string scopeKey)
    {
        var name = scopeKey;
        var hint = name switch
        {
            "Common.Page.Lyrics" => "Settings.Reset.LyricsHint",
            "Common.Page.MediaAndNotifications" => "Settings.Reset.MediaHint",
            "About.ResetScope" => "About.Row.ResetAll.Description",
            _ => null
        };
        var text = name == "About.ResetScope" ? Translations.Get("About.ResetScope")
            : Translations.Format("Common.ResetDialog.Content", Translations.Get(name));
        return hint is null ? text : text + "\n\n" + Translations.Get(hint);
    }

    /// <summary>
    /// 询问是否恢复默认设置。
    ///
    /// 参数是**作用域名称的文案键**而不是名称本身：句子由语言文件拼装，调用方只说明"重置哪一块"，
    /// 因此切换语言后对话框跟着换语言，而不需要每个页面各自维护一份已翻译的名称。
    /// Asks whether to restore the defaults.
    ///
    /// The argument is the <em>localization key</em> of a scope name rather than the name itself: the language file composes
    /// the sentence and the caller only says which part is being reset, so the dialog follows a language change without every
    /// page keeping its own translated copy of the name.
    /// </summary>
    /// <param name="owner">发起操作的设置页或对话框宿主。/ Settings page or dialog host that requested the action.</param>
    /// <param name="scopeKey">作用域名称的文案键，例如 <c>Common.Page.Lyrics</c>。/ Localization key of the scope name, such as <c>Common.Page.Lyrics</c>.</param>
    public static Task<bool> ConfirmAsync(FrameworkElement owner, string scopeKey) =>
        Window.GetWindow(owner) is SettingsWindow { CanRestoreDefaults: false }
            ? Task.FromResult(false)
            : ShowAsync(owner, TitleKey, Describe(scopeKey), "Common.ResetDialog.Confirm");

    internal static async Task<bool> ConfirmSurfaceAsync(FrameworkElement owner, SurfaceResetPlan plan)
    {
        if (!plan.HasSelection || Window.GetWindow(owner) is SettingsWindow { CanRestoreDefaults: false } ||
            SettingsWindow.FindDialogHost(owner) is not { } host) return false;
        var (name, hint) = plan.Scope switch
        {
            SettingsResetScope.DesktopCard => ("Settings.Reset.DesktopCard", "Settings.Reset.DesktopHint"),
            SettingsResetScope.FullPanel => ("Settings.Reset.FullPanel", "Settings.Reset.PanelHint"),
            _ => ("Settings.Reset.Capsule", "Settings.Reset.CapsuleHint")
        };
        var titleKey = SettingsManager.UserDefaults is null ? "Settings.Reset.BuiltIn" : "Settings.Reset.Personal";
        var panel = new StackPanel();
        var dialog = new ContentDialog(host)
        {
            Title = Translations.Format(titleKey, Translations.Get(name)),
            Content = panel,
            CloseButtonText = Translations.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        dialog.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsDialogStyle");

        var choices = new UniformGrid { Columns = plan.Groups.Count == 1 ? 1 : 2 };
        var selectAll = new Wpf.Ui.Controls.Button { MinWidth = 78, MinHeight = 28, Padding = new Thickness(10, 3, 10, 3) };
        if (plan.Groups.Count > 2)
        {
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            selectAll.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsButtonStyle");
            selectAll.Click += (_, _) =>
            {
                bool select = plan.Groups.Any(g => !g.Selected);
                foreach (CheckBox choice in choices.Children) choice.IsChecked = select;
            };
            DockPanel.SetDock(selectAll, Dock.Right);
            header.Children.Add(selectAll);
            var summary = new TextBlock
            {
                Text = Translations.Get("Settings.Reset.ChangedOnly"), Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
            };
            summary.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsRowDescriptionStyle");
            header.Children.Add(summary);
            panel.Children.Add(header);
        }

        void UpdateAction()
        {
            int count = plan.Groups.Count(g => g.Selected);
            selectAll.Content = Translations.Get(count == plan.Groups.Count ? "Settings.Reset.None" : "Settings.Reset.All");
            dialog.PrimaryButtonText = Translations.Format("Settings.Reset.Count", count);
            // Wpf.Ui collapses a disabled dialog action and moves Cancel into its place.
            // Keep both hit targets stable when the last selection is cleared.
            if (dialog.IsLoaded && dialog.Template?.FindName("PrimaryButton", dialog) is ButtonBase primary)
                primary.SetCurrentValue(UIElement.IsEnabledProperty, count > 0);
            else
                dialog.IsPrimaryButtonEnabled = count > 0;
        }


        foreach (var group in plan.Groups)
        {
            var nameText = Translations.Get(group.LabelKey);
            var choice = new CheckBox
            {
                Content = new TextBlock { Text = nameText, TextWrapping = TextWrapping.Wrap },
                IsChecked = true, Margin = new Thickness(0, 0, 8, 4), MinHeight = 34,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            System.Windows.Automation.AutomationProperties.SetName(choice, nameText);
            choice.SetResourceReference(FrameworkElement.StyleProperty, "AfResetGroupChoice");
            void Changed(object sender, RoutedEventArgs args)
            {
                group.Selected = choice.IsChecked == true;
                UpdateAction();
            }
            choice.Checked += Changed;
            choice.Unchecked += Changed;
            choices.Children.Add(choice);
        }
        UpdateAction();
        panel.Children.Add(choices);
        var keep = new TextBlock
        {
            Text = Translations.Get(hint), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0)
        };
        keep.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsRowDescriptionStyle");
        panel.Children.Add(keep);
        return await dialog.ShowAsync(CancellationToken.None) == ContentDialogResult.Primary && owner.IsLoaded && plan.HasSelection;
    }

    internal static Task<bool> ConfirmDefaultsChangeAsync(FrameworkElement owner, bool clear, bool damaged = false) =>
        damaged
            ? ShowAsync(owner, "About.Defaults.ArchiveTitle", Translations.Get("About.Defaults.ArchiveHint"), "About.Defaults.Archive")
            : clear
            ? ShowAsync(owner, "About.Defaults.ClearTitle", Translations.Get("About.Row.ClearDefaults.Description"), "Common.Clear")
            : ShowAsync(owner, "About.Defaults.ReplaceTitle", Translations.Get("About.Defaults.ReplaceHint"), "About.Defaults.Replace");

    private static async Task<bool> ShowAsync(FrameworkElement owner, string titleKey, string text, string confirmKey)
    {
        if (SettingsWindow.FindDialogHost(owner) is not { } host) return false;
        var source = SettingsManager.UserDefaults;
        var dialog = new ContentDialog(host)
        {
            Title = Translations.Get(titleKey),
            Content = text,
            PrimaryButtonText = Translations.Get(confirmKey),
            CloseButtonText = Translations.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        dialog.SetResourceReference(System.Windows.FrameworkElement.StyleProperty, "AfSettingsDialogStyle");
        return await dialog.ShowAsync(CancellationToken.None) == ContentDialogResult.Primary &&
               owner.IsLoaded && ReferenceEquals(source, SettingsManager.UserDefaults);
    }
}
