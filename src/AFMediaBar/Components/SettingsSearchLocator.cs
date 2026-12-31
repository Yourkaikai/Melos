using AFMediaBar.Classes.Settings;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using AFMediaBar.Classes.Services;
using AFMediaBar.Resources;

namespace AFMediaBar.Components;

/// <summary>
/// 在选中的设置分组内查找行、按钮或先决选项。搜索只展开视图，不修改任何设置。
/// Resolves rows, actions and prerequisites inside one settings group. Search expands views without changing preferences.
/// </summary>
internal static class SettingsSearchLocator
{
    internal readonly record struct Destination(FrameworkElement Anchor, FrameworkElement? Focus, string? Notice,
        string? AlternativeTarget = null, bool FollowAfterActivation = false);

    internal static Destination Locate(SettingsGroup group, SettingsSearchHit hit)
    {
        group.Expand();
        group.UpdateLayout();

        // The share form comes first in the group. A provider search must follow its switch after reordering.
        const string sourcePrefix = "Lyrics.Source.";
        if (hit.GroupKey == "Common.Group.LyricsSources" &&
            (hit.TargetKey.Length == 0 || hit.TargetKey.StartsWith(sourcePrefix, StringComparison.Ordinal)))
        {
            var heading = group.FindName("SourcePriorityHeading") as FrameworkElement;
            var source = VisibleControls(group).OfType<ToggleButton>().FirstOrDefault(button =>
                button.Tag is string { Length: > 0 } id && (hit.TargetKey.Length == 0 || hit.TargetKey == sourcePrefix + id));
            if (source != null)
            {
                // Show the priority rule for a generic visit and the full row label for a specific app.
                var anchor = hit.TargetKey.Length == 0 ? heading : Ancestor<SettingsRow>(source, group);
                return new(anchor ?? source, source, null);
            }

            // Do not redirect Space to Reset, a share request, or a different provider.
            return new(heading ?? group, null, Translations.Get("Search.Lyrics.SourceUnavailable"));
        }

        // The first button in Spotify setup opens a browser. Only an explicit dashboard hit should select it.
        if (hit.GroupKey == "Media.Spotify.Title" && hit.TargetKey is "" or "Media.Spotify.GetClientId" &&
            Resolve(group, "Media.Spotify.ClientId") is { } client)
            return new(group, FirstControl(client), null);

        if (hit.TargetKey.Length == 0)
        {
            // Search already opened the section. Its outer header would only close it again on Space.
            var content = group.Content as FrameworkElement ?? group;
            if (hit.GroupKey == "Common.Group.QQMusicFavorite" &&
                Resolve(group, "Media.QQMusicFavorite.QrLogin.Button") is { IsEnabled: true } login)
                return new(group, login, null);
            if (FirstControl(content) is { } editor)
                return new(group, editor, null);
            // Read-only groups have no Tab stops. Their visible title still has a meaningful screen reader name.
            return new(group.Template?.FindName("GroupTitle", group) as FrameworkElement ?? group, null, null);
        }

        if (hit.TargetKey is "Media.QuickLaunch.Entries.Title" or "Media.QuickLaunch.MoveUp" or
            "Media.QuickLaunch.MoveDown" or "Media.QuickLaunch.Remove")
        {
            // A generic list search should never put focus on Remove. Short lists can start at Browse.
            var title = Translations.Get(hit.TargetKey == "Media.QuickLaunch.Entries.Title"
                ? "Media.QuickLaunch.MoveDown" : hit.TargetKey);
            var action = VisibleControls(group).OfType<ButtonBase>().FirstOrDefault(button =>
                button.CommandParameter is Classes.Models.QuickLaunchEntry && Equals(button.ToolTip, title));
            if (action is not null)
                return new(action, action, null);
            if (Resolve(group, "Media.QuickLaunch.Browse") is { } browse)
            {
                string? notice = hit.TargetKey switch
                {
                    "Media.QuickLaunch.Remove" => Translations.Get("Panel.QuickLaunch.Empty"),
                    "Media.QuickLaunch.Entries.Title" => null,
                    _ => Translations.Get("Media.QuickLaunch.NeedsTwo"),
                };
                return new(browse, browse, notice);
            }
        }

        var target = Resolve(group, hit.TargetKey);
        if (target is null && (hit.TargetKey is "Interaction.Row.CapsuleClick.Title" or "Interaction.Row.GapClick.Title"
                or "Interaction.Row.SpectrumClick.Title" or "Interaction.Row.ArtworkClick.Title" or "Interaction.Row.TextClick.Title") &&
            Resolve(group, "Interaction.Row.WholeCapsule.Title") is { } modeRow)
            return new(modeRow, FirstControl(modeRow), Translations.Get("Interaction.Row.WholeCapsule.Description"),
                FollowAfterActivation: true);
        // A track notice has no persistent controls. Point back to timing without changing it.
        if (target is null && (hit.TargetKey is "DisplayModes.GameCapsule.Style.Title" or
                "DisplayModes.GameCapsule.Click.Title" or "DisplayModes.GameCapsule.Motion.Title") &&
            Resolve(group, "DisplayModes.GameCapsule.Timing.Title") is { } timing &&
            FirstControl(timing) is ComboBox { SelectedIndex: (int)OverlayTiming.TrackNotice } timingChoice)
            return new(timing, timingChoice, Translations.Get("DisplayModes.GameCapsule.Timing.NoticeHint"), FollowAfterActivation: true);

        if (target is Expander { IsEnabled: true } section)
        {
            section.SetCurrentValue(Expander.IsExpandedProperty, true);
            group.UpdateLayout();
            if (section.Content is FrameworkElement body)
            {
                // Generated rows are only present after the source list has expanded.
                if (hit.TargetKey == "Media.SourceList.AddToQuickLaunch")
                {
                    var title = Translations.Get(hit.TargetKey);
                    var add = VisibleControls(body).OfType<Button>().FirstOrDefault(button => Equals(button.Content, title));
                    return add is not null
                        ? new(add, add, null)
                        : new(section, FirstControl(body), Translations.Get("Media.SourceList.AddToQuickLaunch.ToolTip"),
                            "Media.QuickLaunch.Browse");
                }
                if (hit.TargetKey == "Media.SourceList.Title" && SourceSwitch(body) is { } toggle)
                    return new(section, toggle, null);
                if (FirstControl(body) is { } editor)
                    return new(section, editor, null);
            }
        }

        // 没有来源时收起整行，搜索仍可到达检测或手动添加。
        // Empty lists have no expander. Keep search actionable via re-scan or manual browsing.
        if (hit.TargetKey == "Media.SourceList.Title" &&
            Resolve(group, "Media.Diagnostic.Refresh") is { IsEnabled: true } refresh)
            return new(refresh, refresh, Translations.Get("Media.SourceList.Description"));
        if (hit.TargetKey == "Media.SourceList.AddToQuickLaunch")
            return new(group, null, Translations.Get("Media.SourceList.AddToQuickLaunch.ToolTip"),
                "Media.QuickLaunch.Browse");
        if (hit.TargetKey == "Media.Diagnostic.Title" &&
            Resolve(group, "Media.Diagnostic.Refresh") is { IsEnabled: true } rescan)
            return new(rescan, rescan, Translations.Get("Media.Diagnostic.Empty"));
        if (hit.TargetKey == "Lyrics.Choose.Title" && (target is null || !target.IsEnabled || FirstControl(target) is null))
            return new(target ?? group, null, Translations.Get("Lyrics.Choose.NeedSong"));
        if (target is { IsEnabled: true } && FirstControl(target) is { } control)
        {
            // Keep the player prerequisites above the link in view. On short screens the
            // existing search scroll policy still prioritizes the focused input.
            if (hit.TargetKey == "Lyrics.SodaShare.Title" && control is TextBox && Ancestor<Border>(control, group) is { } card)
                return new(card, control, null);
            // The material panel has padding around the label and percentage. Its inner grid does not.
            if (hit.TargetKey.StartsWith("DisplayModes.CapsuleBackground.", StringComparison.Ordinal) &&
                control is Slider or TextBox && Ancestor<Border>(control, group) is { } material)
                return new(material, control, null);
            return new(target, control, null);
        }

        // Native system materials have no tint slider. Keep the saved choice and explain the limitation.
        if (hit.TargetKey == "Appearance.Row.BackdropTint.Title" &&
            Resolve(group, "Appearance.Row.Backdrop.Title") is { } backdrop)
            return new(backdrop, FirstControl(backdrop), Translations.Get("Appearance.BackdropTint.Hint"));

        // During authorization the Disconnect button becomes Cancel. Never route one action to the other.
        if (hit.TargetKey is "Media.Spotify.Connect" or "Media.Spotify.Bind" or "Media.Spotify.Disconnect" &&
            Resolve(group, "Media.Spotify.ClientId") is { } clientId)
        {
            var reason = Resolve(group, "Media.Spotify.Bind") is { IsEnabled: true } ? "Media.Spotify.Authorized" :
                Resolve(group, "Media.Spotify.Connect") is { IsEnabled: true } ? "Media.Spotify.NotAuthorized" :
                "Media.Spotify.Busy";
            return new(clientId, FirstControl(clientId), Translations.Get(reason));
        }

        // Sign-out buttons disappear when the account isn't linked. Stay with that service.
        if (hit.TargetKey is "Media.QQMusicFavorite.QrLogin.SignOut" or
            "Media.QQMusicFavorite.QrLogin.SignOutName" or "Media.NetEaseFavorite.QrLogin.SignOutName")
        {
            bool netEase = hit.TargetKey == "Media.NetEaseFavorite.QrLogin.SignOutName";
            var signIn = Resolve(group, netEase ? "Media.NetEaseFavorite.QrLogin.Button" : "Media.QQMusicFavorite.QrLogin.Button");
            if (signIn is { IsEnabled: true })
                return new(signIn, signIn, Translations.Get("Media.QQMusicFavorite.Status.NotConfigured"));
        }

        // With the rim off even the mode selector is disabled. Stop at the first editable prerequisite.
        if (hit.GroupKey == "Settings.Capsule.Effects")
        {
            const string light = "DisplayModes.Row.CapsuleRimLight.Title";
            const string mode = "DisplayModes.CapsuleMotion.Mode.Title";
            string? choice = hit.TargetKey switch
            {
                "DisplayModes.CapsuleMotion.Intensity.Title" => Translations.Get("DisplayModes.CapsuleMotion.Mode.KineticStage"),
                "DisplayModes.Rhythm.Title" => Translations.Get("DisplayModes.CapsuleMotion.Mode.Quiet"),
                _ => null,
            };
            if (choice != null && Resolve(group, mode) is { } modes && FirstControl(modes) is { } picker)
                return new(modes, picker, Translations.Format("Settings.Search.SelectFor", choice, hit.Title), FollowAfterActivation: true);
            if ((choice != null || hit.TargetKey == mode) && Resolve(group, light) is { } rim && FirstControl(rim) is { } toggle)
                return new(rim, toggle, Translations.Format(choice == null ? "Settings.Search.EnableFor" : "Settings.Search.MotionRequires",
                    Translations.Get(light), choice ?? hit.Title), FollowAfterActivation: true);
        }

        // A disabled switch must not turn itself on just because someone searched for its children.
        var prerequisite = Prerequisite(hit);
        if (prerequisite != null)
        {
            bool unlockArtwork = hit.TargetKey == "DisplayModes.Rest.Row.HideArtwork.Title";
            string notice = unlockArtwork
                ? Translations.Format("Settings.Search.SelectFor", Translations.Get("DisplayModes.Placement.Orientation.Horizontal"), hit.Title)
                : Translations.Format("Settings.Search.Requires", hit.Title, Translations.Get(prerequisite));
            if (Resolve(group, prerequisite) is { IsEnabled: true } parent)
            {
                if (prerequisite == "DisplayModes.Host.Title")
                {
                    var taskbar = Translations.Get("DisplayModes.Mode.Taskbar");
                    var choice = VisibleControls(parent).OfType<RadioButton>().FirstOrDefault(button =>
                        AutomationProperties.GetName(button) == taskbar);
                    if (choice is { IsChecked: false })
                        return new(parent, choice, Translations.Format("Settings.Search.SelectFor", taskbar, hit.Title),
                            FollowAfterActivation: true);
                }
                if (parent is RadioButton)
                    return new(parent, parent, Translations.Format("Settings.Search.SelectFor", Translations.Get(prerequisite), hit.Title),
                        FollowAfterActivation: true);
                // An unavailable value can share its label with the mode that unlocks it.
                // Prefer that option over the already-selected one, without selecting it.
                if (hit.TargetKey == "DisplayModes.Width.Row.Fixed.Title")
                {
                    var mode = VisibleControls(parent).OfType<RadioButton>().FirstOrDefault(button =>
                        AutomationProperties.GetName(button) == Translations.Get("Settings.Capsule.FixedWidth"));
                    if (mode is { IsChecked: false })
                        return new(parent, mode, Translations.Get("Settings.Search.SelectFixedWidth"), FollowAfterActivation: true);
                }
                var gate = FirstControl(parent);
                if (prerequisite == "DisplayModes.GameCapsule.Title" && gate is ComboBox { SelectedIndex: 0 })
                    return new(parent, gate, Translations.Get("DisplayModes.GameCapsule.Scope.OffHint"), FollowAfterActivation: true);
                // 目标还在屏外时，用户确认开关后再回到原请求。其他页面的授权等动作不自动跟随。
                // Continue to a hidden control after an explicit toggle, never through account or device actions.
                if (gate is ToggleButton { IsChecked: false } &&
                    (hit.GroupKey is "Common.HoverLayer" or "Settings.Capsule.Progress" or "Common.Group.RestLayerComponents" ||
                     hit.TargetKey is "Lyrics.Row.TwoLine.Title" or "Appearance.Row.CustomPlayerFont.Title" or "DisplayModes.Row.EfficiencyRimLight.Title"))
                    return new(parent, gate, Translations.Format("Settings.Search.EnableFor", Translations.Get(prerequisite), hit.Title),
                        FollowAfterActivation: true);
                return new(parent, gate, notice);
            }
            if (SettingsSearchIndex.FindTarget(prerequisite) is { } alternative &&
                alternative.Page == hit.Page && alternative.Mode == hit.Mode && alternative.GroupKey != hit.GroupKey)
                return new(target ?? group, null, notice, prerequisite, FollowAfterActivation: unlockArtwork);
        }

        // SettingsRow itself has no automation peer. Focus the visible title when its action is unavailable.
        if (hit.GroupKey == "Common.Group.SettingsFile" && target is SettingsRow defaults)
        {
            if (!defaults.IsEnabled && group.Template?.FindName("GroupTitle", group) is TextBlock header)
                return new(header, null, Translations.Get("Settings.Save.ReadPending"));
            if (defaults.Template?.FindName("RowTitle", defaults) is TextBlock title)
                return new(title, null, AutomationProperties.GetHelpText(defaults));
        }

        // Read-only rows (for example, system motion status) have no interactive children.
        return target != null
            ? new(target, null, null)
            : new(group, FirstControl(group), Translations.Get("Settings.Search.NoResults"));
    }

