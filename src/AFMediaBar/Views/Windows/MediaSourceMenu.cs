using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Resources;
using MenuItem = Wpf.Ui.Controls.MenuItem;
using Separator = System.Windows.Controls.Separator;

namespace AFMediaBar.Views.Windows;

internal static class MediaSourceMenu
{
    // One set of actions for the tray, taskbar capsule and floating island.
    // The host keeps monitor selection and window lifetime local to the invoking surface.
    internal static void Populate(
        MenuItem menu,
        IReadOnlyList<MediaSessionOption> options,
        IReadOnlyList<UnconnectedPlayerDiagnostic>? diagnostics,
        ICommand select,
        ICommand reconnect,
        Action<string?> openGuide)
    {
        menu.Items.Clear();
        foreach (var option in options)
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = option.DisplayName },
                IsCheckable = true,
                IsChecked = option.IsSelected,
                Command = select,
                CommandParameter = option.Key
            };
            if (!string.IsNullOrWhiteSpace(option.TrackTitle))
            {
                var title = option.TrackTitle.Trim().ReplaceLineEndings(" ");
                var label = $"{option.DisplayName} · {title}";
                item.Header = new TextBlock
                {
                    Text = label,
                    MaxWidth = 288,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                item.ToolTip = title;
                AutomationProperties.SetName(item, label);
            }
            menu.Items.Add(item);
        }

        if (options.Count > 0)
            menu.Items.Add(new Separator());

        int guideCount = 0;
        if (diagnostics is not null)
        {
            foreach (var player in diagnostics)
            {
                if (DiagnosticKey(player, options) is not { } key) continue;
                AddGuide(Translations.Format(key, player.DisplayName), player.PlayerId);
                if (++guideCount == 4) break;
            }
        }
        if (guideCount == 0)
        {
            if (options.Count == 0)
                menu.Items.Add(new MenuItem { Header = Translations.Get("Menu.MediaSource.EmptyHint"), IsEnabled = false });

            AddGuide(Translations.Get("Menu.MediaSource.ConnectionGuide"), null);
            if (options.Count == 0)
                menu.Items.Add(new MenuItem { Header = Translations.Get("Common.ReconnectSmtc"), Command = reconnect });
        }

        void AddGuide(string text, string? playerId)
        {
            var item = new MenuItem { Header = text };
            item.SetResourceReference(MenuItem.HeaderTemplateProperty, "AfMediaSourceGuideHeader");
            item.Click += (_, _) => openGuide(playerId);
            menu.Items.Add(item);
        }
    }

    // The menu and the diagnostic scan can reflect different moments. A titled sibling
    // resolves the player-level warning, even when another session still has no title.
    private static string? DiagnosticKey(UnconnectedPlayerDiagnostic player, IReadOnlyList<MediaSessionOption> options)
    {
        bool filtered = player.EffectiveState == PlayerDiagnosticState.FilteredByAllowList;
        bool connected = player.EffectiveState == PlayerDiagnosticState.ConnectedEmptyTitle;
        foreach (var option in options)
        {
            if (option.IsBrowser || string.IsNullOrWhiteSpace(option.SourceId)) continue;
            if (!string.Equals(player.SourceId, option.SourceId, StringComparison.OrdinalIgnoreCase) &&
                !RunningPlayerDiagnosticPolicy.MatchesGuidePlayer(player.PlayerId, option.SourceId)) continue;

            if (!string.IsNullOrWhiteSpace(option.TrackTitle)) return null;
            // Two sources can share a player guide but have separate allow-list entries.
            if (!filtered || MediaSourceFilterPolicy.IsListed(option.SourceId, [player.SourceId]))
                connected = true;
        }

        if (connected) return "Menu.MediaSource.TitlePendingItem";
        if (filtered) return "Menu.MediaSource.FilteredItem";
        return player.EffectiveState == PlayerDiagnosticState.PlayingWithoutSmtc
            ? "Menu.MediaSource.AudioOnlyItem" : "Menu.MediaSource.UnconnectedItem";
    }
}
