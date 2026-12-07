namespace AFMediaBar.Views.Pages;

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using Wpf.Ui.Controls;
using Image = System.Windows.Controls.Image;
using TextBlock = System.Windows.Controls.TextBlock;

internal static class QQMusicQrLoginDialog
{
    public static Task<QQMusicQrPollResult?> ShowAsync(
        FrameworkElement owner,
        QQMusicQrLoginService qrService,
        CancellationToken cancellationToken = default) =>
        ShowAsync(owner, qrService, QQMusicQrLoginMethod.QQ, cancellationToken);

    public static async Task<QQMusicQrPollResult?> ShowAsync(
        FrameworkElement owner,
        QQMusicQrLoginService qrService,
        QQMusicQrLoginMethod initialMethod,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested || SettingsWindow.FindDialogHost(owner) is not { } host)
            return null;

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ct = lifetime.Token;
        var currentMethod = initialMethod;

        var qqTab = new RadioButton
        {
            Content = Translations.Get("Media.QQMusicFavorite.QrDialog.MethodQQ"),
            GroupName = "QQMusicQrMethod",
            IsChecked = currentMethod == QQMusicQrLoginMethod.QQ
        };
        qqTab.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsCompactOptionStyle");

        var weChatTab = new RadioButton
        {
            Content = Translations.Get("Media.QQMusicFavorite.QrDialog.MethodWeChat"),
            GroupName = "QQMusicQrMethod",
            IsChecked = currentMethod == QQMusicQrLoginMethod.WeChat
        };
        weChatTab.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsCompactOptionStyle");

        var methodGrid = new UniformGrid { Columns = 2, MinWidth = 186 };
        methodGrid.Children.Add(qqTab);
        methodGrid.Children.Add(weChatTab);

