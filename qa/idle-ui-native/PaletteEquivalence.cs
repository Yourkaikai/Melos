using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;

internal static partial class NativeIdle
{
    private static bool PaletteSemantics =>
        Environment.GetEnvironmentVariable("MELOS_QA_PALETTE_SEMANTICS") == "true";

    private static string Sha(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string DescribeResource(object? resource) => resource switch
    {
        Brush b => b.GetType().Name + ":" + b.IsFrozen + ":" + XamlWriter.Save(b),
        Color c => "color:" + c.ToString(CultureInfo.InvariantCulture),
        double d => "double:" + d.ToString("R", CultureInfo.InvariantCulture),
        _ => throw new Inconclusive("Unexpected palette resource type " + (resource?.GetType().FullName ?? "missing"))
    };

    private static string Fingerprint(ResourceDictionary entries, string[] keys)
    {
        Dictionary<object, string> aliases = new(ReferenceEqualityComparer.Instance);
        StringBuilder outp = new();
        foreach (var k in keys)
        {
            var v = entries[k];
            string? sharing = null;
            if (v is Brush)
            {
                if (!aliases.TryGetValue(v, out sharing))
                    aliases[v] = sharing = k;
            }
            outp.AppendLine(k + "|" + sharing + "|" + DescribeResource(v));
        }
        return Sha(outp.ToString());
    }

    private static BitmapSource QaCover(Color left, Color right)
    {
        const int side=36;
        byte[] data=new byte[side*side*4];
        for (int y=0;y<side;y++) for(int x=0;x<side;x++)
        {
            Color c=x<3*side/4?left:right;
            int i=(y*side+x)*4;
            data[i]=c.B;
            data[i+1]=c.G;
            data[i+2]=c.R;
            data[i+3]=255;
        }
        var image=BitmapSource.Create(side,side,96,96,PixelFormats.Bgra32,null,data,side*4);
        image.Freeze();
        return image;
    }

    private static string CaptureQa(FrameworkElement element, string label)
    {
        var folder=Environment.GetEnvironmentVariable("MELOS_QA_PALETTE_IMAGE_DIR")!;
        int width=(int)Math.Ceiling(element.ActualWidth), height=(int)Math.Ceiling(element.ActualHeight);
        Need(width>0 && width<1600 && height>0 && height<1100,"No actual window-scoped render pixels for " + label);
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(element);
        byte[] pixels=new byte[width*height*4];
        bmp.CopyPixels(pixels,width*4,0);
        Need(pixels.Where((_,i)=>i%4==3).Count(x=>x>0)>24,"Blank WPF image for " + label);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (var dst=File.Create(Path.Combine(folder,label+".png"))) encoder.Save(dst);
        return Convert.ToHexString(SHA256.HashData(pixels));
    }

    private static readonly BindingFlags PaletteStatic=BindingFlags.Static|BindingFlags.NonPublic;
    private static Type PaletteType => typeof(TaskbarFullPanelWindow).Assembly.GetType("AFMediaBar.Classes.Services.SettingsGlassPalette",throwOnError:true)!;
    private static (Color Surface, Color Accent, bool IsDark) ResolveExactTheme(ImageSource art)
    {
        var result=PaletteType.GetMethod("ResolveSurfaceTheme",PaletteStatic)!.Invoke(null,[art,true])!;
        Type t=result.GetType();
        return ((Color)t.GetProperty("Surface")!.GetValue(result)!,
                (Color)t.GetProperty("Accent")!.GetValue(result)!,
                (bool)t.GetProperty("IsDark")!.GetValue(result)!);
    }
    private static ResourceDictionary CleanPalette((Color Surface,Color Accent,bool IsDark) inputs,bool hc)
    {
        var result=new ResourceDictionary();
        var t=PaletteType;
        t.GetMethod("Apply",PaletteStatic,null,[typeof(ResourceDictionary),typeof(bool),typeof(Color),typeof(bool)],null)!
            .Invoke(null,[result,inputs.IsDark,inputs.Accent,hc]);
        var types=new[]{typeof(ResourceDictionary),typeof(Color),typeof(Color),typeof(bool),typeof(bool)};
        foreach (var name in new[]{"ApplyPopup","ApplyPopupControls"})
            t.GetMethod(name,PaletteStatic,null,types,null)!.Invoke(null,[result,inputs.Surface,inputs.Accent,inputs.IsDark,hc]);
        return result;
    }

    private static async Task CheckNativePalette(TaskbarFullPanelWindow panel)
    {
        // Only in the extra equivalence process, never in the performance observations.
        panel.Dispatcher.VerifyAccess();
        var actualApplication = Application.Current.Resources;
        var rootDictionary = panel.Resources;
        var oldMerges = rootDictionary.MergedDictionaries.ToArray();
        var play = (Button)panel.FindName("PlayButton");
        var playIcon = panel.FindName("PanelPlayPauseMorph");
        var playingProperty = playIcon.GetType().GetProperty("IsPlaying")!;
        bool showsPlaying() => (bool)playingProperty.GetValue(playIcon)!;
        var lyrics = (TextBlock)panel.FindName("PanelCurrentLyric");
        var audioButton = (Button)panel.FindName("AudioPopoverButton");
        var soundFlyout = (Popup)panel.FindName("AudioFlyoutPopup");
        var surface = ((Grid)soundFlyout.Child).Children.OfType<Border>().Single(x=>x.Child is Border);
        var melodyOwner = (Button)panel.FindName("MelodyHoverHintButton");
        var menu = melodyOwner.ContextMenu;
        var actualContextOwner = menu.Resources.MergedDictionaries.Single(x=>ReferenceEquals(x,rootDictionary));
        var appWindowHwnd = new WindowInteropHelper(panel).Handle;
        Need(Owns(appWindowHwnd) && IsWindowVisible(appWindowHwnd),"Palette only measures owned visible WPF window");
        Need(play.IsEnabled && play.IsVisible,"Actual transport control unavailable");
        var baseline = media.CurrentSnapshot ?? throw new Inconclusive("No verified real Edge snapshot");
        Need(!baseline.IsPlaying && baseline.CanPlayPause && baseline.Title == Title,"No actual initial paused Edge state");

        using var language = new LocalizationService();
        language.Apply(InterfaceLanguage.English);
        Need((string?)play.ToolTip==Translations.Get("Common.Play"),"English tooltip initial value absent");
        play.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,play));
        await AwaitWitness("palette-actual-Edge-Play-button",true);
        await panel.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        Need((string?)play.ToolTip==Translations.Get("Common.Pause") && showsPlaying(),"Actual play glyph/label did not switch to pause action");
        play.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,play));
        await AwaitWitness("palette-actual-Edge-Pause-button",false);
        await panel.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        Need((string?)play.ToolTip==Translations.Get("Common.Play") && !showsPlaying(),"Actual pause did not restore Play action");

        // The fixture's playable media remains local. Reportedly no candidate counterpart to changing Windows HC as an input.
        soundFlyout.IsOpen = true;
        await panel.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var flyoutSource = PresentationSource.FromVisual(surface) as HwndSource;
        Need(soundFlyout.IsOpen && surface.IsVisible && surface.ActualWidth>0 &&
             flyoutSource is { Handle: not 0 } && Owns(flyoutSource.Handle) && flyoutSource.Handle!=appWindowHwnd,
             "Audio flyout did not open its actual own WPF presentation HWND");
        Need(ReferenceEquals(soundFlyout.PlacementTarget,audioButton) &&
             BindingOperations.GetBindingExpression(soundFlyout,Popup.PlacementTargetProperty) is not null,
             "Existing popup positioning binding missing");

        var apply=typeof(TaskbarFullPanelWindow).GetMethod("ApplySnapshot",Hidden)!.CreateDelegate<Action<MediaSnapshot>>(panel);
        var stockExpectedApply=typeof(TaskbarFullPanelWindow).GetMethod("RefreshCardPopupGlass",Hidden)!.CreateDelegate<Action>(panel);
        var colors = new[] {
            QaCover(Color.FromRgb(17,26,51),Color.FromRgb(49,85,170)),
            QaCover(Color.FromRgb(0xF4,0xF2,0xEE),Color.FromRgb(0xF4,0xF2,0xEE)),
            QaCover(Color.FromRgb(22,44,29),Color.FromRgb(79,135,92))
        };
        var modes = new[] {InterfaceLanguage.English,InterfaceLanguage.SimplifiedChinese,InterfaceLanguage.TraditionalChinese};
        string? priorHash=null, priorLanguage=null;
        Brush? oldSurface=null;
        bool[] polarities = new bool[3];
        for (int i=0;i<colors.Length;i++)
        {
            var lang=modes[i];
            language.Apply(lang);
            var lyric = new LyricsResult("LocalFixture",new LyricDocument([
                new LyricLine(0,8,"Alpha — synthetic lyric"){Words=[new LyricWord(0,3,"Alpha — "),new LyricWord(3,8,"synthetic lyric")]},
                new LyricLine(8,17,"Beta — synthetic lyric"){Words=[new LyricWord(8,12,"Beta — "),new LyricWord(12,17,"synthetic lyric")]},
                new LyricLine(17,32,"Gamma — synthetic lyric"){Words=[new LyricWord(17,24,"Gamma — "),new LyricWord(24,32,"synthetic lyric")]}
            ],LyricsSyncType.SyllableSynced,"QA only"));
            double position=i==1?10:4;
            var supplied=baseline with
            {
                Title="Melos Palette QA "+(i+1),
                Artist="Offline synthesis", IsPlaying=false, Artwork=colors[i], Lyrics=lyric,
                Position=position, Duration=45, TimelineUpdatedAt=DateTimeOffset.UtcNow
            };
            apply(supplied);
            // Significantly changed artwork through the production observation; a repeated same-input call must be a no-op.
            var theme=ResolveExactTheme(colors[i]);
            polarities[i]=theme.IsDark;
            var hc=SystemParameters.HighContrast;
            var colorWitness = rootDictionary["AfSettingsPlayerMenuSurfaceBrush"];
            stockExpectedApply();
            Need(ReferenceEquals(rootDictionary["AfSettingsPlayerMenuSurfaceBrush"],colorWitness),
                 "Same input lost its palette fast path or artwork did not apply via the actual track route");
            await panel.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);

            var predicted = CleanPalette(theme,hc);
            var keys=predicted.Keys.Cast<string>().Order(StringComparer.Ordinal).ToArray();
            Need(keys.Length>=75 && !keys.Any(k=>k.StartsWith("Loc.",StringComparison.Ordinal)),
                 "Unexpected incomplete or localized palette exclusively written");
            var predictedHash=Fingerprint(predicted,keys);
            var actualHash=Fingerprint(rootDictionary,keys);
            Need(predictedHash==actualHash && priorHash!=actualHash,"Palette values/alpha/frozen status/aliases missing or unchanged on different tracks");
            Need(ReferenceEquals(rootDictionary,panel.Resources) &&
                 rootDictionary.MergedDictionaries.SequenceEqual(oldMerges) &&
                 ReferenceEquals(actualContextOwner,menu.Resources.MergedDictionaries.Single(x=>ReferenceEquals(x,rootDictionary))) &&
                 ReferenceEquals(actualApplication,Application.Current.Resources),
                 "Dictionary identity, precedence or context-menu sharing changed");
            Need(ReferenceEquals(surface.Background,rootDictionary["AfSettingsPlayerMenuSurfaceBrush"]) &&
                 ReferenceEquals(surface.BorderBrush,rootDictionary["AfSettingsPopupRimBrush"]) &&
                 ReferenceEquals(surface.Background,menu.TryFindResource("ContextMenuBackground")) &&
                 !ReferenceEquals(oldSurface,surface.Background) &&
                 ReferenceEquals(flyoutSource,PresentationSource.FromVisual(surface)) && soundFlyout.IsOpen,
                 "Live popup/merged-menu DynamicResource did not get the new shared brushes on the same HWND");
            Need(ReferenceEquals(((Image)panel.FindName("ArtworkImage")).Source,supplied.Artwork) &&
                 ((TextBlock)panel.FindName("TitleText")).Text==supplied.Title &&
                 lyrics.Text==(i==1?"Beta — synthetic lyric":"Alpha — synthetic lyric") &&
                 ((FrameworkElement)panel.FindName("KineticLyricStage")).IsVisible,
                 "Actual native title/art or line/syllable lyric presentation was not updated");
            var tooltip=AutomationProperties.GetName(play);
            // The unopened ContextMenu may not have a presentation tree; it is separately
            // opened and checked below. This is the existing control on the actual panel.
            var popupMenuLabel = AutomationProperties.GetName(melodyOwner);
            bool noLocalLanguageShadow = !rootDictionary.Keys.Cast<object>().OfType<string>()
                .Any(k=>k.StartsWith("Loc.",StringComparison.Ordinal));
            Log("palette-live-language", new {
                index=i, themeSetting=SettingsManager.Current.Appearance.ApplicationThemeMode.ToString(),
                popupMenuLabel, expectedMenuLabel=Translations.Get("Panel.Melody.ChooseStyle"),
                tooltip, playToolTip=play.ToolTip?.ToString(), expectedTooltip=Translations.Get("Common.Play"),
                detachedMenuLabel=AutomationProperties.GetName(menu), noLocalLanguageShadow
            });
            Need(tooltip==Translations.Get("Common.Play") &&
                 (string?)play.ToolTip == tooltip &&
                 popupMenuLabel == Translations.Get("Panel.Melody.ChooseStyle") &&
                 priorLanguage != popupMenuLabel && noLocalLanguageShadow,
                 "Actual visible-tree localized text, original play automation label, or parent resource fallback changed");
            var paletteOnlyUs = Stopwatch.GetTimestamp();
            var noopAlloc = GC.GetAllocatedBytesForCurrentThread();
            for(int k=0;k<10;k++) stockExpectedApply();
            var noopBytes=GC.GetAllocatedBytesForCurrentThread()-noopAlloc;
            var noopUs=Ms(paletteOnlyUs,Tick())*1000;
            Log("palette-semantic",new {
                index=i, keys=keys.Length, hash=actualHash, hc, theme.IsDark,
                scope="frozen value/alpha and shared aliases; actual live Audio Popup; actual shared Melody dictionary lookup; controlled same-time subtitle; real play/pause witness precedes",
                tooltip, popupMenuLabel, lyric=lyrics.Text,
                darkArgb=theme.Surface.ToString(CultureInfo.InvariantCulture),
                popupSurface=Sha(DescribeResource(surface.Background)),
                popupRim=Sha(DescribeResource(surface.BorderBrush)),
                panelSize=new[]{panel.ActualWidth,panel.ActualHeight},
                popupSize=new[]{surface.ActualWidth,surface.ActualHeight},
                dpi=VisualTreeHelper.GetDpi(panel).PixelsPerInchX,
                fullCardPaint=CaptureQa((FrameworkElement)panel.FindName("PanelRoot"),"real-card-"+i),
                audioPaint=CaptureQa(surface,"real-flyout-"+i),
                cachedNoopAllocationBytes=noopBytes,
                cachedNoopClockUs=noopUs
            });
            priorHash=actualHash; priorLanguage=popupMenuLabel; oldSurface=surface.Background;
        }

        Need(polarities.Distinct().Count()==2,"Fixture did not reach both stock popup polarities");
        soundFlyout.IsOpen=false;
        apply(media.CurrentSnapshot ?? baseline);
        menu.IsOpen=true;
        // This is a different popup from the sound flyout: let the standard opened/template hooks finish.
        await Task.Delay(150);
        await panel.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var menuSource=PresentationSource.FromVisual(menu) as HwndSource;
        var firstItem=menu.Items.OfType<MenuItem>().First();
        var liveMenuLabel=AutomationProperties.GetName(menu);
        string? firstHeader=firstItem.Header?.ToString();
        var firstHeaderExpected=Translations.Get("Panel.Preferences.MelodyStyle."+firstItem.Tag);
        bool ownedMenu=menuSource is {Handle:not 0} && Owns(menuSource.Handle) && menuSource.Handle!=appWindowHwnd;
        Log("palette-open-melody-menu", new {
            actualWin32Popup=ownedMenu, liveMenuLabel, expectedMenuLabel=Translations.Get("Panel.Melody.ChooseStyle"),
            firstHeader, firstHeaderExpected
        });
        Need(menu.IsOpen && ownedMenu && firstHeader==firstHeaderExpected &&
             liveMenuLabel==Translations.Get("Panel.Melody.ChooseStyle") &&
             ReferenceEquals(menu.TryFindResource("ContextMenuBackground"),rootDictionary["AfSettingsPlayerMenuSurfaceBrush"]),
             "Actual native Melody context menu failed to resolve local palette and localized header while open");
        var melodyPaint=CaptureQa(menu,"real-melody-menu");
        menu.IsOpen=false;
        Log("palette-contract-pass",new {
            melodyPaint,
            threeLanguageSwitches=true, warmedRuntime=Environment.Version.ToString(),
            highContrastPolicy="ambient Windows setting only; did not change the system setting",
            liveMenuOwnerShared=true, liveAudioPopupRecolored=true,
            changedTrackWithVisibleSyllableLyric=true, transport="verified actual owned Edge Play then Pause",
            pixels="native WPF RenderTargetBitmap, not display compositor/board", settingsAreEphemeral=true
        });
    }
}
