using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using Microsoft.Win32;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AFMediaBar.Views.Windows;

public partial class FullPanelPreferencesWindow
{
    private PlayerVisualTheme _materialDisplayTheme;
    private bool _exportingMaterial;
    internal bool MaterialDialogActive => _exportingMaterial;
    private GradFlowSurface? MaterialSurface => Owner?.FindName("PanelGradFlow") as GradFlowSurface;

    private void RefreshMaterialPresetOptions() =>
        MaterialPresetCombo.ItemsSource = new object[]
            { new ComboBoxItem { Content = Translations.Get("Panel.Preferences.Material.PresetPrompt"), IsEnabled = false } }
            .Concat(GradFlowPresets.All.Cast<object>()).ToArray();

    private void RefreshMaterialValues(FullPanelPresentationSettings preferences)
    {
        if (_materialDisplayTheme != preferences.VisualTheme || preferences.GetMaterial().FollowArtwork)
            DismissMaterialColorEditors();
        _materialDisplayTheme = preferences.VisualTheme;
        bool selected = preferences.VisualTheme != PlayerVisualTheme.Default;
        MaterialExpander.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        if (!selected) return;

        var material = preferences.GetMaterial();
        MaterialSpeedSlider.Value = material.Speed;
        MaterialScaleSlider.Value = material.Scale;
        MaterialNoiseSlider.Value = material.Noise;
        MaterialSpeedValue.Text = material.Speed.ToString("0.00", CultureInfo.CurrentCulture);
        MaterialScaleValue.Text = material.Scale.ToString("0.00", CultureInfo.CurrentCulture);
        MaterialNoiseValue.Text = material.Noise.ToString("0.00", CultureInfo.CurrentCulture);
        FollowPointerCheckBox.IsChecked = material.FollowPointer;
        PauseMaterialCheckBox.IsChecked = material.Paused;
        ArtworkColorsCheckBox.IsChecked = material.FollowArtwork;
        RefreshMaterialColors(material);
        MaterialColorFields.IsEnabled = !material.FollowArtwork;

        var presets = GradFlowPresets.All;
        var selectedIndex = 0;
        if (!material.FollowArtwork)
        {
            for (int i = 0; i < presets.Count; i++)
            {
                var preset = presets[i];
                if (preset.Apply(material) == material)
                {
                    selectedIndex = i + 1;
                    break;
                }
            }
        }

        MaterialPresetCombo.SelectedIndex = selectedIndex;
    }

    private void RefreshMaterialColors(GradFlowMaterialSettings material)
    {
        if (_materialDisplayTheme == PlayerVisualTheme.Default) return;
        var colors = material.FollowArtwork && MaterialSurface is { } surface &&
            surface.Theme == _materialDisplayTheme && surface.Material == material
            ? surface.GetEffectiveHexColors() : null;
        MaterialColor1.Hex = colors?[0] ?? material.Color1;
        MaterialColor2.Hex = colors?[1] ?? material.Color2;
        MaterialColor3.Hex = colors?[2] ?? material.Color3;
    }

    private void DismissMaterialColorEditors()
    {
        SolidCustomColorPicker.DismissPopup();
        MaterialColor1.DismissPopup();
        MaterialColor2.DismissPopup();
        MaterialColor3.DismissPopup();
    }

    private bool TryGetMaterialPreferences(out FullPanelPresentationSettings preferences)
    {
        preferences = SettingsManager.Current.FullPanelPresentation;
        return !_loading && !_closed && preferences.VisualTheme != PlayerVisualTheme.Default &&
            preferences.VisualTheme == _materialDisplayTheme;
    }

    private void SaveMaterial(FullPanelPresentationSettings preferences, GradFlowMaterialSettings material)
    {
        var next = preferences.WithMaterial(material);
        if (next == preferences) return;

        MaterialStatus.Text = string.Empty;
        SettingsManager.SetFullPanelPresentationSettings(next);
    }

