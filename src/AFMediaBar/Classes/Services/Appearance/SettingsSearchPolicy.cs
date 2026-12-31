using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AFMediaBar.Resources;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 设置页标识。搜索索引必须在不引用任何 View 类型的前提下指出目标页面，
/// 因此这里用与视图解耦的稳定键，由设置窗口在视图层把它映射到具体页面类型。
/// Settings page identity. The search index has to name a target page without referencing any view type,
/// so it uses a stable key that the settings window maps to a concrete page in the view layer.
/// </summary>
public enum SettingsPageKey
{
    /// <summary>显示模式页。/ Display modes page.</summary>
    DisplayModes,

    /// <summary>媒体与通知页。/ Media and notifications page.</summary>
    MediaAndNotifications,

    /// <summary>交互页。/ Interaction page.</summary>
    Interaction,

    /// <summary>歌词页。/ Lyrics page.</summary>
    Lyrics,

    /// <summary>外观页。/ Appearance page.</summary>
    Appearance,

    /// <summary>应用页：版本、更新、界面语言、开机自启、设置文件与诊断日志。/ Application page: version, updates, interface language, run-at-startup, settings file, and diagnostics.</summary>
    Application,

    /// <summary>关于页：开发人员、赞助者、赞助入口、开源许可与项目信息。/ About page: developers, sponsors, the support entry, open-source licenses, and project information.</summary>
    About,

    /// <summary>请喝奶茶（赞赏）页：互动投喂口味、微信与支付宝赞赏码及爱发电入口。/ Sponsor (Tip Jar) page: playful treat picks, WeChat &amp; Alipay tip codes, and Afdian link.</summary>
    Sponsor,

    /// <summary>感谢名单页：公开致谢名单实时同步与自愿留名补登记。/ Supporters page: live public thank-you roll and opt-in alias registration.</summary>
    Thanks,
}

/// <summary>
/// 搜索命中所属的显示模式分区。显示模式页按模式切换内容，因此分组序号只在该模式内有意义：
/// 不带上模式，一次命中就会跳到另一个模式里同序号的分组上。
/// The display-mode section a hit belongs to. The display-mode page swaps its content by mode, so a group index
/// is only meaningful inside its own mode; without the mode, a hit would jump to that index in the wrong section.
/// </summary>
public enum SettingsSearchMode
{
    /// <summary>任务栏模式的设置区。/ The taskbar mode's settings section.</summary>
    Taskbar,

    /// <summary>灵动岛模式的设置区。/ The dynamic island mode's settings section.</summary>
    DynamicIsland,

    /// <summary>桌面卡片设置。/ Desktop card settings.</summary>
    DesktopCard,

    /// <summary>展开卡片设置，无需打开播放器。/ Expanded-card settings without opening the player.</summary>
    FullPanel,

    /// <summary>悬浮球模式的设置区，当前没有设置。/ The floating ball mode's section, which currently has no settings.</summary>
    FloatingBall,
}

/// <summary>
/// 搜索索引条目：一个分组在页面内的位置，以及可被搜索到的标题、说明和关键词。
/// One search index entry: where a group lives and the title, description, and keywords it answers to.
/// </summary>
/// <param name="Page">目标页面键。/ Target page key.</param>
/// <param name="GroupIndex">分组序号，与分组容器的声明顺序一致；显示模式页上它指的是所属模式分区内的序号。/ Group index matching declaration order; on the display-mode page it counts within the entry's own mode section.</param>
/// <param name="PageTitle">页面在导航栏里的名称；用它搜索会列出该页的全部分组。/ The page's navigation label; searching it lists every group on that page.</param>
/// <param name="Title">分组或选项名称。/ Group or control label.</param>
/// <param name="Description">一句话说明该分组能改什么。/ One line describing what the group can change.</param>
/// <param name="Keywords">同名选项、同义说法和英文标识，让用户用自己记得的词也能搜到。/ Option names, synonyms, and English identifiers so users can search with whatever word they remember.</param>
public readonly record struct SettingsSearchEntry(
    SettingsPageKey Page,
    int GroupIndex,
    string PageTitle,
    string Title,
    string Description,
    IReadOnlyList<string> Keywords)
{
    /// <summary>该分组所属的显示模式分区；只有显示模式页使用，其它页保持默认值。/ The display-mode section this group belongs to; only the display-mode page uses it and other pages keep the default.</summary>
    public SettingsSearchMode Mode { get; init; } = SettingsSearchMode.Taskbar;

    /// <summary>分组标题键。/ Stable resource key for the group header.</summary>
    public string GroupKey { get; init; } = string.Empty;

    /// <summary>行或动作的文案键，空值表示分组。/ Row or action resource key, empty for group entries.</summary>
    public string TargetKey { get; init; } = string.Empty;

    // Shared by rows of the same group. Used for multi-word queries only.
    internal string[] ContextTitles { get; init; } = [];

    internal SettingsSearchHit ToHit() => new(Page, GroupIndex, PageTitle, Title, Description)
    {
        Mode = Mode,
        GroupKey = GroupKey,
        TargetKey = TargetKey,
    };
}

