using System;
using System.Collections.Generic;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 仅在原文和标签搜索都没有结果时识别设置相关的口语描述。未知词和相互冲突的要求都不猜。
/// A local fallback for descriptions of symptoms. Never discard unrecognised words or conflicting scopes.
/// </summary>
internal static class SettingsSymptomSearch
{
    [Flags]
    private enum Meaning : long
    {
        Filler = 0,
        Bar = 1 << 0,
        Show = 1 << 1,
        Hide = 1 << 2,
        Missing = 1 << 3,
        Width = 1 << 4,
        Fixed = 1 << 5,
        Resizing = 1 << 6,
        Idle = 1 << 7,
        Disc = 1 << 8,
        Wheel = 1 << 9,
        Device = 1 << 10,
        Volume = 1 << 11,
        Launch = 1 << 12,
        Player = 1 << 13,
        Web = 1 << 14,
        Allow = 1 << 15,
        Specific = 1 << 16,
        Lyrics = 1 << 17,
        Timing = 1 << 18,
        Close = 1 << 19,
        Negative = 1 << 20,
        Playing = 1 << 21,
        When = 1 << 22,
        Title = 1 << 23,
        Icon = 1 << 24,
        Brand = 1 << 25,
        Number = 1 << 26,
        TimeUnit = 1 << 27,
        Tray = 1L << 28,
        Monitor = 1L << 29,
        Spectrum = 1L << 30,
        Local = 1L << 31,
        TrackChange = 1L << 32,
        Crowded = 1L << 33,
        Takeover = 1L << 34,
        Parts = 1L << 35,
        Video = 1L << 36,
        Audio = 1L << 37,
        Restore = 1L << 38,
        Place = 1L << 39,
        Desktop = 1L << 40,
        Remaining = 1L << 41,
        SourceList = 1L << 42,
        Automatic = 1L << 43,
        Alignment = 1L << 44,
        Source = 1L << 45,
        Add = 1L << 46,
        Shortcut = 1L << 47,
        Switch = 1L << 48,
        Level = 1L << 49,
        Turn = 1L << 50,
        Choose = 1L << 51,
        Verse = 1L << 52,
        Music = 1L << 53,
        ScreenRole = 1L << 54,
        Second = 1L << 55,
        Forward = 1L << 56,
        Direction = 1L << 57,
        Controls = 1L << 58,
    }

