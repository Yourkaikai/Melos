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
    private bool _updatingMonitors;
    private bool _lastSpectrumVisible;
    private TrackChangeNotificationSettings _lastNotification;
    private string? _statusKey;
    private int _quickLaunchPosition;
    private string? _sourceStatusKey;
    private string? _diagnosticStatusKey;
    private bool _watchingDiagnostics;
    private bool _lastServiceDisabled;
    private (string? SourceId, bool HasTitle) _lastDiagnosticSource;

    /// <summary>QQ 音乐凭据的状态行文案键。/ Text key of the QQ Music credential status line.</summary>
    private string? _qqMusicFavoriteStatusKey;
    private string _qqMusicFavoriteUin = string.Empty;
    private bool _keptQQMusicLogin;

    /// <summary>网易云音乐凭据的状态行文案键。/ Text key of the NetEase Cloud Music credential status line.</summary>
    private string? _netEaseFavoriteStatusKey;
    private string _netEaseFavoriteIdentity = string.Empty;

    public ObservableCollection<MediaSourceSettingItem> Sources { get; } = [];
    internal event Action<MediaSourceSettingItem>? SourceRemoving;
    public ObservableCollection<RunningPlayerDiagnosticItem> UnconnectedPlayers { get; } = [];
    public ObservableCollection<QuickLaunchEntry> QuickLaunchEntries { get; } = [];
    public IReadOnlyList<DisplayMonitorOption> MonitorOptions { get; private set; } = [];

    /// <summary>是否存在运行中但未接入的音乐播放器（控制诊断卡片显隐）。/ Whether any running music player lacks an active media session.</summary>
    public bool HasUnconnectedPlayers => UnconnectedPlayers.Count > 0;

    /// <summary>来源允许列表已启用但尚未允许任何应用时的警示显隐。/ Whether to warn that the allow-list is enabled with zero allowed sources.</summary>
    public bool IsAllowListEmptyWarningVisible =>
        SmtcFilterEnabled && (SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds?.Count ?? 0) == 0;

    public bool HasSuspendedSourceEntries => !AllowOtherMediaSources &&
        SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds?.Any(id => !MediaSourceKindPolicy.IsSupportedMusicSource(id)) == true;

    private bool AllSelectedSourcesSuspended => SmtcFilterEnabled && !AllowOtherMediaSources &&
        SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds is { Count: > 0 } selected &&
        !selected.Any(MediaSourceKindPolicy.IsSupportedMusicSource);

    // The allow-list row already gives both recovery paths when all choices are paused.
    public bool ShowSuspendedSourceHint => HasSuspendedSourceEntries && !AllSelectedSourcesSuspended;

    public bool HasDetectedSources => Sources.Count > 0;

    /// <summary>在允许列表开关旁说明当前可行的操作。/ Shows the available recovery steps beside the allow-list switch.</summary>
    public string SourceFilterDescription
    {
        get
        {
            bool empty = IsAllowListEmptyWarningVisible;
            if (!empty && !AllSelectedSourcesSuspended)
                return Translations.Get("Media.SourceFilter.Description");

            // Discovery can lag behind a change to the browser switch.
            bool canSelect = Sources.Any(item => item.IsDetected &&
                !MediaSourceKindPolicy.IsBlockedSource(item.Descriptor.SourceId, AllowOtherMediaSources));
            if (empty)
                return Translations.Get(canSelect ? "Media.SourceFilter.EmptyWarning" : "Media.SourceFilter.NoSources");

            return Translations.Get(canSelect
                ? "Media.SourceFilter.AllSuspended"
                : "Media.SourceFilter.AllSuspendedNoPlayer");
        }
    }

    // 已选择不等于可接管，浏览器等仍受「其他播放器」约束。/ Selected sources are still subject to the other-player policy.
    public string SourceListSummary
    {
        get
        {
            if (Sources.Count == 0) return Translations.Get("Media.SourceList.Description");
            int saved = Sources.Count(item => !item.IsDetected);
            int detected = Sources.Count - saved;
            if (saved == 1 && detected == 0 && Sources[0].Descriptor.DisplayName is { Length: > 0 and <= 24 } name &&
                !name.Any(char.IsControl))
            {
                if (HasSuspendedSourceEntries)
                    return Translations.Format("Media.SourceList.PausedName", name);
                if (AllowOtherMediaSources && MediaSourceKindPolicy.IsBrowser(Sources[0].Descriptor.SourceId))
                    return Translations.Format(AutoFollowBrowserWhenIdle && MediaSourceKindPolicy.CanFollowBrowser(Sources[0].Descriptor.SourceId)
                        ? "Media.SourceList.AutoName" : "Media.SourceList.ManualName", name);
            }
            if (AllSelectedSourcesSuspended)
                return Translations.Format("Media.SourceList.PausedCount", Sources.Count(item => item.IsAllowed), detected);
            if (detected == 0)
                return Translations.Format("Media.SourceList.SavedOnly", saved);
            if (saved != 0)
                return SmtcFilterEnabled
                    ? Translations.Format("Media.SourceList.MixedSelected", detected, saved, Sources.Count(item => item.IsAllowed))
                    : Translations.Format("Media.SourceList.Mixed", detected, saved);
            return SmtcFilterEnabled
                ? Translations.Format("Media.SourceList.Selected", Sources.Count(item => item.IsAllowed), detected)
                : Translations.Format("Media.SourceList.Available", detected);
        }
    }

    public string AccountsSummary => QQMusicFavoriteEnabled && CanRemoveQQMusic && !HasQQMusicCredential
        ? Translations.Get(CanRemoveNetEase && !HasNetEaseCredential ? "Media.Accounts.ReadBoth" : "Media.Accounts.ReadQQ")
        : QQMusicFavoriteEnabled && CanRemoveNetEase && !HasNetEaseCredential
        ? Translations.Get("Media.Accounts.ReadNetEase")
        : Translations.Get(!QQMusicFavoriteEnabled
        ? "Media.Accounts.Off"
        : (HasQQMusicCredential, HasNetEaseCredential) switch
        {
            (true, true) => "Media.Accounts.Both",
            (true, false) => "Media.Accounts.QQ",
            (false, true) => "Media.Accounts.NetEase",
            _ => "Media.Accounts.SignIn",
        });

    public string QuickLaunchSummary => QuickLaunchEntries.Count == 0
        ? Translations.Get("Media.QuickLaunch.Empty")
        : Translations.Format("Media.QuickLaunch.Summary", QuickLaunchEntryCountText);

    public string SpectrumSummary => SpectrumVisible
        ? Translations.Format("Media.Spectrum.Summary", Translations.Get($"Media.Spectrum.Style.{SpectrumStyle}"), SpectrumRefreshRateHz)
        : Translations.Get(VoiceprintEnabled ? "Media.Spectrum.Voiceprint.Title" : "Media.RestComponents.Description");

    public bool VoiceprintEnabled
    {
        get => SettingsManager.Current.SpectrumComponent.VoiceprintEnabled;
        set => SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { VoiceprintEnabled = value });
    }

    public string QuickLaunchEntryCountText => Translations.Format(
        QuickLaunchEntries.Count == 1 ? "Media.QuickLaunch.EntryCount.One" : "Media.QuickLaunch.EntryCount", QuickLaunchEntries.Count);

    /// <summary>托盘和右键菜单的显示上限。/ Number of launchers shown in tray and context menus.</summary>
    public string QuickLaunchEntriesDescription =>
        Translations.Format("Media.QuickLaunch.Entries.Description", QuickOpenMenuPolicy.MaximumItems);

    /// <summary>快速启动列表内的操作反馈。/ Feedback for edits in the quick launch list.</summary>
    public string StatusText => _statusKey is null ? string.Empty :
        Translations.Format(_statusKey, _quickLaunchPosition, QuickLaunchEntries.Count);

    /// <summary>在媒体来源中添加启动项的反馈。/ Feedback when adding a launcher from media sources.</summary>
    public string SourceStatusText => _sourceStatusKey is null ? string.Empty : Translations.Get(_sourceStatusKey);

    /// <summary>重新检测与放行播放器的反馈。/ Feedback for reconnecting or allowing a player.</summary>
    public string DiagnosticStatusText
    {
        get
        {
            if (_mediaSessions.SystemMediaServiceDisabled && _diagnosticStatusKey != "Panel.Connect.Status.Reconnecting")
                return $"{Translations.Get("Panel.Connect.ServiceDisabled")}\n{Translations.Get("Media.Diagnostic.ServiceDisabled")}";
            if (_diagnosticStatusKey is null) return string.Empty;
            if (_diagnosticStatusKey == "Media.Diagnostic.Status.Refreshed")
            {
                if (_mediaSessions.CurrentSnapshot is { IsConnected: true } current &&
                    !string.IsNullOrWhiteSpace(current.Title) && !string.IsNullOrWhiteSpace(current.SourceName))
                    return Translations.Format("Media.Diagnostic.Status.Receiving", current.SourceName);
                if (HasUnconnectedPlayers) return Translations.Get("Media.Diagnostic.Status.NeedsAttention");
            }
            return Translations.Get(_diagnosticStatusKey);
        }
    }

    /// <summary>QQ 音乐凭据的状态行；键为空时无字。/ The QQ Music credential status line; empty when no key is set.</summary>
    public string QQMusicFavoriteStatusText
    {
        get
        {
            if (_qqMusicFavoriteStatusKey is null) return string.Empty;
            var status = _qqMusicFavoriteStatusKey.StartsWith("Media.QQMusicFavorite.Status.Valid", StringComparison.Ordinal)
                ? Translations.Format(_qqMusicFavoriteStatusKey, _qqMusicFavoriteUin)
                : Translations.Get(_qqMusicFavoriteStatusKey);
            return _keptQQMusicLogin ? Translations.Format("Media.QQMusicFavorite.Status.Kept", status) : status;
        }
    }

    /// <summary>当前是否已保存 QQ 音乐凭据（控制退出按钮显隐）。/ Whether a QQ Music credential is stored (controls sign-out button visibility).</summary>
    public bool CanRemoveQQMusic => !string.IsNullOrWhiteSpace(SettingsManager.Current.QQMusicFavorite.CookieCipher);
    public bool CanRemoveNetEase => !string.IsNullOrWhiteSpace(SettingsManager.Current.NetEaseFavorite.CookieCipher);

    public bool HasQQMusicCredential => ReadableQQMusicCredential(SettingsManager.Current.QQMusicFavorite.CookieCipher);

    internal static bool ReadableQQMusicCredential(string? value) => QQMusicCookieVault.Load(value) is not null;

    /// <summary>网易云音乐云端凭据状态行。/ Status line for the NetEase Cloud Music account credential.</summary>
    public string NetEaseFavoriteStatusText => _netEaseFavoriteStatusKey is null
        ? string.Empty
        : _netEaseFavoriteStatusKey == "Media.NetEaseFavorite.Status.Valid"
            ? Translations.Format(_netEaseFavoriteStatusKey, _netEaseFavoriteIdentity)
            : Translations.Get(_netEaseFavoriteStatusKey);

    /// <summary>当前是否已保存网易云云端凭据（控制退出按钮显隐）。/ Whether a NetEase cloud credential is stored (controls sign-out button visibility).</summary>
    public bool HasNetEaseCredential => ReadableNetEaseCredential(SettingsManager.Current.NetEaseFavorite.CookieCipher);

    internal static bool ReadableNetEaseCredential(string? value) => NetEaseCookieVault.Load(value) is not null;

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
        ShowSavedQQMusicCredential();
        ShowSavedNetEaseCredential();
        _mediaSessions.DiscoveredSourcesChanged += OnDiscoveredSourcesChanged;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        _displayMonitorService.MonitorsChanged += OnMonitorsChanged;

        // 本页是单例，订阅与进程同寿命，不需要在关闭时取消。
        // This page is a singleton, so the subscription lives as long as the process and needs no unsubscription.
        _localization.LanguageChanged += OnLanguageChanged;

        // 条目数显示在行内，增删后读数必须重算；绑定落在这个属性上而不是 Count 上，因为单位词属于文案。
        // The entry count is shown in a row and has to be recomputed when entries are added or removed; the binding targets
        // this property rather than Count because the unit word is text.
        QuickLaunchEntries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(QuickLaunchEntryCountText));
            OnPropertyChanged(nameof(QuickLaunchSummary));
        };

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
        RefreshSourceSettings();
        foreach (var source in Sources) source.RefreshLabels();
        OnPropertyChanged(string.Empty);
    }

    public bool SmtcFilterEnabled
    {
        get => SettingsManager.Current.SmtcSourceFilter.Enabled;
        set
        {
            if (_isRefreshing || value == SmtcFilterEnabled) return;
            SettingsManager.SetSmtcSourceFilterSettings(SettingsManager.Current.SmtcSourceFilter with { Enabled = value });
        }
    }

    /// <summary>
    /// 是否允许手动选择或放行浏览器网页及未列举的其他播放器（默认关闭，仅接收支持的音乐软件、专用音乐应用与已核验的 YouTube Music 网页）。
    /// Whether to allow selecting or allow-listing generic browser tabs and other unlisted players (off by default to prevent web videos from cluttering or hijacking the bar).
    /// </summary>
    public bool AllowOtherMediaSources
    {
        get => SettingsManager.Current.SmtcSourceFilter.AllowOtherMediaSources;
        set
        {
            if (_isRefreshing || value == AllowOtherMediaSources) return;
            SettingsManager.SetSmtcSourceFilterSettings(SettingsManager.Current.SmtcSourceFilter with { AllowOtherMediaSources = value });
        }
    }

    public string IdleBrowserDescription => Translations.Get(AllowOtherMediaSources
        ? "Media.IdleBrowser.Description" : "Media.IdleBrowser.Off");

    public bool AutoFollowBrowserWhenIdle
    {
        get => SettingsManager.Current.SmtcSourceFilter.CanAutoFollowBrowser;
        set
        {
            if (_isRefreshing || !AllowOtherMediaSources || value == AutoFollowBrowserWhenIdle) return;
            SettingsManager.SetSmtcSourceFilterSettings(SettingsManager.Current.SmtcSourceFilter with { AutoFollowBrowserWhenIdle = value });
        }
    }

    public int SpectrumBandCount
    {
        get => SettingsManager.Current.SpectrumComponent.BandCount;
        set => SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { BandCount = value });
    }

    /// <summary>柱数滑杆旁的读数。/ The reading next to the bar-count slider.</summary>
    public string SpectrumBandCountText => Translations.Format("Media.Spectrum.BandCount.Value", SpectrumBandCount);

    public bool CustomTaskbarSpectrumSize
    {
        get => SettingsManager.Current.SpectrumComponent.CustomTaskbarSize;
        set => SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { CustomTaskbarSize = value });
    }

    public int SpectrumBarGapDip
    {
        get => SettingsManager.Current.SpectrumComponent.BarGapDip;
        set => SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { BarGapDip = value });
    }

    public int SpectrumRefreshRateHz
    {
        get => SettingsManager.Current.SpectrumComponent.RefreshRateHz;
        set => SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { RefreshRateHz = value });
    }

    public int SpectrumSensitivityPercent
    {
        get => SettingsManager.Current.SpectrumComponent.SensitivityPercent;
        set => SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { SensitivityPercent = value });
    }

    /// <summary>
    /// 频谱呈现样式。柱数决定频谱占用宽度，样式只决定这些宽度怎么画，因此两者互不影响。
    /// Spectrum presentation style. The bar count decides the width the spectrum occupies and the style only decides how that
    /// width is painted, so neither interferes with the other.
    /// </summary>
    public SpectrumStyle SpectrumStyle
    {
        get => SettingsManager.Current.SpectrumComponent.Style;
        set => SettingsManager.SetSpectrumComponentSettings(SettingsManager.Current.SpectrumComponent with { Style = value });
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
        }
    }

    public bool TrackChangeNotificationEnabled { get => Notification.Enabled; set => UpdateNotification(Notification with { Enabled = value }); }
    public bool ShowTrackChangeNotificationWhenFullscreen { get => Notification.ShowWhenFullscreen; set => UpdateNotification(Notification with { ShowWhenFullscreen = value }); }
    public int TrackChangeNotificationDurationSeconds { get => Notification.DurationMilliseconds / 1000; set => UpdateNotification(Notification with { DurationMilliseconds = value * 1000 }); }

    /// <summary>停留时间滑杆旁的读数，带单位。/ The reading next to the duration slider, with its unit.</summary>
    public string TrackChangeNotificationDurationText => Translations.Format("Media.Notification.Duration.Value", TrackChangeNotificationDurationSeconds);

    public TrackChangeNotificationPosition TrackChangeNotificationPosition { get => Notification.Position; set => UpdateNotification(Notification with { Position = value }); }
    public NotificationTargetMode TrackChangeNotificationTargetMode { get => Notification.TargetMode; set => UpdateNotification(Notification with { TargetMode = value }); }
    /// <summary>保留暂离的显示器，拒绝列表重绑时的空选择。 / Retain the preferred screen across list changes and disconnections.</summary>
    public DisplayMonitorOption? SelectedNotificationMonitor
    {
        get
        {
            if (_updatingMonitors) return null;
            if (Notification.FixedMonitorDeviceId is { } id)
                return MonitorOptions.FirstOrDefault(option => string.Equals(option.DeviceId, id, StringComparison.OrdinalIgnoreCase));
            return MonitorOptions.FirstOrDefault(option => option.IsPrimary) ?? MonitorOptions.FirstOrDefault();
        }
        set
        {
            if (_updatingMonitors || value is not { IsAvailable: true } || !MonitorOptions.Contains(value))
                return;
            UpdateNotification(Notification with { FixedMonitorDeviceId = value.DeviceId });
        }
    }

    public bool CanSelectTrackChangeNotificationMonitor => TrackChangeNotificationTargetMode == NotificationTargetMode.Fixed;

    /// <summary>暂时回退到主屏时保留用户选择。 / Explain temporary primary-screen fallback while keeping the saved choice.</summary>
    public string NotificationMonitorHint => CanSelectTrackChangeNotificationMonitor && MonitorOptions.Any(option => !option.IsAvailable)
        ? Translations.Get("DisplayModes.Monitor.Fallback") : string.Empty;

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
        }
    }

    // 输入只交给本次校验。空白时复验已存账号，不需要把它解密后填回输入框。
    // Hand a draft directly to verification. An empty submission rechecks the saved account without displaying it.
    [RelayCommand]
    private Task SaveQQMusicFavoriteAsync(string? input, CancellationToken cancellationToken)
    {
        var draft = input?.Trim() ?? string.Empty;
        bool recheck = draft.Length == 0;
        bool replacing = !recheck && HasQQMusicCredential;
        if (recheck && !HasQQMusicCredential)
        {
            SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.Empty");
            return Task.CompletedTask;
        }

        string? successKey = null;
        if (!recheck)
        {
            var candidate = QQMusicCookiePolicy.Parse(draft);
            if (!candidate.HasMusicTicket)
            {
                SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.Invalid", kept: replacing);
                return Task.CompletedTask;
            }
            successKey = candidate.IsWeChatLogin ? "Media.QQMusicFavorite.Status.ValidWeChat" : "Media.QQMusicFavorite.Status.Valid";
        }

        SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.Checking");
        var verification = recheck
            ? _qqMusicFavorite.VerifyCredentialsAsync(cancellationToken)
            : _qqMusicFavorite.VerifyAndSaveAsync(draft, cancellationToken);
        return FinishQQMusicVerificationAsync(verification, successKey, replacing, cancellationToken);
    }

    private async Task FinishQQMusicVerificationAsync(Task<QQMusicFavoriteVerification> verification,
        string? successKey, bool replacing, CancellationToken cancellationToken)
    {
        QQMusicFavoriteVerification result;
        try
        {
            result = await verification;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLogService.Current?.Info("QQMusicLike", $"登录验证未完成 / login check incomplete: {ex.GetType().Name}");
            result = new QQMusicFavoriteVerification(QQMusicFavoriteOutcome.Failed, string.Empty);
        }
        if (cancellationToken.IsCancellationRequested) return;

        var status = result.Outcome switch
        {
            QQMusicFavoriteOutcome.Success when successKey is null || string.IsNullOrWhiteSpace(result.Uin)
                => "Media.QQMusicFavorite.Status.Verified",
            QQMusicFavoriteOutcome.Success => successKey,
            QQMusicFavoriteOutcome.NotLoggedIn when replacing => "Media.QQMusicFavorite.Status.ExpiredDraft",
            QQMusicFavoriteOutcome.NotLoggedIn => "Media.QQMusicFavorite.Status.Expired",
            _ when successKey is null => "Media.QQMusicFavorite.Status.RecheckFailed",
            _ => "Media.QQMusicFavorite.Status.NetworkError"
        };
        SetQQMusicFavoriteStatus(status, result.Uin, replacing && result.Outcome != QQMusicFavoriteOutcome.Success);
        OnPropertyChanged(nameof(CanRemoveQQMusic));
        OnPropertyChanged(nameof(HasQQMusicCredential));
    }

    private void SetQQMusicFavoriteStatus(string key, string uin = "", bool kept = false)
    {
        _qqMusicFavoriteStatusKey = key;
        _qqMusicFavoriteUin = uin;
        _keptQQMusicLogin = kept;
        OnPropertyChanged(nameof(QQMusicFavoriteStatusText));
    }

    private void SetNetEaseFavoriteStatus(string key, string identity)
    {
        _netEaseFavoriteStatusKey = key;
        _netEaseFavoriteIdentity = identity;
        OnPropertyChanged(nameof(NetEaseFavoriteStatusText));
    }

    internal void CancelQQMusicVerification()
    {
        SaveQQMusicFavoriteCommand.Cancel();
        if (_qqMusicFavoriteStatusKey == "Media.QQMusicFavorite.Status.Checking")
            ShowSavedQQMusicCredential();
    }

    private void ShowSavedQQMusicCredential()
    {
        OnPropertyChanged(nameof(CanRemoveQQMusic));
        OnPropertyChanged(nameof(HasQQMusicCredential));
        SetQQMusicFavoriteStatus(HasQQMusicCredential ? "Media.QQMusicFavorite.Status.Saved" :
            SettingsManager.Current.QQMusicFavorite.CookieCipher is null ? "Media.QQMusicFavorite.Status.NotConfigured" :
            "Media.Login.Unreadable");
    }

    private void ShowSavedNetEaseCredential()
    {
        var saved = NetEaseCookieVault.Load(SettingsManager.Current.NetEaseFavorite.CookieCipher);
        OnPropertyChanged(nameof(CanRemoveNetEase));
        OnPropertyChanged(nameof(HasNetEaseCredential));
        SetNetEaseFavoriteStatus(
            saved is not null ? "Media.NetEaseFavorite.Status.Valid" :
                SettingsManager.Current.NetEaseFavorite.CookieCipher is null ? "Media.NetEaseFavorite.Status.NotConfigured" :
                "Media.Login.Unreadable",
            saved?.DisplayIdentity ?? string.Empty);
    }

    /// <summary>保存扫码取得的 QQ / 微信凭据并刷新收藏状态。 / Saves credentials from a completed QQ or WeChat QR login and refreshes the favorite state.</summary>
    internal void SaveQQMusicQrLogin(QQMusicQrPollResult result)
    {
        if (string.IsNullOrEmpty(result.RawCookie))
            return;

        var cipher = QQMusicCookieVault.Save(result.RawCookie);
        if (cipher is null)
        {
            SetQQMusicFavoriteStatus("Media.Login.SaveFailed", kept: HasQQMusicCredential);
            return;
        }

        var parsed = QQMusicCookiePolicy.Parse(result.RawCookie);
        CancelQQMusicVerification();
        SettingsManager.SetQQMusicFavoriteSettings(
            SettingsManager.Current.QQMusicFavorite with { CookieCipher = cipher });
        OnPropertyChanged(nameof(CanRemoveQQMusic));
        OnPropertyChanged(nameof(HasQQMusicCredential));
        var displayId = !string.IsNullOrWhiteSpace(result.NickName) ? result.NickName : result.Uin;
        SetQQMusicFavoriteStatus(
            parsed.IsWeChatLogin ? "Media.QQMusicFavorite.Status.ValidWeChat" : "Media.QQMusicFavorite.Status.Valid",
            displayId);
    }

    /// <summary>清除已保存的 QQ 音乐账号凭据。/ Clears the stored QQ Music account credential.</summary>
    [RelayCommand]
    private void SignOutQQMusic()
    {
        CancelQQMusicVerification();
        SettingsManager.SetQQMusicFavoriteSettings(
            SettingsManager.Current.QQMusicFavorite with { CookieCipher = null });
        OnPropertyChanged(nameof(CanRemoveQQMusic));
        OnPropertyChanged(nameof(HasQQMusicCredential));
        SetQQMusicFavoriteStatus("Media.QQMusicFavorite.Status.NotConfigured", string.Empty);
    }

    /// <summary>保存扫码取得的网易云云端凭据并刷新红心状态。/ Saves credentials from a completed NetEase QR login and refreshes the favorite state.</summary>
    internal void SaveNetEaseQrLogin(QQMusicQrPollResult result)
    {
        if (string.IsNullOrEmpty(result.RawCookie))
            return;

        var cipher = NetEaseCookieVault.Save(result.RawCookie);
        if (cipher is null)
        {
            SetNetEaseFavoriteStatus("Media.Login.SaveFailed", string.Empty);
            return;
        }

        SettingsManager.SetNetEaseFavoriteSettings(
            SettingsManager.Current.NetEaseFavorite with { CookieCipher = cipher });
        var parsed = NetEaseCookiePolicy.Parse(result.RawCookie);
        var identity = !string.IsNullOrWhiteSpace(result.NickName)
            ? result.NickName
            : (!string.IsNullOrWhiteSpace(parsed.DisplayIdentity) ? parsed.DisplayIdentity : result.Uin);
        OnPropertyChanged(nameof(CanRemoveNetEase));
        OnPropertyChanged(nameof(HasNetEaseCredential));
        SetNetEaseFavoriteStatus("Media.NetEaseFavorite.Status.Valid", identity);
    }

    /// <summary>退出网易云云端绑定并回退至免登录客户端模式。/ Unlinks the NetEase cloud account and falls back to client mode.</summary>
    [RelayCommand]
    private void SignOutNetEase()
    {
        SettingsManager.SetNetEaseFavoriteSettings(
            SettingsManager.Current.NetEaseFavorite with { CookieCipher = null });
        OnPropertyChanged(nameof(CanRemoveNetEase));
        OnPropertyChanged(nameof(HasNetEaseCredential));
        SetNetEaseFavoriteStatus("Media.NetEaseFavorite.Status.NotConfigured", string.Empty);
    }

    [RelayCommand]
    private void AddDetectedSource(MediaSourceSettingItem? item)
    {
        foreach (var source in Sources)
            source.IsQuickLaunchFeedbackTarget = ReferenceEquals(source, item);
        if (item?.Descriptor is not { CanQuickLaunch: true } descriptor || descriptor.LaunchKind is not { } kind || descriptor.LaunchTarget is null)
        {
            SetSourceStatus("Media.Status.SourceLaunchUnresolved");
            return;
        }
        var entry = new QuickLaunchEntry(Guid.NewGuid().ToString("N"), descriptor.DisplayName, kind, descriptor.LaunchTarget, descriptor.SourceId);
        SetSourceStatus(AddQuickLaunch(entry));
    }

    // 首次载入兼容规范化前的值对象。重建后只接受当前绑定行，避免同值旧行复活。
    // Accept pre-normalization values until a row is retired. Thereafter use bound row identity.
    private bool _requireBoundQuickLaunchRow;
    private int _queuedQuickLaunchChange;

    private bool HasPendingExternalQuickLaunchChange() =>
        Volatile.Read(ref _queuedQuickLaunchChange) != 0 ||
        !QuickLaunchEntries.SequenceEqual(SettingsManager.Current.QuickLaunch.Entries ?? []);

    private int QuickLaunchRowIndex(QuickLaunchEntry? entry, bool refresh = false)
    {
        if (entry is null) return -1;
        if (HasPendingExternalQuickLaunchChange())
        {
            if (refresh) RefreshQuickLaunch();
            return -1;
        }

        int index = QuickLaunchEntries.IndexOf(entry);
        if (index >= 0 && _requireBoundQuickLaunchRow && !ReferenceEquals(QuickLaunchEntries[index], entry))
            return -1;
        return index;
    }

    private bool CanRemoveQuickLaunch(QuickLaunchEntry? entry) => QuickLaunchRowIndex(entry) >= 0;

    private bool CanMoveQuickLaunchUp(QuickLaunchEntry? entry) => QuickLaunchRowIndex(entry) > 0;

    private bool CanMoveQuickLaunchDown(QuickLaunchEntry? entry)
    {
        int index = QuickLaunchRowIndex(entry);
        return index >= 0 && index + 1 < QuickLaunchEntries.Count;
    }

    [RelayCommand(CanExecute = nameof(CanRemoveQuickLaunch))]
    private void RemoveQuickLaunch(QuickLaunchEntry? entry)
    {
        int index = QuickLaunchRowIndex(entry, refresh: true);
        if (index < 0) return;
        _requireBoundQuickLaunchRow = true;
        QuickLaunchEntries.RemoveAt(index);
        SaveQuickLaunch();
        SetStatus("Media.Status.RemovedFromQuickLaunch");
    }

    [RelayCommand(CanExecute = nameof(CanMoveQuickLaunchUp))]
    private void MoveQuickLaunchUp(QuickLaunchEntry? entry) => Move(entry, -1);

    [RelayCommand(CanExecute = nameof(CanMoveQuickLaunchDown))]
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
        var entry = new QuickLaunchEntry(Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(path), kind.Value, Path.GetFullPath(path),
            kind == QuickLaunchTargetKind.Shortcut ? ConnectionLaunchPolicy.ShortcutSource(path) : null);
        SetStatus(AddQuickLaunch(entry));
    }

    /// <summary>一键放行被来源允许列表拦截的单个播放器并立即刷新会话。/ Allows a single allow-list-filtered player source and refreshes media sessions immediately.</summary>
    [RelayCommand]
    private async Task AllowDiagnosticSourceAsync(RunningPlayerDiagnosticItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.SourceId))
        {
            return;
        }

        SetDiagnosticStatus("Panel.Connect.Status.Reconnecting");
        await _mediaSessions.AllowSourceAndRefreshAsync(item.SourceId);
        RefreshSourceSettings();
        SetDiagnosticStatus("Media.Diagnostic.Status.Refreshed");
    }

    /// <summary>重新连接播放器会话并重新扫描正在运行的本地音乐播放器。/ Reconnects media sessions and re-scans running local music players.</summary>
    [RelayCommand]
    private async Task RefreshMediaDiagnosticsAsync()
    {
        SetDiagnosticStatus("Panel.Connect.Status.Reconnecting");
        await _mediaSessions.ReconnectAsync();
        RefreshSourceSettings();
        SetDiagnosticStatus("Media.Diagnostic.Status.Refreshed");
    }

    internal void WatchDiagnostics(bool visible)
    {
        if (_watchingDiagnostics == visible) return;
        _watchingDiagnostics = visible;
        if (visible)
        {
            _mediaSessions.SnapshotChanged += OnDiagnosticSnapshotChanged;
            _mediaSessions.SystemMediaAvailabilityChanged += UpdateSystemMediaStatus;
            UpdateSystemMediaStatus();
        }
        else
        {
            _mediaSessions.SnapshotChanged -= OnDiagnosticSnapshotChanged;
            _mediaSessions.SystemMediaAvailabilityChanged -= UpdateSystemMediaStatus;
        }
    }

    private void UpdateSystemMediaStatus()
    {
        if (_lastServiceDisabled == _mediaSessions.SystemMediaServiceDisabled) return;
        _lastServiceDisabled = _mediaSessions.SystemMediaServiceDisabled;
        OnPropertyChanged(nameof(DiagnosticStatusText));
    }

    // A track change or timeline tick alone does not warrant a process and audio scan.
    private (string? SourceId, bool HasTitle) DiagnosticSource =>
        _mediaSessions.CurrentSnapshot is { IsConnected: true } current
            ? (current.SourceId, !string.IsNullOrWhiteSpace(current.Title))
            : default;

    private void OnDiagnosticSnapshotChanged(object? sender, MediaSnapshot snapshot) =>
        DispatcherHelper.Run(_dispatcher, () =>
        {
            if (_watchingDiagnostics && _lastDiagnosticSource != DiagnosticSource) RefreshDiagnostics();
        });

    /// <summary>刷新未接入运行中播放器的诊断条目列表。/ Refreshes diagnostic entries for running players without an active session.</summary>
    public void RefreshDiagnostics()
    {
        _lastDiagnosticSource = DiagnosticSource;
        var diagnostics = _mediaSessions.GetUnconnectedPlayerDiagnostics(RefreshDiagnostics);
        UnconnectedPlayers.Clear();
        foreach (var diagnostic in diagnostics)
        {
            UnconnectedPlayers.Add(new RunningPlayerDiagnosticItem(diagnostic));
        }

        OnPropertyChanged(nameof(HasUnconnectedPlayers));
        if (_diagnosticStatusKey == "Media.Diagnostic.Status.Refreshed") OnPropertyChanged(nameof(DiagnosticStatusText));
        OnPropertyChanged(nameof(IsAllowListEmptyWarningVisible));
    }

    public void ResetExtraFeatures() => SettingsManager.ResetExtraFeatures();

    /// <summary>
    /// 写状态行。参数是文案键而不是拼好的句子，因此语言变化后这一行会自己跟着换语言。
    /// Writes the status line. The argument is a text key rather than a finished sentence, so the line follows a language
    /// change on its own.
    /// </summary>
    /// <param name="key">状态文案的键。/ Key of the status text.</param>
    /// <param name="position">移动后的序号，从 1 开始。/ One-based position after a move.</param>
    private void SetStatus(string? key, int position = 0)
    {
        _statusKey = key;
        _quickLaunchPosition = position;
        OnPropertyChanged(nameof(StatusText));
    }

    private void SetSourceStatus(string? key)
    {
        _sourceStatusKey = key;
        OnPropertyChanged(nameof(SourceStatusText));
    }

    private void SetDiagnosticStatus(string? key)
    {
        _diagnosticStatusKey = key;
        OnPropertyChanged(nameof(DiagnosticStatusText));
    }

    private string AddQuickLaunch(QuickLaunchEntry entry)
    {
        if (HasPendingExternalQuickLaunchChange())
            RefreshQuickLaunch();

        var normalized = new QuickLaunchSettings([entry]).Normalize().Entries;
        if (normalized is not [var item]) return "Media.Status.SourceLaunchUnresolved";
        if (QuickLaunchEntries.Any(existing => existing.Kind == item.Kind &&
            string.Equals(existing.Target, item.Target, StringComparison.OrdinalIgnoreCase)))
            return "Media.Status.AlreadyInQuickLaunch";

        QuickLaunchEntries.Add(item);
        SaveQuickLaunch();
        return "Media.Status.AddedToQuickLaunch";
    }

    private void Move(QuickLaunchEntry? entry, int offset)
    {
        int index = QuickLaunchRowIndex(entry, refresh: true);
        if (index < 0) return;
        var target = index + offset;
        if (target < 0 || target >= QuickLaunchEntries.Count)
        {
            SetStatus(offset < 0 ? "Media.Status.AlreadyFirst" : "Media.Status.AlreadyLast");
            return;
        }

        QuickLaunchEntries.Move(index, target);
        SaveQuickLaunch();
        SetStatus("Media.Status.QuickLaunchMoved", target + 1);
    }

    private void SaveQuickLaunch()
    {
        // 原地修改可保留未编辑行的焦点和容器。/ In-place changes preserve unaffected rows and their focus.
        SettingsManager.SetQuickLaunchSettings(new QuickLaunchSettings(QuickLaunchEntries.ToArray()));
        RefreshQuickLaunchActions();
    }

    private void RefreshQuickLaunchActions()
    {
        SetStatus(null);
        SetSourceStatus(null);
        MoveQuickLaunchUpCommand.NotifyCanExecuteChanged();
        MoveQuickLaunchDownCommand.NotifyCanExecuteChanged();
        RemoveQuickLaunchCommand.NotifyCanExecuteChanged();
    }

    private static void UpdateNotification(TrackChangeNotificationSettings settings) =>
        SettingsManager.SetTrackChangeNotificationSettings(settings);

    private void RefreshNotification(bool initialize = false)
    {
        var previous = _lastNotification;
        var current = _lastNotification = Notification;
        // The expander follows the master switch. Re-publishing it while editing a detail
        // can collapse the open editor when the user is preparing a disabled notification.
        if (initialize || previous.Enabled != current.Enabled)
            OnPropertyChanged(nameof(TrackChangeNotificationEnabled));
        if (initialize || previous.ShowWhenFullscreen != current.ShowWhenFullscreen)
            OnPropertyChanged(nameof(ShowTrackChangeNotificationWhenFullscreen));
        if (initialize || previous.DurationMilliseconds != current.DurationMilliseconds)
        {
            OnPropertyChanged(nameof(TrackChangeNotificationDurationSeconds));
            OnPropertyChanged(nameof(TrackChangeNotificationDurationText));
        }
        if (initialize || previous.Position != current.Position)
            OnPropertyChanged(nameof(TrackChangeNotificationPosition));
        if (initialize || previous.TargetMode != current.TargetMode)
        {
            OnPropertyChanged(nameof(TrackChangeNotificationTargetMode));
            OnPropertyChanged(nameof(CanSelectTrackChangeNotificationMonitor));
            OnPropertyChanged(nameof(NotificationMonitorHint));
        }
        if (initialize || previous.FixedMonitorDeviceId != current.FixedMonitorDeviceId)
            RefreshMonitors();
    }

    private void OnDiscoveredSourcesChanged(IReadOnlyList<MediaSourceDescriptor> sources) =>
        DispatcherHelper.Run(_dispatcher, RefreshSourceSettings);

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is not (null or "" or nameof(AppSettings.SmtcSourceFilter) or nameof(AppSettings.QuickLaunch)
            or nameof(AppSettings.SpectrumComponent) or nameof(AppSettings.TaskbarExperience)
            or nameof(AppSettings.TrackChangeNotification) or nameof(AppSettings.QQMusicFavorite) or nameof(AppSettings.NetEaseFavorite)))
            return;

        // 派发前可能已先删后恢复，同值比较无法发现这次替换。
        // A background remove and restore can have equal final values before dispatch.
        if (!_dispatcher.CheckAccess() && (e.PropertyName == nameof(AppSettings.QuickLaunch) ||
            (e.PropertyName is null or "" && e.ResetScope is null or SettingsResetScope.ExtraFeatures or SettingsResetScope.All)))
            Interlocked.Exchange(ref _queuedQuickLaunchChange, 1);

        DispatcherHelper.Run(_dispatcher, () =>
        {
            switch (e.PropertyName)
            {
                case nameof(AppSettings.SmtcSourceFilter):
                    RefreshSourceSettings();
                    break;
                case nameof(AppSettings.QuickLaunch):
                    RefreshQuickLaunch();
                    break;
                case nameof(AppSettings.SpectrumComponent):
                    RefreshSpectrum();
                    break;
                case nameof(AppSettings.TaskbarExperience):
                    if (_lastSpectrumVisible != SpectrumVisible)
                    {
                        _lastSpectrumVisible = SpectrumVisible;
                        OnPropertyChanged(nameof(SpectrumVisible));
                        OnPropertyChanged(nameof(SpectrumSummary));
                    }
                    break;
                case nameof(AppSettings.TrackChangeNotification):
                    RefreshNotification();
                    break;
                case nameof(AppSettings.QQMusicFavorite):
                    OnPropertyChanged(nameof(QQMusicFavoriteEnabled));
                    if (!QQMusicFavoriteEnabled) CancelQQMusicVerification();
                    ShowSavedQQMusicCredential();
                    OnPropertyChanged(nameof(AccountsSummary));
                    break;
                case nameof(AppSettings.NetEaseFavorite):
                    ShowSavedNetEaseCredential();
                    OnPropertyChanged(nameof(AccountsSummary));
                    break;
                default:
                    if (e.ResetScope is null or SettingsResetScope.ExtraFeatures or SettingsResetScope.All)
                        RefreshAll();
                    if (e.ResetScope is SettingsResetScope.ExtraFeatures or SettingsResetScope.All)
                    {
                        SetStatus(null);
                        SetSourceStatus(null);
                        SetDiagnosticStatus(null);
                        CancelQQMusicVerification();
                        ShowSavedQQMusicCredential();
                        ShowSavedNetEaseCredential();
                    }
                    break;
            }
        });
    }

    private void OnMonitorsChanged(object? sender, EventArgs e) =>
        DispatcherHelper.Run(_dispatcher, RefreshMonitors);

    private void RefreshAll()
    {
        RefreshSourceSettings();
        RefreshQuickLaunch();
        RefreshSpectrum();
        _lastSpectrumVisible = SpectrumVisible;
        OnPropertyChanged(nameof(SpectrumVisible));
        OnPropertyChanged(nameof(QQMusicFavoriteEnabled));
        OnPropertyChanged(nameof(AccountsSummary));
        RefreshNotification(initialize: true);
    }

    private void RefreshSourceSettings()
    {
        _isRefreshing = true;
        try
        {
            RefreshSources();
            OnPropertyChanged(nameof(HasDetectedSources));
            OnPropertyChanged(nameof(SourceListSummary));
            RefreshDiagnostics();
            OnPropertyChanged(nameof(SmtcFilterEnabled));
            OnPropertyChanged(nameof(AllowOtherMediaSources));
            OnPropertyChanged(nameof(AutoFollowBrowserWhenIdle));
            OnPropertyChanged(nameof(IdleBrowserDescription));
            OnPropertyChanged(nameof(IsAllowListEmptyWarningVisible));
            OnPropertyChanged(nameof(SourceFilterDescription));
            OnPropertyChanged(nameof(HasSuspendedSourceEntries));
            OnPropertyChanged(nameof(ShowSuspendedSourceHint));
        }
        finally { _isRefreshing = false; }
    }

    private void RefreshQuickLaunch()
    {
        bool queued = Interlocked.Exchange(ref _queuedQuickLaunchChange, 0) != 0;
        var entries = SettingsManager.Current.QuickLaunch.Entries ?? [];
        if (!queued && QuickLaunchEntries.SequenceEqual(entries)) return;
        _requireBoundQuickLaunchRow |= QuickLaunchEntries.Count != 0;
        QuickLaunchEntries.Clear();
        foreach (var entry in entries) QuickLaunchEntries.Add(entry);
        RefreshQuickLaunchActions();
    }

    private void RefreshSpectrum()
    {
        OnPropertyChanged(nameof(VoiceprintEnabled));
        OnPropertyChanged(nameof(SpectrumBandCount));
        OnPropertyChanged(nameof(SpectrumBandCountText));
        OnPropertyChanged(nameof(CustomTaskbarSpectrumSize));
        OnPropertyChanged(nameof(SpectrumBarGapDip));
        OnPropertyChanged(nameof(SpectrumContentHeightDip));
        OnPropertyChanged(nameof(SpectrumContentHeightText));
        OnPropertyChanged(nameof(SpectrumRefreshRateHz));
        OnPropertyChanged(nameof(SpectrumSensitivityPercent));
        OnPropertyChanged(nameof(SpectrumStyle));
        OnPropertyChanged(nameof(SpectrumSummary));
    }

    private void RefreshSources()
    {
        var allowed = SettingsManager.Current.SmtcSourceFilter.AllowedSourceIds ?? [];
        var descriptors = _mediaSessions.CurrentDiscoveredSources.ToDictionary(source => source.SourceId, StringComparer.OrdinalIgnoreCase);
        // Keep all live launch targets, but don't add saved aliases of the same player.
        var saved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sourceId in allowed)
        {
            if (MediaSourceFilterPolicy.IsListed(sourceId, descriptors.Keys)) continue;
            saved.Add(sourceId);
            descriptors.Add(sourceId, new MediaSourceDescriptor(sourceId,
                MediaSourceNameFormatter.GetDisplayName(sourceId, sourceId), null, null));
        }

        // A discovery can arrive while a user is on a switch. Match exact IDs first, then
        // reuse a saved row when a player's executable and Windows app ID differ.
        var existing = Sources.ToDictionary(item => item.Descriptor.SourceId, StringComparer.OrdinalIgnoreCase);
        var retired = Sources.Where(item => !descriptors.ContainsKey(item.Descriptor.SourceId)).ToList();
        var rows = new List<MediaSourceSettingItem>(descriptors.Count);
        foreach (var descriptor in descriptors.Values.OrderBy(source => source.DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var id = descriptor.SourceId;
            bool detected = !saved.Contains(id);
            bool permitted = MediaSourceFilterPolicy.IsListed(id, allowed);
            if (!existing.TryGetValue(id, out var item))
            {
                item = retired.FirstOrDefault(old => old.IsDetected != detected &&
                    MediaSourceFilterPolicy.IsListed(id, [old.Descriptor.SourceId]));
                if (item is null)
                {
                    item = new MediaSourceSettingItem(descriptor, permitted, detected);
                    item.AllowedChanged += OnSourceAllowedChanged;
                }
                else retired.Remove(item);
            }
            item.Refresh(descriptor, permitted, detected);
            rows.Add(item);
        }

        foreach (var old in retired)
        {
            old.AllowedChanged -= OnSourceAllowedChanged;
            SourceRemoving?.Invoke(old);
            Sources.Remove(old);
        }
        for (int i = 0; i < rows.Count; i++)
        {
            if (i < Sources.Count && Sources[i] == rows[i]) continue;
            int previous = Sources.IndexOf(rows[i]);
            if (previous < 0) Sources.Insert(i, rows[i]);
            else Sources.Move(previous, i);
        }
    }

    private void OnSourceAllowedChanged(MediaSourceSettingItem item)
    {
        if (_isRefreshing) return;
        var filter = SettingsManager.Current.SmtcSourceFilter;
        var allowed = filter.AllowedSourceIds ?? [];
        string[] edited = [item.Descriptor.SourceId];
        var updated = item.IsAllowed ? allowed.Concat(edited) : allowed.Where(id => !MediaSourceFilterPolicy.IsListed(id, edited));
        SettingsManager.SetSmtcSourceFilterSettings(filter with { AllowedSourceIds = updated.ToArray() });
    }

    private void RefreshMonitors()
    {
        if (_updatingMonitors) return;
        _updatingMonitors = true;
        try
        {
            var options = _displayMonitorService.GetMonitors().Select((monitor, index) => new DisplayMonitorOption(
                monitor.DeviceId,
                $"{index + 1}. {monitor.DeviceName}{(monitor.IsPrimary ? Translations.Get("Common.Monitor.PrimarySuffix") : string.Empty)}",
                monitor.IsPrimary)).ToList();

            if (Notification.FixedMonitorDeviceId is { } id &&
                !options.Any(option => string.Equals(option.DeviceId, id, StringComparison.OrdinalIgnoreCase)))
                options.Add(new DisplayMonitorOption(id, Translations.Get("DisplayModes.Monitor.Offline"), false, false));

            if (!MonitorOptions.SequenceEqual(options))
            {
                // ComboBox can keep a stale selection box when ItemsSource changes under the
                // same device id. Release the old row before binding its translated replacement.
                OnPropertyChanged(nameof(SelectedNotificationMonitor));
                MonitorOptions = options;
                OnPropertyChanged(nameof(MonitorOptions));
            }
        }
        finally { _updatingMonitors = false; }
        OnPropertyChanged(nameof(SelectedNotificationMonitor));
        OnPropertyChanged(nameof(NotificationMonitorHint));
    }
}

