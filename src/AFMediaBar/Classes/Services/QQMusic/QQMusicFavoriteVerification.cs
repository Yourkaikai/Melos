namespace AFMediaBar.Classes.Services.QQMusic;

/// <summary>
/// 凭据核验的结果：判定结果与从 Cookie 解出的 QQ 号（界面显示用）。
/// The credential-verification result: the verdict and the QQ uin parsed from the cookie (for display).
/// </summary>
/// <param name="Outcome">Success=登录有效；NotLoggedIn=未登录或已失效。/ Success = signed in; NotLoggedIn = not signed in or expired.</param>
/// <param name="Uin">解出的数字 QQ 号，解析失败为空串。/ The parsed numeric QQ uin, empty when unparsable.</param>
public sealed record QQMusicFavoriteVerification(QQMusicFavoriteOutcome Outcome, string Uin);
