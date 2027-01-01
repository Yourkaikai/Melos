# 任务栏与播放器设置

[English](#english)

## 胶囊贴角后，如何恢复封面颜色？

打开设置里的「任务栏胶囊」，选「封面取色」。如果预览提示贴角背景已隐藏，点「显示贴角背景」，胶囊会留在原位。贴角、铺满高度、背景和固定宽度可以分别调整。还没有可用封面时，预览用示例配色。

打开「跟随 Windows 系统风格」后，任务栏胶囊会使用系统明暗、强调色和透明效果。关闭即可恢复之前的外观。设置窗口右上角的「应用主题」单独调整窗口外观。

## 打开开始菜单时，胶囊会留在哪里？

胶囊留在任务栏原位。打开开始菜单、搜索或控制中心时，如果任务栏挡住了胶囊，Melos 会尝试在原位继续显示播放进度和歌词。可以直接点击暂停、继续、上一首和下一首。Windows 可能会同时收起菜单。要拖动进度条或长按，请先收起菜单。

收起菜单后，胶囊应自动恢复显示和点击。如果必须再点一下桌面才能用，请在设置里复制诊断摘要，并注明打开的是哪个菜单、怎样关掉的。

## 如何把封面放到右边，或让歌词向上滚动？

- 在「胶囊组件顺序」里，用向下箭头把封面移到文字后面。列表从上到下对应横向胶囊从左到右。可以调封面大小，改成圆角方形，或让唱片停止旋转。「歌词斜体」只影响歌词。
- 在「歌词」中打开「双行歌词」，让第二行优先显示「下一句歌词」。横向胶囊换句时会把下一句移到当前句的位置。第二行显示翻译或音译时，仍和当前句一起更新。
- 在「交互」中可为整条胶囊指定同一操作，或为不同区域单独设置。播放键和进度条保留自己的操作。「点击封面打开当前播放器」默认关闭，优先于普通点击。仅能尝试恢复正在运行且可以确认的 Spotify 或网易云音乐桌面窗口。启用后可按住文字拖动。
- 固定展开卡片后，拖动右上角四向箭头移动。取消固定时回到胶囊旁，关闭卡片后不保留这次移动。

## 能否只在听歌时启动 Melos？

在「应用 → 随播放器启动」中选择一款桌面播放器。这项功能默认关闭，与「开机自动启动」二选一。再次选择「关闭」即可撤销联动。若原来使用开机自启，想恢复时请重新打开该开关。

开启后，Melos 使用当前 Windows 用户的登录启动项。登录时小程序 `Melos.PlayerLink.exe` 在本机等候，定期按进程名、所属用户和登录会话识别所选播放器。它只启动同目录的 Melos，不会自动启动音乐软件。Melos 运行时不需要它继续等候。关闭播放器后 Melos 仍可使用。手动退出 Melos 时，正在运行的播放器不会立即把它唤回。最小化到托盘通常不算退出播放器。

任务栏频谱只分析当前播放器进程及其子进程的声音，可能包含播放器的提示音。暂停、不能确认播放器或 Windows 不支持单独采集时，频谱静止。此功能不录制音频文件。

## 如何使用已有的本地歌词？

在「歌词 → 歌词来源 → 本地歌词」添加一个或多个本机文件夹，子目录也会查找。移除只取消关联。若要读取同名音频文件中的歌词，打开「优先使用音频内嵌歌词」。如已手动选词，可在「更换歌词」中点「恢复自动」。

使用椒盐音乐时，还可选择 [SPW Lyrics](https://gaboron.github.io/SPW-Lyrics/local-lyrics-api.html)。

1. 在插件中开启「允许外部应用读取歌词」，确认本机端口并复制访问令牌。
2. 在 Melos 的歌词来源中找到「SPW Lyrics → 设置连接」，填入相同端口和令牌，点「保存并启用」。
3. 选中椒盐音乐后，Melos 通过 `http://127.0.0.1:端口/v1/events` 只读接收当前曲目的歌词、时间偏移和播放状态。不会跟随重定向或通过代理发送令牌。令牌由当前 Windows 用户保护。点击「断开」会停止同步并移除已保存的令牌。

连接失败、歌曲不符或没有正文时，会使用其他已启用的歌词来源。只想用本机来源时，请另行关闭在线歌词来源。提交问题前请遮住令牌、个人路径和账号信息。

<a id="english"></a>

# Taskbar and player settings

## Color and placement

In Taskbar capsule, select Album tint. If the preview says the corner background is hidden, choose Show corner background to keep the capsule in place. Corner placement, height, background and fixed width are independent. The preview uses sample colors until artwork is available. Follow Windows style uses the system theme, accent and transparency. Turn it off to restore your choices. The app theme button changes the settings window separately.

## Where does the capsule stay when I open Start?

The capsule stays in its usual spot on the taskbar. If Start, Search or Quick Settings covers it, Melos tries to keep the lyrics and progress moving in place. You can click pause, play, previous or next. Windows may also close the menu on that click. Close the menu before dragging the seek bar or pressing and holding.

When the menu closes, the capsule should become visible and clickable again automatically. If you have to click the desktop first, copy the diagnostic summary from settings and include which menu you opened and how you closed it.

## Layout and clicks

Use the arrows in the component list to put the cover after the text. Top to bottom corresponds to left to right on a horizontal taskbar. Adjust artwork size, choose a rounded square or stop the record spinning. Italics affect lyrics only. For scrolling lyrics, enable two lines and put the next line first in the second-line preferences. Translations and pronunciation text stay paired with the current line.

Choose a single action or assign separate actions in Interaction. Playback controls and the progress bar keep their own actions. The optional cover shortcut takes priority and tries to restore a uniquely identified, running Spotify or NetEase Cloud Music desktop window. Drag from the text when using this shortcut. On a pinned expanded player, drag the four-arrow handle to move it. Unpin to return to the capsule. Closing the player card clears the temporary position.

## Start with a player

Choose a desktop player in App settings. This is off by default and replaces starting Melos at sign-in. Select Off to remove the link. Turn sign-in startup back on separately if desired. The current user's sign-in entry starts `Melos.PlayerLink.exe`. It checks local process names, user and session for the selected player, starts only the sibling Melos executable and stops waiting when Melos runs. Closing the music app leaves Melos running. Quitting Melos prevents the current player from reopening it until the player restarts. Minimizing to the tray usually keeps the player running.

The taskbar spectrum analyzes the current player process and its children. It may include a player's own notifications. It stays still while paused or when Windows cannot isolate the player. No audio file is recorded.

## Local lyrics and SPW Lyrics

Add local folders under Lyrics sources. Subfolders are searched too. Removing a folder leaves files intact. Enable embedded lyrics to check matching audio files. If you picked lyrics manually, restore automatic selection to resume matching.

For Salt Player, enable external lyric reading in [SPW Lyrics](https://gaboron.github.io/SPW-Lyrics/local-lyrics-api.html). Enter the matching port and token in the SPW Lyrics connection settings in Melos. This optional feature reads matching lyrics, timing offsets and playback state from `http://127.0.0.1:PORT/v1/events` while Salt Player is selected. It bypasses proxies and refuses redirects. The token is protected under your Windows account. Disconnect to stop and remove the saved token. Melos falls back to other enabled sources on missing, mismatched or unavailable lyrics. Disable online sources separately for local-only lyric lookup. Remove tokens, personal paths and account information from reports.