/// <summary>设置页中的可选媒体来源。 / Selectable media source shown on the settings page.</summary>
public partial class MediaSourceSettingItem : ObservableObject
{
    public MediaSourceDescriptor Descriptor { get; private set; }
    public bool IsDetected { get; private set; }
    public string StatusText => IsDetected ? string.Empty : Translations.Get("Media.SourceList.Saved");
    public string AllowHelp => Translations.Get(IsDetected ? "Media.SourceList.Allow" : "Media.SourceList.RemoveSaved");
    [ObservableProperty] private bool _isAllowed;
    [ObservableProperty] private bool _isQuickLaunchFeedbackTarget;
    public event Action<MediaSourceSettingItem>? AllowedChanged;

    public MediaSourceSettingItem(MediaSourceDescriptor descriptor, bool isAllowed, bool isDetected = true)
    {
        Descriptor = descriptor;
        IsDetected = isDetected;
        _isAllowed = isAllowed;
    }

    internal void Refresh(MediaSourceDescriptor descriptor, bool allowed, bool detected)
    {
        if (Descriptor != descriptor)
        {
            Descriptor = descriptor;
            OnPropertyChanged(nameof(Descriptor));
        }
        if (IsDetected != detected)
        {
            IsDetected = detected;
            OnPropertyChanged(nameof(IsDetected));
            RefreshLabels();
        }
        IsAllowed = allowed;
    }

