using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using AFMediaBar.Views.Pages;

namespace AFMediaBar.Views.Windows
{
    /// <summary>
    /// 显示应用设置页面并承载 WPF-UI 导航。
    /// Displays application settings pages and hosts WPF-UI navigation.
    /// </summary>
    public partial class SettingsWindow : INavigationWindow, INotifyPropertyChanged
    {
        internal static readonly DependencyProperty IsCaptionPressedProperty =
            DependencyProperty.RegisterAttached("IsCaptionPressed", typeof(bool), typeof(SettingsWindow), new PropertyMetadata(false));
        public static bool GetIsCaptionPressed(DependencyObject target) => (bool)target.GetValue(IsCaptionPressedProperty);
        public static void SetIsCaptionPressed(DependencyObject target, bool value) => target.SetValue(IsCaptionPressedProperty, value);

        /// <summary>
        /// 标记导航项是否显示可用或就绪更新状态点。
        /// Marks whether a navigation item displays the available or ready update indicator dot.
        /// </summary>
        public static readonly DependencyProperty HasUpdateBadgeProperty =
            DependencyProperty.RegisterAttached("HasUpdateBadge", typeof(bool), typeof(SettingsWindow), new PropertyMetadata(false));

        /// <summary>获取导航项是否显示更新状态点。 / Gets whether a navigation item displays the update status dot.</summary>
        public static bool GetHasUpdateBadge(DependencyObject target) => (bool)target.GetValue(HasUpdateBadgeProperty);

        /// <summary>设置导航项是否显示更新状态点。 / Sets whether a navigation item displays the update status dot.</summary>
        public static void SetHasUpdateBadge(DependencyObject target, bool value) => target.SetValue(HasUpdateBadgeProperty, value);

        /// <summary>
        /// 标记导航项在悬停与激活时是否使用柔和的暖色调图标点缀（用于赞赏页入口）。
        /// Marks whether a navigation item uses a subtle warm icon accent on hover and active states (for the Sponsor entry).
        /// </summary>
        public static readonly DependencyProperty IsWarmAccentProperty =
            DependencyProperty.RegisterAttached("IsWarmAccent", typeof(bool), typeof(SettingsWindow), new PropertyMetadata(false));

        /// <summary>获取导航项是否启用暖色调点缀。 / Gets whether a navigation item uses the warm accent tint.</summary>
        public static bool GetIsWarmAccent(DependencyObject target) => (bool)target.GetValue(IsWarmAccentProperty);

        /// <summary>设置导航项是否启用暖色调点缀。 / Sets whether a navigation item uses the warm accent tint.</summary>
        public static void SetIsWarmAccent(DependencyObject target, bool value) => target.SetValue(IsWarmAccentProperty, value);

        private static readonly SolidColorBrush UpdateBadgeDotBrush = CreateFrozenBrush(Color.FromRgb(0xFF, 0x4D, 0x4F));
        private static readonly SolidColorBrush SponsorDarkAccentBrush = CreateFrozenBrush(Color.FromRgb(0xF5, 0xA2, 0x5D));
        private static readonly SolidColorBrush SponsorLightAccentBrush = CreateFrozenBrush(Color.FromRgb(0xC9, 0x57, 0x2A));

        private HwndSource? _captionSource;
        private readonly Size _normalMinimum;
        private IntPtr _sizingMonitor;
        private TitleBarButton? _pressedCaption;
        private readonly AppIconService _appIconService;
        private readonly MediaSessionService _media;
        private readonly UpdateService _updates;
        private (Color Surface, Color Accent, bool Dark, bool HighContrast)? _lastPalette;
        private bool _closed;
        private readonly IServiceScope _pageScope;
        /// <summary>
        /// 搜索命中到页面类型的映射。搜索索引刻意不引用任何 View 类型，
        /// 因此这层映射留在视图侧，索引只使用与视图解耦的页面键。
        /// Maps search hits to page types. The search index deliberately references no view type, so this mapping
        /// lives on the view side and the index uses only view-independent page keys.
        /// </summary>
        private static readonly IReadOnlyDictionary<SettingsPageKey, System.Type> SearchPageTypes =
            new Dictionary<SettingsPageKey, System.Type>
            {
                [SettingsPageKey.DisplayModes] = typeof(DisplayModesPage),
                [SettingsPageKey.MediaAndNotifications] = typeof(ExtraFeaturesPage),
                [SettingsPageKey.Interaction] = typeof(InteractionPage),
                [SettingsPageKey.Lyrics] = typeof(LyricsPage),
                [SettingsPageKey.Appearance] = typeof(AppearancePage),
                [SettingsPageKey.Application] = typeof(ApplicationPage),
                [SettingsPageKey.About] = typeof(AboutPage),
                [SettingsPageKey.Sponsor] = typeof(SponsorPage),
            };