    private static T? Ancestor<T>(FrameworkElement control, SettingsGroup group) where T : FrameworkElement
    {
        for (var parent = control.Parent; parent != null && parent != group; parent = LogicalTreeHelper.GetParent(parent))
            if (parent is T ancestor)
                return ancestor;
        return null;
    }

    private static string? Prerequisite(SettingsSearchHit hit) => hit.TargetKey switch
    {
        "DisplayModes.Bar.Radius.Title" or "DisplayModes.Bar.AutoShapeEdges.Title" => "DisplayModes.Bar.Shape.Title",
        "DisplayModes.Bar.InkHex.Title" or "DisplayModes.Bar.FollowAlbumInk.Title" => "DisplayModes.Bar.InkMode.Title",
        "DisplayModes.Bar.FillCornerHeight.Title" or "DisplayModes.Bar.ShowCornerBackground.Title" => "DisplayModes.Corner.Title",
        "DisplayModes.Rest.Row.StaticCover.Title" => "DisplayModes.Rest.Row.RoundedArtwork.Title",
        "Media.IdleBrowser.Title" => "Media.AllowOtherSources.Title",
        "FloatingCapsule.OnDesktop" => "DisplayModes.Host.Title",
        "DisplayModes.Rest.Row.Favorite.Title" => "Media.QQMusicFavorite.Enabled.Title",
        "DisplayModes.GameCapsule.Click.Title" or "DisplayModes.GameCapsule.Position.Title" or
            "DisplayModes.GameCapsule.Style.Title" or "DisplayModes.GameCapsule.Timing.Title" or
            "DisplayModes.GameCapsule.Motion.Title" => "DisplayModes.GameCapsule.Title",
        "Lyrics.Folder.Embedded.Title" => "Lyrics.Folder.Title",
        _ => GroupPrerequisite(hit)
    };

