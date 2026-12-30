using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

        internal Func<TaskbarClickReport> CheckPointerAccess { get; init; } = Windows.TaskbarWindow.CheckPointerAccess;
        internal Action<Windows.SettingsWindow> ShowPlayer { get; init; } = static settings =>
            Application.Current.Windows.OfType<Windows.MainWindow>().FirstOrDefault()?.ShowPlayerFromSettings(settings);

        private readonly SettingsPersistenceService _persistence;
        private readonly AppLogService _log;
        private readonly MemoryPruneCoordinator _pruneCoordinator;
        private bool _syncingPerformanceMode;
        private bool _performanceSubscriptionsAttached;
        private bool _openingSettingsFolder;
        private Window? _settingsOwner;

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
                Translations.LanguageChanged += OnLanguageChanged;
                HardwarePerformanceTierPolicy.TierChanged += OnPerformanceTierChanged;
        HardwarePerformanceTierPolicy.PowerProfileChanged += OnBudgetChanged;
                SettingsManager.SettingsChanged += OnSettingsChanged;
                _persistence.SaveStatusChanged += OnSaveStatusChanged;
                _settingsOwner = Window.GetWindow(this);
                if (_settingsOwner is not null)
                {
                    _settingsOwner.Activated += OnOwnerActivated;
                    _settingsOwner.Deactivated += OnOwnerDeactivated;
                    _settingsOwner.StateChanged += OnOwnerActivated;
                }
            }

            ViewModel.OnApplicationPageLoaded();
            RefreshPerformanceModeUi();
        }

        private void OnApplicationPageUnloaded(object sender, RoutedEventArgs e)
        {
            if (!_performanceSubscriptionsAttached)
                return;

            _performanceSubscriptionsAttached = false;
            ClearReport();
            ClearPointerCheck();
            Translations.LanguageChanged -= OnLanguageChanged;
            HardwarePerformanceTierPolicy.TierChanged -= OnPerformanceTierChanged;
        HardwarePerformanceTierPolicy.PowerProfileChanged -= OnBudgetChanged;
            SettingsManager.SettingsChanged -= OnSettingsChanged;
            _persistence.SaveStatusChanged -= OnSaveStatusChanged;
            if (_settingsOwner is not null)
            {
                _settingsOwner.Activated -= OnOwnerActivated;
                _settingsOwner.Deactivated -= OnOwnerDeactivated;
                _settingsOwner.StateChanged -= OnOwnerActivated;
            }
            _settingsOwner = null;
        }

        private void OnOwnerActivated(object? sender, EventArgs e)
        {
            if (_settingsOwner is not { WindowState: not WindowState.Minimized }) return;
            ViewModel.RefreshStartup();
            RestorePointerFocus();
        }

        private void OnSaveStatusChanged(object? sender, EventArgs e) =>
            Dispatcher.InvokeAsync(() =>
            {
                // Startup registration is queued at normal priority after the file becomes readable.
                if (!IsLoaded) return;
                ViewModel.RefreshStartup();
                ViewModel.RefreshDefaults();
            }, System.Windows.Threading.DispatcherPriority.Background);

        private void StartupRetry_Click(object sender, RoutedEventArgs e)
        {
            bool focused = StartupRetry.IsKeyboardFocusWithin;
            ViewModel.RetryStartup();
            if (focused && !ViewModel.CanRetryStartup) StartupToggle.Focus();
        }

        private void WindowsStartup_Click(object sender, RoutedEventArgs e)
        {
            StartupLinkError.Visibility = Visibility.Collapsed;
            try
            {
                using var process = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
            {
                StartupLinkError.Visibility = Visibility.Visible;
                _log?.Warn("Settings", $"Could not open Windows Startup Apps: {ex.Message}");
            }
        }

        private void OnLanguageChanged(object? sender, EventArgs e) =>
            Dispatcher.BeginInvoke(() =>
            {
                ClearPointerCheck();
                RestorePointerFocus();
                ReportStatus.Text = string.Empty;
                RefreshPerformanceModeUi();
            });

        private void OnOwnerDeactivated(object? sender, EventArgs e) => ClearPointerCheck();

        private void CheckPointer_Click(object sender, RoutedEventArgs e)
        {
            // Keep the one-time result only in the open view, never in the view model, settings or log.
            var report = CheckPointerAccess();
            PointerCheckStatus.Text = PointerCheckMessage(report);
            PointerActions.Visibility = report.State == TaskbarClickState.Covered
                ? Visibility.Visible : Visibility.Collapsed;
            PointerCheckStatus.UpdateLayout();
            FrameworkElement last = PointerActions.IsVisible ? PointerActions : PointerCheckStatus;
            last.BringIntoView(new Rect(0, 0, last.ActualWidth, last.ActualHeight + last.Margin.Bottom));
        }

        private void ClearPointerCheck()
        {
            PointerCheckStatus.Text = string.Empty;
            PointerActions.Visibility = Visibility.Collapsed;
        }

        private void RestorePointerFocus()
        {
            // A deactivated window remembers logical focus even after the one-time actions disappear.
            if (_settingsOwner is { IsActive: true } owner && CheckPointerButton.IsVisible &&
                !PointerActions.IsVisible && FocusManager.GetFocusedElement(owner) is { } focus &&
                (focus == PointerPlacementButton || focus == PointerPlayerButton))
                CheckPointerButton.Focus();
        }

        private void PointerPlacement_Click(object sender, RoutedEventArgs e)
        {
            if (PointerPlacementButton.IsVisible && _settingsOwner is Windows.SettingsWindow settings)
                settings.NavigateToSetting("DisplayModes.Placement.Row.Position.Title", SettingsSearchMode.Taskbar);
        }

        private void PointerPlayer_Click(object sender, RoutedEventArgs e)
        {
            if (PointerPlayerButton.IsVisible && _settingsOwner is Windows.SettingsWindow { IsActive: true } settings)
                ShowPlayer(settings);
        }

        internal static string PointerCheckMessage(TaskbarClickReport report) => report.State switch
        {
            TaskbarClickState.Clear => Translations.Get("About.Row.ClickCheck.Clear"),
            TaskbarClickState.NotVisible => Translations.Get("About.Row.ClickCheck.NotVisible"),
            TaskbarClickState.Covered when !string.IsNullOrWhiteSpace(report.ApplicationName) =>
                Translations.Format("About.Row.ClickCheck.CoveredBy", report.ApplicationName.Trim()),
            TaskbarClickState.Covered => Translations.Get("About.Row.ClickCheck.Covered"),
            _ => Translations.Get("About.Row.ClickCheck.Inconclusive")
        };

        private void OnBudgetChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() => { if (IsLoaded) RefreshPerformanceModeUi(); });

    private void OnPerformanceTierChanged(object? sender, HardwarePerformanceTierChangedEventArgs e) =>
            Dispatcher.BeginInvoke(RefreshPerformanceModeUi);

        private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
        {
            if (e.ResetScope == SettingsResetScope.All)
                Dispatcher.BeginInvoke(ViewModel.RefreshSettings);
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
            // Keep values and units together when the status wraps beside the selector.
            return string.Format(fullFormat, tierLabel, budget.MaxAnimationFrameRateHz, hardwareSummary)
                .Replace(" GB", "\u00A0GB", StringComparison.Ordinal)
                .Replace(" Hz", "\u00A0Hz", StringComparison.Ordinal);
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

        private async void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_openingSettingsFolder) return;
            _openingSettingsFolder = true;
            try
            {
                // Commit edits still in the debounce queue. Users also need folder access to fix a failed write.
                if (!_persistence.IsStartupReadPending) await _persistence.FlushAsync();
                if (!IsLoaded) return;
                _persistence.OpenSettingsFolder();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                _log.Warn("Settings", $"Could not open settings folder: {ex.Message}");
                MessageBox.Show(Window.GetWindow(this), Translations.Format("About.Status.OpenSettingsFolderFailed", ex.Message),
                    Translations.Get("About.Row.OpenFolder.Button"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { _openingSettingsFolder = false; }
        }

        private int _reportGeneration;

        private void ClearReport()
        {
            _reportGeneration++;
            ReportText.Clear();
            ReportStatus.Text = string.Empty;
            ReportPreview.Visibility = Visibility.Collapsed;
            BuildReportButton.IsEnabled = true;
        }

        private void CloseReport_Click(object sender, RoutedEventArgs e) => ClearReport();

        private async void BuildReport_Click(object sender, RoutedEventArgs e)
        {
            int generation = ++_reportGeneration;
            BuildReportButton.IsEnabled = CopyReportButton.IsEnabled = false;
            ReportText.Clear();
            ReportStatus.Text = Translations.Get("Diagnostics.Building");
            ReportPreview.Visibility = Visibility.Visible;
            var mode = SettingsManager.Current.PerformanceMode.ToString();
            var level = _pruneCoordinator.CurrentLevel.ToString();
            try
            {
                var report = await Task.Run(() => SupportDiagnostics.Create(_log, mode, level));
                if (generation != _reportGeneration) return;
                ReportText.Text = report;
                ReportText.ScrollToHome();
                ReportStatus.Text = Translations.Get("Diagnostics.Review");
                CopyReportButton.IsEnabled = true;
                ReportPreview.BringIntoView();
            }
            catch (Exception)
            {
                if (generation == _reportGeneration)
                    ReportStatus.Text = Translations.Get("Diagnostics.Failed");
            }
            finally
            {
                if (generation == _reportGeneration) BuildReportButton.IsEnabled = true;
            }
        }

        private void CopyReport_Click(object sender, RoutedEventArgs e)
        {
            if (ReportText.Text.Length == 0) return;
            try
            {
                Clipboard.SetText(ReportText.Text);
                ReportStatus.Text = Translations.Get("Diagnostics.Copied");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                ReportStatus.Text = Translations.Get("Diagnostics.CopyFailed");
                ReportText.Focus();
                ReportText.SelectAll();
            }
        }

        /// <summary>打开原始日志目录。/ Opens the original log directory.</summary>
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

        private async void SaveDefaults_Click(object sender, RoutedEventArgs e)
        {
            if (!_persistence.IsStartupReadPending && (ViewModel.HasUserDefaults || _persistence.HasStoredUserDefaults) &&
                !await SettingsResetDialog.ConfirmDefaultsChangeAsync(this, clear: false)) return;
            if (IsLoaded) ViewModel.SaveUserDefaults();
        }

        private async void ClearDefaults_Click(object sender, RoutedEventArgs e)
        {
            if (!ViewModel.CanClearUserDefaults) return;
            bool damaged = ViewModel.HasDamagedDefaults;
            if (!await SettingsResetDialog.ConfirmDefaultsChangeAsync(this, clear: true, damaged: damaged) || !IsLoaded)
                return;
            if (damaged) ViewModel.ArchiveDamagedDefaults();
            else ViewModel.ClearUserDefaults();
        }

        private async void ResetAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (await SettingsResetDialog.ConfirmAsync(this, "About.ResetScope") && IsLoaded)
                ViewModel.ResetAll();
        }
    }
}
