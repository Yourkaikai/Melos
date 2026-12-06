using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.NetEaseMusic;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.ViewModels.Pages;

/// <summary>额外功能页的来源、打开音乐软件、频谱和通知设置。 / Settings for sources, music-app launchers, spectrum, and notifications.</summary>
public partial class ExtraFeaturesViewModel : ObservableObject
{
    private readonly MediaSessionService _mediaSessions;
    private readonly IDisplayMonitorService _displayMonitorService;
    private readonly LocalizationService _localization;
    private readonly QQMusicFavoriteService _qqMusicFavorite;

    // 设置写入会同步通知订阅者，而写设置的那一方可能在后台线程上（更新检查的网络等待之后就是如此）：
    // 本页的 Sources / QuickLaunchEntries 绑定到界面，跨线程改它们会让 WPF 的 CollectionView 抛异常，
    // 因此刷新 MUST 回到 UI 线程。根因侧同样已修（`UpdateService.WriteUpdateSettings`），这里是第二道防线。
    // A settings write notifies its subscribers synchronously, and whoever writes may be on a background thread (that is exactly
    // what happens after the update check's network wait): this page's Sources and QuickLaunchEntries are bound to the interface,
    // and mutating them across threads makes WPF's CollectionView throw, so the refresh MUST come back to the UI thread. The root
    // cause is fixed as well (`UpdateService.WriteUpdateSettings`); this is the second line of defence.
    private readonly Dispatcher _dispatcher = DispatcherHelper.Current;

    private bool _isRefreshing;
    private string? _statusKey;

    /// <summary>
    /// QQ 音乐 Cookie 输入框的内容。它是编辑态字段而不是设置的读口：设置里存的是密文，明文只在
    /// 本字段与验证请求里存在；刷新全部绑定（每次任意设置写入都会发生）不得把它打回设置值，
    /// 否则用户编辑到一半的内容会被静默清掉。
    /// The cookie input box's content. It is an editing field, not a window onto settings: settings hold the cipher and the
    /// plaintext exists only here and inside the verification request. Refreshing every binding — which any settings write
    /// triggers — must not slam this back to the stored value, or half-typed edits would vanish silently.
    /// </summary>
    private string _qqMusicCookieInput;

    /// <summary>QQ 音乐凭据的状态行文案键。/ Text key of the QQ Music credential status line.</summary>
    private string? _qqMusicFavoriteStatusKey;

    /// <summary>网易云音乐凭据的状态行文案键。/ Text key of the NetEase Cloud Music credential status line.</summary>
    private string? _netEaseFavoriteStatusKey;
    private string _netEaseFavoriteIdentity = string.Empty;

    public ObservableCollection<MediaSourceSettingItem> Sources { get; } = [];
    public ObservableCollection<RunningPlayerDiagnosticItem> UnconnectedPlayers { get; } = [];
    public ObservableCollection<QuickLaunchEntry> QuickLaunchEntries { get; } = [];
    public IReadOnlyList<DisplayMonitorOption> MonitorOptions { get; private set; } = [];

    /// <summary>是否存在运行中但未接入的音乐播放器（控制诊断卡片显隐）。/ Whether any running music player lacks an active media session.</summary>
    public bool HasUnconnectedPlayers => UnconnectedPlayers.Count > 0;

    /// <summary>来源允许列表已启用但尚未允许任何应用时的警示显隐。/ Whether to warn that the allow-list is enabled with zero allowed sources.</summary>
    public bool IsAllowListEmptyWarningVisible =>
        SmtcFilterEnabled && (SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds?.Count ?? 0) == 0;

    /// <summary>快速启动条目数，显示在「已添加的启动项」行里；单位词属于文案，因此读数由代码拼。/ Number of quick launch entries, shown in the "added entries" row; the unit word is text, so the reading is composed in code.</summary>
    public string QuickLaunchEntryCountText => Translations.Format("Media.QuickLaunch.EntryCount", QuickLaunchEntries.Count);

    /// <summary>
    /// 快速启动列表下方的状态行。存的是文案键而不是已经拼好的句子：语言变化后这一行必须跟着换语言，
    /// 而拼好的句子只会在旧语言上停留，直到用户再点一次按钮。
    /// The status line under the quick launch list. It holds a text key rather than a finished sentence: the line has to
    /// follow a language change, while a finished sentence would stay in the old language until the next click.
    /// </summary>
    public string StatusText => _statusKey is null ? string.Empty : Translations.Get(_statusKey);

    /// <summary>QQ 音乐凭据的状态行；键为空时无字。/ The QQ Music credential status line; empty when no key is set.</summary>
    public string QQMusicFavoriteStatusText => _qqMusicFavoriteStatusKey is null
        ? string.Empty
        : _qqMusicFavoriteStatusKey.StartsWith("Media.QQMusicFavorite.Status.Valid", StringComparison.Ordinal)
            ? Translations.Format(_qqMusicFavoriteStatusKey, _qqMusicFavoriteUin)
            : Translations.Get(_qqMusicFavoriteStatusKey);

