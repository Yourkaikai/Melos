using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class UpdateAlbumCardTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [STATestMethod]
    [DataRow(LocalizationLanguage.SimplifiedChinese, "#6682CD")]
    [DataRow(LocalizationLanguage.TraditionalChinese, "#DE7144")]
    [DataRow(LocalizationLanguage.English, "#31866C")]
    public void UpdateCardKeepsItsActionsAndArtworkThroughAllPhases(LocalizationLanguage language, string color)
    {
        var previous = Translations.ActiveLanguage;
        var store = new UpdatePackageStore(Path.GetTempPath());
        using var service = new UpdateService(new UpdateManifestClient(), new UpdatePackageDownloader(store),
            store, new InstalledApplicationProbe(), new InstallCoordinatorMutex());
        UpdateCeremonyCardWindow? card = null;
        try
        {
            Translations.SetActiveLanguage(language);
            string[] notes =
            [
                "专注模式的 28 个背景重新调整了配色和歌词间距。打开设置时，画面会为面板让出空间，悬停就能预览字体和笔触。",
                "专注模式的播放栏可以直接换背景、调歌词和拍照。修复单句逐字播放时，后半句提前露出灰字的问题。",
                "长按任务栏胶囊更容易拖出，拖动时更跟手。关闭开始菜单或快速设置后，胶囊也能更快恢复。",
                "全屏看视频或玩游戏时，任务栏胶囊会自动隐藏。开启全屏胶囊后，拖过的位置会保留，暂停音乐时它会收起。",
                "设置里新增「感谢名单」，支持自愿署名和补登。在「关于与更新」里，升级后也能随时翻看历史更新。"
            ];
            var manifest = new UpdateManifest("2.0.21", null, "Melos V2.0.21", notes, null, "https://example.org/",
                null, false, [new UpdatePackageAsset("https://example.org/package.exe", 129029619, new string('a', 64))], null, null);
            var state = new UpdateState(UpdatePhase.Available, "2.0.20", manifest, 0, null, null, false, false, null);
            typeof(UpdateService).GetField("_state", Private)!.SetValue(service, state);
            card = (UpdateCeremonyCardWindow)Activator.CreateInstance(typeof(UpdateCeremonyCardWindow),
                Private, null, [service, null, false, null, false], null)!;
            card.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
            void Call(string name, params object[] args) => card.GetType().GetMethod(name, Private)!.Invoke(card, args);
            FrameworkElement Element(string name) => (FrameworkElement)card.FindName(name);
            var root = Element("CardRoot");
            var art = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
            var drawing = new DrawingVisual();
            using (var dc = drawing.RenderOpen())
                dc.DrawRectangle((Brush)new BrushConverter().ConvertFromString(color)!, null, new Rect(0, 0, 64, 64));
            art.Render(drawing);
            art.Freeze();
            Call("ApplyContrast", false);
            Call("ApplyAlbumTone", art);
            Call("ApplyContrast", false);
            var surface = (GradientBrush)card.Resources["UpdatePaper"];
            Assert.IsTrue(surface.IsFrozen);
            Assert.IsTrue(OklchColor.FromColor(surface.GradientStops[0].Color).C > 0.008);
            foreach (var stop in surface.GradientStops)
            foreach (string key in new[] { "UpdateMeta", "UpdateHeading", "UpdateDetail", "UpdateArrow", "UpdateGhost" })
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(((SolidColorBrush)card.Resources[key]).Color, stop.Color) >= 4.5, key);

            Call("HandleLiveStateChanged", state with { Manifest = manifest with { Changelog = [], Title = new string('A', 230) } });
            Assert.AreEqual(Visibility.Collapsed, Element("ChangelogCard").Visibility);
            foreach (var phase in new[] { UpdatePhase.Available, UpdatePhase.Downloading, UpdatePhase.Verifying, UpdatePhase.Failed, UpdatePhase.Ready })
            {
                Call("HandleLiveStateChanged", state with { Phase = phase, ProgressPercent = 62,
                    FailureReason = phase == UpdatePhase.Failed ? language switch
                    {
                        LocalizationLanguage.English => "The connection timed out. Check your network and try again.",
                        LocalizationLanguage.TraditionalChinese => "連線逾時，請檢查網路後重試。",
                        _ => "连接超时，请检查网络后重试。"
                    } : null });
                if (phase == UpdatePhase.Downloading) Call("UpdateProgressVisuals", 62d);
                if (phase == UpdatePhase.Verifying) Call("UpdateProgressVisuals", 98d);
                root.Measure(new Size(card.Width, double.PositiveInfinity));
                root.Arrange(new Rect(0, 0, card.Width, root.DesiredSize.Height));
                root.UpdateLayout();
                Assert.AreSame(surface, card.Resources["UpdatePaper"]);
                var folder = Element("ReadyFolderButton");
                if (phase == UpdatePhase.Ready && !service.IsIsolated)
                {
                    Assert.AreEqual(Visibility.Visible, folder.Visibility);
                    var pathBounds = folder.TransformToAncestor(root).TransformBounds(new Rect(folder.RenderSize));
                    var install = Element("CeremonyPrimaryActionButton");
                    Assert.IsTrue(pathBounds.Width > 40 && pathBounds.Right <= install.TranslatePoint(new Point(), root).X);
                }
                else Assert.AreEqual(Visibility.Collapsed, folder.Visibility);
                var action = Element(phase == UpdatePhase.Available ? "UpdateNowButton" : "CeremonySecondaryActionButton");
                var bounds = action.TransformToAncestor(root).TransformBounds(new Rect(action.RenderSize));
                Assert.IsTrue(bounds.Width > 70 && bounds.Right <= root.ActualWidth - 20
                    && bounds.Bottom <= root.ActualHeight - 16, $"{phase} {bounds}");
                if (phase == UpdatePhase.Available)
                {
                    Assert.AreEqual(Visibility.Visible, Element("ChangelogCard").Visibility);
                    var notesView = (ScrollViewer)Element("NotesScroll");
                    Assert.IsTrue(notesView.ScrollableHeight > 0);
                    Assert.AreEqual(notes.Length, ((StackPanel)Element("ChangelogItemsHost")).Children.Count);
                    Assert.AreEqual(Visibility.Visible, Element("ViewFullChangelogButton").Visibility);
                    Assert.IsFalse(((TextBlock)Element("HeadlineText")).Text.Contains(manifest.Version));
                }
                if (Environment.GetEnvironmentVariable("MELOS_AUDIT_VISUALS") is not { } output) continue;
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(card.Width * 2),
                    (int)Math.Ceiling(root.DesiredSize.Height * 2), 192, 192, PixelFormats.Pbgra32);
                bitmap.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(Path.Combine(output, $"update-{language}-{phase}.png"));
                encoder.Save(stream);
            }
        }
        finally
        {
            card?.Close();
            Translations.SetActiveLanguage(previous);
        }
    }
}
