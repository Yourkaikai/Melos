using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using System.Windows.Threading;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Pages;

/// <summary>Spotify 状态横幅的视觉语气。 / Visual tone of the Spotify status banner.</summary>
internal enum SpotifyStatusTone
{
    Neutral,
    Active,
    Error
}

/// <summary>由服务层状态快照映射出的 Spotify 设置区展示模型。 / Presentation projection derived from a service-level Spotify connection snapshot.</summary>
internal readonly record struct SpotifyUiPresentation(
    string StatusKey,
    string? SummaryKey,
    SpotifyStatusTone Tone,
    bool IsClientIdReadOnly,
    string? ClientIdDescriptionKey,
    bool CanConnect,
    bool CanBind,
    bool CanDisconnectOrCancel,
    bool UseCancelLabel,
    bool ShouldExpandOnLoad);

/// <summary>将 Spotify 服务层状态映射为设置页文案键、折叠摘要与控件状态。 / Maps service-level Spotify state snapshots to settings copy keys, foldout summaries, and control states.</summary>
internal static class SpotifySettingsPresentation
{
    internal static SpotifyUiPresentation Resolve(SpotifyConnectionState state)
    {
        bool clientIdReadOnly = state.IsBusy || state.IsConnected;
        string? clientIdDescriptionKey = clientIdReadOnly
            ? (state.IsBusy ? "Loc.Media.Spotify.Busy" : "Loc.Media.Spotify.ClientIdLocked")
            : null;
        bool shouldExpandOnLoad = state.IsBusy || state.HasFailure ||
            (state.IsConnected && (!state.HasLibraryScopes || !state.IsBound));

        if (state.IsBusy)
        {
            var (statusKey, summaryKey) = state.ActiveOperation switch
            {
                SpotifyOperationKind.Connecting => ("Waiting", "Summary.Waiting"),
                SpotifyOperationKind.FinishingSignIn => ("FinishingSignIn", "Summary.FinishingSignIn"),
                SpotifyOperationKind.Binding => ("Checking", "Summary.Checking"),
                _ => ("Disconnecting", "Summary.Disconnecting")
            };
            return new SpotifyUiPresentation(
                statusKey,
                summaryKey,
                SpotifyStatusTone.Active,
                clientIdReadOnly,
                clientIdDescriptionKey,
                state.CanConnect,
                state.CanBind,
                state.CanCancel || state.CanDisconnect,
                state.CanCancel,
                shouldExpandOnLoad);
        }

        if (state.HasFailure)
        {
            var statusKey = state.NeedsDisconnectRetry
                ? "DisconnectBlocked" : ResolveFailureStatusKey(state.LastFailure, state.LastFailureStage);
            var summaryKey = state.NeedsDisconnectRetry
                ? "Summary.DisconnectBlocked" : ResolveFailureSummaryKey(state.LastFailure);
            var tone = state.LastFailure == SpotifyAuthFailureKind.Cancelled
                ? SpotifyStatusTone.Active
                : SpotifyStatusTone.Error;
            return new SpotifyUiPresentation(
                statusKey,
                summaryKey,
                tone,
                clientIdReadOnly,
                clientIdDescriptionKey,
                state.CanConnect,
                state.CanBind,
                state.CanCancel || state.CanDisconnect,
                state.CanCancel,
                shouldExpandOnLoad);
        }

        if (!state.IsConnected)
        {
            return new SpotifyUiPresentation(
                "Offline",
                null,
                SpotifyStatusTone.Neutral,
                clientIdReadOnly,
                clientIdDescriptionKey,
                state.CanConnect,
                state.CanBind,
                state.CanCancel || state.CanDisconnect,
                state.CanCancel,
                shouldExpandOnLoad);
        }

        if (!state.HasLibraryScopes)
        {
            return new SpotifyUiPresentation(
                "NeedsConsent",
                "Summary.NeedsConsent",
                SpotifyStatusTone.Active,
                clientIdReadOnly,
                clientIdDescriptionKey,
                state.CanConnect,
                state.CanBind,
                state.CanCancel || state.CanDisconnect,
                state.CanCancel,
                shouldExpandOnLoad);
        }

        if (!state.IsBound)
        {
            return new SpotifyUiPresentation(
                "NeedsBinding",
                "Summary.NeedsBinding",
                SpotifyStatusTone.Active,
                clientIdReadOnly,
                clientIdDescriptionKey,
                state.CanConnect,
                state.CanBind,
                state.CanCancel || state.CanDisconnect,
                state.CanCancel,
                shouldExpandOnLoad);
        }

        return new SpotifyUiPresentation(
            "Bound",
            "Summary.Bound",
            SpotifyStatusTone.Active,
            clientIdReadOnly,
            clientIdDescriptionKey,
            state.CanConnect,
            state.CanBind,
            state.CanCancel || state.CanDisconnect,
            state.CanCancel,
            shouldExpandOnLoad);
    }