    /// <summary>当前是否已保存 QQ 音乐凭据（控制退出按钮显隐）。/ Whether a QQ Music credential is stored (controls sign-out button visibility).</summary>
    public bool HasQQMusicCredential => !string.IsNullOrWhiteSpace(SettingsManager.Current.QQMusicFavorite.CookieCipher);

    /// <summary>网易云音乐云端凭据状态行。/ Status line for the NetEase Cloud Music account credential.</summary>
    public string NetEaseFavoriteStatusText => _netEaseFavoriteStatusKey is null
        ? string.Empty
        : _netEaseFavoriteStatusKey == "Media.NetEaseFavorite.Status.Valid"
            ? Translations.Format(_netEaseFavoriteStatusKey, _netEaseFavoriteIdentity)
            : Translations.Get(_netEaseFavoriteStatusKey);

    /// <summary>当前是否已保存网易云云端凭据（控制退出按钮显隐）。/ Whether a NetEase cloud credential is stored (controls sign-out button visibility).</summary>
    public bool HasNetEaseCredential => !string.IsNullOrWhiteSpace(SettingsManager.Current.NetEaseFavorite.CookieCipher);

    private string _qqMusicFavoriteUin = string.Empty;

    public ExtraFeaturesViewModel(
        MediaSessionService mediaSessions,
        IDisplayMonitorService displayMonitorService,
        LocalizationService localization,
        QQMusicFavoriteService qqMusicFavorite)
    {
        _mediaSessions = mediaSessions;
        _displayMonitorService = displayMonitorService;
        _localization = localization;
        _qqMusicFavorite = qqMusicFavorite;
        var existingCredential = QQMusicCookieVault.Load(SettingsManager.Current.QQMusicFavorite.CookieCipher);
        _qqMusicCookieInput = existingCredential?.RawCookie ?? string.Empty;
        if (existingCredential is not null)
        {
            _qqMusicFavoriteStatusKey = existingCredential.IsWeChatLogin
                ? "Media.QQMusicFavorite.Status.ValidWeChat"
                : "Media.QQMusicFavorite.Status.Valid";
            _qqMusicFavoriteUin = existingCredential.Uin;
        }
        else
        {
            _qqMusicFavoriteStatusKey = "Media.QQMusicFavorite.Status.NotConfigured";
        }

        var existingNetEase = NetEaseCookieVault.Load(SettingsManager.Current.NetEaseFavorite.CookieCipher);
        if (existingNetEase is not null)
        {
            _netEaseFavoriteStatusKey = "Media.NetEaseFavorite.Status.Valid";
            _netEaseFavoriteIdentity = existingNetEase.DisplayIdentity;
        }
        else
        {
            _netEaseFavoriteStatusKey = "Media.NetEaseFavorite.Status.NotConfigured";
        }
        _mediaSessions.DiscoveredSourcesChanged += OnDiscoveredSourcesChanged;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        _displayMonitorService.MonitorsChanged += OnMonitorsChanged;

        // 本页是单例，订阅与进程同寿命，不需要在关闭时取消。
        // This page is a singleton, so the subscription lives as long as the process and needs no unsubscription.
        _localization.LanguageChanged += OnLanguageChanged;

        // 条目数显示在行内，增删后读数必须重算；绑定落在这个属性上而不是 Count 上，因为单位词属于文案。
        // The entry count is shown in a row and has to be recomputed when entries are added or removed; the binding targets
        // this property rather than Count because the unit word is text.
        QuickLaunchEntries.CollectionChanged += (_, _) => OnPropertyChanged(nameof(QuickLaunchEntryCountText));

        RefreshAll();
    }