    internal void RefreshLabels()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(AllowHelp));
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

    /// <summary>由底层诊断记录构建界面展示项。/ Builds the presentation item from an underlying diagnostic record.</summary>
    public RunningPlayerDiagnosticItem(UnconnectedPlayerDiagnostic diagnostic)
    {
        PlayerId = diagnostic.PlayerId;
        SourceId = diagnostic.SourceId;
        IsFilteredByAllowList = diagnostic.EffectiveState == PlayerDiagnosticState.FilteredByAllowList;
        DisplayName = diagnostic.DisplayName;
        ProcessName = diagnostic.ProcessName;
        AllowButtonText = Translations.Format("Panel.Connect.AllowSingleSource", diagnostic.DisplayName);
        StatusText = Translations.Get(diagnostic.EffectiveState switch
        {
            PlayerDiagnosticState.FilteredByAllowList => "Media.Diagnostic.Status.Filtered",
            PlayerDiagnosticState.ConnectedEmptyTitle => "Media.Diagnostic.Status.ConnectedEmptyTitle",
            PlayerDiagnosticState.PlayingWithoutSmtc => "Media.Diagnostic.Status.PlayingWithoutSmtc",
            _ => "Media.Diagnostic.Status.RunningWithoutSmtc"
        });
        GuideText = Translations.Get(diagnostic.NextStepKey);
    }
}
