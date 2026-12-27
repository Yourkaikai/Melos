using AFMediaBar.Classes.Models;
using AFMediaBar.Resources;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AFMediaBar.ViewModels.Pages;

/// <summary>用同一句原文和译文对照卡片与胶囊。 / Compare both surfaces using the same lyric and translation.</summary>
public readonly record struct LyricSettingsExample(string Sung, string Unsung, string Translation, string Capsule, string Next)
{
    public string Primary => Sung + Unsung;
    public string SecondRow { get; init; } = string.Empty;
    public bool ShowSecondRow => SecondRow.Length != 0;
    public string InlinePreview => string.IsNullOrEmpty(Next) ? string.Empty : "\u2002–\u2002" + Next;

    internal static LyricSettingsExample Create(LyricsLanguageMode mode, bool lyrics, bool next)
    {
        var start = Translations.Get("Settings.Preview.Sung");
        var end = Translations.Get("Settings.Preview.Unsung");
        var current = new LyricLine(0, 4, start + end) { Translation = Translations.Get("Settings.Preview.BilingualLine") };
        var following = new LyricLine(4, 7, Translations.Get("Settings.Preview.NextOriginal")) { Translation = Translations.Get("Settings.Preview.Next") };
        var card = LyricLanguagePresentationPolicy.ResolveLine(current, LyricLanguagePresentationPolicy.OutsideCapsule(mode));
        var capsule = lyrics ? LyricLanguagePresentationPolicy.ResolveLine(current, mode).PrimaryText
            : Translations.Get("Settings.Preview.Track") + " · Melos";
        return new(start, end, card.SecondaryText, capsule,
            LyricLanguagePresentationPolicy.ResolveCapsuleNextPreview(following, mode, next && lyrics));
    }
}

/// <summary>歌词呈现、取词来源与对齐设置。 / Lyric presentation, retrieval sources, and alignment settings.</summary>
public partial class LyricsViewModel : ObservableObject
{
    private readonly LocalizationService _localization;

    // 与 ExtraFeaturesViewModel 同理：设置写入可能来自后台线程，而来源列表与第二行列表绑定到界面，
    // 跨线程改它们会被 WPF 的 CollectionView 拒绝，因此重建 MUST 回到 UI 线程。
    // For the same reason as in ExtraFeaturesViewModel: a settings write can come from a background thread, while the source list
    // and the second-line list are bound to the interface, and mutating them across threads is refused by WPF's CollectionView, so
    // rebuilding MUST come back to the UI thread.
    private readonly Dispatcher _dispatcher = DispatcherHelper.Current;
    private bool _isRefreshing;

    /// <summary>
    /// 本视图模型正在写来源设置：写回会同步触发设置变更事件，若此时重建列表，用户刚点的那一行会被换掉（焦点丢失、行闪一下）。
    /// This view model is writing the source settings: the write publishes a settings change synchronously, and rebuilding the list
    /// then would replace the very row the user just clicked (focus lost, the row flickers).
    /// </summary>
    private bool _isSavingSources;
    private bool _isSavingSecondaryLine;

    /// <summary>
    /// 创建歌词页视图模型。
    /// Creates the lyrics page view model.
    /// </summary>
    /// <param name="localization">语言服务，用于在语言变化时重建来源显示名 / Localization service, used to rebuild source display names after a language change.</param>
    public LyricsViewModel(LocalizationService localization)
    {
        _localization = localization;
        SettingsManager.SettingsChanged += OnSettingsChanged;
        _localization.LanguageChanged += OnLanguageChanged;
        RefreshSourceEntries();
        RefreshSecondaryLineEntries();
        RefreshSeparatorEntries();
    }

    public LyricSettingsExample Example
    {
        get
        {
            var sample = LyricSettingsExample.Create(LanguageMode, LyricsEnabled, CapsuleNextLinePreviewEnabled || CanConfigureSecondary);
            if (!CanConfigureSecondary) return sample;
            string second = LyricsSecondaryLinePolicy.Resolve(SettingsManager.Current.LyricsSecondaryLine,
                sample.Next, LanguageMode == LyricsLanguageMode.Bilingual ? sample.Translation : null,
                LanguageMode == LyricsLanguageMode.Bilingual ? "/ðə wɪnd drɪfts baɪ/" : null);
            return sample with { SecondRow = second, Next = second.Length > 0 || !CapsuleNextLinePreviewEnabled ? string.Empty : sample.Next };
        }
    }

