using System.Windows;
using System.Windows.Controls;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;
using AFMediaBar.ViewModels.Pages;
using Wpf.Ui.Abstractions.Controls;

namespace AFMediaBar.Views.Pages
{
    /// <summary>
    /// 应用页：版本与更新、开机自启、界面语言、硬件性能模式、默认设置、设置文件与诊断日志。
    ///
    /// 它由原「应用与关于」页拆出。拆分的目的不是把一页变小，而是把两类内容分开：这一页全是"改了会影响程序怎么跑"的设置，
    /// 而「关于」只承载人、赞助与许可。导航顺序上它紧跟在「外观」后面，两者都是应用自身的设置。
    /// Application page: version and updates, run-at-startup, interface language, hardware performance mode, user defaults,
    /// the settings file, and diagnostics.
    ///
    /// It was split out of the former "application and about" page. The point was not to make one page smaller but to separate
    /// two kinds of content: everything here changes how the program behaves, while "about" carries only people, sponsors, and
    /// licenses. In the navigation it sits right after "appearance", since both are the application's own settings.
    /// </summary>
    public partial class ApplicationPage : INavigableView<ApplicationViewModel>
    {
        public ApplicationViewModel ViewModel { get; }

        private readonly SettingsPersistenceService _persistence;
        private readonly AppLogService _log;
        private readonly MemoryPruneCoordinator _pruneCoordinator;
        private bool _syncingPerformanceMode;
        private bool _performanceSubscriptionsAttached;

        /// <summary>
        /// 创建应用页并注入它需要的三个入口服务：设置文件、日志与内存回收。
        /// Creates the application page with its three entry services: settings file, log, and memory reclaim.
        /// </summary>
        /// <param name="viewModel">本页视图模型。/ This page's view model.</param>
        /// <param name="persistence">设置文件与用户默认值的所有者。/ Owner of the settings file and user defaults.</param>
        /// <param name="log">程序日志；「打开日志文件夹」直接调用它。/ The application log, which the log-folder entry calls.</param>
        /// <param name="pruneCoordinator">内存剪枝协调器；「压缩内存占用」请求它回收一次。/ The prune coordinator, which the compress-memory entry asks for one reclaim.</param>
        public ApplicationPage(
            ApplicationViewModel viewModel,
            SettingsPersistenceService persistence,
            AppLogService log,
            MemoryPruneCoordinator pruneCoordinator)
        {
            ViewModel = viewModel;
            _persistence = persistence;
            _log = log;
            _pruneCoordinator = pruneCoordinator;
            DataContext = this;

            InitializeComponent();
            Loaded += OnApplicationPageLoaded;
            Unloaded += OnApplicationPageUnloaded;
            RefreshPerformanceModeUi();
        }

        /// <summary>页面首次加载时执行入场揭示。/ Reveals the page on first load.</summary>
        private void OnPageLoaded(object sender, RoutedEventArgs e) => SettingsRevealAnimator.Play(sender as Panel);

        private void OnApplicationPageLoaded(object sender, RoutedEventArgs e)
        {
            if (!_performanceSubscriptionsAttached)
            {
                _performanceSubscriptionsAttached = true;
                Translations.LanguageChanged += OnPerformanceDisplayContextChanged;
                HardwarePerformanceTierPolicy.TierChanged += OnPerformanceTierChanged;
                SettingsManager.SettingsChanged += OnSettingsChanged;
            }

            RefreshPerformanceModeUi();
        }

        private void OnApplicationPageUnloaded(object sender, RoutedEventArgs e)
        {
            if (!_performanceSubscriptionsAttached)
                return;

            _performanceSubscriptionsAttached = false;
            Translations.LanguageChanged -= OnPerformanceDisplayContextChanged;
            HardwarePerformanceTierPolicy.TierChanged -= OnPerformanceTierChanged;
            SettingsManager.SettingsChanged -= OnSettingsChanged;
        }

        private void OnPerformanceDisplayContextChanged(object? sender, EventArgs e) =>
            Dispatcher.BeginInvoke(RefreshPerformanceModeUi);

        private void OnPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e) =>
            Dispatcher.BeginInvoke(RefreshPerformanceModeUi);

        private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
        {
            if (e.PropertyName is null or nameof(AppSettings.PerformanceMode))
                Dispatcher.BeginInvoke(RefreshPerformanceModeUi);
        }

