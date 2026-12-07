using AFMediaBar.Classes.Services.Credits;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.ViewModels.Pages
{
    /// <summary>
    /// 打赏页可选的虚拟投喂口味，仅用于页面文案与趣味反馈，不对应任何金额限制。
    /// Virtual treat flavors selectable on the Sponsor page; used solely for playful copy and feedback with no payment requirement.
    /// </summary>
    public enum SponsorTreatKind
    {
        /// <summary>冰美式（续命开发）。 / Iced Americano (development fuel).</summary>
        IcedAmericano,

        /// <summary>满杯奶茶（灵感暴涨）。 / Full-cup milk tea (inspiration boost).</summary>
        MilkTea,

        /// <summary>豪华加餐（连夜修 Bug）。 / Deluxe snack (late-night bug squashing).</summary>
        DeluxeMeal,

        /// <summary>精神鼓励（免费白嫖同样光荣）。 / Moral support (enjoying for free is equally welcome).</summary>
        MoralSupport,
    }

    /// <summary>
    /// 设置窗口「请喝奶茶」赞助页的视图模型：管理互动投喂口味、打趣状态语与爱发电外链动作。
    /// View model for the "Tip Jar" sponsor page in Settings: manages interactive treat picks, playful status whispers, and the Afdian link command.
    /// </summary>
    public partial class SponsorViewModel : ObservableObject
    {
        private readonly LocalizationService _localization;
        private bool _active;

        /// <summary>创建赞助页视图模型。 / Creates the Sponsor page view model.</summary>
        /// <param name="localization">界面语言服务，用于在切换语言时刷新动态状态语。 / Interface localization service used to refresh dynamic whispers on language changes.</param>
        public SponsorViewModel(LocalizationService localization)
        {
            _localization = localization;
            RefreshWhisper();
        }

        /// <summary>当前选中的互动投喂口味。 / Currently selected playful treat flavor.</summary>
        [ObservableProperty]
        private SponsorTreatKind _selectedTreat = SponsorTreatKind.MilkTea;

        /// <summary>根据当前口味展示的打趣回复文案。 / Playful status whisper matching the currently selected treat.</summary>
        [ObservableProperty]
        private string _activeWhisper = string.Empty;

        /// <summary>本次打开页面期间收到「精神鼓励」的累计次数。 / Number of moral-support taps during the current page session.</summary>
        [ObservableProperty]
        private int _spiritCheerCount;

        /// <summary>上次尝试打开爱发电外链是否失败。 / Whether the last attempt to open the Afdian external link failed.</summary>
        [ObservableProperty]
        private bool _afdianOpenFailed;

        /// <summary>当前是否选中了冰美式。 / Whether Iced Americano is currently selected.</summary>
        public bool IsCoffeeSelected => SelectedTreat == SponsorTreatKind.IcedAmericano;

        /// <summary>当前是否选中了满杯奶茶。 / Whether Milk Tea is currently selected.</summary>
        public bool IsMilkTeaSelected => SelectedTreat == SponsorTreatKind.MilkTea;

        /// <summary>当前是否选中了豪华加餐。 / Whether Deluxe Snack is currently selected.</summary>
        public bool IsMealSelected => SelectedTreat == SponsorTreatKind.DeluxeMeal;

        /// <summary>当前是否选中了精神鼓励。 / Whether Moral Support is currently selected.</summary>
        public bool IsSpiritSelected => SelectedTreat == SponsorTreatKind.MoralSupport;

        /// <summary>微信赞赏码的包内资源路径。 / In-pack resource path of the WeChat payment QR asset.</summary>
        public string WeChatQrAssetPath => CreditLinks.WeChatQrCodeAssetPath;

        /// <summary>支付宝收款码的包内资源路径。 / In-pack resource path of the Alipay payment QR asset.</summary>
        public string AlipayQrAssetPath => CreditLinks.AlipayQrCodeAssetPath;

        /// <summary>爱发电赞助主页地址。 / Afdian sponsor page URL.</summary>
        public string AfdianUrl => CreditLinks.AfdianUrl;

        /// <summary>爱发电地址是否有效且可由系统浏览器打开。 / Whether the Afdian URL is valid and can be opened by the system browser.</summary>
        public bool HasAfdianUrl => ExternalLinkLauncher.IsOpenable(CreditLinks.AfdianUrl);

        /// <summary>用户每次点击任意互动投喂口味时触发，供视图层播放微动效反馈。 / Raised whenever the user taps any treat option so the view can trigger micro-motion feedback.</summary>
        public event EventHandler<SponsorTreatKind>? TreatSelected;

        /// <summary>激活页面订阅并同步当前语言文案。 / Activates language subscriptions and synchronizes localized text.</summary>
        public void Activate()
        {
            if (_active)
                return;

            _active = true;
            _localization.LanguageChanged += OnLanguageChanged;
            RefreshWhisper();
        }

        /// <summary>注销页面事件订阅。 / Unsubscribes page event listeners.</summary>
        public void Deactivate()
        {
            if (!_active)
                return;

            _active = false;
            _localization.LanguageChanged -= OnLanguageChanged;
        }

        partial void OnSelectedTreatChanged(SponsorTreatKind value)
        {
            OnPropertyChanged(nameof(IsCoffeeSelected));
            OnPropertyChanged(nameof(IsMilkTeaSelected));
            OnPropertyChanged(nameof(IsMealSelected));
            OnPropertyChanged(nameof(IsSpiritSelected));
            RefreshWhisper();
        }

        [RelayCommand]
        private void SelectTreat(SponsorTreatKind treat)
        {
            if (treat == SponsorTreatKind.MoralSupport)
            {
                SpiritCheerCount++;
            }

            if (SelectedTreat == treat)
            {
                RefreshWhisper();
            }
            else
            {
                SelectedTreat = treat;
            }

            TreatSelected?.Invoke(this, treat);
        }

        [RelayCommand]
        private void OpenAfdian()
        {
            AfdianOpenFailed = !ExternalLinkLauncher.TryOpen(CreditLinks.AfdianUrl);
        }

        private void OnLanguageChanged(object? sender, EventArgs e) => RefreshWhisper();

        private void RefreshWhisper()
        {
            ActiveWhisper = SelectedTreat switch
            {
                SponsorTreatKind.IcedAmericano => Localize(
                    "Sponsor.Treat.Coffee.Whisper",
                    "这杯冰美式先记在功劳簿上，今晚多给 Melos 调两条丝滑动效曲线！"),
                SponsorTreatKind.MilkTea => Localize(
                    "Sponsor.Treat.MilkTea.Whisper",
                    "全糖去冰加双份珍珠——喝完这杯立刻满血复活，继续给任务栏叠新特效！"),
                SponsorTreatKind.DeluxeMeal => Localize(
                    "Sponsor.Treat.Meal.Whisper",
                    "哇，居然还有加餐待遇！主播立刻端正坐姿，把藏在角落的 Bug 全揪出来。"),
                SponsorTreatKind.MoralSupport => ResolveSpiritWhisper(),
                _ => string.Empty,
            };
        }

        private string ResolveSpiritWhisper()
        {
            if (SpiritCheerCount >= 2)
            {
                var format = Translations.Get("Sponsor.Treat.Spirit.ComboFormat");
                if (!string.Equals(format, "Sponsor.Treat.Spirit.ComboFormat", StringComparison.Ordinal))
                {
                    return Translations.Format("Sponsor.Treat.Spirit.ComboFormat", SpiritCheerCount);
                }

                return $"精神打赏 ×{SpiritCheerCount} 连击达成！主播嘴角已经压不住了，今天免费加更动力拉满。";
            }

            return Localize(
                "Sponsor.Treat.Spirit.Whisper",
                "收到你的精神打赏！已转化为 +999 写代码动力，用得开心、免费白嫖同样光荣！");
        }

        private static string Localize(string key, string fallback)
        {
            var resolved = Translations.Get(key);
            return string.Equals(resolved, key, StringComparison.Ordinal) ? fallback : resolved;
        }
    }
}