/// <summary>
/// 一条搜索命中。/ A single search hit.
/// </summary>
/// <param name="Page">目标页面键。/ Target page key.</param>
/// <param name="GroupIndex">目标分组序号，含义见 <see cref="SettingsSearchEntry.GroupIndex"/>。/ Target group index; see <see cref="SettingsSearchEntry.GroupIndex"/> for what it counts within.</param>
/// <param name="PageTitle">页面名称。/ Page title.</param>
/// <param name="Title">分组或选项名称。/ Group or control label.</param>
/// <param name="Description">说明或所属分组。/ Description or parent group.</param>
public readonly record struct SettingsSearchHit(
    SettingsPageKey Page,
    int GroupIndex,
    string PageTitle,
    string Title,
    string Description)
{
    /// <summary>该命中所属的显示模式分区。/ The display-mode section this hit belongs to.</summary>
    public SettingsSearchMode Mode { get; init; } = SettingsSearchMode.Taskbar;

    /// <summary>分组标题键。/ Stable resource key for the group header.</summary>
    public string GroupKey { get; init; } = string.Empty;

    /// <summary>行或动作的文案键。/ Row or action resource key.</summary>
    public string TargetKey { get; init; } = string.Empty;
}

/// <summary>
/// 设置检索策略，优先匹配选项原名，再匹配别称和同一条记录里的多个词。
/// Settings search prefers literal labels, then aliases and words belonging to the same destination.
/// </summary>
public static class SettingsSearchPolicy
{
    /// <summary>限制候选项数量。/ Limit the number of suggestions.</summary>
    public const int MaxResults = 8;
    private const int MaxFallbackTerms = 8;
    private static readonly HashSet<string> EditorPickerAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "其他模式", "其他显示模式", "其他顯示模式", "other modes", "other display modes",
        "选择显示模式", "選擇顯示模式", "choose a display mode",
    };

    // Browsing is a local table of contents. Unlike text search, it must follow the visible
    // order and never suggest a section that is hidden or belongs to a different card.
    internal static IReadOnlyList<SettingsSearchHit> BrowseGroups(
        IReadOnlyList<SettingsSearchEntry> entries, SettingsPageKey page, SettingsSearchMode mode,
        IEnumerable<string> visibleHeaders)
    {
        var groups = entries.Where(x => x.Page == page && x.Mode == mode && x.TargetKey.Length == 0)
            .ToLookup(x => x.Title, StringComparer.Ordinal);
        var result = new List<SettingsSearchHit>();
        foreach (var header in visibleHeaders)
        {
            if (groups.Contains(header))
                result.Add(groups[header].First().ToHit());
            else if (page == SettingsPageKey.About)
            {
                // Diagnostics has one global search result (Application), but both pages contain it.
                var shared = entries.FirstOrDefault(x => x.TargetKey == "" &&
                    x.GroupKey == "Common.Group.Diagnostics" && x.Title == header);
                if (shared.GroupKey is not null)
                    result.Add(shared.ToHit() with { Page = page, PageTitle = SettingsSearchIndex.GetPageTitle(page), GroupIndex = result.Count });
            }
        }
        return result;
    }

    /// <summary>查找当前环境中可用的控制项与分组。/ Search settings and groups available in the current environment.</summary>
    public static IReadOnlyList<SettingsSearchHit> Search(
        string? query,
        IReadOnlyList<SettingsSearchEntry> entries,
        bool isPortable = true) => Search(query, entries, SettingsSearchMode.Taskbar, isPortable);

    internal static IReadOnlyList<SettingsSearchHit> Search(
        string? query,
        IReadOnlyList<SettingsSearchEntry> entries,
        SettingsSearchMode currentMode,
        bool isPortable = true)
    {
        if (entries is null || entries.Count == 0 || string.IsNullOrWhiteSpace(query))
            return [];

        var term = QuestionText(Fold(query));
        if (term.Length == 0)
            return [];

        // The editor switch is shared by all three surfaces, outside each one's scrollable groups.
        if (EditorPickerAliases.Contains(term) &&
            entries.Any(x => x.Page == SettingsPageKey.DisplayModes && x.GroupKey == "Settings.Capsule.Taskbar"))
        {
            var page = SettingsPageKey.DisplayModes;
            return [new SettingsSearchHit(page, 0, SettingsSearchIndex.GetPageTitle(page),
                Translations.Get(SettingsSearchIndex.EditorPickerKey),
                string.Join(" · ", Translations.Get("Settings.Edit.Capsule"), Translations.Get("Settings.Edit.Panel"),
                    Translations.Get("Settings.Edit.Desktop")))
            {
                Mode = currentMode,
                TargetKey = SettingsSearchIndex.EditorPickerKey,
            }];
        }

        var result = Find(term, entries, isPortable);
        if (result.Count > 0)
            return result;

        foreach (var marker in QuestionMarkers)
        {
            int index = term.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0 || index + marker.Length == term.Length)
                continue;
            var subject = term[..index].TrimEnd();
            var action = term[(index + marker.Length)..].TrimStart();
            // 桌面卡片怎么打开 → 打开 桌面卡片. Also try the joined phrase in the usual verb-first order.
            result = Find(subject.Length == 0 ? action : $"{action} {subject}", entries, isPortable);
            break;
        }
        return result.Count > 0 ? result : SettingsSymptomSearch.Find(term, entries);
    }

    // Common questions should retain their subject. A tray action must not become a capsule action.
    // Keep literal labels such as “滚轮怎么用” intact. Retry a split Chinese question only on a miss.
    private static string QuestionText(string term)
    {
        term = term.TrimEnd('?', '.', '。', '、', '!', '！', ' ');
        if (term.StartsWith("请问", StringComparison.Ordinal) || term.StartsWith("請問", StringComparison.Ordinal))
            term = term[2..].TrimStart(',', ' ');

        foreach (var prefix in QuestionPrefixes)
        {
            if (term.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            if (term.Length > prefix.Length && term[prefix.Length] == ' ' &&
                term.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var words = term[(prefix.Length + 1)..].Split(' ');
                return string.Join(' ', words.Where(word =>
                    !word.Equals("the", StringComparison.OrdinalIgnoreCase) &&
                    !word.Equals("a", StringComparison.OrdinalIgnoreCase)));
            }
        }
        return QuestionMarkers.Contains(term) ? string.Empty : term;
    }

    private static readonly string[] QuestionPrefixes = ["how do i", "how can i", "how to"];
    private static readonly string[] QuestionMarkers = ["怎么", "怎麼", "如何"];

    private static IReadOnlyList<SettingsSearchHit> Find(
        string term, IReadOnlyList<SettingsSearchEntry> entries, bool isPortable)
    {
        var words = term.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var joined = string.Concat(words);
        var scored = new List<(int Rank, int Order, SettingsSearchHit Hit)>();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!isPortable && entry.TargetKey == "Update.Portable.Title")
                continue;

            int score = Rank(entry, term, includePath: false);
            // Both QQ音乐 and QQ 音乐 should find the same account even if the spaced term
            // already matched another group. Avoid splitting titles for single-word input.
            if (words.Length is > 1 and <= MaxFallbackTerms)
            {
                score = Math.Min(score, Rank(entry, joined, includePath: false) + 1);
                int allWords = 12;
                foreach (string word in words)
                {
                    int rank = entry.Title.Contains(word, StringComparison.OrdinalIgnoreCase)
                        ? 0 : Rank(entry, word, includePath: true);
                    if (rank == Missing)
                    {
                        allWords = Missing;
                        break;
                    }
                    allWords += rank;
                }
                score = Math.Min(score, allWords);
            }
            if (score < Missing)
                scored.Add((score, i, entry.ToHit()));
        }

        // Prefer the most precise hit for each group. Identical labels on different surfaces
        // remain separate, while generic searches such as "lyrics" keep their breadth.
        return scored.OrderBy(candidate => candidate.Rank)
            .ThenBy(candidate => candidate.Order)
            .DistinctBy(candidate => (candidate.Hit.Page, candidate.Hit.Mode, candidate.Hit.GroupIndex))
            .Take(MaxResults)
            .Select(candidate => candidate.Hit)
            .ToArray();
    }

    private const int Missing = 1000;

    internal static string Fold(string value)
    {
        string normalized;
        try { normalized = value.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { normalized = value; }
        return string.Join(" ", normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static int Rank(SettingsSearchEntry entry, string term, bool includePath)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        bool field = entry.TargetKey.Length > 0;
        if (entry.Title.Equals(term, comparison))
            return 0;

        int score = entry.Title.StartsWith(term, comparison) ? 3
                  : entry.Title.Contains(term, comparison) ? 4 : Missing;

        // A path helps disambiguate "tray wheel", but should not return every row for "tray".
        if (!field || includePath)
        {
            if (entry.PageTitle.Contains(term, comparison))
                score = Math.Min(score, 5);
            if (entry.Description.Contains(term, comparison))
                score = Math.Min(score, 6);
            if (includePath && score == Missing)
            {
                foreach (string title in entry.ContextTitles)
                {
                    if (!title.Contains(term, comparison)) continue;
                    score = 6;
                    break;
                }
            }
        }

        foreach (var key in entry.Keywords)
        {
            if (string.IsNullOrEmpty(key))
                continue;
            if (key.Equals(term, comparison))
                return field ? 1 : 2;
            if (key.StartsWith(term, comparison))
                score = Math.Min(score, 7);
            else if (key.Contains(term, comparison))
                score = Math.Min(score, 8);
        }
        return score;
    }
}