    // The expanded card stays left-aligned. The horizontal capsule falls back to
    // the independent title/artist alignment when it isn't showing a lyric.
    public string LyricPreviewAlignment => TextAlignment.ToString();
    public string CapsulePreviewAlignment => LyricsEnabled
        ? LyricPreviewAlignment : SettingsManager.Current.TaskbarExperience.MediaTextAlignment.ToString();

    public bool LyricsEnabled { get => SettingsManager.Current.LyricsEnabled; set { SettingsManager.SetLyricsEnabled(value); RaiseAll(); } }
    public bool TwoLineLyricsEnabled { get => SettingsManager.Current.TwoLineLyricsEnabled; set { SettingsManager.SetTwoLineLyricsEnabled(value); RaiseAll(); } }
    /// <summary>是否在任务栏横向胶囊中显示浅色下句预告。/ Whether the horizontal taskbar capsule shows the dimmed inline next-line preview.</summary>
    public bool CapsuleNextLinePreviewEnabled
    {
        get => SettingsManager.Current.CapsuleNextLinePreviewEnabled;
        set { SettingsManager.SetCapsuleNextLinePreviewEnabled(value); OnPropertyChanged(); }
    }
    /// <summary>歌词显示模式，「优先中文」仅用于任务栏胶囊。/ Lyric language preference. Chinese first applies only to the taskbar capsule.</summary>
    public LyricsLanguageMode LanguageMode
    {
        get => SettingsManager.Current.LyricsLanguageMode;
        set { SettingsManager.SetLyricsLanguageMode(value); OnPropertyChanged(); }
    }
    /// <summary>是否在展开卡片中启用 3D 光学柱面歌词滚轮。/ Whether the expanded card 3D optical cylinder lyric drum is enabled.</summary>
    public bool LyricDrumEnabled
    {
        get => SettingsManager.Current.FullPanelPresentation.LyricDrumEnabled;
        set
        {
            var current = SettingsManager.Current.FullPanelPresentation;
            if (current.LyricDrumEnabled == value) return;
            SettingsManager.SetFullPanelPresentationSettings(current with { LyricDrumEnabled = value });
            OnPropertyChanged();
        }
    }
    /// <summary>第二行顺序的可读描述（"翻译 → 音译 → 下一句"），与列表内容同步更新。/ A readable description of the second-line order ("translation, romanization, next line"), kept in step with the list.</summary>
    public string SecondaryLineOrderText => string.Join(
        " → ",
        SecondaryLineEntries.Select(entry => entry.DisplayName));

    /// <summary>
    /// 第二行歌词的来源顺序（列表顺序即优先级）。界面用带上下移按钮的列表调整它，与来源列表同一套写法。
    /// Source order of the second lyric line, where the list order is the priority. The interface adjusts it with a list carrying per-row move
    /// buttons, exactly like the source list.
    /// </summary>
    public ObservableCollection<LyricsSecondaryLineSettingItem> SecondaryLineEntries { get; } = [];
    public LyricsTextAlignment TextAlignment { get => SettingsManager.Current.LyricsTextAlignment; set => SettingsManager.SetLyricsTextAlignment(value); }

    /// <summary>是否启用逐字擦亮。/ Whether syllable highlighting is enabled.</summary>
    public bool SyllableHighlightEnabled
    {
        get => SettingsManager.Current.LyricsSyllableHighlightEnabled;
        set { SettingsManager.SetLyricsSyllableHighlightEnabled(value); RaiseAll(); }
    }