    /// <summary>
    /// 语言变化后重取本页在代码里产出的文案。
    ///
    /// 空的属性名让 WPF 重读全部绑定（带单位的读数、状态行都在其中），显示器名称则要先重建一次：它由本页拼出
    /// 「N. 名称（主显示器）」，绑定的列表实例本身没变，光重读会拿到旧语言拼好的字符串。
    /// Re-reads the text this page produces in code after a language change.
    ///
    /// The empty property name makes WPF re-read every binding, which covers the readings with units and the status line.
    /// The monitor names are rebuilt first: this page composes "N. name (primary)" and the bound list instance itself does
    /// not change, so re-reading alone would hand back strings composed in the previous language.
    /// </summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        RefreshMonitors();
        RefreshDiagnostics();
        OnPropertyChanged(string.Empty);
    }

    public bool SmtcFilterEnabled
    {
        get => SettingsManager.Current.SmtcSourceFilter.Enabled;
        set
        {
            if (_isRefreshing || value == SmtcFilterEnabled) return;
            SettingsManager.SetSmtcSourceFilterSettings(SettingsManager.Current.SmtcSourceFilter with { Enabled = value });
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAllowListEmptyWarningVisible));
            RefreshDiagnostics();
        }
    }

    /// <summary>
    /// 桌面音乐播放器暂停/空闲时，是否允许自动跟随正在播放的浏览器媒体会话（默认关闭，防止普通网页视频抢占音乐栏）。
    /// Whether to automatically follow actively playing browser media when desktop music players are paused or idle (off by default).
    /// </summary>
    public bool AutoFollowBrowserMedia
    {
        get => SettingsManager.Current.SmtcSourceFilter.AutoFollowBrowserMedia;
        set
        {
            if (_isRefreshing || value == AutoFollowBrowserMedia) return;
            SettingsManager.SetSmtcSourceFilterSettings(SettingsManager.Current.SmtcSourceFilter with { AutoFollowBrowserMedia = value });
            OnPropertyChanged();
        }
    }

    public int SpectrumBandCount
    {
        get => SettingsManager.Current.SpectrumComponent.BandCount;
        set { SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { BandCount = value }); OnPropertyChanged(); OnPropertyChanged(nameof(SpectrumBandCountText)); }
    }

    /// <summary>柱数滑杆旁的读数。/ The reading next to the bar-count slider.</summary>
    public string SpectrumBandCountText => Translations.Format("Media.Spectrum.BandCount.Value", SpectrumBandCount);

    public int SpectrumRefreshRateHz
    {
        get => SettingsManager.Current.SpectrumComponent.RefreshRateHz;
        set { SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { RefreshRateHz = value }); OnPropertyChanged(); }
    }

    public int SpectrumSensitivityPercent
    {
        get => SettingsManager.Current.SpectrumComponent.SensitivityPercent;
        set { SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { SensitivityPercent = value }); OnPropertyChanged(); }
    }

    /// <summary>
    /// 频谱呈现样式。柱数决定频谱占用宽度，样式只决定这些宽度怎么画，因此两者互不影响。
    /// Spectrum presentation style. The bar count decides the width the spectrum occupies and the style only decides how that
    /// width is painted, so neither interferes with the other.
    /// </summary>
    public SpectrumStyle SpectrumStyle
    {
        get => SettingsManager.Current.SpectrumComponent.Style;
        set { SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { Style = value }); OnPropertyChanged(); }
    }

    /// <summary>
    /// 频谱内容区的横轴尺寸（横向任务栏就是高度）。它只影响柱子能长多高，宽度仍由柱数决定。
    /// Cross-axis size of the spectrum content area, which is the height on a horizontal taskbar. It only decides how tall the bars can grow;
    /// the width still follows the bar count.
    /// </summary>
    public double SpectrumContentHeightDip
    {
        get => SpectrumComponentSettings.SnapContentHeightDip(SettingsManager.Current.SpectrumComponent.ContentHeightDip);
        set
        {
            var dip = SpectrumComponentSettings.SnapContentHeightDip(value);
            SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { ContentHeightDip = dip });
            OnPropertyChanged();
            OnPropertyChanged(nameof(SpectrumContentHeightText));
        }
    }

    /// <summary>频谱尺寸滑杆旁的读数。/ The reading next to the spectrum-size slider.</summary>
    public string SpectrumContentHeightText => Translations.Format("Media.Spectrum.ContentHeight.Value", SpectrumContentHeightDip);

    /// <summary>频率尺寸滑杆的下限，来自持久化常量而不是界面字面量。 / Lower bound of the spectrum-size slider, taken from the persistence constant rather than a UI literal.</summary>
    public double MinimumSpectrumContentHeightDip => SpectrumComponentSettings.MinimumContentHeightDip;

    /// <inheritdoc cref="MinimumSpectrumContentHeightDip" />
    public double MaximumSpectrumContentHeightDip => SpectrumComponentSettings.MaximumContentHeightDip;

    /// <inheritdoc cref="MinimumSpectrumContentHeightDip" />
    public double SpectrumContentHeightStepDip => SpectrumComponentSettings.ContentHeightStepDip;

    /// <summary>柱数滑杆的下限，来自持久化常量而不是界面字面量。 / Lower bound of the bar-count slider, taken from the persistence constant rather than a UI literal.</summary>
    public int MinimumSpectrumBandCount => SpectrumComponentSettings.MinimumBandCount;

    /// <inheritdoc cref="MinimumSpectrumBandCount" />
    public int MaximumSpectrumBandCount => SpectrumComponentSettings.MaximumBandCount;

    /// <summary>灵敏度滑杆的下限，来自持久化常量而不是界面字面量。 / Lower bound of the sensitivity slider, taken from the persistence constant rather than a UI literal.</summary>
    public int MinimumSpectrumSensitivityPercent => SpectrumComponentSettings.MinimumSensitivityPercent;

    /// <inheritdoc cref="MinimumSpectrumBandCount" />
    public int MaximumSpectrumSensitivityPercent => SpectrumComponentSettings.MaximumSensitivityPercent;

    /// <inheritdoc cref="MinimumSpectrumBandCount" />
    public int SpectrumSensitivityStepPercent => SpectrumComponentSettings.SensitivityStepPercent;

    /// <summary>
    /// 频谱组件是否显示在静置层。它和参数放在同一页，这样“这个组件要不要用”和“它怎么表现”
    /// 不会分处两个页面。
    /// Whether the spectrum component shows on the rest layer. It lives on the same page as its parameters so
    /// "should this component exist" and "how does it behave" are never split across two pages.
    /// </summary>
    public bool SpectrumVisible
    {
        get => SettingsManager.Current.TaskbarExperience.SpectrumVisible;
        set
        {
            SettingsManager.SetTaskbarExperienceSettings(
                SettingsManager.Current.TaskbarExperience with { SpectrumVisible = value });
            OnPropertyChanged();
        }
    }

    public bool TrackChangeNotificationEnabled { get => Notification.Enabled; set => UpdateNotification(Notification with { Enabled = value }); }
    public bool ShowTrackChangeNotificationWhenFullscreen { get => Notification.ShowWhenFullscreen; set => UpdateNotification(Notification with { ShowWhenFullscreen = value }); }
    public int TrackChangeNotificationDurationSeconds { get => Notification.DurationMilliseconds / 1000; set => UpdateNotification(Notification with { DurationMilliseconds = value * 1000 }); }

    /// <summary>停留时间滑杆旁的读数，带单位。/ The reading next to the duration slider, with its unit.</summary>
    public string TrackChangeNotificationDurationText => Translations.Format("Media.Notification.Duration.Value", TrackChangeNotificationDurationSeconds);

    public TrackChangeNotificationPosition TrackChangeNotificationPosition { get => Notification.Position; set => UpdateNotification(Notification with { Position = value }); }
    public NotificationTargetMode TrackChangeNotificationTargetMode { get => Notification.TargetMode; set => UpdateNotification(Notification with { TargetMode = value }); }
    public string? TrackChangeNotificationFixedMonitorDeviceId { get => Notification.FixedMonitorDeviceId ?? _displayMonitorService.ResolveFixedMonitor(null)?.DeviceId; set => UpdateNotification(Notification with { FixedMonitorDeviceId = value }); }
    public bool CanSelectTrackChangeNotificationMonitor => TrackChangeNotificationEnabled && TrackChangeNotificationTargetMode == NotificationTargetMode.Fixed;

    private TrackChangeNotificationSettings Notification => SettingsManager.Current.TrackChangeNotification;

    /// <summary>
    /// QQ 音乐「我喜欢」开关。写入走整份设置替换（密文原样携带），红心协调器订阅到该属性名后自会重置缓存并重新评估。
    /// The QQ Music "I like" toggle. Writes replace the whole settings record (the cipher rides along), and the heart coordinator
    /// subscribes to this property name and resets its caches and re-evaluates on its own.
    /// </summary>
    public bool QQMusicFavoriteEnabled
    {
        get => SettingsManager.Current.QQMusicFavorite.Enabled;
        set
        {
            if (_isRefreshing || value == QQMusicFavoriteEnabled) return;
            SettingsManager.SetQQMusicFavoriteSettings(
                SettingsManager.Current.QQMusicFavorite with { Enabled = value });
            OnPropertyChanged();
        }
    }

    /// <summary>Cookie 输入框的内容；纯编辑态，只在点「保存并验证」时落盘（落盘前加密）。/ The cookie box's content; purely an editing state, persisted (encrypted) only on "save and verify".</summary>
    public string QQMusicCookieInput
    {
        get => _qqMusicCookieInput;
        set { _qqMusicCookieInput = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// 「保存并验证」：把输入框里的明文 Cookie 加密落盘，随即真实请求一次「我喜欢」映射确认登录态。
    /// 三种失败各有独立文案：没粘贴、格式不像（没有音乐票据）、服务器说未登录——混成一句"失败"
    /// 会让用户把三种修法挨个试一遍。
    /// "Save and verify": encrypt the box's plaintext cookie into settings, then really request the liked map once to confirm
    /// the login state. The three failures each get their own text — nothing pasted, no music ticket in the format, and the
    /// server saying "not logged in" — because one generic "failed" makes the user try all three fixes in a row.
    /// </summary>
    [RelayCommand]
    private async Task SaveQQMusicFavoriteAsync(CancellationToken cancellationToken)
    {
        var plaintext = QQMusicCookieInput.Trim();
        if (plaintext.Length == 0)
        {
            SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.NotConfigured", string.Empty);
            return;
        }

        if (!QQMusicCookiePolicy.Parse(plaintext).HasMusicTicket)
        {
            SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.Invalid", string.Empty);
            return;
        }

        var cipher = QQMusicCookieVault.Save(plaintext);
        if (cipher is null)
        {
            // 加密失败绝不落明文：这条分支的实际触发概率极低（DPAPI 系统级故障），但文案要指向可行动的修法。
            // A failed encryption never persists plaintext: this branch should be near-impossible (a system-level DPAPI fault),
            // but the text still has to point at an actionable fix.
            SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.Invalid", string.Empty);
            return;
        }

        SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.Checking", string.Empty);
        SettingsManager.SetQQMusicFavoriteSettings(
            SettingsManager.Current.QQMusicFavorite with { CookieCipher = cipher });

        var verification = await _qqMusicFavorite.VerifyCredentialsAsync(cancellationToken);
        var parsedSaved = QQMusicCookiePolicy.Parse(plaintext);
        SetQQMusicFavoriteStatus(
            verification.Outcome switch
            {
                // 三种结局三种文案：登录有效 / 服务器明确说未登录 / 网络或服务失败——最后一种
                // 不能写成"登录过期"，否则用户会去重贴一张其实还有效的 Cookie。
                // Three outcomes, three texts: signed in / the server explicitly says not signed in / network or service
                // failure — the last one must not read as "expired", or the user re-pastes a cookie that was still valid.
                QQMusicFavoriteOutcome.Success => parsedSaved.IsWeChatLogin
                    ? "Media.QQMusicFavorite.Status.ValidWeChat"
                    : "Media.QQMusicFavorite.Status.Valid",
                QQMusicFavoriteOutcome.NotLoggedIn => "Media.QQMusicFavorite.Status.Expired",
                _ => "Media.QQMusicFavorite.Status.NetworkError"
            },
            verification.Uin);
        OnPropertyChanged(nameof(HasQQMusicCredential));
    }

    private void SetQQMusicFavoriteStatus(string key, string uin)
    {
        _qqMusicFavoriteStatusKey = key;
        _qqMusicFavoriteUin = uin;
        OnPropertyChanged(nameof(QQMusicFavoriteStatusText));
    }

    private void SetNetEaseFavoriteStatus(string key, string identity)
    {
        _netEaseFavoriteStatusKey = key;
        _netEaseFavoriteIdentity = identity;
        OnPropertyChanged(nameof(NetEaseFavoriteStatusText));
    }

    /// <summary>保存扫码取得的 QQ / 微信凭据并刷新收藏状态。 / Saves credentials from a completed QQ or WeChat QR login and refreshes the favorite state.</summary>
    internal void SaveQQMusicQrLogin(QQMusicQrPollResult result)
    {
        if (string.IsNullOrEmpty(result.RawCookie))
            return;

        var cipher = QQMusicCookieVault.Save(result.RawCookie);
        if (cipher is null)
            return;

        var parsed = QQMusicCookiePolicy.Parse(result.RawCookie);
        SettingsManager.SetQQMusicFavoriteSettings(
            SettingsManager.Current.QQMusicFavorite with { CookieCipher = cipher });
        _qqMusicCookieInput = result.RawCookie;
        OnPropertyChanged(nameof(QQMusicCookieInput));
        OnPropertyChanged(nameof(HasQQMusicCredential));
        var displayId = !string.IsNullOrWhiteSpace(result.NickName) ? result.NickName : result.Uin;
        SetQQMusicFavoriteStatus(
            parsed.IsWeChatLogin ? "Media.QQMusicFavorite.Status.ValidWeChat" : "Media.QQMusicFavorite.Status.Valid",
            displayId);
        _qqMusicFavorite.ResetAndRefresh();
    }

    /// <summary>清除已保存的 QQ 音乐账号凭据。/ Clears the stored QQ Music account credential.</summary>
    [RelayCommand]
    private void SignOutQQMusic()
    {
        SettingsManager.SetQQMusicFavoriteSettings(
            SettingsManager.Current.QQMusicFavorite with { CookieCipher = null });
        _qqMusicCookieInput = string.Empty;
        OnPropertyChanged(nameof(QQMusicCookieInput));
        OnPropertyChanged(nameof(HasQQMusicCredential));
        SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.NotConfigured", string.Empty);
        _qqMusicFavorite.ResetAndRefresh();
    }

    /// <summary>保存扫码取得的网易云云端凭据并刷新红心状态。/ Saves credentials from a completed NetEase QR login and refreshes the favorite state.</summary>
    internal void SaveNetEaseQrLogin(QQMusicQrPollResult result)
    {
        if (string.IsNullOrEmpty(result.RawCookie))
            return;

        var cipher = NetEaseCookieVault.Save(result.RawCookie);
        if (cipher is null)
            return;

        SettingsManager.SetNetEaseFavoriteSettings(
            SettingsManager.Current.NetEaseFavorite with { CookieCipher = cipher });
        var parsed = NetEaseCookiePolicy.Parse(result.RawCookie);
        var identity = !string.IsNullOrWhiteSpace(result.NickName)
            ? result.NickName
            : (!string.IsNullOrWhiteSpace(parsed.DisplayIdentity) ? parsed.DisplayIdentity : result.Uin);
        OnPropertyChanged(nameof(HasNetEaseCredential));
        SetNetEaseFavoriteStatus("Media.NetEaseFavorite.Status.Valid", identity);
        _qqMusicFavorite.ResetAndRefresh();
    }

    /// <summary>退出网易云云端绑定并回退至免登录客户端模式。/ Unlinks the NetEase cloud account and falls back to client mode.</summary>
    [RelayCommand]
    private void SignOutNetEase()
    {
        SettingsManager.SetNetEaseFavoriteSettings(
            SettingsManager.Current.NetEaseFavorite with { CookieCipher = null });
        OnPropertyChanged(nameof(HasNetEaseCredential));
        SetNetEaseFavoriteStatus("Media.NetEaseFavorite.Status.NotConfigured", string.Empty);
        _qqMusicFavorite.ResetAndRefresh();
    }

    [RelayCommand]
    private void AddDetectedSource(MediaSourceSettingItem? item)
    {
        if (item?.Descriptor is not { CanQuickLaunch: true } descriptor || descriptor.LaunchKind is not { } kind || descriptor.LaunchTarget is null)
        {
            SetStatus("Media.Status.SourceLaunchUnresolved");
            return;
        }
        AddQuickLaunch(new QuickLaunchEntry(Guid.NewGuid().ToString("N"), descriptor.DisplayName, kind, descriptor.LaunchTarget, descriptor.SourceId));
    }

    [RelayCommand]
    private void RemoveQuickLaunch(QuickLaunchEntry? entry)
    {
        if (entry is null) return;
        SaveQuickLaunch(QuickLaunchEntries.Where(candidate => candidate.Id != entry.Id));
    }

    [RelayCommand]
    private void MoveQuickLaunchUp(QuickLaunchEntry? entry) => Move(entry, -1);

    [RelayCommand]
    private void MoveQuickLaunchDown(QuickLaunchEntry? entry) => Move(entry, 1);

    public void AddQuickLaunchFile(string path)
    {
        var extension = Path.GetExtension(path);
        var kind = string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase)
            ? QuickLaunchTargetKind.Executable
            : string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase)
                ? QuickLaunchTargetKind.Shortcut
                : (QuickLaunchTargetKind?)null;
        if (kind is null || !File.Exists(path))
        {
            SetStatus("Media.Status.OnlyExistingFiles");
            return;
        }
        AddQuickLaunch(new QuickLaunchEntry(Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(path), kind.Value, Path.GetFullPath(path)));
    }

    /// <summary>一键放行被来源允许列表拦截的单个播放器并立即刷新会话。/ Allows a single allow-list-filtered player source and refreshes media sessions immediately.</summary>
    [RelayCommand]
    private void AllowDiagnosticSource(RunningPlayerDiagnosticItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.SourceId))
        {
            return;
        }

        _mediaSessions.AllowSourceAndRefresh(item.SourceId);
        RefreshSources();
        RefreshDiagnostics();
        SetStatus("Media.Diagnostic.Status.Refreshed");
    }

    /// <summary>重新连接播放器会话并重新扫描正在运行的本地音乐播放器。/ Reconnects media sessions and re-scans running local music players.</summary>
    [RelayCommand]
    private async Task RefreshMediaDiagnosticsAsync()
    {
        await _mediaSessions.ReconnectAsync();
        RefreshSources();
        RefreshDiagnostics();
        SetStatus("Media.Diagnostic.Status.Refreshed");
    }

    /// <summary>刷新未接入运行中播放器的诊断条目列表。/ Refreshes diagnostic entries for running players without an active session.</summary>
    public void RefreshDiagnostics()
    {
        var diagnostics = _mediaSessions.GetUnconnectedPlayerDiagnostics();
        UnconnectedPlayers.Clear();
        foreach (var diagnostic in diagnostics)
        {
            UnconnectedPlayers.Add(new RunningPlayerDiagnosticItem(diagnostic));
        }

        OnPropertyChanged(nameof(HasUnconnectedPlayers));
        OnPropertyChanged(nameof(IsAllowListEmptyWarningVisible));
    }

    public void ResetExtraFeatures() => SettingsManager.ResetExtraFeatures();

    /// <summary>
    /// 写状态行。参数是文案键而不是拼好的句子，因此语言变化后这一行会自己跟着换语言。
    /// Writes the status line. The argument is a text key rather than a finished sentence, so the line follows a language
    /// change on its own.
    /// </summary>
    /// <param name="key">状态文案的键。/ Key of the status text.</param>
    private void SetStatus(string key)
    {
        _statusKey = key;
        OnPropertyChanged(nameof(StatusText));
    }

    private void AddQuickLaunch(QuickLaunchEntry entry)
    {
        var before = SettingsManager.Current.QuickLaunch.Entries?.Count ?? 0;
        SaveQuickLaunch(QuickLaunchEntries.Append(entry));
        SetStatus((SettingsManager.Current.QuickLaunch.Entries?.Count ?? 0) == before
            ? "Media.Status.AlreadyInQuickLaunch"
            : "Media.Status.AddedToQuickLaunch");
    }

    private void Move(QuickLaunchEntry? entry, int offset)
    {
        if (entry is null) return;
        var items = QuickLaunchEntries.ToList();
        var index = items.FindIndex(candidate => candidate.Id == entry.Id);
        if (index < 0) return;
        var target = index + offset;
        if (target < 0 || target >= items.Count)
        {
            // 以前这里直接返回，按钮看起来像坏了。现在把原因说出来，用户才知道是到底了而不是没生效。
            // This used to return silently and the button read as broken. Saying why tells the user the list
            // end was reached rather than that the click did nothing.
            SetStatus(offset < 0 ? "Media.Status.AlreadyFirst" : "Media.Status.AlreadyLast");
            return;
        }

        (items[index], items[target]) = (items[target], items[index]);
        SaveQuickLaunch(items);
    }

    private void SaveQuickLaunch(IEnumerable<QuickLaunchEntry> entries) =>
        SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings(entries.ToArray()));

    private void UpdateNotification(TrackChangeNotificationSettings settings)
    {
        SettingsManager.SetTrackChangeNotificationSettings(settings);
        OnPropertyChanged(nameof(TrackChangeNotificationEnabled));
        OnPropertyChanged(nameof(ShowTrackChangeNotificationWhenFullscreen));
        OnPropertyChanged(nameof(TrackChangeNotificationDurationSeconds));
        OnPropertyChanged(nameof(TrackChangeNotificationDurationText));
        OnPropertyChanged(nameof(TrackChangeNotificationPosition));
        OnPropertyChanged(nameof(TrackChangeNotificationTargetMode));
        OnPropertyChanged(nameof(TrackChangeNotificationFixedMonitorDeviceId));
        OnPropertyChanged(nameof(CanSelectTrackChangeNotificationMonitor));
    }

    private void OnDiscoveredSourcesChanged(IReadOnlyList<MediaSourceDescriptor> sources)
    {
        RefreshSources();
        RefreshDiagnostics();
    }

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        DispatcherHelper.Run(_dispatcher, () =>
        {
            RefreshAll();
            if (e.ResetScope is SettingsResetScope.ExtraFeatures or SettingsResetScope.All)
            {
                // 重置作用域里凭据已随设置一起清空：编辑框里的旧明文必须跟着走，否则用户会以为
                // "重置了但 Cookie 还在"，而实际请求用的已经是空凭据。
                // Inside a reset scope the credential went with the settings: the old plaintext in the editing box must follow,
                // or the user believes "reset but the cookie is still there" while requests already run on an empty credential.
                _qqMusicCookieInput = string.Empty;
                OnPropertyChanged(nameof(QQMusicCookieInput));
                OnPropertyChanged(nameof(HasQQMusicCredential));
                SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.NotConfigured", string.Empty);
                OnPropertyChanged(nameof(HasNetEaseCredential));
                SetNetEaseFavoriteStatus("Media.NetEaseFavorite.Status.NotConfigured", string.Empty);
            }
        });
    }
    private void OnMonitorsChanged(object? sender, EventArgs e) => RefreshMonitors();

    private void RefreshAll()
    {
        _isRefreshing = true;
        try
        {
            RefreshSources();
            RefreshDiagnostics();
            QuickLaunchEntries.Clear();
            foreach (var entry in SettingsManager.Current.QuickLaunch.Entries ?? []) QuickLaunchEntries.Add(entry);
            RefreshMonitors();
            OnPropertyChanged(nameof(SmtcFilterEnabled));
            OnPropertyChanged(nameof(AutoFollowBrowserMedia));
            OnPropertyChanged(nameof(IsAllowListEmptyWarningVisible));
            OnPropertyChanged(nameof(SpectrumBandCount));
            OnPropertyChanged(nameof(SpectrumBandCountText));
            OnPropertyChanged(nameof(SpectrumRefreshRateHz));
            OnPropertyChanged(nameof(SpectrumSensitivityPercent));
            OnPropertyChanged(nameof(SpectrumStyle));
            OnPropertyChanged(nameof(SpectrumVisible));
            OnPropertyChanged(nameof(QQMusicFavoriteEnabled));
            UpdateNotification(Notification);
        }
        finally { _isRefreshing = false; }
    }

    private void RefreshSources()
    {
        var allowed = SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds ?? [];
        var descriptors = _mediaSessions.CurrentDiscoveredSources.ToDictionary(source => source.SourceId, StringComparer.OrdinalIgnoreCase);
        foreach (var sourceId in allowed)
            descriptors.TryAdd(sourceId, new MediaSourceDescriptor(sourceId, MediaSourceNameFormatter.GetDisplayName(sourceId, sourceId), null, null));

        Sources.Clear();
        foreach (var descriptor in descriptors.Values.OrderBy(value => value.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new MediaSourceSettingItem(descriptor, allowed.Contains(descriptor.SourceId, StringComparer.OrdinalIgnoreCase));
            item.AllowedChanged += OnSourceAllowedChanged;
            Sources.Add(item);
        }
    }

    private void OnSourceAllowedChanged(MediaSourceSettingItem item)
    {
        var allowed = Sources.Where(source => source.IsAllowed).Select(source => source.Descriptor.SourceId).ToArray();
        SettingsManager.SetSmtcSourceFilterSettings(SettingsManager.Current.SmtcSourceFilter with { AllowedSourceIds = allowed });
        OnPropertyChanged(nameof(IsAllowListEmptyWarningVisible));
        RefreshDiagnostics();
    }

    private void RefreshMonitors()
    {
        // 显示器名称带「主显示器」后缀，后缀是一句要看给人看的文案，因此按当前语言取一次；它由显示模式页与本页共用
        // （键在 CommonStrings 里），语言变化后由 OnLanguageChanged 再调用本方法重建。
        // The monitor name carries a "primary" suffix, which is text shown to a person, so it is read in the active
        // language; the suffix is shared with the display-mode page (its key lives in CommonStrings) and a language change
        // calls this method again through OnLanguageChanged.
        MonitorOptions = _displayMonitorService.GetMonitors().Select((monitor, index) => new DisplayMonitorOption(
            monitor.DeviceId,
            $"{index + 1}. {monitor.DeviceName}{(monitor.IsPrimary ? Translations.Get("Common.Monitor.PrimarySuffix") : string.Empty)}",
            monitor.IsPrimary)).ToArray();
        OnPropertyChanged(nameof(MonitorOptions));
    }
}