        internal static ContentDialogHost? FindDialogHost(FrameworkElement owner) =>
            owner as ContentDialogHost ?? (Window.GetWindow(owner) as SettingsWindow)?.RootContentDialog;

        public SettingsWindowViewModel ViewModel { get; }

        /// <summary>
        /// 标题栏图标，随主题在两套图形之间切换。
        /// The title bar icon, which swaps between the two artworks with the theme.
        /// </summary>
        public ImageSource? TitleBarIconSource => _appIconService.ResolveImageSource();

        /// <summary>属性变化通知：目前只有标题栏图标会在窗口存活期间改变。/ Property change notifications; only the title bar icon changes while the window lives.</summary>
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// 创建设置窗口并连接导航和外观服务。
        /// Creates the settings window and connects navigation and appearance services.
        /// </summary>
        public SettingsWindow(
            SettingsWindowViewModel viewModel,
            IServiceScopeFactory pageScopeFactory,
            WindowAppearanceService appearanceService,
            AppIconService appIconService,
            MediaSessionService media,
            UpdateService updates
        )
        {
            ViewModel = viewModel;
            _appIconService = appIconService;
            _media = media;
            _updates = updates;
            DataContext = this;

            InitializeComponent();
            ApplyUpdateNavBadge(_updates.CurrentState);
            _normalMinimum = new Size(MinWidth, MinHeight);
            SourceInitialized += (_, _) => FitToMonitor();
            LocationChanged += (_, _) => FitToMonitor();
            DpiChanged += (_, _) => Dispatcher.InvokeAsync(() => FitToMonitor(force: true));
            SizeChanged += (_, e) =>
            {
                double scale = Math.Min(1, e.NewSize.Width / _normalMinimum.Width);
                if (scale > 0)
                    NarrowWorkAreaScale.ScaleX = NarrowWorkAreaScale.ScaleY = scale;
            };
            OnApplicationIconChanged();
            ViewModel.UpdatePreview(_media.CurrentSnapshot);
            RefreshGlass();
            _media.SnapshotChanged += OnPreviewChanged;
            SettingsManager.SettingsChanged += OnSettingsChanged;
            ApplicationThemeManager.Changed += OnThemeChanged;
            SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
            appearanceService.Attach(this);
            _pageScope = pageScopeFactory.CreateScope();
            SetServiceProvider(_pageScope.ServiceProvider);

            // Instant zero-blur page switching: avoid WPF-UI FadeInWithSlide sub-pixel text drift and ClearType-to-grayscale pop.
            RootNavigation.Transition = Wpf.Ui.Animations.Transition.None;
            RootNavigation.TransitionDuration = 0;

            // 落地页：窗口每次打开都直接落在「显示模式」。
            //
            // 不发起导航时内容区是空的：导航控件在收到第一个导航请求之前不会创建任何页面，用户打开设置看到的就是一片
            // 空白。这里挂在"窗口变为可见"而不是构造函数上——构造函数早于 Show，那时导航视图还没有内容宿主，立刻导航
            // 等于什么都没发生（MainWindow 里的更新跳转也踩过这一条）；再排到 Loaded 之后，等布局完成。
            // 由打开方发起的导航（例如更新提示要落在「应用」）排在本次之后，因此仍然由它决定最终页面。
            // Landing page: the window lands straight on "display modes" every time it opens.
            //
            // Without a navigation request the content area is empty: the navigation control creates no page until the first request
            // arrives, so opening the settings shows nothing at all. This hangs off "window became visible" rather than the
            // constructor, because the constructor runs before Show, when the navigation view has no content host yet and navigating
            // does nothing (the update jump in MainWindow hit the same thing); the call is then queued behind Loaded so layout has
            // finished. A navigation issued by whoever opened the window — the update notice lands on "application" — is queued after
            // this one and therefore still decides the final page.
            IsVisibleChanged += OnVisibilityChangedForLandingPage;

            _appIconService.IconChanged += OnApplicationIconChanged;
            _updates.UpdateStateChanged += OnUpdateStateChanged;
            Translations.LanguageChanged += OnLanguageChanged;
            Closed += OnSettingsClosed;
        }

