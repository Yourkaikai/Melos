using System.Collections.Generic;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 按页面、编辑对象、分组和本地化标题键索引设置，无需先创建设置页或打开播放窗口。
/// Finds a setting by page, editing surface, group and resource key without constructing pages or opening a player.
/// </summary>
public static class SettingsSearchIndex
{
    internal const string EditorPickerKey = "Settings.Edit.PickerTitle";
    private static readonly object CacheGate = new();
    private static LocalizationLanguage _cachedLanguage;
    private static bool _cachedIsolated;
    private static SettingsSearchEntry[]? _cachedEntries;

    /// <summary>三种具体语言，按固定顺序排列：附加关键词时每种语言都要各取一份标题与说明。/ The three concrete languages in a fixed order, because each of them contributes the title and the description as keywords.</summary>
    private static readonly LocalizationLanguage[] AllLanguages =
    [
        LocalizationLanguage.SimplifiedChinese,
        LocalizationLanguage.TraditionalChinese,
        LocalizationLanguage.English,
    ];

    /// <summary>
    /// 当前语言下的全部可搜索分组。取的是“读的那一刻”的语言，因此切换语言之后不需要任何通知或重建调用：
    /// 下一次读取这里就会拿到新语言的标题、说明与关键词。
    /// Every searchable group in the active language, resolved at read time, so a language switch needs neither a
    /// notification nor a rebuild call: the next read of this property returns the new language's titles,
    /// descriptions, and keywords.
    /// </summary>
    public static IReadOnlyList<SettingsSearchEntry> Entries
    {
        get
        {
            lock (CacheGate)
            {
                var language = Translations.ActiveLanguage;
                var entries = _cachedEntries;
                var isolated = SettingsPersistenceService.HasIsolatedDataDirectoryOverride;
                if (entries is null || _cachedLanguage != language || _cachedIsolated != isolated)
                {
                    entries = Build(language, isolated);
                    _cachedIsolated = isolated;
                    _cachedLanguage = language;
                    _cachedEntries = entries;
                }

                return entries;
            }
        }
    }

    // Two controls can share a label (e.g. hover volume and expanded-player volume).
    internal static SettingsSearchHit? FindTarget(string key, SettingsSearchMode? surface = null)
    {
        if (string.IsNullOrEmpty(key)) return null;
        foreach (var entry in Entries)
        {
            if (surface is not null && (entry.Page != SettingsPageKey.DisplayModes || entry.Mode != surface)) continue;
            if (entry.TargetKey == key || (entry.TargetKey.Length == 0 && entry.GroupKey == key))
                return entry.ToHit();
        }
        return null;
    }

    /// <summary>导航栏里的页面名称，与 <c>SettingsWindow</c> 的菜单项文案一致；按当前语言解析，因此与页面标题永远同步。/ Navigation labels, matching the menu items in <c>SettingsWindow</c>, resolved in the active language so they never drift from the page headers.</summary>
    public static string GetPageTitle(SettingsPageKey page) => Translations.Get(PageTitleKey(page));

    private static string PageTitleKey(SettingsPageKey page) => page switch
    {
        SettingsPageKey.DisplayModes => "Common.Page.DisplayModes",
        SettingsPageKey.MediaAndNotifications => "Common.Page.MediaAndNotifications",
        SettingsPageKey.Interaction => "Common.Page.Interaction",
        SettingsPageKey.Lyrics => "Common.Page.Lyrics",
        SettingsPageKey.Appearance => "Common.Page.Appearance",
        SettingsPageKey.Application => "Common.Page.Application",
        SettingsPageKey.About => "Common.Page.About",
        SettingsPageKey.Sponsor => "Common.Page.Sponsor",
        SettingsPageKey.Thanks => "Common.Page.Thanks",
        _ => string.Empty,
    };

