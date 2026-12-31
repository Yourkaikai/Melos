using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Updates;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Classes.Settings;
using AFMediaBar.ViewModels.Pages;
using AFMediaBar.ViewModels.Windows;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Updates;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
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
    public partial class SettingsWindow : INavigationWindow, INotifyPropertyChanged, ISettingsBackdropHost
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

        private HwndSource? _captionSource;
        private readonly Size _normalMinimum;
        private IntPtr _sizingMonitor;
        private TitleBarButton? _pressedCaption;
        private readonly AppIconService _appIconService;
        private readonly MediaSessionService _media;
        private readonly UpdateService _updates;
        private readonly SettingsPersistenceService _store;
        private DispatcherTimer? _defaultsRetry;
        private int _defaultsReadAttempts;
        private (Color Surface, Color Accent, bool Dark, bool HighContrast, bool Fallback, bool Glass)? _lastPalette;
        // Navigation pages have their own resource scope. Share the geometry with
        // them, while keeping compact switches in other windows unchanged.
        private readonly ResourceDictionary _windowGlass = new() { ["AfSettingsSwitchThumbWidth"] = 23d };
        private bool _closed;
        private readonly IServiceScope _pageScope;
        private SurfaceEditHistory? _surfaceEdits;

        // The editor view model survives windows. Observe its edits even when navigation unloads the page.
        internal void TrackSurfaceEdits(SurfaceEditHistory history)
        {
            if (ReferenceEquals(_surfaceEdits, history)) return;
            history.Clear();
            _surfaceEdits = history;
        }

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
                [SettingsPageKey.Thanks] = typeof(ThanksPage),
            };

        internal static ContentDialogHost? FindDialogHost(FrameworkElement owner)
        {
            var host = owner as ContentDialogHost ?? (Window.GetWindow(owner) as SettingsWindow)?.RootContentDialog;
            return owner.IsLoaded && host is { Content: null, IsVisible: true } ? host : null;
        }

        internal static double ContentScale(Size size, Size minimum) =>
            Math.Min(1, Math.Min(size.Width / minimum.Width, size.Height / minimum.Height));

        public SettingsWindowViewModel ViewModel { get; }

        /// <summary>
        /// 标题栏图标，随主题在两套图形之间切换。
        /// The title bar icon, which swaps between the two artworks with the theme.
        /// </summary>
        public ImageSource? TitleBarIconSource => _appIconService.ResolveImageSource();

        /// <summary>属性变化通知：目前只有标题栏图标会在窗口存活期间改变。/ Property change notifications; only the title bar icon changes while the window lives.</summary>
        public event PropertyChangedEventHandler? PropertyChanged;
        internal bool CanRestoreDefaults => _store.CanRestoreDefaults;

        internal SettingsBackdrop AppliedBackdrop { get; private set; }
        internal event Action<SettingsBackdrop>? BackdropChanged;

        void ISettingsBackdropHost.SetBackdrop(SettingsBackdrop backdrop)
        {
            if (AppliedBackdrop == backdrop) return;
            AppliedBackdrop = backdrop;
            SettingsCanvas.Opacity = backdrop.CanvasOpacity;
            RefreshGlass();
            BackdropChanged?.Invoke(backdrop);
        }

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
            UpdateService updates,
            SettingsPersistenceService store
        )
        {
            ViewModel = viewModel;
            _appIconService = appIconService;
            _media = media;
            _updates = updates;
            _store = store;
            DataContext = this;

            InitializeComponent();
            TitleBar.WndProcInvoked += OnCaptionHitTest;
            BrandZone.Width = GlassRail.Width = RootNavigation.OpenPaneLength;
            RootNavigation.SizeChanged += NavigationSizeChanged;
            Resources.MergedDictionaries.Add(_windowGlass);
            SettingsOverlay.Register(_windowGlass, SettingsSurface);
            RootNavigation.Navigated += OnPageNavigated;
            ApplyUpdateNavBadge(_updates.CurrentState);
            _normalMinimum = new Size(MinWidth, MinHeight);
            SourceInitialized += (_, _) => FitToMonitor();
            // WPF centers the requested size before applying our per-monitor size limits.
            Loaded += (_, _) => FitToMonitor(keepVisible: true);
            LocationChanged += (_, _) =>
            {
                FitToMonitor();
                QueueSearchPlacement();
            };
            DpiChanged += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                FitToMonitor(force: true);
                QueueSearchPlacement();
            });
            SearchSurface.SizeChanged += (_, _) => QueueSearchPlacement();
            SearchPopup.Closed += (_, _) => SearchPopup.PlacementRectangle = Rect.Empty;
            SizeChanged += (_, e) =>
            {
                double scale = ContentScale(e.NewSize, _normalMinimum);
                if (SearchPopup.Child is FrameworkElement popup)
                    popup.MaxHeight = Math.Clamp(e.NewSize.Height - 110, 72, 324);
                if (scale > 0)
                    NarrowWorkAreaScale.ScaleX = NarrowWorkAreaScale.ScaleY = scale;
                QueueSearchPlacement();
            };
            OnApplicationIconChanged();
            ViewModel.UpdatePreview(_media.CurrentSnapshot);
            RefreshGlass();
            _media.SnapshotChanged += OnPreviewChanged;
            SettingsManager.SettingsChanged += OnSettingsChanged;
            _store.SaveStatusChanged += SaveStatusChanged;
            _store.RetryUserDefaultsRead();
            RefreshSaveStatus();
            ApplicationThemeManager.Changed += OnThemeChanged;
            SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
            HardwarePerformanceTierPolicy.TierChanged += OnGlassPolicyChanged;
            RenderCapability.TierChanged += OnGlassPolicyChanged;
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
        /// 导航到「感谢名单」页面；若窗口尚未显示，则将其设为本次打开的落地页。
        /// Navigates to the "Supporters" thank-you page, or sets it as the landing page when the window is not visible yet.
        /// </summary>
        public void NavigateToThanksPage() => OpenPage(typeof(ThanksPage));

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
                    if (!_closed && RootContentDialog.Content is null && RootNavigation.SelectedItem?.TargetPageType != pageType)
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
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleBarIconSource)));
        }

        #endregion Window icon

        #region Search

        private bool _searchPlacementPending;

        private void QueueSearchPlacement()
        {
            if (_searchPlacementPending || !SearchPopup.IsOpen) return;
            _searchPlacementPending = true;
            Dispatcher.InvokeAsync(() =>
            {
                _searchPlacementPending = false;
                if (_closed || !SearchPopup.IsOpen) return;
                // Popup 独立于窗口布局。空矩形和目标完整区域等价，切换可原地刷新定位。
                // Re-anchor the popup in place. Both rectangles describe the entire target.
                SearchPopup.PlacementRectangle = SearchPopup.PlacementRectangle.IsEmpty
                    ? new Rect(SearchSurface.RenderSize) : Rect.Empty;
            }, DispatcherPriority.Loaded);
        }

        private void FocusSearch(object sender, ExecutedRoutedEventArgs e)
        {
            CloseQuickSheet();
            if (RootContentDialog.Content != null) { e.Handled = true; return; }
            if (!SearchInput.IsKeyboardFocusWithin) SearchInput.Focus();
            else if (!SearchPopup.IsOpen) RefreshSearchResults();
            SearchInput.SelectAll();
            e.Handled = true;
        }

        private int _searchRequest;
        private FrameworkElement? _focusBeforeSearch;

        internal void RefreshTaskbarStylePreview() =>
            FindDescendant<DisplayModesPage>(RootNavigation)?.RefreshSystemStylePreview();

        private SettingsSearchMode CurrentSearchMode() =>
            RootNavigation.SelectedItem?.TargetPageType != typeof(DisplayModesPage) ? SettingsSearchMode.Taskbar :
            FindDescendant<DisplayModesPage>(RootNavigation)?.ViewModel.SelectedMode switch
            {
                DisplayModeSelection.DesktopCard => SettingsSearchMode.DesktopCard,
                DisplayModeSelection.FullPanel => SettingsSearchMode.FullPanel,
                _ => SettingsSearchMode.Taskbar
            };

        private IReadOnlyList<SettingsSearchHit> VisibleSections()
        {
            if (RootNavigation?.SelectedItem?.TargetPageType is not { } pageType ||
                FindDescendant<SettingsGroupStrip>(RootNavigation) is not { } strip) return [];
            var surface = CurrentSearchMode();
            strip.Rebuild();
            foreach (var pair in SearchPageTypes)
                if (pair.Value == pageType)
                    return SettingsSearchPolicy.BrowseGroups(SettingsSearchIndex.Entries, pair.Key, surface,
                        strip.Groups.Select(group => group.Name));
            return [];
        }

        private void BrowseSections_Click(object sender, RoutedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(SearchInput.Text);
            if (SearchPopup.IsOpen && empty)
            {
                CancelSearch();
                return;
            }
            if (!empty) SearchInput.Clear();
            if (!SearchInput.IsKeyboardFocusWithin) SearchInput.Focus();
            else if (empty) RefreshSearchResults(retainSelection: false);
        }

        private void OnSearchInputPressed(object sender, MouseButtonEventArgs e)
        {
            if (SearchInput.IsKeyboardFocusWithin && !SearchPopup.IsOpen) RefreshSearchResults();
        }

        private void OnSearchTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(SearchInput.Text);
            if (BrowseGlyph != null)
            {
                BrowseGlyph.Symbol = empty ? SymbolRegular.ChevronDown20 : SymbolRegular.Dismiss20;
                BrowseSections.SetResourceReference(ToolTipProperty, empty ? "Loc.Settings.Search.Sections" : "Loc.Settings.Search.Clear");
            }
            if (SearchInput.IsKeyboardFocusWithin) RefreshSearchResults(retainSelection: false);
        }

        private void RefreshSearchResults(bool retainSelection = true)
        {
            if (SearchResults is null) return;
            // 立即重开时输入框可能还没失焦，上一条定位请求不能抢回焦点。
            // Reopening before the last jump finishes may not raise GotKeyboardFocus again.
            if (SearchInput.IsKeyboardFocusWithin) ++_searchRequest;
            var last = retainSelection ? (SearchResults.SelectedItem as SettingsSearchSuggestion)?.Hit : null;
            bool browsing = string.IsNullOrWhiteSpace(SearchInput.Text);
            var hits = browsing ? VisibleSections()
                : SettingsSearchPolicy.Search(SearchInput.Text, SettingsSearchIndex.Entries, CurrentSearchMode(), _updates.IsPortable);
            GroupListTitle.Visibility = browsing && hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (GroupListTitle.Visibility == Visibility.Visible)
                GroupListTitle.Text = Translations.Format("Settings.Search.SectionsTitle", hits[0].PageTitle);
            AutomationProperties.SetName(SearchResults, GroupListTitle.Visibility == Visibility.Visible
                ? GroupListTitle.Text : Translations.Get("Settings.Search.Placeholder"));
            SearchResults.ItemsSource = hits.Select(hit => new SettingsSearchSuggestion(hit, browsing)).ToArray();
            int index = 0;
            if (last is { } old)
            {
                for (int i = 0; i < hits.Count; ++i)
                    if (hits[i].GroupKey == old.GroupKey && hits[i].TargetKey == old.TargetKey &&
                        hits[i].Mode == old.Mode && hits[i].Page == old.Page)
                    {
                        index = i;
                        break;
                    }
            }
            SearchResults.SelectedIndex = hits.Count > 0 ? index : -1;
            SearchPopup.IsOpen = (!browsing || hits.Count > 0) && SearchInput.IsKeyboardFocusWithin;
            if (SearchPopup.IsOpen && hits.Count > 0)
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
        }

        private void SearchRecovery_Click(object sender, RoutedEventArgs e) => RecoverSearch();

        private void RecoverSearch()
        {
            if (SearchPopup.IsOpen && !SearchResults.HasItems) SearchInput.Clear();
        }

        private void OnSearchGotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            _focusBeforeSearch = e.OldFocus as FrameworkElement;
            SearchNotice.Visibility = Visibility.Collapsed;
            RefreshSearchResults();
        }

        private void OnSearchLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            _focusBeforeSearch = null;
            SearchPopup.IsOpen = false;
        }

        private void CancelSearch()
        {
            var previous = _focusBeforeSearch;
            SearchPopup.IsOpen = false;
            // A row can disappear or become unavailable while the search menu is open.
            if (previous is { IsVisible: true, IsEnabled: true } && RootNavigation.IsAncestorOf(previous))
            {
                if (previous.Focusable && previous.Focus()) return;
                if (FindDescendant<SettingsGroupStrip>(RootNavigation)?.RestoreGroupTitle(previous) == true) return;
            }
            // On first open there may be no prior editor. Return to the current page's named tab.
            if (RootNavigation.SelectedItem is UIElement { IsVisible: true, IsEnabled: true } tab && tab.Focus()) return;
            RootNavigation.Focus();
        }

        private void OnSearchViewportChanged(object sender, ScrollChangedEventArgs e)
        {
            // 字体或换行重新测量时，保住之前可见的选中项，不干预用户滚动。
            // Keep the selection visible after text reflows without undoing a manual scroll.
            if (!SearchPopup.IsOpen || e.ViewportHeightChange >= 0 || e.VerticalChange != 0) return;
            double row = SearchResults.SelectedIndex - e.VerticalOffset;
            if (row >= e.ViewportHeight && row < e.ViewportHeight - e.ViewportHeightChange)
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
        }

        internal static bool PageSearchResults(System.Windows.Controls.ListBox list, Key key,
            ModifierKeys modifiers, bool isOpen)
        {
            if (!isOpen || list.Items.Count < 2 || modifiers != ModifierKeys.None ||
                key is not (Key.PageUp or Key.PageDown)) return false;

            // 模板按项滚动，ViewportHeight 是当前能放下的完整结果数。
            // The list scrolls in items. Its viewport reflects the current font and wrapped labels.
            var viewer = FindDescendant<System.Windows.Controls.ScrollViewer>(list);
            int page = Math.Max(1, (int)(viewer?.ViewportHeight ?? 1));
            int step = key == Key.PageDown ? page : -page;
            int index = Math.Clamp(list.SelectedIndex + step, 0, list.Items.Count - 1);
            if (list.SelectedIndex != index)
            {
                list.SelectedIndex = index;
                viewer?.ScrollToVerticalOffset(viewer.VerticalOffset + step);
            }
            list.ScrollIntoView(list.SelectedItem);
            return true;
        }

        private void OnSearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelSearch();
                e.Handled = true;
            }
            else if ((e.Key == Key.System ? e.SystemKey : e.Key) == Key.Down && Keyboard.Modifiers == ModifierKeys.Alt &&
                SearchPopup.IsOpen && !SearchResults.HasItems && SearchRecovery.IsVisible)
            {
                RecoverSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && SearchPopup.IsOpen && SearchResults.SelectedItem is SettingsSearchSuggestion selected)
            {
                ChooseSearchResult(selected);
                e.Handled = true;
            }
            else if (e.Key is Key.Up or Key.Down && SearchResults.Items.Count > 0)
            {
                var step = e.Key == Key.Up ? -1 : 1;
                SearchResults.SelectedIndex = Math.Clamp(SearchResults.SelectedIndex + step, 0, SearchResults.Items.Count - 1);
                SearchResults.ScrollIntoView(SearchResults.SelectedItem);
                SearchPopup.IsOpen = true;
                e.Handled = true;
            }
            else if (PageSearchResults(SearchResults, e.Key, Keyboard.Modifiers, SearchPopup.IsOpen))
                e.Handled = true;
        }

        private void OnSearchResultPressed(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject origin &&
                ItemsControl.ContainerFromElement(SearchResults, origin) is System.Windows.Controls.ListBoxItem { Content: SettingsSearchSuggestion selected })
            {
                e.Handled = true;
                ChooseSearchResult(selected);
            }
        }

        private void ChooseSearchResult(SettingsSearchSuggestion selected)
        {
            SearchPopup.IsOpen = false;
            // Keep the query and selection when the user returns by clicking search or pressing Ctrl+F.
            SearchResults.SelectedItem = selected;
            OpenSearchHit(selected.Hit);
        }

        /// <summary>从预览直达选项，不改写搜索记录。/ Open a control from a preview without changing search history.</summary>
        internal void NavigateToSetting(string titleKey, SettingsSearchMode? surface = null)
        {
            if (SettingsSearchIndex.FindTarget(titleKey, surface) is { } hit)
                OpenSearchHit(hit);
        }

        private void OpenSearchHit(SettingsSearchHit hit)
        {
            string? prerequisiteNotice = null;
        if (hit.TargetKey == "DisplayModes.Rest.Row.Favorite.Title" && !SettingsManager.Current.QQMusicFavorite.Enabled &&
            SettingsSearchIndex.FindTarget("Media.QQMusicFavorite.Enabled.Title") is { } gate)
        {
            prerequisiteNotice = Translations.Format("Settings.Search.EnableFor", gate.Title, hit.Title);
            hit = gate;
        }
        if (_closed || RootContentDialog.Content != null || !SearchPageTypes.TryGetValue(hit.Page, out var pageType))
                return;

            int request = ++_searchRequest;
            SearchNotice.Visibility = Visibility.Collapsed;
            if (RootNavigation.SelectedItem?.TargetPageType != pageType && !Navigate(pageType))
            {
                return;
            }

            Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new Action(() =>
                {
                    if (!IsCurrent() || RootContentDialog.Content != null) return;
                    if (pageType == typeof(DisplayModesPage) && FindDescendant<DisplayModesPage>(RootNavigation) is { } editor)
                    {
                        if (hit.TargetKey == SettingsSearchIndex.EditorPickerKey)
                        {
                            editor.RevealSurfacePicker();
                            return;
                        }
                        editor.SelectMode(hit.Mode);
                        editor.ShowSampleFor(hit.GroupKey);
                    }

                    // Let page bindings, mode visibility and the scroll reset settle before positioning.
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Reveal));
                }));

            void Reveal()
            {
                if (!IsCurrent() || RootContentDialog.Content is ContentDialog) return;
                var strip = FindDescendant<SettingsGroupStrip>(RootNavigation);
                if ((strip?.RevealSearchHit(hit, OnPrerequisiteFinished) ?? prerequisiteNotice) is { } notice)
                {
                    SearchNotice.Text = notice;
                    SearchNotice.Visibility = Visibility.Visible;
                }
            }

            void OnPrerequisiteFinished(bool confirmed)
            {
                if (!IsCurrent()) return;
                SearchNotice.Visibility = Visibility.Collapsed;
                if (confirmed) Reveal();
            }

            bool IsCurrent() => !_closed && IsVisible && IsActive && request == _searchRequest &&
                                RootNavigation.SelectedItem?.TargetPageType == pageType;
        }

        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseDown(e);
            if (QuickSheet.IsVisible && !IsSearchPopupOrigin(e.OriginalSource as DependencyObject, QuickAppearance, QuickSheet))
                CloseQuickSheet();
            if (!SearchPopup.IsOpen) return;

            var origin = e.OriginalSource as DependencyObject;
            if (IsSearchPopupOrigin(origin, SearchSurface, SearchPopup.Child)) return;

            SearchPopup.IsOpen = false;
            // Let WPF finish routing natural focus for this press first: if a focusable control
            // (button, switch, nav item) received focus on the first click we leave it alone;
            // if a blank surface, text, container control (SettingsRow/NavigationView/ScrollViewer),
            // or disabled control did not take focus, CancelSearch safely hands focus back to the
            // page so Ctrl+F and Tab stay active without leaving the search caret stuck.
            if (SearchInput.IsKeyboardFocusWithin)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (!_closed && !SearchPopup.IsOpen && SearchInput.IsKeyboardFocusWithin)
                        DismissSearchFromPointer();
                }));
            }
        }

        // Clicking away must not scroll an off-screen previous editor back into view.
        private void DismissSearchFromPointer()
        {
            _focusBeforeSearch = null;
            if (RootContentDialog.Content is null) CancelSearch();
            else SearchPopup.IsOpen = false;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            CloseQuickSheet();
            SearchPopup.IsOpen = false;
            if (RootContentDialog.Content is ContentDialog dialog) dialog.Hide();
            base.OnClosing(e);
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            CloseQuickSheet();
            if (SearchPopup.IsOpen)
                SearchPopup.IsOpen = false;

            // Move logical focus off SearchInput even if WM_KILLFOCUS already closed SearchPopup
            // before WM_ACTIVATE(WA_INACTIVE) (or if SearchInput kept focus with popup closed),
            // so Alt+Tabbing back never re-triggers OnSearchGotFocus and pops SearchPopup back open.
            if (SearchInput.IsKeyboardFocusWithin || ReferenceEquals(FocusManager.GetFocusedElement(this), SearchInput))
            {
                IInputElement target = RootNavigation.SelectedItem is UIElement { IsVisible: true, IsEnabled: true } tab
                    ? tab
                    : RootNavigation;
                FocusManager.SetFocusedElement(this, target);
            }
        }

        internal static bool IsSearchPopupOrigin(DependencyObject? origin, DependencyObject searchSurface, DependencyObject? popupChild)
        {
            for (var current = origin; current is not null; current = GetParentObject(current))
            {
                if (ReferenceEquals(current, searchSurface) || (popupChild is not null && ReferenceEquals(current, popupChild)))
                    return true;
            }
            return false;
        }

        private static DependencyObject? GetParentObject(DependencyObject current) => current switch
        {
            Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current),
            _ => LogicalTreeHelper.GetParent(current)
        };

        protected override void OnPreviewGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnPreviewGotKeyboardFocus(e);
            if (SearchNotice is { Visibility: Visibility.Visible })
                SearchNotice.Visibility = Visibility.Collapsed;
        }

        /// <summary>显示设置原名和所在路径。/ Shows the setting title and its location.</summary>
        private sealed class SettingsSearchSuggestion
        {
            public SettingsSearchSuggestion(SettingsSearchHit hit, bool browsing)
            {
                Hit = hit;
                SubtitleVisibility = browsing ? Visibility.Collapsed : Visibility.Visible;
            }

            public Visibility SubtitleVisibility { get; }

            /// <summary>命中的分组。/ The matched group.</summary>
            public SettingsSearchHit Hit { get; }

            /// <summary>主文案。/ Primary line.</summary>
            public string Title => Hit.Title;

            /// <summary>副文案。/ Secondary line.</summary>
            public string Subtitle => string.IsNullOrWhiteSpace(Hit.Description) ? Hit.PageTitle
                : Translations.Format("Settings.Search.Suggestion.Title", Hit.PageTitle, Hit.Description);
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

        protected override Size ArrangeOverride(Size bounds)
        {
            // 窗口变窄时换行也会推走按钮。先确认它原本完整可见，避免拉回主动滚走的页面。
            // Wrapping alone can push a button out. Ignore focus already scrolled away before layout.
            if ((bounds.Width >= RenderSize.Width && bounds.Height >= RenderSize.Height) ||
                !IsActive || !IsKeyboardFocusWithin || Keyboard.FocusedElement is not FrameworkElement owner ||
                VisiblePageViewport(owner) is not { } viewport)
                return base.ArrangeOverride(bounds);

            var offset = viewport.VerticalOffset;
            var result = base.ArrangeOverride(bounds);
            if (owner.IsKeyboardFocused && owner.IsVisible)
                RevealClippedFocus(owner, viewport, offset);
            return result;
        }

        internal static ScrollContentPresenter? VisiblePageViewport(FrameworkElement owner)
        {
            for (var parent = VisualTreeHelper.GetParent(owner); parent != null; parent = VisualTreeHelper.GetParent(parent))
            {
                if (parent is ScrollContentPresenter viewport)
                    return viewport.TemplatedParent is System.Windows.Controls.ScrollViewer { Name: "PageScroll" } &&
                           FitsViewport(owner, viewport) ? viewport : null;
            }
            return null;
        }

        internal static void RevealClippedFocus(FrameworkElement owner, ScrollContentPresenter viewport, double previousOffset)
        {
            if (viewport.VerticalOffset != previousOffset || !viewport.IsAncestorOf(owner) ||
                owner.ActualHeight > viewport.ActualHeight || FitsViewport(owner, viewport))
                return;

            // 单个操作和说明一起显示。大行和嵌套编辑器只保证控件本身可见。
            // Keep a single action with its label. Tall rows and nested editors use the control alone.
            var target = owner.Parent is SettingsRow row && row.ActualHeight <= viewport.ActualHeight
                ? row : owner;
            viewport.MakeVisible(target, new Rect(target.RenderSize));
        }

        private static bool FitsViewport(FrameworkElement owner, ScrollContentPresenter viewport)
        {
            var top = owner.TranslatePoint(new Point(), viewport).Y;
            return top >= -1 && top + owner.ActualHeight <= viewport.ActualHeight + 1;
        }

        private void FitToMonitor(bool force = false, bool keepVisible = false)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (_closed || hwnd == IntPtr.Zero) return;
            var monitorHandle = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (!force && !keepVisible && _sizingMonitor == monitorHandle) return;
            var monitor = MonitorUtil.GetMonitor(hwnd);
            if (monitor.workArea.Width <= 0 || monitor.workArea.Height <= 0 || monitor.dpiX == 0 || monitor.dpiY == 0) return;
            _sizingMonitor = monitorHandle;
            var width = monitor.workArea.Width * 96 / monitor.dpiX;
            var height = monitor.workArea.Height * 96 / monitor.dpiY;
            MinWidth = Math.Min(_normalMinimum.Width, width);
            MinHeight = Math.Min(_normalMinimum.Height, height);
            MaxWidth = width;
            MaxHeight = height;

            // Both rectangles are in physical screen pixels, even on negative-origin and mixed-DPI monitors.
            // Only correct on first show and work-area changes. Never pull a window back during a drag.
            if (!keepVisible || WindowState != WindowState.Normal ||
                !NativeMethods.GetWindowRect(hwnd, out var bounds)) return;
            var (x, y) = FitOrigin(bounds, monitor.workArea);
            if (x != bounds.Left || y != bounds.Top)
                NativeMethods.SetWindowPos(hwnd, 0, x, y, 0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        internal static (int X, int Y) FitOrigin(NativeMethods.RECT bounds, Rect work)
        {
            int rightmost = (int)work.Right - (bounds.Right - bounds.Left);
            int lowest = (int)work.Bottom - (bounds.Bottom - bounds.Top);
            // A size reduction may still be pending. Pin the oversized axis to the nearest work-area start.
            return (Math.Max((int)work.Left, Math.Min(bounds.Left, rightmost)),
                    Math.Max((int)work.Top, Math.Min(bounds.Top, lowest)));
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            if (_captionSource != null || PresentationSource.FromVisual(this) is not HwndSource source) return;
            _captionSource = source;
            source.AddHook(ObserveCaptionPress);
        }

        private void OnCaptionHitTest(object? sender, HwndProcEventArgs e) => RouteAppearanceButton(QuickAppearance, e);

        // WPF UI treats the entire title rectangle as draggable, including this
        // sibling button. Only claim its actual on-screen hit box, never the
        // adjacent native caption buttons or the margins used to resize.
        internal static void RouteAppearanceButton(FrameworkElement button, HwndProcEventArgs e)
        {
            const int wmNcHitTest = 0x0084, htClient = 1;
            if (e.Message != wmNcHitTest || e.Handled || !button.IsVisible || !button.IsHitTestVisible ||
                PresentationSource.FromVisual(button) is not HwndSource source || source.Handle != e.HWND) return;
            var point = button.PointFromScreen(new Point(unchecked((short)e.LParam), unchecked((short)(e.LParam >> 16))));
            if (point.X < 0 || point.Y < 0 || point.X >= button.ActualWidth || point.Y >= button.ActualHeight) return;
            e.ReturnValue = htClient;
            e.Handled = true;
        }

        // Caption input is non-client input. Observe its press state and leave all actions and Snap hit tests to TitleBar.
        private IntPtr ObserveCaptionPress(IntPtr hwnd, int message, IntPtr hit, IntPtr position, ref bool handled)
        {
            if (message == NativeMethods.WM_DISPLAYCHANGE)
                Dispatcher.InvokeAsync(() => FitToMonitor(keepVisible: true));
            const int nonClientDown = 0xA1, nonClientRightDown = 0xA4, nonClientUp = 0xA2, nonClientLeave = 0x2A2;
            const int cancelMode = 0x1F, captureChanged = 0x215, activateApp = 0x1C;
            if (message is nonClientDown or nonClientRightDown && SearchPopup.IsOpen)
                DismissSearchFromPointer();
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

        private void SaveStatusChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(RefreshSaveStatus);

        internal async Task<SettingsPersistenceService.UserExitChoice> ConfirmUnsavedExitAsync(bool pendingRead)
        {
            if (RootContentDialog.Content != null || _closed) return SettingsPersistenceService.UserExitChoice.KeepOpen;
            var dialog = new ContentDialog(RootContentDialog)
            {
                Title = Translations.Get("Settings.Exit.Unsaved"),
                Content = new System.Windows.Controls.TextBlock
                {
                    Text = Translations.Get(pendingRead ? "Settings.Exit.ReadPending" : "Settings.Exit.WriteFailed"),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = Translations.Get("Settings.Exit.Retry"),
                SecondaryButtonText = Translations.Get("Settings.Exit.Anyway"),
                CloseButtonText = Translations.Get("Settings.Exit.Stay"),
                DefaultButton = ContentDialogButton.Close
            };
            dialog.SetResourceReference(StyleProperty, "AfSettingsDialogStyle");
            var choice = await dialog.ShowAsync(CancellationToken.None);
            if (_closed) return SettingsPersistenceService.UserExitChoice.KeepOpen;
            return choice switch
            {
                ContentDialogResult.Primary => SettingsPersistenceService.UserExitChoice.Retry,
                ContentDialogResult.Secondary => SettingsPersistenceService.UserExitChoice.ExitAnyway,
                _ => SettingsPersistenceService.UserExitChoice.KeepOpen
            };
        }

        private void RefreshSaveStatus()
        {
            if (_closed) return;
            bool waiting = _store.IsStartupReadPending;
            bool defaultsPending = _store.IsUserDefaultsReadPending;
            // Navigation pages skip the window's resource scope, just as for the shared palette.
            Application.Current.Resources["AfSettingsResetAvailable"] = CanRestoreDefaults;
            bool needsRetry = _store.SaveFailed || defaultsPending || waiting;
            string? recovery = ViewModel.RecoveryNoticeKey(_store.RecoverySource, waiting);
            if (recovery is not null)
                RecoveryNotice.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "Loc." + recovery);
            if (needsRetry)
                SaveWarningText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
                    waiting ? "Loc.Settings.Save.ReadPending" :
                    !defaultsPending ? "Loc.Settings.Save.Failed" :
                    _store.IsUserDefaultsDamaged ? (_store.SaveFailed
                        ? "Loc.Settings.Save.DefaultsDamagedAndWritePending" : "Loc.Settings.Save.DefaultsDamaged") :
                    _store.SaveFailed ? "Loc.Settings.Save.DefaultsAndWritePending" : "Loc.Settings.Save.DefaultsPending");
            RetrySave.SetResourceReference(ContentControl.ContentProperty,
                waiting || defaultsPending ? "Loc.Settings.Save.RetryRead" : "Loc.Settings.Save.Retry");
            SaveWarningRow.Visibility = needsRetry ? Visibility.Visible : Visibility.Collapsed;
            SaveWarningRow.Margin = recovery is null ? default : new Thickness(0, 0, 0, 6);
            ReviewDefaults.Visibility = !waiting && _store.IsUserDefaultsDamaged ? Visibility.Visible : Visibility.Collapsed;
            RecoveryActions.Visibility = recovery is not null ? Visibility.Visible : Visibility.Collapsed;
            SaveWarning.Visibility = needsRetry || recovery is not null ? Visibility.Visible : Visibility.Collapsed;

            if (!defaultsPending)
            {
                _defaultsRetry?.Stop();
                _defaultsReadAttempts = 0;
            }
            else if (_defaultsRetry is not { IsEnabled: true } &&
                     SettingsPersistenceService.RetryDelay(_defaultsReadAttempts) is { } delay)
            {
                // Only an open settings session needs the defaults. Bound the retry budget as for settings.json.
                _defaultsReadAttempts++;
                if (_defaultsRetry is null)
                {
                    _defaultsRetry = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
                    _defaultsRetry.Tick += RetryDefaults;
                }
                _defaultsRetry.Interval = delay;
                _defaultsRetry.Start();
            }
        }

        private void ReviewDefaults_Click(object sender, RoutedEventArgs e) =>
            NavigateToSetting("About.Row.ClearDefaults.Title");

        private void ReviewAccounts_Click(object sender, RoutedEventArgs e) =>
            NavigateToSetting("Media.QQMusicFavorite.QrLogin.Title");

        private void ReviewShortcuts_Click(object sender, RoutedEventArgs e) =>
            NavigateToSetting("Media.QuickLaunch.Browse");

        private void DismissRecovery_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.DismissRecovery();
            RefreshSaveStatus();
            if (!RetrySave.IsVisible || !RetrySave.Focus()) RootNavigation.Focus();
        }

        private void RetryDefaults(object? sender, EventArgs e)
        {
            _defaultsRetry?.Stop();
            if (_closed) return;
            _store.RetryUserDefaultsRead();
            RefreshSaveStatus();
        }

        private async void RetrySave_Click(object sender, RoutedEventArgs e)
        {
            RetrySave.IsEnabled = false;
            try
            {
                _store.RetryUserDefaultsRead();
                if (_store.SaveFailed) await _store.FlushAsync();
            }
            finally
            {
                if (!_closed)
                {
                    RetrySave.IsEnabled = true;
                    RefreshSaveStatus();
                }
            }
        }

        private void OnSettingsClosed(object? sender, EventArgs e)
        {
            _closed = true;
            _defaultsRetry?.Stop();
            if (RootContentDialog.Content is ContentDialog dialog) dialog.Hide();
            _captionSource?.RemoveHook(ObserveCaptionPress);
            _captionSource = null;
            TitleBar.WndProcInvoked -= OnCaptionHitTest;
            _media.SnapshotChanged -= OnPreviewChanged;
            SettingsManager.SettingsChanged -= OnSettingsChanged;
            _store.SaveStatusChanged -= SaveStatusChanged;
            ApplicationThemeManager.Changed -= OnThemeChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
            HardwarePerformanceTierPolicy.TierChanged -= OnGlassPolicyChanged;
            RenderCapability.TierChanged -= OnGlassPolicyChanged;
            _appIconService.IconChanged -= OnApplicationIconChanged;
            _updates.UpdateStateChanged -= OnUpdateStateChanged;
            Translations.LanguageChanged -= OnLanguageChanged;
            _surfaceEdits?.Clear();
            _surfaceEdits = null;
            ViewModel.UpdatePreview(null);
            _sectionStrip = null;
            UpdateSectionIndex();
            RootNavigation.Navigated -= OnPageNavigated;
            RootNavigation.SizeChanged -= NavigationSizeChanged;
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
                if (_closed) return;
                ApplyUpdateNavBadge(_updates.CurrentState);
                SearchNotice.Visibility = Visibility.Collapsed;
                RefreshSearchResults();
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
            DispatcherHelper.Run(Dispatcher, () => _surfaceEdits?.ObserveExternalChange(e));
            if (e.PropertyName is null or nameof(AppSettings.Appearance) or nameof(AppSettings.FullPanelPresentation))
                Dispatcher.InvokeAsync(RefreshGlass);
        }

        private void OnThemeChanged(ApplicationTheme theme, Color accent) => Dispatcher.InvokeAsync(RefreshGlass);

        private void OnGlassPolicyChanged(object? sender, EventArgs e) =>
            Dispatcher.InvokeAsync(() => { if (!_closed && QuickSheet.IsVisible) RefreshQuickGlass(); });

        private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
                OnGlassPolicyChanged(sender, e);
            if (e.PropertyName == nameof(SystemParameters.HighContrast)) Dispatcher.InvokeAsync(RefreshGlass);
            if (e.PropertyName == nameof(SystemParameters.WorkArea)) Dispatcher.InvokeAsync(() => FitToMonitor(keepVisible: true));
        }

        // WPF Page can resolve dynamic resources directly from the application. Share the
        // window layer with each scoped page, without tinting detached players or popups.
        private void OnPageNavigated(NavigationView sender, NavigatedEventArgs args)
        {
            CloseQuickSheet();
            // Reuse the page's own translated anchors and scroll state. The
            // index belongs to the active editor, never the previous page.
            _sectionStrip = args.Page is DisplayModesPage or AppearancePage or LyricsPage or
                InteractionPage or ApplicationPage or ExtraFeaturesPage or AboutPage &&
                args.Page is System.Windows.Controls.Page { Content: DependencyObject content }
                ? FindDescendant<SettingsGroupStrip>(content)
                : null;
            UpdateSectionIndex();
            // SelectedItem itself does not notify. Bind to the live item's
            // translated content so a language change also updates the title.
            if (sender.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(item =>
                    item.TargetPageType == args.Page?.GetType()) is { } current)
                CurrentPageTitle.SetBinding(System.Windows.Controls.TextBlock.TextProperty,
                    new System.Windows.Data.Binding(nameof(current.Content)) { Source = current });
            if (args.Page is FrameworkElement page && !page.Resources.MergedDictionaries.Contains(_windowGlass))
                page.Resources.MergedDictionaries.Add(_windowGlass);
        }

        private void RefreshGlass()
        {
            if (_closed) return;
            var theme = SettingsGlassPalette.ResolveSurfaceTheme(ViewModel.PreviewArtwork, followCardPolarity: false);
            var highContrast = SystemParameters.HighContrast;
            bool fallback = highContrast || (AppliedBackdrop.Mode == ApplicationBackdropMode.FluentSolid &&
                AppliedBackdrop.NoticeKey != null);
            if (QuickSheet.IsVisible) SyncQuickSheet(theme.IsDark);
            bool glassEnabled = SettingsManager.Current.Appearance.SettingsGlassEnabled;
            var key = (theme.Surface, theme.Accent, theme.IsDark, highContrast, fallback, glassEnabled);
            if (_lastPalette == key) return;

            bool updateMaterial = _lastPalette is not { } previous || previous.Dark != theme.IsDark || previous.Fallback != fallback ||
                previous.Glass != glassEnabled;
            _lastPalette = key;
            // WPF Pages and hosted menus resolve dynamic brushes through the application resource scope.
            SettingsGlassPalette.ApplyWorkspace(Application.Current.Resources, theme.Surface, theme.Accent, theme.IsDark, highContrast);
            // Only the player samples depend on the cover. Keep the window's neutral
            // surfaces and any current selection animation in place on a track change.
            if (!updateMaterial) return;
            var layers = _windowGlass.MergedDictionaries;
            var glass = SettingsGlassPalette.CreateWindowGlass(theme.IsDark, fallback, glassEnabled);
            if (layers.Count == 0) layers.Add(glass);
            else layers[0] = glass;
            if (QuickSheet.IsVisible) RefreshQuickGlass();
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
