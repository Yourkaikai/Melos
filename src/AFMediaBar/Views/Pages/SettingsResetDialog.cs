namespace AFMediaBar.Views.Pages;

using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using System.Windows;
using Wpf.Ui.Controls;

internal static class SettingsResetDialog
{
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
    public static async Task<bool> ConfirmAsync(FrameworkElement owner, string scopeKey)
    {
        if (SettingsWindow.FindDialogHost(owner) is not { } host) return false;
        var dialog = new ContentDialog(host)
        {
            Title = Translations.Get("Common.ResetDialog.Title"),
            Content = Translations.Format("Common.ResetDialog.Content", Translations.Get(scopeKey)),
            PrimaryButtonText = Translations.Get("Common.ResetDialog.Confirm"),
            CloseButtonText = Translations.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        dialog.SetResourceReference(System.Windows.FrameworkElement.StyleProperty, "AfSettingsDialogStyle");
        return await dialog.ShowAsync(CancellationToken.None) == ContentDialogResult.Primary;
    }
}
