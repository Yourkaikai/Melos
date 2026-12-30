using System.Text.Json.Serialization;
using AFMediaBar.Classes.Services;

namespace AFMediaBar.Classes.Settings;

/// <summary>播放器文字颜色模式。 / Player text color mode.</summary>
public enum PlayerForegroundMode
{
    Automatic = 0,
    LightText = 1,
    DarkText = 2
}

/// <summary>应用主题模式。 / Application theme mode.</summary>
public enum ApplicationThemeMode
{
    Automatic = 0,
    Light = 1,
    Dark = 2
}

/// <summary>设置窗口使用的背景材质。 / Background material of the settings window.</summary>
public enum ApplicationBackdropMode
{
    FluentSolid = 0,
    Mica = 1,
    Acrylic = 2,

    /// <summary>
    /// 云母 Alt：与云母同源、底色更重的系统材质，只在 Windows 11 22000 之后的 22621+ 提供。
    /// Mica Alt: the heavier-tinted sibling of Mica, available only on Windows 11 22621 and later.
    /// </summary>
    MicaAlt = 3
}

/// <summary>强调色来源。 / Source of the accent color.</summary>
public enum AccentColorMode
{
    /// <summary>跟随系统强调色（Windows 个性化里的那一支）。 / Follow the system accent from Windows personalisation.</summary>
    System = 0,

    /// <summary>使用用户选定的强调色。 / Use the accent the user picked.</summary>
    Custom = 1,

    /// <summary>跟随当前正在播放的专辑封面主色调。 / Follow the dominant color of the current album artwork.</summary>
    FollowArtwork = 2
}

/// <summary>西文字体预设。 / Latin font preset.</summary>
public enum LatinFontPreset
{
    SegoeUi = 0,
    Arial = 1,
    Calibri = 2,
    Verdana = 3,
    Consolas = 4,
    TimesNewRoman = 5,

    /// <summary>随程序打包的 Inter（OFL）：几何感无衬线，与 Noto 同门。 / Bundled Inter (OFL): geometric sans from the same family as Noto.</summary>
    Inter = 6
}

/// <summary>中文字体预设。 / CJK font preset.</summary>
public enum CjkFontPreset
{
    SystemDefault = 0,
    MicrosoftYaHei = 1,
    DengXian = 2,
    SimSun = 3,
    SimHei = 4,
    KaiTi = 5,
    FangSong = 6,

    /// <summary>随程序打包的 Noto Sans SC 子集（OFL）：紧凑现代，400/500/700 三档真实字重。
    /// Bundled Noto Sans SC subset (OFL): compact and modern, with real 400/500/700 weights.</summary>
    NotoSansSc = 7
}