    private void Material_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!TryGetMaterialPreferences(out var preferences)) return;

        var material = preferences.GetMaterial();
        if (sender == MaterialSpeedSlider)
        {
            material = material with { Speed = e.NewValue };
            MaterialSpeedValue.Text = e.NewValue.ToString("0.00", CultureInfo.CurrentCulture);
        }
        else if (sender == MaterialScaleSlider)
        {
            material = material with { Scale = e.NewValue };
            MaterialScaleValue.Text = e.NewValue.ToString("0.00", CultureInfo.CurrentCulture);
        }
        else if (sender == MaterialNoiseSlider)
        {
            material = material with { Noise = e.NewValue };
            MaterialNoiseValue.Text = e.NewValue.ToString("0.00", CultureInfo.CurrentCulture);
        }

        SaveMaterial(preferences, material);
    }

    private void Material_Toggled(object sender, RoutedEventArgs e)
    {
        if (!TryGetMaterialPreferences(out var preferences)) return;

        var material = preferences.GetMaterial();
        if (sender == FollowPointerCheckBox)
            material = material with { FollowPointer = FollowPointerCheckBox.IsChecked == true };
        else if (sender == PauseMaterialCheckBox)
            material = material with { Paused = PauseMaterialCheckBox.IsChecked == true };
        else if (sender == ArtworkColorsCheckBox)
        {
            DismissMaterialColorEditors();
            material = material with { FollowArtwork = ArtworkColorsCheckBox.IsChecked == true };
            RefreshMaterialColors(material);
            MaterialColorFields.IsEnabled = !material.FollowArtwork;
        }

        SaveMaterial(preferences, material);
    }

    private void Material_ColorChanged(object? sender, EventArgs e)
    {
        if (!TryGetMaterialPreferences(out var preferences)) return;

        var material = preferences.GetMaterial();
        if (material.FollowArtwork) return;
        if (sender == MaterialColor1)
            material = material with { Color1 = MaterialColor1.Hex };
        else if (sender == MaterialColor2)
            material = material with { Color2 = MaterialColor2.Hex };
        else if (sender == MaterialColor3)
            material = material with { Color3 = MaterialColor3.Hex };

        SaveMaterial(preferences, material);
    }

    private void Material_PresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!TryGetMaterialPreferences(out var preferences) || MaterialPresetCombo.SelectedItem is not GradFlowPreset preset)
            return;

        DismissMaterialColorEditors();
        SaveMaterial(preferences, preset.Apply(preferences.GetMaterial()));
    }

    private void Material_RandomClick(object sender, RoutedEventArgs e)
    {
        if (!TryGetMaterialPreferences(out var preferences)) return;

        var material = preferences.GetMaterial();
        var candidates = GradFlowPresets.All.Where(preset => material.FollowArtwork || preset.Color1 != material.Color1 ||
            preset.Color2 != material.Color2 || preset.Color3 != material.Color3).ToArray();
        DismissMaterialColorEditors();
        SaveMaterial(preferences, candidates[Random.Shared.Next(candidates.Length)].Apply(material));
    }

    private void Material_ResetClick(object sender, RoutedEventArgs e)
    {
        if (!TryGetMaterialPreferences(out var preferences)) return;

        DismissMaterialColorEditors();
        var defaults = preferences.VisualTheme == PlayerVisualTheme.Caustics
            ? GradFlowMaterialSettings.Caustics : GradFlowMaterialSettings.Aurora;
        SaveMaterial(preferences, defaults);
    }

    private GradFlowSurface? GetCurrentMaterialSurface()
    {
        if (TryGetMaterialPreferences(out var preferences) && MaterialSurface is { } surface && surface.Theme == preferences.VisualTheme &&
            surface.Material == preferences.GetMaterial())
            return surface;

        MaterialStatus.Text = Translations.Get("Panel.Preferences.Material.NotReady");
        return null;
    }

    private async void Material_CopyClick(object sender, RoutedEventArgs e)
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (_closed || GetCurrentMaterialSurface() is not { } surface) return;

        try
        {
            Clipboard.SetText(surface.BuildConfigurationJson());
            MaterialStatus.Text = Translations.Get("Panel.Preferences.Material.Copied");
        }
        catch (ExternalException)
        {
            MaterialStatus.Text = Translations.Get("Panel.Preferences.Material.CopyFailed");
        }
    }

    private async void Material_ExportClick(object sender, RoutedEventArgs e)
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (_closed || _exportingMaterial) return;
        if (GetCurrentMaterialSurface() is not { } current) return;
        if (!current.CanExportPng)
        {
            MaterialStatus.Text = Translations.Get("Panel.Preferences.Material.NotReady");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = Translations.Get("Panel.Preferences.Material.Export"),
            Filter = "PNG (*.png)|*.png",
            DefaultExt = ".png",
            FileName = $"Melos-{current.Theme}-{DateTime.Now:yyyyMMdd-HHmmss}.png"
        };
        try
        {
            _exportingMaterial = true;
            MaterialStatus.Text = string.Empty;
            if (dialog.ShowDialog(this) != true || _closed || GetCurrentMaterialSurface() is not { } surface) return;

            MaterialStatus.Text = Translations.Get(surface.ExportPng(dialog.FileName)
                ? "Panel.Preferences.Material.Exported" : "Panel.Preferences.Material.NotReady");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
        {
            MaterialStatus.Text = Translations.Get("Panel.Preferences.Material.ExportFailed");
        }
        finally
        {
            _exportingMaterial = false;
        }
    }
}
