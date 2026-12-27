using System.Globalization;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Windows;

/// <summary>所有卡片共用红心提示和操作入口。/ A single favorite action and status description across all card layouts.</summary>
internal static class PlaybackFavoritePresentation
{
    internal static void ApplyDescription(FrameworkElement button, string text)
    {
        button.ToolTip = text;
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(button, true);
        System.Windows.Automation.AutomationProperties.SetName(button, text);
    }

    /// <summary>
    /// 红心提示语：Ready 相位带出识别到的曲目（写操作前给用户过目"这颗心点到哪了"），其余相位各自说明
    /// 该做什么。语言切换后由 OnLanguageChanged 重算——提示语是代码拼的，绑定不会自己刷新它。
    /// The heart tooltip: the Ready phase carries the resolved track (so the user sees where the heart is about to land before a
    /// write), and every other phase says what to do next. A language change recomposes it in OnLanguageChanged — the tooltip is
    /// built in code and no binding refreshes it.
    /// </summary>
    internal static string Tooltip(QQMusicFavoriteState state, string? sourceId) => state.Phase switch
    {
        _ when state.AwaitingClientConfirmation => Translations.Get("Panel.FullPanel.Favorite.QQConfirmation"),
        _ when state.PendingLiked.HasValue => Translations.Get("Panel.FullPanel.Favorite.QQSyncing"),
        QQMusicFavoritePhase.Ready when state.WriteUnconfirmed => Translations.Get("Panel.FullPanel.Favorite.QQWriteUnconfirmed"),
        QQMusicFavoritePhase.ClientUnavailable when KugouClientControls.IsSource(sourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.KugouClientUnavailable"),
        QQMusicFavoritePhase.ClientUnavailable when QQMusicFavoriteService.SupportsNetEaseCloud(sourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.NetEaseClientUnavailable"),
        QQMusicFavoritePhase.ClientUnavailable => Translations.Format("Panel.FullPanel.Favorite.ClientUnavailable", state.ClientName),
        QQMusicFavoritePhase.SpotifySetup => Translations.Get("Panel.FullPanel.Favorite.SpotifySetup"),
        QQMusicFavoritePhase.Resolving when state.ClientName.Length > 0 =>
            Translations.Format("Panel.FullPanel.Favorite.ClientResolving", state.ClientName),
        QQMusicFavoritePhase.Ready when state.IsBusy && state.ClientName.Length > 0 =>
            Translations.Format("Panel.FullPanel.Favorite.ClientResolving", state.ClientName),
        QQMusicFavoritePhase.Ready when state.ClientName.Length > 0 =>
            $"{state.ClientName} · {Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like")} · {state.MatchedTitle}",
        QQMusicFavoritePhase.Ready when !string.IsNullOrEmpty(state.MatchedTitle) => string.Format(
            CultureInfo.CurrentCulture,
            "{0} · {1}",
            Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like"),
            Translations.Format("Panel.FullPanel.Favorite.Matched", $"{state.MatchedTitle} — {state.MatchedArtist}")),
        QQMusicFavoritePhase.Ready => Translations.Get(state.Liked == true ? "Panel.FullPanel.Favorite.Unlike" : "Panel.FullPanel.Favorite.Like"),
        QQMusicFavoritePhase.Resolving => Translations.Get("Panel.FullPanel.Favorite.Resolving"),
        QQMusicFavoritePhase.NoMatch when QQMusicFavoriteService.SupportsNetEaseCloud(sourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.NetEaseNoMatch"),
        QQMusicFavoritePhase.NoMatch => Translations.Get("Panel.FullPanel.Favorite.NoMatch"),
        QQMusicFavoritePhase.LoginExpired when QQMusicFavoriteService.SupportsNetEaseCloud(sourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.NetEaseLoginExpired"),
        QQMusicFavoritePhase.LoginExpired => Translations.Get("Panel.FullPanel.Favorite.LoginExpired"),
        QQMusicFavoritePhase.Unconfigured when QQMusicFavoriteService.SupportsNetEaseCloud(sourceId) =>
            Translations.Get("Panel.FullPanel.Favorite.NetEaseUnconfigured"),
        QQMusicFavoritePhase.Unconfigured => Translations.Get("Panel.FullPanel.Favorite.Unconfigured"),
        QQMusicFavoritePhase.Error => Translations.Get("Panel.FullPanel.Favorite.Error"),
        _ => string.Empty
    };

    internal static bool CanInvoke(QQMusicFavoriteState state, string? sourceId) =>
        !state.IsBusy && (state.CanToggle || state.Phase == QQMusicFavoritePhase.Error || OpensSetup(state.Phase, sourceId));

    internal static bool OpensSetup(QQMusicFavoritePhase phase, string? sourceId) =>
        phase is QQMusicFavoritePhase.Unconfigured
            or QQMusicFavoritePhase.LoginExpired
            or QQMusicFavoritePhase.SpotifySetup
        || (phase == QQMusicFavoritePhase.ClientUnavailable && QQMusicFavoriteService.SupportsNetEaseCloud(sourceId));
}