    private static string? GroupPrerequisite(SettingsSearchHit hit) => hit.GroupKey switch
    {
        "Common.Group.ScreenAndPlacement" when hit.TargetKey != "DisplayModes.Host.Title" => "DisplayModes.Host.Title",
        "Common.HoverLayer" => "DisplayModes.Hover.Row.Enable.Title",
        "Common.Group.RestLayerComponents" => "Media.Spectrum.Visible.Title",
        "Common.Group.QQMusicFavorite" => "Media.QQMusicFavorite.Enabled.Title",
        "Settings.Desktop.Secondary" => "DisplayModes.Row.DesktopCardFullscreenSecondary.Title",
        _ => hit.TargetKey switch
        {
            "DisplayModes.Width.Row.Fixed.Title" => "Common.Group.MediaBarWidth",
            "DisplayModes.CapsuleBackground.FrostedIntensity" => "DisplayModes.CapsuleBackground.FrostedGlass",
            "DisplayModes.CapsuleBackground.AlbumOpacity" => "DisplayModes.CapsuleBackground.AlbumColor",
            "DisplayModes.CapsuleBackground.SolidOpacity" or "DisplayModes.CapsuleBackground.SolidHex" =>
                "DisplayModes.CapsuleBackground.SolidColor",
            "Lyrics.Row.TwoLine.Title" => "Lyrics.Row.ShowLyrics.Title",
            "Appearance.Row.CustomPlayerFont.Title" => "Appearance.Row.ApplyFontsToPlayerAndLyrics.Title",
            "DisplayModes.Row.EfficiencyRimLight.Title" => "DisplayModes.Row.CapsuleRimLight.Title",
            "DesktopCard.Material.Motion" => "DesktopCard.Material.Follow",
            "DesktopCard.Material.DarkText" => "DisplayModes.CapsuleBackground.Transparent",
            "Lyrics.Row.UnsungOpacity.Title" => "Lyrics.Row.SyllableHighlight.Title",
            "DisplayModes.Rest.Row.HideArtwork.Title" => "DisplayModes.Placement.Row.Orientation.Title",
            "DisplayModes.Row.CapsuleProgressSeek.Title" => "DisplayModes.Rest.Row.Progress.Title",
            "DisplayModes.Rest.Row.Entry.Title" => "DisplayModes.Full.Row.Enable.Title",
            "Media.Notification.FixedMonitor.Title" => "Common.TargetMonitor",
            "DesktopCard.Settings.HideArtwork.Title" => "DesktopCard.Settings.Style.Title",
            _ => null,
        },
    };