    internal static string ResolveFailureStatusKey(SpotifyAuthFailureKind failure, SpotifyAuthStage stage) => failure switch
    {
        SpotifyAuthFailureKind.InvalidClientId => "InvalidId",
        SpotifyAuthFailureKind.BrowserUnavailable => "BrowserUnavailable",
        SpotifyAuthFailureKind.PortBusy => "PortBusy",
        SpotifyAuthFailureKind.Timeout when stage == SpotifyAuthStage.Authorize => "AuthorizeTimeout",
        SpotifyAuthFailureKind.Timeout => "Timeout",
        SpotifyAuthFailureKind.AccessDenied => "AccessDenied",
        SpotifyAuthFailureKind.Cancelled => "Cancelled",
        SpotifyAuthFailureKind.Network => "Network",
        SpotifyAuthFailureKind.HttpError => "HttpError",
        SpotifyAuthFailureKind.IncompleteScope => "IncompleteScope",
        SpotifyAuthFailureKind.ProtectedStorage => "ProtectedStorage",
        SpotifyAuthFailureKind.RedirectedPath => "RedirectedPath",
        SpotifyAuthFailureKind.StorageIo => "StorageIo",
        SpotifyAuthFailureKind.DeviceMissing => "DeviceMissing",
        _ => "Error"
    };

    internal static string ResolveFailureSummaryKey(SpotifyAuthFailureKind failure) => failure switch
    {
        SpotifyAuthFailureKind.Timeout => "Summary.Timeout",
        SpotifyAuthFailureKind.Network => "Summary.Network",
        SpotifyAuthFailureKind.Cancelled or SpotifyAuthFailureKind.AccessDenied => "Summary.Cancelled",
        SpotifyAuthFailureKind.DeviceMissing => "Summary.DeviceMissing",
        SpotifyAuthFailureKind.ProtectedStorage or SpotifyAuthFailureKind.RedirectedPath or SpotifyAuthFailureKind.StorageIo => "Summary.StorageBlocked",
        _ => "Summary.Failed"
    };
}

public partial class ExtraFeaturesPage
{
    private SpotifyConnectionCoordinator _spotifyCoordinator = SpotifyConnectionCoordinator.Current;
    private bool _spotifySubscribed;
    private bool _hadConnectedSpotify;
    private bool _showingSpotifyCancel;
    private string? _lastSpotifyStatusText;

    internal void UseSpotifyCoordinatorForTests(SpotifyConnectionCoordinator coordinator)
    {
        if (_spotifySubscribed)
        {
            _spotifyCoordinator.StateChanged -= OnSpotifyStateChanged;
            _spotifyCoordinator = coordinator;
            _spotifyCoordinator.StateChanged += OnSpotifyStateChanged;
            ApplySpotifyState(_spotifyCoordinator.CurrentState, initialLoad: true, scrollIntoView: false);
            return;
        }
        _spotifyCoordinator = coordinator;
    }

    private void SpotifySettings_Loaded(object sender, RoutedEventArgs e)
    {
        _spotifyCoordinator.StateChanged -= OnSpotifyStateChanged;
        _spotifyCoordinator.StateChanged += OnSpotifyStateChanged;
        Translations.LanguageChanged -= OnSpotifyLanguageChanged;
        Translations.LanguageChanged += OnSpotifyLanguageChanged;
        _spotifySubscribed = true;

        SpotifyRedirectUri.Text = SpotifyAuthorization.RedirectUri;
        if (SpotifyAuthorization.BundledClientId is not null)
        {
            SpotifySetup.SetResourceReference(SettingsRow.TitleProperty, "Loc.Media.Spotify.AuthorizeAndBind");
            SpotifySetup.SetResourceReference(SettingsRow.DescriptionProperty, "Loc.Media.Spotify.BundledHelp");
        }

        var state = _spotifyCoordinator.CurrentState;
        ApplySpotifyState(state, initialLoad: true, scrollIntoView: false);
        if (SpotifySettingsPresentation.Resolve(state).ShouldExpandOnLoad)
            SpotifyGroup.Expand();
    }

    private void SpotifySettings_Unloaded(object sender, RoutedEventArgs e)
    {
        // Only detach page listeners on navigation or window close; never abort an in-flight OAuth/token exchange.
        _spotifyCoordinator.StateChanged -= OnSpotifyStateChanged;
        Translations.LanguageChanged -= OnSpotifyLanguageChanged;
        _spotifySubscribed = false;
    }

