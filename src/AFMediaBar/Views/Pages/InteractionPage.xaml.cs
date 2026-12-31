using System.Windows.Controls;
using AFMediaBar.Classes.Utils;
using AFMediaBar.ViewModels.Pages;
using Wpf.Ui.Abstractions.Controls;
namespace AFMediaBar.Views.Pages;
/// <summary>全局交互设置页面。 / Global interaction settings page.</summary>
public partial class InteractionPage : INavigableView<InteractionViewModel>
{
    public InteractionViewModel ViewModel { get; }
    public InteractionPage(InteractionViewModel viewModel) { ViewModel = viewModel; DataContext = this; InitializeComponent(); }
    /// <summary>页面首次加载时执行入场揭示。/ Reveals the page on first load.</summary>
    private void OnPageLoaded(object sender, RoutedEventArgs e) => SettingsRevealAnimator.Play(sender as Panel);
    private void JumpWheel_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ComboBox choice }) return;
        var group = choice == TrayPrimaryWheelActionPicker || choice == TrayChordWheelActionPicker
            ? "Common.TrayIcon" : "Common.Group.InAppRestLayer";
        var key = choice == PrimaryWheelActionPicker || choice == TrayPrimaryWheelActionPicker
            ? "Interaction.Wheel.Primary.Title" : "Interaction.Wheel.Chord.Title";
        var entry = Classes.Services.SettingsSearchIndex.Entries.FirstOrDefault(item =>
            item.GroupKey == group && item.TargetKey == key);
        if (entry.TargetKey == key && Strip.RevealSearchHit(entry.ToHit()) is null && choice.IsKeyboardFocusWithin)
            choice.IsDropDownOpen = true;
    }

    private void ChooseClickAction(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button button) return;
        if (button.Name == "CoverZone" && ViewModel.OpenPlayerOnCoverClick)
        {
            e.Handled = true;
            CoverPlayerToggle.BringIntoView();
            CoverPlayerToggle.Focus();
            return;
        }
        var choice = button.Name switch
        {
            "CoverZone" or "TextZone" when ViewModel.WholeCapsuleClick => CapsuleClickPicker,
            "CoverZone" => ArtworkClickPicker,
            "TextZone" => TextClickPicker,
            "TrayZone" => TrayClickPicker,
            _ => null
        };
        if (choice is not { IsEnabled: true, IsVisible: true }) return;
        e.Handled = true;
        choice.BringIntoView();
        if (choice.Focus()) choice.IsDropDownOpen = true;
    }

    private void EditClickSurface_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.HiddenTargetKey is { } key && Window.GetWindow(this) is Windows.SettingsWindow window)
            window.NavigateToSetting(key);
    }

    private async void ResetButton_Click(object sender, RoutedEventArgs e) { if (await SettingsResetDialog.ConfirmAsync(this, "Common.Page.Interaction")) ViewModel.ResetInteraction(); }
}