/// <summary>设置页中的可选媒体来源。 / Selectable media source shown on the settings page.</summary>
public partial class MediaSourceSettingItem : ObservableObject
{
    public MediaSourceDescriptor Descriptor { get; }
    [ObservableProperty] private bool _isAllowed;
    public event Action<MediaSourceSettingItem>? AllowedChanged;

    public MediaSourceSettingItem(MediaSourceDescriptor descriptor, bool isAllowed)
    {
        Descriptor = descriptor;
        _isAllowed = isAllowed;
    }

    partial void OnIsAllowedChanged(bool value) => AllowedChanged?.Invoke(this);
}

/// <summary>设置页中展示的“运行中但未接入”播放器诊断条目。/ Diagnostic row in settings for a running player not currently connected to Melos.</summary>
public sealed class RunningPlayerDiagnosticItem
{
    /// <summary>稳定的播放器标识（如 netease）。/ Stable player identifier (such as netease).</summary>
    public string PlayerId { get; }

    /// <summary>可放行的来源标识。/ Canonical or matched source identifier for allow-list recovery.</summary>
    public string SourceId { get; }

    /// <summary>是否被来源允许列表拦截。/ Whether the player is currently excluded by the source allow-list.</summary>
    public bool IsFilteredByAllowList { get; }