    private void OnSpotifyLanguageChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        ApplySpotifyState(_spotifyCoordinator.CurrentState, initialLoad: false, scrollIntoView: false);
    }

    private void OnSpotifyStateChanged(SpotifyConnectionState state)
    {
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!IsLoaded || !_spotifySubscribed) return;
            ApplySpotifyState(_spotifyCoordinator.CurrentState, initialLoad: false, scrollIntoView: true);
        }));
    }

    private void SpotifyDashboard_Click(object sender, RoutedEventArgs e) =>
        ExternalLinkLauncher.TryOpen("https://developer.spotify.com/dashboard");

    private async void SpotifyConnect_Click(object sender, RoutedEventArgs e) =>
        await _spotifyCoordinator.ConnectAsync(SpotifyClientId.Text);

    private async void SpotifyBind_Click(object sender, RoutedEventArgs e) =>
        await _spotifyCoordinator.BindThisComputerAsync();

    private async void SpotifyDisconnect_Click(object sender, RoutedEventArgs e)
    {
        // A completion can arrive before the dispatcher repaints this button. Respect the action
        // the user saw, even when the in-flight operation has just finished.
        if (_showingSpotifyCancel)
        {
            _spotifyCoordinator.CancelPending();
            return;
        }
        if (_spotifyCoordinator.CurrentState.CanDisconnect)
            await _spotifyCoordinator.DisconnectAsync();
    }

    private void ApplySpotifyState(SpotifyConnectionState state, bool initialLoad, bool scrollIntoView)
    {
        var view = SpotifySettingsPresentation.Resolve(state);
        SyncSpotifyClientId(state, initialLoad);

        SpotifyClientId.IsReadOnly = view.IsClientIdReadOnly;
        if (view.ClientIdDescriptionKey is { } descriptionKey)
            SpotifyClientIdRow.SetResourceReference(SettingsRow.DescriptionProperty, descriptionKey);
        else
            SpotifyClientIdRow.ClearValue(SettingsRow.DescriptionProperty);

        SpotifyConnect.IsEnabled = view.CanConnect;
        SpotifyBind.IsEnabled = view.CanBind;
        SpotifyDisconnect.IsEnabled = view.CanDisconnectOrCancel;
        _showingSpotifyCancel = view.UseCancelLabel;
        SpotifyDisconnect.SetResourceReference(ContentControl.ContentProperty,
            view.UseCancelLabel ? "Loc.Media.Spotify.Cancel" : "Loc.Media.Spotify.Disconnect");

        if (view.SummaryKey is null)
            SpotifyGroup.SetResourceReference(SettingsGroup.DescriptionProperty, "Loc.Media.Spotify.Setup");
        else
            SpotifyGroup.Description = Translations.Format("Media.Spotify." + view.SummaryKey, Environment.MachineName);

        var nextText = Translations.Format("Media.Spotify." + view.StatusKey, Environment.MachineName);
        bool textChanged = !string.Equals(_lastSpotifyStatusText, nextText, StringComparison.Ordinal);
        _lastSpotifyStatusText = nextText;
        SpotifyStatus.Text = nextText;
        ApplySpotifyStatusTone(view.Tone, state.IsBound);

        if (scrollIntoView && textChanged && SpotifyStatusBanner.IsVisible)
        {
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (IsLoaded && SpotifyStatusBanner.IsVisible)
                    SpotifyStatusBanner.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
    }

    private void SyncSpotifyClientId(SpotifyConnectionState state, bool initialLoad)
    {
        if (state.Connection is { } saved)
            SpotifyClientId.Text = saved.ClientId;
        else if (state.IsBusy && state.EffectiveClientId.Length > 0)
            SpotifyClientId.Text = state.EffectiveClientId;
        else if (_hadConnectedSpotify || (initialLoad && SpotifyClientId.Text.Length == 0))
            SpotifyClientId.Text = state.EffectiveClientId;

        _hadConnectedSpotify = state.IsConnected;
    }

    private void ApplySpotifyStatusTone(SpotifyStatusTone tone, bool isBound)
    {
        switch (tone)
        {
            case SpotifyStatusTone.Error:
                SpotifyStatusBanner.SetResourceReference(Border.BorderBrushProperty, "AfSettingsValidationBrush");
                SpotifyStatusDot.SetResourceReference(Shape.FillProperty, "AfSettingsValidationBrush");
                SpotifyStatusDot.Opacity = 1;
                SpotifyStatus.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsValidationBrush");
                SpotifyStatus.SetResourceReference(TextBlock.FontWeightProperty, "AppTextMediumFontWeight");
                break;
            case SpotifyStatusTone.Active:
                SpotifyStatusBanner.SetResourceReference(Border.BorderBrushProperty, "AfSettingsStrokeHoverBrush");
                SpotifyStatusDot.SetResourceReference(Shape.FillProperty, isBound ? "AfSettingsCredentialBrush" : "AfSettingsAccentIndicatorBrush");
                SpotifyStatusDot.Opacity = 1;
                SpotifyStatus.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsPrimaryTextBrush");
                SpotifyStatus.SetResourceReference(TextBlock.FontWeightProperty, "AppTextMediumFontWeight");
                break;
            default:
                SpotifyStatusBanner.SetResourceReference(Border.BorderBrushProperty, "AfSettingsDividerBrush");
                SpotifyStatusDot.SetResourceReference(Shape.FillProperty, "AfSettingsSubtleTextBrush");
                SpotifyStatusDot.Opacity = 0.85;
                SpotifyStatus.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsMutedTextBrush");
                SpotifyStatus.SetResourceReference(TextBlock.FontWeightProperty, "AppTextFontWeight");
                break;
        }
    }
}
