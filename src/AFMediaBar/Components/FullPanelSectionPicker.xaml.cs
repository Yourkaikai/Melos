using System.Windows;
using System.Windows.Controls;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

/// <summary>选择展开面板中可见的区域。 / Selects the visible sections of the expanded player.</summary>
public partial class FullPanelSectionPicker : UserControl
{
    private bool _refreshing;

    public FullPanelSectionPicker() => InitializeComponent();

    internal void ShowSections(TaskbarFullPanelSettings sections)
    {
        _refreshing = true;
        try
        {
            MediaInfo.IsChecked = sections.MediaInfoVisible;
            Transport.IsChecked = sections.MediaControlsVisible;
            Audio.IsChecked = sections.AudioControlsVisible;
            MediaInfo.IsEnabled = sections.MediaControlsVisible || sections.AudioControlsVisible;
            Transport.IsEnabled = sections.MediaInfoVisible || sections.AudioControlsVisible;
            Audio.IsEnabled = sections.MediaInfoVisible || sections.MediaControlsVisible;
        }
        finally { _refreshing = false; }
    }

    private void Section_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing || sender is not CheckBox box) return;
        var experience = SettingsManager.Current.TaskbarExperience;
        var sections = experience.FullPanel;
        bool show = box.IsChecked == true;
        var next = box == MediaInfo ? sections with { MediaInfoVisible = show }
            : box == Transport ? sections with { MediaControlsVisible = show }
            : sections with { AudioControlsVisible = show };
        if (next.MediaInfoVisible || next.MediaControlsVisible || next.AudioControlsVisible)
            SettingsManager.SetTaskbarExperienceSettings(experience with { FullPanel = next });
        ShowSections(SettingsManager.Current.TaskbarExperience.FullPanel);
    }
}