    /// <summary>单源放行按钮文案。/ One-click single-source allow button label.</summary>
    public string AllowButtonText { get; }

    /// <summary>播放器显示名称。/ Player display name.</summary>
    public string DisplayName { get; }

    /// <summary>检测到的进程名。/ Detected process name.</summary>
    public string ProcessName { get; }

    /// <summary>状态摘要文案（如未上报 SMTC、空标题或被允许列表拦截）。/ Status summary text.</summary>
    public string StatusText { get; }

    /// <summary>针对该播放器的排查指南。/ Actionable troubleshooting guide for this player.</summary>
    public string GuideText { get; }

    /// <summary>合并状态与指南的描述文本，供设置行直接绑定。/ Combined status and guide description bound by the settings row.</summary>
    public string FullDescription => $"{StatusText} · {GuideText}";

    /// <summary>由底层诊断记录构建界面展示项。/ Builds the presentation item from an underlying diagnostic record.</summary>
    public RunningPlayerDiagnosticItem(UnconnectedPlayerDiagnostic diagnostic)
    {
        PlayerId = diagnostic.PlayerId;
        SourceId = diagnostic.SourceId;
        IsFilteredByAllowList = diagnostic.State == PlayerDiagnosticState.FilteredByAllowList || diagnostic.IsFilteredByAllowList;
        DisplayName = diagnostic.DisplayName;
        ProcessName = diagnostic.ProcessName;
        AllowButtonText = Translations.Format("Panel.Connect.AllowSingleSource", diagnostic.DisplayName);
        StatusText = Translations.Get(diagnostic.State switch
        {
            PlayerDiagnosticState.FilteredByAllowList => "Media.Diagnostic.Status.Filtered",
            PlayerDiagnosticState.ConnectedEmptyTitle => "Media.Diagnostic.Status.ConnectedEmptyTitle",
            PlayerDiagnosticState.PlayingWithoutSmtc => "Media.Diagnostic.Status.PlayingWithoutSmtc",
            _ => diagnostic.IsFilteredByAllowList
                ? "Media.Diagnostic.Status.Filtered"
                : diagnostic.HasAudioSession
                    ? "Media.Diagnostic.Status.PlayingWithoutSmtc"
                    : "Media.Diagnostic.Status.RunningWithoutSmtc"
        });
        GuideText = Translations.Get(diagnostic.GuideKey);
    }
}