        var methodTrack = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
            Child = methodGrid
        };
        methodTrack.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsSegmentTrackStyle");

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
        stack.Children.Add(methodTrack);
        stack.Children.Add(instruction);
        stack.Children.Add(qrFrame);
        stack.Children.Add(ring);
        stack.Children.Add(status);
        stack.Children.Add(retryButton);
        var card = new Border
        {
            Width = 326,
            MinHeight = 368,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 16, 18, 16),
            Child = stack
        };
        card.SetResourceReference(Border.BackgroundProperty, "AfSettingsWellBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "AfSettingsPopupDividerBrush");
        var dialog = new ContentDialog(host)
        {
            Title = Translations.Get("Media.QQMusicFavorite.QrDialog.Title"),
            Content = card,
            CloseButtonText = Translations.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        dialog.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsDialogStyle");

        TaskCompletionSource<bool>? retry = null;
        CancellationTokenSource? sessionCts = null;
        bool isSucceeded = false;

        void SwitchMethod(QQMusicQrLoginMethod target)
        {
            if (isSucceeded || currentMethod == target)
                return;
            currentMethod = target;
            sessionCts?.Cancel();
            retry?.TrySetResult(true);
        }

        qqTab.Checked += (_, _) => SwitchMethod(QQMusicQrLoginMethod.QQ);
        weChatTab.Checked += (_, _) => SwitchMethod(QQMusicQrLoginMethod.WeChat);
        retryButton.Click += (_, _) => retry?.TrySetResult(true);
        QQMusicQrPollResult? result = null;

        string WaitingText(QQMusicQrLoginMethod m) => Translations.Get(
            m == QQMusicQrLoginMethod.WeChat
                ? "Media.QQMusicFavorite.QrDialog.WeChatWaiting"
                : "Media.QQMusicFavorite.QrDialog.Waiting");

        string ScannedText(QQMusicQrLoginMethod m) => Translations.Get(
            m == QQMusicQrLoginMethod.WeChat
                ? "Media.QQMusicFavorite.QrDialog.WeChatScanned"
                : "Media.QQMusicFavorite.QrDialog.Scanned");

        string InstructionText(QQMusicQrLoginMethod m) => Translations.Get(
            m == QQMusicQrLoginMethod.WeChat
                ? "Media.QQMusicFavorite.QrDialog.WeChatInstruction"
                : "Media.QQMusicFavorite.QrDialog.Instruction");

        void Display(QQMusicQrPhase phase, string message, QQMusicQrLoginMethod method)
        {
            bool showCode = phase is QQMusicQrPhase.WaitingForScan or QQMusicQrPhase.Scanned;
            bool canRetry = phase is QQMusicQrPhase.Expired or QQMusicQrPhase.Error;
            bool isSuccess = phase == QQMusicQrPhase.Success;
            methodTrack.IsEnabled = !isSuccess;
            methodTrack.Opacity = isSuccess ? 0.55 : 1.0;
            ring.Visibility = phase == QQMusicQrPhase.Loading ? Visibility.Visible : Visibility.Collapsed;
            qrFrame.Visibility = showCode ? Visibility.Visible : Visibility.Collapsed;
            instruction.Text = InstructionText(method);
            instruction.Visibility = phase == QQMusicQrPhase.WaitingForScan ? Visibility.Visible : Visibility.Collapsed;
            retryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
            status.Margin = new Thickness(0, showCode || phase == QQMusicQrPhase.Loading ? 12 : 0, 0, 0);
            status.Text = message;
        }

        async Task RunSessionsAsync()
        {
            while (!ct.IsCancellationRequested)
            {
                var method = currentMethod;
                using var roundCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                sessionCts = roundCts;
                var roundToken = roundCts.Token;

                image.Source = null;
                Display(QQMusicQrPhase.Loading, Translations.Get("Media.QQMusicFavorite.QrDialog.Loading"), method);
                try
                {
                    using var session = await qrService.CreateSessionAsync(method, roundToken);
                    roundToken.ThrowIfCancellationRequested();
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
                    Display(QQMusicQrPhase.WaitingForScan, WaitingText(method), method);

                    while (!roundToken.IsCancellationRequested)
                    {
                        // 微信长轮询自带服务端等待，只需短间隔；QQ 轮询按 1.5 秒节奏。
                        await Task.Delay(method == QQMusicQrLoginMethod.WeChat ? 250 : 1500, roundToken);
                        var poll = await qrService.PollStatusAsync(session, roundToken);
                        roundToken.ThrowIfCancellationRequested();
                        if (poll.Phase == QQMusicQrPhase.Success)
                        {
                            isSucceeded = true;
                            Display(poll.Phase, Translations.Get("Media.QQMusicFavorite.QrDialog.Success"), method);
                            await Task.Delay(700, ct);
                            result = poll;
                            dialog.Hide(ContentDialogResult.Primary);
                            return;
                        }
                        if (poll.Phase == QQMusicQrPhase.Expired || poll.Phase == QQMusicQrPhase.Error)
                        {
                            Display(poll.Phase, poll.Phase == QQMusicQrPhase.Expired
                                ? Translations.Get("Media.QQMusicFavorite.QrDialog.Expired")
                                : string.IsNullOrWhiteSpace(poll.Message) ? Translations.Get("Media.QQMusicFavorite.QrDialog.Failed") : poll.Message,
                                method);
                            break;
                        }
                        if (poll.Phase is QQMusicQrPhase.Scanned or QQMusicQrPhase.WaitingForScan)
                            Display(poll.Phase, poll.Phase == QQMusicQrPhase.Scanned
                                ? ScannedText(method) : WaitingText(method), method);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && roundToken.IsCancellationRequested)
                {
                    // 用户切换了 QQ / 微信标签页：立即进入下一轮拉取新二维码。
                    continue;
                }
                catch (Exception)
                {
                    ct.ThrowIfCancellationRequested();
                    Display(QQMusicQrPhase.Error, Translations.Get("Media.QQMusicFavorite.QrDialog.Failed"), method);
                }

                if (currentMethod != method)
                {
                    continue;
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