    internal static SettingsSearchEntry[] Build(LocalizationLanguage language, bool isolated = false)
    {
        var entries = new List<SettingsSearchEntry>();
        var page = SettingsPageKey.DisplayModes;
        var mode = SettingsSearchMode.Taskbar;
        string path = string.Empty;
        string[] pageTitles = [];
        string[] contextTitles = [];
        string groupKey = string.Empty;
        int groupIndex = -1;

        void Page(SettingsPageKey key, SettingsSearchMode surface = SettingsSearchMode.Taskbar)
        {
            page = key;
            mode = surface;
            string pathKey = page != SettingsPageKey.DisplayModes ? PageTitleKey(page) : mode switch
            {
                SettingsSearchMode.DesktopCard => "Settings.Edit.Desktop",
                SettingsSearchMode.FullPanel => "Settings.Edit.Panel",
                _ => "Settings.Edit.Capsule",
            };
            path = Translations.Get(pathKey, language);
            pageTitles = AllLanguages.Select(locale => Translations.Get(pathKey, locale)).ToArray();
        }

        void Add(string titleKey, string descriptionKey, string[] aliases, bool field, string? displayTitle = null)
        {
            var keywords = new HashSet<string>(aliases, StringComparer.OrdinalIgnoreCase);
            foreach (var locale in AllLanguages)
            {
                string title = SettingsSearchPolicy.Fold(Translations.Get(titleKey, locale));
                keywords.Add(title);
                if (title.Contains(' '))
                    keywords.Add(title.Replace(" ", string.Empty));
                if (!field && descriptionKey.Length > 0)
                    keywords.Add(Translations.Get(descriptionKey, locale));
            }

            entries.Add(new SettingsSearchEntry(page, groupIndex, path, displayTitle ?? Translations.Get(titleKey, language),
                Translations.Get(descriptionKey, language), keywords.ToArray())
            {
                Mode = mode,
                GroupKey = groupKey,
                TargetKey = field ? titleKey : string.Empty,
                ContextTitles = contextTitles,
            });
        }

        void Group(int index, string header, string description, params string[] aliases)
        {
            groupKey = header;
            groupIndex = index;
            contextTitles = [.. pageTitles, .. AllLanguages.Select(locale => Translations.Get(header, locale))];
            Add(header, description, aliases, false);
        }

        void Row(string titleKey, params string[] aliases) => Add(titleKey, groupKey, aliases, true);

        void LyricSource(string id, params string[] aliases)
        {
            // A bare app name can also open its account. Make the lyric destination explicit.
            string key = $"Lyrics.Source.{id}";
            string Label(LocalizationLanguage locale) =>
                string.Format(Translations.Get("Search.Lyrics.Provider", locale), Translations.Get(key, locale));
            var labels = AllLanguages.Select(locale => SettingsSearchPolicy.Fold(Label(locale)));
            Add(key, groupKey, [.. aliases, .. labels], true, Label(language));
        }

        // Capsules and cards are editing scopes. Selecting one must not open a playback window.
        Page(SettingsPageKey.DisplayModes);
        Group(0, "Settings.Capsule.Taskbar", "Search.DisplayModes.MediaBarWidth.Description",
            "任务栏胶囊", "任务栏", "显示模式", "模式", "承载模式", "taskbar", "display mode", "宽度与材质", "寬度與材質", "width and material", "width and finish");
        Row("FloatingCapsule.OnDesktop", "桌面胶囊", "悬浮胶囊", "边缘吸附", "固定角落", "锁定位置", "桌面膠囊", "懸浮膠囊", "鎖定位置", "desktop capsule", "floating", "snap", "lock position");
        Row("DisplayModes.GameCapsule.Title", "游戏模式", "自动识别游戏", "游戏胶囊", "全屏时保留胶囊", "仅全屏游戏", "所有全屏应用", "遊戲模式", "遊戲膠囊", "全螢幕膠囊", "game mode", "game detection", "游戏常驻", "游戏歌词", "遊戲常駐", "game overlay", "fullscreen capsule");
        Row("DisplayModes.GameCapsule.Timing.Title", "播放时显示", "暂停也显示", "暂停时保持显示", "暂停常驻", "全屏暂停", "游戏暂停", "仅切歌时", "切歌提示", "暫停常駐", "暫停時保持顯示", "暫停也顯示", "僅切歌時", "fullscreen pause", "keep visible when paused", "even when paused", "track changes");
        Row("DisplayModes.GameCapsule.Style.Title", "精简显示", "精简歌词", "游戏单行", "单行歌词", "完整胶囊", "精簡歌詞", "單行歌詞", "完整膠囊", "game lyrics", "compact overlay", "one lyric line", "full capsule");
        Row("DisplayModes.GameCapsule.Position.Title", "游戏位置", "游戏角落", "遊戲位置", "fullscreen position", "game corner");
        Row("DisplayModes.GameCapsule.Click.Title", "全屏时允许点击", "全螢幕時允許點擊", "游戏调音量", "游戏滚轮", "滚轮调音乐音量", "遊戲音量", "滾輪調音量", "game volume", "allow clicks in fullscreen", "scroll for volume", "全屏允许点击", "游戏切歌", "鼠标穿透", "鼠标避让", "自动让开", "滑鼠避讓", "pointer", "允許點擊", "fullscreen controls", "click through");
        Row("DisplayModes.GameCapsule.Motion.Title", "全屏动效", "游戏逐字高亮", "全螢幕動效", "fullscreen animation", "game highlight");
        Row("DisplayModes.Corner.Title", "左下角", "盲点", "贴边", "无边框", "左下角貼齊", "bottom left", "borderless");
        Row("DisplayModes.Bar.FillCornerHeight.Title", "贴边时铺满任务栏高度", "Fill taskbar height when docked left");
        Row("DisplayModes.Bar.Height.Title", "胶囊高度", "Capsule height");
        Row("DisplayModes.Bar.Center.Title", "在可用空间内居中", "Center in available space");
        Row("DisplayModes.Bar.ShowCornerBackground.Title", "贴角背景", "隐藏背景", "貼角背景", "corner background");
        Row("Common.Group.MediaBarWidth", "宽度", "自动宽度", "尺寸", "长度", "width", "length");
        Row("DisplayModes.Width.Row.Fixed.Title", "固定宽度", "固定长度", "fixed width", "set fixed width");
        Row("DisplayModes.CapsuleBackground.Title", "材质", "材質", "背景样式", "不透明度", "material", "background", "opacity");
        Row("DisplayModes.CapsuleBackground.SystemStyle", "系统风格", "系统外观", "任务栏跟随系统", "任务栏主题", "系統風格", "系統外觀", "工作列跟隨系統", "工作列佈景主題", "Windows 11", "system style", "taskbar theme", "system appearance");
        Row("DisplayModes.CapsuleBackground.Transparent", "透明", "透明任务栏", "跟随任务栏材质", "透明工作列",
            "TranslucentTB", "transparent", "clear taskbar");
        Row("DisplayModes.CapsuleBackground.FrostedGlass", "哑光", "啞光", "磨砂", "磨砂玻璃", "frosted", "glass");
        Row("DisplayModes.CapsuleBackground.AlbumColor", "album color", "album colour");
        Row("DisplayModes.CapsuleBackground.SolidColor", "solid color", "solid colour");
        Row("DisplayModes.CapsuleBackground.FrostedIntensity", "磨砂强度", "磨砂強度", "matte intensity", "frosted intensity");
        Row("DisplayModes.CapsuleBackground.AlbumOpacity", "封面透明度", "album transparency");
        Row("DisplayModes.CapsuleBackground.SolidOpacity", "纯色透明度", "純色透明度", "solid transparency");
        Row("DisplayModes.CapsuleBackground.SolidHex", "色值", "色碼", "纯色色值", "純色色碼", "hex", "hex colour");

        Group(1, "Settings.Capsule.Progress", "Settings.Capsule.ProgressHint", "进度与展开", "展开播放器");
        Row("DisplayModes.Rest.Row.Progress.Title", "显示播放进度", "播放进度", "显示进度", "隐藏进度", "progress bar");
        Row("DisplayModes.Row.CapsuleProgressSeek.Title", "进度条拖拽跳转", "拖动进度", "进度拖拽", "进度条拖动", "进度拖动", "拖进度条", "拖动进度条",
            "跳转进度", "快进", "快退", "拖動進度", "進度拖曳", "seek", "drag progress", "scrub");
        Row("DisplayModes.Full.Row.Enable.Title", "完整层", "展开卡片", "启用展开卡片", "open player", "full layer");
        Row("DisplayModes.Rest.Row.Entry.Title", "完整层入口", "显示展开卡片快捷入口", "横杆", "细杠", "进入完整层", "展开按钮");

        Group(2, "DisplayModes.Bar.Look", "DisplayModes.Bar.LookHint", "胶囊外形", "胶囊颜色", "shape", "capsule color");
        Row("DisplayModes.Bar.Shape.Title", "胶囊形状", "Capsule shape");
        Row("DisplayModes.Bar.Radius.Title", "圆角大小", "Corner radius");
        Row("DisplayModes.Bar.AutoShapeEdges.Title", "根据贴边方向调整圆角", "Match screen edges");
        Row("DisplayModes.Bar.InkMode.Title", "胶囊文字颜色", "Capsule text color");
        Row("DisplayModes.Bar.InkHex.Title", "自定义文字颜色", "Custom text color");
        Row("DisplayModes.Bar.FollowAlbumInk.Title", "自动配色时跟随封面明暗", "Match text to album brightness");

        Group(3, "Settings.Capsule.Content", "", "胶囊内容", "静置", "常驻", "rest layer", "静置层", "组件", "widget");
        Row("DisplayModes.Rest.Row.HideArtwork.Title", "隐藏封面", "隱藏封面", "隐藏专辑封面", "去掉封面", "仅歌词", "僅歌詞",
            "胶囊隐藏封面", "隐藏胶囊封面", "膠囊隱藏封面", "隱藏膠囊封面", "hide cover", "hide artwork", "lyrics only");
        Row("DisplayModes.Bar.ScrollLongTitles.Title", "滚动过长的歌名和歌手名", "Scroll long titles and artist names");
        Row("DisplayModes.Bar.Font.Title", "歌名与歌手字号", "Title and artist size");
        Row("DisplayModes.Rest.Row.RoundedArtwork.Title", "圆角方形封面", "圓角方形封面", "rounded square cover", "静止封面");
        Row("DisplayModes.Rest.Row.ArtworkScale.Title", "封面大小", "封面尺寸", "缩放", "cover size", "artwork scale");
        Row("DisplayModes.Rest.Row.StaticCover.Title", "静态封面", "停止旋转", "唱片", "rotate", "spin");
        Row("DisplayModes.Rest.Row.ItalicLyrics.Title", "歌词斜体", "斜体字", "italic lyrics");
        Row("DisplayModes.Rest.Row.Alignment.Title", "标题与歌手对齐", "歌手", "artist");
        Row("DisplayModes.Rest.Row.Controls.Title", "播放按钮", "媒体控制", "媒體控制", "media controls", "常驻播放控制", "播放鍵", "playback buttons", "transport");
        Row("DisplayModes.Rest.Row.Favorite.Title", "胶囊红心", "膠囊愛心", "任务栏收藏", "喜欢", "heart", "favorite", "like");
        Row("DisplayModes.Rest.Row.DeviceButton.Title", "设备按钮", "常驻显示输出设备按钮");
        Row("DisplayModes.Rest.Row.VolumeButton.Title", "音量按钮", "常驻显示音量按钮");

        Group(4, "Settings.Capsule.Arrangement", "Settings.Capsule.ArrangementHint",
            "内容排列", "排列", "布局", "layout", "顺序", "排序", "order", "胶囊组件顺序", "固定在最前");
        Row("DisplayModes.Width.Row.Spacing.Title", "组件间距", "spacing");
        Row("DisplayModes.Rest.Row.Density.Title", "信息密度", "胶囊宽松度", "精简", "均衡", "density");
        Row("Lyrics.Sources.MoveUp", "上移组件");
        Row("Lyrics.Sources.MoveDown", "下移组件");
        Row("DisplayModes.Rest.Order.Reset.Title");

        Group(5, "Settings.Capsule.Idle", "Settings.Capsule.IdleHint", "没有媒体", "没有媒体时", "沒有媒體時", "没有音乐时", "无媒体", "没有音乐", "空闲", "待机", "idle", "保留组件");
        Row("DisplayModes.Rest.Component.QuickLaunchNote", "待机音符", "待機音符", "小音符", "standby note", "idle note",
            "待机黑胶", "待機黑膠", "idle record", "standby disc", "idle disc", "standby vinyl");
        Row("Settings.Preview.IdleSpectrum", "待机频谱", "待機頻譜", "idle spectrum", "standby spectrum");
        Row("Settings.Preview.IdleControls", "待机媒体控制", "待機媒體控制", "待机播放按钮", "待機播放按鈕", "idle media controls", "standby media controls");
        Row("Settings.Preview.IdleDevice", "待机输出设备", "待機輸出裝置", "待机输出设备按钮", "待機輸出裝置按鈕", "待机设备", "待機裝置", "idle output device", "standby output device");
        Row("Settings.Preview.IdleVolume", "待机音量", "待機音量", "待机音量按钮", "待機音量按鈕", "待机时显示音量", "待機時顯示音量", "idle volume", "standby volume");
        Group(6, "Settings.Capsule.Effects", "Settings.Capsule.EffectsHint", "律动", "律動", "节拍", "低频", "rhythm");
        Row("DisplayModes.Row.EfficiencyRimLight.Title", "省电微光", "60帧", "60 Hz", "省電微光", "efficiency rim light");
        Row("DisplayModes.Row.CapsuleRimLight.Title", "边缘微光", "邊緣微光", "光晕", "rim light");
        Row("DisplayModes.CapsuleMotion.Mode.Title", "静谧", "靜謐", "quiet", "声光剧场", "聲光劇場", "多频声光剧场", "多頻聲光劇場",
            "动感", "冲击波", "kinetic", "stage", "acoustic kinetic stage");
        Row("DisplayModes.Rhythm.Title", "静谧模式的鼓点边光", "鼓点");
        Row("DisplayModes.CapsuleMotion.Intensity.Title", "剧场动效强度", "intensity");

        Group(7, "Common.Group.ScreenAndPlacement", "Search.DisplayModes.ScreenAndPlacement.Description", "位置设置", "螢幕位置");
        Row("DisplayModes.Host.Title", "灵动岛", "動態島", "悬浮球", "懸浮球", "dynamic island", "floating ball");
        Row("DisplayModes.Placement.Row.Position.Title", "停靠位置", "智能自动", "自动位置", "手动拖动", "auto", "靠左", "居中", "靠右", "靠上", "靠下", "空位居中", "置中",
            "胶囊位置", "膠囊位置", "贴近时钟", "靠近时钟", "靠近時鐘", "position", "left", "center", "right", "dock", "taskbar position", "near clock");
        Row("DisplayModes.Placement.Row.Enabled.Title", "没显示", "沒顯示", "隐藏胶囊", "显示胶囊", "关闭胶囊", "只用桌面卡片", "隱藏膠囊", "顯示膠囊",
            "胶囊不见了", "找不到胶囊", "任务栏不见了", "找回胶囊", "膠囊不見了", "找回膠囊", "找不到膠囊", "工作列不見了", "hide capsule", "show capsule", "missing capsule",
            "显示出来", "顯示出來", "show again");
        Row("DisplayModes.Placement.Row.Lock.Title", "锁定", "解锁", "拖动胶囊", "unlock");
        Row("Common.ResetPosition", "重置位置", "默认位置", "预设位置", "預設位置", "default position", "reset capsule position");
        Row("Common.TargetMonitor", "显示器", "顯示器", "屏幕", "螢幕", "承载显示器", "切换屏幕", "双屏", "多屏", "只在副屏", "雙螢幕", "monitor", "display", "second screen");
        Row("DisplayModes.Placement.Row.Orientation.Title", "朝向", "横向", "纵向", "侧边任务栏", "竖向任务栏", "orientation", "vertical");
        Row("DisplayModes.Placement.Row.AvoidIcons.Title", "避让", "图标");
        Row("DisplayModes.Placement.Row.Offset.Title", "偏移", "offset");

        Group(8, "Common.HoverLayer", "Search.DisplayModes.HoverLayer.Description", "悬停", "hover", "鼠标", "悬停预览", "懸停預覽", "hover preview");
        Row("DisplayModes.Hover.Row.Enable.Title", "悬停控件", "鼠标悬停时显示快捷控件");
        Row("Common.PlayPause", "播放暂停");
        Row("Common.PreviousNextTrack", "上一首", "下一首");
        Row("Common.OutputDevice");
        Row("Common.AudioControl", "悬停音量");
        Row("DisplayModes.Hover.Row.Progress.Title", "悬停进度条");

        Page(SettingsPageKey.DisplayModes, SettingsSearchMode.DesktopCard);
        Group(0, "DesktopCard.Settings.GroupTitle", "DesktopCard.Settings.GroupDescription",
            "桌面卡片", "独立桌面卡片", "桌宠", "desktop card", "floating card", "widget");
        Row("DesktopCard.Settings.Open.Title", "打开桌面卡片", "显示桌面卡片", "关闭桌面卡片", "隐藏桌面卡片", "隐藏卡片", "桌面卡片开关", "桌面卡片不显示",
            "開啟桌面卡片", "關閉桌面卡片", "顯示桌面卡片", "隱藏桌面卡片", "隱藏卡片", "桌面卡片開關", "桌面卡片不顯示",
            "show desktop card", "hide desktop card", "hide card", "turn off desktop card", "open desktop card",
            "显示出来", "顯示出來", "show again");
        Row("DesktopCard.Settings.Style.Title", "形态", "尺寸", "size", "style", "宽幅旗舰", "寬幅旗艦", "widescreen", "竖版唱片", "直版唱片",
            "portrait", "极简歌词条", "極簡歌詞條", "lyric bar", "strip", "方形黑胶", "方形黑膠", "square", "sleeve");
        Row("DesktopCard.Style.Turntable", "斜口唱片", "turntable");
        Row("DesktopCard.Style.LandscapeVinyl", "横版唱片", "橫版唱片", "landscape vinyl");
        Row("DesktopCard.Material.Motion", "水纹", "水紋", "极光动效", "極光動效", "water", "aurora");
        Row("DesktopCard.Material.DarkText", "深色文字", "dark text");
        Row("DesktopCard.Material.Title", "桌面卡片材质", "桌面卡片背景", "桌面卡片透明", "磨砂", "封面取色", "桌面卡片纯色",
            "桌面卡片材質", "桌面卡片純色", "desktop card material", "desktop card background", "clear", "matte", "solid");
        Row("DesktopCard.Settings.Topmost.Title", "置顶", "topmost");
        Row("DesktopCard.Settings.Lyrics.Title", "桌面歌词", "桌面歌詞");
        Row("DesktopCard.Settings.HideArtwork.Title", "隐藏封面", "隱藏封面", "隐藏专辑封面", "去掉封面", "仅歌词", "僅歌詞",
            "桌面隐藏封面", "桌面卡片隐藏封面", "隐藏桌面卡片封面", "桌面卡片隱藏封面", "隱藏桌面卡片封面", "hide cover", "hide artwork");
        Group(1, "Settings.Desktop.Secondary", "", "全屏", "全螢幕", "fullscreen", "secondary");
        Row("DisplayModes.Row.DesktopCardFullscreenSecondary.Title", "副屏", "副螢幕", "副屏显示卡片", "second monitor");
        Row("DisplayModes.Row.DesktopCardSecondaryCorner.Title", "副屏角落", "副螢幕角落", "左下角", "右下角", "左上角", "右上角", "corner",
            "top left", "top right", "bottom left", "bottom right", "副屏位置", "副螢幕位置");
        Group(2, "Settings.Desktop.Restore", "", "找回桌面卡片");
        Row("DesktopCard.Settings.ResetPosition.Title", "恢复位置", "恢復位置", "恢复默认位置与大小", "reset position");

        Page(SettingsPageKey.DisplayModes, SettingsSearchMode.FullPanel);
        Group(0, "Settings.Panel.Layout", "Search.PanelPreferences.Description", "面板设置", "panel settings", "预设", "預設");
        Row("Panel.Preferences.Layout", "布局", "佈局", "宽幅封面", "寬幅封面", "方形唱片", "歌词卡片", "歌詞卡片");
        Row("Panel.Preferences.VisualTheme", "水纹", "水紋", "极光", "極光", "纯色", "純色", "solid", "aurora", "caustics");
        Row("Panel.Preferences.StayOpen", "固定卡片", "固定展开", "拖动卡片", "移动卡片", "拖曳卡片", "move player", "drag player");
        Row("Panel.Preferences.HideArtwork", "隐藏封面", "隱藏封面", "隐藏专辑封面", "去掉封面", "隐藏展开卡片封面",
            "展开卡片隐藏封面", "展開卡片隱藏封面", "隱藏展開卡片封面", "hide cover", "hide artwork");
        Row("Panel.Preferences.Compact");
        Group(1, "Settings.Panel.Content", "", "分区");
        Row("DisplayModes.Full.Row.MediaInfo.Title");
        Row("DisplayModes.Full.Row.MediaControls.Title");
        Row("Common.AudioControl");
        Row("Panel.LyricTiming.Title", "歌词校准", "歌詞校準", "歌词延迟", "歌詞延遲", "歌词慢", "歌词快", "歌词快了", "歌词慢了",
            "歌词不同步", "同步歌词", "同步歌詞", "调整歌词时间", "歌词偏移", "歌词提前", "歌词同步", "歌詞同步", "歌詞不同步", "歌詞偏移", "歌詞慢", "歌詞快",
            "lyric offset", "lyrics delay", "lyrics timing", "sync lyrics", "lyrics sync", "lyrics out of sync");

        Page(SettingsPageKey.MediaAndNotifications);
        Group(0, "Common.MediaSource", "Search.MediaAndNotifications.MediaSource.Description", "来源", "source", "SMTC", "媒体来源");
        Row("Media.SourceFilter.Title", "允许列表", "白名单", "过滤", "filter");
        Row("Media.AllowOtherSources.Title", "浏览器", "瀏覽器", "网页", "網頁", "网页来源", "网页播放", "浏览器播放", "忽略网页",
            "網頁來源", "網頁播放", "瀏覽器播放", "忽略網頁", "browser", "web", "browser source", "web playback", "其他播放器", "PotPlayer", "VLC");
        Row("Media.IdleBrowser.Title", "自动跟随网页", "自動跟隨網頁", "浏览器自动切换", "音樂優先", "音乐优先", "auto follow browser", "idle browser");
        Row("Media.SourceList.Title", "已检测来源", "已偵測來源", "检测到的来源", "偵測到的來源", "detected players", "detected sources", "source list");
        Row("Media.SourceList.AddToQuickLaunch", "加入打开列表", "加入開啟清單", "add to launch list");
        Row("Media.Diagnostic.Title", "未连接播放器", "未連線播放器", "disconnected players",
            "检测到未连接的音乐播放器", "偵測到未連線的音樂播放器", "Running players not connected");
        Row("Media.Diagnostic.RefreshRow.Title", "没显示", "沒顯示", "检测运行中的播放器", "偵測執行中的播放器", "detect running players", "播放器", "检测播放器", "找不到播放器",
            "NPSMSvc", "正在播放会话管理器", "正在播放工作階段管理員", "Now Playing Session Manager");
        Row("Media.Diagnostic.Refresh", "重新检测", "重新檢測", "重新扫描", "rescan", "detect players");
        Row("Media.Diagnostic.OpenGuide", "连接指引");

        Group(1, "Common.Group.QQMusicFavorite", "Media.QQMusicFavorite.Enabled.Description",
            "播放器「我喜欢」", "播放器「我喜歡」", "player favorites", "我喜欢", "收藏", "扫码", "掃碼", "登录", "登入", "扫码登录", "掃碼登入", "账号", "帳號",
            "favorites", "login", "log in", "sign in", "sign-in", "account", "accounts", "QR code");
        Row("Media.QQMusicFavorite.Enabled.Title", "红心", "紅心", "显示红心");
        Row("Media.QQMusicFavorite.QrLogin.Title", "QQ 音乐", "QQ音乐", "QQ 音樂", "QQ音樂", "QQ登录", "QQ扫码", "QQ音乐登录",
            "QQ登入", "QQ掃碼", "QQ音樂登入", "QQ music", "QQ music login", "QQ login");
        Row("Media.QQMusicFavorite.QrLogin.Button", "QQ 音乐扫码登录", "QQ 音樂掃碼登入", "QQ QR");
        Row("Media.QQMusicFavorite.QrLogin.WeChatButton", "微信", "微信登录", "微信登入", "微信扫码", "微信掃碼",
            "QQ音乐微信登录", "QQ音樂微信登入", "WeChat", "WeChat login", "WeChat QR");
        Row("Media.QQMusicFavorite.Cookie.Title", "手动登录", "手動登入", "高级登录", "進階登入", "manual login", "manual sign-in");
        Row("Media.QQMusicFavorite.Cookie.Label", "Cookie", "cookies", "手动配置 Cookie", "手動設定 Cookie");
        Row("Media.QQMusicFavorite.Save", "重新验证", "重新驗證", "verify again", "reverify", "保存并验证", "儲存並驗證");
        Row("Media.QQMusicFavorite.QrLogin.SignOut", "注销登录", "登出", "log out", "logout", "sign-out");
        Row("Media.QQMusicFavorite.QrLogin.SignOutName", "退出QQ音乐", "登出QQ音樂", "QQ退出登录", "QQ登出", "QQ logout");
        Row("Media.NetEaseFavorite.QrLogin.Title", "网易云音乐", "網易雲音樂", "网易云登录", "网易云音乐登录", "網易雲登入", "网易云扫码",
            "網易雲音樂登入", "網易雲掃碼", "NetEase", "NetEase login");
        Row("Media.NetEaseFavorite.QrLogin.Button", "网易云音乐扫码登录", "網易雲音樂掃碼登入", "NetEase QR");
        Row("Media.NetEaseFavorite.QrLogin.SignOutName", "退出网易云", "登出網易雲", "网易云退出登录", "網易雲登出", "NetEase logout");
        Group(2, "Common.Group.QuickLaunch", "Search.MediaAndNotifications.QuickLaunch.Description",
            "打开音乐软件", "打开播放器", "open music", "快速启动", "quick", "launch", "启动", "音符");
        Row("Media.QuickLaunch.FromNote.Title", "常用音乐软件列表", "常用音樂軟體清單", "music app launch list");
        Row("Media.QuickLaunch.Browse", "exe", "lnk", "浏览", "快捷方式", "add app", "shortcut");
        Row("Media.QuickLaunch.Entries.Title", "已添加的启动项", "已新增的啟動項目", "added entries", "启动项排序", "reorder apps");
        Row("Media.QuickLaunch.MoveUp", "上移启动项", "move app up");
        Row("Media.QuickLaunch.MoveDown", "下移启动项", "move app down");
        Row("Media.QuickLaunch.Remove", "删除启动项", "remove app");

        Group(3, "Common.Group.TrackChangeNotification", "Search.MediaAndNotifications.TrackChangeNotification.Description",
            "通知", "notification", "切歌", "曲目", "track");
        Row("Media.Notification.Enabled.Title", "勿扰", "勿擾", "免打扰", "关闭通知", "切歌通知", "换歌通知", "歌曲通知", "切歌弹窗", "换歌弹窗", "换歌提示",
            "關閉通知", "換歌通知", "切歌彈窗", "換歌彈窗", "換歌提示", "do not disturb", "turn off notifications", "song change toast");
        Row("Media.Notification.Fullscreen.Title", "全屏通知");
        Row("Media.Notification.Position.Title", "从胶囊位置弹出", "跟随胶囊", "從膠囊位置彈出", "follow capsule", "通知位置", "锚点", "切歌提醒位置", "通知放哪里", "通知放哪裡",
            "notification position", "toast location");
        Row("Media.Notification.Duration.Title", "停留", "时长", "duration");
        Row("Common.TargetMonitor", "通知显示器", "通知顯示器", "通知螢幕");
        Row("Media.Notification.FixedMonitor.Title", "副屏通知", "切歌通知屏幕", "notification monitor");

        Group(4, "Common.Group.RestLayerComponents", "Search.MediaAndNotifications.RestLayerComponents.Description", "均衡");
        Row("Media.Spectrum.Visible.Title", "频谱", "頻譜", "显示频谱", "关闭频谱", "關閉頻譜", "隐藏频谱", "spectrum", "turn off spectrum");
        Row("Media.Spectrum.Voiceprint.Title", "声纹", "聲紋", "歌词声纹", "歌詞聲紋", "声纹波形", "voiceprint", "lyric waveform");
        Row("Media.Spectrum.Style.Title", "波形", "波形图", "像素", "像素柱状图", "点阵", "对称", "上下对称");
        Row("Media.Spectrum.CustomSize.Title", "任务栏使用自定义尺寸", "工作列使用自訂尺寸", "custom taskbar size");
        Row("Media.Spectrum.BarGap.Title", "柱间距", "柱間距", "bar spacing");
        Row("Media.Spectrum.BandCount.Title", "柱子数量");
        Row("Media.Spectrum.ContentHeight.Title");
        Row("Media.Spectrum.RefreshRate.Title", "刷新速度");
        Row("Media.Spectrum.Sensitivity.Title", "跳动幅度");

        Group(5, "Media.Spotify.Title", "Media.Spotify.Setup", "Spotify", "Premium", "Web API");
        // The same help row changes its visible heading when this build supplies a Client ID.
        if (SpotifyAuthorization.BundledClientId is null)
            Row("Media.Spotify.GetClientId");
        else
            Add("Media.Spotify.GetClientId", groupKey,
                [.. AllLanguages.Select(locale => Translations.Get("Media.Spotify.AuthorizeAndBind", locale))],
                true, Translations.Get("Media.Spotify.AuthorizeAndBind", language));
        Row("Media.Spotify.Dashboard", "Spotify dashboard", "Spotify 开发者后台", "Spotify 開發者後台");
        Row("Media.Spotify.RedirectUri", "Spotify Redirect URI", "回调地址", "重新導向 URI", "redirect URL");
        Row("Media.Spotify.ClientId", "Spotify Client ID", "客户端 ID", "用戶端 ID");
        Row("Media.Spotify.Connect", "Spotify 授权", "Spotify 授權", "Spotify login");
        Row("Media.Spotify.Bind", "Spotify 绑定", "Spotify 綁定", "bind Spotify");
        Row("Media.Spotify.Disconnect", "断开 Spotify", "中斷 Spotify", "disconnect Spotify");

        Page(SettingsPageKey.Interaction);
        Group(0, "Common.Group.SharedModifier", "Search.Interaction.SharedModifier.Description", "共用修饰键");
        Row("Interaction.Row.Modifier.Title", "修饰键", "modifier", "shift", "按键", "组合键", "chord");
        Row("Interaction.Row.WheelHints.Title", "滚轮提示", "滚轮气泡", "托盘提示", "滾輪提示", "wheel tips");
        Group(1, "Common.Group.InAppRestLayer", "Search.Interaction.InAppRestLayer.Description",
            "点击", "click", "程序内", "绑定", "媒体源", "完整层", "打开完整层", "面板");
        Row("Interaction.Row.ArtworkClick.Title", "点击封面", "artwork", "全屏歌词", "全螢幕歌詞", "fullscreen lyrics");
        Row("Interaction.Row.CoverPlayer.Title", "点击封面打开当前播放器", "封面唤起", "Spotify", "网易云音乐", "網易雲音樂", "open player from artwork", "NetEase");
        Row("Interaction.Row.WholeCapsule.Title", "整条胶囊", "整條膠囊", "分区点击", "分區點擊", "whole capsule", "click zones");
        Row("Interaction.Row.CapsuleClick.Title", "单击胶囊", "點擊膠囊", "click capsule");
        Row("Interaction.Row.GapClick.Title", "点击空白处", "點擊空白處", "click empty space");
        Row("Interaction.Row.SpectrumClick.Title", "点击频谱", "點擊頻譜", "click spectrum");
        Row("Interaction.Row.CloseOnSecondClick.Title", "再次点击", "收起卡片", "再按一下", "second click");
        Row("Interaction.Row.TextClick.Title", "点击标题", "点击歌词", "全屏歌词", "全螢幕歌詞", "fullscreen lyrics");
        Row("Interaction.Row.CapsuleTrackPreview.Title", "胶囊悬停", "胶囊预览", "歌词悬停", "膠囊懸停", "capsule hover");
        Row("Interaction.Row.KeepTaskbarCapsule.Title", "拖出胶囊", "隐藏原胶囊", "悬浮胶囊", "保留任务栏", "拖出後", "keep taskbar", "floating capsule");
        Row("Interaction.Row.DesktopPointerAvoidance.Title", "自动避让", "鼠标躲避", "自動避讓", "hide on hover", "pointer avoidance");
        Row("Interaction.Row.ShiftRightClickSettings.Title", "Shift右键", "Shift+右键", "右键设置", "Shift右鍵", "shift right click");
        Row("Interaction.Wheel.Primary.Title", "胶囊滚轮", "膠囊滾輪", "滚轮切歌", "滾輪切歌", "滚轮音量", "普通滚轮", "上下首",
            "鼠标滚轮", "滑鼠滾輪", "滚轮控制", "滾輪控制", "wheel", "mouse wheel", "scroll wheel", "scroll to skip");
        Row("Interaction.Wheel.Chord.Title", "切换设备", "切換裝置", "组合滚轮", "switch output");

        Group(2, "Interaction.Group.DesktopFocus", "Search.Interaction.DesktopFocus.Description",
            "桌面卡片", "全屏专注", "桌面卡片鎖定", "desktop card", "focus mode");
        Row("Interaction.Row.DesktopCardPositionLocked.Title", "桌面卡片", "锁定位置", "防误拖", "位置鎖定", "lock position", "prevent dragging");
        Row("Interaction.Row.DesktopCardClickThrough.Title", "桌面穿透", "鼠标穿透", "防误触", "滑鼠穿透", "click through", "click-through");
        Row("Interaction.Row.FocusKeepScreenOn.Title", "专注常亮", "防息屏", "保持常亮", "防待机", "專注常亮", "keep awake", "screen on", "prevent sleep");

        Group(3, "Common.TrayIcon", "Search.Interaction.TrayIcon.Description",
            "托盘", "tray", "通知区域", "溢出", "菜单", "输出设备菜单", "应用音量菜单", "当前应用音量",
            "图标不见了", "托盘不见了", "找不到托盘", "圖示不見了", "系統匣圖示", "找不到系統匣", "missing tray icon");
        Row("Interaction.Row.TrayTrackPreview.Title", "托盘悬停", "托盘音乐卡片", "隐藏歌名", "隐藏歌曲", "托盘预览", "悬停logo",
            "托盤懸停", "隱藏歌名", "tray preview", "tray hover", "hide song", "hide tray music");
        Row("Interaction.Row.TrayClick.Title", "禁用托盘", "关闭托盘点击", "停用托盤", "disable tray click");
        Row("Interaction.Wheel.Primary.Title", "托盘 滚轮", "托盘滚轮", "托盤滾輪", "托盘普通滚轮", "托盘滚轮音量", "托盤滾輪音量",
            "鼠标滚轮", "滑鼠滾輪", "滚轮控制", "滾輪控制", "mouse wheel", "scroll wheel", "tray wheel", "tray scroll");
        Row("Interaction.Wheel.Chord.Title", "托盘组合滚轮", "托盘切换设备");

        Page(SettingsPageKey.Lyrics);
        Group(0, "Common.Group.LyricsDisplay", "Search.Lyrics.Display.Description", "歌词", "lyrics", "实时", "实时歌词");
        Row("Lyrics.Row.ShowLyrics.Title", "显示歌词", "隐藏歌词", "胶囊歌词", "顯示歌詞", "隱藏歌詞", "膠囊歌詞", "show lyrics", "hide lyrics");
        Row("Lyrics.Choose.Title", "更换歌词", "换歌词", "恢复自动", "选歌词", "更換歌詞", "換歌詞", "恢復自動", "選歌詞",
            "choose lyrics", "switch lyrics", "change lyrics", "automatic matching");
        Row("Lyrics.Row.SyllableHighlight.Title", "逐字", "擦亮", "逐字擦亮", "亮起", "karaoke", "syllable reveal",
            "word highlighting", "syllable highlighting");
        Row("Lyrics.Row.LanguageMode.Title", "双语", "雙語", "翻译", "翻譯", "音译", "中文", "translation", "romanization", "bilingual");
        Row("Lyrics.Row.LyricDrum.Title", "滚轮歌词", "3D", "3D 歌词", "3D滚轮", "drum");
        Row("Lyrics.Row.TwoLine.Title", "打开双行歌词", "開啟雙行歌詞", "双行歌词", "雙行歌詞", "双行双语", "两行歌词", "two lines", "two-line lyrics", "two line lyrics", "two lines of lyrics");
        Row("Lyrics.Row.SecondLine.Title", "第二行内容", "第二行內容", "第二行", "second line", "translation order");
        Row("Lyrics.SecondLine.Reset.Title");
        Row("Lyrics.Row.CapsuleNextLine.Title", "下一句", "下句预告", "下句預告", "next line");
        Group(1, "Common.Group.LyricsAlignment", "Search.Lyrics.Alignment.Description",
            "对齐", "align", "左", "中", "右", "居中", "left", "center", "right");
        Group(2, "Common.Group.LyricsSources", "Search.Lyrics.Sources.Description",
            "来源", "來源", "歌词来源", "歌詞來源", "歌词源", "歌詞源", "自动匹配", "自動匹配", "来源优先顺序", "來源優先順序",
            "source", "sources", "lyric providers", "lyric provider", "搜索", "搜尋", "search", "顺序", "順序", "优先级", "priority", "order");
        LyricSource(LyricsSourceCatalog.NetEase, "网易云", "網易雲", "网易云歌词", "網易雲歌詞", "netease", "netease lyrics");
        LyricSource(LyricsSourceCatalog.QQMusic, "QQ音乐歌词", "QQ音樂歌詞", "QQ歌词", "QQ歌詞", "qqmusic lyrics");
        LyricSource(LyricsSourceCatalog.NetEaseSearch, "网易云搜索", "網易雲搜尋", "netease search");
        LyricSource(LyricsSourceCatalog.Kugou, "酷狗", "酷狗歌词", "酷狗歌詞", "kugou", "kugou lyrics");
        LyricSource(LyricsSourceCatalog.SodaMusic, "汽水", "汽水歌词", "汽水歌詞", "soda", "soda lyrics");
        LyricSource(LyricsSourceCatalog.Lrclib);
        Row("Lyrics.Folder.Title", "本地", "本機", "歌词文件夹", "lrc", "folder", "local");
        Row("Lyrics.Spw.Title", "椒盐音乐", "椒鹽音樂", "SPW Lyrics", "Salt Player", "本机歌词");
        Row("Lyrics.Folder.Embedded.Title", "内嵌歌词", "嵌入歌词", "音频标签", "內嵌歌詞", "embedded lyrics", "tags");
        Row("Lyrics.Row.MatchStrictness.Title", "匹配", "严格", "match", "strict");
        Row("Lyrics.Separators.Title", "艺术家分隔符", "藝術家分隔符", "歌手分隔符", "artist separators");
        Row("Lyrics.Sources.Reset.Title");
        Row("Lyrics.Sources.MoveUp", "上移歌词源");
        Row("Lyrics.Sources.MoveDown", "下移歌词源");
        Row("Lyrics.SodaShare.Title", "汽水分享", "酷我", "kuwo", "酷狗分享", "分享", "口令", "链接", "連結", "短链", "临时取词",
            "臨時取詞", "单曲", "share", "link");
        Group(3, "Settings.Lyrics.MoreDisplay", "Settings.Search.Lyrics.MoreDisplay");
        Row("Lyrics.Row.UnsungOpacity.Title", "未唱", "透明度", "opacity", "unsung");
        Row("Lyrics.Row.InfoLines.Title", "署名", "作词", "作曲");

        Page(SettingsPageKey.Appearance);
        Group(0, "Appearance.Row.Theme.Title", "Settings.Search.Appearance.Theme", "主题", "主題", "theme");
        Row("Settings.Appearance.SystemTheme", "跟随系统主题", "跟隨系統主題", "system theme", "follow the system", "automatic theme");
        Row("Appearance.Theme.Light", "浅色模式", "淺色模式", "浅色主题", "淺色主題", "固定浅色", "固定淺色",
            "light mode", "light theme", "always light");
        Row("Appearance.Theme.Dark", "深色模式", "深色主题", "深色主題", "固定深色", "暗色模式", "夜间模式", "夜間模式",
            "dark mode", "dark theme", "always dark");
        Group(1, "Common.Group.MediaBarText", "Search.Appearance.MediaBarText.Description", "播放器文字", "可读");
        Row("Appearance.Row.TextColor.Title", "文字颜色", "foreground", "颜色", "自动", "浅色文字", "深色文字", "对比");
        Row("Appearance.Row.MediaFontSize.Title", "字体大小", "字體大小", "字号", "字號", "文字大小", "字体太小", "字太小", "放大文字", "缩放",
            "歌词字号", "歌詞字號", "歌词 字号", "歌詞 字號", "歌名字号", "歌名字號", "歌名太小", "修改字号", "修改字號",
            "font size", "text size", "lyrics font size", "text too small", "300%");
        Group(2, "Common.Group.Fonts", "Search.Appearance.Fonts.Description", "字体", "font", "预览", "preview");
        Row("Appearance.Row.LatinFont.Title", "西文", "英文", "segoe");
        Row("Appearance.Row.CjkFont.Title", "中文", "雅黑");
        Row("Appearance.Row.FontWeight.Title", "字重", "weight", "粗细");
        Row("Appearance.Row.ApplyFontsToPlayerAndLyrics.Title", "同步", "歌词字体", "卡片字体", "sync");
        Row("Appearance.Row.CustomPlayerFont.Title", "自定义字体", "系统字体", "自訂字型", "本地字体", "custom font", "installed fonts");
        Group(3, "Settings.Appearance.WindowDetails", "Settings.Search.Appearance.WindowDetails");
        Row("Appearance.Row.Backdrop.Title", "backdrop", "mica", "云母", "雲母", "acrylic", "亚克力", "壓克力", "背景材质", "背景材質");
        Row("Appearance.Row.BackdropTint.Title", "浓度", "濃度", "material concentration", "backdrop tint");
        Row("Appearance.Row.Accent.Title", "强调色", "accent");
        Row("Appearance.Row.Motion.Title", "动效", "动画", "减少动画", "減少動畫", "关闭动画", "轻量动效", "輕量動效", "motion", "reduce motion", "reduced motion");

        Page(SettingsPageKey.Application);
        Group(0, "Common.Group.Application", "Search.Application.Application.Description", "应用", "應用程式", "Application");
        Row("About.Language.Title", "语言", "language", "中文");
        string[] startupTerms = ["开机自启", "开机", "启动", "自启", "登录启动", "开机启动", "随系统启动",
            "開機自啟", "開機啟動", "隨系統啟動", "startup", "autostart", "launch at login", "start with windows"];
        // The isolated page explains why startup is unavailable instead of opening the user's Windows settings.
        if (isolated)
            startupTerms = [.. startupTerms, .. AllLanguages.Select(locale => Translations.Get("About.Startup.OpenWindows", locale))];
        Row("About.Row.Startup.Title", startupTerms);
        if (!isolated) Row("About.Startup.OpenWindows");
        if (!isolated) Row("About.PlayerLink.Title", "播放器联动", "随播放器启动", "播放器連動", "隨播放器啟動",
            "跟随音乐软件", "QQ音乐启动", "网易云启动", "launch with player", "start with player", "start with Spotify");
        Row("About.PerformanceMode.Title", "性能模式", "效能模式", "省电", "省電", "轻量", "极简", "極簡", "低配", "30hz", "60hz",
            "120hz", "240hz", "帧率", "高刷", "performance", "efficiency", "minimal", "fps", "power saver");
        Row("About.SoftwareRendering.Title", "硬件加速", "硬體加速", "兼容模式", "相容模式", "显卡", "顯示卡",
            "GPU", "hardware acceleration", "compatibility mode", "software rendering");

        Group(1, "Common.Group.SettingsFile", "Search.Application.SettingsFile.Description", "默认设置", "預設設定", "defaults");
        Row("About.Row.SaveDefaults.Title", "保存默认", "覆盖我的默认设置", "覆寫我的預設設定", "replace defaults");
        Row("About.Row.ClearDefaults.Title", "清除默认", "刪除我的預設設定", "clear defaults");
        Row("About.Row.ResetAll.Title", "重置", "reset", "恢复默认", "还原", "恢复出厂设置", "恢复我的默认设置",
            "恢復出廠設定", "恢復我的預設設定", "restore my defaults", "factory reset", "restore built-in defaults");

        Group(2, "Common.Group.Diagnostics", "Search.Application.Diagnostics.Description", "打开文件夹", "開啟資料夾", "open folder");
        Row("About.Row.OpenFolder.Title", "文件夹", "folder", "打开");
        Row("About.Row.OpenFolder.Button", "settings.json", "settings.json.bak", "user-defaults.json",
            "设置目录", "設定目錄", "备份", "备份设置", "设置备份", "备份文件", "備份", "備份設定", "設定備份", "備份檔案",
            "open the settings folder", "backup", "back up settings", "settings backup");
        Row("Diagnostics.Title", "卡死", "卡顿", "卡頓", "诊断摘要", "診斷摘要", "生成摘要", "freeze", "diagnostic summary");
        Row("About.Row.LogFolder.Title", "日志", "日誌", "log", "logs", "导出");
        Row("About.Row.LogFolder.Button", "日志目录", "日誌目錄", "app.log", "logs\\app.log", "open the log folder",
            "诊断", "診斷", "diagnostics", "报错", "崩溃", "崩潰", "crash", "上报", "报告", "排查");
        Row("About.Row.ClickCheck.Title", "检查遮挡", "檢查遮擋", "遮挡", "遮擋", "挡住", "擋住", "点不动", "點不動",
            "点击无反应", "點擊無反應", "点击没反应", "點擊沒反應", "点不了", "點不了", "无法点击", "無法點擊",
            "check for overlap", "blocked", "can't click", "can’t click", "cannot click", "click not working", "unresponsive");
        Row("About.Row.TrimMemory.Title", "内存", "memory", "ram", "占用", "压缩", "释放", "工作集",
            "压缩内存占用", "壓縮記憶體佔用", "compress memory usage");

        Page(SettingsPageKey.About);
        Group(0, "About.Product.Group", "Search.About.Product.Description", "Melos", "版本", "version", "版本資訊", "关于", "關於", "about", "产品", "產品");
        Group(1, "Update.Group", "Update.AutoCheck.Description", "更新", "升级", "升級", "update", "upgrade", "installer");
        Row("Update.Status.Title", "检查更新", "檢查更新", "check for updates");
        Row("Update.Install.Folder", "更改安装位置", "換磁碟", "换盘", "安装目录", "install location", "switch drives");
        Row("Update.AutoCheck.Title", "自动更新", "自動更新", "自动检查更新", "auto update");
        Row("Update.History.Title", "历史版本", "歷史版本", "更新记录", "更新紀錄", "changelog", "release notes", "version history");
        Row("Update.PreviewCard.Title");
        if (!isolated) Row("Update.Portable.Title", "便携版", "可攜版", "portable");
        // Group 2 links to the same log folder as Application, so only index the canonical route.
        Group(3, "Common.Group.Licenses", "Search.About.Licenses.Description",
            "开源", "開源", "许可", "授權", "license", "licence", "许可证", "第三方", "依赖", "package", "apache", "mit", "gpl", "ofl");

        Page(SettingsPageKey.Sponsor);
        Group(0, "Thanks.Link", "Thanks.LinkBody");
        Group(1, "Sponsor.Qr.Group", "Search.Sponsor.Qr.Description",
            "打赏", "打賞", "赞助", "贊助", "投喂", "投餵", "请喝奶茶", "請喝奶茶", "奶茶", "咖啡", "冰美式", "微信", "支付宝", "支付寶",
            "收款码", "收款碼", "二维码", "二維碼", "sponsor", "tip", "tip jar", "donate", "coffee", "milk tea", "wechat", "alipay");
        Group(2, "Sponsor.More.Group", "Search.Sponsor.More.Description", "爱发电", "愛發電", "afdian", "ifdian", "证书", "證書", "免费", "免費", "support", "monthly");

        Page(SettingsPageKey.Thanks);
        Group(0, "Thanks.Register", "Thanks.Register.Description",
            "留名", "补登", "補登", "补登记", "補登記", "署名", "代号", "代號", "alias", "request credit", "add name");
        Group(1, "Thanks.Wall.Group", "Thanks.Wall.Description",
            "感谢名单", "感謝名單", "感谢页", "感謝頁", "致谢", "致謝", "支持者", "赞助名单", "贊助名單",
            "supporters", "supporter", "thanks", "thank you", "credits", "supporter list");
        return entries.ToArray();
    }
}