    internal static IReadOnlyList<SettingsSearchHit> Find(string query, IReadOnlyList<SettingsSearchEntry> entries)
    {
        if (query.Length is < 3 or > 96 || !TryRead(query, out Meaning words))
            return [];

        bool Has(Meaning terms) => (words & terms) == terms;
        bool Any(Meaning terms) => (words & terms) != 0;
        bool Only(Meaning allowed) => (words & ~allowed) == 0;
        const Meaning visibility = Meaning.Show | Meaning.Hide | Meaning.Missing | Meaning.Close;

        // Scope words matter. "Hide the bar when not playing" is not the main switch.
        // "Second monitor" names a screen, "a second earlier" names a duration.
        if (Has(Meaning.Second))
            words = (words & ~Meaning.Second) | (Has(Meaning.Monitor) ? Meaning.ScreenRole : Meaning.TimeUnit);
        if (Has(Meaning.Number) && !Has(Meaning.TimeUnit))
            return [];
        if (Has(Meaning.TimeUnit))
            words = (words & ~(Meaning.TimeUnit | Meaning.Number)) | Meaning.Timing;
        if (Has(Meaning.Negative | Meaning.Music | Meaning.Parts) && !Has(Meaning.Player))
            words = (words & ~Meaning.Negative) | Meaning.Idle;
        // "Turn the music down" concerns volume. "Turn off music" has a different meaning.
        if (Has(Meaning.Music | Meaning.Wheel | Meaning.Turn | Meaning.Direction))
            words |= Meaning.Volume;
        if (Has(Meaning.Controls))
            words = (words & ~Meaning.Controls) | (Has(Meaning.Music | Meaning.Bar) ? 0 : Meaning.Parts);
        words &= ~(Meaning.Music | Meaning.Direction);
        if (Has(Meaning.Negative | Meaning.Player) && !Has(Meaning.Brand) &&
            (words & (Meaning.Spectrum | Meaning.Disc | Meaning.Bar | Meaning.Parts)) != 0)
            words = (words & ~(Meaning.Negative | Meaning.Launch)) | Meaning.Idle;
        if (Has(Meaning.Negative | Meaning.Playing))
            words = (words & ~(Meaning.Negative | Meaning.Playing)) | Meaning.Idle;
        if (Has(Meaning.Negative))
            words = (words & ~Meaning.Negative) | Meaning.Missing;
        if (Has(Meaning.When | Meaning.Close | Meaning.Player) && !Has(Meaning.Brand))
            words |= Meaning.Idle;
        if (Has(Meaning.Idle))
            words &= ~(Meaning.When | Meaning.Playing);
        else if (Has(Meaning.When) && !Has(Meaning.Playing) && !Has(Meaning.Close))
            words &= ~Meaning.When;

        const Meaning app = Meaning.Player | Meaning.Brand | Meaning.Local;
        const Meaning player = app | Meaning.Source;
        const Meaning audible = Meaning.Volume | Meaning.Audio;

        // Lyrics may be compared to the *sound*, but changing device volume is another request.
        if (Has(Meaning.Lyrics | Meaning.Place) && Any(Meaning.Restore | Meaning.Forward))
            words = (words & ~(Meaning.Restore | Meaning.Forward)) | Meaning.Timing;
        if (Has(Meaning.Lyrics) && Any(Meaning.Timing | Meaning.Alignment) &&
            Only(Meaning.Lyrics | Meaning.Timing | app | Meaning.Device | Meaning.Show | Meaning.Audio |
                 Meaning.Alignment | Meaning.Allow | Meaning.Playing | Meaning.Place | Meaning.Verse))
            return Match("Panel.LyricTiming.Title");

        // An audio output is a device. An explicit volume request cannot also switch devices.
        if (Has(Meaning.Wheel))
        {
            const Meaning wheel = Meaning.Bar | Meaning.Wheel | Meaning.Specific;
            if (Has(Meaning.Device) && Only(wheel | Meaning.Device | Meaning.Switch | Meaning.Audio))
                return Match("DisplayModes.Rest.Row.DeviceButton.Title", offerWheelBinding: true);
            if (Any(audible) && Only(wheel | audible | Meaning.Level | Meaning.Turn | Meaning.Player))
                return Match("DisplayModes.Rest.Row.VolumeButton.Title", offerWheelBinding: true);
        }

        // Adding a playback source differs from adding an application shortcut.
        if (Has(Meaning.Player) && Any(Meaning.Add | Meaning.Launch | Meaning.Shortcut) &&
            !Has(Meaning.Tray | Meaning.Wheel) &&
            Only(app | Meaning.Add | Meaning.Launch | Meaning.Shortcut | Meaning.Wheel | Meaning.Disc | Meaning.Idle | Meaning.Tray |
                 (Has(Meaning.Launch) ? Meaning.Choose : 0)))
            return Match("Media.QuickLaunch.FromNote.Title");

        // A request to restrict sources is different from including a browser or detecting a missing app.
        const Meaning source = player | Meaning.Web | Meaning.Video | Meaning.Allow | Meaning.Title |
            Meaning.Show | Meaning.Bar | Meaning.Takeover | Meaning.Crowded | Meaning.Choose;
        if ((Has(Meaning.SourceList) && Only(source | Meaning.SourceList | Meaning.Specific)) ||
            (Has(Meaning.Specific | Meaning.Player) && Only(Meaning.Specific | player | Meaning.Allow | Meaning.Show | Meaning.Bar | Meaning.Choose)))
            return Match("Media.SourceFilter.Title");
        if (Has(Meaning.Source) && Any(Meaning.Allow | Meaning.Add | Meaning.Show) &&
            Only(source | Meaning.Add))
            return Match("Media.AllowOtherSources.Title");
        if ((Has(Meaning.Web) || Has(Meaning.Video | Meaning.Player) && !Has(Meaning.Bar)) && Only(source | visibility))
            return Match("Media.AllowOtherSources.Title");
        if (Has(Meaning.Local | Meaning.Player) && Any(Meaning.Title | Meaning.Show | Meaning.Allow) &&
            Only(player | Meaning.Title | Meaning.Show | Meaning.Allow | Meaning.Bar))
            return Match("Media.AllowOtherSources.Title");

        if (words != Meaning.Disc && Has(Meaning.Disc) &&
            Only(Meaning.Disc | Meaning.Bar | Meaning.Icon | Meaning.Idle | visibility |
                 (Has(Meaning.Idle) ? Meaning.Player | Meaning.Launch : 0)))
            return Match("DisplayModes.Rest.Component.QuickLaunchNote");
        if (Has(Meaning.Idle) && Has(Meaning.Parts) &&
            Only(Meaning.Idle | Meaning.Parts | Meaning.Bar | Meaning.Player | visibility | Meaning.Choose | Meaning.Specific | Meaning.Allow))
            return Match("Settings.Capsule.Idle");
        if (Has(Meaning.Idle) && Only(Meaning.Idle | Meaning.Bar | Meaning.Player | visibility | Meaning.Spectrum))
        {
            if (Has(Meaning.Spectrum)) return Match("Settings.Preview.IdleSpectrum");
            if (words != Meaning.Idle) return Match("Settings.Capsule.Idle");
        }

        // Prefer an explicit display, then a request to restore the bar. Never confuse the tray itself
        // with the bar, or a desktop card's own visibility with a request to return to the taskbar.
        if (Has(Meaning.Monitor) &&
            (Has(Meaning.Bar) && Any(Meaning.Show | Meaning.Missing | Meaning.Place | Meaning.Restore | Meaning.Switch) ||
             Has(Meaning.Missing | Meaning.Switch) || Has(Meaning.ScreenRole | Meaning.Place)) &&
            Only(Meaning.Monitor | Meaning.Bar | Meaning.Place | Meaning.Restore | visibility | Meaning.Specific | Meaning.Switch | Meaning.ScreenRole))
            return Match("Common.TargetMonitor");
        if (Has(Meaning.Bar) && Any(visibility | Meaning.Restore | Meaning.Launch | Meaning.Turn) &&
            (Only(Meaning.Bar | visibility | Meaning.Launch | Meaning.Turn | Meaning.Restore | Meaning.ScreenRole) ||
             Only(Meaning.Bar | Meaning.Player | visibility | Meaning.Restore) ||
             Has(Meaning.Restore) && Only(Meaning.Bar | Meaning.Desktop | Meaning.Restore | Meaning.Show) ||
             Has(Meaning.Tray) && Any(Meaning.Remaining | Meaning.Restore | Meaning.Show) &&
                 Only(Meaning.Bar | Meaning.Tray | Meaning.Remaining | Meaning.Restore | Meaning.Show | Meaning.Missing)))
            return Match("DisplayModes.Placement.Row.Enabled.Title");
        if (Has(Meaning.Missing) && Any(Meaning.Player | Meaning.Playing) &&
            Only(player | Meaning.Playing | Meaning.Missing | Meaning.Bar | Meaning.Show | Meaning.Allow |
                 Meaning.Launch | Meaning.Title | Meaning.Audio | (Has(Meaning.Playing) ? Meaning.When : 0)))
            return Match("Media.Diagnostic.RefreshRow.Title");

        const Meaning dimensions = Meaning.Bar | Meaning.Width | Meaning.Fixed | Meaning.Resizing | Meaning.Title |
            Meaning.TrackChange | Meaning.Icon | Meaning.Crowded | Meaning.Monitor | Meaning.Automatic | Meaning.Specific | Meaning.Player;
        if (words == (Meaning.Fixed | Meaning.Width) ||
            (Only(dimensions) && Any(Meaning.Bar | Meaning.TrackChange) &&
             (Has(Meaning.Icon | Meaning.Crowded) || !Has(Meaning.Icon) &&
              (Has(Meaning.Fixed | Meaning.Width) || Has(Meaning.Resizing) || Has(Meaning.Title | Meaning.Width)))))
            return Match("DisplayModes.Width.Row.Fixed.Title");

        return [];

        // Resolve against the caller's index, never a cached page or a newly constructed control.
        // The tray and the capsule have identically named wheel bindings on different surfaces.
        IReadOnlyList<SettingsSearchHit> Match(string key, bool offerWheelBinding = false)
        {
            SettingsSearchHit? first = null, binding = null;
            foreach (var entry in entries)
            {
                if ((entry.TargetKey.Length == 0 ? entry.GroupKey : entry.TargetKey) == key)
                {
                    first = entry.ToHit();
                    if (!offerWheelBinding) break;
                }
                if (offerWheelBinding && entry.GroupKey == "Common.Group.InAppRestLayer" &&
                    entry.TargetKey == "Interaction.Wheel.Primary.Title")
                    binding = entry.ToHit();
            }
            if (first is not { } hit)
                return binding is { } alone ? [alone] : [];
            return binding is { } alternative ? [hit, alternative] : [hit];
        }
    }