        private void PerformanceModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingPerformanceMode || PerformanceModeComboBox.SelectedValue is not PerformanceTierPreference preference)
                return;

            if (SettingsManager.Current.PerformanceMode != preference)
            {
                SettingsManager.SetPerformanceMode(preference);
            }
        }

        private void RefreshPerformanceModeUi()
        {
            PerformanceModeRow.Title = LocalizeOrFallback(
                "About.PerformanceMode.Title",
                "性能模式",
                "效能模式",
                "Performance mode");

            PerformanceModeAutoItem.Content = LocalizeOrFallback(
                "About.PerformanceMode.Auto",
                "自动识别 (推荐)",
                "自動識別 (建議)",
                "Auto (Recommended)");

            PerformanceModeHighItem.Content = LocalizeOrFallback(
                "About.PerformanceMode.Option.High",
                "高性能 (最高 240 Hz)",
                "高效能 (最高 240 Hz)",
                "High (up to 240 Hz)");

            PerformanceModeBalancedItem.Content = LocalizeOrFallback(
                "About.PerformanceMode.Option.Balanced",
                "均衡 (最高 120 Hz)",
                "均衡 (最高 120 Hz)",
                "Balanced (up to 120 Hz)");

            PerformanceModeEfficiencyItem.Content = LocalizeOrFallback(
                "About.PerformanceMode.Option.Efficiency",
                "省电 (60 Hz)",
                "省電 (60 Hz)",
                "Efficiency (60 Hz)");

            PerformanceModeMinimalItem.Content = LocalizeOrFallback(
                "About.PerformanceMode.Option.Minimal",
                "极简低配 (30 Hz)",
                "極簡低配 (30 Hz)",
                "Minimal (30 Hz)");

            PerformanceModeRow.Description = BuildPerformanceModeDescription();

            _syncingPerformanceMode = true;
            try
            {
                PerformanceModeComboBox.SelectedValue = SettingsManager.Current.PerformanceMode;
            }
            finally
            {
                _syncingPerformanceMode = false;
            }
        }

        private static string BuildPerformanceModeDescription()
        {
            var budget = HardwarePerformanceTierPolicy.CurrentBudget;
            var tierLabel = budget.Tier switch
            {
                HardwarePerformanceTier.High => LocalizeOrFallback("About.PerformanceMode.High", "高性能", "高效能", "High"),
                HardwarePerformanceTier.Efficiency => LocalizeOrFallback("About.PerformanceMode.Efficiency", "省电", "省電", "Efficiency"),
                HardwarePerformanceTier.Minimal => LocalizeOrFallback("About.PerformanceMode.Minimal", "极简低配", "極簡低配", "Minimal"),
                _ => LocalizeOrFallback("About.PerformanceMode.Balanced", "均衡", "均衡", "Balanced")
            };

            var hardwareSummary = HardwarePerformanceTierPolicy.FormatHardwareSummary(
                HardwarePerformanceTierPolicy.CurrentCapabilities,
                HardwarePerformanceTierPolicy.CurrentPowerProfile);

            if (string.IsNullOrWhiteSpace(hardwareSummary))
            {
                var shortFormat = LocalizeOrFallback(
                    "About.PerformanceMode.StatusNoHardware",
                    "当前生效：{0}（动画上限 {1} Hz）",
                    "目前生效：{0}（動畫上限 {1} Hz）",
                    "Active: {0} (up to {1} Hz)");
                return string.Format(shortFormat, tierLabel, budget.MaxAnimationFrameRateHz);
            }

            var fullFormat = LocalizeOrFallback(
                "About.PerformanceMode.StatusWithHardware",
                "当前生效：{0}（上限 {1} Hz）· {2}",
                "目前生效：{0}（上限 {1} Hz）· {2}",
                "Active: {0} (up to {1} Hz) · {2}");
            return string.Format(fullFormat, tierLabel, budget.MaxAnimationFrameRateHz, hardwareSummary);
        }

        private static string LocalizeOrFallback(string key, string zhHans, string zhHant, string en)
        {
            var localized = Translations.Get(key);
            if (!string.Equals(localized, key, StringComparison.Ordinal))
                return localized;

            return Translations.ActiveLanguage switch
            {
                LocalizationLanguage.TraditionalChinese => zhHant,
                LocalizationLanguage.English => en,
                _ => zhHans
            };
        }

        private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _persistence.OpenSettingsFolder();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                _log.Warn("Settings", $"Could not open settings folder: {ex.Message}");
                MessageBox.Show(Window.GetWindow(this), Translations.Format("About.Status.OpenSettingsFolderFailed", ex.Message),
                    Translations.Get("Common.Group.SettingsFile"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>打开日志目录：日志只有一个文件，出问题时用户把这一份发出来即可。/ Opens the log directory; the log is one file and that one file is what the user sends when something breaks.</summary>
        private void OpenLogFolder_Click(object sender, RoutedEventArgs e) => _log.OpenFolder();

        /// <summary>
        /// 手动把工作集交还给系统。
        /// Returns the working set to the system on request.
        ///
        /// 这里刻意不做任何反馈动画或提示：回收在后台线程执行，而且它只改变"物理内存占用"这一个读数，提交量不变——按钮旁边的说明已经把
        /// 这一点写清楚了，再补一个"已完成"的气泡只会让人以为释放了更多东西。
        /// No feedback animation or toast is shown on purpose: the reclaim runs on a background thread and only changes one reading — physical memory in
        /// use — while the commit size stays the same, which the description next to the button already says, and a "done" balloon would only suggest
        /// that more had been released.
        /// </summary>
        private void TrimMemory_Click(object sender, RoutedEventArgs e) =>
            _pruneCoordinator.RequestTrim(MemoryTrimTrigger.ManualRequest);

        private async void ResetAllButton_Click(object sender, RoutedEventArgs e)
        {
            // 本页没有属于自己的设置，因此只提供“重置全部”，不再提供一个语义含糊的“本页默认”。
            // This page owns no settings of its own, so it offers only a full reset instead of an ambiguous
            // "this page's defaults".
            if (await SettingsResetDialog.ConfirmAsync(this, "About.ResetScope")) ViewModel.ResetAll();
        }
    }
}