    /// <summary>启用逐字擦亮时底色层（未唱部分）的不透明度百分比。/ Opacity percentage of the base (unsung) layer while highlighting is on.</summary>
    public int UnsungOpacityPercent
    {
        get => SettingsManager.Current.LyricsUnsungOpacityPercent;
        set
        {
            SettingsManager.SetLyricsUnsungOpacityPercent(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(UnsungOpacityText));
            OnPropertyChanged(nameof(PreviewUnsungOpacity));
        }
    }

    public double PreviewUnsungOpacity => SyllableHighlightEnabled ? UnsungOpacityPercent / 100d : 1d;

    /// <summary>不透明度的读数文本。/ The opacity readout text.</summary>
    public string UnsungOpacityText => $"{UnsungOpacityPercent}%";

    /// <summary>是否丢弃作者、作曲、制作等信息行。/ Whether credit lines are dropped.</summary>
    public bool InfoLineFilterEnabled
    {
        get => SettingsManager.Current.LyricsInfoLineFilterEnabled;
        set { SettingsManager.SetLyricsInfoLineFilterEnabled(value); OnPropertyChanged(); }
    }

    /// <summary>搜索型来源的匹配严格度。/ Match strictness for search-based sources.</summary>
    public LyricsMatchStrictness MatchStrictness
    {
        get => SettingsManager.Current.LyricsMatchStrictness;
        set { SettingsManager.SetLyricsMatchStrictness(value); OnPropertyChanged(); }
    }

    /// <summary>取词来源列表，顺序即优先级。/ The retrieval source list, whose order is the priority.</summary>
    public ObservableCollection<LyricsSourceSettingItem> SourceEntries { get; } = [];

    /// <summary>是否一个来源都没启用：此时不会请求任何歌词服务，页面用提示条说明后果。
    /// Whether no source is enabled: no lyric service is contacted then, and a callout on the page states that consequence.</summary>
    public bool IsEverySourceDisabled => SourceEntries.Count > 0 && SourceEntries.All(entry => !entry.IsEnabled);

    public bool CanConfigureTwoLine => LyricsEnabled;
    public bool CanConfigureSecondary => LyricsEnabled && TwoLineLyricsEnabled;

    /// <summary>未唱部分不透明度只在启用逐字擦亮时可用：没有擦亮时它没有作用对象。/ The unsung opacity only applies while highlighting is on.</summary>
    public bool CanConfigureUnsungOpacity => LyricsEnabled && SyllableHighlightEnabled;

    public void ResetLyrics() => SettingsManager.ResetLyrics();

