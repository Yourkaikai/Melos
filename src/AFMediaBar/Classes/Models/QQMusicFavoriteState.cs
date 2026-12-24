namespace AFMediaBar.Classes.Models;

/// <summary>
/// QQ 音乐「我喜欢」红心在 UI 上呈现的状态机。状态由 <c>QQMusicFavoriteService</c> 发布，全面板红心按钮按它渲染。
/// The presentation state machine of the QQ Music "I like" heart, published by <c>QQMusicFavoriteService</c> and rendered
/// by the full panel's heart button.
/// </summary>
public enum QQMusicFavoritePhase
{
    /// <summary>功能被关闭：按钮完全不出现。/ The feature is off: the button does not appear at all.</summary>
    Disabled = 0,

    /// <summary>已开启但没有可用凭据：按钮出现且禁用，提示去设置。/ On but no usable credential: the button shows disabled with a hint to configure.</summary>
    Unconfigured = 1,

    /// <summary>正在按曲名/歌手在 QQ 音乐曲库识别当前曲目。/ Resolving the current track in the QQ Music catalog by title/artist.</summary>
    Resolving = 2,

    /// <summary>识别成功：可以点赞/取消点赞。<see cref="QQMusicFavoriteState.Liked"/> 有意义。/ Resolved: the heart can toggle, and <see cref="QQMusicFavoriteState.Liked"/> is meaningful.</summary>
    Ready = 3,

    /// <summary>曲库中识别不到可信的对应曲目：按钮禁用，避免把红心点到别的歌上。/ No trusted match in the catalog: the button is disabled so a heart cannot land on the wrong song.</summary>
    NoMatch = 4,

    /// <summary>凭据已失效（服务器明确返回未登录）：提示重新粘贴 Cookie。/ The credential expired (the server answered "not logged in"): re-paste the cookie.</summary>
    LoginExpired = 5,

    /// <summary>网络或服务异常：保留可重试语义，换歌后自动重试。/ A network or service failure: retry semantics, retried automatically on the next track.</summary>
    Error = 6,
    ClientUnavailable = 7,
    SpotifySetup = 8
}

/// <summary>
/// 「我喜欢」红心的当前状态快照。不可变记录，服务每次变化发布新实例——与 <see cref="MediaSnapshot"/> 同一套约定，
/// 订阅方拿到即用、无需加锁。
/// The current snapshot of the "I like" heart. An immutable record; the service publishes a new instance per change under the
/// same convention as <see cref="MediaSnapshot"/>, so subscribers consume it directly without locking.
/// </summary>
/// <param name="Phase">状态机相位。/ The state-machine phase.</param>
/// <param name="IsBusy">点赞/取消请求在途中：按钮禁用防双击。/ A like/unlike request is in flight: the button is disabled against double clicks.</param>
/// <param name="Liked">是否已红心；仅 Ready 相位有意义。/ Whether the track is hearted; meaningful only in the Ready phase.</param>
/// <param name="MatchedTitle">识别到的 QQ 音乐曲目名（可能与 SMTC 曲名有差异，点赞前给用户过目）。/ The resolved QQ Music track title (may differ from the SMTC title; shown before the like lands).</param>
/// <param name="MatchedArtist">识别到的歌手。/ The resolved artist.</param>
public sealed record QQMusicFavoriteState(
    QQMusicFavoritePhase Phase,
    bool IsBusy = false,
    bool? Liked = null,
    string MatchedTitle = "",
    string MatchedArtist = "")
{
    public string ClientName { get; init; } = string.Empty;
    public bool WriteUnconfirmed { get; init; }
    public bool? PendingLiked { get; init; }
    public bool AwaitingClientConfirmation { get; init; }

    /// <summary>初始状态：功能关闭。/ The initial state: the feature is off.</summary>
    public static QQMusicFavoriteState Disabled { get; } = new(QQMusicFavoritePhase.Disabled);

    internal bool CanReviseSpotifyFavorite { get; init; }
    internal bool NextFavorite => !(PendingLiked ?? Liked!.Value);
    internal bool? SpotifyFollowUp(bool sent, bool? observed) =>
        CanReviseSpotifyFavorite && PendingLiked is bool latest && latest != sent && observed.HasValue && observed != latest
            ? latest : null;

    /// <summary>可切换收藏，Spotify 同步时可以修改目标。/ Spotify allows revising an in-flight favorite.</summary>
    public bool CanToggle => Phase == QQMusicFavoritePhase.Ready && (!IsBusy || CanReviseSpotifyFavorite);

    /// <summary>按钮在此状态下是否显示。关闭即隐藏，其余相位都显示（禁用态也要占位，否则用户找不到入口）。/ Whether the heart shows in this state: hidden when the feature is off, shown otherwise so the entry point is always findable.</summary>
    public bool IsVisible => Phase != QQMusicFavoritePhase.Disabled;
}
