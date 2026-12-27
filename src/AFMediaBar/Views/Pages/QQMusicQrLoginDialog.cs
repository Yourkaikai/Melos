using AFMediaBar.Classes.Utils;
namespace AFMediaBar.Views.Pages;

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services.QQMusic;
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

    public static Task<QQMusicQrPollResult?> ShowAsync(
        FrameworkElement owner,
        QQMusicQrLoginService qrService,
        QQMusicQrLoginMethod initialMethod,
        CancellationToken cancellationToken = default) =>
        MusicQrDialog.ShowAsync<QQMusicQrSession>(owner,
            initialMethod == QQMusicQrLoginMethod.WeChat ? MusicQrMethod.WeChat : MusicQrMethod.QQ,
            (method, ct) => qrService.CreateSessionAsync(
                method == MusicQrMethod.WeChat ? QQMusicQrLoginMethod.WeChat : QQMusicQrLoginMethod.QQ, ct),
            session => session.QrBytes, qrService.PollStatusAsync, cancellationToken);
}

internal enum MusicQrMethod { QQ, WeChat, NetEase }

internal sealed class MusicQrDialog
{
    private const string Common = "Loc.Media.QQMusicFavorite.QrDialog.";
    private const string NetEase = "Loc.Media.NetEaseFavorite.QrDialog.";
    private readonly ProgressRing _ring = new() { Width = 30, Height = 30, IsIndeterminate = false };
    private readonly Image _image = new() { Width = 180, Height = 180, Stretch = Stretch.Uniform };
    private readonly Border _qrFrame = new()
    {
        Background = Brushes.White,
        Padding = new Thickness(10),
        CornerRadius = new CornerRadius(12),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel _feedback = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _instruction = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Wpf.Ui.Controls.Button _retryButton = new()
    {
        Icon = new SymbolIcon(SymbolRegular.ArrowReset24),
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 12, 0, 0)
    };
    private readonly Border? _methodTrack;
    private MusicQrMethod _method;
    private CancellationTokenSource? _round;
    private TaskCompletionSource<bool>? _retry;

    internal ContentDialog Dialog { get; }