    private void OnSettingsChanged(object? sender, SettingsChangedEventArgs e)
    {
        // 重建绑定列表的动作全部回到 UI 线程（写设置的一方可能在后台线程上）。
        // Everything that rebuilds a bound list goes back to the UI thread (whoever writes the settings may be on a background one).
        if (!_dispatcher.CheckAccess())
        {
            DispatcherHelper.Run(_dispatcher, () => OnSettingsChanged(sender, e));
            return;
        }

        if (e.ResetScope is SettingsResetScope.Lyrics or SettingsResetScope.All ||
            e.ResetScope is null && e.PropertyName is null)
        {
            RefreshSourceEntries();
            RefreshSecondaryLineEntries();
            RefreshSeparatorEntries();
            RaiseAll();
            return;
        }

        if (e.PropertyName == nameof(AppSettings.LyricsSource) && !_isSavingSources)
        {
            RefreshSourceEntries();
        }

        if (e.PropertyName == nameof(AppSettings.LyricsSecondaryLine) && !_isSavingSecondaryLine)
        {
            RefreshSecondaryLineEntries();
        }

        if (e.PropertyName == nameof(AppSettings.LyricsArtistSeparators) && !_isSavingSeparators)
        {
            RefreshSeparatorEntries();
        }

        if (e.PropertyName is nameof(AppSettings.LyricsLanguageMode) or nameof(AppSettings.CapsuleNextLinePreviewEnabled)
            or nameof(AppSettings.LyricsEnabled) or nameof(AppSettings.TwoLineLyricsEnabled) or nameof(AppSettings.LyricsSecondaryLine))
            OnPropertyChanged(nameof(Example));

        if (e.PropertyName is nameof(AppSettings.LyricsEnabled) or nameof(AppSettings.TwoLineLyricsEnabled)
            or nameof(AppSettings.LyricsSyllableHighlightEnabled) or nameof(AppSettings.LyricsUnsungOpacityPercent)
            or nameof(AppSettings.LyricsInfoLineFilterEnabled) or nameof(AppSettings.LyricsMatchStrictness))
            RaiseAll();
        if (e.PropertyName == nameof(AppSettings.LyricsTextAlignment))
        {
            OnPropertyChanged(nameof(TextAlignment));
            OnPropertyChanged(nameof(LyricPreviewAlignment));
        }
        if (e.PropertyName is null or nameof(AppSettings.LyricsEnabled) or nameof(AppSettings.LyricsTextAlignment)
            or nameof(AppSettings.TaskbarExperience))
            OnPropertyChanged(nameof(CapsulePreviewAlignment));

        if (e.PropertyName is nameof(AppSettings.LyricsLanguageMode) or nameof(AppSettings.CapsuleNextLinePreviewEnabled)
            or nameof(AppSettings.FullPanelPresentation))
        {
            OnPropertyChanged(nameof(LanguageMode));
            OnPropertyChanged(nameof(CapsuleNextLinePreviewEnabled));
            OnPropertyChanged(nameof(LyricDrumEnabled));
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Example));
        RefreshSourceEntries();
        RefreshSecondaryLineEntries();
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(Example));
        OnPropertyChanged(nameof(LyricsEnabled)); OnPropertyChanged(nameof(TwoLineLyricsEnabled));
        OnPropertyChanged(nameof(CapsuleNextLinePreviewEnabled)); OnPropertyChanged(nameof(LanguageMode));
        OnPropertyChanged(nameof(LyricDrumEnabled));
        OnPropertyChanged(nameof(TextAlignment));
        OnPropertyChanged(nameof(LyricPreviewAlignment));
        OnPropertyChanged(nameof(CapsulePreviewAlignment));
        OnPropertyChanged(nameof(SyllableHighlightEnabled)); OnPropertyChanged(nameof(UnsungOpacityPercent));
        OnPropertyChanged(nameof(UnsungOpacityText)); OnPropertyChanged(nameof(PreviewUnsungOpacity));
        OnPropertyChanged(nameof(InfoLineFilterEnabled));
        OnPropertyChanged(nameof(MatchStrictness));
        OnPropertyChanged(nameof(CanConfigureTwoLine)); OnPropertyChanged(nameof(CanConfigureSecondary));
        OnPropertyChanged(nameof(CanConfigureUnsungOpacity)); OnPropertyChanged(nameof(IsEverySourceDisabled));
    }

    /// <summary>
    /// 按设置重建来源列表（保留用户顺序），并挂上变更回调。
    /// Rebuilds the source list from the settings while keeping the user's order, and wires the change callback.
    ///
    /// 列表始终包含全部已知来源：只列出已启用的话，用户关掉一个来源后它就从这个界面上消失、再也开不回来。顺序是"已启用的
    /// 按用户顺序在前，其余按默认顺序在后"。
    /// The list always contains every known source: listing only the enabled ones would make a source the user turned off disappear
    /// from this page and become impossible to turn back on. The order is "enabled ones in the user's order first, the rest in the
    /// default order after them".
    /// </summary>
    private void RefreshSourceEntries()
    {
        _isRefreshing = true;
        try
        {
            var enabledIds = SettingsManager.Current.LyricsSource.Normalize().EnabledSourceIds;
            var enabled = enabledIds is null
                ? null
                : new HashSet<string>(enabledIds, StringComparer.Ordinal);

            var order = new List<string>(LyricsSourceCatalog.DefaultOrder.Count);
            if (enabledIds is { Count: > 0 })
            {
                foreach (var id in enabledIds)
                {
                    if (LyricsSourceCatalog.IsKnown(id) && !order.Contains(id, StringComparer.Ordinal))
                    {
                        order.Add(id);
                    }
                }
            }

            foreach (var id in LyricsSourceCatalog.DefaultOrder)
            {
                if (!order.Contains(id, StringComparer.Ordinal))
                {
                    order.Add(id);
                }
            }

            foreach (var entry in SourceEntries)
            {
                entry.EnabledChanged -= OnSourceEnabledChanged;
            }

            SourceEntries.Clear();
            foreach (var sourceId in order)
            {
                // 未配置（null）时全部来源都是开启的；配置过之后，列表里没有的 id 视为关闭。
                // While nothing is configured (null) every source is on; once something is configured, an id missing from the list
                // counts as off.
                var isEnabled = enabled?.Contains(sourceId) ?? true;
                var entry = new LyricsSourceSettingItem(sourceId, isEnabled);
                entry.EnabledChanged += OnSourceEnabledChanged;
                SourceEntries.Add(entry);
            }

            OnPropertyChanged(nameof(SourceEntries));
            OnPropertyChanged(nameof(IsEverySourceDisabled));
            NotifySourceOrderChanged();
        }
        finally { _isRefreshing = false; }
    }

    private void OnSourceEnabledChanged(LyricsSourceSettingItem item)
    {
        if (_isRefreshing)
        {
            return;
        }

        SaveSourceEntries();
    }

    /// <summary>
    /// 把列表状态写回设置：恰好是"全部来源按默认顺序"时写回"未配置"，让以后新增的来源自动生效。
    /// Writes the list state back into the settings: an exact "every source in the default order" is stored as "never configured", so
    /// a source added later takes effect on its own.
    /// </summary>
    private void SaveSourceEntries()
    {
        var ordered = SourceEntries.Where(entry => entry.IsEnabled).Select(entry => entry.SourceId).ToArray();
        var isDefaultOrder = ordered.Length == LyricsSourceCatalog.DefaultOrder.Count &&
                             ordered.SequenceEqual(LyricsSourceCatalog.DefaultOrder, StringComparer.Ordinal);
        var settings = new LyricsSourceSettings(isDefaultOrder ? null : ordered);

        _isSavingSources = true;
        try
        {
            SettingsManager.SetLyricsSourceSettings(settings);
        }
        finally
        {
            _isSavingSources = false;
        }

        OnPropertyChanged(nameof(IsEverySourceDisabled));
    }

    private static bool CanMove<T>(IList<T> entries, T? item, int offset, out int index) where T : class
    {
        index = item is null ? -1 : entries.IndexOf(item);
        return index >= 0 && index + offset >= 0 && index + offset < entries.Count;
    }

    private void NotifySourceOrderChanged()
    {
        MoveSourceUpCommand.NotifyCanExecuteChanged();
        MoveSourceDownCommand.NotifyCanExecuteChanged();
    }

    private bool CanMoveSourceUp(LyricsSourceSettingItem? item) => CanMove(SourceEntries, item, -1, out _);
    private bool CanMoveSourceDown(LyricsSourceSettingItem? item) => CanMove(SourceEntries, item, 1, out _);

    [RelayCommand(CanExecute = nameof(CanMoveSourceUp))]
    private void MoveSourceUp(LyricsSourceSettingItem? item) => MoveSource(item, -1);

    [RelayCommand(CanExecute = nameof(CanMoveSourceDown))]
    private void MoveSourceDown(LyricsSourceSettingItem? item) => MoveSource(item, 1);

    private void MoveSource(LyricsSourceSettingItem? item, int offset)
    {
        if (!CanMove(SourceEntries, item, offset, out var index))
            return;

        SourceEntries.Move(index, index + offset);
        NotifySourceOrderChanged();
        SaveSourceEntries();
    }

    // 分隔符编辑期间的防回流标志：写设置会同步触发 SettingsChanged，重建列表会把输入框里的
    // 中间状态打回去。与来源列表的 _isSavingSources 同一防线。
    // Re-entrancy guard while editing separators: writing settings synchronously raises SettingsChanged, and rebuilding the
    // list would slam the editor's in-progress state back. Same defence as the source list's _isSavingSources.
    private bool _isSavingSeparators;

    private string _newSeparatorText = string.Empty;

    /// <summary>新分隔符输入框的内容；纯编辑态，点「添加」时才落入设置。/ The new-separator box's content; purely an editing state that lands in settings only on "add".</summary>
    public string NewSeparatorText
    {
        get => _newSeparatorText;
        set { _newSeparatorText = value; OnPropertyChanged(); AddSeparatorCommand.NotifyCanExecuteChanged(); }
    }

    /// <summary>艺术家分隔符列表，顺序不参与优先级（切分按列表逐个轮番进行）。/ The artist-separator list; order carries no priority (splits run one separator after another).</summary>
    public ObservableCollection<ArtistSeparatorSettingItem> SeparatorEntries { get; } = [];

    /// <summary>输入框为空时禁用「添加」。 / Disable Add for a blank separator.</summary>
    private bool CanAddSeparator() => !string.IsNullOrWhiteSpace(NewSeparatorText);

    /// <summary>
    /// 追加一个分隔符：去重（Ordinal）后写回设置。重复项静默忽略——列表里已经有它，界面不变就是反馈。
    /// Appends one separator: deduplicated (Ordinal) and written back to settings. Duplicates are ignored silently — it is
    /// already in the list, and the unchanged interface is the feedback.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAddSeparator))]
    private void AddSeparator()
    {
        var value = NewSeparatorText.Trim();
        if (value.Length == 0 || SeparatorEntries.Any(entry => string.Equals(entry.Value, value, StringComparison.Ordinal)))
        {
            NewSeparatorText = string.Empty;
            return;
        }

        SeparatorEntries.Add(new ArtistSeparatorSettingItem(value));
        NewSeparatorText = string.Empty;
        SaveSeparatorEntries();
    }

    [RelayCommand]
    private void RemoveSeparator(ArtistSeparatorSettingItem? item)
    {
        if (item is null || !SeparatorEntries.Remove(item))
        {
            return;
        }

        SaveSeparatorEntries();
    }

    private void SaveSeparatorEntries()
    {
        _isSavingSeparators = true;
        try
        {
            SettingsManager.SetLyricsArtistSeparators(new ArtistSeparatorSettings(SeparatorEntries.Select(entry => entry.Value).ToArray()));
        }
        finally
        {
            _isSavingSeparators = false;
        }
        if (SeparatorEntries.Count == 0) RefreshSeparatorEntries();
    }

    /// <summary>按设置重建分隔符列表。/ Rebuilds the separator list from the settings.</summary>
    private void RefreshSeparatorEntries()
    {
        SeparatorEntries.Clear();
        foreach (var separator in SettingsManager.Current.LyricsArtistSeparators.Normalize().Separators ?? [])
        {
            SeparatorEntries.Add(new ArtistSeparatorSettingItem(separator));
        }

        OnPropertyChanged(nameof(SeparatorEntries));
    }

    [RelayCommand]
    private void ResetSourceOrder()
    {
        // 逐项切换会各自触发一次写回，因此这里先挂起回调，排序完成后再整体写一次。
        // Toggling each entry would publish one write per entry, so the callback is suspended here and the whole list is written once
        // after the reordering.
        _isRefreshing = true;
        try
        {
            foreach (var entry in SourceEntries)
            {
                entry.IsEnabled = true;
            }

            var ordered = SourceEntries.OrderBy(
                entry => LyricsSourceCatalog.DefaultOrder.ToList().IndexOf(entry.SourceId)).ToArray();
            for (var i = 0; i < ordered.Length; i++)
            {
                var current = SourceEntries.IndexOf(ordered[i]);
                if (current != i)
                {
                    SourceEntries.Move(current, i);
                }
            }
        }
        finally
        {
            _isRefreshing = false;
        }

        NotifySourceOrderChanged();
        SaveSourceEntries();
    }

    /// <summary>
    /// 重建第二行歌词的顺序列表：始终包含三种来源（顺序为用户给定的顺序，其余按默认顺序补在后面）。
    /// Rebuilds the second lyric line's order list: it always contains all three sources, the user's order first and the remaining ones in the
    /// default order after them.
    /// </summary>
    private void RefreshSecondaryLineEntries()
    {
        var order = new List<LyricsSecondaryLineMode>(LyricsSecondaryLinePolicy.DefaultOrder.Count);
        foreach (var mode in LyricsSecondaryLinePolicy.ResolveOrder(SettingsManager.Current.LyricsSecondaryLine))
        {
            if (!order.Contains(mode))
            {
                order.Add(mode);
            }
        }

        SecondaryLineEntries.Clear();
        foreach (var mode in order)
        {
            SecondaryLineEntries.Add(new LyricsSecondaryLineSettingItem(mode));
        }

        OnPropertyChanged(nameof(SecondaryLineEntries));
        NotifySecondaryLineOrderChanged();
    }

    private void NotifySecondaryLineOrderChanged()
    {
        OnPropertyChanged(nameof(SecondaryLineOrderText));
        MoveSecondaryLineUpCommand.NotifyCanExecuteChanged();
        MoveSecondaryLineDownCommand.NotifyCanExecuteChanged();
    }

    /// <summary>把列表顺序写回设置：恰好等于默认顺序时写回"未配置"，与来源列表同一处理。/ Writes the list order back into the settings, storing an exact default order as "never configured", the same handling as the source list.</summary>
    private void SaveSecondaryLineEntries()
    {
        var ordered = SecondaryLineEntries.Select(entry => entry.Mode).ToArray();
        var isDefaultOrder = ordered.Length == LyricsSecondaryLinePolicy.DefaultOrder.Count &&
                             ordered.SequenceEqual(LyricsSecondaryLinePolicy.DefaultOrder);
        // 本页排序写回时保留正在操作的行。 / Keep the active row when persisting a local reorder.
        _isSavingSecondaryLine = true;
        try
        {
            SettingsManager.SetLyricsSecondaryLineSettings(new LyricsSecondaryLineSettings(isDefaultOrder ? null : ordered));
        }
        finally
        {
            _isSavingSecondaryLine = false;
        }
        NotifySecondaryLineOrderChanged();
    }

    private bool CanMoveSecondaryLineUp(LyricsSecondaryLineSettingItem? item) => CanMove(SecondaryLineEntries, item, -1, out _);
    private bool CanMoveSecondaryLineDown(LyricsSecondaryLineSettingItem? item) => CanMove(SecondaryLineEntries, item, 1, out _);

    [RelayCommand(CanExecute = nameof(CanMoveSecondaryLineUp))]
    private void MoveSecondaryLineUp(LyricsSecondaryLineSettingItem? item) => MoveSecondaryLine(item, -1);

    [RelayCommand(CanExecute = nameof(CanMoveSecondaryLineDown))]
    private void MoveSecondaryLineDown(LyricsSecondaryLineSettingItem? item) => MoveSecondaryLine(item, 1);

    private void MoveSecondaryLine(LyricsSecondaryLineSettingItem? item, int offset)
    {
        if (!CanMove(SecondaryLineEntries, item, offset, out var index))
            return;

        SecondaryLineEntries.Move(index, index + offset);
        SaveSecondaryLineEntries();
    }

    [RelayCommand]
    private void ResetSecondaryLineOrder()
    {
        int index = 0;
        foreach (var mode in LyricsSecondaryLinePolicy.DefaultOrder)
        {
            if (SecondaryLineEntries.FirstOrDefault(row => row.Mode == mode) is { } existing)
                SecondaryLineEntries.Move(SecondaryLineEntries.IndexOf(existing), index);
            else
                SecondaryLineEntries.Insert(index, new LyricsSecondaryLineSettingItem(mode));
            index++;
        }
        SaveSecondaryLineEntries();
    }
}

/// <summary>
/// 歌词页中的一条艺术家分隔符。值本身就是显示文本（分隔符没有本地化名），因此没有 DisplayName。
/// One artist separator on the lyrics page. The value is its own display text — a separator has no localized name — so there is
/// no DisplayName.
/// </summary>
public sealed class ArtistSeparatorSettingItem(string value)
{
    /// <summary>分隔符本体（已 trim）。/ The separator itself (already trimmed).</summary>
    public string Value { get; } = value;
}
