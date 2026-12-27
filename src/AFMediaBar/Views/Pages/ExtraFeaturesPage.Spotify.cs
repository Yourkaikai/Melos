using System.Net.Sockets;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Pages;

public partial class ExtraFeaturesPage
{
    private CancellationTokenSource? _spotifyOperation;
    private string? _spotifyMessage;

    private void SpotifySettings_Loaded(object sender, RoutedEventArgs e)
    {
        SpotifyTransport.Current.ConnectionChanged -= OnSpotifyStateChanged;
        SpotifyTransport.Current.ConnectionChanged += OnSpotifyStateChanged;
        Translations.LanguageChanged -= OnSpotifyLanguageChanged;
        Translations.LanguageChanged += OnSpotifyLanguageChanged;
        SpotifyRedirectUri.Text = SpotifyAuthorization.RedirectUri;
        if (SpotifyTransport.Current.Connection is { } saved) SpotifyClientId.Text = saved.ClientId;
        else if (SpotifyClientId.Text.Length == 0) SpotifyClientId.Text = SpotifyAuthorization.BundledClientId ?? "";
        if (SpotifyAuthorization.BundledClientId is not null)
        {
            SpotifySetup.SetResourceReference(SettingsRow.TitleProperty, "Loc.Media.Spotify.AuthorizeAndBind");
            SpotifySetup.SetResourceReference(SettingsRow.DescriptionProperty, "Loc.Media.Spotify.BundledHelp");
        }
        ShowSpotifyState(_spotifyMessage);
    }

    private void SpotifySettings_Unloaded(object sender, RoutedEventArgs e)
    {
        SpotifyTransport.Current.ConnectionChanged -= OnSpotifyStateChanged;
        Translations.LanguageChanged -= OnSpotifyLanguageChanged;
        _spotifyOperation?.Cancel();
    }

    private void OnSpotifyLanguageChanged(object? sender, EventArgs e) => ShowSpotifyState(_spotifyMessage);

    private void OnSpotifyStateChanged()
    {
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsLoaded || _spotifyOperation != null) return;
            SpotifyClientId.Text = SpotifyTransport.Current.Connection?.ClientId ?? SpotifyAuthorization.BundledClientId ?? "";
            ShowSpotifyState(_spotifyMessage is "Waiting" or "Checking" or "Disconnecting" ? null : _spotifyMessage);
        }));
    }

    private void SpotifyDashboard_Click(object sender, RoutedEventArgs e) =>
        ExternalLinkLauncher.TryOpen("https://developer.spotify.com/dashboard");

    private async void SpotifyConnect_Click(object sender, RoutedEventArgs e)
    {
        var clientId = SpotifyClientId.Text.Trim();
        if (!SpotifyAuthorization.IsClientId(clientId))
        {
            ShowSpotifyState("InvalidId");
            return;
        }
        await RunSpotifySettingsAsync("Waiting", async cancellation =>
        {
            await SpotifyTransport.Current.ConnectAsync(clientId, cancellation);
            return null;
        });
    }

    private async void SpotifyBind_Click(object sender, RoutedEventArgs e) =>
        await RunSpotifySettingsAsync("Checking", async cancellation =>
            await SpotifyTransport.Current.BindThisComputerAsync(cancellation) ? null : "DeviceMissing");

    private async void SpotifyDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_spotifyOperation is { } pending)
        {
            pending.Cancel();
            return;
        }
        await RunSpotifySettingsAsync("Disconnecting", async _ =>
        {
            await SpotifyTransport.Current.DisconnectAsync();
            return null;
        });
    }

    private async Task RunSpotifySettingsAsync(string? pending, Func<CancellationToken, Task<string?>> run)
    {
        if (_spotifyOperation is not null) return;
        using var operation = new CancellationTokenSource();
        _spotifyOperation = operation;
        ShowSpotifyState(pending);
        string? result;
        try { result = await run(operation.Token); }
        catch (OperationCanceledException) { result = "Cancelled"; }
        catch (SocketException) { result = "PortBusy"; }
        catch (Exception) { result = "Error"; }
        finally { _spotifyOperation = null; }
        if (result is null)
            SpotifyClientId.Text = SpotifyTransport.Current.Connection?.ClientId ?? SpotifyAuthorization.BundledClientId ?? "";
        ShowSpotifyState(result);
    }

    private void ShowSpotifyState(string? message = null)
    {
        _spotifyMessage = message;
        var saved = SpotifyTransport.Current.Connection;
        bool idle = _spotifyOperation is null;
        SpotifyClientId.IsReadOnly = !idle || saved is not null;
        if (SpotifyClientId.IsReadOnly)
            SpotifyClientIdRow.SetResourceReference(SettingsRow.DescriptionProperty,
                idle ? "Loc.Media.Spotify.ClientIdLocked" : "Loc.Media.Spotify.Busy");
        else
            SpotifyClientIdRow.ClearValue(SettingsRow.DescriptionProperty);
        SpotifyConnect.IsEnabled = idle && saved?.HasLibraryScopes != true;
        SpotifyBind.IsEnabled = idle && saved is not null;
        SpotifyDisconnect.IsEnabled = idle ? saved is not null : message is "Waiting" or "Checking";
        SpotifyDisconnect.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty,
            idle || message == "Disconnecting" ? "Loc.Media.Spotify.Disconnect" : "Loc.Media.Spotify.Cancel");
        string status = message ?? (saved is null ? "Offline" : !saved.HasLibraryScopes ? "NeedsConsent" :
            saved.DeviceId is null ? "NeedsBinding" : "Bound");
        SpotifyStatus.Text = Translations.Format("Media.Spotify." + status, Environment.MachineName);
    }
}