    // Prefer longer Chinese compounds (播放条, 播放器) to their parts. Match an entire English
    // word at a time; "another" must not become a sequence of short words we happen to know.
    private static bool TryRead(ReadOnlySpan<char> text, out Meaning words)
    {
        words = Meaning.Filler;
        var dictionary = Vocabulary.GetAlternateLookup<ReadOnlySpan<char>>();
        while (!text.IsEmpty)
        {
            if (" ,，。、?？!！".Contains(text[0]) || text[0] == '.' && (text.Length == 1 || char.IsWhiteSpace(text[1])))
            {
                text = text[1..];
                continue;
            }

            int count = 0;
            if (char.IsAsciiDigit(text[0]))
            {
                while (count < text.Length && char.IsAsciiDigit(text[count])) count++;
                if (count > 4) return false;
                if (count + 1 < text.Length && text[count] == '.' && char.IsAsciiDigit(text[count + 1]))
                {
                    int start = ++count;
                    while (count < text.Length && char.IsAsciiDigit(text[count])) count++;
                    if (count == start || count - start > 3) return false;
                }
                words |= Meaning.Number;
                text = text[count..];
                continue;
            }
            while (count < text.Length && (char.IsAsciiLetterOrDigit(text[count]) || text[count] is '\'' or '’' or '-'))
                count++;
            if (count == 0)
            {
                // Latin names and Chinese text can touch. Cap the Chinese compound length.
                count = 1;
                while (count < text.Length && count < 8 && text[count] is >= '\u3400' and <= '\u9fff')
                    count++;
                while (count > 0 && !dictionary.ContainsKey(text[..count])) count--;
            }
            if (count == 0 || !dictionary.TryGetValue(text[..count], out var token))
                return false;
            words |= token;
            text = text[count..];
        }
        return words != Meaning.Filler;
    }

