using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Resources;
using AFMediaBar.Views.Pages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ContentDialogHost = Wpf.Ui.Controls.ContentDialogHost;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 只用离线状态验证扫码窗口，不调用登录服务。
/// Exercises the QR dialogs offline without contacting login services.
/// </summary>
[TestClass]
public sealed class MusicQrDialogTests
{
    [STATestMethod]
    public void Bug957_LoadingRingStopsOnScanErrorAndClose()
    {
        var view = new MusicQrDialog(new ContentDialogHost(), MusicQrMethod.WeChat);
        var ring = Descendants<Wpf.Ui.Controls.ProgressRing>((Border)view.Dialog.Content).Single();
        Assert.IsTrue(ring.IsIndeterminate);
        view.Display(QQMusicQrPhase.WaitingForScan);
        Assert.IsFalse(ring.IsIndeterminate);
        view.Display(QQMusicQrPhase.Error);
        Assert.IsFalse(ring.IsIndeterminate);
        view.Display(QQMusicQrPhase.Loading);
        Assert.IsTrue(ring.IsIndeterminate);
        view.Dialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.IsFalse(ring.IsIndeterminate);
    }

    [STATestMethod]
    public void Bug177_ThreeLanguagesFitTheSmallWindowAndRefreshInPlace()
    {
        foreach (var method in Enum.GetValues<MusicQrMethod>())
        {
            var view = new MusicQrDialog(new ContentDialogHost(), method);
            var card = (Border)view.Dialog.Content;
            var image = Descendants<Image>(card).Single();
            image.Source = new DrawingImage(new GeometryDrawing(Brushes.Gray, null, new RectangleGeometry(new Rect(0, 0, 180, 180))));
            var prefix = method == MusicQrMethod.NetEase ? "Media.NetEaseFavorite.QrDialog." : "Media.QQMusicFavorite.QrDialog.";
            var methodPrefix = method == MusicQrMethod.WeChat ? prefix + "WeChat" : prefix;
            view.Display(QQMusicQrPhase.WaitingForScan);
            foreach (var language in Enum.GetValues<LocalizationLanguage>())
            {
                foreach (var key in Translations.Keys.Where(x => x.Contains(".QrDialog.") || x == "Common.Cancel"))
                    view.Dialog.Resources["Loc." + key] = Translations.Get(key, language);
                Assert.AreEqual(Translations.Get(prefix + "Title", language), view.Dialog.Title);
                Assert.AreEqual(Translations.Get("Common.Cancel", language), view.Dialog.CloseButtonText);
                var copy = Descendants<TextBlock>(card).Select(t => t.Text).ToArray();
                CollectionAssert.Contains(copy, Translations.Get(methodPrefix + "Waiting", language));
                CollectionAssert.Contains(copy, Translations.Get(methodPrefix + "Instruction", language));

                // 720 × 496 设置窗口扣除标题、操作区和边距后可用约 310 DIP。
                card.Measure(new Size(496, double.PositiveInfinity));
                card.Arrange(new Rect(card.DesiredSize));
                Assert.IsTrue(card.DesiredSize.Height <= 310);
                Assert.AreEqual(new Size(180, 180), image.RenderSize);
                Assert.IsTrue(image.TranslatePoint(new Point(180, 180), card).Y <= 310);
            }

            view.Display(QQMusicQrPhase.Error, "Transient error");
            view.Display(QQMusicQrPhase.Expired);
            Assert.AreEqual(Visibility.Collapsed, ((Border)image.Parent).Visibility);
            Assert.AreEqual(Visibility.Visible, Descendants<Wpf.Ui.Controls.Button>(card).Single().Visibility);
            Assert.IsTrue(Descendants<TextBlock>(card).Any(t =>
                t.Text == Translations.Get("Media.QQMusicFavorite.QrDialog.Expired", LocalizationLanguage.English)));
        }
    }

    [STATestMethod]
    public void Bug178_StaleFailureAfterSwitchingBackDoesNotBlockTheNewRound()
    {
        var view = new MusicQrDialog(new ContentDialogHost(), MusicQrMethod.WeChat);
        var card = (Border)view.Dialog.Content;
        var tabs = Descendants<RadioButton>(card).ToArray();
        Assert.IsTrue(tabs[1].IsTabStop && !tabs[0].IsTabStop);
        var attempts = new List<MusicQrMethod>();
        bool switched = false;
        using var lifetime = new CancellationTokenSource();
        using var session = new MemoryStream();
        Task<MemoryStream> Create(MusicQrMethod method, CancellationToken token)
        {
            attempts.Add(method);
            if (attempts.Count == 1)
            {
                tabs[0].IsChecked = true;
                tabs[1].IsChecked = true;
                switched = token.IsCancellationRequested;
                throw new IOException("late failure");
            }
            if (attempts.Count == 2)
                throw new TaskCanceledException("timeout");
            return Task.FromResult(session);
        }

        var dispatcher = Dispatcher.CurrentDispatcher;
        var run = dispatcher.InvokeAsync(() => view.RunSessionsAsync<MemoryStream>(
            Create, _ => throw new InvalidDataException("bad image"),
            (_, _) => throw new InvalidOperationException("unexpected poll"), lifetime.Token)).Task.Unwrap();
        PumpUntil(() => attempts.Count >= 2);
        Assert.IsTrue(switched);
        Assert.IsTrue(tabs[1].IsTabStop && !tabs[0].IsTabStop);
        var retry = Descendants<Wpf.Ui.Controls.Button>(card).Single();
        Assert.AreEqual(Visibility.Visible, retry.Visibility);
        retry.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        PumpUntil(() => attempts.Count >= 3);
        Assert.IsFalse(session.CanRead, "A failed round must dispose its session before waiting for retry.");
        lifetime.Cancel();
        PumpUntil(() => run.IsCompleted);
        Assert.IsTrue(run.IsCanceled);
        CollectionAssert.AreEqual(new[] { MusicQrMethod.WeChat, MusicQrMethod.WeChat, MusicQrMethod.WeChat }, attempts);
    }

    private static void PumpUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(10), DispatcherPriority.ApplicationIdle,
            (_, _) => frame.Continue = !done() && !timeout.IsCancellationRequested, Dispatcher.CurrentDispatcher);
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(done());
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