    internal MusicQrDialog(ContentDialogHost host, MusicQrMethod method)
    {
        _method = method;
        var stack = new StackPanel();
        if (method != MusicQrMethod.NetEase)
        {
            var methods = new UniformGrid { Columns = 2, MinWidth = 186 };
            var qq = CreateTab(MusicQrMethod.QQ, "MethodQQ");
            var weChat = CreateTab(MusicQrMethod.WeChat, "MethodWeChat");
            methods.Children.Add(qq);
            methods.Children.Add(weChat);
            methods.PreviewKeyDown += (_, e) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Left or Key.Right))
                    return;
                var next = e.Key == Key.Left ? qq : weChat;
                next.IsChecked = true;
                next.Focus();
                e.Handled = true;
            };
            _methodTrack = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12),
                Child = methods
            };
            _methodTrack.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsSegmentTrackStyle");
            stack.Children.Add(_methodTrack);
        }

        _ring.SetResourceReference(Control.ForegroundProperty, "AfSettingsPopupAccentBrush");
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
        _qrFrame.Child = _image;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsPopupTextBrush");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _instruction.SetResourceReference(TextBlock.ForegroundProperty, "AfSettingsPopupMutedTextBrush");
        _retryButton.SetResourceReference(ContentControl.ContentProperty, Common + "Refresh");
        _retryButton.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsDialogButtonStyle");
        _retryButton.Click += (_, _) => _retry?.TrySetResult(true);
        _feedback.Children.Add(_ring);
        _feedback.Children.Add(_status);
        _feedback.Children.Add(_instruction);
        _feedback.Children.Add(_retryButton);

        // 保留完整码图和白边，说明在右侧换行，最小设置窗口无需滚动即可扫码。
        var body = new Grid { MinHeight = 200 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(_qrFrame);
        Grid.SetColumn(_feedback, 1);
        body.Children.Add(_feedback);
        stack.Children.Add(body);
        var card = new Border
        {
            Width = 484,
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Child = stack
        };
        card.SetResourceReference(Border.BackgroundProperty, "AfSettingsWellBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "AfSettingsPopupDividerBrush");
        Dialog = new ContentDialog(host) { Content = card, DefaultButton = ContentDialogButton.Close };
        Dialog.SetResourceReference(ContentDialog.TitleProperty, (method == MusicQrMethod.NetEase ? NetEase : Common) + "Title");
        Dialog.SetResourceReference(ContentDialog.CloseButtonTextProperty, "Loc.Common.Cancel");
        Dialog.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsDialogStyle");
        Dialog.Unloaded += (_, _) => StopLoading();
        Display(QQMusicQrPhase.Loading);
    }

    private void StopLoading()
    {
        _ring.IsIndeterminate = false;
        _ring.Visibility = Visibility.Collapsed;
    }

    private RadioButton CreateTab(MusicQrMethod method, string label)
    {
        var tab = new RadioButton { IsChecked = _method == method, IsTabStop = _method == method };
        tab.SetResourceReference(ContentControl.ContentProperty, Common + label);
        tab.SetResourceReference(FrameworkElement.StyleProperty, "AfSettingsCompactOptionStyle");
        tab.Unchecked += (_, _) => tab.IsTabStop = false;
        tab.Checked += (_, _) =>
        {
            tab.IsTabStop = true;
            if (_method == method || _methodTrack?.IsEnabled == false)
                return;
            _method = method;
            Display(QQMusicQrPhase.Loading);
            _round?.Cancel();
        };
        return tab;
    }

    internal void Display(QQMusicQrPhase phase, string? error = null)
    {
        var showCode = phase is QQMusicQrPhase.WaitingForScan or QQMusicQrPhase.Scanned;
        var canRetry = phase is QQMusicQrPhase.Expired or QQMusicQrPhase.Error;
        var moveFocus = !canRetry && _retryButton.IsKeyboardFocusWithin;
        var prefix = _method switch
        {
            MusicQrMethod.NetEase => NetEase,
            MusicQrMethod.WeChat => Common + "WeChat",
            _ => Common
        };
        if (_methodTrack != null)
        {
            _methodTrack.IsEnabled = phase != QQMusicQrPhase.Success;
            _methodTrack.Opacity = _methodTrack.IsEnabled ? 1 : 0.55;
        }

        if (!showCode)
            _image.Source = null;
        _qrFrame.Visibility = showCode ? Visibility.Visible : Visibility.Collapsed;
        _feedback.Margin = new Thickness(showCode ? 18 : 0, 0, 0, 0);
        _ring.IsIndeterminate = phase == QQMusicQrPhase.Loading;
        _ring.Visibility = phase == QQMusicQrPhase.Loading ? Visibility.Visible : Visibility.Collapsed;
        _status.Margin = new Thickness(0, phase == QQMusicQrPhase.Loading ? 12 : 0, 0, 0);
        _status.TextAlignment = showCode ? TextAlignment.Left : TextAlignment.Center;
        _instruction.Visibility = phase == QQMusicQrPhase.WaitingForScan ? Visibility.Visible : Visibility.Collapsed;
        _instruction.SetResourceReference(TextBlock.TextProperty, prefix + "Instruction");
        _retryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        if (phase == QQMusicQrPhase.Error && !string.IsNullOrWhiteSpace(error))
            _status.Text = error;
        else
            _status.SetResourceReference(TextBlock.TextProperty, phase switch
            {
                QQMusicQrPhase.Loading => Common + "Loading",
                QQMusicQrPhase.WaitingForScan => prefix + "Waiting",
                QQMusicQrPhase.Scanned => prefix + "Scanned",
                QQMusicQrPhase.Success => Common + "Success",
                QQMusicQrPhase.Expired => Common + "Expired",
                _ => Common + "Failed"
            });

        if (moveFocus)
            Dialog.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void LoadCode(byte[] bytes)
    {
        if (bytes.Length is 0 or > 1024 * 1024) throw new InvalidDataException("Invalid QR data size");
        using var stream = new MemoryStream(bytes, writable: false);
        using (var probe = new ArtworkLoader.ThumbnailDecodeStream(stream))
        {
            var frames = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames;
            if (frames.Count != 1 || frames[0].PixelWidth is <= 0 or > 2048 || frames[0].PixelHeight is <= 0 or > 2048)
                throw new InvalidDataException("Invalid QR dimensions");
        }
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        using var decoder = new ArtworkLoader.ThumbnailDecodeStream(stream);
        bitmap.StreamSource = decoder;
        bitmap.EndInit();
        bitmap.Freeze();
        _image.Source = bitmap;
        Display(QQMusicQrPhase.WaitingForScan);
    }

    internal static async Task<QQMusicQrPollResult?> ShowAsync<TSession>(
        FrameworkElement owner,
        MusicQrMethod initialMethod,
        Func<MusicQrMethod, CancellationToken, Task<TSession>> createSession,
        Func<TSession, byte[]> getCode,
        Func<TSession, CancellationToken, Task<QQMusicQrPollResult>> pollStatus,
        CancellationToken cancellationToken) where TSession : IDisposable
    {
        if (cancellationToken.IsCancellationRequested || SettingsWindow.FindDialogHost(owner) is not { } host)
            return null;

        var view = new MusicQrDialog(host, initialMethod);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ct = lifetime.Token;
        QQMusicQrPollResult? result = null;

        var shown = view.Dialog.ShowAsync(cancellationToken);
        var sessions = host.Dispatcher.InvokeAsync(async () =>
        {
            result = await view.RunSessionsAsync(createSession, getCode, pollStatus, ct);
            ct.ThrowIfCancellationRequested();
            view.Dialog.Hide(ContentDialogResult.Primary);
        }).Task.Unwrap();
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
            view.StopLoading();
            lifetime.Cancel();
            try { await sessions; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            view._image.Source = null;
        }
    }

    internal async Task<QQMusicQrPollResult> RunSessionsAsync<TSession>(
        Func<MusicQrMethod, CancellationToken, Task<TSession>> createSession,
        Func<TSession, byte[]> getCode,
        Func<TSession, CancellationToken, Task<QQMusicQrPollResult>> pollStatus,
        CancellationToken ct) where TSession : IDisposable
    {
        async Task<QQMusicQrPollResult?> RunRoundAsync(MusicQrMethod method, CancellationToken token)
        {
            // 微信长轮询自带服务端等待，QQ 和网易云沿用各自的轮询间隔。
            var delay = method switch { MusicQrMethod.WeChat => 250, MusicQrMethod.NetEase => 1800, _ => 1500 };
            try
            {
                using var session = await createSession(method, token);
                token.ThrowIfCancellationRequested();
                LoadCode(getCode(session));
                var failures = 0;
                while (true)
                {
                    await Task.Delay(delay, token);
                    QQMusicQrPollResult poll;
                    try
                    {
                        poll = await pollStatus(session, token);
                        failures = 0;
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested && failures < 2 &&
                        (ex is OperationCanceledException || ex is System.Net.Http.HttpRequestException http &&
                            (!http.StatusCode.HasValue || (int)http.StatusCode >= 500)))
                    {
                        await Task.Delay(500 * ++failures, token);
                        continue;
                    }
                    token.ThrowIfCancellationRequested();
                    Display(poll.Phase, poll.Message);
                    if (poll.Phase == QQMusicQrPhase.Success)
                    {
                        await Task.Delay(700, token);
                        return poll;
                    }
                    if (poll.Phase is QQMusicQrPhase.Expired or QQMusicQrPhase.Error)
                        return null;
                }
            }
            catch (Exception)
            {
                // QQ → 微信 → QQ 也会回到同一选项。旧请求迟到失败时，以该轮的令牌判断结果是否仍有效。
                token.ThrowIfCancellationRequested();
                Display(QQMusicQrPhase.Error);
                return null;
            }
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var round = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _round = round;
            try
            {
                Display(QQMusicQrPhase.Loading);
                if (await RunRoundAsync(_method, round.Token) is { } result)
                    return result;

                _retry = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                await _retry.Task.WaitAsync(round.Token);
            }
            catch (OperationCanceledException) when (round.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                // 切换方式会同时取消请求和等待刷新，下一轮直接使用最后选中的方式。
            }
            finally
            {
                _round = null;
                _retry = null;
            }
        }
    }
}
