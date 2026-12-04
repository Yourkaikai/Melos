using System.Net.Sockets;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Pages;

public partial class ExtraFeaturesPage
{
    private CancellationTokenSource? _spotifyOperation;

    private void SpotifySettings_Loaded(object sender, RoutedEventArgs e)
    {
        SpotifyRedirectUri.Text = SpotifyAuthorization.RedirectUri;
        if (SpotifyTransport.Current.Connection is { } saved) SpotifyClientId.Text = saved.ClientId;
        else if (SpotifyClientId.Text.Length == 0) SpotifyClientId.Text = SpotifyAuthorization.BundledClientId ?? "";
        SpotifySetup.SetResourceReference(SettingsRow.DescriptionProperty,
            SpotifyAuthorization.BundledClientId is null ? "Loc.Media.Spotify.SetupHelp" : "Loc.Media.Spotify.BundledHelp");
        ShowSpotifyState();
    }

    private void SpotifySettings_Unloaded(object sender, RoutedEventArgs e) => _spotifyOperation?.Cancel();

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
        await RunSpotifySettingsAsync(null, async _ =>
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
        ShowSpotifyState(result);
    }

    private void ShowSpotifyState(string? message = null)
    {
        var saved = SpotifyTransport.Current.Connection;
        bool idle = _spotifyOperation is null;
        SpotifyClientId.IsEnabled = idle && saved is null;
        SpotifyConnect.IsEnabled = idle && saved?.HasLibraryScopes != true;
        SpotifyBind.IsEnabled = idle && saved is not null;
        SpotifyDisconnect.IsEnabled = idle ? saved is not null : message is "Waiting" or "Checking";
        SpotifyDisconnect.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty,
            idle ? "Loc.Media.Spotify.Disconnect" : "Loc.Media.Spotify.Cancel");
        string status = message ?? (saved is null ? "Offline" : !saved.HasLibraryScopes ? "NeedsConsent" :
            saved.DeviceId is null ? "NeedsBinding" : "Bound");
        SpotifyStatus.Text = Translations.Format("Media.Spotify." + status, Environment.MachineName);
    }
}