    private static readonly Dictionary<string, Meaning> Vocabulary = BuildVocabulary();

    private static Dictionary<string, Meaning> BuildVocabulary()
    {
        var result = new Dictionary<string, Meaning>(StringComparer.OrdinalIgnoreCase);
        void Add(Meaning meaning, string words)
        {
            foreach (var word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                result.Add(word, meaning);
        }

        Add(Meaning.Bar, "胶囊 膠囊 任务栏 工作列 播放条 播放條 音乐条 音樂條 媒体条 媒體條 音乐栏 音樂列 播放栏 播放列 播放器栏 播放器列 工具列 任务条 任務欄 媒体栏 媒體列 播放胶囊 条形播放器 小胶囊 小膠囊 音乐胶囊 音樂膠囊");
        Add(Meaning.Bar, "音乐控件 音樂控制項 音乐棒 音樂棒 播放区 播放區 工作栏 工具栏 歌曲条 播放控件 播放面板 底栏 底欄 底部栏 小条 小條 音乐组件 音樂元件 bar capsule taskbar pill taskbars widget");
        Add(Meaning.Bar, "strip dock toolbar 音乐控制栏 音樂控制列 音乐控制条 音樂控制條");
        Add(Meaning.Show, "出 出现 出現 放到 放在 放上 留 保留 留下 留着 留著 放回 放回来 放回來 挂回 掛回 重新出现 重新出現 找回 恢复 恢復 显示 顯示 叫回来 叫回來 弄回来 弄回來 重新显示 重新顯示 加回 放上去 召回 留住 常显");
        Add(Meaning.Show, "常駐 常驻 常駐顯示 恢复显示 重新显示出来 show unhide restore bring reappear return reenable visible appear enable reconnect retrieve");
        Add(Meaning.Show, "kept stay re-enable shows appears");
        Add(Meaning.Hide, "隐藏 隱藏 藏起来 藏起來 关 關 收起 不想显示 不想顯示 隐去 隱藏掉 拿掉 藏掉 去掉 拿走 移除 不留 留空 清空 关闭显示 不要显示 不要顯示 hide hidden disappear remove disable");
        Add(Meaning.Hide, "off");
        Add(Meaning.Missing, "没了 沒了 消失 不见了 不見了 找不到 不显示 不顯示 没显示 沒顯示 不出来 不出來 看不到 看不见 看不見 读不到 讀不到 收不到 读取不到 讀取不到 抓不到 获取不到 取不到 没反应 沒反應 消失了 不见 不見 看不着");
        Add(Meaning.Missing, "找不着 没找到 沒找到 不识别 不識別 检测不到 偵測不到 识别不到 辨識不到 丢了 丟了 跑丢 跑丟 看不出 不在了 不见啦 找不回 找不回来 不见了呀 没看见 沒看見 没显示出来 读不出 讀不出 无法读取 無法讀取 检测不出");
        Add(Meaning.Missing, "偵測不出 没检测到 沒偵測到 不認得 无法识别 無法辨識 没识别到 不会识别 不連線 missing gone disappeared unavailable disconnected vanishing lost");
        Add(Meaning.Missing, "vanished vanishes disappears disappearing undetected 搜不到 连不上 連不上 重扫 重掃 重新扫描 重新掃描 rescan");
        Add(Meaning.Negative, "isn't isn’t doesn't doesn’t can't can’t cannot not no never without don't don’t won’t won't");
        Add(Meaning.Width, "宽度 寬度 长度 長度 宽 寬 长 長 大小 尺寸 占位 佔位 尺寸大小 宽窄 寬窄 总宽 总寬 大小变化 length width size wider shorter longer lengthen shorten space");
        Add(Meaning.Width, "long");
        Add(Meaning.Fixed, "固定 锁 鎖 锁定 鎖定 锁住 鎖住 锁成 鎖成 保持 不变 不變 别让 別讓 不要变 不要變 一样 一樣 不动 不動 不变动 不變動 固定住 恒定 恆定 恒定住 恆定住 手动 手動 定宽 定寬 固定值 不再变 不再變 fixed");
        Add(Meaning.Fixed, "fix lock same stop constant stable unchanged static consistent uniform stays freeze pinned");
        Add(Meaning.Resizing, "忽长忽短 忽長忽短 变长 變長 伸缩 伸縮 一直变 一直變 变来变去 變來變去 变宽 變寬 拉长 拉長 拉伸 拉宽 拉寬 拉大 拉短 过长 過長 太长 太長 变短 變短 伸缩变化 伸縮變化 撑 撐 撑开 撐開 变大 變大 变小");
        Add(Meaning.Resizing, "變小 长短不一 長短不一 改变长度 改變長度 变动 變動 跳动 跳動 太宽 太寬 伸展 长短 長短 变来变去的 改变宽度 改變寬度 resizing resizes resize jumps jumping expands");
        Add(Meaning.Resizing, "expanding shrinks shrinking grows stretching stretches fluctuates fluctuating 窄 调窄 調窄 改窄 变窄 變窄 narrow narrower 缩窄");
        Add(Meaning.Resizing, "縮窄 拓宽 拓寬 加宽 加寬");
        Add(Meaning.Idle, "待机 待機 空闲 空閒 闲置 閒置 空着 没放歌 沒放歌 不放歌 不听歌 不聽歌 没听歌 沒聽歌 没有放歌 沒有放歌 没有歌 沒有歌 没歌 沒歌 未播放 没在播放 沒在播放 没在放 沒在放 不播歌 没播歌 沒播歌 没在听歌");
        Add(Meaning.Idle, "沒在聽歌 没开 沒開 没打开 沒打開 沒開啟 没有打开 沒有開啟 没启动 沒啟動 退了 关掉以后 關掉以後 退出后 退出後 停播 停止播歌 不播 没播 沒播 没有音乐 沒有音樂 没音乐 沒音樂 没有媒体 沒有媒體 无媒体 無媒體");
        Add(Meaning.Idle, "没播放 沒播放 不播放 没有播放 沒有播放 停止播放 关闭后 關閉後 不播放时 不播放時 无播放 無播放 没有歌曲 沒有歌曲 无音乐 無音樂 没在播歌 沒在播歌 没开歌 沒開歌 没有在播 沒有在播 不听音乐 不聽音樂 无声 無聲");
        Add(Meaning.Idle, "未开音乐 没音频 沒音訊 无音频 闲时 閒時 空白 idle standby nothing inactive stopped quiet silent silence inactivity 空著 没放音乐 沒放音樂");
        Add(Meaning.Close, "关闭 關閉 关掉 關掉 退出 关了 關了 退出了 結束 结束 結束後 關了以後 关了以后 离开 離開 closing closed exits closes close shuts quit quits exit");
        Add(Meaning.Disc, "唱片 黑胶 黑膠 小黑胶 小黑膠 黑胶唱片 黑膠唱片 小唱片 音符 disc disk vinyl record 圆盘 圓盤");
        Add(Meaning.Wheel, "滚轮 滾輪 滚动 滾動 捲動 滑轮 滑輪 滚动轮 滾動輪 鼠标滚轮 滑鼠滾輪 wheel scroll scrolling wheelup scroller scrollwheel rotate rolling 拨滚轮 撥滾輪");
        Add(Meaning.Device, "耳机 耳機 蓝牙耳机 藍牙耳機 蓝牙音箱 藍牙喇叭 音箱 音响 音響 扬声器 揚聲器 喇叭 设备 裝置 输出设备 輸出裝置 蓝牙喇叭 蓝牙音响 藍牙音響 音箱设备 音频设备 音訊裝置 耳麦 耳麥 音频输出 音訊輸出 外放 桌機喇叭");
        Add(Meaning.Device, "藍牙耳麥 输出 輸出 音效裝置 扬声器设备 headphones headset speaker speakers earbuds earphones device devices output earpieces outputs");
        Add(Meaning.Device, "headphone headsets bluetooth loudspeakers 屏幕扬声器 螢幕喇叭 屏幕喇叭");
        Add(Meaning.Volume, "音量 音量大小 声音大小 聲音大小 大小声 大小聲 音量高低 大声 小声 音量条 調音量 volume loudness loud louder quieter 小聲 大聲");
        Add(Meaning.Launch, "开 開 打开 開啟 启动 啟動 喚起 唤起 开启 拉起 点开 點開 开启软件 调出 叫出 打開 唤醒 喚醒 open start launch opens launching launches starting");
        Add(Meaning.Player, "播放器 播放软件 播放軟體 听歌软件 聽歌軟體 影音软件 影音軟體 视频软件 影片軟體 音乐软件 音樂軟體 音乐应用 音樂應用 播放程式 播放器软件 音乐程序 音樂程式 播放应用 播放應用 播放器应用 音频软件 音訊軟體");
        Add(Meaning.Player, "player players app apps client clients software program programs application applications 软件 軟體");
        Add(Meaning.Brand | Meaning.Player, "网易云 網易雲 酷狗 酷我 波点 波點 汽水 洛雪 qq qqmusic netease cloud cloudmusic spotify apple youtube kugou kuwo aimp foobar");
        Add(Meaning.Brand | Meaning.Player, "foobar2000 musicbee lxmusic vlc potplayer");
        Add(Meaning.Web, "浏览器 瀏覽器 网页 網頁 网站 網站 浏览器里 瀏覽器裡 browser browsers webpage webpages website web websites chrome edge firefox brave");
        Add(Meaning.Web, "chromium");
        Add(Meaning.Allow, "接入 接进来 接進來 连接 連接 抓 接收 串接 连上 連上 获取 取得 读取 讀取 播出 识别 辨識 检测 偵測 过滤 過濾 允许 允許 導入 接管媒体 纳入 納入 识别到 認出 连接到 連上了 加到 列入 包含 勾选 勾選 连");
        Add(Meaning.Allow, "連 allow connect detect filter recognize capture include including support follow read 接到 connected listen listens");
        Add(Meaning.Allow, "let");
        Add(Meaning.Specific, "只 仅 僅 只要 仅限 只用 只看 只显示 只顯示 特定 指定 某个 某個 某些 一些 仅仅 僅僅 只让 只讓 只留 仅允许 僅允許 只允许 只允許 只想 仅选 僅選 only specific certain restrict");
        Add(Meaning.Specific, "limit exclusively selected chosen particular select 限定 which");
        Add(Meaning.Lyrics, "歌词 歌詞 词 詞 字幕 歌词行 歌詞行 唱词 唱詞 歌词字幕 lyrics lyric subtitles captions");
        Add(Meaning.Timing, "晚了 慢 慢了 太慢 快 快了 太快 提前 延迟 延遲 滞后 落後 跟不上 对不上 對不上 不准 不準 不同步 同步 校准 校準 微调 微調 偏移 快慢 速度 跳到 提早 太早 太晚 晚半拍 晚一拍 晚点 晚點 跟不住 错位 錯位");
        Add(Meaning.Timing, "提快 落后 趕不上 赶不上 差了 差 一拍 半拍 超前 早了 早 晚 延后 延後 慢点 慢點 慢半秒 太迟 太遲 迟了 遲了 不对拍 不對拍 晚到 提前一点 提前一點 落后于 落後於 快半拍 慢半拍 快一拍 慢一拍 快一点 快一點");
        Add(Meaning.Timing, "不合拍 走得快 走得慢 落拍 sync timing delayed delay lag lagging behind ahead early late fast slow faster slower offset earlier");
        Add(Meaning.Timing, "later beat beats laggy lags lagged trails trailing trail delays lead leads drift drifting synced unsynced resync 往前");
        Add(Meaning.Timing, "往后 往後 向前移 向后移 向後移 往前提 往前推 往后推 往後推 还没唱 還沒唱 跳下一句 跳下一行");
        Add(Meaning.TimeUnit, "秒 毫秒 seconds ms millisecond milliseconds");
        Add(Meaning.Title, "歌名 标题 標題 title 曲目 titles");
        Add(Meaning.Icon, "图标 圖示 icon icons");
        Add(Meaning.Playing, "在播 在播放 在放 播着 播著 播放中 播歌中 明明在播 playing plays 正在放歌");
        Add(Meaning.Video, "视频 影片 video videos");
        Add(Meaning.When, "之后 之後 以后 以後 时 時 后 後 时候 時候 期间 期間 就 when while after if");

        Add(Meaning.Tray, "托盘 托盤 系统托盘 系統匣 通知区域 通知區域 通知区 通知區 右下角 tray systray");
        Add(Meaning.Monitor, "显示器 顯示器 屏幕 螢幕 小屏幕 小螢幕 副屏 主屏 主螢幕 主屏幕 副螢幕 双屏 雙螢幕 单屏 單螢幕 窄屏 副屏幕 副显示器 副顯示器 外屏 外接屏 另一个屏幕 另一個螢幕 屏 屏幕上 副萤幕 第二屏 第二螢幕 主显示器");
        Add(Meaning.Monitor, "主顯示器 monitor monitors screen screens display displays");
        Add(Meaning.Spectrum, "声波 聲波 频谱 頻譜 波形 频谱条 頻譜條 音浪 脉冲 脈衝 spectrum visualizer visualiser waveform");
        Add(Meaning.Local, "本机 本機 本地 本機端 local");
        Add(Meaning.TrackChange, "换歌 換歌 切歌 切换歌曲 切換歌曲 下一首 下一首歌 切到下一首 换曲 換曲 切曲 切换歌 切換歌 切換曲目 切换曲目");
        Add(Meaning.Crowded, "挤 擠 挤走 擠走 挤掉 擠掉 顶掉 頂掉 推开 推開 挤出去 擠出去 顶走 頂走 挤开 擠開 挤到 擠到 推走 挤压 擠壓 pushing pushes displaces crowd crowding 太满 太滿");
        Add(Meaning.Takeover, "抢 抢占 搶 搶佔 接管 抢走 搶走 抢了 搶了 插队 插隊 overriding overrides override hijacks hijacking stealing interrupts taking takes");
        Add(Meaning.Parts, "元件 组件 組件 部件 控件 按钮 按鈕 parts components buttons 东西 東西 items everything");

        Add(Meaning.Audio, "声音 聲音 声响 聲響 audio sound");
        Add(Meaning.Restore, "还原 還原 回来 回來 调回来 調回來 恢复回来 恢復回來 back again");
        Add(Meaning.Place, "移至 移到 移动到 移動到 搬到 回到 放置 换到 換到 更换 更換 位置 move moved moving put place relocate onto 挪 挪到");
        Add(Meaning.Desktop, "桌面卡片 桌面卡 桌面 桌面组件 桌面元件 desktop card");
        Add(Meaning.Remaining | Meaning.Missing, "只剩 只剩下 只留下 仅剩 僅剩");
        Add(Meaning.SourceList, "允许列表 允許清單 允许名单 白名单 白名單 白清單 whitelist allowlist");
        Add(Meaning.Automatic, "自动 自動 automatically automatic");
        Add(Meaning.Alignment, "对齐 對齊 配准 校正 对上 對上 align match matching");
        Add(Meaning.Source | Meaning.Player, "来源 來源 音乐源 音樂來源 source sources");
        Add(Meaning.Add, "加入 新增 添加 加 add");
        Add(Meaning.Shortcut, "快启 快啟 快速启动 快速啟動 快捷入口 快捷启动 快捷啟動 右键菜单 右鍵選單 shortcut shortcuts 一键 一鍵");
        Add(Meaning.Switch, "换 換 切换 切換 切换到 切換到 swap swapping switch switching cycle");
        Add(Meaning.Level, "加减 加減 调高 調高 调低 調低 raise lower increase decrease");
        Add(Meaning.Turn, "turn");
        Add(Meaning.Choose, "选 選 选择 選擇 choose pick");
        Add(Meaning.Verse, "现场版 現場版 line lines");
        Add(Meaning.Music, "music");
        Add(Meaning.ScreenRole, "main primary secondary 第一台 第二台 第三台 第一臺 第二臺 第三臺");
        Add(Meaning.Second, "second");
        Add(Meaning.Forward, "forward backward backwards");
        Add(Meaning.Direction, "up down");
        Add(Meaning.Controls, "controls");

        // Grammatical particles, classifiers and connecting words have no destination alone.
        Add(Meaning.Filler, "说 說 提示 一般 将 將 what 以前 时候会 也要 仍 仍然 仍旧 還是會 经常 經常 又 又会 又會 怎么办 怎麼辦 该怎么 該怎麼 可以把 我想要 该如何 想要 同时 同時 现在 現在 能否 能不能 为什么会 為什麼會");
        Add(Meaning.Filler, "这首 這首 首 那个 那個 那颗 那顆 那条 那條 这条 這條 这边 這邊 那里 那裡 下面 底下 一直在 旁 邊 其它的 好像 好象 似乎 好多 下方 是 就是 会 會 自己 老 一下 先 拉 拖长 拖長 什么 什麼 吧 很");
        Add(Meaning.Filler, "会不会 會不會 还在 還在 还剩 連接著 平時 平时 明明 有 滑 轉 转 滚 滾 拿 用来 用來 接上 改用 接著 使 设 設 设置 設定 控制 调控 調控 用于 用於 可以用 如何让 如何讓 唱 唱的 唱歌 歌唱 演唱 嘴型");
        Add(Meaning.Filler, "嘴形 刷 看 只有 切 聽 英文 听 中文 我 我的 想 我要 要 不想 不要 别 別 让 讓 把 帮我 幫我 请 請 请问 請問 怎么 怎麼 如何 为什么 為什麼 为啥 怎樣 怎样 需要 能 还 還 可以 希望 的 在 里 裡");
        Add(Meaning.Filler, "裏 上 下 前 个 個 张 張 那 这 這 了 呢 吗 嗎 呀 啊 再 重新 才 也 已经 已經 还是 還是 却 卻 总 總 总是 總是 老是 一直 每次 有点 有點 太 哪 哪些 哪裡 哪里 和 与 與 到 成 比 跟 跟着");
        Add(Meaning.Filler, "跟著 随 隨 随着 隨著 着 著 跑 一 两 兩 半 拍 一点 一點 点 點 下一句 下一行 歌曲 歌 音乐 音樂 放歌 听歌 聽歌 播放 播 放 歌声 歌聲 人声 人聲 节奏 節奏 伴奏 唱完 开着 開著 正在 用 鼠标 滑鼠");
        Add(Meaning.Filler, "调 調 调节 調節 调整 調整 改 改成 快速 常用 单独 單獨 挑 直接 实时 即時 戴 戴着 戴著 旁边 旁邊 其他 其它 得 都 外接 拔掉 拔下 笔电 筆電 笔记本 筆記型電腦 but just all its gets");
        Add(Meaning.Filler, "got get preferred favorite favourite usual quickly easily directly still already have has had far very really much");
        Add(Meaning.Filler, "being anymore even then whenever sometimes seems seem constantly remaining apart individual individually separately");
        Add(Meaning.Filler, "current currently played singing singer's vocal voice voiceover tune run runs monitor's other another different");
        Add(Meaning.Filler, "next instead rather i my me we the a an it this that is are was be do does can how why where to at on in from with");
        Add(Meaning.Filler, "out of for before and or please help want need keep make always too mini bottom every each keeps over melos set");
        Add(Meaning.Filler, "change adjust between control by one two half bit little media song songs track tracks play vocals singer mouse tab");
        Add(Meaning.Filler, "tabs find see running showing 底部 小 从 從 往 作为 作為 误把 誤把 方便 去哪里 去哪裡 还说 還說 as it's it’s use");
        return result;
    }
}