    private static FrameworkElement? Resolve(SettingsGroup group, string key)
    {
        // Search labels can include the idle context, while the toggle itself only names its component.
        // The QR account rows are headings. Their actual sign-in buttons are siblings.
        string title = Translations.Get(key switch
        {
            "Settings.Preview.IdleSpectrum" => "DisplayModes.Rest.Component.Spectrum",
            "Settings.Preview.IdleControls" => "DisplayModes.Rest.Component.MediaControls",
            "Settings.Preview.IdleDevice" => "DisplayModes.Rest.Component.OutputDevice",
            "Settings.Preview.IdleVolume" => "DisplayModes.Rest.Component.Volume",
            "Media.QQMusicFavorite.QrLogin.Title" => "Media.QQMusicFavorite.QrLogin.Button",
            "Media.NetEaseFavorite.QrLogin.Title" => "Media.NetEaseFavorite.QrLogin.Button",
            "Media.QQMusicFavorite.Cookie.Label" => "Media.QQMusicFavorite.Cookie.Title",
            "Media.SourceList.AddToQuickLaunch" => "Media.SourceList.Title",
            "Media.Diagnostic.RefreshRow.Title" => "Media.Diagnostic.Refresh",
            "About.Row.OpenFolder.Button" => "About.Row.OpenFolder.Title",
            _ => key,
        });

        // Idle switches live in generated templates. Keep the label and help in view.
        if (key == "DisplayModes.Rest.Component.QuickLaunchNote" || key.StartsWith("Settings.Preview.Idle", StringComparison.Ordinal))
        {
            var toggle = VisibleControls(group).OfType<ToggleButton>()
                .FirstOrDefault(button => AutomationProperties.GetName(button) == title);
            return toggle is null ? null : (FrameworkElement?)Ancestor<SettingsRow>(toggle, group) ?? toggle;
        }

        if (key is "Lyrics.Sources.MoveUp" or "Lyrics.Sources.MoveDown")
        {
            // Reordering buttons live inside generated ItemsControl templates, not the logical tree.
            return VisibleControls(group).OfType<ButtonBase>()
                .FirstOrDefault(button => Equals(button.ToolTip, title));
        }

        // Only match explicit choice keys. Same-named radios must not shadow a value row (e.g. fixed width).
        if (key is "DesktopCard.Material.Motion" or "DesktopCard.Material.DarkText")
            return VisibleControls(group).OfType<ToggleButton>()
                .FirstOrDefault(button => AutomationProperties.GetName(button) == title);

        if (key is "DesktopCard.Style.Turntable" or "DesktopCard.Style.LandscapeVinyl" or "DesktopCard.Material.Follow" or
            "Settings.Appearance.SystemTheme" or "Appearance.Theme.Light" or "Appearance.Theme.Dark" or
            "DisplayModes.CapsuleBackground.Transparent" or "DisplayModes.CapsuleBackground.FrostedGlass" or
            "DisplayModes.CapsuleBackground.AlbumColor" or "DisplayModes.CapsuleBackground.SolidColor")
            return VisibleControls(group).OfType<RadioButton>()
                .FirstOrDefault(button => AutomationProperties.GetName(button) == title);

        // A solid material also has swatches. Skip them when looking for the opacity slider.
        if (key is "DisplayModes.CapsuleBackground.FrostedIntensity" or "DisplayModes.CapsuleBackground.AlbumOpacity" or
            "DisplayModes.CapsuleBackground.SolidOpacity")
            return VisibleControls(group).OfType<Slider>()
                .FirstOrDefault(control => AutomationProperties.GetName(control) == title);

        return Match(group);

        FrameworkElement? Match(FrameworkElement node)
        {
            if (node.Visibility != Visibility.Visible)
                return null;
            if (node is SettingsRow row && row.Title == title ||
                node is Button button && (Equals(button.Content, title) || AutomationProperties.GetName(button) == title ||
                    key == "Media.QQMusicFavorite.Save" && Equals(button.Content, Translations.Get("Media.QQMusicFavorite.Reverify"))) ||
                node is Expander && AutomationProperties.GetName(node) == title ||
                node is TextBox && AutomationProperties.GetName(node) == title)
                return node;

            // Collapsed nested expanders do not have to create their visual children until opened.
            foreach (object child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is not FrameworkElement element || Match(element) is not { } match)
                    continue;
                if (node is Expander { IsEnabled: true } expander && !expander.IsExpanded)
                {
                    expander.SetCurrentValue(Expander.IsExpandedProperty, true);
                    group.UpdateLayout();
                }
                return match;
            }
            return null;
        }
    }

    // The optional quick-launch action precedes the switch. Opening a list must still land on permission.
    internal static ToggleButton? SourceSwitch(FrameworkElement row) =>
        VisibleControls(row).OfType<ToggleButton>().FirstOrDefault();

    private static FrameworkElement? FirstControl(FrameworkElement anchor)
    {
        FrameworkElement? first = null;
        foreach (var candidate in VisibleControls(anchor))
        {
            first ??= candidate;
            if (candidate is not RadioButton { IsChecked: not true })
                return candidate;
        }
        return first;
    }

    private static IEnumerable<FrameworkElement> VisibleControls(FrameworkElement element)
    {
        if (element.Visibility != Visibility.Visible || !element.IsEnabled || element.IsLoaded && !element.IsVisible)
            yield break;
        if (element is ButtonBase or Selector or Slider or TextBoxBase or PasswordBox && element.Focusable && KeyboardNavigation.GetIsTabStop(element))
        {
            yield return element;
            yield break;
        }

        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); ++index)
        {
            if (VisualTreeHelper.GetChild(element, index) is FrameworkElement child)
                foreach (var found in VisibleControls(child))
                    yield return found;
        }
    }
}
