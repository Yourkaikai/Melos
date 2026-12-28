using System;
using System.Windows.Controls;
using System.Windows.Input;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using AFMediaBar.ViewModels.Pages;
using Wpf.Ui.Abstractions.Controls;

namespace AFMediaBar.Views.Pages
{
    /// <summary>
    /// 全局外观设置页：字体、文字颜色、窗口材质和当前模式表面。
    /// Global appearance settings page covering fonts, player text colour, window materials, and the current surface.
    /// </summary>
    public partial class AppearancePage : INavigableView<AppearanceViewModel>
    {
        public AppearanceViewModel ViewModel { get; }
        private SettingsWindow? _owner;

        public AppearancePage(AppearanceViewModel viewModel)
        {
            ViewModel = viewModel;
            DataContext = this;

            InitializeComponent();
            Loaded += OnBackdropLoaded;
            Unloaded += OnBackdropUnloaded;
        }

        private void OnBackdropLoaded(object sender, RoutedEventArgs e)
        {
            ViewModel.PropertyChanged += AccentChanged;
            DisplayModesPage.SelectSwatch(AccentSwatches, ViewModel.AccentColorHex);
            SystemParameters.StaticPropertyChanged += OnMotionChanged;
            HardwarePerformanceTierPolicy.TierChanged += OnBudgetChanged;
            System.Windows.Media.RenderCapability.TierChanged += OnBudgetChanged;
            ViewModel.RefreshMotion();
            if (_owner != null || Window.GetWindow(this) is not SettingsWindow owner) return;
            _owner = owner;
            owner.BackdropChanged += ApplyBackdrop;
            ApplyBackdrop(owner.AppliedBackdrop);
        }

        private void OnBudgetChanged(object? sender, EventArgs e) =>
            Dispatcher.InvokeAsync(() => { if (IsLoaded) ViewModel.RefreshMotion(); });

        private void OpenMotionSetting_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string key }) _owner?.NavigateToSetting(key);
        }

    private void AccentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppearanceViewModel.AccentColorHex))
            DisplayModesPage.SelectSwatch(AccentSwatches, ViewModel.AccentColorHex);
    }

    private void OnMotionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(SystemParameters.ClientAreaAnimation) or nameof(SystemParameters.HighContrast) or null or "")) return;
            if (Dispatcher.CheckAccess()) ViewModel.RefreshMotion();
            else Dispatcher.InvokeAsync(() => { if (IsLoaded) ViewModel.RefreshMotion(); });
        }

        private void OnBackdropUnloaded(object sender, RoutedEventArgs e)
        {
            ViewModel.PropertyChanged -= AccentChanged;
            SystemParameters.StaticPropertyChanged -= OnMotionChanged;
            HardwarePerformanceTierPolicy.TierChanged -= OnBudgetChanged;
            System.Windows.Media.RenderCapability.TierChanged -= OnBudgetChanged;
            if (_owner != null) _owner.BackdropChanged -= ApplyBackdrop;
            _owner = null;
        }

        private void ApplyBackdrop(SettingsBackdrop backdrop)
        {
            BackdropRow.SetResourceReference(SettingsRow.DescriptionProperty,
                "Loc." + (backdrop.NoticeKey ?? "Appearance.Row.Backdrop.Description"));
            if (!backdrop.UsesLegacyTint && BackdropTintRow.IsKeyboardFocusWithin)
                BackdropPicker.Focus();
            BackdropTintRow.Visibility = backdrop.UsesLegacyTint ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>页面首次加载时执行入场揭示。/ Reveals the page on first load.</summary>
        private void OnPageLoaded(object sender, RoutedEventArgs e) => SettingsRevealAnimator.Play(sender as Panel);

        private void OnAccentColorLostFocus(object sender, KeyboardFocusChangedEventArgs e) => ViewModel.ValidateAccentColor();

        private void OnAccentColorKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            ViewModel.ValidateAccentColor();
            e.Handled = true;
        }

        private async void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (await SettingsResetDialog.ConfirmAsync(this, "Common.Page.Appearance")) ViewModel.ResetAppearance();
        }
    }
}