/// <summary>
/// 集中保存外观页设置，并生成稳定的 WPF 字体回退链。
/// Stores appearance-page settings and builds a stable WPF font fallback chain.
/// </summary>
[method: JsonConstructor]
public readonly record struct AppearanceSettings(
    LatinFontPreset LatinFont,
    CjkFontPreset CjkFont,
    int FontWeight,
    PlayerForegroundMode PlayerForegroundMode,
    // 该选项已从 UI 与呈现逻辑移除；字段保留在模型里以保持序列化形态不变，值不再影响任何行为。
    // The option was removed from the UI and the rendering logic; the field stays in the model so the serialized shape does not
    // change, and its value no longer affects anything.
    bool EnhancedReadability,
    ApplicationThemeMode ApplicationThemeMode,
    ApplicationBackdropMode BackdropMode,
    // 以下三项都是纯新增字段：旧设置文件缺字段时反序列化保留这里的默认值，`Normalize()` 再把它夹进合法区间，
    // 因此按 `SettingsPersistenceService` 的规则不升 schema 版本、不写迁移段。
    // The three fields below are purely additive: an older file that lacks them deserializes to the defaults declared here and
    // `Normalize()` clamps them into range, so per the persistence service's rule the schema version does not move and no
    // migration block is written.
    AccentColorMode AccentColorMode,
    string AccentColor,
    // 可空不是装饰：旧设置文件里没有这个字段，反序列化会把"缺字段"给成 null，而 0 是一个会被夹到下限的合法输入。
    // 两者必须分得开，因此"未设置"用 null 表达，取值统一走 `ResolveBackdropTintOpacityPercent`。
    // The nullability is not decoration: an older settings file has no such field, so deserialization hands "missing" over as
    // null, while 0 is a legal input that would merely be clamped to the lower bound. The two have to stay distinguishable, so
    // "not set" is expressed as null and every reader goes through `ResolveBackdropTintOpacityPercent`.
    int? BackdropTintOpacityPercent)
{
    /// <summary>
    /// 是否将外观页选择的字体同步应用于任务栏胶囊、音乐卡片与专注模式歌词。默认开启；
    /// 保持预设 Inter / Noto Sans SC 或“跟随系统”时仍保留 Melos 精调的 Inter + Noto Sans SC，
    /// 只有用户明确切换自定义西文/中文字体时才会优先使用用户所选字体；关闭时始终锁定精调字体。
    /// Whether font selections on the Appearance page also apply to the taskbar capsule, music cards, and Focus Mode lyrics.
    /// Enabled by default: keeping Inter / Noto Sans SC or System Default preserves Melos's curated stack, while explicitly chosen
    /// custom fonts take precedence; turning this off locks player/lyrics surfaces to Inter + Noto Sans SC.
    /// </summary>
    public bool ApplyFontsToPlayerAndLyrics { get; init; } = true;

    /// <summary>仅控制设置界面的玻璃效果，旧配置默认开启。 / Glass on settings surfaces only, enabled for existing profiles.</summary>
    public bool SettingsGlassEnabled { get; init; } = true;

    /// <summary>优先用于播放文字的系统字体，空值沿用预设。 / Installed player typeface, or empty to use the presets.</summary>
    public string CustomPlayerFont { get; init; } = string.Empty;

    [JsonIgnore]
    internal string ActivePlayerFont => ApplyFontsToPlayerAndLyrics
        ? InstalledPlayerFonts.Resolve(CustomPlayerFont) : string.Empty;

    /// <summary>
    /// 字体粗细下限。取 OpenType 的 Thin：WPF 只有 100–900 九个真实字重，界面按 100 步进在三者之间取值，
    /// 因此下限必须落在真实字重上，否则滑杆会停在一个会被就近取整的值上。
    /// Lower font-weight bound: OpenType Thin. WPF has only the nine real weights from 100 to 900, the interface steps by 100
    /// across them, and the bound therefore has to land on a real weight instead of a value that is only rounded to one.
    /// </summary>
    public const int MinimumFontWeight = 100;

    /// <summary>字体粗细上限（OpenType Black）。 / Upper font-weight bound (OpenType Black).</summary>
    public const int MaximumFontWeight = 900;

    /// <summary>
    /// 横向胶囊的小字号需要清楚的笔画。600 匹配内置 Inter SemiBold 和 Noto Sans SC Bold。
    /// At capsule sizes this request selects the actual Inter SemiBold and Noto Sans SC Bold faces.
    /// </summary>
    public const int MinimumPlayerFontWeight = 600;

    /// <summary>
    /// 字体粗细滑杆的步进。间距必须等于真实字重的间隔：100–900 之间只有九个字形族，
    /// 用 50 或 10 步进会产生大量看起来完全相同的取值。
    /// Step of the font-weight slider. The spacing must equal the real weight interval: only nine typeface weights exist between
    /// 100 and 900, so stepping by 50 or 10 would produce many values that look exactly alike.
    /// </summary>
    public const int FontWeightStep = 100;

    /// <summary>
    /// 材质底色浓度的下限。低于它时系统材质几乎完全透明，浅色壁纸上的深色主题文字会失去可读性；
    /// 与上限一起构成滑杆区间，取值区间只有这一处权威。
    /// Lower bound of the material tint concentration. Below it the system material is almost fully transparent and dark-theme
    /// text on a bright wallpaper loses legibility; together with the upper bound this is the only authority for the slider range.
    /// </summary>
    public const int MinimumBackdropTintOpacityPercent = 30;

    /// <summary>材质底色浓度的上限（100% 即不透明底色）。 / Upper bound of the material tint concentration (100% is an opaque surface).</summary>
    public const int MaximumBackdropTintOpacityPercent = 100;

    /// <summary>材质底色浓度的滑杆步进。 / Slider step of the material tint concentration.</summary>
    public const int BackdropTintOpacityStep = 5;

    /// <summary>
    /// 材质底色浓度的默认值（60%）。
    ///
    /// 这一档来自实测：Windows 的 Accent 模糊路径在 80% 底色下，窗口内的亮度标准差只有 2.1（背后壁纸是 42.5），
    /// 模糊几乎看不出来、观感与纯色无异；60% 时标准差升到 3.9 且窗口内能看出背后壁纸的明暗结构，同时深色主题的
    /// 文字仍然落在足够暗的底色上。想回到旧观感的用户把滑杆推到 80% 即可。
    /// Default concentration (60%).
    ///
    /// The value comes from measurement: with an 80% tint the accent blur path leaves a luminance deviation of only 2.1 inside the
    /// window (the wallpaper behind it measures 42.5), so the blur is imperceptible and reads as a solid surface; at 60% the
    /// deviation rises to 3.9 and the wallpaper's light/dark structure becomes visible, while dark-theme text still sits on a
    /// dark enough base. Anyone who wants the old look can push the slider back to 80%.
    /// </summary>
    public const int DefaultBackdropTintOpacityPercent = 60;

    /// <summary>
    /// 自选强调色的出厂值：青蓝高光（#00D2FF）。选到"自定义"但还没挑颜色时用它，界面上因此永远有一个具体颜色可显示。
    /// Factory value of the custom accent (#00D2FF). Used when "custom" is selected before a colour is picked,
    /// so the interface always has a concrete colour to show.
    /// </summary>
    public const string DefaultAccentColorHex = "#00D2FF";

    public static AppearanceSettings Default { get; } = new(
        LatinFontPreset.Inter,
        CjkFontPreset.NotoSansSc,
        200,
        PlayerForegroundMode.Automatic,
        false,
        ApplicationThemeMode.Automatic,
        ApplicationBackdropMode.FluentSolid,
        AccentColorMode.FollowArtwork,
        DefaultAccentColorHex,
        55);

    public AppearanceSettings Normalize()
    {
        var defaults = Default;
        var normalized = this with
        {
            CustomPlayerFont = InstalledPlayerFonts.Resolve(CustomPlayerFont),
            LatinFont = Enum.IsDefined(LatinFont) ? LatinFont : defaults.LatinFont,
            CjkFont = Enum.IsDefined(CjkFont) ? CjkFont : defaults.CjkFont,
            PlayerForegroundMode = Enum.IsDefined(PlayerForegroundMode) ? PlayerForegroundMode : defaults.PlayerForegroundMode,
            ApplicationThemeMode = Enum.IsDefined(ApplicationThemeMode) ? ApplicationThemeMode : defaults.ApplicationThemeMode,
            BackdropMode = Enum.IsDefined(BackdropMode) ? BackdropMode : defaults.BackdropMode,
            AccentColorMode = Enum.IsDefined(AccentColorMode) ? AccentColorMode : defaults.AccentColorMode,
            // 强调色存的是十六进制文本：旧文件、手改文件或将来格式变化都可能给出无法解析的值，此时 MUST 回退到默认色
            // 而不是把空值写进调色板（那会让整套强调色画刷变成透明）。
            // The accent is stored as hexadecimal text: an older file, a hand-edited file, or a future format can all produce an
            // unparsable value, and that MUST fall back to the default instead of feeding an empty colour into the palette, which
            // would turn every accent brush transparent.
            AccentColor = Classes.Utils.ColorHex.TryParse(AccentColor, out var accent)
                ? Classes.Utils.ColorHex.Format(accent)
                : defaults.AccentColor,
            BackdropTintOpacityPercent = ResolveBackdropTintOpacityPercent(),
            FontWeight = SnapFontWeight(FontWeight)
        };
        return normalized;
    }

    /// <summary>
    /// 材质浓度的生效值：旧设置文件缺字段（null）取文档化默认值，越界值按滑杆区间夹取。
    /// Effective material concentration: a missing field in an older settings file (null) takes the documented default, and an
    /// out-of-range value is clamped to the slider's range.
    /// </summary>
    public int ResolveBackdropTintOpacityPercent() => BackdropTintOpacityPercent is { } percent
        ? Math.Clamp(percent, MinimumBackdropTintOpacityPercent, MaximumBackdropTintOpacityPercent)
        : DefaultBackdropTintOpacityPercent;

    /// <summary>
    /// 把任意粗细吸附到最近的真实字重并夹取。旧设置文件里可能存在 350 或 250 这类值，
    /// 不吸附的话界面会显示一个滑杆位置无法表达的读数。
    /// Snaps any weight onto the nearest real weight and clamps it. Older settings files may hold values such as 350 or 250, and
    /// without this snap the interface would show a reading its own slider position cannot express.
    /// </summary>
    /// <param name="fontWeight">待换算的粗细。/ Weight to normalize.</param>
    public static int SnapFontWeight(int fontWeight)
    {
        var snapped = (int)Math.Round(fontWeight / (double)FontWeightStep, MidpointRounding.AwayFromZero) * FontWeightStep;
        return Math.Clamp(snapped, MinimumFontWeight, MaximumFontWeight);
    }

    /// <summary>
    /// 播放器正文和歌词保留用户选择的更粗字重。 / Keeps heavier user selections above the player minimum.
    /// </summary>
    public static int ResolvePlayerTextFontWeight(int fontWeight) =>
        Math.Max(SnapFontWeight(fontWeight), MinimumPlayerFontWeight);

    /// <summary>
    /// 从字体链字符串构造 WPF <see cref="System.Windows.Media.FontFamily"/>。
    /// WPF 的 <c>new FontFamily(string)</c> 会先按逗号拆分回退链，把 <c>pack://application:,,,/...</c>
    /// 自身携带的三个逗号劈碎，导致打包的 Inter / Noto Sans SC 静默失效并回退到微软雅黑；
    /// 将 <c>pack://application:,,,/</c> 作为 <c>baseUri</c> 传入、条目改写为无逗号的
    /// <c>/AFMediaBar;component/...</c> 路径后，WPF 在主程序、预览工具与测试宿主中都能稳定命中内置字体。
    /// Builds a WPF <see cref="System.Windows.Media.FontFamily"/> whose pack:// bundled fonts actually load.
    /// <c>new FontFamily(string)</c> splits fallback chains on commas before parsing URIs, shredding the three
    /// commas inside <c>pack://application:,,,/</c> and silently falling back to system fonts. Passing the pack
    /// root as <c>baseUri</c> with comma-free <c>/AFMediaBar;component/...</c> entries resolves bundled fonts reliably.
    /// </summary>
    public static System.Windows.Media.FontFamily CreateFontFamily(string familySource)
    {
        if (string.IsNullOrWhiteSpace(familySource))
            return System.Windows.SystemFonts.MessageFontFamily;

        const string packPrefix = "pack://application:,,,/";
        if (!familySource.Contains(packPrefix, StringComparison.OrdinalIgnoreCase))
            return new System.Windows.Media.FontFamily(familySource);

        var segments = familySource.Split(packPrefix, StringSplitOptions.None);
        var builder = new System.Text.StringBuilder(familySource.Length + 32);
        for (int i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (i > 0)
            {
                if (!segment.StartsWith("AFMediaBar;component/", StringComparison.OrdinalIgnoreCase))
                    builder.Append("/AFMediaBar;component/");
                else
                    builder.Append('/');
            }
            builder.Append(segment);
        }

        if (!UriParser.IsKnownScheme("pack"))
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(
                typeof(System.IO.Packaging.PackUriHelper).TypeHandle);
        }

        return new System.Windows.Media.FontFamily(
            new Uri(packPrefix, UriKind.Absolute),
            builder.ToString());
    }

    /// <summary>打包的 Inter 字体族。 / Bundled Inter family.</summary>
    public const string BundledInterFamilySource = "pack://application:,,,/Resources/Fonts/#Inter";

    /// <summary>打包的 Noto Sans SC 字体族（子集，罕见字由链后的系统字体兜底）。 / Bundled Noto Sans SC family (subset; rare glyphs fall through to the system fonts behind it).</summary>
    public const string BundledNotoSansScFamilySource = "pack://application:,,,/Resources/Fonts/#Noto Sans SC";

    /// <summary>生成西文优先、中文和东亚字符回退在后的字体链。 / Builds a Latin-first fallback chain with CJK coverage.</summary>
    public string ResolveFontFamilySource(string systemFontFamily)
    {
        var latin = LatinFont switch
        {
            LatinFontPreset.Arial => "Arial",
            LatinFontPreset.Calibri => "Calibri",
            LatinFontPreset.Verdana => "Verdana",
            LatinFontPreset.Consolas => "Consolas",
            LatinFontPreset.TimesNewRoman => "Times New Roman",
            LatinFontPreset.Inter => BundledInterFamilySource,
            _ => "Segoe UI Variable Text, Segoe UI"
        };
        var cjk = CjkFont switch
        {
            CjkFontPreset.MicrosoftYaHei => "Microsoft YaHei UI",
            CjkFontPreset.DengXian => "DengXian",
            CjkFontPreset.SimSun => "SimSun",
            CjkFontPreset.SimHei => "SimHei",
            CjkFontPreset.KaiTi => "KaiTi",
            CjkFontPreset.FangSong => "FangSong",
            // 打包的是子集：裁掉的生僻字 MUST 还能从系统字体里找到，因此这里把系统字体接在后面而不是替换掉。
            // The bundle is a subset: dropped rare glyphs MUST still resolve from the system font, so it is
            // appended here instead of replacing it.
            CjkFontPreset.NotoSansSc => string.IsNullOrWhiteSpace(systemFontFamily)
                ? BundledNotoSansScFamilySource
                : $"{BundledNotoSansScFamilySource}, {systemFontFamily}",
            _ => systemFontFamily
        };

        return string.Join(", ", new[]
        {
            latin,
            cjk,
            "Microsoft JhengHei UI",
            "Yu Gothic UI",
            "Malgun Gothic"
        }.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 播放器胶囊、展开卡片与桌面卡片共用的字体链。开启 <see cref="ApplyFontsToPlayerAndLyrics"/> 且用户主动切换了非默认字体时，
    /// 优先使用用户选定的字体并保留 Inter / Noto Sans SC 与系统字体兜底；否则使用精调的 Inter + Noto Sans SC。
    /// Shared player font stack for the capsule, cards, and timed lyrics. When <see cref="ApplyFontsToPlayerAndLyrics"/> is enabled
    /// and the user picked a non-default Latin or CJK preset, those fonts take precedence with bundled Inter/Noto and system fallbacks.
    /// </summary>
    public string ResolvePlayerFontFamilySource(string systemFontFamily)
    {
        var cjkFallback = string.IsNullOrWhiteSpace(systemFontFamily)
            ? "Microsoft YaHei UI"
            : systemFontFamily;

        if (!ApplyFontsToPlayerAndLyrics)
        {
            return string.Join(", ", new[]
            {
                BundledInterFamilySource,
                BundledNotoSansScFamilySource,
                "Segoe UI Variable Text",
                "Segoe UI",
                cjkFallback,
                "Microsoft JhengHei UI",
            }.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase));
        }

        var chosenLatin = LatinFont switch
        {
            LatinFontPreset.Arial => "Arial",
            LatinFontPreset.Calibri => "Calibri",
            LatinFontPreset.Verdana => "Verdana",
            LatinFontPreset.Consolas => "Consolas",
            LatinFontPreset.TimesNewRoman => "Times New Roman",
            LatinFontPreset.SegoeUi => "Segoe UI Variable Text, Segoe UI",
            _ => BundledInterFamilySource
        };

        var chosenCjk = CjkFont switch
        {
            CjkFontPreset.MicrosoftYaHei => "Microsoft YaHei UI",
            CjkFontPreset.DengXian => "DengXian",
            CjkFontPreset.SimSun => "SimSun",
            CjkFontPreset.SimHei => "SimHei",
            CjkFontPreset.KaiTi => "KaiTi",
            CjkFontPreset.FangSong => "FangSong",
            // 保留“跟随系统”与 NotoSansSc 为精调的内置 Noto Sans SC，确保未显式更换中文字体的用户仍获得最佳排版观感。
            // Preserve curated Noto Sans SC when CJK is NotoSansSc or SystemDefault so default users keep optimal typography.
            _ => BundledNotoSansScFamilySource
        };

        return string.Join(", ", new[]
        {
            ActivePlayerFont,
            chosenLatin,
            chosenCjk,
            BundledInterFamilySource,
            BundledNotoSansScFamilySource,
            "Segoe UI Variable Text",
            "Segoe UI",
            cjkFallback,
            "Microsoft JhengHei UI",
        }.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 生成专注模式（WebView2）自定义西文字体的 CSS 字体族名称；未开启字体同步或使用默认 Inter 时返回空字符串以保留舞台原生西文字体。
    /// Resolves the custom Latin CSS font-family name for Focus Mode (WebView2); returns empty when sync is disabled or default Inter is active.
    /// </summary>
    public string ResolveFocusLatinFontCss()
    {
        if (!ApplyFontsToPlayerAndLyrics)
            return string.Empty;

        var preset = LatinFont switch
        {
            LatinFontPreset.Arial => "\"Arial\"",
            LatinFontPreset.Calibri => "\"Calibri\"",
            LatinFontPreset.Verdana => "\"Verdana\"",
            LatinFontPreset.Consolas => "\"Consolas\"",
            LatinFontPreset.TimesNewRoman => "\"Times New Roman\"",
            LatinFontPreset.SegoeUi => "\"Segoe UI Variable Text\", \"Segoe UI\"",
            _ => string.Empty
        };
        var family = ActivePlayerFont;
        if (family.Length == 0) return preset;
        var preferred = $"\"{family}\"";
        return preset.Length == 0 || preset == preferred ? preferred : $"{preferred}, {preset}";
    }

    /// <summary>
    /// 生成专注模式（WebView2）自定义中文字体的 CSS 字体族名称；未开启字体同步或使用默认 Noto Sans SC / 跟随系统时返回空字符串以保留舞台原生中文字体。
    /// Resolves the custom CJK CSS font-family name for Focus Mode (WebView2); returns empty when sync is disabled or default Noto Sans SC / System Default is active.
    /// </summary>
    public string ResolveFocusCjkFontCss()
    {
        if (!ApplyFontsToPlayerAndLyrics)
            return string.Empty;

        return CjkFont switch
        {
            CjkFontPreset.MicrosoftYaHei => "\"Microsoft YaHei UI\", \"Microsoft YaHei\"",
            CjkFontPreset.DengXian => "\"DengXian\"",
            CjkFontPreset.SimSun => "\"SimSun\"",
            CjkFontPreset.SimHei => "\"SimHei\"",
            CjkFontPreset.KaiTi => "\"KaiTi\"",
            CjkFontPreset.FangSong => "\"FangSong\"",
            _ => string.Empty
        };
    }

    /// <summary>
    /// 生成专注模式（WebView2）可用的 CSS <c>font-family</c> 列表；未开启字体同步或保持默认精调字体时返回空字符串以沿用内置样式表。
    /// Builds a CSS <c>font-family</c> stack for Focus Mode (WebView2); returns empty when sync is disabled or factory curated fonts are active.
    /// </summary>
    public string ResolveFocusFontFamilyCss()
    {
        if (!ApplyFontsToPlayerAndLyrics)
            return string.Empty;

        var customLatin = ResolveFocusLatinFontCss();
        var customCjk = ResolveFocusCjkFontCss();
        if (string.IsNullOrEmpty(customLatin) && string.IsNullOrEmpty(customCjk))
            return string.Empty;

        var parts = new List<string>(6);
        if (!string.IsNullOrEmpty(customLatin)) parts.Add(customLatin);
        if (!string.IsNullOrEmpty(customCjk)) parts.Add(customCjk);
        parts.Add("\"Inter\"");
        parts.Add("\"Noto Sans SC\"");
        parts.Add("\"Segoe UI\"");
        parts.Add("sans-serif");
        return string.Join(", ", parts);
    }
}
