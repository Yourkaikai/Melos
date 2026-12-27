using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>桌面卡片的封面播放与细进度条交互。 / Playback covers and hairline seek controls on desktop cards.</summary>
[TestClass]
[DoNotParallelize]
public sealed class DesktopCardAvailabilityTests
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;

    private static DesktopMusicCardWindow CreateCard()
    {
        // Use the card's real snapshot renderer with detached WPF elements and no media or audio service.
        var type = typeof(DesktopMusicCardWindow);
        var card = (DesktopMusicCardWindow)RuntimeHelpers.GetUninitializedObject(type);
        typeof(FrameworkElement).GetConstructor(Type.EmptyTypes)!.Invoke(card, null);
        AttachMaterialLayers(card);
        foreach (var field in type.GetFields(Members))
        {
            if (typeof(System.Windows.Controls.Primitives.ButtonBase).IsAssignableFrom(field.FieldType) || field.FieldType == typeof(TextBlock) ||
                field.FieldType == typeof(HiFiTransportIcon) || field.FieldType == typeof(Image) ||
                field.Name is "WideProgressSlider" or "BarProgressHitHost" or "SquareProgressHitHost" or
                    "WideArtworkPlaceholder" or "BarArtworkPlaceholder" or "SquareArtworkPlaceholder" or
                    "BarStandbySleeve" or "SquareStandbySleeve" or "WideStandbySleeve" or "StandbySleeveVisual")
                field.SetValue(card, Activator.CreateInstance(field.FieldType));
        }

        return card;
    }

    internal static void AttachMaterialLayers(DesktopMusicCardWindow card)
    {
        var type = typeof(DesktopMusicCardWindow);
        type.GetField("_desktopAppearance", Members)!.SetValue(card, DesktopCardSettings.Default);
        foreach (var field in type.GetFields(Members))
            if (field.Name is "ColorFieldBaseBrush" or "CardContourGlow" or "SelectedStyleHint" or
                "PopLyricsTrack" or "PopLyricsDot" or "PopHideArtworkTrack" or "PopHideArtworkDot" ||
                field.Name.StartsWith("ShadowLayer", StringComparison.Ordinal))
                field.SetValue(card, Activator.CreateInstance(field.FieldType));
    }

    [STATestMethod]
    [DataRow("Wide", 236, 25, 184, 207)]
    [DataRow("Square", 272, 30, 189, 211)]
    public void Bug425_WhiteArtworkKeepsSourceTitleAndArtistReadable(string style, int side, int source, int title, int artist)
    {
        // Render the actual art and both scrims without glyphs. Probe the least shaded edge of each text line.
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XNamespace w = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var doc = XDocument.Load(System.IO.Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/DesktopMusicCardWindow.xaml"));
        var image = doc.Descendants(w + "Image").Single(e => (string?)e.Attribute(x + "Name") == style + "ArtworkImage");
        var brushes = doc.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "CardJacketTitleInk").Parent!;
        var layers = image.Parent!.Elements(w + "Border").Where(b => (string?)b.Attribute("VerticalAlignment") is "Top" or "Bottom");
        var fragment = new XElement(w + "Grid", new XAttribute(XNamespace.Xmlns + "x", x),
            new XElement(w + "Grid.Resources", brushes), image, layers);
        var host = (Grid)XamlReader.Parse(fragment.ToString());
        var art = (Image)host.Children[0];
        art.Source = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new[] { -1 }, 4);
        host.Measure(new Size(side, side));
        host.Arrange(new Rect(0, 0, side, side));
        host.UpdateLayout();
        var surface = new RenderTargetBitmap(side * 2, side * 2, 192, 192, PixelFormats.Pbgra32);
        surface.Render(host);
        double Contrast(string key, int row, double opacity)
        {
            var p = new byte[4];
            surface.CopyPixels(new Int32Rect(80, 2 * row, 1, 1), p, 4, 0);
            var ink = ((SolidColorBrush)host.Resources[key]).Color;
            byte Blend(byte bg, byte fg) => (byte)Math.Round(bg + (fg - bg) * opacity);
            return PanelArtworkPalettePolicy.ContrastRatio(Color.FromRgb(p[2], p[1], p[0]),
                Color.FromRgb(Blend(p[2], ink.R), Blend(p[1], ink.G), Blend(p[0], ink.B)));
        }

        var card = CreateCard();
        var paused = MediaSnapshot.Disconnected with { IsConnected = true, Artwork = (BitmapSource)art.Source };
        typeof(DesktopMusicCardWindow).GetMethod("SyncMultiStyleSnapshot", Members)!.Invoke(card,
            [paused, true, false, true, "Test", "Song", "Artist"]);
        double labelOpacity = (style == "Wide" ? card.WideSourceNameText : card.SquareSourceNameText).Opacity;
        double artistOpacity = (double)doc.Descendants(w + "TextBlock")
            .Single(t => (string?)t.Attribute(x + "Name") == style + "ArtistText").Attribute("Opacity")!;
        double labelRatio = Contrast("CardJacketLabelInk", source, labelOpacity);
        double titleRatio = Contrast("CardJacketTitleInk", title, 1);
        double artistRatio = Contrast($"Card{style}ArtistInk", artist, artistOpacity);
        Assert.IsTrue(Math.Min(labelRatio, Math.Min(titleRatio, artistRatio)) >= 4.5,
            $"{style} source {labelRatio:F2}, title {titleRatio:F2}, artist {artistRatio:F2}");
    }

    [STATestMethod]
    public void Bug421_EnabledToolsUseOneReadableFadeWithoutChangingTheTransportInk()
    {
        var card = CreateCard();
        var type = typeof(DesktopMusicCardWindow);
        foreach (var f in type.GetFields(Members))
            if (f.FieldType == typeof(GradientStop) || f.FieldType == typeof(SolidColorBrush) ||
                f.Name is "BarUtilityActionsHost" or "PinIcon" or "WidePinIcon" or "BarPinIcon" or "SquarePinIcon" or
                    "PinActiveBg" or "WidePinActiveBg" or "BarPinActiveBg" or "SquarePinActiveBg")
                f.SetValue(card, Activator.CreateInstance(f.FieldType));
        type.GetField("_snapshot", Members)!.SetValue(card, MediaSnapshot.Disconnected);
        type.GetField("_activeStyle", Members)!.SetValue(card, DesktopCardStyle.MinimalLyricBar);
        var apply = type.GetMethod("ApplyColorFieldAppearance", Members)!;
        var pin = type.GetMethod("UpdatePinVisual", Members)!;
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings());
            pin.Invoke(card, [false]);
            Assert.IsFalse(card.BarPinIcon.Filled);
            foreach (byte level in Enumerable.Range(0, 256).Select(i => (byte)i))
            {
                var background = Color.FromRgb(level, level, level);
                SettingsManager.Current.FullPanelPresentation = new FullPanelPresentationSettings
                {
                    VisualTheme = PlayerVisualTheme.SolidColor, SolidFollowArtwork = false,
                    SolidBackgroundColor = $"#{level:X2}{level:X2}{level:X2}"
                };
                apply.Invoke(card, [false]);
                var field = SolidCardThemePalette.BuildColorFieldPalette(background, false, SystemParameters.HighContrast);
                Assert.AreEqual(field.DockInk, ((SolidColorBrush)card.Resources["HiFiDockInkBrush"]).Color);
                double alpha = card.BarUtilityActionsHost.Opacity * card.BarPinIcon.Opacity;
                byte value = (byte)Math.Round(level + (field.DockInkStrong.R - level) * alpha);
                double ratio = PanelArtworkPalettePolicy.ContrastRatio(background, Color.FromRgb(value, value, value));
                Assert.IsTrue(ratio >= 3 && alpha < 1, $"gray={level}, effective opacity={alpha}, contrast={ratio}");
            }
            pin.Invoke(card, [true]);
            Assert.IsTrue(card.BarPinIcon.Filled);
            Assert.AreEqual(1.0, card.BarPinIcon.Opacity);
            pin.Invoke(card, [false]);
            Assert.AreEqual(1.0, card.BarPinIcon.Opacity);
            Assert.IsFalse(card.BarPinIcon.Filled);
        }
        finally { SettingsManager.Replace(previous); }
    }

    [STATestMethod]
    public void Bug424_CardToolsExposeTheirCurrentActionAsTheAutomationName()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "AFMediaBar.slnx")))
            root = root.Parent;
        var doc = XDocument.Load(Path.Combine(root!.FullName, "src", "AFMediaBar", "Views", "Windows", "DesktopMusicCardWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        string[] hosts = ["TopActionsHost", "WideTopActionsHost", "BarUtilityActionsHost", "SquareTopActionsHost"];
        var tools = doc.Descendants().Where(n => hosts.Contains((string?)n.Attribute(x + "Name")))
            .SelectMany(host => host.Elements()).Where(n => n.Name.LocalName == "Button").ToArray();
        Assert.AreEqual(15, tools.Length);
        foreach (var tool in tools)
        {
            // Exercise the actual XAML name binding without loading artwork, playback or the window.
            var binding = tool.Attribute("AutomationProperties.Name");
            Assert.IsNotNull(binding, (string?)tool.Attribute(x + "Name"));
            var node = new XElement(doc.Root!.GetDefaultNamespace() + "Button", binding);
            var button = (Button)XamlReader.Parse(node.ToString());
            var peer = new ButtonAutomationPeer(button);
            foreach (string action in new[] { "置顶", "Unpin", "釘選" })
            {
                button.ToolTip = action;
                Assert.AreEqual(action, peer.GetName());
            }
        }
    }

    [STATestMethod]
    [DataRow("HiFiPlayOrbFillBrush")]
    [DataRow("HiFiPlayOrbBorderBrush")]
    [DataRow("HiFiProgressTrackBrush")]
    [DataRow("HiFiProgressFill")]
    [DataRow("HiFiProgressRimBrush")]
    [DataRow("HiFiProgressGlowBrush")]
    [DataRow("HiFiProgressWideGlowBrush")]
    [DataRow("HiFiProgressTrackLightBrush")]
    [DataRow("HiFiProgressTipSheenBrush")]
    [DataRow("HiFiThumbFill")]
    public void Bug422_FrozenGradientRecolorPreservesTheDesignAndOriginal(string key)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Resources/HiFiPanelResources.xaml");
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var node = System.Xml.Linq.XDocument.Load(path).Descendants().Single(e => (string?)e.Attribute(x + "Key") == key);
        node.Attribute(x + "Key")!.Remove();
        var source = (LinearGradientBrush)System.Windows.Markup.XamlReader.Parse(node.ToString());
        var offsets = source.GradientStops.Select(s => s.Offset).ToArray();
        var original = source.GradientStops.Select(s => s.Color).ToArray();
        source.Freeze();

        var card = CreateCard();
        card.Resources.MergedDictionaries.Add(new ResourceDictionary { [key] = source });
        var tint = typeof(DesktopMusicCardWindow).GetMethod("TintResourceGradient", Members)!;
        foreach (var color in new[] { Colors.White, Colors.Black })
        {
            var next = Enumerable.Repeat(color, offsets.Length).ToArray();
            tint.Invoke(card, [key, next, source.StartPoint.X == source.EndPoint.X]);
            var current = (LinearGradientBrush)card.Resources[key];
            Assert.AreEqual(source.StartPoint, current.StartPoint);
            Assert.AreEqual(source.EndPoint, current.EndPoint);
            Assert.AreEqual(source.Opacity, current.Opacity);
            Assert.AreEqual(source.ColorInterpolationMode, current.ColorInterpolationMode);
            CollectionAssert.AreEqual(offsets, current.GradientStops.Select(s => s.Offset).ToArray());
            CollectionAssert.AreEqual(next, current.GradientStops.Select(s => s.Color).ToArray());
            CollectionAssert.AreEqual(original, source.GradientStops.Select(s => s.Color).ToArray());
        }
    }

    [STATestMethod]
    public void Bug419_ChangingContrastRefreshesEveryStandbyStyleWithoutChangingTheTrack()
    {
        var card = CreateCard();
        var refresh = typeof(DesktopMusicCardWindow).GetMethod("SyncStandbyContrast", Members)!;
        foreach (bool contrast in new[] { false, true, false })
        {
            refresh.Invoke(card, [contrast]);
            foreach (var sleeve in new[] { card.StandbySleeveVisual, card.WideStandbySleeve, card.SquareStandbySleeve })
                Assert.AreEqual(contrast, sleeve.HighContrastMode);
            Assert.AreSame(VinylPlaceholder.RimBrush(true, contrast, false), card.BarArtworkPlaceholder.BorderBrush);
        }
    }

    [TestMethod]
    public void Bug419_SystemContrastInvalidatesBothLiveCardPalettes()
    {
        var windows = Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar/Views/Windows");
        var desktop = File.ReadAllText(Path.Combine(windows, "DesktopMusicCardWindow.xaml.cs"));
        var panel = File.ReadAllText(Path.Combine(windows, "TaskbarFullPanelWindow.Preferences.cs"));
        foreach (var (text, handler, flag, apply) in new[]
        {
            (desktop, "DesktopSystemParameters_Changed", "_hasPalette", "ApplyColorFieldAppearance"),
            (panel, "PanelSystemParameters_Changed", "_hasArtworkPalette", "ApplyCapsuleGlassAppearance")
        })
        {
            StringAssert.Contains(text, $"SystemParameters.StaticPropertyChanged += {handler};");
            StringAssert.Contains(text, $"SystemParameters.StaticPropertyChanged -= {handler};");
            var start = text.IndexOf($"private void {handler}(", StringComparison.Ordinal);
            var invalidate = text.IndexOf($"{flag} = false;", start, StringComparison.Ordinal);
            var refresh = text.IndexOf($"{apply}(", start, StringComparison.Ordinal);
            Assert.IsTrue(invalidate > start && refresh > invalidate);
            StringAssert.Contains(text[start..invalidate], "nameof(SystemParameters.HighContrast)");
        }
    }

    [STATestMethod]
    public void Bug415_DefaultJacketAndOverlaysRestoreAfterArtworkIsCleared()
    {
        var card = CreateCard();
        var type = typeof(DesktopMusicCardWindow);
        foreach (var f in type.GetFields(Members))
            if (f.FieldType == typeof(GradientStop) || f.FieldType == typeof(SolidColorBrush) ||
                f.FieldType == typeof(RadialGradientBrush))
                f.SetValue(card, Activator.CreateInstance(f.FieldType));
        var original = new SolidColorBrush(Color.FromRgb(0xFC, 0xFD, 0xFF));
        card.Resources.MergedDictionaries.Add(new ResourceDictionary { ["CardJacketTitleInk"] = original });
        var cover = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null,
            Enumerable.Repeat(unchecked((int)0xFFAF4138), 16).ToArray(), 16);
        cover.Freeze();
        var apply = type.GetMethod("ApplyColorFieldAppearance", Members)!;
        var previous = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings());
            foreach (var art in new BitmapSource?[] { null, cover, null, cover })
            {
                type.GetField("_snapshot", Members)!.SetValue(card, MediaSnapshot.Disconnected with { Artwork = art });
                apply.Invoke(card, [false]);
                bool neutral = art is null && !SystemParameters.HighContrast;
                var title = (SolidColorBrush)card.Resources["CardJacketTitleInk"];
                if (neutral)
                    Assert.AreEqual(Color.FromRgb(0xFD, 0xFD, 0xFD), title.Color);
                else
                    Assert.AreSame(original, title);
                foreach (var key in new[] { "CardPopoverSurfaceBrush", "CardVolumePillBgBrush" })
                {
                    var color = ((SolidColorBrush)card.Resources[key]).Color;
                    Assert.AreEqual(neutral, color.R == color.G && color.G == color.B, key);
                }
                Assert.AreEqual(Color.FromRgb(0xFC, 0xFD, 0xFF), original.Color);
            }
        }
        finally { SettingsManager.Replace(previous); }
    }

    [STATestMethod]
    public void Bug546_TurntableBadgeClearsTheMechanismBothDuringAndAfterResize()
    {
        var card = CreateCard();
        var type = typeof(DesktopMusicCardWindow);
        card.ResizeScaleGaugeHost = new Grid();
        card.ResizeScaleBadge = new Border();
        var anchor = type.GetMethod("AnchorResizeScaleBadge", Members)!;
        anchor.Invoke(card, [DesktopCardStyle.Turntable, false]);
        var badge = card.ResizeScaleBadge;
        Assert.AreEqual(HorizontalAlignment.Left, badge.HorizontalAlignment);
        Assert.AreEqual(VerticalAlignment.Top, badge.VerticalAlignment);
        Assert.AreEqual(Visibility.Collapsed, card.ResizeScaleGaugeHost.Visibility);
        var stage = type.GetMethod("ResolveStageBadgeAnchor", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.AreEqual("Turntable", stage.Invoke(null, [DesktopCardStyle.Turntable])!.ToString());
        foreach (var scale in new[]{ .72, 1, 1.65 })
        {
            double dx = (DesktopCardLayoutPolicy.SpindleX - badge.Margin.Left - 50) * scale;
            double dy = (DesktopCardLayoutPolicy.SpindleY - badge.Margin.Top - 24) * scale;
            Assert.IsTrue(double.Hypot(dx, dy) > (DesktopCardLayoutPolicy.PlatterRadius + DesktopCardLayoutPolicy.PlatterLip) * scale);
        }
        anchor.Invoke(card, [DesktopCardStyle.LandscapeVinyl, false]);
        Assert.AreEqual(Visibility.Visible, card.ResizeScaleGaugeHost.Visibility);
    }

    [STATestMethod]
    public void Bug546_GrooveSectorRetainsItsActionAsTheArmCrossesIt()
    {
        var card = CreateCard();
        var type = typeof(DesktopMusicCardWindow).GetNestedType("DeckFace", BindingFlags.NonPublic)!;
        var face = Activator.CreateInstance(type, Members, null, [card, false], null)!;
        string At(double x, double y) => type.GetMethod("Hit", Members)!.Invoke(face, [new Point(x,y)])!.ToString()!;
        Assert.AreEqual("Cover", At(130, 155));
        Assert.AreEqual("Rail", At(245, 80));
        Assert.AreEqual("Previous", At(37, 155));
        Assert.AreEqual("Next", At(202, 134));
        Assert.AreEqual("Record", At(130, 66));
        Assert.AreEqual("Body", At(333, 159));
        // The moving tonearm is now confined to the Z close-up. Exercise its
        // actual tilted plane instead of simulating hover on the desktop face.
        face = Activator.CreateInstance(type, Members, null, [card, true], null)!;
        foreach (double progress in new[] { 0d, .35, .7, 1d })
        {
            double yaw = AFMediaBar.Classes.Services.Layout.TurntableArm.Angle(progress);
            type.GetField("_lastYaw", Members)!.SetValue(face, yaw);
            Assert.AreEqual("Previous", At(37, 155));
            Assert.AreEqual("Next", At(222, 155));
            Assert.AreEqual("Pin", At(130, 155));
            Assert.AreEqual("Record", At(130, 215));
            Assert.AreEqual("Speed", At(245, 80));
            Assert.AreEqual("Volume", At(130, 66));
            Assert.AreEqual("Arm", At(245 - Math.Sin(yaw) * 118, 80 + Math.Cos(yaw) * 113));
            Assert.AreEqual("Body", At(130, 276));
            Assert.AreEqual("Body", At(404, 276));
        }
    }

    [STATestMethod]
    public void Bug412_ResizeAndStylePopupFollowOnlyTheManualGrayPalette()
    {
        var card = CreateCard();
        var type = typeof(DesktopMusicCardWindow);
        foreach (var field in type.GetFields(Members))
        {
            if (field.Name.StartsWith("Resize", StringComparison.Ordinal) &&
                (field.FieldType == typeof(Border) || field.FieldType == typeof(System.Windows.Shapes.Path) ||
                 field.FieldType == typeof(ScaleTransform)))
                field.SetValue(card, Activator.CreateInstance(field.FieldType));
        }

        void Switch(string hex, bool fromArt, bool contrast, bool expectedGray, DesktopCardStyle style)
        {
            var field = SolidCardThemePalette.BuildColorFieldPalette(
                SolidCardThemePalette.ParseSolidColor(hex), fromArt, contrast);
            Assert.AreEqual(expectedGray, field.UsesNeutralSolidInk);
            type.GetField("_activeStyle", Members)!.SetValue(card, style);
            type.GetField("_activeColorField", Members)!.SetValue(card, field);
            type.GetMethod("UpdateResizeScaleBadgeVisual", Members)!.Invoke(card, [1.0]);
            type.GetMethod("SyncStyleSwitcherPopoverPalette", Members)!.Invoke(card, [field]);
            static bool Gray(Color c) => c.R == c.G && c.G == c.B;
            foreach (var brush in new[] { card.ResizeScaleGaugeFill.Background, card.ResizeScaleHomeTick.Background,
                         card.PopLyricsToggleButton.Foreground, (Brush)card.Resources["CardPopoverSurfaceBrush"] })
                Assert.AreEqual(expectedGray, Gray(((SolidColorBrush)brush).Color), $"{hex} {brush}");
            if (expectedGray && field.IsLightSurface)
                Assert.IsTrue(((SolidColorBrush)card.ResizeScaleGaugeFill.Background).Color.G < 0x90,
                    "The badge stays light even over the dark square sleeve.");
            foreach (var brush in new[] { card.ResizeScaleBadge.BorderBrush, card.ResizeBarRight.Background,
                         card.ResizeArcTopLeft.Stroke, card.ResizeOpticalOuterHalo.BorderBrush, card.ResizeActiveRimGlow.BorderBrush })
                Assert.AreEqual(expectedGray, ((GradientBrush)brush).GradientStops.All(stop => Gray(stop.Color)), hex);
        }

        const DesktopCardStyle bar = DesktopCardStyle.MinimalLyricBar;
        Switch("#DDDDDD", false, false, true, bar);
        Switch("#DDDDDD", true, false, false, bar);
        Switch("#DDDDDD", false, true, false, bar);
        Switch("#DDDDDD", false, false, true, DesktopCardStyle.SquareSleeve);
        Switch("#232324", false, false, false, bar);
        Switch("#232323", false, false, true, bar);
    }

    [STATestMethod]
    public void Bug408_SquareFavoriteStaysLegibleWhileTheCompactCardUsesDarkInk()
    {
        var card = CreateCard();
        var type = typeof(DesktopMusicCardWindow);
        type.GetField("_snapshot", Members)!.SetValue(card, MediaSnapshot.Disconnected with { IsConnected = true });
        var apply = type.GetMethod("ApplyFavoriteState", Members)!;
        var ready = new QQMusicFavoriteState(QQMusicFavoritePhase.Ready, Liked: true);
        void Switch(string color, bool neutral)
        {
            var palette = SolidCardThemePalette.BuildColorFieldPalette(color);
            type.GetField("_activeColorField", Members)!.SetValue(card, palette);
            Assert.AreEqual(neutral, palette.UsesNeutralSolidInk);
            apply.Invoke(card, [ready]);
            Assert.AreEqual(palette.HeartActive, ((SolidColorBrush)card.BarFavoriteIcon.Fill).Color);
            Assert.AreEqual(neutral ? Colors.White : palette.HeartActive, ((SolidColorBrush)card.SquareFavoriteIcon.Fill).Color);
        }

        Switch("#DDDDDD", true);
        apply.Invoke(card, [ready with { Liked = false }]);
        Assert.AreSame(Brushes.Transparent, card.SquareFavoriteIcon.Fill);
        Assert.AreSame(Brushes.White, card.SquareFavoriteIcon.Foreground);
        apply.Invoke(card, [ready with { Liked = false, IsBusy = true, PendingLiked = true }]);
        Assert.IsFalse(card.SquareFavoriteButton.IsEnabled);
        Assert.AreSame(Brushes.White, card.SquareFavoriteIcon.Fill);
        Switch("#DDDCDD", false);
        Switch("#232323", true);
        Switch("#DDDDDD", true);
    }

    [STATestMethod]
    public void Bug402_CompactBarUsesStaticVinylAndStopsTheHiddenTurntable()
    {
        var type = typeof(DesktopMusicCardWindow);
        var card = CreateCard();
        var style = type.GetField("_activeStyle", Members)!;
        var rotating = type.GetProperty("SpinningSleeve", Members)!;
        var snapshot = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true };
        type.GetField("_snapshot", Members)!.SetValue(card, snapshot);
        style.SetValue(card, DesktopCardStyle.MinimalLyricBar);
        type.GetMethod("SyncMultiStyleSnapshot", Members)!.Invoke(card, [snapshot, true, true, false, "Test", "Song", ""]);
        var reference = new VinylPlaceholder();
        reference.ApplyAppearance(SystemParameters.HighContrast);
        Assert.IsNotNull(card.BarStandbySleeve.PlaceholderDiscSurface.Fill);
        Assert.AreSame(reference.PlaceholderDiscSurface.Fill, card.BarStandbySleeve.PlaceholderDiscSurface.Fill);
        Assert.IsNull(rotating.GetValue(card));
        style.SetValue(card, DesktopCardStyle.FlagshipWidescreen);
        Assert.AreSame(card.WideStandbySleeve, rotating.GetValue(card));
        type.GetField("_hideArtwork", Members)!.SetValue(card, true);
        Assert.IsNull(rotating.GetValue(card));
        style.SetValue(card, DesktopCardStyle.SquareSleeve);
        Assert.AreSame(card.SquareStandbySleeve, rotating.GetValue(card));
        style.SetValue(card, DesktopCardStyle.MinimalLyricBar);
        Assert.IsNull(rotating.GetValue(card));
    }

    [STATestMethod]
    public void Bug272_CompactControlsFollowIndependentPlaybackAndSeekCapabilities()
    {
        var type = typeof(DesktopMusicCardWindow);
        var card = CreateCard();
        void Check(MediaSnapshot snapshot, bool playback, bool seek)
        {
            type.GetMethod("SyncMultiStyleSnapshot", Members)!.Invoke(card,
                [snapshot, snapshot.IsConnected, snapshot.IsPlaying, false, "Test", "Song", ""]);
            Assert.AreEqual(playback, card.BarPlayButton.IsEnabled);
            Assert.AreEqual(playback, card.BarArtworkPlaybackButton.IsEnabled);
            Assert.AreEqual(playback, card.WideArtworkPlaybackButton.IsEnabled);
            foreach (var host in new[] { card.BarProgressHitHost, card.SquareProgressHitHost })
            {
                Assert.AreEqual(seek, host.IsEnabled);
                Assert.AreEqual(seek, host.Cursor == Cursors.Hand);
            }
        }

        var music = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = true, Duration = 120, CanPlayPause = true, CanSeek = true
        };
        Check(MediaSnapshot.Disconnected, false, false);
        Check(music, true, true);
        Check(music with { IsPlaying = false }, true, true);
        Check(music with { CanPlayPause = false }, false, true);
        Check(music with { CanSeek = false }, true, false);
        Check(music with { Duration = 0 }, true, false);
        Check(music with { Duration = 0.1 }, true, false);
        Check(music with { Duration = 0.2 }, true, true);
        Check(music with { IsConnected = false }, false, false);
        Check(music, true, true);
    }
}
