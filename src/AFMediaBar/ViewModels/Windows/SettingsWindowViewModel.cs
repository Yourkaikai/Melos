using System.Windows.Media;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.ViewModels.Windows;

/// <summary>提供设置窗口的标题和当前媒体预览。 / Provides the settings window title and current media preview.</summary>
public partial class SettingsWindowViewModel : ObservableObject
{
    public string ApplicationTitle => "Melos";

    [ObservableProperty]
    private string? _previewTitle;

    [ObservableProperty]
    private string? _previewArtist;

    [ObservableProperty]
    private ImageSource? _previewArtwork;

    internal void UpdatePreview(MediaSnapshot? snapshot)
    {
        PreviewTitle = snapshot is { IsConnected: true } && !string.IsNullOrWhiteSpace(snapshot.Title)
            ? snapshot.Title : null;
        PreviewArtist = PreviewTitle != null && !string.IsNullOrWhiteSpace(snapshot?.Artist) ? snapshot.Artist : null;
        PreviewArtwork = snapshot is { IsConnected: true } ? snapshot.Artwork : null;
    }
}
