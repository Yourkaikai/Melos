namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>一次「我喜欢」请求的判定结果。/ The verdict of one "I like" request.</summary>
public enum QQMusicFavoriteOutcome
{
    /// <summary>成功。/ Success.</summary>
    Success = 0,

    /// <summary>未登录或登录已失效：Cookie 需要更新。/ Not logged in or the login expired: the cookie needs refreshing.</summary>
    NotLoggedIn = 1,

    /// <summary>其余失败（网络、风控、参数被拒）：按可重试处理。/ Every other failure (network, risk control, rejected parameters): retryable.</summary>
    Failed = 2
}

/// <summary>
/// QQ 音乐两类应答形态的判定规则，全部纯函数。红心走两条路径——现行 musicu 网关与旧版 fcg 接口——它们的
/// 成功/未登录信号编码不同，判定集中在这一处，服务层就不必理解每个接口的怪癖。
/// Verdict rules for the two QQ Music response shapes, pure functions only. The heart travels two paths — the current musicu
/// gateway and the legacy fcg endpoints — whose success/not-logged-in signals are encoded differently; centralizing the
/// verdicts here keeps the service free of each endpoint's quirks.
/// </summary>
public static class QQMusicFavoriteResponsePolicy
{
    /// <summary>未登录信号集合：musicu 网关各模块历史上有过 1000/2000/2002，现行 like 模块是 500003；
    /// 集合判断让将来出现的新变体只需在这里加一个数。/ Not-logged-in signals: 1000/2000/2002 have appeared across musicu
    /// modules historically and the current like module answers 500003; the set means a future variant is one number here.</summary>
    private static readonly HashSet<int> NotLoggedInCodes = [1000, 2000, 2002, 500003];

    /// <summary>
    /// 判定 musicu.fcg 应答：根 code 是网关层（非 0 即请求没被正常处理），req.code 才是业务结果。
    /// Verdicts a musicu.fcg reply: the root code is the gateway layer (non-zero means the request was not processed normally)
    /// and req.code is the business result.
    /// </summary>
    public static QQMusicFavoriteOutcome FromMusicu(int? rootCode, int? reqCode)
    {
        if (rootCode is not 0)
        {
            return QQMusicFavoriteOutcome.Failed;
        }

        if (reqCode is null)
        {
            // 网关成功但业务应答缺失：视为结构异常而非未登录，避免误把网络问题渲染成"请重新登录"。
            // Gateway ok but no business reply: structural trouble, not "not logged in" — a network hiccup must not be
            // rendered as "please sign in again".
            return QQMusicFavoriteOutcome.Failed;
        }

        return NotLoggedInCodes.Contains(reqCode.Value)
            ? QQMusicFavoriteOutcome.NotLoggedIn
            : reqCode.Value == 0 ? QQMusicFavoriteOutcome.Success : QQMusicFavoriteOutcome.Failed;
    }

    /// <summary>
    /// 判定 PlaylistDetailWrite 写回包：80105 + retCode=0 在「我喜欢」加歌上实测会落库（歌单 count+1），
    /// 不能当失败；最终以写后读为准。未登录码仍按未登录。
    /// Verdicts a PlaylistDetailWrite reply: 80105 with retCode=0 measured to land adds on "I like" (diss count +1),
    /// so it must not count as failure; write-then-read is authoritative. Not-logged-in codes stay not-logged-in.
    /// </summary>
    public static QQMusicFavoriteOutcome FromPlaylistWrite(int? rootCode, int? reqCode, int? retCode)
    {
        if (rootCode is not 0)
        {
            return QQMusicFavoriteOutcome.Failed;
        }

        if (reqCode is null)
        {
            return QQMusicFavoriteOutcome.Failed;
        }

        if (NotLoggedInCodes.Contains(reqCode.Value))
        {
            return QQMusicFavoriteOutcome.NotLoggedIn;
        }

        if (reqCode.Value == 0)
        {
            return QQMusicFavoriteOutcome.Success;
        }

        // 80105：业务层噪点码；若内层 retCode=0 则交写后读确认，此处记为 Success 以免过早放弃。
        // 80105: noisy business code; with inner retCode=0 treat as Success here so write-then-read still runs as success path.
        if (reqCode.Value == 80105 && retCode is 0 or null)
        {
            return QQMusicFavoriteOutcome.Success;
        }

        return QQMusicFavoriteOutcome.Failed;
    }

    /// <summary>
    /// 判定旧版 fcg 接口（加歌 add2songdir / 删歌 delbatchsong / 红心表 getmyfav）应答：code==0 成功，
    /// 1000 未登录；403 "no permit" 实测是无 Cookie 请求被网关拒绝，同样按未登录引导（用户该去贴 Cookie）。
    /// Verdicts a legacy fcg reply (add2songdir / delbatchsong / getmyfav): code==0 succeeds, 1000 means not logged in, and the
    /// measured 403 "no permit" is what the gateway answers a cookie-less request with — steered to "not logged in" as well,
    /// since the user's action in both cases is to provide a cookie.
    /// </summary>
    public static QQMusicFavoriteOutcome FromLegacy(int? code) => code switch
    {
        0 => QQMusicFavoriteOutcome.Success,
        1000 => QQMusicFavoriteOutcome.NotLoggedIn,
        403 => QQMusicFavoriteOutcome.NotLoggedIn,
        null => QQMusicFavoriteOutcome.Failed,
        _ => QQMusicFavoriteOutcome.Failed
    };
}
