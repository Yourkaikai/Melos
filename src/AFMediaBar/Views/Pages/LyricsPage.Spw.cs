using System.Globalization;
using System.Windows;
using AFMediaBar.Resources;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Views.Pages;

public partial class LyricsPage
{
    private void UpdateSpwRow()
    {
        var settings = SettingsManager.Current.SpwLyrics;
        SpwSetup.Content = Translations.Get(settings.Enabled ? "Lyrics.Spw.Edit" : "Lyrics.Spw.Setup");
        SpwDisconnect.Visibility = SpwStatus.Visibility = settings.Enabled ? Visibility.Visible : Visibility.Collapsed;
        SpwStatus.Text = !settings.Enabled ? "" : Translations.Get(_mediaSessionService.SpwStatus switch
        {
            SpwStatusKind.Active => "Lyrics.Spw.Active",
            SpwStatusKind.Denied => "Lyrics.Spw.Denied",
            SpwStatusKind.Unavailable => "Lyrics.Spw.Unavailable",
            SpwStatusKind.NoMatch => "Lyrics.Spw.NoMatch",
            _ => "Lyrics.Spw.Waiting"
        });
    }

    private void OpenSpw(object sender, RoutedEventArgs e)
    {
        SpwPort.Text = SettingsManager.Current.SpwLyrics.Port.ToString(CultureInfo.InvariantCulture);
        SpwEditor.Visibility = Visibility.Visible;
        SpwToken.Focus();
    }

    private void CloseSpwEditor()
    {
        SpwToken.Clear();
        SpwEditor.Visibility = SpwError.Visibility = Visibility.Collapsed;
    }

    private void CancelSpw(object sender, RoutedEventArgs e) => CloseSpwEditor();

    private void SaveSpw(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SpwPort.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            SpwLyricsSettings.Connect(port, SpwToken.Password) is not { Enabled: true } settings)
        {
            SpwError.Visibility = Visibility.Visible;
            return;
        }
        CloseSpwEditor();
        SettingsManager.Current.SpwLyrics = settings;
    }

    private void DisconnectSpw(object sender, RoutedEventArgs e)
    {
        CloseSpwEditor();
        SettingsManager.Current.SpwLyrics = SpwLyricsSettings.Default;
    }
}
