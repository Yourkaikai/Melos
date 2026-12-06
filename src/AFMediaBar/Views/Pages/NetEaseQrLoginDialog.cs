namespace AFMediaBar.Views.Pages;

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services.NetEaseMusic;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using Wpf.Ui.Controls;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

internal static class NetEaseQrLoginDialog
{
    public static async Task<QQMusicQrPollResult?> ShowAsync(
        FrameworkElement owner,
        NetEaseQrLoginService qrService,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested || SettingsWindow.FindDialogHost(owner) is not { } host)
            return null;

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ct = lifetime.Token;
        var ring = new ProgressRing { Width = 30, Height = 30, IsIndeterminate = true };
        ring.SetResourceReference(Control.ForegroundProperty, "AfSettingsPopupAccentBrush");
        var image = new Image { Width = 180, Height = 180, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        var qrFrame = new Border
        {
            Background = Brushes.White,
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = image
        };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        status.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsPopupTextBrush");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var instruction = new TextBlock
        {
            Text = Translations.Get("Media.NetEaseFavorite.QrDialog.Instruction"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12)
        };
        instruction.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsPopupMutedTextBrush");
        var retryButton = new Wpf.Ui.Controls.Button
        {
            Content = Translations.Get("Media.QQMusicFavorite.QrDialog.Refresh"),
            Icon = new SymbolIcon(SymbolRegular.ArrowReset24),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0)
        };
        retryButton.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsDialogButtonStyle");

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(instruction);
        stack.Children.Add(qrFrame);
        stack.Children.Add(ring);
        stack.Children.Add(status);
        stack.Children.Add(retryButton);
        var card = new Border
        {
            Width = 326,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 16),
            Child = stack
        };
        card.SetResourceReference(Border.BackgroundProperty, "AfSettingsWellBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "AfSettingsPopupDividerBrush");
        var dialog = new ContentDialog(host)
        {
            Title = Translations.Get("Media.NetEaseFavorite.QrDialog.Title"),
            Content = card,
            CloseButtonText = Translations.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        dialog.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsDialogStyle");

        TaskCompletionSource<bool>? retry = null;
        retryButton.Click += (_, _) => retry?.TrySetResult(true);
        QQMusicQrPollResult? result = null;

        void Display(QQMusicQrPhase phase, string message)
        {
            bool showCode = phase is QQMusicQrPhase.WaitingForScan or QQMusicQrPhase.Scanned;
            bool canRetry = phase is QQMusicQrPhase.Expired or QQMusicQrPhase.Error;
            card.MinHeight = showCode ? 202 : 124;
            ring.Visibility = phase == QQMusicQrPhase.Loading ? Visibility.Visible : Visibility.Collapsed;
            qrFrame.Visibility = showCode ? Visibility.Visible : Visibility.Collapsed;
            instruction.Visibility = phase == QQMusicQrPhase.WaitingForScan ? Visibility.Visible : Visibility.Collapsed;
            retryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
            status.Margin = new Thickness(0, showCode || phase == QQMusicQrPhase.Loading ? 12 : 0, 0, 0);
            status.Text = message;
        }

        async Task RunSessionsAsync()
        {
            while (!ct.IsCancellationRequested)
            {
                image.Source = null;
                Display(QQMusicQrPhase.Loading, Translations.Get("Media.QQMusicFavorite.QrDialog.Loading"));
                try
                {
                    using var session = await qrService.CreateSessionAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    var bitmap = new BitmapImage();
                    using (var stream = new MemoryStream(session.QrBytes))
                    {
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = stream;
                        bitmap.EndInit();
                    }
                    bitmap.Freeze();
                    image.Source = bitmap;
                    Display(QQMusicQrPhase.WaitingForScan, Translations.Get("Media.NetEaseFavorite.QrDialog.Waiting"));

                    while (true)
                    {
                        await Task.Delay(1800, ct);
                        var poll = await qrService.PollStatusAsync(session, ct);
                        ct.ThrowIfCancellationRequested();
                        if (poll.Phase == QQMusicQrPhase.Success)
                        {
                            Display(poll.Phase, Translations.Get("Media.QQMusicFavorite.QrDialog.Success"));
                            await Task.Delay(700, ct);
                            result = poll;
                            dialog.Hide(ContentDialogResult.Primary);
                            return;
                        }
                        if (poll.Phase == QQMusicQrPhase.Expired || poll.Phase == QQMusicQrPhase.Error)
                        {
                            Display(poll.Phase, poll.Phase == QQMusicQrPhase.Expired
                                ? Translations.Get("Media.QQMusicFavorite.QrDialog.Expired")
                                : string.IsNullOrWhiteSpace(poll.Message) ? Translations.Get("Media.QQMusicFavorite.QrDialog.Failed") : poll.Message);
                            break;
                        }
                        if (poll.Phase is QQMusicQrPhase.Scanned or QQMusicQrPhase.WaitingForScan)
                            Display(poll.Phase, Translations.Get(poll.Phase == QQMusicQrPhase.Scanned
                                ? "Media.NetEaseFavorite.QrDialog.Scanned" : "Media.NetEaseFavorite.QrDialog.Waiting"));
                    }
                }
                catch (Exception)
                {
                    ct.ThrowIfCancellationRequested();
                    Display(QQMusicQrPhase.Error, Translations.Get("Media.QQMusicFavorite.QrDialog.Failed"));
                }

                image.Source = null;
                retry = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                await retry.Task.WaitAsync(ct);
                retry = null;
            }
        }

        var shown = dialog.ShowAsync(cancellationToken);
        var sessions = Application.Current.Dispatcher.InvokeAsync(RunSessionsAsync).Task.Unwrap();
        try
        {
            return await shown == ContentDialogResult.Primary ? result : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lifetime.Cancel();
            try { await sessions; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