        #region Landing page

        private Type? _pendingLandingPage;

        /// <summary>
        /// 导航到「关于与更新」页面；若窗口尚未显示，则将其设为本次打开的落地页。
        /// Navigates to the "About and updates" page, or sets it as the landing page when the window is not visible yet.
        /// </summary>
        public void NavigateToAboutPage() => OpenPage(typeof(AboutPage));

        /// <summary>
        /// 导航到「请喝奶茶」赞赏页面；若窗口尚未显示，则将其设为本次打开的落地页。
        /// Navigates to the "Tip Jar" sponsor page, or sets it as the landing page when the window is not visible yet.
        /// </summary>
        public void NavigateToSponsorPage() => OpenPage(typeof(SponsorPage));

        /// <summary>
        /// 请求设置窗口导航到指定页面；若窗口尚未显现则作为本次落地页，避免与默认落地页竞态。
        /// Requests navigation to a specific settings page; if the window is not visible yet, sets it as the landing page to avoid racing with the default landing page.
        /// </summary>
        internal void OpenPage(Type pageType)
        {
            if (IsVisible)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (RootNavigation.SelectedItem?.TargetPageType != pageType)
                        Navigate(pageType);
                }));
            }
            else
            {
                _pendingLandingPage = pageType;
            }
        }

        /// <summary>
        /// 窗口从隐藏变为可见时导航到落地页；排到 Loaded 优先级等待导航视图的内容宿主就绪。
        /// Navigates to the landing page when the window becomes visible, queued at Loaded priority so the navigation view's content
        /// host exists first.
        /// </summary>
        private void OnVisibilityChangedForLandingPage(object? sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible)
            {
                return;
            }

            var targetPage = _pendingLandingPage ?? typeof(DisplayModesPage);
            _pendingLandingPage = null;
            Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() => Navigate(targetPage)));
        }

        #endregion Landing page

        #region Window icon

        /// <summary>
        /// 主题变化后重新发布标题栏图标；窗口图标本身由外观服务写到 <c>Window.Icon</c> 上。
        /// Republishes the title bar icon after a theme change; the window icon itself is written to <c>Window.Icon</c> by the
        /// appearance service.
        /// </summary>
        private void OnApplicationIconChanged()
        {
            if (TitleBarIconSource is { } icon)
                Application.Current.Resources["AfSettingsBrandIcon"] = icon;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleBarIconSource)));
        }

        #endregion Window icon

        #region Search

        // A queued reveal must not take focus back after the user leaves or begins another search.
        private int _searchFocusRequest;
        private bool _searchEnterHeld;

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            // Focus may already have landed on a disclosure button while Return is still down.
            // Consume only the repeats from that search press; a new press remains native.
            if (_searchEnterHeld && e.Key == Key.Enter)
            {
                if (e.IsRepeat)
                    e.Handled = true;
                else
                    _searchEnterHeld = false;
            }

            base.OnPreviewKeyDown(e);
        }

        protected override void OnPreviewKeyUp(KeyEventArgs e)
        {
            if (_searchEnterHeld && e.Key == Key.Enter)
            {
                _searchEnterHeld = false;
                e.Handled = true;
            }

            base.OnPreviewKeyUp(e);
        }

        private void FocusSearch(object sender, ExecutedRoutedEventArgs e)
        {
            _searchFocusRequest++;
            SearchInput.Focus();
            SearchInput.SelectAll();
            e.Handled = true;
        }

        private void OnSearchTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _searchFocusRequest++;
            RefreshSearchResults();
        }

        private void RefreshSearchResults()
        {
            if (SearchResults is null) return;
            var hits = SettingsSearchPolicy.Search(SearchInput.Text, SettingsSearchIndex.Entries);
            SearchResults.ItemsSource = hits.Select(hit => new SettingsSearchSuggestion(hit)).ToArray();
            SearchResults.SelectedIndex = hits.Count > 0 ? 0 : -1;
            SearchPopup.IsOpen = !string.IsNullOrWhiteSpace(SearchInput.Text) && SearchInput.IsKeyboardFocusWithin;
        }

        private void OnSearchGotFocus(object sender, KeyboardFocusChangedEventArgs e) => RefreshSearchResults();

        private void OnSearchLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            _searchFocusRequest++;
            SearchPopup.IsOpen = false;
        }

        private void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                _searchFocusRequest++;
                SearchPopup.IsOpen = false;
                RootNavigation.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && SearchPopup.IsOpen &&
                SearchResults.SelectedItem is SettingsSearchSuggestion selected)
            {
                e.Handled = true;
                if (!e.IsRepeat)
                {
                    _searchEnterHeld = selected.Hit.Page != SettingsPageKey.PanelPreferences;
                    ChooseSearchResult(selected, transferFocus: true);
                }
            }
            else if (e.Key is Key.Up or Key.Down && SearchResults.Items.Count > 0)
            {
                var step = e.Key == Key.Up ? -1 : 1;
                SearchResults.SelectedIndex = Math.Clamp(SearchResults.SelectedIndex + step, 0, SearchResults.Items.Count - 1);
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
                SearchPopup.IsOpen = true;
                e.Handled = true;
            }
        }

        private void OnSearchResultPressed(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject origin &&
                ItemsControl.ContainerFromElement(SearchResults, origin) is System.Windows.Controls.ListBoxItem { Content: SettingsSearchSuggestion selected })
            {
                e.Handled = true;
                ChooseSearchResult(selected, transferFocus: false);
            }
        }

        private void ChooseSearchResult(SettingsSearchSuggestion selected, bool transferFocus)
        {
            SearchPopup.IsOpen = false;
            SearchInput.Clear();
            OpenSearchHit(selected.Hit, transferFocus ? _searchFocusRequest : null);
        }

        private void OpenSearchHit(SettingsSearchHit hit, int? focusRequest)
        {
            if (hit.Page == SettingsPageKey.PanelPreferences)
            {
                System.Windows.Application.Current.Windows.OfType<MainWindow>().FirstOrDefault()?.OpenPanelPreferencesFromSettings(this);
                return;
            }
            if (!SearchPageTypes.TryGetValue(hit.Page, out var pageType))
                return;

            if (RootNavigation.SelectedItem?.TargetPageType != pageType && !Navigate(pageType))
            {
                return;
            }

            Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() =>
                {
                    // 显示模式页的分组序号只在该模式的分区内成立，因此必须先切到命中所属的模式，
                    // 再让标签条跳到该分区内的分组序号。模式选择是页面自己的状态，因此交给页面处理，
                    // 而不是在这里从容器里取视图模型。
                    // A display-mode group index only holds inside its own mode's section, so the hit's mode is
                    // selected first and only then does the strip jump to that index within the section. Mode
                    // selection is the page's own state, so the page handles it rather than this window reaching
                    // into the container for a view model.
                    if (pageType == typeof(DisplayModesPage))
                        FindDescendant<DisplayModesPage>(RootNavigation)?.SelectMode(hit.Mode);

                    var strip = FindDescendant<SettingsGroupStrip>(RootNavigation);
                    strip?.Target?.UpdateLayout();
                    strip?.RevealGroup(hit.GroupIndex, focusRequest is null ? null : group =>
                    {
                        if (_closed || !IsActive || !SearchInput.IsKeyboardFocused ||
                            focusRequest != _searchFocusRequest || RootNavigation.SelectedItem?.TargetPageType != pageType)
                            return;

                        var target = hit.Target switch
                        {
                            SettingsSearchTarget.MediaTextSize => FindDescendant<AppearancePage>(RootNavigation)?.FindName("MediaTextSizeSlider") as FrameworkElement,
                            _ => null,
                        };
                        target ??= group.GetSearchHeading();
                        if (target is { IsVisible: true, IsEnabled: true, Focusable: true } &&
                            ReferenceEquals(Keyboard.Focus(target), target))
                        {
                            target.BringIntoView();
                        }
                    });
                }));
        }

        /// <summary>
        /// 搜索候选项：主文案是「页面 › 分组」，副文案说明该分组能改什么。
        ///
        /// 主文案的拼装样式（分隔符与两侧顺序）取自语言文件，两个名称则已经分别是当前
        /// 语言的页面名与分组名，因此候选行不会拼出半句旧语言。
        /// Search suggestion: the primary line is "page › group" and the secondary line says what it changes.
        ///
        /// The pattern of the primary line, its separator and the order of its two sides, comes from the language file,
        /// while each name is already a page name and a group name in the active language, so a suggestion line can
        /// never be composed half in the old language.
        /// </summary>
        private sealed class SettingsSearchSuggestion
        {
            public SettingsSearchSuggestion(SettingsSearchHit hit) => Hit = hit;

            /// <summary>命中的分组。/ The matched group.</summary>
            public SettingsSearchHit Hit { get; }

            /// <summary>主文案。/ Primary line.</summary>
            public string Title => Translations.Format("Settings.Search.Suggestion.Title", Hit.PageTitle, Hit.Title);

            /// <summary>副文案。/ Secondary line.</summary>
            public string Subtitle => Hit.Description;
        }

        /// <summary>按深度优先在可视树中查找第一个指定类型后代。/ Finds the first descendant of a type, depth first.</summary>
        private static T? FindDescendant<T>(DependencyObject root)
            where T : DependencyObject
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var index = 0; index < count; index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                if (child is T match)
                {
                    return match;
                }

                if (FindDescendant<T>(child) is { } nested)
                {
                    return nested;
                }
            }

            return null;
        }

        #endregion Search

        private void FitToMonitor(bool force = false)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (_closed || hwnd == IntPtr.Zero) return;
            var monitorHandle = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (!force && _sizingMonitor == monitorHandle) return;
            var monitor = MonitorUtil.GetMonitor(hwnd);
            if (monitor.workArea.Width <= 0 || monitor.workArea.Height <= 0 || monitor.dpiX == 0 || monitor.dpiY == 0) return;
            _sizingMonitor = monitorHandle;
            var width = monitor.workArea.Width * 96 / monitor.dpiX;
            var height = monitor.workArea.Height * 96 / monitor.dpiY;
            MinWidth = Math.Min(_normalMinimum.Width, width);
            MinHeight = Math.Min(_normalMinimum.Height, height);
            MaxWidth = width;
            MaxHeight = height;
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            if (_captionSource != null || PresentationSource.FromVisual(this) is not HwndSource source) return;
            _captionSource = source;
            source.AddHook(ObserveCaptionPress);
        }

        // Caption input is non-client input. Observe its press state and leave all actions and Snap hit tests to TitleBar.
        private IntPtr ObserveCaptionPress(IntPtr hwnd, int message, IntPtr hit, IntPtr position, ref bool handled)
        {
            if (message == NativeMethods.WM_DISPLAYCHANGE)
                Dispatcher.InvokeAsync(() => FitToMonitor(force: true));
            const int nonClientDown = 0xA1, nonClientUp = 0xA2, nonClientLeave = 0x2A2;
            const int cancelMode = 0x1F, captureChanged = 0x215, activateApp = 0x1C;
            if (message == nonClientDown)
            {
                string? part = (int)hit switch
                {
                    8 => "PART_MinimizeButton",
                    9 => "PART_MaximizeButton",
                    20 => "PART_CloseButton",
                    _ => null
                };
                SetPressedCaption(part == null ? null : TitleBar.Template.FindName(part, TitleBar) as TitleBarButton);
            }
            else if (_pressedCaption != null && (message is nonClientUp or nonClientLeave or cancelMode or captureChanged ||
                                                message == activateApp && hit == IntPtr.Zero))
            {
                SetPressedCaption(null);
            }
            return IntPtr.Zero;
        }

        private void SetPressedCaption(TitleBarButton? button)
        {
            if (_pressedCaption != null) SetIsCaptionPressed(_pressedCaption, false);
            _pressedCaption = button;
            if (button != null) SetIsCaptionPressed(button, true);
        }

        private void OnSettingsClosed(object? sender, EventArgs e)
        {
            _closed = true;
            if (RootContentDialog.Content is ContentDialog dialog) dialog.Hide();
            _captionSource?.RemoveHook(ObserveCaptionPress);
            _captionSource = null;
            _media.SnapshotChanged -= OnPreviewChanged;
            SettingsManager.SettingsChanged -= OnSettingsChanged;
            ApplicationThemeManager.Changed -= OnThemeChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
            _appIconService.IconChanged -= OnApplicationIconChanged;
            _updates.UpdateStateChanged -= OnUpdateStateChanged;
            Translations.LanguageChanged -= OnLanguageChanged;
            ViewModel.UpdatePreview(null);
            _pageScope.Dispose();
        }

        private void OnUpdateStateChanged(UpdateState state)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnUpdateStateChanged(state));
                return;
            }

            if (_closed) return;
            ApplyUpdateNavBadge(state);
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (_closed) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (!_closed) ApplyUpdateNavBadge(_updates.CurrentState);
            });
        }

        private void ApplyUpdateNavBadge(UpdateState state)
        {
            if (_closed || AboutNavigationItem is null) return;

            bool showBadge = state.Phase is UpdatePhase.Available or UpdatePhase.Ready;
            SetHasUpdateBadge(AboutNavigationItem, showBadge);
            var notice = showBadge ? UpdatePresentationPolicy.ResolveNavigationNoticeText(state) : null;
            AboutNavigationItem.ToolTip = string.IsNullOrWhiteSpace(notice) ? null : notice;
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void OnPreviewChanged(object? sender, MediaSnapshot snapshot)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnPreviewChanged(sender, snapshot));
                return;
            }

            if (_closed) return;
            var previous = ViewModel.PreviewArtwork;
            ViewModel.UpdatePreview(snapshot);
            if (!ReferenceEquals(previous, ViewModel.PreviewArtwork))
                RefreshGlass();
        }

        private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
        {
            if (e.PropertyName is null or nameof(AppSettings.Appearance) or nameof(AppSettings.FullPanelPresentation))
                Dispatcher.InvokeAsync(RefreshGlass);
        }

        private void OnThemeChanged(ApplicationTheme theme, Color accent) => Dispatcher.InvokeAsync(RefreshGlass);

        private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast)) Dispatcher.InvokeAsync(RefreshGlass);
            if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.InvokeAsync(() => FitToMonitor(force: true));
        }

        private void RefreshGlass()
        {
            if (_closed) return;
            var theme = SettingsGlassPalette.ResolveSurfaceTheme(ViewModel.PreviewArtwork, followCardPolarity: false);
            var highContrast = SystemParameters.HighContrast;
            Resources["AfSettingsUpdateDotBrush"] = highContrast ? SystemColors.HighlightBrush : UpdateBadgeDotBrush;
            Resources["AfSettingsSponsorAccentBrush"] = highContrast
                ? SystemColors.HighlightBrush
                : (theme.IsDark ? SponsorDarkAccentBrush : SponsorLightAccentBrush);
            if (_lastPalette == (theme.Surface, theme.Accent, theme.IsDark, highContrast)) return;

            _lastPalette = (theme.Surface, theme.Accent, theme.IsDark, highContrast);
            // WPF Pages and hosted menus resolve dynamic brushes through the application resource scope.
            SettingsGlassPalette.ApplyWorkspace(Application.Current.Resources, theme.Surface, theme.Accent, theme.IsDark, highContrast);
        }

        #region INavigationWindow methods

        /// <summary>返回设置窗口导航控件。/ Returns the settings navigation control.</summary>
        public INavigationView GetNavigation() => RootNavigation;

        /// <summary>导航到指定页面类型。/ Navigates to the specified page type.</summary>
        public bool Navigate(Type pageType) => !_closed && RootNavigation.Navigate(pageType);

        /// <summary>设置导航页面提供器。/ Sets the navigation page provider.</summary>
        public void SetPageService(INavigationViewPageProvider navigationViewPageProvider) =>
            RootNavigation.SetPageProviderService(navigationViewPageProvider);

        /// <summary>显示设置窗口。/ Shows the settings window.</summary>
        public void ShowWindow() => Show();

        /// <summary>关闭设置窗口。/ Closes the settings window.</summary>
        public void CloseWindow() => Close();

        #endregion INavigationWindow methods

        /// <summary>
        /// 为当前设置窗口提供导航页面。
        /// Supplies the page services for this settings window.
        /// </summary>
        public void SetServiceProvider(IServiceProvider serviceProvider) => RootNavigation.SetServiceProvider(serviceProvider);
    }
}
