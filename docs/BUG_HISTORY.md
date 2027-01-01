# Melos 回归检查索引

此页保留架构规则与播放器兼容性回归标题。详细回归用例见 tests/AFMediaBar.Layout.Tests。为保护反馈人的隐私，公开版本省略原始报告与内部记录。

1. **`RULE-01` 绝不复用长生命周期 SMTC 管理器做跳转回读，也绝不在后台轮询定时器里循环新建管理器**：长生命周期 `GlobalSystemMediaTransportControlsSessionManager` 对 QQ 音乐时间轴存在 5~10 秒缓存滞后（`BUG-012`）；反之，在高频后台定时器里反复 `RequestAsync()` 会导致 WinRT 线程与句柄持续泄漏（`BUG-046`）。正确做法是后台监控用单一事件驱动实例，仅在用户主动拖拽跳转期间按需 `RequestAsync()`。
2. **`RULE-02` 绝不在跳转等待首 400ms 内触发跨进程 UIA `FindBar`，也绝不让悬停预热抢占跳转互斥锁 `Gate`**：跨进程 UIA 树遍历会同步锁住 QQ 音乐 `TXGuiFoundation` 主 UI 线程，导致调进度瞬间卡顿；预热若与真实跳转共用同一 `SemaphoreSlim Gate`，悬停即点会被慢扫描阻塞（`BUG-013`）。
3. **`RULE-03` 绝不用 `string` 覆盖 XAML `<ToolTip>` 控件实例**：把声明式 `<ToolTip>` 替换成字符串并在过期后 `SetValue` 还原，会触发 WPF 致命异常 `ToolTip cannot have a logical or visual parent` 导致进程闪退（`BUG-042`）。临时状态提示必须走独立内联文本条。
4. **`RULE-04` 绝不在 WPF UI（STA）线程的 `WndProc` / `WM_POWERBROADCAST` 回调内同步执行压缩 GC 或 `GC.WaitForPendingFinalizers()`**：锁屏/息屏电源广播在 STA 线程同步等待 COM 终结器会引发跨线程互等死锁（`BUG-044`）。UI 线程只做无阻塞节流，重度 LOH 压缩与工作集交还必须下放串行后台工作线程。
5. **`RULE-05` 绝不在 `MemoryPruneLevel.Idle` 档停掉轮询型播放器时间轴**：酷狗音乐、foobar2000 DUI 依赖周期读取窗口状态推进进度与歌词；用户静听不操作键鼠进入 `Idle` 后若停表，第 2 首歌起进度与歌词永久停摆（`BUG-017`）。只允许在 `Idle` 降频保活，直到 `MemoryPruneLevel.DisplayOff` 才停表。
6. **`RULE-06` 绝不在悬停预热时 `ShowWindow` 唤醒隐藏/最小化播放器，且后台探测窗口释放时必须同步隐藏伴生辅助窗**：后台 `SW_SHOWNOACTIVATE` 唤醒 QQ 音乐主窗会带出附属绿点白条辅助窗，仅隐藏主窗会残留不可点击的白色小条（`BUG-031`）；网易云 CEF 宿主一旦调用 `ShowWindow` 更会弹窗抢焦点（`BUG-022`）。
7. **`RULE-07` 绝不对跨进程 `SetParent` 到 `Shell_TrayWnd` 的子窗执行同步重绘、同步 `ShowWindow` 或跨线程 `Dispatcher.Invoke`**：跨进程 `SetParent` 会隐式 `AttachThreadInput`，与 Explorer 构成 AB-BA 死锁温床（`BUG-001`、`BUG-002`、`BUG-003`）。必须做到：`SetParent` 前置 `WS_EX_NOPARENTNOTIFY`、`WM_MOUSEACTIVATE` 直返 `MA_NOACTIVATE`、`SetWindowRgn` 必传 `bRedraw: false` + 异步 `InvalidateRect`（失败退回 `0×0` 空区域而非 `IntPtr.Zero`）、`Visibility` 与 `SHAppBarMessage` 前先用 `SendMessageTimeoutW(WM_NULL, 120ms)` 探活、所有非 UI 线程改走 `BeginInvoke`。
8. **`RULE-08` 绝不在 240 Hz 拖拽缩放逐帧修改 HWND 尺寸，绝不在固定包络激活时覆写 `PanelRoot.Margin` / `Window.Width`，绝不在热路径分配未冻结画刷或漏解绑 `VisualBrush`**：逐帧 `SetWindowPos` 会与 WPF MIL 异步位图错位引发跳闪（`BUG-032`）；固定包络下改写边距/宽度会导致按 `Esc` 裁切右侧 110 DIP（`BUG-034`）；未冻结画刷与未置空的 `VisualBrush.Visual` 会直接引发内存与句柄上涨（`BUG-048`）。
9. **`RULE-09` 绝不让高频只读刷新消费单次确认状态机，也绝不用纯半径容差放行未移动的跳转回读**：歌词帧刷新必须调无副作用 `PanelSeekConfirmation.Peek` 而非 `Read`，防止提前吞掉 `TimedOut` 反馈（`BUG-011`）；长曲目像素容差大于小步长跳转量时，必须校验朝目标方向的真实位移并排除自然播放轨迹（`BUG-011`、`BUG-021`）。
10. **`RULE-10` 切换会话后核对当前页面归属，直接管理后台进程**。异步渲染完成前不能读取前一会话的内容。避免使用多层外壳启动常驻进程，退出时确认子进程一同退出。

## 播放器兼容性问题

### BUG-064｜网易云 `3.1.44` 在跨屏 / 混合 DPI 副屏下 CEF MSAA 坐标垂直偏移 156 px 导致全部拖动跳转失效并误抢焦点

### BUG-065｜网易云 `3.1.44` 底部播放/暂停按钮 MSAA Role 变为 `57`（`ROLE_SYSTEM_BUTTONMENU`）导致关 SMTC 后台播控失效

### BUG-066｜网易云 `3.1.44`「相似歌曲」切歌时 SMTC 标题滞后数秒，兜底逻辑误把上一首歌名贴到新 song id 上

### BUG-067｜网易云 `3.1.44` 切歌时 `WindowsMediaController` 事件延迟 6–8 秒且兜底空读误落入 2 秒空闲休眠，导致新曲元数据与进度卡滞

### BUG-068｜酷狗 `20.1.61` 限免/VIP 试听曲目将底栏时间文本覆写为 `'限时免费听'` 且锁争用误算空读清零进度，导致「下一首没进度/歌词不动」

### BUG-069｜酷狗 `20.1.61` `kugou_ui` 常驻 `WS_EX_LAYERED` 且最小化客户区缩为 `276×45`，导致最小化/托盘态拖动进度 100% 失效

### BUG-070｜酷狗 `FindFooter` 未跳过不可见的歌词写真子树 `root/2`，导致 MSAA 扫描与拖动卡滞 2.5–15 秒

### BUG-071｜酷狗取消喜欢触发模态「安全验证」后禁用主窗并霸占信号量锁 3.4 秒

### BUG-072｜酷狗跑马灯标题 `shift=9` 必判失配，且 SMTC 将专辑名置于 `AlbumArtist` `《...》` 削弱高清封面匹配

### BUG-073｜酷我 `9.6.0.0` 在 175% DPI 屏下内部量化缩放为 `1.50x`，`KuwoFooter.Read` 硬用系统 DPI 导致 100% 返回 `null`

### BUG-074｜酷我 `VipMusicPageDlg` 弹窗禁用主窗拦断播控，且最小化/托盘态 `KuwoFooter` 与 `WM_APPCOMMAND` / `TryOpen` 全失效

### BUG-075｜酷我 `KuwoFooter.FindHeart` 5 个单像素边缘探针在 `1.50x` 下全部落空导致红心 100% 失效

### BUG-076｜酷我真实音频由 `KwService.exe` 输出而非 `kwmusic.exe`，导致音频会话/频谱/独立音量失配

### BUG-077｜酷我独立模式缺少共享内存实时进度、拖动跳转、在线逐字歌词与高清封面，且保留无效循环死钮

### BUG-448｜整版发布时网站与便携包检查误用三段版本号
- **版本 / 提交**　V2.0 发布预检 · P1
- **来源**　本机发布演练，安装器与应用将末位为零的版本 2.0.0 显示为 V2.0。
- **涉及文件**　website/scripts/verify-downloads.mjs、tests/release-consistency.test.mjs、InstallerPrerequisiteTests.cs。
- **根因**　网站直接拼接清单中的数字版本，下载检查也将数字版本拼入文件名，和发布脚本的标签不同。
- **修复**　网站按发布脚本规则生成标签，便携包测试直接调用应用的版本显示策略。保留精确的 URL、字节数和摘要检查。
- **回归锚点**　BUG-448 版本标签用例覆盖零修订、非零补丁、四段版本和错误标签。DownloadsAndConnectionGuide_Bug378 同时核对发布页、安装包与便携包。

### BUG-449｜混合缩放下拖动起点偏移，局部遮挡检查可能漏掉按钮
- **版本 / 提交**　V2.0 → V2.0.1 · P1
- **来源**　不同缩放下胶囊点不动的反馈。代码复核与坐标回放发现以下两条路径，尚不能据此确认所有原始反馈的根因。
- **涉及文件**　TaskbarWindow.xaml.cs、TaskbarClickDiagnostic.cs。
- **根因**　布局按 WPF 画布比例放置，拖动却按任务栏比例读取起点。两者暂时不一致时，600 像素在 150% 画布上是 400 个逻辑单位，按 125% 还原却只有 500 像素。另有局部遮挡只覆盖胶囊两端或上下区域，原中线九点会漏掉。
- **修复**　拖动使用与布局一致的画布横纵比例，未定位时不启动拖动。手动检查遮挡时增加两端和上下区域采样，不发送点击，不增加常驻轮询。
- **回归锚点**　TaskbarInputBoundaryTests.Bug449、TaskbarClickDiagnosticTests.Bug449。覆盖横竖任务栏、负屏幕坐标、混合比例换算与隐藏测试窗口的物理区域。

### BUG-450｜更新清单已写入，但 Pages 构建请求返回 403
- **版本 / 提交**　V2.0 → V2.0.1 · P1
- **来源**　GitHub Actions 49157498260。发布安装包与写入两个分支成功，主动请求重新生成官网返回 403，最终检查超时。稍后公开清单已更新。
- **涉及文件**　.github/workflows/release.yml、DeliveryBoundaryTests.cs。
- **根因**　两个写入清单的任务只声明内容写权限，缺少 Pages 构建权限。
- **修复**　仅给发布与重试任务声明 Pages 写权限，保留线上版本和安装包摘要校验。
- **回归锚点**　DeliveryBoundaryTests.Bug450，另需实发时验证 Pages 实际响应。

### BUG-451｜面板设置贴靠播放卡片时底边高出一截
- **版本 / 提交**　V2.0 后续设计修订 · P2
- **来源**　用户截图。175% 缩放下，右侧设置面板比左侧播放卡片高约 17 像素。
- **涉及文件**　FullPanelPreferencesWindow.xaml、FullPanelPreferencesWindow.xaml.cs、FullPanelPreferencesWindow.Controls.cs、PanelLyricTimingControl.xaml。
- **根因**　定位时把包含透明阴影的外窗与卡片内容对齐，忽略了内侧的阴影留白。分数缩放下，两侧留白合并取整还会带来一像素的浮动。
- **修复**　先对齐可见表面，再换算为物理窗口坐标。逐边对阴影取整，保持底部或顶部锚点。统一四张背景预览的高度，重排常用选项和歌词校准。
- **回归锚点**　FullPanelPresentationSettingsTests 的 Bug451 用例覆盖左右侧、上下边、负屏幕坐标、100% 到 225% 缩放及横向空间不足的情况。

### BUG-452｜汽水音乐的任务栏浮窗在部分缩放下截住胶囊点击
- **版本 / 提交**　V2.0 → V2.0.1 · P1
- **来源**　Windows 10 22H2 真实来宾，1920×1200。100% 下 19 个位置全落入汽水音乐，125% 下 5 个位置被挡，150% 下该浮窗消失。
- **涉及文件**　TaskbarOverlayOwnerPolicy.cs、TaskbarOccupiedAreaProbe.cs、TaskbarOccupiedAreaServiceTests.cs。
- **根因**　汽水的 Chromium 小窗从横向任务栏顶边向下伸出屏幕。之前只把系统控件和完全落在任务栏内的受支持工具条计为占用，小窗即使实际接收鼠标也被排除。
- **修复**　沿用任务栏命中取样。实际命中且进程、窗口类、尺寸和边缘均符合汽水小窗时，在自动避让中扣除它占用的位置。普通浮窗与单纯处于上层的透明窗口不参与，无需转发点击或关闭其他程序。
- **回归锚点**　TaskbarOccupiedAreaServiceTests.Bug452，覆盖 100% 到 200% 实测窗口，包括 175% 缩放下底边对齐而顶边高出 2 像素的情况及反例。

### BUG-453｜更新直连持续低速时无法利用更快的下载线路
- **版本 / 提交**　V2.0.2 · P2
- **来源**　更新耗时较长的用户反馈。本机曾耗时 4 分 46 秒完成默认网络的安装包下载与校验，未在反馈人设备上复现。
- **涉及文件**　UpdateDownloadStart.cs、UpdatePackageDownloader.cs、UpdateService.cs、UpdateCeremonyCardWindow.xaml.cs。
- **根因**　下载器按固定顺序尝试，直连持续收到数据时不会触发空闲超时，后续加速地址也就没有机会参与选择。
- **修复**　测速和安装包下载独立于应用代理，检查更新和其他功能沿用原网络设置。用户发起下载且无可用本地副本时才并行试读最多四条线路，复测开头突发高速的线路，选取实测较快的响应并复用首段和连接。初期持续低速且有测速合格的备用线路时可换线一次，保留原线路兜底。选路时显示独立提示并允许取消。每次重试独立下载并核验整包 SHA-256。
- **回归锚点**　UpdateDownloadRoutingTests.Bug453、UpdatePackageRecoveryTests.Bug453。覆盖响应头快但传输慢、错误页、超时、取消、摘要不符、单源、复用和回退。

### BUG-454｜已连接但歌名为空时仍提示重新配置播放器
- **版本 / 提交**　V2.0.2 · P2
- **来源**　用户反馈已开启 Spotify 相关设置，播放时仍提示「还没传来歌名」。已用模拟会话复现两条路径显示同一提示，反馈设备的实际连接状态尚未核实。
- **涉及文件**　RunningPlayerDiagnosticService.cs、TaskbarFullPanelWindow.xaml.cs、ExtraFeaturesViewModel.cs、ExtraFeaturesPage.xaml、MainWindow.xaml.cs、MediaSourceMenu.cs。
- **根因**　面板将「有音频活动但未连接」与「已连接但标题为空」合并，设置页的指引也沿用首次接入步骤。会话变化和诊断结果到达时间不同，旧结果还可能遮住当前播放器。
- **修复**　按连接状态显示下一步。已连接时保留重新检测和选源，手动选择时可恢复自动跟随。设置页在来源或歌名有无变化时更新诊断。打开切换菜单时读取可选来源及歌名，仍按原会话键选择。Spotify 重试提示按 Windows 是否显示歌名提供排查建议。
- **回归锚点**　ConnectionFeedbackTests.Bug454、ConnectionGuideTargetTests.Bug454、MediaSourceMenuTests.Bug454、SettingsPersistenceServiceTests.Bug454。覆盖音频活动、空标题、允许列表、旧扫描结果、多来源、标题恢复和页面退出。

### BUG-455｜更新提示和安装确认的主按钮偏离正文左边缘
- **版本 / 提交**　V2.0.2 · P3
- **来源**　用户提供的安装确认截图。用中文手动安装状态复现，主按钮比标题和版本标记向右偏约 27 DIP。
- **涉及文件**　UpdateCeremonyCardWindow.xaml、StringsEn.cs、UpdateWindowAndCapsuleTests.cs。
- **根因**　底部横向堆叠容器按文案计算宽度并整体靠右，文字长度决定按钮组的起点。
- **修复**　两组按钮分别沿用日志和正文的实际宽度，主按钮填充余量。单按钮保留提示空间，长文案可以自然扩展。失败时将前往下载页的链接放到左侧，避免挤开重试按钮。缩短英文下次启动安装按钮的文字。
- **回归锚点**　UpdateWindowAndCapsuleTests.Bug455，另以 192 DPI 离屏渲染核对中英文的更新、安装和重播状态。

### BUG-456｜默认卡片的大面积蓝色封面偏灰
- **版本 / 提交**　V2.0.2 后续 · P3
- **来源**　用户提供的 Lovefool 卡片截图，已用截图中的封面取色复现。
- **涉及文件**　PanelColorFieldPolicy.cs、TaskbarFullPanelWindow.Appearance.cs。
- **根因**　深色卡片叠加灰黑底色，蓝色主光和黄色反光大范围混合，进一步降低了饱和度。
- **修复**　按主色面积和色度保留底色，限制互补色反光强度，歌词对比度不足时降低提亮幅度。保留纸白、黑白及柔和配色的处理。
- **回归锚点**　PanelColorFieldPolicyTests.Bug456，覆盖蓝黄封面、低彩度背景和多色相歌词对比度。

### BUG-457｜播放卡片设置齿轮残留圆形底和焦点环
- **版本 / 提交**　V2.0.2 后续 · P3
- **来源**　用户反馈右上角齿轮悬停、点击和静置时的表现。
- **涉及文件**　HiFiPanelResources.xaml、TaskbarFullPanelWindow.xaml、TaskbarFullPanelWindow.Preferences.cs。
- **根因**　按钮将键盘焦点、方形封面背景和固定状态分别画成圆形，实心图标跟随固定状态。
- **修复**　移除圆底和环，悬停显示线框，按下和本卡片设置打开时填白，静置渐隐。键盘焦点保留下划线，更新角标独立显示。
- **回归锚点**　FullPanelResizeTests.Bug457，另用离屏卡片核对图标各状态。

### BUG-458｜展开卡片首句上方留空，末句下方缺少上下文
- **版本 / 提交**　V2.0.2 后续 · P3
- **来源**　《CHIHIRO》开头及中段的双语卡片截图，与 Melos Suite 三行原稿对照。
- **涉及文件**　TaskbarFullPanelWindow.Lyrics.cs、LyricMotion.cs、Preferences.cs、TaskbarFullPanelWindow.xaml。
- **根因**　缺少前一句时仍保留行高。第三行限定为滚轮模式的后续行，双语和平面模式均隐藏它，末句也没有前两句的数据。
- **修复**　按有效歌词选择三行，首尾复用第三个槽位，统一译文、定位和切句几何。间奏保留专用光丝空间。
- **回归锚点**　MelosSuiteTests.Bug458_BilingualEdgeRowsStayInOrderAndSeekToTheVisibleLine、Bug458_ShortSongsHaveNoDuplicateEdgeRow。

### BUG-459｜切歌或频谱采集时任务栏可能失去响应
- **版本 / 提交**　V2.0.3 · P1
- **来源**　在同时使用播放器和任务栏美化工具的环境中收到多次反馈。未获得故障时的线程栈，未证实特定播放器或第三方工具导致死锁。
- **涉及文件**　AudioMonitorService、AudioCapturePump、AppIconService、CapsuleResizeCoordinator、TaskbarWindow、TaskbarFullPanelWindow、UpdateService、UiFreezeWatchdog。
- **根因**　已确认频谱读取和设备重连在界面线程执行。主题通知即使只改变强调色，也会重设图标和胶囊表面。尺寸动画在不同像素宽度重复提交裁剪区域。以上为可达的阻塞或重复调用路径，现场整条任务栏卡死的直接触发条件待确认。
- **修复**　按需在同一后台线程采集、计算和释放音频设备，界面读取最近结果。按实际变化刷新图标和表面，伸缩期间复用安全范围内的绘制区域，保留精确点击和读屏支持。保护卡片激活，异步等待更新设置写入。卡顿时仅在本机原有日志中附当前操作名。
- **回归锚点**　TaskbarStallTests.Bug459、TaskbarInputBoundaryTests.Bug449、UpdateThreadingTests、SettingsActivationGuardTests。覆盖采集阻塞、息屏与重置、首尾对齐、五档缩放、焦点变化和退出取消。

### BUG-460｜暗色封面卡片发灰，逐字高亮与进度条取色不一致

- **版本 / 提交**　V2.0.3 后续 · P3
- **来源**　《Broken String》双语卡片截图，深蓝暗纹配橙红花，进度条偏珊瑚，已唱歌词接近灰白。
- **涉及文件**　PanelColorFieldPolicy.cs、PanelColorFieldPolicy.Focus.cs、TaskbarFullPanelWindow.Appearance.cs、DesktopMusicCardWindow.xaml、DesktopMusicCardWindow.xaml.cs、DesktopMusicCardWindow.Styles.cs。
- **根因**　按绝对彩度判断暗色封面时低估了深蓝的饱和度，互补色大面积叠加使底色发灰。歌词取自背景色，进度条则独立取色。桌面卡片还会以按钮前景色覆盖当前歌词，方形封面另有固定白色画刷。柔和配色还把不透明播放键当作背景光斑压暗。
- **修复**　按暗部可用色域和覆盖面积保留底色，互补色保留在局部反光。默认展开卡片和独立桌面卡片的逐字高亮、未唱文字、译文和上下句沿用进度条取到的封面色，按背景和光斑亮度校正对比度。柔和配色单独处理实心播放键。
- **回归锚点**　PanelColorFieldPolicyTests.Bug460_WarmProgressPigmentColorsWordsWithoutRepaintingDarkBlueField、Bug460_AlbumInkKeepsContrastAcrossHuesAndPaperWithoutColoringGrays、DesktopSecondaryLyricTests.Bug460_DesktopLyricBrushTracksTheArtworkWhenChangingSongs。

### BUG-461｜MusicPlayer2 内嵌歌词被跳过，胶囊优先中文时大卡丢失原文，部分有词歌曲只显示旋律

- **版本 / 提交**　V2.0.4 后续 · P1
- **来源**　本地歌曲内嵌歌词与网上版本不同或搜不到。另有展开卡片在人声段只显示旋律的截图。按截图曲目复测时，能重现联网取词超时，缺少现场日志，无法确定当时的唯一原因。
- **涉及文件**　MusicPlayer2LocalLyrics、LyricsService、MediaSnapshotBuilder、LrclibLyricsProvider、PanelMelodyPolicy、LyricLanguagePresentationPolicy、TaskBarMediaControl、TaskbarFullPanelWindow.Lyrics、DesktopMusicCardWindow.Styles。
- **根因**　原取词入口只看曲目信息和联网来源，切回时又会复用旧结果。各界面共用译文替换规则。联网搜索在慢连接下过早放弃，前后两次更新还可能因当前行是否保留而把补出的行尾当作间奏或尾奏。
- **修复**　对 MusicPlayer2 在后台校验当前本机音轨。按内嵌同步歌词、同名同步 LRC、本地纯文本的顺序读取，均不可用才联网。纯文本标出估算时间，禁用展开卡片的按行跳转。重选时重新读本地，同一曲目刷新进度不读盘。优先中文限定在胶囊，卡片保留双语。利用剩余取词时间等待慢来源，已有更可靠的结果时提前返回。以当前文档和明确时间标记识别间奏，缺少结束时间时保留歌词。
- **回归锚点**　MusicPlayer2LocalLyricsTests、LrclibExactLookupTests.Bug461、PanelMelodyPolicyTests.Bug461、PausedScrubCancellationTests.Bug461、IslandLyricsDisplayTests、DesktopLyricsDisplayTests。覆盖重选、取消、同名异版、无词回退、暂停时歌词晚到及双语切换。

### BUG-462｜间奏时专注模式切换到封面或空白，卡片旋律无法关闭

- **版本 / 提交**　V2.0.4 后续 · P3
- **来源**　用户反馈长间奏时歌词区域表现不一致，希望临近开唱时有轻量的行内提示，并能关闭卡片旋律。
- **涉及文件**　Assets/Focus/media-timeline.js、multiline.js、viewer.js、FocusLyricsWindow.cs、PanelMelodyStage.cs、TaskbarFullPanelWindow.Lyrics.cs、TaskbarFullPanelWindow.LyricMotion.cs、TaskbarFullPanelWindow.Melody.cs、FullPanelPresentationSettings.cs。
- **根因**　专注模式把已知歌词间奏和整曲无同步歌词共用同一占位画面。卡片的旋律样式也没有关闭选项。
- **修复**　有时间标记的长间奏单独占一行，低调显示圆点，按播放位置依次点亮后收起并让下句接上。短换气保留上一句，尾奏不预告开唱。卡片提供静态圆点和关闭选项，保留自动及两种原有样式。本项不处理歌词来源或时间识别问题。
- **回归锚点**　PanelMelodyPolicyTests.Bug462_QuietDotsAndOffSurviveSettingsAndStyleResolution、Bug462_OnlyTheVocalPickupLightsDotsAndTheyClearBeforeTheLyricMoves、tests/focus-paused-cue-timing.test.mjs。

### BUG-463｜浅色卡片打开面板设置后，齿轮发白并带断续深边

- **版本 / 提交**　V2.0.5 后续 · P3
- **来源**　用户提供的浅色歌词卡截图，原版在 192 DPI 离屏复现。
- **涉及文件**　TaskbarFullPanelWindow.xaml、TaskbarFullPanelWindow.Preferences.cs、TaskbarFullPanelWindow.xaml.cs、HiFiPanelResources.xaml、OklchColor.cs。
- **根因**　按下或打开设置时强制白色填充，背后叠放了 1.18 倍深色齿轮。两层齿形的边缘在浅色底上无法重合。宽幅和方形裁切也可能让同一封面的右上角明暗相反。
- **修复**　只保留一枚齿轮，按下和打开仅改变填充。歌词卡跟随播放控件的前景色，直接覆盖照片时复用取色缩略图判断裁切区域的明暗，离开封面布局时恢复动态前景。打开时转过一齿，减少动效时保持静止。
- **回归锚点**　FullPanelResizeTests.Bug457_GearUsesOnlyTheGlyphForPressedAndOpenFeedback、Bug463_SettingsGearReadsTheVisibleCropAndReleasesInkOnLayoutChange。

### BUG-464｜暗底封面的局部暖色和蓝色印字在卡片上混成灰褐色

- **版本 / 提交**　V2.0.5 后续 · P3
- **来源**　用户提供的《Stitches》展开卡片截图，使用截图封面区域和缩小后的 JPEG 样本复现。
- **涉及文件**　PanelColorFieldPolicy.cs、PanelColorFieldPolicy.Pigments.cs、TaskbarFullPanelWindow.Appearance.cs、DesktopMusicCardWindow.xaml.cs。
- **根因**　暗背景近乎无彩色时，中央暖色被选为主色，蓝色印字被投到另一层光。印字缩小后还会被大色块阈值过滤掉。
- **修复**　暗底、中央局部暖色和边缘成片异色同时存在时，用印字色为深底定色。用同一色相绘制展开卡片和桌面卡片的歌词与进度条。继续过滤孤立噪点，保留大面积暖色封面的原色。
- **回归锚点**　PanelColorFieldPolicyTests.Bug464_DarkPortraitKeepsCoherentBlueTypeEvenOnSmallThumbnails、Bug464_MarginalNoiseOrAFullWarmBackdropCannotChooseTheInk。

### BUG-465｜浅色纸边包围彩色照片时，默认卡片误用灰暗底色

- **版本 / 提交**　V2.0.5 后续 · P3
- **来源**　用户提供的《Hollywood Bowl》截图，奶油色纸边、红字和暖色照片。
- **涉及文件**　PanelColorFieldPolicy.cs、PanelColorFieldPolicy.Pigments.cs、TaskbarFullPanelWindow.Appearance.cs、DesktopMusicCardWindow.xaml.cs。
- **根因**　内嵌照片的彩色面积过大，导致整张封面未通过浅色纸张判断。纸边和暖色照片合并成低彩度主色。
- **修复**　核对上沿与中部两侧是否都有大面积浅色留白，用纸色衔接亮面，按印字颜色校正歌词与进度条。仅上方有天空的照片仍沿用原来的取色。
- **回归锚点**　PanelColorFieldPolicyTests.Bug465_PaperFrameCarriesItsPrintedInkButAnOpenSkyDoesNot。

### BUG-466｜透明弹窗和设置页的部分中文小字边缘发硬

- **版本 / 提交**　V2.0.5 后续 · P3
- **来源**　用户反馈部分中文有锯齿。代码中发现多套渲染策略。未取得反馈机器的逐像素对照。
- **涉及文件**　Views/Windows 下的窗口、PopupGlassResources.xaml、HiFiPanelResources.xaml、SettingsAppearanceResources.xaml、GradFlowColorPicker.cs。
- **根因**　部分透明表面依赖自动文字渲染，个别模板又启用面向不透明底的 ClearType 提示，导致相同文字在窗口、弹层和浮层里采用不同的抗锯齿策略。简繁文案在三种内置字重中均有字形。
- **修复**　WPF 窗口、菜单和浮层统一使用 Ideal 排版与灰度抗锯齿。保留用户选用的字体、WebView 排版及系统高对比度颜色。
- **回归锚点**　QuickPanelTests.Bug466_WindowsAndPopupTemplatesUseGrayAntialiasing、Bug466_AllThreeBundledFacesCoverBothChineseTranslations。离屏检查常规、中等、粗体在 100%、125%、150%、175%、200% 下的汉字边缘。

### BUG-467｜设置页首次显示时开关位置与实际值不符，胶囊底色不能完整回显

- **版本 / 提交**　V2.0.5 后续 · P3
- **来源**　用户希望精简卡片设置及胶囊右键菜单。新布局在本机 175% 缩放下首次切到歌词页时，已开启的歌词滚轮和下句预告都显示为关闭。
- **涉及文件**　FullPanelPreferencesWindow.xaml、FullPanelPreferencesWindow.Controls.cs、FullPanelPreferencesWindow.xaml.cs、TaskbarWindow.xaml、TaskbarWindow.xaml.cs、PlayerSketch.cs。
- **根因**　折叠的页面收到选中事件时，开关模板中的滑块尚未创建。原右键菜单用一个是否跟随封面的开关表示四种底色，无法区分透明、磨砂和纯色。
- **修复**　滑块加载时读取当前值并直接定位，后续切换再按动效偏好过渡。底色改为四个可直接选择的示意图，点击后从设置回读唯一选中项，重复选择也不取消。间奏与无歌词分别保存。歌词示例限制标签宽度，避免英文挤掉下句预告。
- **回归锚点**　QuickPanelTests.Bug467_InitiallyHiddenSwitchUsesItsSavedValueWhenTheTemplateAppears、Bug467_EveryMaterialAndMelodyChoiceHasADistinctVisibleSketch。隔离桌面复查首次切页、连续选择、下句预览和两组旋律样式。

### BUG-468｜foobar2000 缩到托盘后同步歌词停住

- **版本 / 提交**　V2.0.5 后续 · P2
- **来源**　[GitHub #16](https://github.com/Yourkaikai/Melos/issues/16)。反馈环境为 2.26.3 Asion。本机使用官方 2.26.4 x64 默认界面、两首静音曲目和“Minimize hides, close exits”复现隐藏窗口后漏读。
- **涉及文件**　FoobarClientTimeline.cs、MediaSessionService.cs、MediaSessionService.PlaybackMode.cs、三语连接指引。
- **根因**　主窗口不可见时，两条无插件读取路径都提前跳过播放器。实测托盘内的状态栏仍持续更新，旧逻辑却在连续三次空读后删除时钟。
- **修复**　优先从同一播放器读取实时进度。隐藏窗口关联新歌需要匹配标题。已知窗口暂时无读数时，系统会话可沿用同曲同进程的时钟，按倍速推进并在暂停时结算。换歌、停止或窗口失效后不得复用旧读数。没有系统会话时要求隐藏窗口唯一且歌名和时长均有效。无插件进度继续只读。
- **回归锚点**　FoobarAdaptationTests.Bug468_HiddenPlayerPrefersActualTimeEvenOnABackwardSeek、Bug468_NeverApplyTheLastTrayClockToANewSongOrStoppedPlayer、MediaSourceSelectionTests.Bug468_HiddenFoobarRetainsOnlyItsOwnClockThroughRepeatedPolls。实播检查连续五次状态栏读数、定时测试歌词、暂停恢复、托盘切歌与停止。

### BUG-469｜手动选择的浏览器切歌后断连，首次歌词未命中后等待过久

- **版本 / 提交**　V2.0.5 后续 · P2
- **来源**　[GitHub #22](https://github.com/Yourkaikai/Melos/issues/22)。反馈环境为 Windows 10 上的 Edge Listen 1 扩展。原机上报的应用标识与等待时长仍待核实。
- **涉及文件**　MediaSessionSelectionService.cs、MediaSessionService.cs、MediaSourceKindPolicy.cs、MediaSourceNameFormatter.cs、MediaSnapshotBuilder.cs。
- **根因**　3 秒后会同时释放旧画面和手动选择。普通浏览器不能自动选回。查询未命中时原有 30 秒空结果缓存会抑制同曲补查，不能据此推断一次等待的实际总时长。
- **修复**　旧画面最多保留 3 秒，手选浏览器可等 15 秒。前 3 秒内仅在没有歧义时接受同家族替代，之后要求原标识。恢复时跳过无状态、视频和图片会话。只有明确的 Listen 1 扩展标识进入专用来源。浏览器歌曲首次未命中且有歌词显示需求时，3 秒后补查一次，换歌取消，连续未命中沿用正常缓存。普通网页仍需用户放行并选择。
- **回归锚点**　MediaSourceSelectionTests.Bug469_ManualBrowserKeepsItsChoiceLongerThanTheOldSong、Bug469_DisconnectClearsStaleWebPlaybackWithoutClearingTheManualChoice、MediaSnapshotBuilderLyricsTests.Bug469_BrowserMissRetriesOnceForTheCurrentRecordingOnly、Bug469_TwoBrowserMissesAreCachedAndDesktopDoesNotRetry、Bug469_AnIndependentCardCanRequestLyricsWithCapsuleLyricsOff、MediaSourceCompatibilityTests.Bug469_OnlyExplicitListenOneIdentityEnablesAutomaticSelection。

### BUG-470｜MoeKoe Music 桌面版从默认来源中遗漏

- **版本 / 提交**　V2.0.5 后续 · P2
- **来源**　[GitHub #18](https://github.com/Yourkaikai/Melos/issues/18)。反馈者在 Windows 媒体中心能看到播放器，未提供实际应用标识。
- **涉及文件**　MediaSourceKindPolicy.cs、MediaSourceProcessResolver.cs、MediaSourceNameFormatter.cs、RunningPlayerDiagnosticService.cs。
- **根因**　默认支持来源未收录该客户端，关闭其他来源时会过滤其独立标识。
- **修复**　按应用标识 cn.MoeKoe.Music 和客户端名称识别独立来源，同步归类名称、音频进程和连接诊断。保留用户指定的来源列表，不借用酷狗桌面版的控制权限。
- **回归锚点**　MediaSourceCompatibilityTests.Bug470_MoeKoeIsRecognizedWithoutOptingIntoOtherSources。检查三种桌面标识、跨别名授权、独立白名单和诊断。未覆盖原客户端实播。

### BUG-471｜媒体会话关闭时读取播放状态可能出现空引用

- **版本 / 提交**　V2.0.5 后续 · P3
- **来源**　本机内存回收日志中的播放状态读取警告。日志缺少调用栈。
- **涉及文件**　MediaSessionGuard.cs、MemoryPruneCoordinator.cs、MediaSessionSelectionService.cs、MediaSessionService.cs。
- **根因**　检查会话后，播放器仍可能退出并清空控制对象，系统也可能返回空的播放信息。旧读取路径对两者都直接取值。
- **修复**　共用判空读取。失效会话不声明正在播放，内存回收继续检查其他会话，保留其他异常日志。
- **回归锚点**　MediaSourceSelectionTests.Bug471_ClosedSessionDoesNotClaimPlayback。覆盖失去控制对象的会话。

### BUG-472｜网易云没有暴露进度条时，点击跳转只得到未确认提示

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　用户截图《讨厌红楼梦》1:05 / 4:02。本机网易云 3.1.45，日志显示 46.15、65.11、61.12 秒均未找到进度条，未派发命令。系统时间轴为 0/0。
- **涉及文件**　NetEaseProgress.cs、NetEaseTransport.cs、NetEaseMediaProvider.cs、MediaSessionService.cs、PanelSeekConfirmation.cs、NetEaseSeekButton、TaskbarFullPanelWindow、DesktopMusicCardWindow。
- **根因**　CEF 无障碍树返回空文档。原有协议只允许网易云在前台时使用，后台缺少可用路径。协议本身可能唤起播放器。悬停预读还可能占用实际跳转的锁。
- **修复**　保留安静的原生跳转，预读独立互斥。确认没有发出指令且客户端支持协议时，两种卡片提供带时间的一次性“打开网易云并跳到…”操作。点击前重查请求、来源和录音，发出后按真实时钟和方向确认。切歌、新请求、过期均作废。常规后台操作不启动协议。
- **回归锚点**　NetEaseRouteTests.Bug472_OpeningNetEaseIsExplicitSingleUseAndRecordingBound、NetEaseTransportTests.Bug472_HoverNeverHoldsTheSeekGateOrOpensThePlayer。本机暂停态用 WPF 按钮事件和播放器实测 65.11 → 68.22 秒。两种卡片中英文 192 DPI 离屏命中通过。

### BUG-473｜MusicPlayer2 多首 MP3 的内嵌歌词被跳过或显示乱码

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　用户反馈多首 MP3 漏读。复测使用独立构造的 MP3 和 MusicPlayer2 2.78 的播放列表样本，未取得反馈者原曲。
- **涉及文件**　MusicPlayer2LocalLyrics.cs、MusicPlayer2LocalLyricsTests.cs。
- **根因**　ID3 多歌手分隔形式、切歌时列表写入时序、扩展歌词标签、错标 Latin-1 的中文及按 MPEG 帧计时的同步歌词均可造成漏读或错误显示。部分标签将多行 LRC 拼成一行。
- **修复**　核实当前本地文件与录音，短暂重试未完成的写入，按顺序匹配歌手，补充歌词字段、编码恢复、时间单位和连写时间戳处理。优先使用内嵌同步歌词、同名 LRC 和本地纯文本，仅在缺少本地结果时联网。保留无时间轴标识。
- **回归锚点**　MusicPlayer2LocalLyricsTests.Bug473_*。43 份文件中 42 份返回本地歌词，未标记为歌词的 SYLT 不采纳。另测重复时间标签、错歌、旧缓存、偏移和纯文本。损坏的 NUL 分隔标签可能只读到第一行。
- **V2.0.6 用户复测**　2026-12-15，反馈者使用 MusicPlayer2 复测，确认 MP3 已优先显示文件内嵌的歌词。

### BUG-474｜任务栏胶囊缺少红心，最薄布局的进度条还会抢占按钮下沿

- **版本 / 提交**　V2.0.5 后续 · P2
- **来源**　用户希望在胶囊收藏，独立保留隐藏频谱。离屏命中复现厚度 70% 时按钮下沿触发进度条。
- **涉及文件**　TaskBarMediaControl.Favorite.cs、TaskbarWindow、MainWindow、TaskbarRestLayoutPolicy、CapsulePreviewLayout、ExperienceSettings、DisplayModesPage 和本地化资源。
- **根因**　收藏状态只接到卡片，胶囊缺少布局与交互入口。薄胶囊透明进度热区与播放、红心的下沿重叠。
- **修复**　新增可独立开关、排序和预览的红心，默认关闭。沿用播放器收藏状态与曲目校验，确认后才填实。极窄、待机、竖向或不支持时让位。调整进度条热区，保留进度线本身可拖动。
- **回归锚点**　CapsuleFavoriteTests.Bug474_*、TaskbarRestLayoutPolicyTests。100%、125%、150%、200% 离屏命中，简中、繁中、英文 192 DPI 菜单。未写入用户歌单。
- **V2.0.6 用户复测**　2026-12-15，反馈者在任务栏胶囊点击红心，确认收藏状态实时同步到 MusicPlayer2。

### BUG-475｜Noto Sans SC 小字边缘发硬，逐字歌词排版随缩放偏移

- **版本 / 提交**　V2.0.5 后续 · P2
- **来源**　用户转述应用和歌词中文发糊、有锯齿。本机用内置 Noto Sans SC 在深浅底对比五档缩放。
- **涉及文件**　KineticLyricPresenter.cs、TaskbarFullPanelWindow.Visuals.cs、窗口 XAML、弹层和设置文字样式。
- **根因**　透明表面灰度模式下固定提示的细笔画有明显台阶。逐字控件各自取整导致排版宽度与歌词光标使用的测量值不一致。窗口初始化时取得的字体不会跟随之后的字体切换。
- **修复**　沿用 Ideal 和灰度渲染，统一透明表面的平滑字形提示。整行保持像素对齐，逐字保留小数宽度。动态字体或 DPI 改变时重新测量当前歌词，保留播放进度。
- **回归锚点**　QuickPanelTests.Bug475_*。100% 至 200% 的五档离屏缩放及来回切换、运行时换字体。12 个汉字在 100% 时从 240 DIP 校正为测量值 234 DIP。未覆盖反馈者显示器。

### BUG-476｜波点音乐从历史记录识别下一曲时，进度停在曲尾

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　用户反馈切歌后出现 3:41 / 3:41、3:21 / 3:21，胶囊停在末句，展开卡缺歌词。旧版读取器在 SQLite 样本上把新歌第 5 秒算成第 65 秒，暂停时又从第 51 秒退回 0。
- **涉及文件**　BodianLocalStateReader.cs、BodianMusicMediaProvider.cs、BodianProgressReader.cs、BodianMusicProviderTests.cs。
- **根因**　日志缺失时沿用前一曲时钟。历史时间可能早于进程启动或已超过整首歌时长，旧暂停事件也可能跨曲生效。错误的曲尾位置遇到有明确末句结束时间且尾奏足够长的歌词时，会触发展开卡尾奏状态。
- **修复**　采用 eea3f6b 的只读 SQLite 快照和数据库回归用例，按进程会话、历史序号、曲目和起播时间维护锚点。区别暂停、恢复、同曲重播及延迟到达的日志。串行化重启的轮询。可见窗口在独立后台任务里核对曲名与底部进度条，用百分比纠正明显偏差。隐藏时保留日志或历史时钟估算。未修改通用尾奏判断。
- **回归锚点**　BodianMusicProviderTests.BodianShorterSongStartsInItsVocalLineInsteadOfInheritingThePreviousOutro、BodianClockFreezesAndResumesOnDatabaseOnlyAudioEdges。旧主机及 Win10、Win11 日志脱敏回放。隔离桌面波点 1.1.7+18 暂停实测 64% → 24% → 0%，258 秒曲目读回 165.12 → 61.92 → 0 秒。

### BUG-477｜网易云跳转成功前，任务栏胶囊会先退回旧位置

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　用户提供的日志中，三次胶囊按下至成功回读分别耗时 1977、1936、1943 毫秒，目标与回读为 72.08 → 72.19、98.27 → 98.34、132.56 → 132.63 秒。
- **涉及文件**　TaskBarMediaControl.xaml.cs、TaskbarWindow.xaml.cs、MainWindowViewModel.cs、NetEaseProgress.cs、三语提示、NetEaseRouteTests.cs、NetEaseTransportTests.cs。
- **根因**　胶囊只固定显示目标 650 毫秒，超过后立即重绘旧时钟。异步命令执行中还会拒绝下一次点击。日志明示无障碍树重试后仍为空，后续确认符合该版本前台客户端协议路径，不能据此推断找到了进度条。
- **修复**　与卡片共享跳转顺序和方向性回读判断，等待时固定目标，歌词仍使用实时时钟。切歌、超时、明确失败或新请求结束旧预览。网易云已在前台且有验证过的协议时，原生控件空读后省去额外冷启动等待。未在前台时普通跳转禁止用协议拉起客户端，后台不可用时复用胶囊已有时间提示。显式打开网易云按钮仍需主动点击。
- **回归锚点**　NetEaseRouteTests.Bug477_CapsuleHoldsTheClickedSecondAcrossDelayedPlayerReports、NetEaseTransportTests.Bug477_UnreachableBackgroundSeekNeverRunsTheClientOrClaimsSuccess。中英文 192 DPI 控件逐帧回放上述时序，覆盖暂停、连续跳转、失败、超时和同名换曲。本机网易云 3.1.45 托盘且未暴露原生进度条时，实测不弹窗、不派发、不误报成功。

### BUG-478｜网易云最小化后还能定位进度条，按下却没有跳转

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　本机网易云 3.1.45、双屏、175% 缩放。展开时连续五次跳转成功，最小化后目标 65.51 秒未确认。仅恢复子窗口再用旧坐标时，目标 25.08 秒，播放器从 28.38 秒自然前进到 30.40 秒。
- **涉及文件**　NetEaseProgress.cs、NetEaseProgress.Minimized.cs、ChromiumAccessibility.cs、SodaClientControls.cs、NetEaseTransportTests.cs。
- **根因**　最小化时浏览器子窗口缩到 0×0，渲染窗口临时挂到另一个隐藏窗口，旧控件仍可读。重连时渲染窗口为 1890×1318，实际接收输入的父窗口为 1080×753，按前者换算出的纵坐标 1175 已越界。另有仅按进程缓存空读 30 秒的问题，窗口状态改变后仍可能被拦截。
- **修复**　仅在主动跳转且已最小化时临时调整同进程的折叠子窗口，不显示或激活主窗口。等控件重新挂回，用命名进度条、文档边界和接收输入的窗口尺寸换算，派发前再验证窗口与录音。只按播放器时钟确认，结束或中断时恢复仍由本次操作控制的尺寸。可见时提前定位，空文档通过 IAccessible2 请求网页控件，预读失败不阻塞点击。窗口状态变化后不复用旧失败记录。
- **回归锚点**　NetEaseTransportTests.Bug478_* 覆盖 100%、125%、150%、175%、200% 的坐标、空读状态变化及不激活约束。175% 真机最小化两次 30.17 → 30.208 秒、33.878 → 33.984 秒。窗口曾展开且进度条仍可读的托盘状态两次 76.80 → 76.615 秒、80.417 → 80.197 秒。两组均未观察到抢焦点或弹窗。隔离窗口模拟两次中途取消都未派发点击并恢复 0×0。从启动起就隐藏且控件树持续为空仍不能保证可跳转。

### BUG-479｜任务栏不响应时，切换胶囊显隐会阻塞界面

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　MusicPlayer2 与 TranslucentTB 并用时有整条任务栏冻结的反馈。用独立线程的隐藏父窗口延迟回复 520 毫秒，旧同步检查占用界面线程约 119 毫秒。该实验复现短暂停顿，尚不能确定现场长期冻结的原因。
- **涉及文件**　TaskbarWindow.xaml.cs、TaskbarRecoveryPolicy.cs、TaskbarDeadlockAndAutoHideTests.cs、TaskbarOwnerRecoveryTests.cs、HistoricalBugRegressionTests.cs。
- **根因**　显隐前在界面线程等待任务栏响应。停用胶囊时，后台已收到回复仍要在界面线程再等一次。
- **修复**　沿用后台有时限的响应检查，同一窗口一次只等待一个结果。回到界面线程后重新读取显隐意图，核对子窗口、父窗口、所有者、父线程和进程，忽略过期或缺失的回复。停用时隐藏前复用本轮检查，改挂窗口前仍重新检查。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug479_* 及 Bug414_*。两个真实隐藏窗口按父子关系挂接，父窗口故意不回应，子窗口仍能处理界面工作。超时和过期都不会放行，恢复后可再次检测。

### BUG-480｜暂停跳词后只剩行末几个字，部分窄布局和带空白的逐字歌词会报错

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　中文字体和跨屏检查。300 宽的歌词区中，暂停时从长行换到较短行，新行右缘停在约 40 的位置。另在宽度 82 和带前导全角空格的计时歌词上复现两种异常。
- **涉及文件**　KineticLyricPresenter.cs、KineticLyricViewportTests.cs。
- **根因**　换行前后的布局可能还没更新，旧行宽度参与新行的平移。极窄视口下渐隐长度的上限小于下限。逐字索引使用未裁剪文本，超过实际显示文本的范围。
- **修复**　使用当前行的测量宽度。按比例限制渐隐长度。以显示文本生成索引，保留原始词级时间。
- **回归锚点**　KineticLyricViewportTests.Bug480_*。三项测试修复前均失败。100% 至 200% 五档离屏和 175% 与 100% 实体屏间三次往返，右缘均恢复到约 290。隐藏窗口的播放键、红心和进度条共 21 次坐标命中通过。

### BUG-481｜foobar2000 多栏状态条读不到时钟，托盘重复读数会重置歌词位置

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　托盘状态歌词停住的反馈。隐藏 Win32 多栏状态条首栏仅有 FLAC 等格式信息时，第二栏的 12/220 和 45/172 均被旧读取器读成 0/0。
- **涉及文件**　FoobarClientTimeline.cs、FoobarBeefwebProvider.cs、FoobarAdaptationTests.cs。
- **根因**　只读首栏会漏掉其他栏的完整时钟和停止提示。无插件且系统会话缺失时，同一皮肤重复返回同一秒仍会刷新基准时间。
- **修复**　逐栏查找完整读数，不拼接跨栏时间，明确停止时丢弃旧时钟。只在播放中、同进程同窗口同曲且读数相同时保留原时间。切歌、换窗口和跳转采用新读数。
- **回归锚点**　FoobarAdaptationTests.Bug481_* 和无插件回退轮询。真实标准控件复测能读出两个时间和停止状态，未覆盖不提供状态栏的自绘皮肤。

### BUG-482｜手选浏览器重连时，旧来源可能把播放命令发给其他标签

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　排查 Listen 1 在 Edge 切歌断连的反馈时，通过会话样本复现旧命令入口绕过等待状态访问目录的行为。未在用户机器观察到误控。
- **涉及文件**　MediaSessionSelectionService.cs、MediaSessionService.cs、MediaSourceSelectionTests.cs。
- **根因**　浏览器的多个标签可能共用来源标识。重连时只查看按标识合并的条目会漏掉歧义，等待期间继续按旧键取会话还会绕过筛选。
- **修复**　重连时要求原生候选唯一并排除视频、图片。失联期间禁止使用旧键进行控制，保留正常手选和原有重连时限。
- **回归锚点**　MediaSourceSelectionTests.Bug482_*。覆盖同标识多标签、不同浏览器和失联后 1、8、16 秒发出命令。仅凭浏览器标识无法确定网站，仍需手选。

### BUG-483｜手选浏览器的两个同名会话关掉一个后，剩下的音乐没有重新接上

- **版本 / 提交**　V2.0.5 后续 · P1
- **来源**　跟进 BUG-482。测试程序用同一个测试标识创建两个真实 Windows 媒体会话，关闭先建立的会话后，系统仍报告一个可用来源，播放器目录连续 15 次读取为空。主动刷新原有目录后立即恢复。
- **涉及文件**　MediaSessionSelectionService.cs、MediaSourceSelectionTests.cs。
- **根因**　播放器目录按来源标识合并条目。移除第一项可能连同唯一的目录记录一起移除，存活的第二项没有新的打开事件。只刷新本地列表无法发现它。
- **修复**　仅在手选浏览器的重连期检查。目录缺项且系统仍能唯一确认原标识的音频时，复用现有会话管理器补查一次。重连仍需通过来源和媒体类型检查。恢复、清除选择后重置补查标记。
- **回归锚点**　MediaSourceSelectionTests.Bug483_*，覆盖自动选源、重连过期、重复请求及第二次失联。Windows 双会话探针在两个来源并存时拒绝选择，剩下一个后首轮检查已读到新标题。测试会话由本地程序生成，未使用真实浏览器扩展。

### BUG-484｜升级后首次展开卡片重复介绍早已上线的胶囊配色

- **版本 / 提交**　V2.0.7 · P2
- **来源**　从 V2.0.5 升级后，首次展开出现「已更新至 V2.0.6」和「让胶囊底色跟随封面」。本机前后两份配置的胶囊底色均为透明。
- **涉及文件**　MainWindow.xaml.cs、TaskbarFullPanelWindow.xaml 与后台代码、三语资源、SettingsPersistenceServiceTests.cs、FirstRunPlayerScanTests.cs。
- **根因**　启动时只比较已读版本与当前版本，任意升级都将同一张封面取色介绍排入下次展开，遮住正常播放内容。更新检查和实际配色未参与这个判断。
- **修复**　移除升级介绍的排队、弹层及专用试用逻辑。只在全新安装时显示首次使用说明。显示设置中的手动预览、用户材质及真正有更新时的红点保持独立。
- **回归锚点**　SettingsPersistenceServiceTests.Bug484_* 覆盖无版本、旧版、重开、回退与四种材质。FirstRunPlayerScanTests.Bug484_* 核对三种语言。ConnectionFeedbackTests.Bug484_* 检查紧凑卡片的歌词可见性、播控与更新标记。WheelTooltipAndStartupPolicyTests 检查首次引导和更新红点。

### BUG-485｜缩放压力测试偶发把无效进程句柄的读数当作资源泄漏

- **版本 / 提交**　V2.0.7 后续 · 仅测试
- **来源**　GitHub Actions 49549506072 首次构建中，1,000 次操作后的 GDI 数从 143 降到 0，重跑通过。独立进程在两次取数之间触发回收，可复现计数归零且 Win32 错误为 87。
- **涉及文件**　OpticalResizeAndCursorTests.cs。
- **根因**　测试只留了临时 Process 的裸句柄。垃圾回收可能在第二次取数前释放其所有者，导致取数失败。未在该次 CI 中直接记录到回收事件。
- **修复**　保留 Process 到测试结束，用 SafeProcessHandle 传入系统调用。返回 0 时检查错误码，区分取数失败与真实零计数。保持原有的 1,000 次循环和前后相等断言。
- **回归锚点**　OpticalResizeAndCursorTests.OpticalResizeHotPath_RepeatedCursorAndSpotlightUpdates_ProduceZeroGdiOrUserHandleGrowth。独立探针在回收后确认 GDI 1 → 1、USER 2 → 2。

### BUG-486｜卡片尾奏只剩居中的圆点，无法切换到歌词行

- **版本 / 提交**　V2.0.7 后续 · P3
- **来源**　用户反馈《尘埃》4:19 / 4:41 只见居中的圆点。截图无法确认当时的歌词时间标记，使用有明确尾句结束时间的测试歌词复现了同一布局。
- **涉及文件**　PanelMelodyStage.cs、TaskbarFullPanelWindow（Lyrics、LyricMotion、Melody、Preferences）、DesktopMusicCardWindow.xaml.cs、FullPanelPresentationSettings.cs、FullPanelPreferencesWindow 及三语文案。
- **根因**　圆点用是否存在下一句同时决定横向位置和开唱提示。尾奏与无歌词都会居中，尾奏还隐藏了上一行。设置只能选择样式。
- **修复**　歌词页和圆点样式菜单共用“圆点显示在歌词行中”，默认开启，保留用户选定的两组样式。尾奏将最后一句非空歌词与下方圆点成组排列。没有后续歌词时不做开唱倒计时，关闭位置开关可恢复居中。
- **回归锚点**　PanelMelodyPolicyTests.Bug486_* 覆盖旧设置与读写、左边距和居中、尾句与空标记。离屏验证双语、紧凑、滚轮、暂停、拖回演唱及两个入口联动。

### BUG-487｜网易云最小化到任务栏后，胶囊和卡片都无法后台跳转

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　用户反馈两个入口分别提示无法后台跳转和打开播放器。本机网易云 3.1.45.205680 在 175% 缩放下复现首次读取空文档，连续请求又使渲染区从 1892×1318 缩至 1082×755 和 620×433。
- **涉及文件**　NetEaseProgress.cs、NetEaseProgress.Minimized.cs、NetEaseTransportTests.cs。
- **根因**　最小化时过早排除尺寸过小的渲染区，临时布局又反复对上一次缩小的尺寸换算。冷启动时网页文档可能尚未提供进度条，原来的重试仍会读到空树。
- **修复**　按主窗口正常还原尺寸计算临时布局，先处理折叠状态，再查找同一播放器的渲染窗口。空文档按需请求加载辅助功能并重读控件。操作后恢复子窗口，按播放时钟确认是否跳转，未确认时单独记日志。仅用户主动选择打开播放器时才切换前台。
- **回归锚点**　NetEaseTransportTests.Bug487_* 及原有最小化和方向校验用例。隔离桌面早期有两轮点击后时钟未变，触发条件未确认。最后连续五轮冷启动共 30 次后台跳转均经播放器时钟确认，前台未变。

### BUG-488｜酷狗播放中，系统未提供歌名时来源列表为空

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　用户反馈重装 64 位酷狗仍未识别。本机酷狗 20.1.61.28014 在没有对应系统媒体会话时，客户端仍能提供歌名与播放状态。反馈机器上的实际会话状态未知。
- **涉及文件**　KugouClientControls.cs、KugouClientControls.Discovery.cs、KugouMusicMediaProvider.cs、MediaSessionService.cs、MediaSnapshotBuilder.cs、MediaSourceKindPolicy.cs、RunningPlayerDiagnosticService.cs、MediaSourceProcessResolver.cs、App.xaml.cs 及三语提示。
- **根因**　原有酷狗控制和进度读取依赖已识别的曲目，缺少从客户端独立发现歌曲的入口。没有系统会话时，诊断也可能漏报来源限制。
- **修复**　交叉核对酷狗进程、窗口滚动标题、底部曲名与播放按钮，按来源设置加入列表。系统提供歌名后让回系统会话，切歌短暂空读时保留来源。复用进度与控制逻辑，选中后加载歌词和封面，息屏停止轮询。
- **回归锚点**　KugouClientControlsTests.Bug488_*、AimpAndDiagnosticPolicyTests.Bug488_* 覆盖滚动标题、辅助窗口、短时空读、系统接管和来源过滤。真实客户端验证了自动选择、手动选择、暂停、恢复及进度跳转。

### BUG-489｜更新下载开头快随后长时间低速，全屏游戏期间占用带宽

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　用户反馈旧版更新长时间停在约 1%，同时影响游戏。测试流复现初始突发传输掩盖后续持续低速，未取得反馈机器的实际线路数据。
- **涉及文件**　UpdateDownloadStart.cs、UpdatePackageDownloader.cs、DownloadPacing.cs、UpdateDownloadRoutingTests.cs。
- **根因**　初始响应只检查前 2 MiB 的平均速度。前段较快时，后续低速可能一直未达到换线条件。下载和多路测速也没有考虑前台全屏状态。
- **修复**　快速起步后单独测量下一段，连续 15 秒低于 64 KiB/s 且有测得较快的备选线路时，在下载早期换线。全屏开始下载时逐条尝试，每秒复查全屏状态，全屏期间按约 256 KiB/s 读取。主动等待不计入网络超时和测速，保留包校验与取消清理。
- **回归锚点**　UpdateDownloadRoutingTests.Bug489_* 覆盖快速起步后降速、全屏单路限速与退出全屏、取消清理。游戏在前台全屏运行时，使用真实更新包验证了限速和取消，未测完整包下载耗时。

### BUG-490｜全屏时更新固定先等 GitHub 直连，下载长时间显示 0%

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　本机使用“关于”页的更新命令下载官方 V2.0.8。前台全屏时直连等了 15.01 秒才切换到加速站，20.57 秒显示 1%，25.27 秒显示 2%。
- **涉及文件**　UpdateSourcePlanPolicy.cs、UpdateService.cs、UpdateSettings.cs、UpdateDownloadStart.cs。
- **根因**　全屏时为控制带宽而逐条尝试线路，固定从 GitHub 直连开始。即使本机能很快连接到加速站，也要等直连超时。
- **修复**　下载时读取 Windows 地区设置。中国大陆首次优先尝试清单允许的 GitHub 加速站，保留直连。整包校验成功后只在本地记住本次使用的主机名，下次仅在当前候选中调整尝试顺序。全屏仍逐条尝试，普通模式给排在前面的加速站最多半秒先发时间，再按实际速度选择。检查版本和复用本地安装包都不访问下载地址。
- **回归锚点**　UpdateDownloadPolicyTests.Bug490_*、UpdateDownloadRoutingTests.Bug490_*、UpdatePackageRecoveryTests.Bug490_* 覆盖地区和历史选择、加速地址过期或被禁用、多包顺序、加速站失联时回退、坏包重试和校验成功后的设置读写。

### BUG-491｜全屏时的限速使 118 MiB 安装包无法在一分钟内下载完成

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　用户要求将下载到校验完成的时间控制在一分钟内。本机首轮实测 398.61 秒，其中前台短暂退出过全屏。
- **涉及文件**　DownloadPacing.cs、UpdateDownloadRoutingTests.cs。
- **根因**　原先为游戏保留带宽，将全屏读取速度固定在 256 KiB/s。即使线路足够快，连续全屏下载官方 V2.0.8 的 123,775,035 字节也要约 472 秒。
- **修复**　全屏时读取上限改为 3 MiB/s，分批读取并每秒检查前台状态。按此上限传输约需 39.35 秒，剩余时间可用于连接、网络波动和校验。普通模式仍按线路实际速度下载。后续分段共用此上限，见 BUG-492。
- **回归锚点**　UpdateDownloadRoutingTests.Bug491_* 约束传输时间预算和速度上限，Bug489_* 验证限速、退出全屏及取消清理。在隔离进程通过“关于”页命令下载官方包，前两轮全程全屏分别用时 55.893 秒和 40.613 秒，均核对长度和 SHA-256。未测游戏延迟，带宽不足时仍可能超过一分钟。

### BUG-492｜更新单连接速度波动，部分下载仍超过一分钟

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　单连接提速后的第三轮实测耗时 63.851 秒。仅增加一条连接时，三轮分别耗时 46.963、95.428、49.422 秒，均已通过整包校验。
- **涉及文件**　UpdateRangeDownload.cs、UpdateDownloadStart.cs、UpdatePackageDownloader.cs、DownloadPacing.cs、UpdateDownloadRoutingTests.cs。
- **根因**　单条连接的实际传输速度波动很大。只要持续收到数据就不会触发超时。同站点最多四路分段实测 40.456、63.945、81.574 秒，慢分段仍会拖延收尾。
- **修复**　已知长度与响应一致、至少 24 MiB 的大包先走主连接。速度不足时，前 3 秒每过一秒增加一个可用分段名额，最多共四条连接。每段 4 MiB，全屏共用 3 MiB/s 的读取预算。仅在强 ETag 一致时允许从下载计划中的其他加速站续传，校验 206、字节范围和总长度。分段失败可由主连接补齐，只有已连续写好的文件尾部可缩短主连接的读取范围。进度按不重叠字节计数，整包按文件顺序核对 SHA-256 后才写入待安装记录。
- **回归锚点**　UpdateDownloadRoutingTests.Bug492_* 覆盖分段乱序、缺口、重叠进度、返回整包、偏移错误、实体变更、截断续传、挂起时取消，以及尾部损坏必须拒绝安装。
- **本机实测**　隔离进程执行“关于”页下载命令，每次清空下载目录和选线记录，全程全屏。官方 V2.0.8 安装包三次从开始下载到校验通过分别用时 42.089、40.198、41.062 秒，进度在 1% 分别停留 1.968、0.295、0.730 秒。三次独立复核文件长度和 SHA-256 均一致。未执行安装，其他地区和运营商的速度仍取决于实际线路。

### BUG-493｜BUG-001 复查，首次挂接、重试和重新启用胶囊仍同步等待任务栏

- **版本 / 提交**　V2.0.8 后续 · P0 防护
- **来源**　复核 BUG-001 的延迟窗口验收。独立进程的测试父窗口延迟 620 毫秒处理 WM_NULL，旧版挂接调用在界面线程占用 121.0 毫秒，期间 WPF 计时器未执行。该测试复现的是短暂停顿，未复现反馈者机器的长期冻结。
- **涉及文件**　ITaskbarDockService.cs、TaskbarDockService.cs、TaskbarWindow.xaml.cs、TaskbarDockRequestTests.cs 和任务栏回归测试。
- **根因**　BUG-479 处理了显隐前的检查，挂接前仍在窗口所属线程发送带超时的探测消息。几何信息失效时布局还会同步查询主任务栏。挂接和停用交错时，缓存的本地父窗口可能落后于系统实际关系。
- **修复**　仅在后台等待跨线程回复，在宿主线程重验请求、进程、线程、本地父窗口、所有者和回复时效。空输入区域及防激活样式生效后才挂接。合并重复请求，失败后由既有位置计时器重试。几何不完整时用本地判断，未确认位置时不作为卡片锚点，停用时检查实际父窗口。
- **回归锚点**　TaskbarDockRequestTests.Bug493_*。独立进程六次延迟测试均在 3.4–4.2 毫秒内交还界面线程，超时后原父窗口和样式不变，恢复后六次重试均成功。完整 WPF 宿主覆盖无任务栏启动、停用启动、刚挂接即停用、重复开关和恢复。没有给 SetParent 本身提供硬超时，关闭已挂接窗口的解挂流程仍需单独核查。

### BUG-494｜切换模式或重建胶囊时，解除挂接仍会等待任务栏回复

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　复核任务栏冻结反馈。在另一线程的隐藏 WPF 父窗口延迟 520 毫秒回复时，已挂接的子窗口解挂三次分别阻塞界面 120.52、120.38 和 119.30 毫秒。
- **涉及文件**　ITaskbarDockService.cs、TaskbarDockService.cs、TaskbarWindow.xaml.cs、MainWindow.xaml.cs 和任务栏相关测试。
- **根因**　原有解挂先隐藏窗口，再在子窗口线程发送探测消息。切换模式和显示器拓扑变化都会走这条路径，回复迟到时整段等待都占着界面线程。
- **修复**　先停止旧宿主并清空点击区域，挂接与解挂共用后台探测。回复有效且父子窗口、所有者与线程仍匹配才允许隐藏和改挂。直接退出或超时由 WPF 销毁旧窗口，不再同步探测。此处未给原生 SetParent 本身增加超时。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug494_* 覆盖父窗口忙时处理输入、超时不改样式、放弃旧请求和恢复后解挂。同一延迟实验中，发起解挂后 0.03–0.12 毫秒内交还界面线程，后台约 120 毫秒后超时。

### BUG-495｜连续滚动时从长歌词中途开始播放可能卡住胶囊

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　根据 30 Hz 正常、60 Hz 卡顿的反馈比较两档。离屏 WPF 胶囊从接近行尾处接入一行约 1,280 字符的中英混排歌词，60 Hz 档更新和布局耗时 718–950 毫秒，30 Hz 档约 7–17 毫秒。未取得反馈现场的歌词或线程栈，尚无法据此判定整条任务栏长期冻结的根因。
- **涉及文件**　TaskBarMediaControl.Animation.cs、MarqueePolicyTests.cs、FixedWidthLyricLayoutTests.cs。
- **根因**　60 Hz 档允许连续滚动，切入长行时按每个字符从行首重新排版，累计工作量随行长平方增长。轮转标题还会每帧拼接含间隔的原文，碰到零宽字符时位移可能停在原处。
- **修复**　只对超宽文本从整行排版结果提取字形宽度，按字形簇分配并对齐整行宽度。缓存随内容、字体、语言和缩放变化更新。轮转直接按像素推进，再查表定位完整字符。保留刷新率和连续动画。
- **回归锚点**　MarqueePolicyTests.Bug495_*、FixedWidthLyricLayoutTests.Bug495_* 覆盖长行接入与分配量、混合字体、组合字符、零宽字符、间隔和回绕。相同 60 Hz 样例复测约 8–14 毫秒，界面线程分配量从约 144–146 MiB 降至约 1.9 MiB。检查了深浅背景下 192 DPI 离屏画面。

### BUG-496｜网易云普通歌单的播放模式显示不可用，最小化时切换没有回读

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　用户反馈普通歌单开启系统媒体控制仍提示私人 FM 或窗口未就绪。本机网易云 3.1.45.205680 在隔离桌面用静音测试曲复现空文档，唤醒后已能读到列表循环，但直接按停放的按钮仍未切换。
- **涉及文件**　NetEasePlaybackMode.cs、NetEaseProgress.cs、NetEaseProgress.Minimized.cs、MediaSessionService.cs、MediaSessionService.PlaybackMode.cs、三语提示和 NetEaseTransportTests.cs。
- **根因**　模式读取对空文档只等待，未请求加载网页控件。窗口最小化后渲染区脱离播放窗口，仍可读的按钮不一定响应。单独使用桌面卡片时也缺少首次模式读取。
- **修复**　读取时只请求加载控件，不改变窗口。用户切换时与跳转共用临时子窗口布局和互斥锁，按下前复查当前来源，单次派发后只读回同一渲染窗口，最后恢复子窗口。区分收藏图标和播放模式，修正误导提示。
- **回归锚点**　NetEaseTransportTests.Bug496_*。隔离桌面 22 轮共 88 次切换均确认，列表循环、单曲循环、随机播放、顺序播放再回到列表循环。该桌面未发现系统媒体会话，未操作个人歌单，不能代表用户原场景已验收。

### BUG-497｜网易云最小化时临时布局按屏幕缩放重复换算

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　复核胶囊和卡片共用的进度控制。在 175% 缩放下，正常窗口 1891×1317，缩小后的临时布局 1081×753，最小化后连续三次请求均未确认。
- **涉及文件**　NetEaseProgress.Minimized.cs、NetEaseProgress.cs、NetEaseTransportTests.cs。
- **根因**　读取正常窗口和设置子窗口均已切入目标窗口的缩放环境，额外按 96/DPI 换算会再缩小一次。另有冷启动首轮重查仍为空的情况。仍有少数进程在进度条正确展开后不响应，原因尚未确认。
- **修复**　逻辑尺寸只用于检查下限。临时布局使用播放器原生尺寸，在确认渲染窗口已挂接后定位进度条，冷启动为空时允许第二次重查。仍按同一录音的实际时钟和方向判断结果，不在指令未确认时拉起主窗口或重复点击。
- **回归锚点**　NetEaseTransportTests.Bug497_*、Bug487_*、Bug478_*。多轮真实播放器对照中，控制器跳转 62/85 次确认，23 次未确认集中在四个进程，其中一次时钟失效。最后五轮连续 15/15 次确认。未手工点击胶囊或卡片，不将该结果视为完全解决。

### BUG-498｜MusicPlayer2 内切换收藏后，任务栏红心要悬停才刷新

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　用户反馈在播放器内点红心，胶囊不跟随。此前 BUG-474 只验证了从胶囊操作播放器的方向。
- **涉及文件**　MusicPlayer2ClientControls.cs、QQMusicFavoriteService.cs、QQMusicFavoriteService.Client.cs。
- **根因**　同曲快照复用原收藏状态，播放器写入收藏列表不改变曲目识别键，只有悬停或打开卡片才触发再次读取。
- **修复**　收藏功能开启且选中 MusicPlayer2 时，先监听当前播放器的 favourite.playlist 再读取。合并短时间内的文件事件，读写期间有变化则补一次只读确认。文件占用时有限重试，避免误判为空列表。切歌、断开、关闭功能或息屏时取消，亮屏重新确认。监听不可用时每 10 秒重试，仅限当前 MusicPlayer2。
- **回归锚点**　MusicPlayer2FavoriteSyncTests.Bug498_* 覆盖创建替换、改写、删除、占用、并发读写、切歌与息屏取消。独立桌面实测 MusicPlayer2 2.78 原生收藏命令、静音测试 MP3 和离屏胶囊，第二轮收藏 174 毫秒、取消 167 毫秒，模拟息屏期间收藏后恢复 17 毫秒显示红心。测试注入同曲媒体快照，未操作个人歌单。

### BUG-499｜日韩、俄语歌名附中文译名时搜不到对应歌词

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　群友反馈《冬の花（冬之花）》。本机网易云歌曲检索可返回同名的两条录音，分别为 240599 和 244531 毫秒。原匹配策略拒绝了时长一致的那一条。默认歌词服务在本机能从 QQ 音乐取得歌词，未复现所有来源同时失败。
- **涉及文件**　LyricsMatchPolicy.cs、LyricsSearch.cs、LrclibLyricsProvider.cs、QQMusicCatalogLookup.cs、QQMusicDesktopCatalog.cs、LyricsRecordingSearchTests.cs、QQMusicLyricsRecordingTests.cs。
- **根因**　旧规则把假名和汉字归为一类，无法区分日语原名与中文译名。播放器省略专辑时，即便原名、歌手和时长一致也会拒绝带译名的候选。QQ 音乐桌面目录和歌曲详情另有各自的校验。
- **修复**　保留显示歌名，只为搜索与候选比对解析末尾一组配对括号。支持假名、韩文、西里尔字母等原名后附汉字译名，保留现场、伴奏、翻唱等版本信息。通用匹配核对全部艺人和小于 1500 毫秒的时长差，缺专辑时仅「均衡」档允许使用该译名匹配结果。纯汉字原名可作搜索提示，采纳时要求专辑佐证。QQ 音乐目录与详情同样核对专辑、艺人和时长。仅有译名或双方中文译名冲突时不放行。
- **回归锚点**　LyricsRecordingSearchTests.Bug499_* 和 QQMusicLyricsRecordingTests.Bug499_* 覆盖全半角、空白、方括号、版本前后、纯汉字、不同录音、缺失字段和严格匹配。本机用七条真实曲目元数据附加中文括号，网易云歌词来源与默认歌词服务各 7/7 取得带时间轴的结果。

### BUG-500｜更新主连接提前结束时可能遗留未参与散列的分段

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　模拟分段下载。尾段被拒绝，中间段已写入，主连接在 1 MiB 处提前结束。构造与前缀相符的校验值，修复前该文件进入待安装状态。未在官方包实测中观察到此异常。
- **涉及文件**　UpdatePackageDownloader.cs、UpdateRangeDownload.cs、UpdateDownloadRoutingTests.cs。
- **根因**　中间段先行写入时可能扩展文件。主连接提前结束且未形成连续尾段时，参与散列的字节数与实际文件长度可能不同。慢连接判定也只计算主连接传输量。
- **修复**　写入待安装记录前核对文件实际长度与按序散列的总字节数。切换备用线路前计入已写入且互不重叠的分段，避免丢弃已取得的进度。
- **回归锚点**　UpdateDownloadRoutingTests.Bug500_SparseSuffixOutsideHashedPrefixCannotBecomePending 在修复前失败，修复后通过。使用“关于”页命令和独立下载目录复测官方 V2.0.8 安装包，非全屏下载到校验通过用时 28.353 秒，1% 停留 0.793 秒。文件共 123775035 字节，独立复算 SHA-256 一致。

### BUG-501｜红心状态获取失败后，同一首歌不能手动重试

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　12 月 9 日用户反馈，展开卡片长期提示“红心状态获取失败，换歌后自动重试”。未提供播放器信息，无法确认首次读取失败的具体原因。
- **涉及文件**　QQMusicFavoriteService.cs、PlaybackFavoritePresentation.cs、PlaybackButtonPress.cs、TaskbarFullPanelWindow、DesktopMusicCardWindow、TaskbarWindow、TaskBarMediaControl.Favorite.cs 和三语文案。
- **根因**　读取失败时红心不可点击，同一曲目复用失败状态。QQ 音乐已有两次延迟重试，耗尽后不会再查。网易云云端读取失败时也缺少同曲手动重试入口。
- **修复**　展开卡片、桌面卡片和胶囊均可点红心重新读取。重读期间禁用按钮，不重置自动重试次数。按下到松开间状态变化、切歌或已失效的请求均不执行。登录过期仍单独提示。
- **回归锚点**　FavoriteReadRetryTests、CapsuleFavoriteTests.Bug501、PlaybackButtonPressTests.Bug501。用模拟 QQ 音乐响应验证重读成功、持续失败、重复点击和零写请求。网易云覆盖同名不同录音、断开和关闭设置。离屏验证展开卡片、四种桌面布局、胶囊及鼠标和空格键操作。

### BUG-502｜32 位网易云音乐正在播放却没有歌名时，连接诊断没有版本建议

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　用户反馈遇到 32 位网易云音乐连接问题时，通用说明没有提示可以尝试 64 位版。
- **涉及文件**　ApplicationVolumeService.cs、AudioProcessInfoService.cs、RunningPlayerDiagnosticService.cs、三语提示与 AimpAndDiagnosticPolicyTests.cs。
- **根因**　原诊断只比对进程名。网易云主程序和辅助进程可能同名，无法据此判定正在播放的主进程位数。
- **修复**　复用活动音频会话中的进程号和名称，与网易云主窗口的所属进程交叉核对，通过受限查询权限读取运行架构。仅在确认 32 位、正在输出音频、没有可用歌名或已发现的网易云会话、且来源允许时，建议尝试 64 位版。原有来源接入、允许列表和等待歌名的处理不变。
- **回归锚点**　AimpAndDiagnosticPolicyTests.Bug502_* 覆盖同名辅助进程、权限不足、静止、其他应用、系统会话、允许列表、设置项和面板三语提示。用本机 32 位和 64 位 Windows PowerShell 进程验证位数识别，没有启动网易云客户端。

### BUG-503｜展开卡片关闭播放控制后歌词也消失

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　12 月 10 日 B 站反馈。在 192 DPI 离屏 WPF 展开卡片上保留歌词、关闭播放控制，切换封面与音量的四种组合，旧版歌词区域高度均为 0。
- **涉及文件**　FullPanelContentLayout.cs、PanelLayoutChoice.cs、CardSettingsPreview.xaml.cs、FullPanelPreferencesWindow.xaml.cs、TaskbarFullPanelWindow 的设置、歌词、交互和主窗口代码。
- **根因**　布局、歌词更新和计时器都依赖播放控制。关闭音量后，歌词所在的共享容器也会折叠。设置预览沿用了同一条件，重新选择歌词布局时还会打开播放控制。
- **修复**　歌词独立决定阅读区域、卡片尺寸及播放时的更新，进度条与播放按钮仍由播放控制决定。单独切换歌词会同步更新容器、布局和计时器。歌词布局与设置预览均保留已隐藏的控制区。
- **回归锚点**　FullPanelPresentationSettingsTests.Bug145_AudioAndTransportOccupyIndependentSectionsInEveryLayout、SurfaceEditHistoryTests.Bug503_*。离屏复测四种组合，当前歌词高度均约 26.86 DIP，进度条和播放按钮隐藏。切换歌词开关后，模拟播放位置由 15 秒推进到 22 秒可以换句。检查了 192 DPI 深浅底色。

### BUG-504｜展开卡片时背景先显现，隐藏封面时短暂出现深色空框

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　12 月 13 日 B 站反馈。隐藏封面、使用默认动效的 192 DPI 离屏动画中，约 123 毫秒时整卡不透明度已到 0.98，歌词和播放控件仍为 0，画面只剩深色底。
- **涉及文件**　TaskbarFullPanelWindow.xaml.cs、FullPanelPresentationSettingsTests.cs。
- **根因**　整卡在 160 毫秒内淡入，标题、底栏和歌词又各自等待 132–170 毫秒才开始淡入。轮廓展开时可见区域没有可读内容。
- **修复**　首次打开让主要内容跟随整卡淡入和轮廓展开。保留设置按钮的延后出现、关闭和关闭中重新打开的动效。
- **回归锚点**　FullPanelPresentationSettingsTests.Bug504_*。同一离屏场景约 52 毫秒已可见底栏，108 毫秒可见当前歌词和播放控制。验证范围为 WPF 内容动画，未覆盖不同显卡下的 Windows 桌面合成器首帧。

### BUG-505｜托盘悬停预览被窗口默认最小尺寸推离图标

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　新增托盘曲目预览的隔离桌面验收。本应为 310 × 96 的小卡片在 175% 缩放下占用 805 × 560 个物理像素。
- **涉及文件**　TrayTrackPreview.cs、TrayPreviewContent.xaml、TrayInteractionBoundsTests.cs。
- **根因**　通用窗口样式最小尺寸为 460 × 320。定位使用了包含透明空白的窗口尺寸。
- **修复**　小卡片独立使用内容尺寸，不激活窗口，不拦截鼠标。沿用原有弹层定位逻辑。没有曲名时保留系统提示。
- **回归锚点**　TrayInteractionBoundsTests.Bug505_* 与 TrayPreviewFollowsPlaybackAndReplacesOnlyTheConnectedShellTip。在 175% 隔离桌面输入三个模拟图标位置，真实窗口均为 543 × 168 像素。切歌及音量更新正常，未发现前台焦点变化，关闭后计时器停止。未操控日用桌面的真实托盘。

### BUG-506｜慢音频设备上悬停时频繁重启查询，返回值可能始终过期

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　接入托盘预览时复核现有按键轮询逻辑。连续查询耗时超过 120 毫秒时，每一轮都可能被下一轮作废。未确认与用户长时间挂机 CPU 升高有关。
- **涉及文件**　AudioControlViewModel.cs、ShellTrayIconService.cs、TrayInteractionBoundsTests.cs。
- **根因**　按键状态和音频设备信息使用相同的刷新频率，即使没有切换手势也重新发起音频查询并覆盖请求编号。
- **修复**　保留原有按键响应，普通悬停时音频信息最多每秒自动重读一次，上一轮未完成时等待。切换手势立即更新，移开或打开菜单时停止轮询并丢弃迟到结果。
- **回归锚点**　TrayInteractionBoundsTests.Bug506_* 覆盖在途请求、滚轮结果、切换组合键和刷新间隔，Bug396_* 覆盖图标范围读取受阻时的退出与界面响应。

### BUG-507｜悬停在胶囊的歌名或歌词上没有歌曲预览，独立卡片入口难找

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　本地试用。音乐已连接，胶囊位置锁定且未启用悬停控制按钮时，停在歌名处未显示曲目信息。
- **涉及文件**　TaskBarMediaControl.xaml.cs、TaskbarWindow.CardPull.cs、CapsuleCardGesture.cs、DesktopMusicCardWindow.Pull.cs、MainWindow.xaml.cs。
- **根因**　此前只有通知区域图标触发曲目预览。任务栏文字区只处理播放按钮和滚轮提示。位置锁定也会跳过原本的胶囊拖动逻辑。
- **修复**　文字悬停 300 毫秒显示歌曲卡片。长按文字或封面 350 毫秒后向桌面拖出，松开才保存，Esc 或拖回取消。已落位的独立卡片可拖到有胶囊的任务栏收起，保留此前桌面坐标。短按、进度条、按钮、普通位置拖动和托盘操作保持原入口。
- **回归锚点**　CapsuleFavoriteTests.Bug507_* 使用 100%、125%、175%、200% 真实 WPF 命中测试。CapsuleCardGestureTests 覆盖四边、移动阈值、缩放及负坐标。隔离桌面验证了预览、交接、落位、撤销和收起，任务栏位置和指针输入为模拟数据，未在真实 Explorer 上操作鼠标。

### BUG-508｜分段损坏后，唯一能提供完整安装包的主线路也被跳过

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　模拟 24 MiB 安装包，主站能提供完整文件，备用站返回范围、长度和强 ETag 一致但内容有误的分段，整包请求则返回 503。修复前测速选线和顺序下载都无法完成。未在官方线路复现。
- **涉及文件**　UpdatePackageDownloader.cs、UpdateDownloadRoutingTests.cs。
- **根因**　合并分段后摘要不符会正确拒绝该文件，但下载计划把提供主连接的地址也视为失败，不会再试它的完整响应。
- **修复**　只在合并分段的文件摘要不符时，将主连接地址保留为最终整包候选。与慢线路共用一次额外重试机会，其他候选优先。最终重试禁用分段，重新核对完整 SHA-256，取消后不再发起请求。
- **回归锚点**　UpdateDownloadRoutingTests.Bug508_* 覆盖测速选线、顺序尝试、最终整包仍损坏、切换线路时取消。核对下载次数、待安装记录和临时文件清理。

### BUG-509｜网易云最小化时进度条迟到，部分跳转未生效后也无法选择重试

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　复查网易云 3.1.45.205680 最小化实测，85 次跳转中 62 次确认，21 次已投递但未确认，1 次非空页面未找到进度条，1 次读钟失效。
- **涉及文件**　NetEaseProgress.cs、NetEaseProgress.Minimized.cs、NetEaseMediaProvider.cs、NetEaseTransportTests.cs。
- **根因**　页面已有内容时，底栏可能还在布局。原先只在整页空白时重查，悬停后也直接沿用旧位置。投递过的请求未区分原进度持续推进和读钟中断，都无法提供重试。旧记录不能确定部分进程忽略点击的内部原因。
- **修复**　最小化时有界重查进度条，悬停后确认位置稳定再按下一次。对已投递的跳转，只有原曲连续 50 次读钟符合自然播放、仍远离目标时，才允许原有的“打开网易云”操作供用户选择一次。暂停、读钟失效、切歌和靠近目标均不触发该分支。未确认时不报告成功，不自动再发或唤起窗口。
- **回归锚点**　NetEaseTransportTests.Bug509_*，另在隔离桌面模拟延迟出现、悬停移位、控件缺失、切歌、原速推进、失联、暂停和成功共 8 种情况，均还原子窗口尺寸、前台和可见状态。真实播放器的推广遮挡见 BUG-510。

### BUG-510｜网易云推广挡住进度条，后台点击无效却仍能切播放模式

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　隔离桌面与空白配置，网易云 3.1.45.205680，175% 缩放，播放本地静音曲。先点进度条跳到 1:45 失败。仅关闭居中的推广，再在同一最小化进程内跳转 7 次均确认。保留右上角的宠物提示不影响结果。另捕获布局更新中读取控件类型抛出 InvalidCastException。
- **涉及文件**　NetEaseProgress*.cs、NetEaseMediaProvider.cs、MediaSessionService.cs、PanelSeekConfirmation.cs、NetEaseSeekButton.xaml.cs、TaskBarMediaControl.xaml.cs、两种卡片的跳转操作和三语文案。
- **根因**　推广层阻挡指针输入，底部控件仍能读取，直接调用播放模式按钮也能生效。推广还可能恰好在定位和按下之间出现。这解释了部分失败，不能据此归因所有旧记录。
- **修复**　只读检测已知推广的对话框位置、状态和按钮组合，默认不关闭。若等待期间出现推广，先核实原曲仍在自然播放。仅在用户明确点击卡片的新操作后，重查同曲、窗口和对话框，在原播放器内调用该推广的关闭按钮一次，重找进度条并回读。此操作和打开播放器互斥。控件类型失效时重新读取，不使用失效位置。
- **回归锚点**　NetEaseTransportTests.Bug510_*、NetEaseRouteTests.Bug510_*，覆盖非阻挡提示、未知按钮、过期、来源切换和单次执行。未在个人歌单或其他网易云版本上验证。

### BUG-511｜正式包已发布，更新清单生成时遇到匿名接口限额

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　V2.0.8 首次发布任务失败日志，读取发行版元数据被共享运行器的匿名额度限制。
- **涉及文件**　installer/publish-update-manifest.ps1、DeliveryBoundaryTests.cs。
- **根因**　任务已配置凭据，但元数据请求没有使用。
- **修复**　仅在 Actions 内为固定 GitHub API 元数据地址附带现有凭据，禁止重定向。依旧从公开地址匿名取回安装包，核对字节数、SHA-256 及版本。
- **回归锚点**　DeliveryBoundaryTests.Bug511_*。本地使用 V2.0.8 已发布安装包和旧版暂存信息演练，生成的清单与线上版本一致，未执行发布。

### BUG-512｜悬停时滚轮说明太长，看不到当前音量

- **版本 / 提交**　V2.0.8 后续 · P2
- **来源**　用户提供的悬停预览截图，调节音量的说明在数值之前被截断。
- **涉及文件**　TrayPreviewContent.xaml、TrayPreviewContent.xaml.cs、AudioControlViewModel.cs、ShellTrayIconService.cs、WheelTooltipPolicy.cs、TaskbarWindow.CardPull.cs。
- **根因**　播放信息下面只有一行说明，操作名、设备或应用名和音量共用同一块宽度，数值排在末尾。
- **修复**　预览复用现有音量读数，单独显示手势、音量条和百分比。区分静音、零音量和暂无读数，切换手势时清掉上次读数。保留原生提示和长按拖出提示。
- **回归锚点**　TrayInteractionBoundsTests.Bug512_*。简中、繁中和英文下覆盖普通滚轮、组合键、100%、静音和读数缺失，另用实际 WPF 控件检查长设备名、无封面和暂停状态。

### BUG-513｜网易云在启动时最小化，进度条和播放模式都不可用

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　隔离桌面真实播放器复现。175% 缩放下，启动后立即最小化的两轮共 6 次跳转均未发出，等窗口正常加载再最小化则 3 次均生效。
- **涉及文件**　NetEaseProgress.Minimized.cs、NetEaseTransportTests.cs。
- **根因**　客户端的还原尺寸停在 32×32，保留的渲染区也只有 34×34。两者都无法提供可用布局。
- **修复**　仅在还原尺寸为微小占位值时，按该窗口所在屏幕工作区和缩放比例计算临时子窗口尺寸。仍需确认进度条、进程和选曲，操作结束后还原子窗口，主窗口保持最小化。
- **回归锚点**　NetEaseTransportTests.Bug513_*。修复后 7 轮真实启动 29 次跳转均有播放位置回读，其中 2 次按明确提示关闭推广后重试。8 次模式切换均生效。正常尺寸下已发出却未生效的旧记录另行追踪。

### BUG-514｜高负载时胶囊动画把输入排在后面

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　60 Hz 卡死反馈的专项排查。本机复现了输入排队，尚未在反馈设备上确认卡死原因。
- **涉及文件**　TaskBarMediaControl.xaml.cs、TaskBarMediaControl.Animation.cs、TaskBarMediaControl.Lyrics.cs、TaskBarMediaControl.Spectrum.cs、UiFreezeWatchdog.cs。
- **根因**　文字滚动、歌词高亮和频谱都以高于输入的优先级排队。它们连续到期时，普通优先级的心跳可以正常返回，输入却会延迟。
- **修复**　保留原刷新间隔，将三类动画安排在输入之后。心跳按输入优先级排队，长时间停顿时记录当前动画操作。
- **回归锚点**　MarqueePolicyTests.Bug514_* 验证同时就绪时先处理输入。WPF 调度实验按 16/33/16 毫秒设置三个计时器，每次回调人为占用 19 毫秒，两组各收到 57 次输入，使用产品计时器后最长等待由 536.1 毫秒降至 19.7 毫秒。这是压力实验，不代表真实集显帧耗时。

### BUG-515｜网易云隐藏时无法使用进度条，直接发跳转命令又会还原主窗

- **版本 / 提交**　V2.0.8 后续 · P1
- **来源**　在隔离桌面使用 3.1.45.205680 版播放本地静音曲，直接调用协议三次都还原窗口。按启动进程结束时间撤掉透明样式，仍能观察到播放器稍后才展开。
- **涉及文件**　NetEaseProgress.cs、NetEaseProgress.Shield.cs、NetEaseTransportTests.cs。
- **根因**　命令转发进程和播放器窗口的还原时序独立，启动进程的隐藏参数不约束正在运行的播放器。
- **修复**　保留进度条优先。只有主窗已隐藏或最小化、进度条操作没有发出且未识别到阻挡推广时，才尝试临时透明并发送一次绝对位置命令。核对窗口归属和同曲时钟，等待布局后清理样式，观察到用户主动打开播放器时让出窗口。原生播放位置无法确认时不报告成功。
- **回归锚点**　NetEaseTransportTests.Bug515_*。本机试验构建在 175% 缩放下测得 9 次定位确认且窗口样式还原，另测了发送前取消。隔离桌面未验证全屏应用的前台焦点。

### BUG-516｜网易云在全透明时仍能短暂抢走游戏焦点

- **版本 / 提交**　V2.0.9 发布前 · P1
- **来源**　真实游戏位于前台时，普通跳转未见焦点变化，强制透明跳转虽已生效，但 6 次采样时游戏不在前台，其中 4 次前台是网易云。
- **涉及文件**　NetEaseProgress.cs、NetEaseProgress.Shield.cs、NetEaseTransportTests.cs。
- **根因**　透明度仅影响显示，不能阻止播放器自行激活。仅在操作结束时检查焦点也会漏掉瞬时切换。
- **修复**　只有 Melos 自身处于前台才允许透明协议。进入跳转、设置透明样式及发命令前均检查前台归属。其他程序在前台或归属不明时只使用原有后台操作，保留用户明确选择的打开播放器入口。
- **回归锚点**　NetEaseTransportTests.Bug516_*，覆盖其他进程、未知前台和本进程。

### BUG-517｜网易云冷启动后同一进程连续跳转无效

- **版本 / 提交**　V2.0.9 发布前 · P1
- **来源**　网易云 3.1.45.205680，175% 缩放，启动后最小化。13 次独立启动中的第 4 次连续 7 个目标均未生效，播放模式仍可切换。另一轮直接修改滑块值只改变显示，实际播放继续向前。
- **涉及文件**　NetEaseProgress.Minimized.cs、NetEaseProgress.cs、NetEaseTransportTests.cs。
- **根因**　确认存在布局判断缺口。进度条中心和宽度不变时，高度仍可从 6 变为 15 像素。此前会直接按下并在 15 毫秒后释放。仅凭高度变化无法确认播放器忽略整轮操作的全部原因。
- **修复**　最小化时延长第一次悬停和按压时间，连续两次读取高度一致或只差一个像素才按下。展开期间不反复发送悬停，不重发点击。释放前再次核对接收窗口归属。只有同曲实读位置变化才确认成功。
- **回归锚点**　NetEaseTransportTests.Bug517_MinimizedRailMustFinishExpandingBeforePress、Bug509_MinimizedSeekChecksTheHoveredRailBeforeItsOnlyPress。

### BUG-518｜安装包下载后半程失速，最后一个分段拖住整包

- **版本 / 提交**　V2.0.9 发布后 · P1
- **来源**　V2.0.9 正式安装包 123,784,534 字节。应用内下载到 80% 用时 96.977 秒，校验通过时为 188.531 秒。另一次分段实测收到响应头后等了 18 秒仍未收到正文。
- **涉及文件**　UpdatePackageDownloader.cs、UpdateRangeDownload.cs、UpdateDownloadRoutingTests.cs。
- **根因**　原有分段调度只在主连接读到数据时推进，任一分段用完重试便停止分配后续任务。尾部不足两段时也只等主连接。原记录没有每次读取的耗时，无法确定当次每个请求的具体停顿原因。
- **修复**　大包有强 ETag 且原响应长度与清单一致时，按实际传输速度分配分段，主连接停顿或断开时仍能补齐缺口。单段失败单独限次重试。最后不超过 2 MiB 仅剩一段且等待超过 1.5 秒时，最多借一个空闲缓冲区补取未读部分。继续校验分段范围、强 ETag 和整包 SHA-256，所有连接共享全屏限速。写入待安装记录后才报告 100%。
- **回归锚点**　UpdateDownloadRoutingTests.Bug518_SlowPrimaryCannotHoldAResumablePackageHostage，覆盖主连接停顿、断流、最后一段卡住、无法填补的缺口和主动取消。配合 Bug492、Bug500、Bug508 校验乱序、稀疏文件和坏包回退。

### BUG-519｜省电 60 帧时无法单独恢复胶囊边缘反光

- **版本 / 提交**　V2.0.10 后续 · P2
- **来源**　社区反馈切到省电档后，即使开启胶囊边缘微光，仍看不到原来的流动反光。
- **涉及文件**　CapsuleRimLight.Reflection.cs、TaskBarMediaControl.Animation.cs、ExperienceSettings.cs、DisplayModesPage.xaml、DisplayModesViewModel.cs、SurfaceResetPlan.cs。
- **根因**　省电预算固定禁用表面反光层，微光总开关没有单独覆盖这一层的选项。
- **修复**　增加默认关闭的省电反光选项，受微光总开关约束，保留 30 帧档及其他省电限制。关闭或重置后恢复原预算。
- **回归锚点**　HardwarePerformanceTierTests.Bug519_RimReflectionIsOptInOnlyOnEfficiency。离屏绘制实测在省电档依次关闭、开启、关闭，反光层不透明度为 0、约 0.896、0。

### BUG-520｜全屏进度条跳转时旧进度覆盖目标，失败没有提示

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　社区反馈专注模式无法点击或拖动。WebView2 复测能收到请求，但回传旧时钟后滑块从目标跳回 21 秒。原反馈播放器的拒绝原因未确认。
- **涉及文件**　FocusLyricsWindow.cs、viewer.js、stage.css、interface-text.js。
- **根因**　原生滑块处理指针，页面另外捕获指针。松开后没有等待播放器确认，旧快照可以直接重绘进度，宿主也忽略派发失败。鼠标点击后范围控件还可能保留可见焦点，阻止自动隐藏。
- **修复**　统一按指针坐标预览，松开只提交一次，取消及切歌不提交。按曲目和请求序号过滤晚到的失败消息，仅短暂保留滑块目标，歌词仍跟随实际时钟。失败或超时回到实际位置并给出提示。全屏移动鼠标即可唤出控件，鼠标操作结束不占用键盘焦点。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug520_FocusSeeksMatchTheDisplayedTrackAndSeparateStaleReadbackFromFailure、LegacyAnchorTests.Bug029、focus-interface.test.mjs 的 BUG-520。隔离的专注窗口通过测试提供器连接 WPF MediaPlayer，静音曲点击及双向拖动回读 60、180、36 秒，拒绝后维持 36 秒。

### BUG-521｜多行实时歌词没有触发「咖啡」等关键词贴纸

- **版本 / 提交**　V2.0.10 后续 · P2
- **来源**　社区反馈「试一句歌词」列出咖啡，但唱到「咖啡 再续杯」时没有效果。
- **涉及文件**　multiline.js、viewer.js、stage-catalog.js、stage.css。
- **根因**　试播走单句画布，多句歌词走独立的 DOM 排版，没有调用关键词匹配与绘制。默认浅海场景还指定了仅光影的预设。
- **修复**　浅海默认启用贴纸，多行当前句复用同一份词库、排除规则及贴纸画笔。切句、间奏或切换预设时更新，诗意和极简不绘制贴纸，减少动态效果时保留静态图案。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug521_LiveMultilineLyricsUseTheStageKeywordCatalogAndSelectedPreset 及 focus-interface.test.mjs 的 BUG-521。覆盖咖啡、咖啡色、晚安、同句重复刷新和切换预设。

### BUG-522｜歌词里的英文撇号显示为 HTML 实体

- **版本 / 提交**　V2.0.10 后续 · P2
- **来源**　社区反馈英文歌词显示 `don&apos;t`。
- **涉及文件**　LyricsTextParser.cs。
- **根因**　逐行和逐字解析均保留原始实体文本，正文与高亮字词分别传给界面。
- **修复**　完成时间标签解析后，正文、字词、译文和音译各解码一次。TTML 已由 XML 解析器处理，跳过再次解码。
- **回归锚点**　LyricsTextParserTests.Bug522_* 两项修复前失败、修复后通过。覆盖数字实体、转义时间标签、双重转义、普通 &、未知实体和逐字时间。

### BUG-523｜任务栏胶囊左右被截断，重连后可能复发

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　社区反馈重连后恢复，数分钟后右侧暂停、下一首和圆角持续缺失。反馈设备的显示器组合及缩放未确认。
- **涉及文件**　TaskbarWindow.xaml.cs、NativeMethods.cs。
- **根因**　可复现两类失配。WPF 与任务栏缩放比例不同时，外框宽度换算后固定尺寸的内部画布未同步缩放。系统实际区域发生改变时，缓存相等还会抑制重设。尚不能确定反馈者触发了哪一种。
- **修复**　内容与自身边界采用同一缩放，弹窗锚点取变换后的屏幕坐标。沿用慢速定位检查核对原生区域，失配才让缓存失效。保留安全空区和图标避让。
- **回归锚点**　TaskbarInputBoundaryTests.Bug523_* 覆盖真实隐藏窗口两侧裁短、恢复、空区域以及五组 WPF 缩放切换。未模拟反馈设备的 Explorer 长时间运行状态。

### BUG-524｜网易云加载占位歌名阻挡真实曲目和进度

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　社区反馈网易云 3.1.45.205680 在系统媒体卡片显示正确，Melos 保留 Loading、错误封面且没有进度。
- **涉及文件**　MediaSessionCatalog.cs、MediaSessionService.Metadata.cs、MediaSessionService.cs、MediaSnapshotBuilder.cs、NetEaseMediaProvider.cs。
- **根因**　无时长、无有效歌手及专辑的 Loading 也会被缓存为正式曲名，阻挡标题兜底、触发错误封面补全。同一标识下还可能有多个系统会话。原机的会话拓扑尚未确认。
- **修复**　识别网易云占位文本，暂停使用占位封面和搜索，按原会话及版本限制重读。复用已有系统目录，只有同标识下唯一有效的播放会话才一并接管曲目、封面和时钟。保留真实名为 Loading 的有依据曲目和原有跳转限制。
- **回归锚点**　NetEaseMediaProviderTests.Bug524_* 覆盖歌名保护、标题兜底、限次重试、迟到读数。真实同构建号空白配置的两次静音曲冷启动读到了曲名和进度，系统媒体控制未开启，原反馈组合待确认。

### BUG-525｜省电 60 Hz 连续装饰动画仍在每个渲染帧唤醒

- **版本 / 提交**　V2.0.10 后续 · P0 待原机验证
- **来源**　集显笔记本从 30 Hz 切回 60 Hz 后仍有卡死报告，关联 BUG-514。
- **涉及文件**　TaskBarMediaControl.Animation.cs、TaskBarMediaControl.xaml.cs。
- **根因**　封面与微光虽然限制实际绘制频率，回调仍持续订阅每一帧。确认存在额外调度，尚无原机卡死时的线程证据。
- **修复**　省电档共用一个低于输入优先级的计时器，按效果需要唤醒。档位切换时重新选择调度方式，静止和卸载后停止，保留 60 Hz 设置和微光开关。
- **回归锚点**　MemoryAndIgpuPerfTests.Bug525_* 覆盖节拍及停止条件。独显隔离桌面两段 60 Hz WPF 压测合计 140.5 秒，341 次换歌与改宽，3,513 次输入队列探针最长等待 38.32 毫秒，关闭后计时器停止。集显原机长期稳定性待复测。

### BUG-526｜QQ 音乐调进度期间无响应，原生进度条查找可能长时间占用播放器

- **版本 / 提交**　V2.0.10 后续 · P0 已限制查找，待同机实测
- **来源**　本机反馈。19:03:05 目标 9.61 秒，底栏查找失败，未记录原生滑块点击成功。随后原进程离线，约两秒后发现新进程。
- **涉及文件**　QQMusicProgress.cs、QQMusicFooterReader.cs、MediaSessionService.cs。
- **根因**　确认缓存缺失后可能跨进程遍历整个窗口，刷新快照也可能重复触发预热。此次无 Windows 挂起或崩溃事件佐证，无法确认进程退出原因及先后因果。
- **修复**　只在交互时尝试预热，移除整窗遍历，按同级控件批量读取，排除侧栏和止于底栏上方的歌单，限制查找的节点和等待时间。查找超时后丢弃迟到结果，在底层调用真正返回前禁止重叠查找。窗口无响应时停止补发，已有点击不可再经系统重复提交。只有录音与进程身份一致时才允许正常回退。记录开始、点击与结束耗时。
- **回归锚点**　QQMusicFooterReaderTests.Bug526_* 覆盖阻塞的 Windows 测试窗口、超时、重复查找和过期读数。初次最小化实测未跳动，保持播放且窗口探测正常。按组读取后，在最小化实机的播放器面板边界下只读定位三次，耗时 321、262 和 270 毫秒。保留 BUG-012、013、031 的确认窗口与预热限制。等待上限不代表可以中断第三方已经进入的同步调用。

### BUG-527｜唱机桌面视图悬停时标题消失，较长外语歌词被过早截断

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　175% 缩放下桌面唱机悬停截图。
- **涉及文件**　DesktopCardLayoutPolicy.cs、DesktopMusicCardWindow.Pull.cs、DesktopMusicCardWindow.Turntable*.cs。
- **根因**　普通视图把曲名和播控排在同一高度，悬停切换两者。上下文歌词被限定为单行，长句很快达到最小字号。
- **修复**　使用与近景一致的 562 × 310 基准尺寸和盘心锚点。保留独立曲名与播控行，五行歌词围绕当前句排布，较长句可换行。同步工具图标、悬停提示与点击区域，减少唱机外圈色带。创建时读取当前进度，修复暂停拖出时可能停在零秒的问题。
- **回归锚点**　TurntableGestureTests.Bug527_*，隔离桌面 WPF 192 DPI 渲染中文、英文、法语、暂停和浅色长句，验证长按拖出、命中区域、收回及专注切换。

### BUG-528｜法语歌词中的 œ、é 等字符出现乱码

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　QQ 音乐播放《Je Veux》时命中网易云搜索，歌曲 27165940 的 37 行歌词。
- **涉及文件**　LyricTextEncoding.cs、LyricsTextParser.cs、NetEaseLyricMerge.cs、MusicPlayer2LocalLyrics.cs、SodaShareLyrics.cs、LxMusicMediaProvider.cs。
- **根因**　歌词接口读数已经包含把 UTF-8 误作西欧单字节字符的痕迹。部分弯引号已经变为直引号，部分不换行空格会在行末被裁掉。直接显示这些片段会影响所有共享歌词文档的界面。
- **修复**　逐段识别可还原的 UTF-8 字符，保留正常混排内容，法语缺字节情况限定上下文。主词、译文、音译和逐字片段共用修复。仅在片段可合并为显示字母时合并时间范围，保留 HTML 实体单次解码。
- **回归锚点**　LyricTextEncodingTests.Bug528_* 覆盖两类西欧编码、双重误码、混排、正确文本保护、译文音译和拆字。实取同一歌曲对照原文与解析结果，核验目标单词。在隔离桌面检查展开卡片、胶囊歌词文本、暂停拖出的桌面唱机和全屏。

### BUG-529｜游戏时灵动岛、副屏桌面歌词条看不到长句末尾

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　用户反馈任务栏能滚动显示整句，其他胶囊在游戏时只能读到前半句。
- **涉及文件**　TaskBarMediaControl.Animation.cs、TaskBarMediaControl.xaml(.cs)、MarqueeLyricText.cs、LyricScrollViewport.cs、DesktopMusicCardWindow.xaml(.cs) 和 Styles、Turntable 分部、TaskbarWindow.xaml.cs、FullscreenSuspensionPolicy.cs。
- **根因**　滚动只为横向任务栏启用。桌面单行文本超宽就截断，唱机词栏最多容纳两行。全屏时另一块屏幕的任务栏进度也停。灵动岛接入滚动后，文字自己的布局裁剪还会跟着位移，遮住末字。
- **修复**　可见歌词和同句译文按时间轴、各自字宽推进，固定外框裁剪。桌面卡片复用进度时钟，减少动画时分段阅读，唱机保留可读的双行。全屏覆盖的任务栏继续挂起，另一屏上播放中的歌词复用低频进度更新，装饰动效保持关闭。
- **回归锚点**　FixedWidthLyricLayoutTests.Bug529_* 覆盖双语、暂停定位、缩放、句尾裁剪、减少动画、跨屏和息屏。隔离桌面 192 DPI 以合成播放时间轴核验灵动岛、六种卡片及模拟游戏状态的任务栏，未在真实双屏游戏中验收。

### BUG-530｜网易云多个用户停在 Loading、同一张错误封面及零进度

- **版本 / 提交**　V2.0.10 后续 · P1，续 BUG-524
- **来源**　小红书和 B 站两名用户分别反馈网易云 3.1.45 在 Melos V2.0.10 显示相同的 Loading 和白色卡通小人沙发封面，其中一例 Windows 媒体卡片已更新。
- **涉及文件**　NetEaseMediaProvider.cs、NetEaseTransport.cs、MediaSessionService.Metadata.cs、MediaSessionService.cs、MediaSessionCatalog.cs、MediaSnapshotBuilder.cs。
- **根因**　V2.0.10 会用占位标题补全封面。复用产品的在线查询分别传空歌手和“网易云音乐”，均命中同一张白色小人沙发图。BUG-524 仍有遗漏，来源菜单预读、切歌直接回读和迟到的时钟可能绕过恢复流程。多个同标识会话下，原来的会话也可能不再收到真实歌曲的变更。两台反馈机的原始会话顺序未取得。
- **修复**　仅对网易云处理空标题及没有有效署名和时长的加载占位。缓存待确认期间拒绝用新时钟把旧占位转成歌曲。菜单预读不占用选中后的重试次数，切歌回读走同一套判定。新会话或播放事件可触发恢复，只采纳同标识下唯一有效的在播会话，同步读取封面与时钟，跟踪它后续的切歌、播放与进度事件。关闭、换源、重连和退出时解除监听。
- **回归锚点**　NetEaseMediaProviderTests.Bug530_* 覆盖真歌保护、菜单预读、空读、过期响应、重试结束后恢复和多会话冲突。网易云 3.1.45.205680 隔离空白配置两次冷启动均读出正确静音曲和约 300 秒时长，时钟继续前进。两次均无网易云 SMTC 会话，多会话路径使用可控测试，待原机复测。

### BUG-531｜长按胶囊拉出唱片时专辑跳位、靠边落下裁切及副屏提示残留

- **版本 / 提交**　V2.0.10 后续 · P2，续 BUG-507、BUG-527
- **来源**　长按拖出手感与动画复审。先上拉再横甩容易失效，停手后副屏提示仍可见。短拉松手的逐帧检查发现机身底部会被窗口边界短暂裁掉。
- **涉及文件**　TaskbarWindow.CardPull.cs、CapsuleCardGesture.cs、TurntableGesture.cs、DesktopMusicCardWindow 的 Pull、Turntable、TurntableInput 与窗口定位逻辑。
- **根因**　胶囊和唱片分开计算尺寸、转角与位置，展开和落位使用不同动画时钟。横甩方向依赖从按下点开始的总位移，静止时未及时重新判断落点。
- **修复**　长按收拢时准备隐藏窗口，让圆形专辑把尺寸和转角交给唱片。按拖动距离控制唱片、唱臂、歌词与播控，回拖可逆。落位时按同一帧的可见区域调整位置。横甩依照最近一段移动，反向收手和停顿能解除甩动，屏顶保留小范围容差。普通点击、取消和拉回不写入卡片位置。
- **回归锚点**　TurntableGestureTests.Bug531_* 覆盖唱片展开范围、唱臂余量、不同缩放与负坐标落位、横甩反悔、停顿和屏顶抖动。隔离桌面以模拟指针驱动 WPF 窗口，检查短按、只长按、退回再拖出、靠边短拉、已有卡片取消和全屏恢复。跨屏方向由模拟屏幕测试覆盖。

### BUG-532｜Win10 收起卡片后再次点胶囊可能卡住

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　Win10 第二次打开卡片后无响应。缺少原机调用栈。
- **涉及文件**　TaskbarFullPanelWindow.xaml.cs、TaskbarWindow.xaml.cs。
- **根因**　窗口失活时会同步发起关闭，关闭动画停用时可能重入窗口激活。下次打开前，焦点窗口检查未必覆盖实际挂接的任务栏。
- **修复**　即时记录本次点击，异步复核卡片版本、焦点与可见性后收起。再次展开前在后台短测父窗口，只给瞬时忙碌一次有限重试。丢弃过期请求。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug532_* 用两个线程的隐藏窗口覆盖再次点击、父窗阻塞和过期回复。Win10 现场仍待复测。

### BUG-533｜任务栏胶囊原生可见性和实际裁剪区域失配后未恢复

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　胶囊间歇性消失，操作任务栏后又出现。
- **涉及文件**　TaskbarWindow.xaml.cs。
- **根因**　WPF 的可见状态可能与系统子窗口实际状态不同。全屏时节省重排的提前返回还会跳过区域检查。
- **修复**　在原慢速定位检查中先核对原生区域和可见位。确认父窗仍可响应、位置安全、区域有效且允许显示，再无激活恢复。自动隐藏和主动停用继续生效。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug533_* 覆盖隐藏子窗恢复、退役父窗及全屏省电路径。原机触发条件未确认。

### BUG-534｜酷狗底栏整秒读数使歌词在换句时回跳

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　酷狗播放中偶发短暂退回前一句、歌词跟拍滞后。
- **涉及文件**　KugouClientControls.cs、MediaSessionService.PlaybackMode.cs。
- **根因**　底栏只返回整秒，每次采样直接替换已插值的进度，损失同一秒内的小数。
- **修复**　同曲新样本仍在同一个显示秒内时保留合理的小数进度。暂停不推进，乱序样本丢弃，换曲、真实跳转及百分比回退采用对应读数。未改动校准保存范围。
- **回归锚点**　KugouClockContentionTests.Bug534_* 覆盖连续采样、倍速、暂停、回拖和切换时钟。待噪声、实际音频延迟及同曲校准回退复测。

### BUG-535｜酷狗合唱曲只显示首位歌手且中文括号标题匹配不到歌词

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　《隐喻 (我在等你读懂我的隐喻)》有双歌手署名，系统仅报告一位。
- **涉及文件**　MediaSnapshot.cs、MediaSnapshotBuilder.cs、MediaSessionService.cs、KugouClientControls.cs、LyricsMatchPolicy.cs。
- **根因**　不完整的系统署名先参与歌词查询，缺专辑时无法判断中文括号是歌词摘句还是另一录音版本。
- **修复**　同版完整标题和署名核对后才从客户端补齐歌手，再结合时长查词。缺专辑时，仅在括号内长句包含原名、完整合唱署名一致且时长差小于 1.5 秒等条件成立时允许均衡匹配。
- **回归锚点**　LyricsRecordingSearchTests.Bug535_*、MediaSnapshotBuilderLyricsTests.Bug535_* 覆盖样本及录音冲突。客户端未提供完整署名时仍可能无法确认。

### BUG-536｜全屏上一首和下一首按钮跳到相邻歌词

- **版本 / 提交**　V2.0.10 后续 · P2
- **来源**　MusicBee 全屏点击下一首后只前进几秒。
- **涉及文件**　Assets/Focus/focus.html、viewer.js、interface-text.js、FocusLyricsWindow.cs。
- **根因**　全屏按钮调用歌词跳句，所有使用该界面的播放器都受影响。
- **修复**　按钮按当前曲目和播放器能力发送切歌命令。无歌词仍可切歌，试播不控制真实播放器。方向键保留按句跳转。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug536_*、focus-interface.test.mjs。实际页面配合模拟宿主检查按钮发出的命令，未验证真实 MusicBee。

### BUG-537｜MusicBee 本地 FLAC 内嵌歌词未进入本地读取流程

- **版本 / 提交**　V2.0.10 后续 · P2
- **来源**　带内嵌歌词的 FLAC 在 MusicBee 播放时未优先使用文件内歌词。
- **涉及文件**　MusicBeeCurrentFile.cs、MusicPlayer2LocalLyrics.cs、LyricsService.cs、MediaSnapshotBuilder.cs。
- **根因**　原读取入口只识别 MusicPlayer2，Windows 媒体会话没有提供可信的当前文件路径。
- **修复**　通过已有 MusicBee IPC 插件查询当前文件，限制为本地录音，核对文件标签及读取前后路径。失配、超时、无插件时回退原有查词流程。
- **回归锚点**　MusicBeeLocalLyricsTests.Bug537_* 覆盖三种 FLAC 注释、路径检查和共享数据格式。真实播放器与插件组合待验证。

### BUG-538｜Windows 媒体服务被禁用时连接页没有恢复提示

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　系统媒体服务启动类型被改为禁用，连接失败时界面仍只建议检查播放器。
- **涉及文件**　MediaSessionCatalog.cs、MediaSessionService.cs、ExtraFeaturesViewModel.cs、TaskbarFullPanelWindow.xaml.cs、三份语言资源。
- **根因**　连接失败只写日志，空会话列表在状态变化时不会触发刷新。
- **修复**　仅在连接失败时检查服务禁用错误或 NPSMSvc 启动类型。连接引导和媒体设置同步显示恢复手动启动、重启的说明，恢复后清除。正常空列表和无权限不会单独触发。
- **回归锚点**　SettingsPersistenceServiceTests.Bug538_*、ConnectionFeedbackTests.Bug538_* 覆盖禁用错误、恢复、空列表与普通引导。使用模拟状态，不修改系统服务。

### BUG-539｜桌面网易云的应用音量可能选中浏览器

- **版本 / 提交**　V2.0.10 后续 · P2
- **来源**　反馈网易云 3.1.32 桌面版调音量无效，Edge 可用。
- **涉及文件**　MediaSourceProcessResolver.cs。
- **根因**　桌面来源与网页来源共用浏览器候选，活动音频或历史选择会使浏览器胜出。
- **修复**　已识别的桌面 cloudmusic 来源只匹配同名进程，忽略误记的浏览器。网页仍走原浏览器路径。
- **回归锚点**　MediaSourceCompatibilityTests.Bug539_* 修复前复现错误匹配，修复后覆盖进程名、完整路径、历史映射与网页版。具体 3.1.32 现场仍需复测。

### BUG-540｜任务栏移动后区域无效会持续快速检查

- **版本 / 提交**　V2.0.10 后续 · P2
- **来源**　复核持续占用反馈时发现可达路径，尚无 Win11 26H2 长时现场证据。
- **涉及文件**　TaskbarMotionPolicy.cs、TaskbarWindow.xaml.cs。
- **根因**　任务栏返回空矩形时稳定判断提前退出，50 毫秒计时器未停止。
- **修复**　区域无效时停止快查并清空稳定计数，保留原慢速采样和窗口事件恢复，恢复后仍需两次定时采样确认。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug540_* 用实际计时器和模拟矩形序列检查停止、同矩形恢复和稳定条件。

### BUG-541｜全屏标题较短时歌手名仍被过早截断

- **版本 / 提交**　V2.0.10 后续 · P2
- **来源**　预览两字歌名时，短歌手名仍显示省略号。
- **涉及文件**　Assets/Focus/stage.css。
- **根因**　歌手显示宽度上限按标题自适应宽度计算，短标题反而压缩了歌手。
- **修复**　让标题行按可用视口宽度居中，歌手上限按整行宽度计算。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug541_*，检查 192 DPI、窄屏、长标题与中英文显示。

### BUG-542｜将单曲校准设为播放器默认值时短暂重复叠加

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　酷狗实机测试中，提前 0.6 秒设为默认时，歌词快照先报 1.2 秒、再报 0.6 秒，两次通知相隔约 1 毫秒。
- **涉及文件**　LyricTimingPolicy.cs、SettingsManager.cs。
- **根因**　保存播放器默认值与移除单曲增量分别触发同步刷新，第一次刷新仍叠加旧增量。清除默认及其抵消量也有相同问题。
- **修复**　两项数据都写好后才按原属性名通知订阅者，清除默认时保留独立的单曲偏移。
- **回归锚点**　LyricTimingDeltaTests.Bug542_*。验证保存、清除及保留非抵消偏移。此问题只解释瞬时错误，尚无证据表明同曲校准值会自行丢失。

### BUG-543｜酷狗打开歌曲详情页后无系统媒体会话时无法识别

- **版本 / 提交**　V2.0.10 后续 · P1
- **来源**　Windows 酷狗 20.1.61.28014 在歌曲详情页持续播放本地测试轨，修复前两次独立检测共 47 秒均未发布曲目信息。
- **涉及文件**　KugouClientControls.Discovery.cs。
- **根因**　歌曲详情页将曲目移至上方，底栏有时钟和播放键但没有歌名，原条件要求底栏重复出现曲名。
- **修复**　仅在明确展开详情、标题含歌手、底栏具有唯一有效时钟且无冲突文本时接受该布局。保留窗口归属、前后标题校验和播放按钮要求。
- **回归锚点**　KugouClientControlsTests.Bug543_*。在同一窗口验证完整合唱署名、时长、歌词、暂停、继续、回拖和换曲。使用静音测试轨，未验证人声同步。

### BUG-544｜长按胶囊起手闪出第二张封面，收缩时圆形专辑变扁

- **版本 / 提交**　V2.0.10 后续 · 交互
- **来源**　逐帧回放按住歌名进入拖出状态，出现先在鼠标下闪出小胶囊再退回封面位置的画面。
- **涉及文件**　TaskbarWindow.CardPull.cs、TaskBarMediaControl.xaml、CapsuleCardGesture.cs。
- **根因**　按压的横纵缩放不同。动画时钟首帧前使用了收拢终点作为初值，原封面还随整条胶囊淡出。松手时又将未释放的缩放计入了回位坐标。
- **修复**　按下后等比轻收，原封面加速旋转。接手时直接使用当前边界、圆心和角度，同帧隐藏原封面。松手以未缩放的布局位置为终点，旋转减速归位。短按及拖动阈值不变。
- **回归锚点**　CapsuleCardGestureTests.Bug544_*；隔离桌面检查交接帧、长按立即松开、收缩中松开、收拢后松开和往返拖动。

### BUG-545｜长按收缩时内容过早消失，快速拖出与松手时卡片突然放大

- **版本 / 提交**　V2.0.10 后续 · 交互
- **来源**　日用版反馈收缩观感和展开流畅度不足。隔离桌面复现快速上拖、反向拖回、短拖落地时的跳帧与底部裁切。
- **涉及文件**　TaskbarWindow.CardPull.cs、CapsuleCardGesture.cs、MainWindow.xaml.cs、DesktopMusicCardWindow.xaml.cs、DesktopMusicCardWindow.Pull.cs、DesktopMusicCardWindow.Turntable.cs。
- **根因**　内容淡出早于外壳收拢。首次构造桌面卡片阻塞收拢末段。展开直接采用最新一次指针采样的距离。提前松手还会将剩余上提位移叠加到已贴边的卡片上。桌上已有唱片机时，拖出错误地沿用全尺寸首帧。
- **修复**　两端错时收拢，文字与按钮沿边缘渐隐，封面沿左侧圆角移动。播放时在空闲阶段一次性准备卡片控件，沿用闲置回收。指针位置即时更新，展开按渲染帧跟随，松手从当前进度和速度继续，移动范围受窗口边界约束。再次拖出时复用窗口，首帧仍继承胶囊的封面大小和转角，原位置只用于取消恢复。
- **回归锚点**　TurntableGestureTests.Bug545_*。隔离桌面检查三种时机取消、往返拖动同窗复用、已开卡片重新拖出首帧、四角短拖落地和全屏返回。

### BUG-546｜唱机缩放读数遮住歌词与唱臂，卡片形态面板分组不一致

- **版本 / 提交**　V2.0.10 后续 · 桌面卡片
- **来源**　日用版卡片形态和唱机缩放 100% 截图。
- **涉及文件**　DesktopMusicCardWindow.xaml、DesktopMusicCardWindow.Styles.cs、DesktopCardResizeStageWindow.cs、DesktopMusicCardWindow.Turntable*.cs、TurntablePickup.cs、CardLayoutGlyph.cs。
- **根因**　实时缩放预览和实际卡片均沿用了竖版封面的提示位置。形态预览分成大小不一的按钮，说明文字有不同的宽度限制。
- **修复**　唱机预览和落位使用同一左上坐标，仅显示百分比。统一六个预览，说明随选项变化。移除底部固定工具条，通过唱片播放和切歌，唱臂和盘面均可调进度。金属反光跟随专辑色。
- **回归锚点**　DesktopCardAvailabilityTests.Bug546_*。隔离桌面检查 72%、100%、165% 的预览与落位、唱臂经过右侧切歌区域、中英文面板和近景。

### BUG-547｜灵动岛遗漏媒体字号，竖向任务栏放大后退回纯封面

- **版本 / 提交**　V2.0.10 后续 · 字号与设置
- **来源**　300% 下竖向任务栏双语歌词消失。
- **涉及文件**　TaskBarMediaControl.xaml.cs、TaskBarMediaControl.Typography.cs、DynamicIslandWindow.xaml.cs、MainWindow.xaml.cs、SettingsAppearanceResources.xaml、FullPanelPreferencesWindow.xaml、GradFlowColorPicker.cs。
- **根因**　灵动岛使用固定字号系数。竖向任务栏测量时未给双行歌词限制换行高度。
- **修复**　按当前形态和行数从原始字号重新适配。竖栏限制长歌词换行高度。设置滑杆使用圆角连续填充，保留拖动热区，RGB 渐变编辑器保留采样点。
- **回归锚点**　IslandLyricsDisplayTests.Bug547_*、SettingsKeyboardRouteTests.Bug547_*。隔离桌面覆盖任务栏与灵动岛横竖布局、歌名、单行、双行、80% 到 300% 再恢复。

### BUG-548｜胶囊长按起手延迟，提前上提时唱片跳到指针

- **版本 / 提交**　V2.0.10 后续 · 任务栏长按拖出
- **来源**　按压、收拢和拖出之间有停顿。175% 缩放隔离桌面模拟，长按成立 35 毫秒后上提，原有两个窗口交接时圆心坐标差约 138 DIP。
- **涉及文件**　TaskbarWindow.CardPull.cs、TaskBarMediaControl.Animation.cs、CapsuleCardGesture.cs、DesktopMusicCardWindow.Pull.cs、DesktopMusicCardWindow.Turntable.cs、MainWindow.xaml.cs。
- **根因**　按下后先等 110 毫秒，收拢等到长按成立才开始。专辑转速与原有旋转叠加。卡片从指针位置显示，内部平移有距离上限，首帧可能没有补偿。预加载取消后无法再排队。
- **修复**　按下立即压缩，158 毫秒后开始可撤销的收拢，保留 350 毫秒鼠标捕获门槛。按播放转速加速和滑回。长按确认后准备被动窗口，按实际盘心和目标屏幕缩放放置首帧，跟随指针消化剩余位移，恢复关闭后的空闲预加载。
- **回归锚点**　CapsuleCardGestureTests.Bug548_*、TurntableGestureTests.Bug548_*。隔离桌面覆盖短按与中途松手、提前上提、退回再拉、边缘落位与取消清理。

### BUG-549｜从黑胶拉出卡片时，中段突然撑开，盘心离开指针

- **版本 / 提交**　V2.0.10 后续 · 唱机卡片展开
- **来源**　用户反馈唱片到卡片衔接缺乏跟手感。隔离桌面默认大小上拉 76 到 96 个逻辑像素，卡片宽度由 210 跳到 320，继续拉到 156 时盘心比指针高出 32。
- **涉及文件**　CapsuleCardGesture.cs、DesktopMusicCardWindow.Pull.cs、DesktopMusicCardWindow.Turntable.cs。
- **根因**　盘面放大、机身横向展开和底部留白同时加速，提前触碰工作区边界并推动窗口偏移。反向移动时展开速度仍有残留。
- **修复**　按卡片缩放和拉动距离分配行程，盘面先长，机身接力。左右圆角分别贴合盘面和唱臂，刻纹跟着盘沿扩大。按可用宽度从当前歌词向外依次显示上下两组歌词。反向拉动时消除反向惯性。
- **回归锚点**　TurntableGestureTests.Bug549_*、Bug531_ReversePull*。逐像素检查卡片宽度、盘心位置、各阶段边界及反向拉动。

### BUG-550｜桌面唱机的歌词和曲目信息争抢空间，悬停后艺人消失

- **版本 / 提交**　V2.0.10 后续 · 桌面唱机
- **来源**　长按胶囊拖出唱机后的整卡体验反馈。
- **涉及文件**　DesktopMusicCardWindow.Turntable.cs、DesktopMusicCardWindow.TurntableFinish.cs、DesktopCardLayoutPolicy.cs、CapsuleCardGesture.cs。
- **根因**　旧布局把标题与操作反馈放在唱片下方的固定区域，进度会替换艺人信息。歌词和曲目信息分散，默认字体没有跟随播放器。盘心上移还给下方留下了明显空白。
- **修复**　盘心垂直居中，盘座、唱臂底座和金属表面共用专辑色。歌名、艺人和五行歌词沿同一左边缘排列，长标题按实测高度让出空间，时间与操作反馈独立显示在盘下。拖出时从唱臂一侧依次展现当前句、上下句和曲目信息。
- **回归锚点**　TurntableGestureTests.Bug550_*、Bug527_CaptionAndTransport*、Bug549_*、DesktopCardAvailabilityTests.Bug546_*。另核对双行歌词、长歌名、多位艺人、无歌词、浅色和盘心近景。

### BUG-551｜唱机盘心与当前句错位，长歌名或前奏结束时文字跳动

- **版本 / 提交**　V2.0.10 后续 · 桌面唱机
- **来源**　用户反馈唱机、歌词、曲目信息缺少一体感。复查长标题、前奏和双行歌词交替的渲染帧。
- **涉及文件**　DesktopMusicCardWindow.Turntable.cs、DesktopMusicCardWindow.TurntableFinish.cs、DesktopCardLayoutPolicy.cs。
- **根因**　歌词纵坐标受标题高度影响，前奏沿用无歌词布局，逐行直接替换。预览和主句分别排字还会在交接时改变断行位置。
- **修复**　当前句对齐盘心，曲目署名沿盘座下方延展，操作反馈放在上方。已有同步歌词时前奏弱显第一句。正常相邻换句复用唱盘原有帧回调，保持双行断句，跳转、减弱动效及切歌直接定位。盘面反光与底座沿用同一张专辑的取色。
- **回归锚点**　TurntableGestureTests.Bug551_*、Bug550_*、Bug527_CaptionAndTransport*。按 101 个换句位置核对行距，另查长标题与多歌手、前奏、近景及反拉。

### BUG-552｜桌面唱机常驻机构压过封面，盘心经过人像且封面一直倒转

- **版本 / 提交**　V2.0.10 后续 · 桌面唱机
- **来源**　用户反馈唱机与歌词不协调，确认尝试让专辑封面作为静置主体，接近唱片时再呈现机械细节。
- **涉及文件**　CapsuleCardGesture.cs、DesktopMusicCardWindow.Turntable.cs、DesktopMusicCardWindow.TurntableInput.cs。
- **根因**　原有拉出动作同时决定唱臂和盘面，落地后始终使用旋转的小唱标，机身覆盖了歌词卡本来的专辑色。直接把唱标放大又会与内圈唱针重叠。
- **修复**　封面跟随胶囊原角度打开后回正，底色透出原有专辑配色。鼠标进入盘面后先让出音轨再落针，退出时沿原路径收回。落地抑制原地鼠标消息，隐去的机械部件不参与命中判定。无图时压出中心孔，独立近景保留完整唱机。
- **回归锚点**　TurntableGestureTests.Bug552_*、Bug531_ReversePull*、DesktopCardAvailabilityTests.Bug546_*。另查快速反向、暂停和无图、拖出与近景。

### BUG-553｜点击任务栏胶囊时卡片与任务栏可能同时无响应

- **版本 / 提交**　V2.0.10 后续 · P0 待现场验证
- **来源**　B 站用户反馈只有 30 帧档点击后能正常使用，其他档卡片及任务栏均无法交互。评论位于 Win10 报告下，反馈者的系统版本未确认。
- **涉及文件**　MainWindow.xaml.cs、TaskbarWindow.xaml.cs、TaskbarWindow.CardPull.cs、TaskbarFullPanelWindow.Anchor.cs、TaskbarFullPanelWindow.xaml.cs、UiFreezeWatchdog.cs。
- **根因**　检查任务栏后构造卡片可耗时数百毫秒，超过父窗口回执 120 毫秒的有效期。高档位还在窗口显示和激活期间对透明表面同时做缩放与动态裁剪。另有日用版预览在按下事件中同步关闭的重入风险。已测到输入等待，未复现反馈机持续卡死，尚无其线程栈。
- **修复**　从任务栏点击时在构造后及激活前异步复核宿主，切走或被新请求取代时放弃旧操作。使用固定尺寸淡入淡出，首帧之后再尝试激活，保留正常播放帧率。延后销毁预览及动画结束后的窗口。无响应日志区分当前操作与最近一次首帧进度。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug553_*、Bug532_*。隔离桌面测试覆盖忙碌的模拟父窗口、过期焦点、重复打开与收起反转。模拟首帧阻塞时确认日志记录 Panel.FirstFrame。真实 Explorer 与反馈机仍待验证。

### BUG-554｜旧版覆盖升级后遗留已停用的 Mica 原生库

- **版本 / 提交**　V2.0.11 本机候选 · 覆盖升级
- **来源**　日用目录实查多出 MicaWPFRuntimeComponent.dll，与本地 V1.4、V1.4.1、V1.4.2 便携包内文件的 SHA-256 完全一致。新包不含该文件，本机未观察到进程加载它。
- **涉及文件**　tools/relaunch-app.ps1、installer/AFMediaBar.iss、tests/relaunch-app.tests.ps1、DeliveryBoundaryTests.cs。
- **根因**　发布检查会拒绝多余 DLL，但旧目录覆盖安装只写入当前文件，已停用组件继续留在原处。
- **修复**　只对旧版同名同摘要文件操作。日用替换时先移入事务备份，启动失败时一起恢复。安装向导仅在成功结束时尝试清理。其他摘要和无关 DLL 保留。
- **回归锚点**　DeliveryBoundaryTests.Bug554_*、relaunch-app.tests.ps1 的 retired-runtime、unrelated-runtime、executable、launch、early-exit。定向测试修复前仅 retired-runtime 失败。

### BUG-555｜从胶囊进入专注后，退出时桌面又出现悬浮胶囊

- **版本 / 提交**　V2.0.11 本机候选
- **来源**　日用验收要求从胶囊进入专注后，退出只保留任务栏原位。旧逻辑由源码确认。
- **涉及文件**　GameCapsuleWindow.cs、GameCapsuleWindow.Motion.cs、GameCapsuleWindow.Pickup.cs、TaskbarWindow.GameCapsule.cs。
- **根因**　专注接手后，原悬浮胶囊仍订阅窗口状态变化。全屏关闭后，SyncFocus 将透明度重新设为 1。
- **修复**　新建专注、复用已有窗口和无动画直达共用同一条规则，移交后关闭这次手势创建的悬浮窗，解除订阅并清空所属任务栏引用。普通桌面落点和无效目标保留原有行为。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug555_*、CapsuleFlightTests.FirstBeatMovesOneRoundAlbumToTheGripBeforeOpening。隔离 Windows 桌面使用模拟任务栏与真实专注窗口验证主副屏交接、退出与重复打开。

### BUG-556｜任务栏响应探测通过后，第二次打开卡片仍可能同步等待焦点交接

- **版本 / 提交**　V2.0.11 本机候选 · P0 待 Win10 现场验证
- **来源**　BUG-532 的 Win10 第二次点开报告、BUG-553 的 30 帧与其他档差异。两台电脑的系统和线程栈没有全部确认。
- **涉及文件**　TaskbarFullPanelWindow.xaml.cs、TaskbarFullPanelWindow.Anchor.cs、TaskbarFullPanelWindow.Visuals.cs、TaskbarFullPanelWindow.LyricMotion.cs、TaskbarFullPanelWindow.MusicLight.cs、TaskbarFullPanelWindow.Melody.cs、MainWindow.xaml.cs。
- **根因**　外部窗口和胶囊共享输入队列时，WM_NULL 响应正常仍可能在 Activate 的 WM_ACTIVATE 交接中同步等待。在 Win11 隔离桌面用独立进程模拟宿主，注入 620 毫秒延迟，修前 60 帧第二次打开测得 626.9 毫秒输入等待。未复现原机持续无响应，模拟延迟也可影响 30 帧。
- **修复**　最后一次探测后重新读取共享焦点，有外部所有者或探测失效时保留原焦点。卡片激活前沿用全局点外收起与前台切换检测，胶囊命中使用实时物理边界。先完成首帧和输入处理，再启动持续渲染和诊断，关闭时停止回调，反向打开时恢复。全局帧率不变。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug553_AResponsiveTrayDoesNotAuthorizeSynchronousFocusTransfer、Bug553_PassivePanelDismissalIsArmedUntilRealActivation，另用隔离进程测试冷启动、反复展开和关闭、快速反向、点外收起与多档播放。Win10 原机需要单独验收。

### BUG-557｜任务栏左侧空间紧张时拖出的胶囊也过小

- **版本 / 提交**　V2.0.11
- **来源**　日用版反馈，左下角任务栏胶囊被挤窄后，拖出仍难以阅读。
- **涉及文件**　GameCapsuleWindow、GameCapsuleGesture、ExperienceSettings、SurfaceResetPlan。
- **根因**　悬浮窗口沿用任务栏实际宽度，脱离任务栏后仍受挤压，且没有独立缩放入口。
- **修复**　手动拖出时用独立宽度等比展开，默认 384，拖动左右端调整，双击边缘复原。按显示器工作区临时限制大小，不改写偏好。游戏自动显示仍穿透鼠标。
- **回归锚点**　CapsuleFlightTests.Bug557_* 覆盖默认、保存、工作区与缩放锚点。另在隔离桌面检查中英文、播放按钮命中及取消。

### BUG-558｜Win10 再次点开卡片时，任务栏可能跟随 Melos 一起失去响应

- **版本 / 提交**　基于 V2.0.11 的 Win10 验证包，P0，待原机复测。
- **来源**　延续 BUG-532、553、556。Win10 用户反馈 V2.0.10 首次打开正常，收起后第二次卡住。另一位用户报告仅 30 帧可用，其他档位卡住时任务栏也无法点击，后者系统版本未确认。
- **涉及文件**　ITaskbarDockService.cs、TaskbarDockService.cs、TaskbarWindow.xaml.cs、TaskbarWindow.NativePlacement.cs、TaskbarFullPanelWindow.xaml.cs、TaskbarFullPanelWindow.Preferences.cs、TaskbarDockRequestTests.cs。
- **根因**　已确认一种连带阻塞条件。跨进程父子窗口共享输入队列，任务栏试图取回子窗口持有的焦点时会等待对方。Win11 隔离桌面运行双进程探针，给应用线程注入 650 ms 停顿，旧挂接实测对侧 SetFocus 用时 656 ms，独立窗口在计时精度内为 0 ms。没有复现反馈机的永久卡死，最初停顿的触发点尚未确诊。
- **修复**　Win10 各屏胶囊使用本进程独立、不激活的工具窗口，保留任务栏响应探测和空输入区保护，按实际客户区与窗口层级对齐。原生显隐与自动隐藏走同一套恢复流程，任务栏更换时旧区域失效。展开卡片不主动转移焦点，首帧后继续使用轻量动效。保留全局帧率和 Win11 原停靠路径。
- **回归锚点**　TaskbarDockRequestTests.Bug558_* 覆盖版本分流、窗口归属、输入区、句柄失效、重入回滚和隐藏后恢复。另在 Win11 隔离桌面用模拟任务栏运行 WPF 卡片 30/60/120/240 帧开合，检查 175% 主屏、负坐标 100% 副屏及恢复后的窗口命中。上线前仍需 Win10 现场复测第二次打开与任务栏响应。

### BUG-559｜静置后再次打开卡片卡住、任务栏可能受牵连

- **版本 / 提交**　V2.0.11 后续本地测试版，P0，接 BUG-558。
- **来源**　V2.0.11 用户反馈 60 帧立即打开正常，静置后仍可能卡住，30 帧正常。此人系统版本待确认。另有 Win10 再开卡住与 Win11 任务栏冻结报告，分别跟踪。
- **涉及文件**　MemoryPruneCoordinator.cs、MemoryTrimPolicy.cs、MainWindow.xaml.cs、TaskbarFullPanelWindow.xaml.cs、UiFreezeWatchdog.cs。
- **根因**　确认收起浮层 15 秒后，即使音乐在播也会强制压缩并交还工作集。它独立于需要用户和媒体均空闲的 Idle 档。隔离测试可见工作集陡降，未复现原机永久卡死，不能将内存回收或帧率定为唯一原因。
- **修复**　保留缓存清理、正常节流和温和回收，播放中跳过启动后的深度回收。任务栏点击展开及收起中反向打开不主动转移焦点，卡片内部点击仍可激活。无响应日志附加档位、回收级别及重新开始渲染的阶段。Win11 仍沿用原挂接方式。
- **回归锚点**　PerformanceAndStabilityRemediationTests.Bug559、TaskbarDeadlockAndAutoHideTests.Bug559。模拟宿主和真实 WPF 卡片四档开合、首次等待 15 秒后触发回收，反馈机长时间静置仍待验。

### BUG-560｜QQ 音乐拖动进度未确认、隐藏且最小化的窗口恢复不完整

- **版本 / 提交**　V2.0.11 后续本地测试版，P0，跳转未闭环。
- **来源**　胶囊和展开卡片均有报告。最新客户端版本号和另一个 22.93 案例的 Melos 版本需分别核实。
- **涉及文件**　QQMusicProgress.cs、QQMusicFooterReader.cs、BackgroundPlayerWindow.cs。
- **根因**　预热中的单次跨进程调用超过 24 毫秒时，快速松手会过早失败。原查找只接受一种容器和截断到整数的总时长。另在 22.92 暂停、隐藏并最小化时，实测定位正确且按下和抬起均送达，底栏及系统进度仍保持原值，原因未明。仅隐藏还会丢掉原最小化标记。
- **修复**　等待已取消预热的当前调用结束，上限 250 毫秒，不并发扫描。兼容显式滑块和时钟取整差异，仍要求同进程、同曲、唯一底栏及真实方向位移。恢复原有最小化和隐藏状态，记录客户端版本、窗口状态和点击前时钟。失败仍显示未确认。
- **回归锚点**　QQMusicFooterReaderTests.Bug560、Bug526 及 QQMusicSeekConfirmationTests。实机恢复窗口状态已核对。未在 22.93 完成真实跳转。

### BUG-561｜网易云前台切歌可能再次启动客户端并触发插件冲突

- **版本 / 提交**　V2.0.11 后续本地测试版，P1。
- **来源**　BetterNCM 环境反馈 Shift 加滚轮切歌报多实例和拒绝访问，桌面卡片控制无响应。
- **涉及文件**　NetEaseTransport.cs。
- **根因**　系统会话及现有按钮不可用时，前台播放控制会启动另一个客户端转发命令。确认代码路径可达，未在插件原机复现。
- **修复**　移除播放、暂停、上一首和下一首的协议启动路径。系统会话查询失败时仍可查找现有窗口，兼容只有子图标带名称的按钮。已接收的切歌不重复提交。进度跳转为单独路径，仍可能调用协议。
- **回归锚点**　NetEaseTransportTests.Bug561，覆盖普通播放控制不得创建进程、图标识别和幂等暂停。待插件用户复测。

### BUG-562｜Spotify 暂停与切歌可能同时失效

- **版本 / 提交**　V2.0.11 后续本地测试版，P1。
- **来源**　用户反馈两个入口无响应，重启可恢复。未确认使用本机系统会话还是已连接的 Spotify 设备。
- **涉及文件**　SpotifyTransport.cs、NativeMediaTransport.cs、MediaSessionService.cs。
- **根因**　系统会话发现和切歌前后的元数据读取没有等待上限，可能占住命令队列。已连接设备的首次只读请求返回 401 时，原流程会放弃当前操作。后者已模拟，现场触发条件待核。
- **修复**　限制只读等待，会话失效时刷新来源。只读预检收到 401 后允许一次刷新并复核设备、曲目和选择。不因写入超时重发。
- **回归锚点**　SpotifyTransportTests.Bug562，覆盖暂停、切歌、设备变化和连续 401。另保留写入失败不重复切歌的回归。

### BUG-563｜副屏负坐标丢失，桌面卡片临时回到主屏后未归位

- **版本 / 提交**　V2.0.11 后续本地测试版，P1。
- **来源**　用户反馈副屏位置丢失，具体窗口和壁纸软件影响未确认。
- **涉及文件**　SettingsManager.cs、DesktopMusicCardWindow.xaml.cs、DesktopMusicCardWindow.Pull.cs、DesktopCardPlacementPolicy.cs。
- **根因**　灵动岛归一化会清除合法负坐标。手动桌面卡片在副屏缺席时可能将避让位置写回，显示器恢复时只检查当前窗口是否可见。
- **修复**　保留成对且有限的坐标。手动卡片暂时移回主屏时保留原设置，屏幕恢复后重新定位，用户重新拖动时接受新位置。全屏自动副屏会话保留选角行为。
- **回归锚点**　SettingsPersistenceServiceTests.Bug563、DesktopCardPlacementPolicyTests.Bug563。隔离桌面在主屏 175%、左副屏 100% 下模拟显示变化，未物理拔插屏幕。

### BUG-564｜QQ 音乐引导仍指向热键

- **版本 / 提交**　V2.0.11 后续本地测试版，P2。
- **来源**　用户提供新版设置路径，另核对 [Lyricify 文档](https://docs.lyricify.app/lyricify-lite/app-faq/qq-music/)。
- **涉及文件**　StringsZhHans.cs、StringsZhHant.cs、StringsEn.cs、README.md、README.en-US.md。
- **根因**　旧路径和开关名称与现有说明不一致。未打开 22.93 设置页核验。
- **修复**　引导改为常规设置下的通知及「显示系统媒体传输控件（SMTC）」。
- **回归锚点**　ConnectionFeedbackTests.Bug564、Bug400 核对三语路径与重新检测按钮。

### BUG-565｜运行约三小时后整机重启，待归因

- **版本 / 提交**　报告版本未知，P0 现场排查。
- **来源**　单台电脑自述启动后出现整机重启，暂无停止代码、驱动记录或资源曲线。
- **12 月 19 日补充**　据反馈摘要，Win11 23H2、RTX 5060、驱动 32.0.16.1088，黑屏、声音中断后整机重启。12 月 18 日 19:25:53 写入的 6008 指向 19:24:35 异常关机。可靠性历史在 19:25、22:31 各有一条异常关闭，第二次实际发生时刻待核实。此前 18 天未见关键事件，当天 18:53 另有更新失败警告。对方自查未找到 41、1001、4101、nvlddmkm、WHEA 或小型转储。未独立读取原机日志，缺记录不能排除相关故障。
- **版本边界**　[公开版 V2.0.11](https://github.com/Yourkaikai/Melos/releases/tag/V2.0.11) 于北京时间 21:46:28 发布。若时区和时钟一致，首次早于公开发布，第二次仅能确定记录时间更晚。两次事发时的程序版本、运行状态均待核实。任务栏停靠路径使用 SetParent，未发现向 Explorer 注入 DLL 的实现。不能据此确认或排除图形合成、驱动、硬件或应用参与。
- **涉及文件**　tools/read-restart-evidence.ps1。
- **根因**　未确定。应用、安装与工具代码检查未发现直接请求整机重启的调用。不能排除资源压力或系统故障，也不能据此判定驱动、硬件或应用为原因。
- **修复**　仅提供只读诊断工具，查看已有系统事件的时间、类别和停止代码。无需复现，未改系统设置。事件 41 本身不足以定因，见[微软说明](https://learn.microsoft.com/en-us/windows/client-management/troubleshoot-event-id-41-restart)。
- **回归锚点**　HistoricalBugRegressionTests.Bug565 及本地模拟事件检查，覆盖无停止代码、非零停止代码、主动重启来源和不输出原始消息。待反馈机结果。

### BUG-566｜Apple Music 切歌后仍显示相邻曲目的封面

- **版本 / 提交**　V2.0.11，[Issue #25](https://github.com/Yourkaikai/Melos/issues/25)，本地 test.3。
- **来源**　Windows 11 上 Apple Music 1.7.3.57 手动及自动切歌时偶发，切回上一首也可能错位。
- **涉及文件**　MediaSessionService.Metadata.cs、MediaSessionService.cs、ArtworkRecoveryTests.cs。
- **根因**　当 B 的标题先带着 A 的图片发布，随后仅更新图片时，旧逻辑因 B 的标题、歌手和专辑未变且已有图，跳过第二次读取。该顺序已在旧判定中重现，尚未取得反馈机事件序列。
- **修复**　Apple Music 的媒体属性更新允许单独换图。曲目或歌手改变后合并连续操作，约 1.2 秒后再核对一次。沿用原会话与读取序号，过期、退出、息屏或曲目不匹配的回读不能改写缓存。普通时间轴更新不启动核对。
- **回归锚点**　ArtworkRecoveryTests.Bug566 覆盖 A → B → A、补发封面、同图、空图、过期及并发回读和 3,600 次进度更新。真实播放器的快速连切和自动切歌仍需回测。

### BUG-567｜构建和发布工作流触发 Node.js 20 弃用警告

- **版本 / 提交**　V2.0.11 发布和主分支构建，工作流维护。
- **来源**　GitHub Actions 的运行注释。构建和发布均成功。
- **涉及文件**　.github/workflows/build.yml、.github/workflows/release.yml、tests/release-consistency.test.mjs。
- **根因**　原 checkout、setup-dotnet 和 github-script 声明使用已弃用的 Node.js 20，运行器自动改用 Node.js 24。
- **修复**　六处引用改为支持 Node.js 24 的发行版，按完整提交固定，保留版本注释。触发器、权限、令牌、构建和发布步骤不变。GitHub 托管 Pages 的 upload-artifact 不在这两份工作流中。
- **回归锚点**　release-consistency.test.mjs 的 BUG-567 检查工作流版本。另通过上游 action.yml 核对提交、运行时和输入，模拟已发布、草稿、404 和服务异常。线上结果以推送后的新运行记录为准。

### BUG-568｜QQ 音乐 22.93 首次查找进度条超时，胶囊和大卡片没有发出点击

- **版本 / 提交**　V2.0.11 用户反馈，接续 BUG-526、560，测试版修复。
- **来源**　胶囊与大卡片反馈。本机 22.93 在窗口展开时实测，手动点击可跳转，冷查找用时 842 ms，另一次真实请求约 500 ms 超时，点击前退出。
- **涉及文件**　QQMusicProgress.cs、QQMusicFooterReaderTests.cs、HistoricalBugRegressionTests.cs。
- **根因**　主动跳转与悬停共用 500 ms 查找上限。点击后可选的原生时钟读取超时也会中断后续系统时钟确认。
- **修复**　主动跳转在同一份 1.5 秒预算内等待旧读取退出、等待布局和查找滑块。悬停和可选时钟仍各限 500 ms。可选时钟超时后只继续系统确认。保留单次遍历、同进程与同曲校验、方向验证及界面 4 秒上限。
- **回归锚点**　Bug568 冷读取及预算分离，Bug526 阻塞与过期隔离。22.93 最小化时实测正向、反向及返回开头，公共跳转服务回报 Verified。暂停后播放器可能继续走约一两秒。22.92 隐藏到托盘后收到消息却未移动的个案仍待单独复测。

### BUG-569｜普通闲置后重新打开卡片时请求延后，宿主重复定位

- **版本 / 提交**　V2.0.11 后续，接续 BUG-558、559，局部修复。
- **来源**　60 帧静置后点击无响应。独立桌面上的跨进程模拟任务栏能重现排队延迟，未重现永久冻结。
- **涉及文件**　MemoryPruneCoordinator.cs、TaskbarWindow.xaml.cs、PerformanceAndStabilityRemediationTests.cs。
- **根因**　点击原以 Background 排队。持续注入 650 ms 输入时，回调等了 652 ms，进入回调时仍在闲置节流档。普通闲置并未暂停宿主定位，恢复时仍会重新定位，可能早于 Explorer 响应检查。尚无证据认定这些延迟就是反馈机的卡死根因。
- **修复**　以 Normal 异步排队，保留鼠标消息返回、请求版本和宿主响应检查。仅从普通闲置档主动恢复，跳过此前未停过的宿主计时器与重定位。息屏、锁屏、睡眠保留原恢复流程。记录面板请求排队、恢复和宿主检查阶段。
- **回归锚点**　Bug569 验证恢复一次、不轮询媒体、无视过期请求及电源边界。60 帧实窗在 Win11 与模拟 Win10 独立窗口分支下验证再次打开、首帧、动画与退出。仍需真实任务栏冻结现场。

### BUG-570｜整机重启排查缺少资源记录的时间边界

- **版本 / 提交**　接续 BUG-565，仅增强只读诊断，整机重启未归因。
- **12 月 19 日补充**　两条异常记录分处正式版发布时间两侧，处理时分开指定故障本地时刻。6008 的写入时间可能已在重启之后。资源快照可能跨启动，当前安装版与事发时版本须分开。按 BUG-592 增补启动记录和驱动事件摘要。
- **来源**　约三小时后整机重启的单机反馈，未获得事发时的版本、停止代码与事件。
- **涉及文件**　tools/read-restart-evidence.ps1、HistoricalBugRegressionTests.cs。
- **根因**　事件摘要缺少现有日用版回收记录与进程资源信息。事后读取的显存不能说明事发时的显存用量。
- **修复**　限定读取日用版最近 5000 行中的剪枝数值，仅输出指定时间窗内首尾记录。不指定事发时刻时另显示当前进程的内存、句柄、线程和可用的 GPU 计数。无常驻采样或上传。
- **回归锚点**　Bug565、570 限制输出内容及时间边界。PowerShell 5.1、7 实机与合成事件测试覆盖历史时点、其他日志类别、敏感文本和缺失数据。重启原因仍需原机证据。

### BUG-571｜双显卡笔记本切换主屏后，自动档仍沿用启动时的显卡信息

- **版本 / 提交**　V2.0.11 后续，测试版优化。
- **来源**　排查笔记本在 60 帧下的负载差异。显示切换后的档位问题可模拟复现，尚无证据将原机冻结归因于显卡或 Windows。
- **涉及文件**　HardwareCapabilityProbe.cs、HardwarePerformanceTierPolicy.cs、DisplayRefreshRatePolicy.cs、HardwarePerformanceTierTests.cs。
- **根因**　电源变化会重新计算性能档位，但显卡及 WPF 渲染能力只在启动时读取。主屏输出从独显转到核显后，旧显存和着色器信息仍可能参与分档。主屏适配器只是性能估算依据，不能确认每个窗口实际使用的 GPU。
- **修复**　合并显示设置、WPF 渲染级别和插拔电源的连续通知，后台重新读取 DXGI，回到界面线程检查 WPF，再按最新电源和用户设置算档位。暂时读不到适配器时保留上次描述。自动均衡档使用电池时将背景光斑从 20 降至 15 帧，关闭仅为微光维持的采样，保留交互帧率、可见频谱和手动档位。
- **回归锚点**　HardwarePerformanceTierTests.Bug571 覆盖独显与核显来回切换、扩展坞暂时无适配器、软件回退、节电及手动档。隔离桌面模拟 15 次显示通知及插拔电源。实际双显卡切换、耗电量和反馈机卡死仍需验证。

### BUG-572｜Apple Music 延迟封面检查撞上正在进行的读取后丢失

- **版本 / 提交**　V2.0.11 后续，本地测试版。
- **来源**　复查 GitHub #25 的延迟缩略图路径。同一会话读冲突可在测试中复现，未在反馈机验证。
- **涉及文件**　MediaSessionService.cs、SupportDiagnostics.cs、ArtworkRecoveryTests.cs。
- **根因**　切歌后的单次检查先停定时器。如果元数据正在读取或同一会话已有原生读取，检查直接返回。普通刷新不会继承强制复核封面的请求。
- **修复**　同一会话忙时保留当前命令，沿用原定时器补试一次。新歌重置机会，换源或熄屏取消，仍校验会话、版本、歌名及歌手。日志仅记录检查阶段。
- **回归锚点**　ArtworkRecoveryTests.Bug572 覆盖读取冲突、释放后可读及一次补试约束。BUG-566 继续覆盖旧结果拒绝和时间轴去重。

### BUG-573｜大卡片等候界面刷新时连带保留多张旧封面

- **版本 / 提交**　V2.0.11 后续，本地日用候选。
- **来源**　追查卡片开关后的内存波动。隔离桌面向真实大卡片连续发送 24 条各含不同 1024 × 1024 位图的模拟通知，界面处理前排队 24 项，回收后仍有 24 张位图可达。未证明日用版显存高点或反馈机卡死由此引起。
- **涉及文件**　TaskbarFullPanelWindow.xaml.cs、ArtworkRecoveryTests.cs。
- **根因**　每次通知的调度回调都捕获整份旧快照作为备用值。服务在通知前已更新 CurrentSnapshot，回调实际重复读取同一份最新内容。
- **修复**　大卡片保持最多一个待执行的刷新请求，不捕获事件快照。执行前先清除排队标记，允许刷新期间的新通知再次排队。关闭及已释放窗口跳过渲染。
- **回归锚点**　ArtworkRecoveryTests.Bug573 检查单次调度、旧快照可回收与晚到回调。另在隔离窗口复核队列长度、位图存活和最终标题。

### BUG-574｜从任务栏拖出后，调宽悬浮胶囊会同时放大歌词、封面和按钮

- **版本 / 提交**　V2.0.11 至本地 test.9，test.10 修复。接替 BUG-557 的等比放大方式，沿用独立宽度和调节手势。
- **来源**　用户截图对照任务栏和手动拖出的胶囊。隔离桌面用同一条中文歌词复现。媒体字号 125% 时，默认宽度 384 下字号从 15 变成 18，封面从 30 变成 36，播放按钮从 24 变成 28.8。
- **涉及文件**　GameCapsuleWindow.cs、GameCapsuleWindow.Resize.cs、TaskbarWindow.GameCapsule.cs、TaskbarWindow.xaml.cs、TaskBarMediaControl.xaml.cs、FixedWidthLyricLayoutTests.cs。
- **根因**　悬浮胶囊先按至少 320 的固定宽度排版，再把整块内容等比缩放到目标宽度。可读字数几乎不变。原来的独立窗口也没有沿用宿主根据任务栏高度算出的字号约束。
- **修复**　按横向任务栏实际高度和贴边时的文字空间排版。沿用任务栏组件的尺寸与顺序，拖动边缘或调整右键面板宽度时重排文字区。改媒体字号和字体时同步已落下的胶囊。另修复初始化中断时对空窗口句柄解除挂钩的问题。
- **回归锚点**　FixedWidthLyricLayoutTests.Bug574 检查单行、较薄的双行、贴边双行，覆盖调宽和调窄。隔离桌面另查拖出、右键预览、左右边缘锚点、取消、复原和三个播放按钮的命中。

### BUG-575｜从任务栏提起胶囊时指针先走，窗口断续追赶

- **版本 / 提交**　V2.0.11 本地 test.10 复现，test.11 优化。
- **来源**　用户反馈拖出明显卡顿。隔离桌面运行真实 WPF 窗口，跨进程模拟任务栏，以相同时间轨迹驱动。原有 1.3 秒轨迹三轮仅处理 10、11、11 次更新。
- **涉及文件**　NativeMethods.cs、TaskbarWindow.CardPull.cs、TaskbarWindow.GameCapsule.cs、GameCapsuleWindow.cs、GameCapsuleWindow.Motion.cs、CapsuleFlight.cs。
- **根因**　拖动时每步都请求置顶，透明窗口收到 WM_WINDOWPOSCHANGING 后可能同步等待渲染。单独保留窗口平移也能复现长停顿。另有越过边界时才创建原生窗口、只按定时器取点和开头 132 毫秒的追赶。
- **修复**　仅对悬浮窗纯平移保持原尺寸与层级、跳过移动前通知，保留位置变更回报。确认拖动后异步排入透明窗口准备，避免在任务栏输入或绘制回调中创建窗口。绘制时读取最新位置，保留原有定时补采样并去重，静止或结束即解绑跟随。追赶缩短到 72 毫秒，唱片与归位保持原节奏。动画结束和桌面落点核对实际位置，仅在偏离时补一次平移。
- **回归锚点**　CapsuleCardGestureTests.Bug575 实测隐藏窗口平移前后消息、坐标和尺寸。CapsuleFlightTests.Bug575 检查追赶曲线。隔离桌面另测原位按住、阈值、回拖、重新提起、取消和松手。首次创建仍有成本，模拟取点次数不代表屏幕帧率。此条不认定 BUG-558 已解决。

### BUG-576｜悬浮胶囊收拢再展开会丢失不透明度，浅色途中闪成深色

- **版本 / 提交**　V2.0.11 本地 test.10 的拖出路径，test.11 修复。
- **来源**　拖动验收时设置 68%，动画结束后读回 100%。浅底中间帧出现深底亮框。
- **涉及文件**　GameCapsuleWindow.Pickup.cs、GameCapsuleWindow.cs、CapsuleCardGestureTests.cs。
- **根因**　动画直接覆盖面板不透明度，结束固定写 1。临时底色固定采用深色封面调色方案，叠加亮描边。
- **修复**　提起时记住用户设定，淡入淡出以此为上限，回拖和松开恢复原值。中间帧跟随明暗底色，保留轻微封面取色，去掉外框。
- **回归锚点**　CapsuleCardGestureTests.Bug576 覆盖 40%、68%、100%，检查唱片图层清理。中英文、深浅底分别核对收拢与再展开。

### BUG-577｜纯色胶囊的下句预告可能与底色接近

- **版本 / 提交**　V2.0.11 本地 test.11 验收中检出并修复。
- **来源**　浅灰底悬浮胶囊显示短句时，当前句深色清楚，后面的英文预告接近白色。
- **涉及文件**　TaskBarMediaControl.InlineLyrics.cs、FixedWidthLyricLayoutTests.cs。
- **根因**　普通歌词下句预告直接使用封面调色方案里的文字色，忽略纯色背景已有的文字颜色选择。
- **修复**　沿用逐字歌词实际选用的调色方案。纯色时下句跟随当前句的前景色，保留原有字号和明暗层次。
- **回归锚点**　FixedWidthLyricLayoutTests.Bug577 在浅色和深色纯色背景上注入不同的封面配色，对照当前句与预告的色值和不透明度。修复前两组均失败。

### BUG-578｜长按达到提起阈值之后仍要等待第一次建窗

- **版本 / 提交**　V2.0.11 本地 test.11，test.12 改善长按路径。
- **来源**　用户追问第一次拉出的约 100 毫秒。上轮已处理持续移动卡顿，建窗仍集中在提起之后。
- **涉及文件**　CapsuleCardGesture.cs、TaskbarWindow.CardPull.cs、CapsuleCardGestureTests.cs。
- **根因**　只有按满 350 毫秒或识别出向外拖动才开始创建悬浮控件、窗口及首次布局。
- **修复**　按住约 158 毫秒且仍在原位置才准备透明、不可交互的窗口，同时按剩余时间调度提起。按满后复用，取消则关闭。仅悬停或短按不建窗，不改变方向手势和长按阈值。
- **回归锚点**　CapsuleCardGestureTests.Bug578。隔离桌面交替模拟，达到长按阈值后至首个可见状态的额外等待中位数由 76.3 降至 8.6 毫秒。验证准备时未捕获、未订阅跟随，提前松手无残留。未测实际出画延迟，直接快拉仍可遇到建窗耗时。

### BUG-579｜拖到桌面的手动胶囊进度条会移动窗口

- **版本 / 提交**　V2.0.11 本地 test.11，test.12 修复。
- **来源**　用户反馈胶囊进度条无反应。排查时另查出桌面悬浮窗缺少跳转入口，和下条播放器忽略已发出的指令分开处理。
- **涉及文件**　GameCapsuleWindow.cs、TaskBarMediaControl.xaml 及后台、TaskbarWindow.GameCapsule.cs、TaskbarWindow.xaml.cs、CapsuleCardGestureTests.cs。
- **根因**　手动和游戏悬浮窗共用被动控件。手动宿主仅转发三个播控按钮，进度条落入移动区域，也没有订阅跳转事件。
- **修复**　仅手动落地且可交互时按实际进度条坐标命中，复用原有预览、预热、逐曲确认和请求顺序。捕获失败时允许在条内完成操作，移出则取消。关闭、切歌、全屏解除捕获，保留按钮、边缘、标题手势。
- **回归锚点**　CapsuleCardGestureTests.Bug579 验证实际窗口的命中和方向提示保留歌词。隔离桌面输入从 42% 拖至 56%，240.599 秒曲目仅发一次 134.85 秒请求。检查全屏、无跳转能力和未落地分支。未占用物理鼠标。

### BUG-580｜QQ 音乐 22.93 隐藏后能找到进度条却不响应跳转

- **版本 / 提交**　V2.0.11 本地 test.11 实机复现，test.12 在本机 22.93 通过。与 BUG-568 的首次查找超时不同。
- **来源**　用户确认展开 QQ 后能拖。隐藏且最小化时目标 154.60 秒，按下与松开均送达，原生时间仍为 48 秒。展开后两次正常，普通最小化也有成功样本。
- **涉及文件**　QQMusicProgress.cs、BackgroundPlayerWindow.cs、PanelSeekConfirmation.cs、TaskBarMediaControl.xaml.cs、TaskbarFullPanelWindow、DesktopMusicCardWindow、三语资源、QQMusicFooterReaderTests.cs。
- **根因**　在本机将同一进程同一曲目从普通最小化切至隐藏。后台恢复后底栏位置与播放时间可读，但滑块忽略指令。仅补发 WM_SHOWWINDOW 可恢复，去掉后再次失败。该对照证明触发条件，未确定播放器内部实现。
- **修复**　仅在主动跳转已临时恢复窗口时，核对进程、歌曲、可见状态与非最小化状态，限时补发显示通知，沿用原布局等待、跳转和时间回读。悬停不唤醒，已展开不补发。失败时沿用时间提示和卡片反馈，提示展开 QQ 重试。
- **回归锚点**　QQMusicFooterReaderTests.Bug580 覆盖进程归属、显示通知、可见窗口旁路及清理。22.93 隐藏且最小化的真实播放器通过两轮跳转和恢复，含公用服务冷、热路径。其他客户端版本和原机仍待验。

### BUG-581｜QQ 音乐曲名含空格加短横线时，大卡片和胶囊跳转立即失败

- **版本 / 提交**　V2.0.11 本机 test.12 用户实测，test.13 修复曲目核对，取代 BUG-580 中一律建议展开窗口的提示。
- **来源**　用户在大卡片拖动 Three - Merry Christmas Mr. Lawrence，时长 331.88 秒。11:54 原日用日志中 23 次请求在窗口与曲目核对时被拒，上一首可正常跳转。QQ 展开后也失败。
- **涉及文件**　QQMusicTrackPreview.cs、QQMusicProgress.cs、QQMusicTrackPreviewTests.cs、三语资源。
- **根因**　主窗用空格、短横线、空格分隔歌名和歌手。被动预览不知道曲名，只允许一个分隔符。主动跳转复用了这条规则，把歌名内也有分隔符的完整标题判作无法识别。此时尚未查找滑块。
- **修复**　主动跳转使用已选曲目的完整歌名定位分隔处，整段核对歌名和全部艺人，沿用斜杠两侧空格归一化。保留进程、时间轴、选中状态和跳转回读校验。被动识别仍拒绝猜测分段。移除对所有失败都提示展开窗口的误导。
- **回归锚点**　QQMusicTrackPreviewTests.Bug581 使用同名曲目和三位艺人，另覆盖艺人名含分隔符、同前缀不同版本、增减或调整艺人顺序及空字段。QQ 22.93 同曲实测经公用服务回跳并恢复成功。另一次向前复测时底栏读取超时，QQ 短暂无响应，随后自行恢复。该轮未完成跳转，不能由曲目修复推断播放器卡顿也已消除。

### BUG-582｜拖向左屏时胶囊横跨两屏，位置突跳且曾长时间无响应

- **版本 / 提交**　V2.0.11 本机 test.13 实测，test.14 修正跨屏定位并降低重入风险。原机持续无响应的原因未定。
- **来源**　用户从任务栏往左拖，胶囊卡在两屏之间，无法截完整图。12:00 看门狗连续报告 UI 无响应，最长记录 26 秒。窗口检查仍显示任务栏和跨屏胶囊无响应。
- **涉及文件**　GameCapsuleWindow.cs、GameCapsuleWindow.Motion.cs、TaskbarWindow.CardPull.cs、FocusFlightTransitionWindow.cs、CapsuleCardGestureTests.cs。
- **根因**　混合缩放下鼠标先到副屏，窗口仍是主屏大小。原逻辑提前换算抓点，造成反向跳动。复测还捕获到位置更新触发缩放切换期间再次进入移动回调。原无响应进程在抓取线程栈前已经退出，不能据此断定阻塞位置。
- **修复**　按窗口实际缩放计算抓点，切换后校正停住的位置。合并移动回调，只补最新坐标。把采样、全屏交接、跨屏画布重新定位和关闭移出相应的渲染或缩放回调。给移动、快照、过渡和全屏打开增加看门狗标记。
- **回归锚点**　CapsuleCardGestureTests.Bug582 在真实窗口位置通知中再发两次移动，检查调用深度和最后坐标。本机 175% 与 100% 双屏隔离桌面验证慢拖、刚跨线和快速松手。真实鼠标持续无响应仍需分别跟踪。

### BUG-583｜从底部任务栏先向上拉再慢拖到左屏交界，松手未进入全屏

- **版本 / 提交**　V2.0.11 本机 test.13 轨迹复现，test.14 修复。
- **来源**　用户希望拖到左侧副屏打开全屏。复测发现停在交界附近时手势判为留在桌面，快速左甩可触发。
- **涉及文件**　TurntableGesture.cs、TaskbarWindow.CardPull.cs、GameCapsuleWindow.cs、TurntableGestureTests.cs。
- **根因**　慢拖以按下点到松手点的总位移判断方向。从底边向上提得越高，越难满足横向位移占比，短暂停下又会失去甩动速度。
- **修复**　任务栏和手动悬浮胶囊有足够水平移动并到达相邻屏幕的交界带时，允许停住后向该侧全屏。保留顶部全屏、快速甩动、深入另一屏缓慢放下和桌面唱片原有手势。
- **回归锚点**　TurntableGestureTests.Bug583 按主屏 175%、左侧竖屏 100% 的实际布局覆盖交界线两侧、停顿、回退、左右屏、无相邻屏区域和顶部优先级。隔离桌面验证左屏全屏就绪并移除原胶囊。

### BUG-584｜多人合唱及带纪念版标题的歌曲在胶囊和全屏都缺歌词

- **版本 / 提交**　QQ 音乐 22.93.3918.1217 反馈，V2.0.11 本机 test.14 同曲元数据复现，test.15 修复自动检索。
- **来源**　Win11 下《百战成诗2025》9 分 39 秒版，另有约 4 分半歌曲未提供歌名。QQ 详情中的长版署名 100 人，短版 8 分 03 秒署名 7 人，搜索建议都只列前 4 人。原先长版直取有词，默认查找未命中。
- **涉及文件**　LyricsSearch.cs、LyricsMatchPolicy.cs、LrclibLyricsProvider.cs、QQMusicDesktopCatalog.cs、QQMusicCatalogLookup.cs、LyricsTextParser.cs 和对应测试。
- **根因**　完整歌名带纪念版后缀时搜索建议为空。多人全名单又使查询过长，简短的建议会在取详情之前因署名数量不等被拒。另有曲首署名只列前 13 人，导致长版多显示一行署名。
- **修复**　共用搜索先用精简曲名及主唱找候选，保留完整录音信息用于评分。QQ 摘要前四人吻合时读详情，再核对歌手、专辑、版本和时长。仅 QQ 原生均衡档允许短显示名，须有同一专辑、时长差小于 1.5 秒、对应的摘要及详情署名，缺失版名时完整专辑名必须指明版本。歧义不按列表顺序取首项。首行截短的多人署名按完整歌手边界核对，保留关闭过滤和防止清空的规则。
- **回归锚点**　QQMusicLyricsRecordingTests.Bug584、LyricsRecordingSearchTests.Bug584、LyricsTextParserTests.Bug584。24 个播放器来源模拟共用回退，校验同名不同长度不串词。两版真实曲库自动获取 271 和 255 行逐字歌词，隔离桌面模拟播放，任务栏、悬浮和全屏同句。未在反馈者客户端验收，第二首仍待定位。

### BUG-585｜QQ 逐字歌词返回占位内容后未继续使用同一录音的逐行歌词

- **版本 / 提交**　V2.0.11 本机 test.15 自动取词排查，模拟响应复现。
- **来源**　检查 QQ 歌词源给各播放器提供原生与备用歌词的路径。尚无证据指向未具名的第二首。
- **涉及文件**　QQMusicLyricsProvider.cs、QQMusicLyricsRecordingTests.cs、QQMusicLyricTrackTests.cs。
- **根因**　原代码把有文本当作成功，在解析前取消备用请求。仅有占位文本、无有效时间戳时最终没有可显示的行。
- **修复**　逐字歌词解析出可用行后再取消备用取词。否则复用已经开始的逐行请求或按同一首的 MID 取一次，沿用本次超时与切歌取消信号。
- **回归锚点**　QQMusicLyricsRecordingTests.Bug585 覆盖占位、无时间轴、空响应、备用请求次数和切歌取消。可用逐字歌词不额外触发延后请求。

### BUG-586｜低缩放屏慢拖回高缩放屏时交界判定过窄

- **版本 / 提交**　test.14 引入交界带后反向检查，test.15 修复。
- **来源**　从 100% 左侧竖屏拖回 175% 主屏，越界 38 像素时不在原屏 26 像素内，但仍在目标屏的等效范围内。
- **涉及文件**　TurntableGesture.cs、TurntableGestureTests.cs。
- **根因**　跨线后同时套用两块屏幕的缩放，多取了一次较窄的判定范围。屏幕错位或不相接时，扩大的交界带也可能误判。
- **修复**　交界带宽度随鼠标所在屏幕变化。仅在两侧确实相接且高度重叠时放宽先上拉再横拖的限制。保留原有水平投掷、顶部及落到桌面的手势。
- **回归锚点**　TurntableGestureTests.Bug586 覆盖反向跨线、越出范围、屏幕错位、空隙和快速甩动，配合 Bug583 正向测试。

### BUG-587｜手动胶囊在不同缩放的屏幕之间往返时停在交界

- **版本 / 提交**　V2.0.11 本机 test.14 跨屏改动后继续排查，test.15 修复隔离桌面复现的阻塞。
- **来源**　test.13 日用版往左屏拖动时卡住至少 26 秒，原进程未留栈。Win11 隔离桌面用 175% 主屏和 100% 左屏在 60 帧往返，发现同位置停顿。只做 BUG-582 的移动防重入仍可触发。
- **涉及文件**　GameCapsuleWindow.cs、GameCapsuleWindow.Motion.cs、NativeMethods.cs、CapsuleCardGestureTests.cs。
- **根因**　移动分层窗口时，WPF 处理缩放变化又在原生移动内调整大小，主线程阻塞在 SyncFlush 或 CompleteRender。只拦截移动调用内的消息还会漏掉两次采样之间由消息循环送达的缩放通知。该复现不能解释所有静置后卡死。
- **修复**　从任务栏拉出和再次拖动共用抓取状态，持有、过渡和回收期间保持物理大小。放在桌面时等本帧结束，用落点屏幕重新计算抓点和工作区，向当前线程自己的窗口应用一次目标缩放，复用防抢焦点保护。全屏和收回不用对即将关闭的胶囊再缩放。保留正常窗口缩放、自动游戏胶囊和点击行为。
- **回归锚点**　CapsuleCardGestureTests.Bug587 区分同步与排队通知、自动窗口、非目标句柄和结束状态。隔离桌面按真实双屏布局反复跨线进入左屏全屏，另验松手放下后连续 30 次跨屏落地的窗口大小和抓点。仍需物理鼠标与原机确认。

### BUG-588｜托盘和任务栏悬停预览挤掉长歌名，部分标题无法看完

- **版本 / 提交**　V2.0.11 本机 test.15 反馈，test.16 修复。
- **来源**　用户提供《法兰西多士》和 Sweeter Than Fiction 的音量、拖动两种状态。第二张歌名提前省略，预览整体与胶囊、大卡片不协调。
- **涉及文件**　TrayPreviewContent.xaml、TrayPreviewContent.xaml.cs、TaskbarWindow.CardPull.cs、Strings 三语资源、TrayInteractionBoundsTests.cs。
- **根因**　标题行与状态图标共用宽度，只允许一行。窗口穿透，鼠标无法移到歌名上看余下内容。改版验证时另发现普通 TextBlock 随文字移动的裁剪框会吞掉末尾。
- **修复**　两入口共用一张斜口封套，播放状态放到唱片上。标题和歌手独占各自行，较长标题平衡为两行。更长时沿用胶囊的 MarqueeLyricText，以固定外框裁剪，一次展开并淡化移动边缘。省电或高对比时保持静态。拖出指引与真实音量反馈互斥，保留组合键、数值、静音与暂无读数。
- **回归锚点**　TrayInteractionBoundsTests.Bug588、Bug512。用 192 DPI 离屏渲染检查三种语言、封面明暗、无封面、播放切换和末尾。位置快照及音量更新不重启同一歌名的滚动。

### BUG-589｜悬停预览在不同缩放的副屏上打开时激活窗口

- **版本 / 提交**　V2.0.11 本机 test.16 开发中隔离桌面复现并修复。
- **来源**　主屏 175% 与左侧副屏 100%，预览定位到副屏后 IsActive=True，原窗口并不需要焦点。
- **涉及文件**　TrayTrackPreview.cs、PassiveWindowDpiTests.cs、TrayInteractionBoundsTests.cs。
- **根因**　只设置窗口不主动激活和鼠标穿透。首次定位触发 WPF 的嵌套缩放时，内部窗口调整仍可激活窗口，见 BUG-183。
- **修复**　托盘曲目预览、胶囊预览和胶囊引导由同一窗口工厂创建，在生成句柄前接入 WindowHelper.SetNoActivate，复用仅限本次缩放和自身窗口的保护。已有手动悬浮与独立卡片的处理不重复注册。
- **回归锚点**　PassiveWindowDpiTests.Bug589、Bug183，TrayInteractionBoundsTests.PreviewFitsTrayAndCapsuleAnchorsOnOffsetScreens。隔离桌面用实际窗口与模拟图标锚点验证，两个屏幕激活次数均为零，鼠标穿透且未超出工作区。

### BUG-590｜托盘悬停预览低音量时填充条两端变形，操作说明挤占读数空间

- **版本 / 提交**　V2.0.11 本机 test.17。
- **来源**　用户要求再打磨预览的内容、排版和细节。对照低音量与满音量时发现端部随横向缩放变窄。
- **涉及文件**　TrayPreviewContent.xaml、TrayPreviewContent.xaml.cs、StringsZhHans.cs、StringsZhHant.cs、StringsEn.cs、TrayInteractionBoundsTests.cs。
- **根因**　旧实现对整段填充条做 ScaleX，圆角也跟着压缩。普通滚轮有音量读数时还显示完整操作说明，留给音量条的宽度约 59 DIP。
- **修复**　按填充比例分配实际宽度，固定读数右沿，普通滚轮有读数时留 128 DIP 给音量条。组合键或暂无读数时保留操作说明。封套与文字重新分配空间，双行歌名收紧下方间隔，三种语言分别核对拖动提示。
- **回归锚点**　TrayInteractionBoundsTests.Bug590_VolumeChangesKeepTheSameRailAndUseRealRoundedWidths、CapsuleHintsFitBothTitleLinesInEveryLanguage。检查 0、1、8、49、50、99、100、静音、组合键与双行标题，保留 BUG-589 的双屏被动窗口验证。

### BUG-591｜悬停预览换行带动底部提示，分数缩放下封面和底板边缘不齐

- **版本 / 提交**　V2.0.11 本机 test.18。
- **来源**　对照任务栏胶囊和展开卡片量距。test.17 同一张预览切到双行歌名时底行下移约 7.4 DIP，无封面时图文间距增至 34 DIP。125% 缩放时封面顶边比底板晚一个物理像素。
- **涉及文件**　TrayPreviewContent.xaml、TrayPreviewContent.xaml.cs、MatteVinylDisc.cs、三份界面语言文件、TrayInteractionBoundsTests.cs。
- **根因**　歌名、歌手和反馈整组居中，行数改变带动底行。占位唱片在整列中单独居中。封套用固定 90 DIP 方形和固定裁切，底板按外窗余量取整，分数缩放下两种高度不总相等。
- **修复**　操作行独立靠下，歌曲信息在剩余区域居中。封套沿用底板高度和圆角，按最终尺寸生成斜切轮廓。缺封面时唱片与文字相距约 16 DIP，状态标志跟随盘面。声波向右微调，减弱预览盘边光，其他唱片保留原亮度。调整封面次色、音量条与操作提示。
- **回归锚点**　TrayInteractionBoundsTests.Bug591_PreviewFooterAndCaptionEdgeStayPutWhenTheSongChanges、Bug591_SleeveSharesThePlateEdgesAndStatusCentersOnTheExposedRecord。按 100%、125%、150%、175%、200% 切换单行、双行、音量行和有无封面。复测 BUG-588 至 BUG-590 的长题、被动窗口和音量读数。

### BUG-592｜重启后无法从摘要区分事发前的启动版本，缺少可单独切换的渲染选项

- **版本 / 提交**　test.18 之后的本地候选。BUG-565 仍待归因。
- **来源**　同日两次异常关机跨越公开发布时间，事后报出的安装版本无法还原两次启动。收到软件渲染建议。
- **涉及文件**　read-restart-evidence.ps1、AppLogService、SettingsManager、HardwarePerformanceTierPolicy、SupportDiagnostics、ApplicationPage、ApplicationViewModel、SettingsSearchIndex、三份语言资源及回归测试。
- **根因**　旧工具只显示当前安装版，旧启动记录只写程序集数字版本，诊断时可能混用。性能分级已识别软件渲染，但用户无法选择。以上是诊断和设置缺口，整机重启原因未知。
- **修复**　按故障时间分别提取日用版与测试包在时间窗内最近一条启动记录，精确到毫秒。新启动写入显示版本，缺记录不推断。系统日志兼顾驱动与硬件警告，仅输出允许的字段。增加默认关闭的「应用 → 常用 → 软件渲染」，只在下次启动、硬件探测前应用 WPF 进程偏好。关闭并重启恢复系统默认。保留手选帧率，不改系统或专注网页的图形设置。
- **回归锚点**　HistoricalBugRegressionTests.Bug592、SettingsPersistenceServiceTests.Bug592、SettingsJourneyTests.Bug240、tests/read-restart-evidence.tests.ps1。隔离设置检查默认、开启、重启、关闭、再重启，验证高性能设备自动档转极简及恢复。真实重启事件继续使用既有证据，不要求复现。

### BUG-593｜新桌面音乐来源在连接、诊断和音量路由中的名称不一致

- **版本 / 提交**　V2.0.11-test.19。
- **来源**　音理音理、华为音乐和旧版 iTunes 的接入建议。
- **涉及文件**　MediaSourceKindPolicy、MediaSourceNameFormatter、MediaSourceProcessResolver、RunningPlayerDiagnosticService、语言资源。
- **根因**　来源白名单、运行进程与声音进程各自判断，新会话可能被过滤或找不到对应进程。
- **修复**　按明确的桌面来源标识识别，补齐 iTunes 媒体桥接会话。继续排除普通浏览器与相似名称的辅助程序。客户端需要提供系统媒体会话，未安装桥接组件。
- **回归锚点**　MediaSourceCompatibilityTests.Bug593。覆盖来源、诊断和音量路由，真实客户端待验证。

### BUG-594｜点击胶囊展开卡片时显现过快，收起再展开不连贯

- **版本 / 提交**　V2.0.11-test.19。
- **来源**　点击展开大卡片的手感反馈。
- **涉及文件**　TaskbarFullPanelWindow.xaml.cs。
- **根因**　原先显现时长和淡入曲线没有充分考虑当前透明度和动效强度。
- **修复**　按当前透明度和动效强度确定剩余淡入时间，保留固定窗口范围及原有兼容路径。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug594。保留 Win10 真机二次打开复测项。

### BUG-595｜胶囊缺少直接打开设置的鼠标快捷操作

- **版本 / 提交**　V2.0.11-test.19。
- **来源**　GitHub #23。
- **涉及文件**　TaskbarWindow.xaml.cs。
- **根因**　右键始终进入面板，未区分带修饰键的指针操作。
- **修复**　Shift 配合鼠标右键直接打开设置。普通右键、键盘菜单和滚轮继续走原有逻辑。
- **回归锚点**　QuickPanelTests.Bug595。

### BUG-596｜专注模式缺少本地照片背景

- **版本 / 提交**　V2.0.11-test.19。
- **来源**　自定义专注背景的需求。
- **涉及文件**　focus.html、stage.css、viewer.js、interface-text.js。
- **根因**　背景列表只读取内置场景，选中项自动滚动还会把列表头带出视口。
- **修复**　在滚动区外增加本地图片入口。支持 JPEG、PNG、WebP，文件不超过 20 MB。解码后最长边限制在 2560 像素，重新编码后仅在本地保存一张。支持替换、移除和恢复，读取失败保留旧图。
- **回归锚点**　tests/focus-interface.test.mjs 中 BUG-596、FocusHandshakeAndWin10CardTests.Bug152。离屏浏览器检查导入、切换、重开、坏图、删除和最小窗口滚动。

### BUG-597｜任务栏空间估算漏掉 TrafficMonitor

- **版本 / 提交**　V2.0.11-test.19。
- **来源**　第三方任务栏工具并排使用的反馈。
- **涉及文件**　TaskbarOverlayOwnerPolicy。
- **根因**　已识别部分工具，但 TrafficMonitor 占用的条带可能仍被当成空白。
- **修复**　只为完整落在任务栏范围内的对应窗口留位，排除跨出任务栏的设置窗。
- **回归锚点**　PerfAlignmentAndCommunityPrTests.Bug597。覆盖负坐标副屏和设置窗，待真实组合验证。

### BUG-598｜网易云拖进度时仍可能触发带加载器的第二次启动

- **版本 / 提交**　V2.0.11-test.19。
- **来源**　BetterNCM 共存反馈，延续 BUG-561。
- **涉及文件**　NetEaseTransport。
- **根因**　常规播控已停止协议拉起，拖动进度仍有启动客户端传命令的路径。
- **修复**　运行中的客户端目录存在本地 msimg32.dll 时跳过该启动路径，保留其他控制方式。仅按同目录文件判断，其他同名加载器也会生效。
- **回归锚点**　NetEaseTransportTests.Bug598。使用临时目录验证本地标记，真实插件和最小化跳转成功率待复测。

### BUG-599｜胶囊右键缺少听歌识曲入口

- **版本 / 提交**　V2.0.11-test.19。
- **来源**　右键快捷面板的识曲建议。
- **涉及文件**　TaskbarWindow.xaml、TaskbarWindow.xaml.cs、语言资源。
- **根因**　面板未提供识曲操作。
- **修复**　增加带外链图标和说明的听歌识曲入口，点击后由默认浏览器打开 Shazam，识别由用户在网页上发起。Melos 不录音，不上传音频。
- **回归锚点**　QuickPanelTests.Bug599。简中、繁中和英文菜单离屏布局检查，保留全屏和快速启动。

### BUG-600｜灵动岛没有可保存的入口，悬浮球只能在旧版选项中看到名字

- **版本 / 提交**　V2.0.11-test.20。
- **来源**　希望在桌面以灵动岛或圆形封面控制播放，并保留任务栏作为默认形态。
- **涉及文件**　SettingsManager、SettingsResetPolicy、SettingsPersistenceService、SettingsSearchIndex、DisplayModesPage、DisplayModesViewModel、MainWindow、DynamicIslandWindow、DynamicIslandHorizontalLayout、DynamicIslandVerticalLayout、TaskBarMediaControl 及三份语言资源。
- **根因**　旧版窗口模式在载入时统一恢复任务栏。编辑页选择只影响预览，独立窗口缺少可用的切换入口。独立窗口的封面还沿用固定 32 个逻辑像素的遮罩，会切掉大尺寸封面的一部分。
- **修复**　在「胶囊与卡片 → 位置」提供三种胶囊形态。仅按新选项切换窗口，旧设置保留默认任务栏。提供撤销、重置和右键返回任务栏。灵动岛按自身布局同步圆形裁切，支持拖动贴边。悬浮球区分点击与拖动，右键可切歌，不启用隐藏歌词布局的背景取色。设置可搜索两种形态。
- **回归锚点**　SettingsPersistenceServiceTests.Bug600、IslandLyricsDisplayTests、SettingsSearchQueryTests.Bug107。隔离桌面使用模拟曲目检查两种真实窗口的播放、暂停与未连接状态。跨屏及全屏游戏仍需真实场景复测。

### BUG-601｜缩放压力测试将进程绘图资源减少误报为增长

- **版本 / 提交**　test.20 后续，仅回归测试。延续 BUG-485。
- **来源**　GitHub Actions 50461607988，3,978 项中只有这一项失败。1,000 次操作前后 GDI 计数由 185 降至 173。
- **涉及文件**　OpticalResizeAndCursorTests.cs。
- **根因**　GetGuiResources 统计整个进程。前后值不同可能为其他窗口释放了资源。原断言对增加和减少给出了同一个泄漏结论，无法仅凭这两次读数确认回收来源。
- **修复**　保留 SafeProcessHandle、系统调用错误检查和每批 1,000 次操作。任一计数增长立即失败。只有计数下降时才用新基线再测，最多三批，始终要求有一整批两类计数分别相等。
- **回归锚点**　OpticalResizeAndCursorTests.Bug601 与 OpticalResizeHotPath。覆盖实际下降样本、稳定样本以及两类计数一升一降的情况。

### BUG-602｜重启排查会混用不同启动批次的回收数据，诊断摘要漏掉界面等待步骤

- **版本 / 提交**　V2.0.11-test.21。
- **来源**　复核 BUG-559、565、570、573。实测查询窗口内有两次启动，旧脚本把较早版本的首个样本与新版本的尾样本并列。
- **涉及文件**　SupportDiagnostics、read-restart-evidence.ps1。
- **根因**　启动时间与快照分别取值，只解析一行的第一个内存样本。界面等待记录未提取监测到的操作名。
- **修复**　按截止时间找最近一次有效启动，再筛选并排序资源记录。保留同一条记录回收前后两组值，无启动记录时说明局限。等待记录保留首条和最近记录，仅允许已知操作名。操作名表示采样时所在步骤，不能用于单独确定阻塞来源或重启原因。
- **回归锚点**　SupportDiagnosticsTests.Bug602、tests/read-restart-evidence.tests.ps1。覆盖乱序日志、不同版本、双样本、小数逗号和伪造操作名。

### BUG-603｜Windows 11 任务栏随胶囊冻结时无法单独隔离输入

- **版本 / 提交**　V2.0.11-test.21。
- **来源**　BUG-558、559、569 相关的任务栏无法交互报告。
- **涉及文件**　App、TaskbarDockService、TaskbarWindow、SettingsManager、ApplicationPage、ApplicationViewModel、SettingsSearchIndex、三份语言资源、SupportDiagnostics。
- **根因**　Windows 11 过去总是将胶囊挂为任务栏子窗口，任一屏幕共享输入都有可能令两个窗口相互等待。尚无证据证明所有静置卡死都由此引起。
- **修复**　Windows 11 可在「应用」开启独立停靠，默认关闭。只在启动读入偏好，所有屏幕、重连和显示器切换共用同一选择。Windows 10 继续强制独立。软件渲染和刷新率各自独立。
- **回归锚点**　TaskbarDockRequestTests.Bug558_Bug603、SettingsPersistenceServiceTests.Bug603、SettingsJourneyTests.Bug240。Windows 11 隔离桌面用独立进程模拟任务栏，在 30、60、240 Hz 各完成六次真实卡片开合和自动隐藏恢复。仍需故障机复测。

### BUG-604｜QQ 音乐调整窗口或屏幕缩放后可能继续使用旧坐标

- **版本 / 提交**　V2.0.11-test.21。
- **来源**　复核 BUG-560、568、580、581 期间发现的缓存有效性缺口。
- **涉及文件**　QQMusicProgress、SupportDiagnostics。
- **根因**　预热检查仅判断窗口、进程和时间。跳转时额外核对尺寸，但滑块边距还依赖窗口缩放。读取期间移动窗口也可能导致屏幕坐标原点过期。
- **修复**　预热和跳转共用尺寸及缩放校验。在播放器坐标系读取和复核布局，读取期间移位的结果作废。派发及重试前再检查，变动时不点击。保持原有超时、隐藏窗口保护和回读确认。
- **回归锚点**　QQMusicFooterReaderTests.Bug604、Bug560、Bug568、Bug580。用真实窗口验证改尺寸和不匹配的缩放值。没有据此认定冷启动超时已消失，22.92 隐藏场景仍待验证。

### BUG-605｜悬停预览没有复用点击打开前的任务栏检查

- **版本 / 提交**　V2.0.11-test.21。
- **来源**　GitHub #27，Windows 10 22H2 启动网易云后移入胶囊即冻结，无需点击。
- **涉及文件**　TaskbarWindow.CardPull、TaskbarWindow.CapsuleMotion、SupportDiagnostics、read-restart-evidence.ps1。
- **根因**　确认悬停路径可以创建透明预览窗口且未先检查任务栏响应。反馈电脑最早阻塞的调用仍未知。
- **修复**　每次停留只检查一次，异步返回后核对本次停留、按键、指针和大卡片状态。放弃已经过时的请求。为移入、预览准备、显示三个阶段补充可脱敏的等待记录。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug605、TaskbarDockRequestTests.Bug558。涵盖延迟和失效请求的保护路径，尚未取得反馈原机结果。

### BUG-606｜打开卡片和选择无时间轴播放器时，界面同步等待应用音量锁

- **版本 / 提交**　V2.0.11-test.22。
- **来源**　BUG-558、559、569 复查，卡片及任务栏无响应。使用真实音量服务锁模拟慢音频设备。
- **涉及文件**　PlayerPresenceProbe、RunningPlayerDiagnosticService、MediaSessionService、MediaSessionSelectionService。
- **根因**　界面线程执行进程和音频扫描。后台读取音量时也需要同一把锁。将这把锁占用 650 毫秒，四次输入延迟均超过 688 毫秒。已证实可阻塞界面，反馈机永久冻结的首个调用仍未知。
- **修复**　按需在后台读取，每个探测器仅保留一个进行中的扫描，短期复用结果。超时放弃通知，迟到的工作不排队。回到界面后按当前曲目及来源刷新，退出解除订阅。
- **回归锚点**　PlayerPresenceProbeTests.Bug606。相同锁竞争四次输入延迟均小于 3.1 毫秒。Windows 11 隔离桌面模拟任务栏与曲目，真实 WPF 预览和开卡在 30、60、240 帧及原停靠 60 帧通过。待 Windows 10 和集显原机。

### BUG-607｜QQ 音乐短促点击与悬停预热同时遍历底栏，容易超过定位预算

- **版本 / 提交**　V2.0.11-test.22。
- **来源**　BUG-560、568、580、581 的 1.5 秒超时和窗口无响应线索。
- **涉及文件**　QQMusicProgress、QQMusicFooterReader。
- **根因**　预热刚开始就松手时，后台查询会和实际命令争用底栏。旧布局失效还可能被当作首次点击无效的证据。
- **修复**　预热延后 125 毫秒，点击优先。已经开始的读取在下一处可取消时退出。提前过滤不符合时间格式的元素。补点仍要求同曲时钟证明没有移动，超时不追发。
- **回归锚点**　QQMusicFooterReaderTests.Bug607。模拟单次 842 毫秒的底栏读取、悬停后 65 毫秒松手，查询从两次降为一次。单次 1,700 毫秒仍按期放弃。真实 22.92 隐藏尚缺回测。

### BUG-608｜网易云推广先于滑轨出现，或已确认的跳转被下一帧正常读数覆盖

- **版本 / 提交**　V2.0.11-test.22。
- **来源**　BUG-487、497、509、517、561，最小化播放与冷启动回放。
- **涉及文件**　NetEaseProgress、NetEaseProgress.Minimized、NetEaseProgress.Promotion、NetEaseMediaProvider。
- **根因**　推广对话框可先于滑轨挂载，旧扫描没有滑轨就漏报。时钟确认与恢复子窗口之间，同曲正常轮询会更新采样时间，旧逻辑将其一律当作冲突。
- **修复**　独立确认已知推广，停止本次输入和协议回退，只有显式选择才关闭。只允许已经实读确认的结果沿用同曲、同时长、同状态且一个轮询周期内吻合自然推进的新采样。暂停时位置必须相等。
- **回归锚点**　NetEaseProgressScanTests.Bug608、NetEaseRouteTests.Bug608。覆盖两种遍历顺序、滑轨缺失、晚到正常采样、反向跳转、状态变化和换曲。

### BUG-609｜QQ 音乐暂停拖动后自动播放，或先报告暂停再修正位置

- **版本 / 提交**　V2.0.11-test.22。
- **来源**　22.93 最小化与隐藏实测。独立读数已经暂停，旧会话仍为播放。另一次目标 20.192 秒，初读 20.912 秒，后续实际为 22.175 秒。
- **涉及文件**　QQMusicProgress、QQMusicSeekConfirmation、QQMusicPlaybackMonitor、QQMusicTrackTimeline。
- **根因**　旧会话的状态与当前录音不同步。播放器收到拖动时可能自行开始播放，恢复暂停后状态和时钟分批抵达。
- **修复**　派发前核实当前录音。只有暂停变播放、同曲且 850 毫秒内证实跳转位移才尝试一次恢复暂停。接受后等待至少 400 毫秒重新读数，超差不以整秒读数兜底。将确认状态和位置一起返回，保留更新的用户操作。
- **回归锚点**　QQMusicSeekConfirmationTests.Bug609、QQMusicTransitionTests。复测隐藏窗口，前跳和回程的延迟读数与 Melos 一致。同步手动播放与播放器自动播放仍存在不可区分的窄时间窗。

### BUG-610｜网易云独立来源首次跳转被其他播放器的系统会话出现打断

- **版本 / 提交**　V2.0.11-test.22。
- **来源**　3.1.45.205680 在 175% 缩放、最小化、无网易云系统媒体会话时实测。另有播放器在后台运行。
- **涉及文件**　MediaSessionService、NetEaseProgress、NetEaseRouteTests。
- **根因**　实测首次命令仍有效，曲目、来源、录音标识、播放时钟均未变，但系统会话键由空变为非空，导致发出前取消或到位后报告失败。另见过整轮点击后只自然播放，滑轨高度变化本身不足以判明原因。
- **修复**　独立网易云跳转按当前提供者、手选来源和录音核身，不因无关系统会话自动出现中断。切歌、换源、手动接管或较新命令仍会使旧操作失效。最小化时在同一次按压中保持目标位置，最后在原窗口上释放，不补发第二次点击。
- **回归锚点**　NetEaseRouteTests.Bug610、NetEaseTransportTests.Bug509、Bug517。实机按目标位置、播放器时钟、服务读回、窗口状态分开验收，见 [专项档案](PRODUCT_COMMITMENTS.md)。

### BUG-611｜开发者源码压缩包缺少编译和测试所需的三个文件

- **版本 / 提交**　V2.0.12 发版检查发现，正式分发前撤销该次构建。V2.0.13 修正。
- **来源**　逐项核对源码包、项目资源及测试依赖。完整仓库和安装版含所需资源，独立源码压缩包会遗漏。
- **涉及文件**　installer/build-source.ps1、DeliveryBoundaryTests.cs。
- **根因**　程序新增内嵌支持者名单，测试引用支持者维护和重启记录脚本。源码归档沿用旧文件列表，完整仓库的测试无法单独发现缺失。
- **修复**　只将 docs/supporters.json、tools/supporters.mjs、tools/read-restart-evidence.ps1 加入必需文件列表，缺失时报错。继续排除本机交接、完整问题台账及私人资料。
- **回归锚点**　DeliveryBoundaryTests.Bug611、Bug377，另从独立解压目录编译并运行布局、支持者数据和重启取证测试。

### BUG-612｜桌面版 QQ 音乐取词时过早查询备用来源，同一首无结果的歌反复重查

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　日用取词日志中，多数 QQ 命中耗时超过 150 毫秒。同一录音连续未命中时，每隔约半分钟就会再查。
- **涉及文件**　LyricsService、LyricsCache、LyricsServiceBudgetTests、LyricsCacheBudgetPolicyTests。
- **根因**　首选来源通常需要先匹配歌曲再获取逐字歌词。等待 150 毫秒后，其他来源已开始查询。失败缓存一直使用固定间隔。
- **修复**　仅当桌面 QQ 音乐优先查自身来源时，最多等 650 毫秒，提前失败立即查备用来源，限时较短时最多用单源与总预算较小值的四分之一。同一录音连续未命中按 30、60、120 秒间隔重试，切歌、命中或长时间离开后恢复原间隔。首选来源很慢时，备用查询比以前最多晚 500 毫秒。
- **回归锚点**　LyricsServiceBudgetTests.Bug612、LyricsCacheBudgetPolicyTests.Bug612。覆盖首选逐字命中、未命中、取消、短预算、重复回报、切歌和手动清除。

### BUG-613｜更新清单编码异常时检查中断，其他可用地址也无法生效

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　模拟服务返回不受支持的字符编码、残缺的更新标题和超时。用本机 HTTP 服务验证响应大小和跳转行为。
- **涉及文件**　UpdateManifestClient、UpdateManifestClientTests、UpdatePackageRecoveryTests、installer/README.md。
- **根因**　HTTP 成功响应在解码或读取清单字段时仍可能抛出异常，导致整次查询提前结束，界面停在检查中。清单包含安装包校验值，原请求还会自动跟随重定向。
- **修复**　解码错误与单个请求超时只淘汰该地址，保留调用者主动取消。清单限 256 KiB，禁用自动跳转及 Cookie。验收覆盖支持本地文件、HTTPS 和本机回环 HTTP。安装包下载及校验逻辑不变。
- **回归锚点**　UpdateManifestClientTests.Bug613、UpdatePackageRecoveryTests.Bug613。验证官方备用地址、失败后手动重试、主动取消、远程明文地址拒绝、重定向及无长度超限响应。

### BUG-614｜快速切回上一首时封面不再加载，同名不同专辑可能复用错误结果

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　模拟先选 A、再选 B、立即切回 A，故意延后前两次返回。另测切回已经缓存的歌曲和同名歌曲补发专辑信息。
- **涉及文件**　MediaSnapshotBuilder、ArtworkRecoveryTests。
- **根因**　取消的查询要到异步操作结束后才移除占位，期间同一首无法重新查询。命中缓存时未撤销上一首的查询，且联网封面和未命中缓存缺少专辑维度。
- **修复**　只记录当前查询，取消时立即让出位置。旧请求不能覆盖当前封面、修改主色或清掉后来请求。联网封面和未命中记录按专辑区分。保留播放器临时缺图时沿用同一首已有封面的行为。
- **回归锚点**　ArtworkRecoveryTests.Bug614。三个场景均有修复前失败、修复后通过的行为测试。

### BUG-615｜在线封面原图重复分配，过大响应持续占用下载资源

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　本机 HTTP 服务声明超大图片且暂不发送正文，旧逻辑一直等到取消。另以小图验证解码和封面缓存。
- **涉及文件**　ArtworkLoader、ArtworkLoaderTests。
- **根因**　在线请求先把响应缓存在内存中，随后又复制成字节数组解码。现有像素限制只在解码阶段生效。
- **修复**　在线封面响应最多 16 MiB，直接从已缓冲的流解码。缩图地址失败后先释放原响应，再尝试原图。保留原有像素上限和封面主色归属，不影响本地图片。
- **回归锚点**　ArtworkLoaderTests.Bug615。验证超限在响应头阶段结束，正常小图可以冻结、识别缓存且不抢写当前颜色。

### BUG-616｜带正负号或空格的 LRC 偏移把歌词挪错数秒

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　同一首测试 LRC 写入 [offset:-1200]，原定 15 秒开始的首行被读成 43.8 秒。
- **涉及文件**　LyricsTextParser、LyricsTextParserTests。
- **根因**　旧解析库把符号和空格混入毫秒数。
- **修复**　只取 LRC 元数据中的有效有符号整数，解析后按毫秒调整一次。正文里的同名标签保留，原生逐字格式继续按原规则处理。
- **回归锚点**　LyricsTextParserTests.Bug616。负偏移结果为 16.2 秒，正 150 毫秒为 14.85 秒。覆盖连写标签、溢出、译文独立偏移和 QRC。

### BUG-617｜短句抢用相邻译文，加载提示还会挤掉正常翻译

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　1.00、1.35、5.50 秒三行歌词配合主备译文回放。另测首行有加载提示、次行紧跟正文。
- **涉及文件**　LyricsTextParser、LyricsTextParserTests。
- **根因**　逐行找附近译文会多次命中同一条。空白和无歌词提示也可以抢占时间或挡住备用结果。
- **修复**　先去掉占位，再让每条译文或音译在 500 毫秒内只归到最近的有效时间点。同距优先稍晚的时间点。保留行内、主来源、备用来源的先后次序。
- **回归锚点**　LyricsTextParserTests.Bug617。验证三句各有对应内容，首句不丢、占位让出位置、恰好 500 毫秒可用、501 毫秒不借用。

### BUG-618｜MusicPlayer2 和 MusicBee 的本地同步歌词缺少校准入口，播放器默认偏移不生效

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　临时音频文件读入 MP3 内嵌 SYLT、FLAC 内嵌时间戳和同名 LRC，再通过实际显示发布路径调整校准。
- **涉及文件**　MusicPlayer2LocalLyrics、MusicPlayer2LocalLyricsTests、MusicBeeLocalLyricsTests、LyricsLookupOrderingTests。
- **根因**　本地同步歌词没有单曲标识，显示层因此跳过了校准。
- **修复**　按本地歌词来源和音频规范路径摘要识别，设置中不写入明文路径。纯文本继续不提供时间校准。移动音频或切换歌词来源后视作另一项。
- **回归锚点**　MusicPlayer2LocalLyricsTests.Bug618、MusicBeeLocalLyricsTests.Bug618、LyricsLookupOrderingTests.Bug618。重开原文件复用，其他文件互不影响。多次跳转保持原始时标，默认及单曲调整各生效一次。

### BUG-619｜网易云旧命令回读可长期遮住新曲，并触发反复创建系统会话管理器

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　合成命令后独立播放器晚到、切源、断开及已追平的状态。
- **涉及文件**　MediaSessionService、NetEaseTransportTests。
- **根因**　被动状态更新重复申请临时管理器并刷新回读生效时间，旧命令可能不断延期。
- **修复**　独立来源更新只使用原命令的回读，最多从发出命令起生效 2.5 秒。来源变化、断开或状态追平时失效。
- **回归锚点**　NetEaseTransportTests.Bug619。覆盖原始期限、播放状态追平和被动轮询不再创建管理器。

### BUG-620｜网易云与 QQ 音乐的系统读取超时后，后续播控仍可能排队

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　模拟原生读取不完成、取消本身阻塞，再发第二条命令。
- **涉及文件**　MediaSessionGuard、NetEaseTransport、QQMusicProgress、NetEaseTransportTests、QQMusicSeekConfirmationTests。
- **根因**　只向 WinRT 传取消令牌无法保证调用方按时结束等待，部分回读没有超时。
- **修复**　为异步读取单独限制等待。网易云读属性和取管理器各有 3 秒上限，QQ 跳转的单轮新会话核验共用 300 毫秒。缺证据按未确认处理，不因超时重发操作。
- **回归锚点**　NetEaseTransportTests.Bug620、QQMusicSeekConfirmationTests.Bug620。模拟阻塞时下一条命令仍可进入。等待上限无法撤回已送达的操作，也无法取消同步原生入口。

### BUG-621｜切换来源再切回时，排队中的网易云后台按钮仍可能误点

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　模拟窗口锁等待、控件搜索与点击之间换源、断开或改动播放意图。
- **涉及文件**　MediaSessionService、NetEaseMediaProvider、NetEaseTransport、NetEaseTransportTests。
- **根因**　独立来源的后台点击没有把原命令有效性传到实际操作前。
- **修复**　在等待结束、搜索期间和点击前复核来源代次及最近播放意图。保留同一来源下连续切歌。
- **回归锚点**　NetEaseTransportTests.Bug621。让旧实现只检查超时，可复现六类误点。补回来源和意图校验后全部拦截。

### BUG-622｜电源和空闲评估可能同步等待播放器，暂停通知引起重复回收

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　使用 WPF 调度器、受控挂起的系统读取和模拟的长时间空闲信号回放。
- **涉及文件**　MemoryPruneCoordinator、PlayerPresenceProbe、MemoryPrunePolicyTests。
- **根因**　电源消息中仍可能查询所有播放器。读取待定和会话更替时若忽略正在复核的状态，会在恢复与空闲之间反复切换。
- **修复**　锁屏、息屏和挂起直接决策。正常评估优先复用已发布信息，必要时只保留一个后台检查。旧代结果作废，短暂复查期间维持已有空闲档，用户活动、确认播放或超时退出空闲。
- **回归锚点**　MemoryPrunePolicyTests.Bug622。40 次评估仅启动一次挂起读取，输入仍能执行。验证暂停重复通知、1 秒内换代、超时及恢复。未判定现场冻结根因。

### BUG-623｜打开卡片和菜单时重复读取系统播放状态，首次失败还会遗漏播放提示

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　重复展开、更新标题、替换同标识会话，并在首次读取暂时不可用时模拟恢复和主动暂停。
- **涉及文件**　MediaSessionService、MediaSessionService.Metadata、MediaSessionSelectionService、SessionOptionPlayback、MediaSessionGuard、MediaSourceSelectionTests。
- **根因**　原展示路径遍历系统会话同步查询播放与时间轴。只缓存布尔结果又会把暂时未知当作确定暂停。
- **修复**　展示按会话实例复用已发布状态，网页按时间轴时效判断。未选标题改在后台获取，正常事件仍更新选源。仅对首次读取失败的会话在后台补读一次，明确暂停或换实例后丢弃旧结果。
- **回归锚点**　MediaSourceSelectionTests.Bug623。32 次展示未重读播放或时钟。覆盖迟到的标题、同标识换实例、已确认暂停和受控补读。正常自动选源的系统调用仍须原机观察。

### BUG-624｜QQ 音乐定时读取可能留在界面线程，换会话期间还可能接收旧曲状态

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　以真实 STA 线程、模拟不返回的管理器和延迟返回的旧曲数据测试。
- **涉及文件**　QQMusicPlaybackMonitor、QQMusicPlaybackMonitorTests。
- **根因**　已缓存的管理器可以同步返回，后续系统调用仍在界面线程。旧扫描还可能清掉新会话的刷新请求。
- **修复**　在读取系统会话前切到后台，初始化等待设 3 秒上限。只有当前选择与当前会话代次的有效样本能确认读取，失效的旧数据不能抢写新的标题和时钟。
- **回归锚点**　QQMusicPlaybackMonitorTests.Bug624。挂起时 20 次额外轮询不堆积，超时后可重连。会话列表在读取中更新时，旧样本作废，下一次可接收新曲。

### BUG-625｜只改了胶囊形态时，恢复默认按钮可点却无反应

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　从任务栏切到悬浮球或灵动岛，再使用分组恢复确认框。
- **涉及文件**　SurfaceResetPlan、SettingsResetBoundaryTests。
- **根因**　页面检测到了 CapsulePlacement 差异，实际恢复分组却没有这个字段。
- **修复**　在位置分组纳入胶囊形态。保留显示开关，尊重个人默认值、撤销与确认期间的外部改动。
- **回归锚点**　SettingsResetBoundaryTests.Bug625。覆盖仅改一个字段、个人默认和确认时冲突。

### BUG-626｜胶囊右键停靠任务栏后，已打开的设置页仍显示旧形态

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　打开设置页，以右键菜单使用的设置写入顺序从悬浮球切回任务栏。
- **涉及文件**　DisplayModesViewModel、SettingsPersistenceServiceTests。
- **根因**　属性变更通知只在页面自身切换命令中触发，外部写入绕过该命令。
- **修复**　形态变更和整体重置共用通知，刷新选中项、说明、窗口模式和任务栏选项。
- **回归锚点**　SettingsPersistenceServiceTests.Bug626。验证 WPF 实际绑定更新，不只读取属性。未操作日用设置。

### BUG-627｜酷我同名同歌手的不同录音会沿用缓存歌词或接收迟到的旧结果

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　用离线歌词源回放同名录音 240.599 秒与 244.531 秒，交替安排缓存命中、延迟完成和临时无时钟。
- **涉及文件**　KuwoMusicMediaProvider、PlayerFavoritesAndKuwoTests。
- **根因**　歌词、封面和在途请求只按标题与歌手识别，搜索虽有时长参数，复用与回写却未核对。
- **修复**　录音身份加入可靠时长，与首次采样相差小于 1.5 秒时复用。时钟短暂丢失保留已有结果，25 至 35 秒试听不按完整时长搜索。进度仍取真实读数。
- **回归锚点**　PlayerFavoritesAndKuwoTests.Bug627。覆盖缓存、迟到、短暂归零和时长补齐。来源无法区分的同名同长录音仍不能可靠区分。

### BUG-628｜foobar2000 等独立来源切歌时，可能把上一首系统封面贴给下一首

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　独立来源已到第二首，系统里只有一个会话，仍保留第一首的封面。另测同名异歌手及不同录音。
- **涉及文件**　MediaSessionService、TrackMetadataNormalizer、NetEaseMediaProvider、CommunityFixesTests。
- **根因**　会话唯一只说明能定位播放器，不能证明两边已经是同一首。部分路径只匹配标题。
- **修复**　优先使用播放器自己的封面。借用系统封面要求标题明确、歌手署名兼容，双方已知时长差超过两秒则拒绝借用。兼容 feat.、部分合唱署名和网易云括注译名。
- **回归锚点**　CommunityFixesTests.Bug628。覆盖真实 foobar 适配对象与合成快照、迟到封面、网页后缀、歌手冲突、译名、未知时长和不同录音。

### BUG-629｜跨屏松手时恢复首选宽度，桌面胶囊右端可能落到屏幕外

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　透明 WPF 窗口在模拟工作区内从 200% 竖屏拖往 100% 横屏，首选 640 DIP、起始受限为 520 DIP。
- **涉及文件**　GameCapsuleWindow.Motion、CapsuleFlightTests。
- **根因**　跨屏落位先用旧窗口宽度计算，恢复首选宽度后仍沿用旧坐标。下一帧确认只检查左上角。
- **修复**　按目标工作区先估算宽度。应用缩放和宽度后，用实际尺寸、缩放和抓取点重新约束落位，动画终点与确认坐标一致。
- **回归锚点**　CapsuleFlightTests.Bug629。读取窗口实际边界，右端从 2030 回到 1910。覆盖负坐标、100%、175%、200% 和往返拖放。仍缺物理多屏鼠标验收。

### BUG-630｜电脑播放器与网页同开时，滚轮和打开播放器可能选错进程

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　把活跃浏览器、已记住的错误进程和同名显示文字代入播放器进程解析器，正反向检查桌面客户端和网页宿主。
- **涉及文件**　MediaSourceProcessResolver、MediaSourceCompatibilityTests。
- **根因**　品牌别名混列桌面端和网页端。优先选择正在发声的进程或沿用错误记忆时，桌面播放器可能被替换成浏览器。
- **修复**　明确的桌面进程、应用标识及 Chrome、Edge 网页宿主先锁定各自的候选范围。音量、发声判断和窗口激活共用该规则。保留 Apple 辅助进程、网页代理及未知来源的学习行为。
- **回归锚点**　MediaSourceCompatibilityTests.Bug630。覆盖 QQ、Apple Music、Spotify、TIDAL、Qobuz、Deezer、YouTube Music 客户端与网页。未向真实进程发送音量或激活命令。

### BUG-631｜切换音频输出后，旧设备会话使滚轮音量反向跳变或误判静音

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　同一进程在当前设备的活动会话为 80%，旧设备的空闲会话为 20%，原聚合读数为 50%。
- **涉及文件**　ApplicationVolumeService、VolumeOutputChangeTests。
- **根因**　活动标志只用于候选排序，计算音量和静音时仍合并了全部未过期会话。
- **修复**　有活动会话时仅读取活动组的平均音量和静音状态。全部空闲时保留原聚合，应用元数据及写入范围保持原样。
- **回归锚点**　VolumeOutputChangeTests.Bug631。覆盖先后顺序、多个活动会话、全部空闲和混合静音。上述样例读数恢复为 80%。使用模拟会话，未实际切换音频设备。

### BUG-632｜隔离配置运行全量测试时，启动应用搜索用例误报失败

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　普通环境下 BUG-225 的 16 项全过。设置 AFMEDIABAR_DATA_DIR 后同一份程序集有 1 项失败，独立副本的全量测试也出现相同结果。
- **涉及文件**　SettingsJourneyTests。
- **根因**　原断言只接受普通配置的 Windows 入口。BUG-443 已规定隔离配置隐藏该按钮，并将搜索引导至自启说明。
- **修复**　仅修正测试。分别检查普通、隔离、切回普通时的首条结果，并在退出时恢复原环境。未改产品行为或系统自启。
- **回归锚点**　SettingsJourneyTests.Bug632_Bug225、SettingsPersistenceServiceTests.Bug443。简中、繁中和英文均验证普通入口与隔离说明互相切换。两种环境的相关 19 项均通过。

### BUG-633｜网页播放提示可能拖慢任务栏，关闭一个标签页还可能漏掉后面的有效会话

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　当前来源暂停或允许列表为空时，发现网页音乐会在界面线程读取 Windows 媒体目录。浏览器标签页在枚举过程中关闭时，后续会话也可能被跳过。
- **涉及文件**　MediaSessionCatalog、MediaSessionService、PlayerPresenceProbe、YouTubeMusicWebProvider、VerifiedYouTubeMusicFallbackTests、MediaSourceSelectionTests。
- **根因**　播放提示在判断冷却前同步跨进程查询，网页进度和封面核对也可能从界面线程开始读取。先前读取来源标识不在逐项异常处理范围内。
- **修复**　先检查手动选择、冷却和挂起状态。提示只保留一次后台读取，完成时核对当前目录和选择，迟到的提示只允许触发重新核实页面。重连和浏览器事件使旧结果失效。每个标签页单独读一次来源标识，关闭的标签页不影响后续项目。
- **回归锚点**　VerifiedYouTubeMusicFallbackTests.Bug633、MediaSourceSelectionTests.Bug633。模拟挂起并触发 40 次刷新时仍可处理输入。覆盖超过两秒才返回、换连接、手选、关闭标签页和取消。本机只读系统目录三批共 120 次触发，后台实际查询 3 次，界面线程 0 次。没有正在播放的浏览器页面，尚未验收网页实播或故障机冻结。

### BUG-634｜安装包尾段很慢时，断流重试可能与补下载重复请求最后一段

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　全量测试中 BUG-518 的 slow-last-mib 偶发请求 3 次，预期 2 次。固定先开始补下载、再中断原分段的次序后，旧实现在补下载返回前便再次请求了相同的尾部。
- **涉及文件**　UpdateRangeDownload、UpdateDownloadRoutingTests。
- **根因**　尾段停滞时的补下载和原分段断流重试分别启动。前者没有告知后者自己已经接手，后者先启动时也会沿用之前的停滞时长。
- **修复**　同一个分段的重试和补下载共用请求状态。补下载已开始时，原分段等它完成再决定是否续传。普通重试先开始时重新计时。只写入获胜缓冲区，保留原有尝试上限、全屏限速、范围、ETag 和整包摘要校验。
- **回归锚点**　UpdateDownloadRoutingTests.Bug634 和 Bug518。补取最后 1 MiB 成功时，尾段仅发初始和补取两次请求。补取失败才继续请求剩余 1 MiB。另测普通重试先行、同时取消、文件内容和统计字节。测试中的次数只针对最后一段。

### BUG-635｜按 Win 键打开开始菜单可能触发全屏胶囊

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　全屏胶囊回访，按 Win 键也会触发全屏状态。
- **涉及文件**　FullscreenSuspensionPolicy、DisplayMonitorService、MainWindow、TaskbarWindow、FullscreenSuspensionPolicyTests、TaskbarDeadlockAndAutoHideTests。
- **根因**　原判定只排除桌面和任务栏等固定窗口类。开始菜单和搜索面板可能占满显示器，且与普通应用共用窗口类。
- **修复**　全屏候选窗口再核对所属进程。开始、搜索和系统浮层不触发全屏，保留同窗口类的游戏及资源管理器 F11。任务栏、主副屏和通知共用判定。
- **回归锚点**　FullscreenSuspensionPolicyTests.Bug635、TaskbarDeadlockAndAutoHideTests.Bug635。覆盖同类异进程、进程名大小写、未知进程和多个全屏入口。本机读取了实际壳进程，未在游戏中按 Win 键实测。

### BUG-636｜拖出的桌面胶囊进度可拖，但播放和切歌按钮只有移动光标

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　同一用户两次描述，按一例计。版本和播放器未提供。隔离桌面复现了相同表现。
- **涉及文件**　GameCapsuleWindow、GameCapsuleWindow.Pickup、CapsuleCardGestureTests。
- **根因**　浮窗内的任务栏控件不直接接收鼠标，只有进度条有独立命中区。播控与窗口拖动共用按下、捕获及定时跟踪。无法读取全局指针或捕获失败时会漏掉点击，按钮也会显示为可移动区域。隔离桌面另观察到落地瞬间 WPF 已展开，但 Windows 仍按延迟合成的小唱片判断命中，按钮点击可能穿透。
- **修复**　按三个可用按钮的实际边界提供手形光标和独立点击路径。只在同一按钮松手时触发原有命令一次。移开、切歌、禁用、取消或切换模式后丢弃此次按下。提起期间只在最终胶囊轮廓内保留极低透明度的底层，落地前整个窗口仍穿透，过渡结束即移除。保留独立进度拖动、两侧缩放和空白处移动。
- **回归锚点**　CapsuleCardGestureTests.Bug636。隔离 WPF 输入下，旧路径三个按钮回调均为 0，进度回调为 1。候选在 280、384、640 DIP 下逐个单击各触发一次，进度仍为一次。覆盖快速点击、按住后松手、切歌再切回、同名不同录音和失效后恢复。没有驱动真实播放器，待原机复测。

### BUG-637｜全屏允许交互时仍不能挪动胶囊

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　游戏全屏时希望调整遮挡位置，同时保留按钮操作和鼠标穿透。
- **涉及文件**　GameCapsuleWindow、StringsZhHans、StringsZhHant、StringsEn、CapsuleCardGestureTests。
- **根因**　全屏时只转发播控，其余按下均被忽略。
- **修复**　沿用全屏点击开关。开时拖封面或文字可在本屏内移动，按钮仍独立。不开启缩放、跳转、跨屏甩出或进入专注。关时穿透。切换前台、禁用交互、Esc 或丢失捕获会取消拖动，不把位置写入永久设置。
- **回归锚点**　CapsuleCardGestureTests.Bug637。覆盖边界、负坐标和取消恢复。旧分层帧可能在两次计时器回调之间改回窗口位置，松手后在绘制前也比对坐标，仅有偏差时纠正。原有 14 次计时结束、开始新拖动、模式改变或窗口关闭就取消监听。隔离桌面模拟 15/15 通过，含 240 档 11 组。真实游戏仍待验收。

### BUG-638｜展开卡片平面歌词切行时跳字，双语新行易在边缘露出半行

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　希望展开卡片逐句平滑滚动。双语边缘裁切见本轮开发中间版本。
- **涉及文件**　TaskbarFullPanelWindow.LyricMotion、CapsuleBackgroundAndLyricMotionTests。
- **根因**　平面模式切行固定偏移 5 DIP，与实际行距不一致。双语行高较大，直接把新行从外侧平移会露出半行。
- **修复**　相邻行前进或回退时，共有行按实际行距一起移动并减速停稳。留出空间后再淡入新行。短句缩短时长，保留减少动态效果、跨段跳转和 3D 滚轮的已有行为。
- **回归锚点**　CapsuleBackgroundAndLyricMotionTests.Bug638。检查正反方向、位置单调性和入场位移。复核 192 DPI 单语前进、双语前进及回退各六个动画采样点。

### BUG-639｜任务栏播控收到按下和松开却未发出点击

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　旧版 Win11 25H2 网易云左下角暂停偶需点两次。复核发现另一条可达的丢点击路径，尚不能确定与该用户同因。
- **涉及文件**　TaskBarMediaControl、TaskbarTransportClickTests。
- **根因**　隔离桌面下控件收到按下和松开，但 WPF 未捕获鼠标，也未产生 Click。贴边与普通布局均可观察到，未证明位置或播放器是原因。
- **修复**　只对静止及悬停布局的上一首、播放暂停、下一首保留本次未捕获的按下。原生获得捕获或触发点击即清除。仅同一按钮内有效松手才补发一次，移出、禁用、换曲和组合滚轮抑制均不补发。
- **回归锚点**　TaskbarTransportClickTests.Bug639。两种布局使用模拟媒体回调均验证首次暂停、再次播放。未使用真实网易云，原机是否还需第二次点击待复测。

### BUG-640｜Spotify 开播后补全专辑或时长，当前同步歌词消失

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　DBG-001。暂停时有歌词，播放后显示「暂无同步歌词」。文案来自专注页，报告者的具体曲目和界面尚未确认。
- **涉及文件**　MediaSnapshotBuilder、MediaSnapshotBuilderLyricsTests。
- **根因**　模拟可复现一条路径。首次媒体快照缺少专辑或时长，开播补齐后查询键改变，等待新结果或未命中时原有歌词被清空。尚未确定报告者遇到的是同一原因。
- **修复**　仅对 Spotify 桌面版的同一会话、来源、曲名和歌手，在已知专辑与时长相容时沿用满分同步歌词。继续正常查询，新结果可替换。沿用内容不写入新录音缓存，切歌、重置或已知版本不同就清除。
- **回归锚点**　MediaSnapshotBuilderLyricsTests.Bug640。覆盖桌面及商店标识、异步替换、查无结果、切换会话或来源、同名不同版本、弱匹配和无时间轴文本。本机 Spotify 桌面版实播，候选快照与歌词服务从暂停到播放连续 25 次读到 65 行同步歌词，恢复原进度与关闭状态。本次开播前专辑与时长已齐，未覆盖报告者的原曲、错误现场与完整专注页。

### BUG-641｜赞赏页中文小字使用半像素字号和未打包的中间字重

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　DBG-007、FEAT-006。复核设置页的中文细字与透明表面排版。
- **涉及文件**　SponsorPage.xaml、StringsZhHans、StringsZhHant、SponsorTreatContrastTests。
- **根因**　赞赏正文含 11、12.5 和 19.5 DIP，部分标签请求字体包没有的 SemiBold。页面依赖宿主排版设置，独立呈现时不保证与感谢页一致。
- **修复**　赞赏区使用整数字号和内置字重，正文最小 12 DIP，显式启用布局取整、Ideal、Grayscale 和 Animated。精简简繁中文署名说明，保留 16 字限制、可用符号和隐私提醒。不替换全局字体，不修改支付入口和收款图。
- **回归锚点**　SponsorTreatContrastTests.Bug641。覆盖页面排版选项、标签和提示正文。组合工作区离屏核对赞赏与感谢两页的中英文、两种主题、两种宽度和四种 DPI。不同实体屏幕的观感仍有差异。

### BUG-642｜官网标记指向旧版，浏览器下载中断后难以继续

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　FEAT-014。首次安装与升级体验检查。旧官网结构化数据包含过期版本。新增下载流程在慢代理实测中也曾在 10% 中断。
- **涉及文件**　website/index.html、scripts/verify-downloads.mjs、DownloadSection、PackageActions、verifiedDownload、download.css。
- **根因**　搜索引擎读到的版本与构建时核验的安装包分离。单一路径缺少页面内恢复。慢线路请求大块数据时，丢包等待会挤占其他下载机会。
- **修复**　构建时用正式包更新元数据。兼容的 Windows 浏览器点击快速下载才请求既有加速源。按速率切分缺口，逐块核对响应范围与总长，暂停或断线在原标签页继续，接近结束时优先使用验证过可传输数据的线路。全包校验失败时丢弃内容。保留 GitHub 直链、复制与手机转电脑入口，网盘入口受版本检查约束。
- **回归锚点**　InstallerPrerequisiteTests.Bug642、website/scripts/verified-download.test.mjs。覆盖慢速分片、同时暂停、尾部断流、错误范围、伪装网页、损坏和重试。真实浏览器在本机系统代理下完整校验 V2.0.13 用时 271.081 秒。带宽与外部节点有波动，未保证一分钟。

### BUG-643｜首次安装时一个组件下载失败会影响另一个，文件存在也不能证明下载完整

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　FEAT-014 离线安装排查。未收到运行损坏组件的实机报告。
- **涉及文件**　installer/AFMediaBar.iss、VerifyMicrosoftComponent.iss、InstallerPrerequisiteTests。
- **根因**　两个缺失项共用下载队列，并以临时文件是否存在决定后续处理。下载异常、中止或返回内容不完整时无法据此确认结果。
- **修复**　向导提供离线选项，按组件独立记录成功，用户中止退回准备页。只启动下载完整、通过 Windows 信任验证且签名者为微软的文件，验证到启动之间保持只读文件锁。静默升级不下载组件。
- **回归锚点**　InstallerPrerequisiteTests.Bug643。Inno Setup 6 本机编译，官方 VC++、WebView2 文件验证通过，其他签名者、无签名、残缺、缺失均被拒绝。中英文向导在回环模拟中覆盖首项失败、离线、静默、无需补装。未运行微软安装程序。

### BUG-644｜更新停在尾部，连续换线失败后会重复请求同一块已收到的字节

- **版本 / 提交**　V2.0.13 后续候选，未发布。
- **来源**　FEAT-014。真实 V2.0.13 全包日志出现 98% 到 99% 等待超过 8 秒，另一次末块跨线路重试后从头读取。
- **涉及文件**　UpdateRangeDownload.cs、UpdateDownloadRoutingTests.cs。
- **根因**　最后一块早期速度掩盖后续停顿，超过 2 MiB 的缺口也无法及时转交。下一轮调度重新创建分片时丢弃了已经校验范围与强 ETag 的前缀。
- **修复**　每次只观察最近一段进度。只有其他线路已成功传输时，才允许对较大尾块启动一次补救。复用同一分片缓冲和已收到的前缀，不增加重试预算，不放宽大小、区间、强 ETag 或整包 SHA-256 检查。
- **回归锚点**　UpdateDownloadRoutingTests.Bug644、Bug634 和 Bug518。覆盖高速突发后停顿、单一来源、不同来源、第四次请求起点、失败上限、取消及备用请求竞争。先复现原缺陷再验证修复。

### BUG-645｜网页首装和更新缺少受控的国内直连，起速后持续低速换线过晚

- **版本 / 提交**　V2.0.13 官网与镜像配置已发布（dd131d1、d462d38），客户端提速逻辑仍为本地候选。关联 FEAT-014。
- **复现**　同一个 127,644,185 字节的安装包，网页多线下载曾用 223.8、234.6 秒。第三方线路响应快不代表能持续传输。对公开 CNB 参考附件带网站 Origin 请求得到 403，而匿名直链和分段读取可用。
- **根因**　旧发布流程仅分发 GitHub 附件。每个 GitHub 包展开三条加速链接，不预留席位时会占满四个试读位。全程均速也会掩盖开头突发后持续低速。
- **修复**　保留 GitHub 更新清单与摘要。可选镜像只同步正式版四个附件，匿名完整复核后才增加 CNB 下载地址。官网把原生直连和页面内校验分开。附件由当前标签交给浏览器下载，避免新开空白页。候选客户端同时保留两个直连，按本机地区和成功记录排序。网络传输满十秒后检查最近三到四秒，低于 100 KiB/s 且已有可用快线时才允许提前交接，限制已接收量并保护接近完成的下载。CNB 的对象校验标记不跨站发送。失败保留原线路和整包校验。
- **网页切换**　多线任务进行时改点同一包的 GitHub 或 CNB 直链，会暂停本页任务并保留断点。修复快速暂停时进度仍显示 0 的问题。实测切换前后活动分片数从 5 降为 0，继续时每个分片从首个未接收字节开始。浏览器原生下载与网页多线下载各自维护进度。
- **回归锚点**　UpdateDownloadPolicyTests、UpdateDownloadRoutingTests、DeliveryBoundaryTests 的 Bug645，tests/cnb-release.test.mjs 及官网实测。无配置不显示镜像。CNB 账号写入、Melos 实际镜像下载、不同运营商速度仍待验证。

### BUG-646｜专注歌词氛围重开后丢失

- **版本 / 提交**　V2.0.13 后的本地候选，未发布。对应 DBG-011、FEAT-017。
- **复现**　进入全屏专注，选「纯净」或调整逐行、模糊和笔触，关闭专注后重新创建窗口。
- **根因**　页面只把氛围写到内存，新的浏览器实例会重新读取场景默认值。
- **修复**　只在用户主动选择时保存歌词特效、逐行模式、模糊与笔触。还原时逐项验证。没有选过氛围时允许场景提供默认值，仅改笔触不会锁定场景。首次进入继续用「灵动」。存储不可用时当次操作仍有效。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug646、tests/focus-interface.test.mjs。隔离的同一数据目录启两次 WebView2，首次选「纯净」，第二个进程仍选中「纯净」，并能改选其他预设。

### BUG-647｜QQ 音乐多歌手日文读音导致选到罗马音或空歌词

- **版本 / 提交**　V2.0.13 后的本地候选，未发布。对应 DBG-012、[GitHub #31](https://github.com/Yourkaikai/Melos/issues/31)。卡片翻译入口对应 FEAT-018。
- **复现**　由 QQ 歌曲详情组合显示名。My Soul, Your Beats!（706676，275 秒）和君の文字（104921965，355 秒）包含两段厂牌署名与主唱，括号附假名。修改前 QQ 原生提供器两首均未命中。反馈者的原始会话和自选歌词源未知。
- **根因**　检索时整串处理歌手，录音核验没有单独比对每位歌手的读音，曲目详情只保留一种歌手拼写。其他曲库仅署主唱时会被当成少了合唱成员。
- **修复**　分开比对歌手名与显示名，专辑名容忍斜杠两边的空格。平衡模式只对唯一、已核对整组歌手与专辑且时差小于 1.5 秒的录音容忍曲序不同。多个录音仍需消歧。网易云、酷狗仅对已验证的 VISUAL ARTS / Key Sounds Label 双厂牌与单一主唱，要求原题、主唱、同专辑和不足一秒时差，至多给平衡分。保留原有版本、普通合唱、精确模式和手选来源限制。
- **回归锚点**　QQMusicDesktopCatalogTests.Bug647、LyricsRecordingSearchTests.Bug647、FullPanelPresentationSettingsTests.TranslationShortcut。默认流程两轮八次命中正确 QQ MID，日文、逐字和译文分别覆盖 37/37、43/43 行。模拟 QQ 缺席后两曲实取网易云译文。酷狗单源有超时，未按成功计。

### BUG-648｜酷狗单源超时，逗号后的空格导致同一录音的逐字歌词被过滤

- **版本 / 提交**　V2.0.13 后的本地候选，未发布。接续 DBG-012 / BUG-647。
- **复现**　仅启用酷狗，带中日文别名的《My Soul, Your Beats!》《君の文字》原先约 3.1 秒均返回空。放宽搜索时限后，第一首已找到录音，但其同一文件哈希下的歌词标题写成 `My Soul,Your Beats!`，所有候选仍被拒。
- **根因**　冷连接和系统代理的等待计入曲库搜索，原窗口不够完成检索。查歌词和下载使用分离的连接池，叠加三段串行等待。标题比较未兼容逗号后的空格。
- **修复**　酷狗曲库检索窗口 6 秒。优先主唱及专辑，已核对时长和译名的专辑不再重复检索。候选检索与 KRC 下载共用同源连接，限制候选响应体，保留取消与超时。仅在同一哈希内统一逗号空格，保留歌手、时长、版本约束。自动取词未命中时允许酷狗用剩余总预算，有其他可用结果仍按普通窗口收尾。保留 15 秒总限和自定义预算。
- **回归锚点**　KugouShareLyricsTests、LyricsProviderCandidateTests、LyricsRecordingSearchTests、LyricsServiceBudgetTests 的 Bug648 场景及 LyricsShareAndHttpHygieneTests。两曲各三轮和两份简化元数据，真实接口 8/8 返回逐字原词。《君の文字》的酷狗候选无译文。

### BUG-649｜QQ 音乐连续播放时校时可能让歌词短暂回到上一句

- **版本 / 提交**　V2.0.13 后的本地候选，未发布。对应 DBG-004 中可复现的时钟回退，长时间卡在同一句仍待原机确认。
- **复现**　QQ 音乐 22.93 播放时只读采样 75 次，按前一帧与新采样时刻回放，60 Hz / 240 Hz 分别出现 6 / 31 次位置倒退。另构造旧位置变化 0.01 秒但时间戳前进 1 秒的心跳，可回放同一行。
- **根因**　连续播放时，旧逻辑仅对完全相同的位置沿用锚点。轻微偏差会被当成有效校时，歌词边界可能被反向跨过。实机未复现用户描述的持续卡顿，不能据此认定全部原因。
- **修复**　只稳定连续播放的显示时钟。原始采样仍保留。小幅向后校时不再回退，明显滞后的近重复位置沿用原锚点。暂停、恢复、已确认的跳转、切歌和大幅回退仍采用播放器报告。
- **回归锚点**　QQMusicPlaybackMonitorTests.Bug649、Bug121 和 Bug624。相同数据回放两档均为 0 次回退。另一次真实播放只读采样 75 次无停滞。

### BUG-650｜激活任务栏后，独立停靠胶囊可能暂时落到任务栏后面

- **版本 / 提交**　V2.0.13 后本地候选。对应 DBG-013、GitHub #34，未发布。
- **复现**　Win10 22H2 反馈先点桌面再点任务栏，磨砂任务栏盖住胶囊约一秒。隔离桌面让外部进程将模拟任务栏移到胶囊之前，窗口矩形保持不变，可触发同类掉层。
- **根因**　独立窗口不再自动继承父窗口的前后顺序。仅层级改变时，原布局事件过滤会忽略焦点变化，恢复可能等到下一次定位轮询。反馈机上的具体事件序列仍待验证。
- **修复**　限定任务栏进程和线程，监听任务栏激活、显示、排序和自身或子窗口焦点。合并后异步复核原停靠对象与可见性，仅对齐任务栏层级。保持不激活、不移动、不常驻最顶层，解绑时释放钩子。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug650、TaskbarDockRequestTests.Bug558。Win11 隔离桌面两档两轮共 12 次恢复为 11–32 ms，不等同于 Win10 真机数据。

### BUG-651｜Win10 独立停靠时，展开卡片的旋律停在固定形状

- **版本 / 提交**　V2.0.13 后本地候选。对应 DBG-014、GitHub #33，未发布。
- **复现**　普通动效下从独立停靠胶囊打开无歌词卡片，播放和暂停只切换两种轮廓。
- **根因**　独立停靠为减轻首帧负担而采用的装饰动效策略同时关闭了音频可视化循环，导致每次刷新只调用 SetReducedMotionPose。
- **修复**　旋律内容依据系统、性能档和卡片动效偏好独立决策。首帧后才恢复采样，继续服从帧率上限、高对比度、隐藏和关窗停帧规则，装饰层保持精简。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug651。隔离桌面使用变化的模拟频带，VelvetFilaments 和 FrostedCadence 均出现多种不同峰值。Minimal 不启动连续采样。

### BUG-652｜从任务栏展开卡片只剩淡入，缺少从胶囊方向放大的过程

- **版本 / 提交**　V2.0.11 的 BUG-553 防卡死措施引入。对应 DBG-015、GitHub #32，本地候选未发布。
- **复现**　正常动效下点击任务栏胶囊，窗口出现时没有原来的放大感。普通和独立停靠均可走到此分支。
- **根因**　窗口过渡有意降档，入口也据此把初始缩放直接设为 1。与 BUG-651 的持续采样问题分属两条路径。
- **修复**　保留固定的原生窗口尺寸与不抢焦点策略。首帧完成后以实际锚点为中心，仅缩放内容，默认从 91.5% 到 100%，不恢复动态裁剪。零强度、精简及关闭动效时保持原尺寸。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug652、Bug553。隔离桌面检查两个停靠方式的缩放中间帧、结束比例、裁剪为空与关窗退订。

### BUG-653｜亮黄封面泛棕、粉色歌词变暗，展开卡片暗斑横穿阅读区

- **版本 / 提交**　V2.0.13-test.3 复现。对应 FEAT-024，本地候选 V2.0.13-test.7，未公开。
- **复现**　默认卡片用高亮度黄色、粉色封面或带暗绿反光的暖色照片。播放时观察当前行、逐字高亮和进度条上方的暗斑。
- **根因**　高彩度亮黄走深色投影，浅粉底的字按深色墨水再次压暗。深色椭圆同时改变位置、宽高、倾角与浓度。叠加亮光后，未唱字的实际对比度可能低于单独色点检查值。
- **修复**　结合颜色面积与整图明度区分暖色照片、金黄和青柠。根据作者对云朵浅粉的补充，test.7 让浅粉背景延续到整张卡片，偏白的浅粉歌词与歌名通过玫粉柔边分隔。专注配色继续用实色。深色移至右下，固定形状、限制位移。深浅换色同步更新文字与背景，为亮光叠加保留对比余量。
- **回归锚点**　PanelColorFieldPolicyTests.Bug653 系列覆盖浅粉、黄、青柠、白、暗照片、动效范围与连续性。另以 22 个样本离屏取样，检查动态背景和当前行三种字色。独立停靠下水纹与极光的 DBG-017 不在此修复内。

### BUG-654｜独立停靠时水纹与极光静止，调节强度后背景停止更新

- **版本 / 提交**　V2.0.13-test.4 复现，DBG-017，本地候选 V2.0.13-test.9。
- **复现**　播放歌曲并展开卡片，分别选择水纹和极光。独立停靠时从第一帧开始静止，普通停靠调节强度或切换材质后也可能停住。
- **根因**　背景沿用窗口过渡动画的降档结果。临时停播还走了关窗的资源释放路径。
- **修复**　与旋律共用内容动效策略，调整偏好和短暂停播时保留背景资源。继续遵循高对比度、减弱动效、功耗与显示状态。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug654。Win11 隔离窗口检查两种停靠的初开、强度、切换、暂停与重开。Win10 的实际显示仍需原机回测。

### BUG-655｜网易云切歌后封面与喜欢状态慢一首

- **版本 / 提交**　DBG-010，反馈客户端 3.1.41，本地候选 V2.0.13-test.9。
- **复现**　切歌先收到新歌名，歌曲编号、缩略图或客户端红心稍后才更新，快速往返切换。
- **根因**　短暂沿用的旧编号会命中上一首的缓存，旧收藏读取也可能晚于切歌到达。
- **修复**　曲名与目录信息矛盾时先隔离旧编号及图片。换曲边界补查一次元数据，按录音和操作次序复核红心，避免迟到的读取覆盖新状态。
- **回归锚点**　NetEaseMediaProviderTests.Bug655、NetEaseFavoriteRecordingTests、QQMusicFavoritePolicyTests。用错序快照回放歌曲往返切换，未在 3.1.41 客户端实际增删收藏。

### BUG-656｜开音频增强后默认输出采不到频谱

- **版本 / 提交**　DBG-016，Win11 部分输出设备，本地候选 V2.0.13-test.9。
- **复现**　播放器有声音，系统输出采样长时间无信号。关闭音频增强后恢复。
- **根因**　仅依赖默认输出，部分设备的回环采样可能失效。原反馈设备的驱动原因未定。
- **修复**　系统支持进程采样且只有一个受支持的活动非静音播放器时，在持续无信号或设备失败后尝试该进程。排除浏览器和多实例歧义，暂停、息屏及设备切换释放资源。
- **回归锚点**　SpectrumCancellationTests.Bug656。Win11 模拟默认输出失效，实际 QQ 音乐信号可经备用路径读取，未更改系统音频增强。

### BUG-657｜纵向任务栏空间足够仍隐藏歌名或挤压封面

- **版本 / 提交**　FEAT-009，GitHub #29，本地候选 V2.0.13-test.9。
- **复现**　左、右侧任务栏使用不同宽度和缩放，检查短中文歌名、末行孤字与窄栏封面。
- **根因**　固定宽度门槛和主副行高度估算未反映实际可用空间。
- **修复**　按可用宽高测量文字，优先保留主行，再决定副行和换行。过窄时按比例保留封面。
- **回归锚点**　SettingsPersistenceServiceTests.VerticalSpace 的 Bug657 系列与离屏纵向样例，未覆盖 Surface 实机触屏。

### BUG-658｜展开卡片操作停留后消失，旋律和缩放提示遮挡内容

- **版本 / 提交**　V2.0.13-test.8 复现，本地候选 V2.0.13-test.9。
- **复现**　鼠标停在卡片超过 1.35 秒，再试无歌词、双语间奏、长标题和调整大小。
- **根因**　共用空闲计时器隐藏全屏、翻译与设置，独立定位的旋律按钮占用了相同区域。比例提示只避开了部分图标。
- **修复**　停留时保留必要入口，移出后淡出。键盘聚焦和菜单展开持续可见。有翻译或可切换旋律时按需显示，固定最右侧的全屏与设置。缩放提示优先放在封面，无封面时为百分比预留空间。
- **回归锚点**　FullPanelResizeTests.Bug658、FullPanelResizeTests 的八向缩放检查。隔离 WPF 验证停留、焦点、中心命中、译文切换、间奏与缩放。

### BUG-659｜应用发布信息、支持入口和图标来源不一致

- **版本 / 提交**　FEAT-003，本地候选 V2.0.13-test.9。
- **复现**　核对程序属性、安装器、致谢入口、桌面与托盘图标以及中英文许可标识。
- **根因**　部分产品名称、贡献数据和图标仍分别从旧来源取值，自动徽标只识别到随附代码的 MIT 声明。
- **修复**　发布、反馈与贡献者归属统一为 Yourkaikai/Melos。使用作者选定的 V4B，桌面快捷方式保留箭头留白。旧安装标识、用户数据及第三方版权许可继续保留。
- **回归锚点**　DeliveryBoundaryTests.Bug659、CreditsSourcePolicyTests.Bug659、CreditsCacheStoreTests、AppIconTests，另核对真实产物与快捷方式。

### BUG-660｜卡片设置里旋律选项藏在歌词页下方，控制页大量留白

- **版本 / 提交**　V2.0.13-test.9 本机复现，本地候选 V2.0.13-test.10。
- **复现**　从展开卡片的齿轮进入设置，分别切换歌词和控制。在 396 × 473 的常用窗口中，歌词页要向下滚约 210 才能看到两组旋律样式。
- **根因**　文字预览、校时和两组动效选项共用一页，动效强度却另放在控制页。未选圆点时还展示位置开关与说明。
- **修复**　样式页保留布局与材质，歌词页集中预览、语言与校时，控制与动效页集中显示内容、强度、间奏及无歌词旋律。仅显式选择圆点时显示位置开关。保留已选值、键盘导航和受限空间的滚动入口。
- **回归锚点**　QuickPanelTests.Bug660 检查页内控件归属和两组样式的 25 种组合。隔离窗口逐页切换、比较滚动范围，并验证关闭圆点后再开启能恢复原选择。

### BUG-661｜音频回收测试退出时偶发中断整个测试进程

- **版本 / 提交**　V2.0.13-test.10 最终复查时，测试主机在 3,878 项后中止。影响测试代码，未发现同一异常出现在日用程序。
- **复现**　连续读两档频谱，重置、等待闲置释放，再读取后立即结束测试。采集线程可能在测试函数返回之后才调用最后一次释放回调。
- **根因**　测试提前关闭 AutoResetEvent，后台线程再通知时抛出 ObjectDisposedException。两次过近的通知也可能合并。日用版的释放回调为设备清理，不依赖该测试事件。
- **修复**　按次数记录重置、闲置和退出通知，显式核对第三次释放与停止后的读取。保留采集线程异步退出，避免等待声卡驱动阻塞界面。
- **回归锚点**　TaskbarStallTests.Bug459_IndependentBandCountsSurviveResetAndIdleRelease 新增 BUG-661 分类及退出检查，与慢采样测试成对复测。

### BUG-662｜跨屏落位测试把模拟屏宽当成真实窗口上限

- **来源**　发布前两台 Windows 构建机在 BUG-629 的最后一步均返回左右边界 858、1902，其余 4,306 项通过。本机给透明窗口设置 1,044 像素宽度上限后得到同一结果。
- **根因**　测试向窗口传入 175% 的模拟工作区。640 个逻辑像素换算为 1,120 像素，但实际窗口仍受宿主桌面约束。两种情况下右侧都正确保留了 18 像素间距。此前断言混淆了模拟目标和实际窗口宽度。
- **修复**　纯布局固定检查 1,120 像素与 782～1902 边界。实际 WPF 窗口在桌面可容纳时核对完整宽度，所有环境另测 1,044 像素受限窗口的 858～1902 边界、抓取点、首帧和稳定帧。保留 100% 与 200% 往返，不修改应用代码。
- **回归锚点**　CapsuleFlightTests.Bug662_MaximumWidthFitsTheSyntheticDestinationBeforeNativeLimits、Bug629_CrossScreenDropFitsTheRestoredWidthAndKeepsTheGrip。

### BUG-663｜从发布页的独立源码包运行官网回归测试时缺少输入

- **复现**　V2.0.15 的独立源码包可以构建应用。全量测试 4,307 项通过，BUG-642 读取官网模板时找不到文件。同一标签完整仓库通过 4,308 项。
- **根因**　官网回归新增了三个文件依赖，源码打包脚本仍只收录两份网站构建脚本。完整检出包含这些文件，未暴露缺口。
- **修复**　将官网模板、下载校验实现和操作组件逐个列入必需输入。打包前确认文件存在，继续只收录测试所需的网页文件。已发布的 V2.0.15 附件保持原样，复现该版完整测试请取相同标签的完整仓库。
- **回归锚点**　DeliveryBoundaryTests.Bug377_SourceArchiveCarriesTestInputsWithoutPrivateDirectories、InstallerPrerequisiteTests.Bug642_ReleaseSiteUsesTheVerifiedInstallerForCrawlersAndBothDirectFallbacks。解压新生成的源码包后在独立目录构建并运行全量测试。

### BUG-664｜任务栏自动停靠时胶囊的边缘光被屏幕裁切

- **复现**　Windows 11 居中任务栏，175% 缩放，开启边缘光，普通胶囊自动停靠。启动后主体左侧只有 10 像素，18 像素的边缘光向屏幕外伸出 8 像素。
- **根因**　图标避让使用的 6 DIP 最小间距也作为自动停靠的最终间距。即使任务栏有充足空间，胶囊仍紧贴可用区边界。
- **修复**　自动停靠在屏幕端点时优先留出 12 DIP。先按原规则选空位和确定宽度，再用剩余空间补足间距。动画裁剪使用相同定位规则。保留图标间隙、拖动位置和左下角模式，不改存档。
- **回归锚点**　Stage4TaskbarOverhaulTests.Bug664_AutoClearsTheRimAtBothScreenEdgesAcrossMonitorScales、Bug664_CrowdingConsumesOnlyTheSpareInsetAndKeepsThePaintEnvelope、Bug664_NoExtraGapAtIconsOrOnManualAndCornerPlacements。175% 下自动停靠距边 21 像素，空位仅余 4 像素时距边 14 像素，贴角模式仍从 0 开始。

### BUG-665｜任务栏有空间时，自动宽度仍遮住长歌词

- **复现**　GitHub #36，Win11 与网易云。在宽任务栏上选择自动宽度并播放长句。原控件在有足够余量时仍只请求 360 DIP。
- **根因**　TaskBarMediaControl 测完主行和译文的宽度后，额外把包含封面、频谱和按钮的总长度限制为 360 DIP。宿主无法在空位变大时恢复完整请求。
- **修复**　保留完整内容请求，交给任务栏现有的安全区、图标避让与边距逻辑裁定。固定宽度、贴角与空间不足时的滚动行为保持原规则。
- **回归锚点**　FixedWidthLyricLayoutTests.Bug665_AutomaticLyricsRequestTheWholeWiderRowAndRecoverAfterAHostClamp。覆盖单行、宽译文、320 DIP 限宽后恢复和切到短句。隔离双进程 WPF 中文、英文实测约 525、510 DIP。待 #36 原机确认。

### BUG-666｜国内直连下载时更新进度标为 GitHub 直连

- **复现**　更新日志显示下载地址为 cnb.cool，进度旁却显示 GitHub 直连。切换下载来源后也可能显示旧名称。
- **根因**　UpdatePresentationPolicy 把每个未标记为加速的地址都当作 GitHub。
- **修复**　根据当前下载源的完整主机名选择简中、繁中和英文文案，保留加速线路说明，未知直连域名显示自身。下载策略与校验流程不变。
- **回归锚点**　UpdateDownloadRoutingTests.Bug666_StatusUsesTheActiveDownloadHostAfterFallback。覆盖 CNB、GitHub、加速、空来源和相似域名。

### BUG-667｜点击任务栏空白处时独立胶囊短暂落在磨砂层后方

- **复现**　GitHub #35、#34，Win10 22H2。V2.0.15 录屏约 7.10 至 8.53 秒间胶囊被任务栏遮住。
- **根因**　独立窗口依赖前台、焦点和层级事件校正顺序。任务栏在按下后才抬高且未再发送这些事件时，只能等后续定位。已在模拟宿主复现漏事件条件，原机的事件序列未知。
- **修复**　复用鼠标按下通知。只在指针落入该屏任务栏时排队校正，并合并一次 48 毫秒后的复核。沿用当前绑定、全屏、自动隐藏、拖动与可见性保护，不激活窗口，不增加常驻轮询。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug667_IndependentPressChecksOrderAfterShellProcessingEvenWithoutFocusEvents。隔离双进程撤掉通知，在按下前或稍后覆盖胶囊均恢复。待 Win10 实机回测。

### BUG-668｜点击任务栏胶囊后展开幅度小，收起只剩淡出

- **复现**　GitHub #35、#32。对比 V2.0.10 与 V2.0.15，后者展开很快接近全尺寸，收起没有往胶囊缩回的过程。
- **根因**　展开仅保留 8.5% 缩放，收起仍只看任务栏的轻量过渡策略。反向操作时首个缩放时钟也可能尚未走过第一帧。
- **修复**　正常动效按同一胶囊锚点、同一强度等比展开和收回，最大强度在 76% 与 100% 间变化。从当前帧反向并替换旧时钟。维持固定原生窗口与无动态裁剪，保留系统减少动效、低性能与强度设置。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug668_TaskbarGrowthAndCollapseShareAPivotAndRespectReducedMotion。挂接与独立宿主实测打开、收回、反向重开、关闭释放渲染和模拟波形连续变化。待 Win10 原机观感确认。

### BUG-669｜点击展开前，卡片准备期间任务栏的响应状态可能已改变

- **复现**　DBG-020 后续防护。Win11 有点击卡片时连带任务栏失去响应的反馈，版本及首个停顿点待查。隔离进程可以在准备样式时让模拟任务栏停止处理消息。
- **根因**　原有最后一次探测在应用设备模板、封面效果与入场初始值之前。此时宿主仍可能变慢或失去响应，先前的回执无法覆盖这段时间。未复现反馈机的永久卡死。
- **修复**　在隐藏状态先完成样式准备，再异步复核当前任务栏、请求、显示器和前台。拒绝时释放未显示的卡片，记录宿主类型与所处阶段。保留点击不抢焦点以及 Win11 停靠偏好。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug669_ClickValidatesTheHostAfterTheLastColdVisualWork、Bug553_AFreshParentReplyIsRequiredAfterConstructionAndBeforeActivation。隔离双进程在初始缩放回调里让模拟任务栏停顿 950 毫秒，挂接和独立路径均在约 400 毫秒内拒绝显示，UI 计时器持续运行，恢复后可再次展开。DBG-020 继续等现场证据。

### BUG-670｜胶囊界面停顿时，任务栏处理焦点和点击也要等它恢复

- **复现**　DBG-020，关联 DBG-006、DBG-009。Win11 隔离桌面用另一进程模拟任务栏，旧版默认停靠，主动让胶囊持有焦点。分别在持有焦点、兼有鼠标捕获和卡片首帧暂停 Melos 界面线程 1250、1200、1650 毫秒。模拟任务栏处理焦点、点击和回执分别用了 1250、1203、1657 毫秒。
- **根因**　跨线程父子或所有者关系会让 Windows 关联输入队列。挂入 Explorer 的任意一块屏幕都可能连带影响同一界面线程，先探测一次宿主不能覆盖稍后的停顿。此实验确认了连带等待机制，尚未定位反馈机上最初的停顿。
- **修复**　所有屏幕统一使用本进程顶层窗口，移除跨进程挂接和设置入口。只接受无所有者或同线程且无上级的本地所有者。先设空区域，再按任务栏定位，仅放开胶囊所需区域，禁用或恢复环境时立即撤回。点击展开不主动抢焦点，准备后仍检查任务栏响应。动效预算与停靠方式分开。诊断增加模板、快照、设置与展示前复核阶段。
- **回归锚点**　TaskbarDockRequestTests.Bug670_DockingHasNoShellReparentOrPreferenceBypass、TaskbarOwnerRecoveryTests.Bug670_MultipleMonitorsStayIndependentWhenOneTrayDisappears、TaskbarDeadlockAndAutoHideTests.Bug670_IndependentPlacementUsesTheCurrentScreenRectWithoutStealingFocus、SupportDiagnosticsTests.Bug670_ReportsWhichOpenStageStalledWithoutIncludingArbitraryLogText。隔离双进程 60、240 帧复测，模拟任务栏均在 Melos 恢复前处理完点击。60 帧强制停顿 6.3 秒期间，胶囊外四次追加模拟点击的回执均在 16 毫秒以内。仍待原机复测。

### BUG-671｜闲置后首次点击胶囊，同步等后台回收占用的进程锁

- **复现**　DBG-020，关联 BUG-558、569。Win11 隔离桌面，模拟 6 分钟无媒体活动、11 分钟无用户输入，按实际策略进入 Idle。让后台持有回收器的进程锁 2900 毫秒，60 帧首次点击等了 2902 毫秒才派发。30 帧同样会等锁。只经过关卡 15 秒的浮层回收、未进入 Idle 时，点击不经过这段恢复。
- **根因**　取到界面线程栈，ResumeOnPanelInput → Apply → Restore → TrySetMemoryPriority 在 Monitor.Enter 等待。计数器读取和归还工作集共用这把锁。卡顿告警也会被同一把锁挡住。实验主动制造锁竞争，无法由此断言原机的锁被谁占用、有多久。
- **修复**　界面线程保留参与者和定时器的档位通知。进程优先级、EcoQoS 和内存采样交给现有后台串行队列，以最近一次档位为准。息屏任务在读取计数器后、压缩后和归还工作集前复核是否过期。告警取不到锁也能写出阶段。
- **回归锚点**　MemoryPrunePolicyTests.Bug671_ClickAndPowerChangesNeverWaitForTheProcessLock、Bug671_WakeDuringCounterReadCancelsDeepReclaimBeforeCompacting。相同 2900 毫秒占锁下，点击调度从 2901.59 降到 0.73 毫秒，WPF 首帧从 2966.79 降到 88.01 毫秒。另测从标题控件路由按下、松开，有悬停预览时 103.14 毫秒收到首帧。

### BUG-672｜持续输入时卡片停在初始大小，播放动效未启动

- **复现**　DBG-020 分支。在首帧后持续排入 1040 毫秒的 WPF 输入优先级任务，60 帧下到第 1000 毫秒卡片仍为 76%，已完全可见，波形循环和被动收起尚未启用。30 帧同样延后，初始比例为 100%，看不到缩放停顿。
- **根因**　首帧后的交互恢复、预览退出和收起后的关窗排在 Background。持续输入使后台优先级的工作无法运行。这时仍能处理其他输入，与界面线程持锁停顿分开处理。
- **修复**　首帧之后按 Loaded 优先级异步完成可见状态和交互恢复。预览退出及关窗也离开当前输入或动画回调后执行。保留过期请求检查、被动显示、减少动效和原帧率。设备、诊断与红心读取继续延后。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug672_FirstFrameAndCloseAreNotStarvedByQueuedInput、Bug553_PreviewIsReleasedImmediatelyButItsHwndClosesAfterInputReturns。隔离桌面 60 帧持续输入，播放态首轮检查已有波形订阅，约 400 毫秒达到全尺寸。模拟卡片关闭时仍有输入，收起和退出正常完成。仍未在反馈机查证永久卡死。

### BUG-673｜专注换歌在后台重新编码未缩放的解码帧时可能丢失封面

- **复现**　全屏封面测试使用 BitmapFrame 从本地文件解码并冻结。增加输出尺寸后，部分封面无需缩放。后台重新编码时触发跨线程访问异常。该输入在独立验收中可复现，未确认实际播放器是否提供相同类型的原图。
- **根因**　从未缩放的 BitmapFrame 新建 JPEG 帧时，默认重载尝试读取原解码器的元数据。解码器仍受创建线程限制。
- **修复**　只传入封面像素，跳过原始元数据、缩略图和颜色上下文的复制。保留后台编码和过期结果检查。
- **回归锚点**　FocusAlbumPaletteTests.Bug673_UnscaledDecodedCoverCanBePrintedOnAnotherThread。

### BUG-674｜QQ 音乐稍晚返回歌词时，长前奏也可能跳过专辑转场

- **复现**　实际播放中观测到换曲后约 2.96 秒才有歌词，独立读取同一录音的首句为 21.715 秒。模拟先收到封面、随后才收到该时间轴时，旧版未生成转场。未在前台操作用户播放器复现。
- **根因**　封面就绪与等候首句时间共用 2 秒期限，短于单个歌词源的正常请求时间。
- **修复**　仅当新封面已及时到达、仍在等该曲的歌词时，允许开头 5 秒内补齐时序。继续校验当前封面、暂停、首句余量和解码耗时。等待期间不遮住画面。
- **回归锚点**　FocusAlbumPaletteTests.Bug674_LateQqTimingReusesThePreparedCover。日用 test.6 起已取消换歌全屏展示封面，改为背景变色与文字过渡。tests/focus-album-reveal.test.mjs 验证延迟到达的歌词或封面不会触发二次淡出。

### BUG-675｜汽水音乐恢复后又发出旧曲，慢命令占住其他播放器的队列

- **版本 / 提交**　V2.0.17 后续候选，关联 DBG-008。
- **来源**　12 月 22 日隔离探针用真实调度器和虚拟曲目重放系统接管后退出、熄屏后恢复，两种场景各三次都发出旧曲 A。正常连续读取应保留 A、C。已进入的切歌调用长时间不返回时，共用播控队列也会一直等待。
- **涉及文件**　SodaMusicMediaProvider.cs、SodaMusicContentionTests.cs。
- **根因**　读取返回时只看当前是否启用，无法识别中间经历过切换。原有 800 毫秒限制只约束等待访问，进入客户端后没有时限。
- **修复**　系统接管、退出及熄屏时使先前的读取和命令失效。进入客户端两秒后取消请求，停止等待并忽略迟到结果。客户端调用退出前保留独占，避免连续派发。读取超时清除过时快照，原调用退出后可继续轮询。
- **回归锚点**　SodaMusicContentionTests.Bug675 覆盖会话往返、熄屏恢复、正常顺序、超时后恢复和跨播放器播控。BUG-432 的短等待与串行约束继续通过。未复现反馈机的启动卡死。已经进入系统原生调用的操作无法撤销，若调用始终不退出，汽水本身仍需等待。

### BUG-676｜Apple Music 切到另一张专辑的同名录音时仍可能沿用旧图

- **版本 / 提交**　V2.0.17 后续候选，关联 GitHub #25。
- **来源**　沿 BUG-566、BUG-572 的延迟缩略图路径回放同名同歌手、专辑不同的两首录音。
- **涉及文件**　MediaSessionService.cs、MediaSnapshotBuilder.cs、RecordingAlbum.cs、ArtworkRecoveryTests.cs。
- **根因**　封面核对只比较标题与歌手，换专辑未安排核对。旧专辑的回读可通过检查，空图也能覆盖缓存的媒体属性。
- **修复**　专辑变化也合并到切歌后的单次核对。已知专辑要求回读匹配，空图不写入核对缓存。两张已知专辑冲突时释放旧封面，保留专辑信息后补时的同曲图片。
- **回归锚点**　ArtworkRecoveryTests.Bug676、Bug566、Bug572 覆盖专辑往返、过期及空图、进度刷新和并发读取。尚未在反馈版本 Apple Music 上验证。

### BUG-677｜网易云补发封面未更新，同名录音换专辑时红心可能沿用上一首

- **版本 / 提交**　V2.0.17 后续候选，关联 DBG-010。
- **来源**　沿 BUG-655 回放标题先到、图片晚于定时核对到达，以及相同标题、歌手、时长的录音切换专辑。
- **涉及文件**　MediaSessionService.Metadata.cs、MediaSessionService.cs、MediaSnapshotBuilder.cs、RecordingAlbum.cs、NetEaseMediaProvider.cs、NetEaseClientFavorite.cs、NetEaseCloudFavoriteClient.cs、QQMusicFavoriteService.NetEase.cs、ArtworkRecoveryTests.cs、NetEaseFavoriteRecordingTests.cs。
- **根因**　已有图且文字不变时忽略后到的缩略图。客户端与系统曲目信息合并、本地和云端曲库匹配均漏查专辑冲突。缺少编号或仅有窗口标题生成的编号时，两张专辑共用红心查询结果。
- **修复**　允许网易云后续媒体属性中的缩略图纠正旧图。已知专辑冲突时不合并两首录音，不借用另一首的编号或封面。缺少可靠录音编号时按专辑区分红心查询，保留原有操作顺序检查。
- **回归锚点**　ArtworkRecoveryTests.Bug677、NetEaseFavoriteRecordingTests.Bug677 覆盖延迟补图、专辑冲突与缺失、临时编号、本地播放列表、私人 FM 及曲库候选。未操作真实收藏，未在网易云 3.1.41 上复测。

### BUG-678｜调节当前播放器音量或静音时，旧输出设备上的会话也被改写

- **版本 / 提交**　基于 V2.0.17 的本地候选，未发布。
- **来源**　DBG-005，接续 BUG-631。QQ 音乐等应用在多个设备保留同名会话时可达。尚未在反馈机重现无操作静音。
- **涉及文件**　ApplicationVolumeSnapshot、ApplicationVolumeService、AudioInteractionService、VolumeOutputChangeTests。
- **根因**　读取只统计活动组，写入却遍历所有同名会话。正音量还会取消每一路静音，包含已经空闲或混合组里单独静音的会话。
- **修复**　使用同一组音频会话实例读写。全空闲时保留暂停调节，实例信息不完整时放弃写入。只有用户对原先和当前均整组静音的会话主动设置正音量时才随之解除静音。会话标识仅在内存核对。
- **回归锚点**　VolumeOutputChangeTests.Bug678 覆盖新旧设备枚举顺序、混合静音、暂停、零值、标识缺失与诊断输出。模拟会话，未实际切换设备。

### BUG-679｜切换播放器、输出或调节入口后，旧音量操作可能覆盖新值

- **版本 / 提交**　基于 V2.0.17 的本地候选，未发布。
- **来源**　DBG-005 代码核查。大卡片或胶囊已排队写入 0%，在延迟期内又从托盘调高音量，前一操作仍可能最后执行。
- **涉及文件**　AudioInteractionService、TaskbarVolumeSession、TaskbarWindow、TaskbarFullPanelWindow、AudioControlViewModel、ApplicationVolumeItemViewModel、PanelVolumeDragTests、VolumeOutputChangeTests。
- **根因**　各入口单独淘汰旧请求，拖动只核对进程名，队列放行后未在系统写入前复核播放器、设备及会话实例。
- **修复**　当前媒体的绝对音量操作与滚轮共用操作顺序，保留滚轮连续增减。拖动遇到同进程会话替换时丢弃旧落点。写入前复核来源和输出版本、会话及操作是否有效。显式选择的混音器应用仍按该应用和输出核对。
- **回归锚点**　VolumeOutputChangeTests.Bug679、PanelVolumeDragTests.Bug679、Bug246。模拟同名会话替换、来源切回、设备切回、跨入口抢先调节和拖到零。已进入系统的单次写入无法撤回。

### BUG-680｜QQ 音乐跳转可能因未结束的预热或可选底栏读取提前失败

- **版本 / 提交**　基于 V2.0.17 的本地候选，未发布。
- **来源**　接续 BUG-560、568、580、581、607、609，核查隐藏窗口和偶发超时分支。
- **涉及文件**　QQMusicProgress、QQMusicFooterReaderTests。
- **根因**　取消悬停后先进行 120 毫秒窗口探测，旧读取还占着播放器时可能提前返回。点击后可选时钟的窗口探测失败或控件消失也会中止系统进度确认。
- **修复**　在原有 1.5 秒预算内先等旧读取释放，再探测响应。点击后遇到可选底栏无响应或控件失效，停止访问该底栏，继续核实系统进度。补点前再核对选择、进程、曲目与布局。保留隐藏恢复、暂停和真实方向位移要求。
- **回归锚点**　QQMusicFooterReaderTests.Bug680 检查执行顺序，另复测阻塞模拟、预热让路、隐藏状态恢复、曲名分隔符及暂停确认。未操控真实 QQ 音乐，隐藏到托盘的低频超时仍需原机验证。

### BUG-681｜持续输入时卡片点外部不收起，重复展开留下待执行的刷新

- **复现**　沿 BUG-672 复核连续输入。卡片失焦与点外部收起仍需等待 Background。队列积压时，旧点击还可能作用在后来展开的卡片上。未复现反馈机永久冻结。
- **根因**　收到全局按下通知后再次延迟查找当前窗口。已关闭卡片的设备和诊断刷新仅作废版本，调度队列仍引用旧卡片。
- **修复**　在已有的界面输入回调中处理未激活卡片。失焦后按首帧相同优先级异步收起，保留重新激活与退出版本检查。合并每张卡片的后台刷新，收起与直接关窗时撤销待执行项。设备和诊断工作仍留在后台优先级。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug681_DismissBeforeBackgroundAndDiscardPendingWorkOnClose、Bug672_FirstFrameAndCloseAreNotStarvedByQueuedInput。验证 24 次排队及取消、输入与关窗调度顺序。

### BUG-682｜任务栏连续按下时漏掉末次层级复查，显示探测超时后重复发起

- **复现**　独立停靠中两次按下间隔小于 48 毫秒，第二次按下后任务栏晚于第一次复查抬高。另在宿主无响应、胶囊等候重新显示时，布局与媒体连续更新可反复触发响应检查。
- **根因**　BUG-667 只保留第一次按下后的复查。已绑定窗口的显示探测仅拦截并发请求，未沿用初次停靠的失败冷却。
- **修复**　保留即时校正，从末次按下重新安排一次 48 毫秒复查，撤销绑定时停表。未收到回执的同一绑定在 600 毫秒内不重试显示探测，替换绑定不沿用旧冷却。隐藏和用户开卡不经过该冷却。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug682_FailedRevealDoesNotProbeTheSameUnresponsiveTrayEveryFrame、Bug667_IndependentPressChecksOrderAfterShellProcessingEvenWithoutFocusEvents。覆盖高频请求、单次在途、冷却边界和更换宿主，核对层级复查调度。Win10 原机和 Win11 26H2 长挂占用待测。

### BUG-683｜点击展开时，仍在等待读数的自动回收可能继续压缩和交还内存

- **复现**　自动回收已启动，在后台读取进程计数器时点击胶囊。即使处于播放档，启动安定或关设置触发的旧回收仍可能在开卡期间压缩堆和交还工作集。
- **根因**　BUG-671 的有效性检查覆盖了息屏回收。独立触发的按需回收及进入空闲后的温和回收仍可在读数完成后继续执行。
- **修复**　开卡输入作废此前的自动回收请求，在读取计数器前后及压缩后交还工作集前复核。进入空闲触发的回收沿用档位检查。保留手动压缩、节流及后台串行执行。
- **回归锚点**　MemoryPrunePolicyTests.Bug683_StaleAutomaticReclaimStopsBeforeGcEvenIfThePlayerWasAlreadyActive、Bug671_WakeDuringCounterReadCancelsDeepReclaimBeforeCompacting。模拟计数器读取期间输入，覆盖深度和温和回收。已开始的 GC 不可中断，未确认反馈机首个停顿点。

### BUG-684｜展开卡片歌词在部分刷新率下少画帧，双语切行最初几帧被边缘裁切

- **复现**　模拟 75、90、144 Hz 显示回调与 60 帧切行上限，旧算法每秒平均只放行 37.5、45、48 帧。192 DPI 隔离桌面实看双语前进时当前译文被底边裁切，回退时当前主句碰到上边。
- **根因**　按上次实际绘制时间重新计算间隔，丢失未对齐刷新的余量。BUG-638 已照顾新出现的上下文行，升为当前行的双语文字仍从第一帧就使用完整高度。
- **修复**　按目标时间推进歌词刷新，长停顿后跳过旧帧，保留原性能档和 60、45 帧上限。平面模式中仅在起点越界时让当前歌词按原预览行高度入场，随位移放大到正常尺寸。
- **回归锚点**　CapsuleBackgroundAndLyricMotionTests.Bug684_LyricFramesKeepTheBudgetAcrossFractionalDisplayRates、Bug684_ActiveBilingualPairFitsFromTheFirstFrame、Bug638_FlatLyricsGlideOneRowWithoutOvershootOrAClippedIncomingTranslation。模拟 30、45、60 帧预算。192 DPI 隔离 WPF 单语前进、双语前进和回退各看六帧，包含起始相邻帧。未测反馈机实际帧率。

### BUG-685｜任务栏前一扇窗口拒绝层级调整，连带取消胶囊的移动和缩放

- **来源**　全量测试与独立停靠测试中，Bug119_DestroyedTrayCannotPublishAndAReplacementCan 均在首次测量失败。模拟任务栏可见且绑定有效，双方均为 96 DPI。任务栏为 800×40，胶囊停在原点的 150×28。另一个进程的相邻窗口仍有效，SetWindowPos 返回错误 5。
- **根因**　调整胶囊大小、位置和层级共用一次调用。相邻窗口拒绝充当层级参照时，位置也未生效。窗口随时消失时同样可能失去参照。
- **修复**　仅在具体相邻窗口被拒绝或已失效时重新核对绑定和可见性。仍有效时单独移动自己的窗口，沿用原层级。任务栏退出置顶时同步降层。保留正常层级复查，不抢焦点或强制置顶。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug119_DestroyedTrayCannotPublishAndAReplacementCan 保留原断言。Bug685_DeniedOrDestroyedNeighborMustNotCancelPlacementOrRaiseThePopup 覆盖错误 5、1400、无关错误、失效任务栏和非置顶。Win10 #35 的原机掉层仍待验证。

### BUG-686｜任务栏延迟抬高时，胶囊被盖住直至下次定位

- **复现**　对应 GitHub #34、#35。Win11 隔离桌面上用另一进程模拟任务栏，先点桌面再点任务栏，按下约 100 毫秒后只抬高任务栏。命中从胶囊变为任务栏，约 1.4 秒后才恢复。复现不依赖 BUG-685 的相邻窗口拒绝。Win10 22H2 原机事件顺序待确认。
- **根因**　顶层窗口排序时，任务栏线程发出的 EVENT_OBJECT_REORDER 可以只指向桌面客户区。原过滤只认任务栏自身和子控件焦点，错过最后一次按下复查后便要等稳态定位。
- **修复**　沿用限定进程和线程的现有钩子，核对当前钩子与绑定。桌面排序只排队校正前后顺序，不重算按钮布局。末次按下后每 48 毫秒最多复查六次，收到排序通知后只保留一次，解绑停表。保留弹出菜单优先、跟随任务栏退出置顶和不激活约束。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug686_DesktopReorderRestoresThePopupBehindTheMenuWithoutMovingIt、Bug686_OnlyTheBoundShellCanRequestDesktopRepairAndPressChecksStop、Bug667_IndependentPressChecksOrderAfterShellProcessingEvenWithoutFocusEvents。跨进程另测延迟抬高、连按、无按下通知、撤掉钩子、菜单、隐藏与降层。

### BUG-687｜专注单行歌词退场后，在下一句前仍能看到灰字和译文

- **复现**　GitHub #38。V2.0.18 单行歌词在 4.2 秒结束，下一句 5.8 秒开始。停在 4.5 秒时仍有淡灰的完整字形和半透明译文。开启逐字或在间隙暂停都能看到。
- **根因**　提前显示未唱文字的绘制函数在退场时又画了一遍已唱文字。短间隙保留上一句的末帧，译文退出只移动 3 像素却沿用入场 6 像素计算透明度。
- **修复**　仅预显有逐字时间且尚未进入的文字。单行到句尾时清空字形、译文和旧场景文字。保留多行的上下文和长间奏规则，译文按各自的进出距离淡化。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug687_FocusSingleLineReleasesTheCanvasAndTranslationDuringShortGaps、tests/focus-paused-cue-timing.test.mjs。192 DPI 本机 WebView2 对照中，4.2 至 5.77 秒歌词像素数由 12,928 降至 0，译文透明度由 0.42 降至 0，5.8 秒下一句正常出现。待 Win10 22H2 原机复测。

### BUG-688｜经典 iTunes 已在播放，缺少应用别名时 Melos 收不到曲目

- **复现**　V2.0.18 将 iTunes.Application 的注册项作为连接前提。本机运行官方 iTunes 12.13.12.3，播放器接口已可用且没有该别名时，同一进程和同一段本地音频下，旧版读取失败，候选可读。另测到完整安装信息缺失时，播放器自身也可返回 0x8002801D。原反馈机的具体安装方式和失败阶段待核对。
- **根因**　检查应用别名早于访问正在运行的对象。另有空标题的系统会话可能挡住已经读到的桌面曲目。此前多种失败共用缺少歌名的提示。
- **修复**　确认当前会话唯一的 iTunes 进程，使用苹果公开的类标识连接。仅当运行对象不存在且进程仍就绪时尝试本地进程外接口。以有歌名的系统会话优先，空标题时保留桌面曲目身份、时间轴和控制能力。区分安装组件、权限、忙碌、空曲目和超时，诊断只输出已知状态。Melos 不写注册表。
- **回归锚点**　ITunesMediaProviderTests.Bug688_*、AimpAndDiagnosticPolicyTests.Bug688_ClassicITunesExplainsOnlyConfirmedFailuresAndPreservesSpecificActions、SupportDiagnosticsTests.Bug688_ExportsOnlyKnownITunesBridgeStates。官方 iTunes 12.13.12.3 测试两段本地有声书，12.12.6.1 验证两首本地普通音乐均在音乐分类。曲目、封面、播放暂停、毫秒跳转、上一首、下一首和旧跳转拦截通过。临时提供的类型库路径已清理，原资料库已恢复。未覆盖商店安装、订阅音乐或原反馈机。

### BUG-689｜绑定 Spotify Connect 后部分中文歌曲无法控制或收藏，暂停较久后无法播放

- **复现**　[社区反馈 #39](https://github.com/Yourkaikai/Melos/issues/39)，参考 [PR #37](https://github.com/Yourkaikai/Melos/pull/37)。模拟桌面会话与接口分别报中文名和罗马字歌手名，以及暂停后接口返回 204。改前曲目识别、播放、播放暂停切换三项均失败。
- **根因**　读取播放信息时没有指定界面语言。歌手名不一致会使同曲校验失败，连带影响播放、收藏、进度和模式。实际按钮带有曲目快照，原先遇到无活动设备时始终拦截系统播放。
- **修复**　共用带语言的只读预检，遇到中文名称差异最多换一次语言，匹配时必须仍是原设备、原曲目录音标识并满足原有名称、歌手和时长检查。401 只刷新一次。闲置时只允许恢复播放，已知远端、选择变更、跳曲结果不明均不重发。已核实本机受限时保留系统可用的播控，交给 Windows 前再次核对所选会话。诊断导出识别本机回退路径。
- **回归锚点**　SpotifyTransportTests.Bug689_*、SupportDiagnosticsTests.Bug689_*，另保留 Bug562 和读写竞态回归。使用模拟接口，未操作用户账号，真实授权与闲置恢复仍需实机核验。

### BUG-690｜GitHub 三个地址均不可达时，国内安装包可用但无法发现更新

- **复现**　DBG-025、FEAT-027。模拟三个 GitHub 清单地址均超时。旧流程无法获得版本与安装包摘要，卡片不显示可更新红点。旧版本截图不能单独证明原机网络超时。
- **根因**　国内下载地址随版本清单提供，客户端获取清单本身完全依赖 GitHub。
- **修复**　三个原地址全部失败后才直读自有 CNB 仓库的独立清单分支。保留测试地址覆盖、禁重定向与 256 KiB 上限，额外限定两份同版安装包的路径、长度、摘要及官方发布页。独立脚本在 GitHub 与 CNB 附件核验后对比主仓和 Pages 清单，再用单独的凭据同步，拒绝降版和同版替换，匿名回读一致后才确认完成。
- **回归锚点**　UpdateManifestClientTests.Bug690_*、DeliveryBoundaryTests.Bug645_* / Bug690_*、tests/cnb-release.test.mjs 的临时 Git 仓演练。线上清单、凭据配置和国内无代理回测尚未执行。

### BUG-691｜专注模式的节奏可能跟着其他软件的声音变化

- **复现**　星尘测试版正在跟随一个播放器时，另一程序在同一设备输出声音。旧版按设备混音取样，无法保证动效只响应当前歌曲。旧路径经代码确认，未做改前双声源听测。
- **根因**　专注窗口共用通用音频监视器，歌词的曲目标识只校验消息归属，未限定采样的进程。
- **修复**　以当前来源匹配唯一活动的播放器会话，单独读取其进程树。无法使用进程回环时仅取该播放器的会话电平。来源不明、共享会话、不支持的浏览器来源或没有符合条件的播放器时不使用系统混音。切换、挂起和暂停时释放旧采集。
- **回归锚点**　FocusPlayerAudioTests、FocusMusicMeterTests、tests/focus-gold-music.test.mjs。Windows 11 上 QQ 音乐播放时独立零值音频进程 125 次采样均未触发动效，切回 QQ 后恢复。已在本机强制走旧系统的会话峰值路径，未在 Windows 10 实机验收，不能分离同一播放器进程树里的多种声音。

### BUG-692｜一个音频接口超时后，展开卡片同时丢失设备和应用音量

- **复现**　DBG-024。Windows 11 上升级 V2.0.18 后播放顺序已恢复，另有音量读取失败。模拟挂起设备枚举、阻塞音频会话和窗口关闭，覆盖两个入口的共享读取逻辑。原反馈机具体卡在哪个系统调用尚未确定。
- **根因**　卡片串行读取两路，最后一起显示，任一路超时都会丢弃另一项。托盘设备读取失败也会跳过音量。等待超时无法终止已进入的原生调用，后续读取还会排队等锁。
- **修复**　卡片与托盘同时读取两路并独立显示、超时和取消。共享正在进行的列表枚举，列表未返回时仅展示系统可确认的默认输出，切换确认与滚轮顺序仍用完整列表。限制会话读取等锁时间，在原生调用返回后放弃过期扫描。保留输出、来源及编辑代次保护，诊断仅记录失败环节和类别。
- **回归锚点**　AudioRefreshTests.Bug692_*、SupportDiagnosticsTests.Bug692_*、LegacyAnchorTests.Bug043_*、PanelVolumeDragTests。Windows 11 本机只读探针读取到 6 个输出、1 个默认输出与 10 个会话分组，未写音量、未切设备，待原机回测。

### BUG-693｜黑白唱片的歌词背景出现相交的弧形色带

- **复现**　默认展开卡片使用低彩度照片时，在歌词右侧可见一圈圈弧线。175% 缩放离屏重现，关闭颗粒后仍可见，去掉多层径向渐变后消失。
- **根因**　多张透明径向渐变分别量化后再合成，暗部的微小明度阶差相互叠加。末尾的颗粒层无法恢复量化前的连续过渡。
- **修复**　黑白封面在默认卡片中使用单次计算的明暗渐变，最后一步进行固定在屏幕像素上的抖动。沿用原有播放时钟和动效设置。低功耗档只显示静态底色渐变，退出黑白模式时释放效果并恢复普通光斑。
- **回归锚点**　PanelColorFieldPolicyTests.Bug693_* 覆盖近灰照片、白底、印刷色、手动主题、高对比度、两档像素比例、动静切换和着色器释放。

### BUG-694｜彩色封面的动态渐变也会在歌词背后形成细弧线

- **复现**　默认展开卡片跟随封面颜色时，深蓝、暗红、金棕等色在歌词区出现连续明暗分界，浅粉和亮黄上较淡。175% 离屏复现，同一组配色在不同动画时刻都有局部突变。
- **根因**　彩色背景依然需要多层不同色的径向光斑。各层在合成之前分别量化，相邻的色阶边界叠在一起，原有颗粒不能消除这些边界。
- **修复**　在允许着色器的默认封面色模式，把原来的背景画刷与光斑放在同一层，仅对合成背景做对称采样，在输出时用三个通道共用的固定阈值抖动。画刷只绘制一次，保留半透明和原有动效。黑白效果、自选纯色、水纹、极光、高对比度和低功耗路径沿用原行为。
- **回归锚点**　PanelColorFieldPolicyTests.Bug694_AlbumSmoothingSoftensStepsWithoutRecoloringOrDoublePainting 覆盖 1 倍和 2 倍像素比例、阶差减弱、无关颜色通道、边缘、半透明和效果撤销。对照展开与桌面卡片共 188 份配色记录，内容一致。

### BUG-695｜独立停靠胶囊在同屏全屏视频、F11 和无边框游戏上仍可见

- **复现**　V2.0.20 关闭全屏保留后，播放中的任务栏歌词和待机黑胶均有遮挡报告（#40、DBG-029）。隐藏窗口测试验证了原生区域清空及恢复。反馈设备、腾讯视频实机待验。
- **根因**　独立停靠后不再继承 Explorer 的隐藏状态，前台全屏仅改变动效，未进入可见性判定。仅比较全屏布尔值也会漏掉跨屏切换。仅比较覆盖率不能区分 4K 工作区和全屏客户区。
- **修复**　普通停靠胶囊按所在屏的实际覆盖决定是否清空命中区和收起，退出后重新定位并校验宿主。专用悬浮独立受开关控制。前台切换和前台线程位置变化合并探测，保留低频轮询。兼顾保留标题栏样式但客户区铺满屏幕的视频窗口。
- **回归锚点**　FullscreenSuspensionPolicyTests、TaskbarInputBoundaryTests、TaskbarDeadlockAndAutoHideTests 的 Bug695 系列覆盖跨屏、工作区、客户端边界、隐藏和恢复。FixedWidthLyricLayoutTests.Bug529 守住重定位路径。

### BUG-696｜自动全屏胶囊在切歌、退出再进入时丢失拖动位置

- **复现**　无边框游戏中拖动自动全屏胶囊到左下角，切歌瞬间断连或重新进入全屏后回到底部居中（DBG-028）。192 DPI 离屏模拟重建后左下边距一致，实际游戏待回测。
- **根因**　每次创建都走默认位置，手动移动没有记忆。快照和前台同步两条路径在短暂断开时都会销毁同一窗口。
- **修复**　仅在自动全屏胶囊成功拖放后，按扣除窗口和边距后的可用空间记录相对坐标。切歌断开最多等待 1.2 秒，重复空快照不续期，退出全屏、关闭开关或切换宿主仍及时收起。手动桌面悬浮位置独立。
- **回归锚点**　SleeveInteractionTests.Bug696_FullscreenCornerSurvivesSettingsRoundTripAndMonitorChanges、CapsuleCardGestureTests.Bug696_TrackGapExpiresOnceAndNeverBlocksFullscreenExit 及 SettingsResetBoundaryTests 覆盖负坐标、DPI、窗口变宽、设置重置及瞬断超时。

### BUG-697｜专注设置打开时，多句歌词重新排版后粒子字距变窄

- **复现**　在并排显示歌词与设置的窗口暂停多句星尘，切换字体再切回，或在打开设置时换句。当前行笔画挤在一起，收起设置后可能持续到下一句。
- **根因**　字形和前后句位置取自屏幕坐标。绘制前仅还原了行内动画的缩放，遗漏整个歌词区为设置让位时的缩放。
- **修复**　根据屏幕宽度与行的原始排版宽度还原字形间距、分行和基线。换句位移同步换算回歌词区自身的坐标。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug697_StudioPreviewsKeepTheInkAndVerseGlideInLocalCoordinates 和 focus-verse-art.test.mjs 覆盖并排预览、换句缩放叠加与多行字形位置。

### BUG-698｜暂停音乐后进入全屏仍有自动胶囊遮挡字幕

- **复现**　DBG-033。启用全屏胶囊，暂停音乐后进入全屏，或播放中途暂停。模拟已连接的暂停会话能触发原问题。
- **根因**　会话保持连接不代表音乐在播放。创建条件只看连接，已有窗口也不会随持续暂停收起。
- **修复**　只为正在播放的会话新建自动胶囊。已显示时，暂停和切歌短断共用一个 1.2 秒期限，重复快照不续期。恢复播放时重新确认当前全屏窗口及显示器。手动拖出的桌面胶囊独立处理。同步简繁英说明。
- **回归锚点**　CapsuleCardGestureTests.Bug698 和全屏设置行的三语离屏渲染。覆盖暂停入场、连续暂停、切歌断连、恢复和退出。使用离线会话和模拟前台，真实播放器、游戏与视频客户端待回测。

### BUG-699｜关闭开始菜单或快速设置后任务栏胶囊延迟恢复

- **复现**　DBG-032。模拟窗口在前台切换后分两次抬高任务栏，后一次不再发出可用的任务栏事件。原来要等约 1.3～1.5 秒才恢复命中。
- **根因**　仅依赖任务栏事件和按下检查会漏掉键盘收起或点回普通窗口，首个重排事件还会过早结束检查。外壳归属缺少 ShellHost。相邻窗口拒绝作为层级参照时也可能暂时无法对齐，原机是否触发拒绝访问尚无证据。
- **修复**　识别 ShellHost。复用前台通知与六次短时检查，首个重排后继续覆盖动画尾段，仅异步校正当前绑定。参照被拒时仅对已隐藏或与任务栏无交叠的相邻窗口尝试一次同层参照。保留全屏让位、可见菜单优先和焦点隔离。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug699 与 Bug686、TaskbarPlacementRecoveryTests。Win11 隔离桌面两个进程模拟前台切换、延迟两次抬升、菜单遮挡与降层。受限参照使用模拟错误码。Win11 24H2 及之后版本的真实外壳待回测。

### BUG-700｜长按胶囊偶尔提不起来，拖出时指针已走、窗口还在追

- **复现**　DBG-034。按在歌词、封面与控件之间的空隙，或按住时斜向轻移。隔离桌面按相同轨迹模拟，原来 2,124 个非按钮采样点中只有 1,198 个能发起提起。慢拉后停在任务栏外 5 个逻辑像素仍无响应。快速提起第一点的窗口抓点与指针相差约 65～69 个逻辑像素。
- **根因**　提起和文字悬停共用过窄的命中范围。按压缩放、斜向移动、长按计时之间会相互取消，按满后仍沿用快划的额外距离。提起动画还在插值移动整个窗口。透明窗口已经移动后，较早提交的画面偶尔会覆盖新位置。沿任务栏移动时最后一小步被节流后也可能缺少后续输入。
- **修复**　扩大可按区域，保留独立按键、音量、进度和性能组件。按住 350 毫秒后越过内沿 4 个逻辑像素即可提起，快划保留 16。预备控制与首次显示之间让出界面线程，取消和换次按下都丢弃旧准备。指针直接带动窗口，封面保留原动画。移动后最多两帧复核位置，按住时复用原计时器，收起、落地和关闭时停止。横向和纵向移位都补上节流后的最后一个位置。
- **回归锚点**　CapsuleFavoriteTests、SleeveInteractionTests、CapsuleCardGestureTests 的 BUG-700 用例。隔离桌面复测全部 2,124 个非按钮点，另保留 411 个独立控件点。30/60/高刷新率及 175% 至 100% 跨屏轨迹已测。极快移动时仍可能在绘制中读到上一点，未据此认定所有显卡或原机手感已通过。

### BUG-701｜专注单句逐字流动时，未唱的后半句先出现一整排灰字

- **复现**　GitHub #38 追评。V2.0.20 单句逐字流动，有逐字时间的歌词刚唱出首字，后面的字已可见。相同文字只提供行时间时没有这一层。句尾清空与 BUG-687 一致。
- **根因**　单句在有逐字时间时复用了多句上下文的预读层，按 51% 的峰值透明度画出未到时间的字形。只有行时间的歌曲走另一条路径。
- **修复**　预读层限于多句。单句按原有逐字时刻入场，保留长音进度、翻译、暂停定位、减少动态效果和无逐字时序的逐行回退。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug701、tests/focus-verse-art.test.mjs 和 tests/focus-paused-cue-timing.test.mjs 覆盖延迟入声、回拖、星尘、整句、上下行与句间空白。

### BUG-719｜进度回拖后若胶囊意外丢层、隐藏或丢失绘制区域，恢复过慢

- **复现**　任务栏胶囊回拖到 0:00 后再次小幅跳转，有一次短暂消失。隔离桌面在按下 430 毫秒后分别模拟层级错位、窗口隐藏和空裁剪，原有高性能档在 1,007 至 1,109 毫秒后才恢复命中。真实现场尚未捕获消失瞬间。
- **根因**　已确认恢复时机存在空档。鼠标按下后仅连续校正层级约 288 毫秒，拖动、播放器处理和回读可能更久。若原生窗口状态异常且恰好没有收到通知，只能等后续常规定位。尚不能据此确认原反馈的触发原因。
- **修复**　拖动及实际派发跳转时短时核对原停靠窗口、可见性和绘制区域。完成后再观察 350 毫秒，未收到结束通知时沿用 4 秒超时。沿用正常显示策略、异步任务栏响应确认和层级规则，不重发播放命令。仅异常或意外收起时记本地诊断。
- **回归锚点**　MediaCommandSourceTests.Bug719、TaskbarDeadlockAndAutoHideTests.Bug719 和 Bug686。覆盖连续回拖、排队取消、失败与异常、超时、停靠更换、菜单遮挡和正常隐藏。隔离桌面使用真实 WPF 宿主与模拟任务栏，另测 30、60、240 帧。

### BUG-722｜设置页点开「分组」或搜索下拉框后，点击页面空白处、标题栏或切窗不自动收起

- **复现**　DBG-036。打开设置页后点击搜索栏右侧「分组」按钮展开 `SearchPopup`，再用鼠标点击设置页空白背景、页头、标题栏或切换到其他应用，下拉框保持常驻不收起。
- **根因**　为避免 `Popup.StaysOpen="False"` 捕获鼠标导致重击输入框/分组按钮弹回或吞掉外部控件首击，`SearchPopup` 保持 `StaysOpen="True"`；但窗口仅在 `SearchInput` 失去键盘焦点、`Esc` 或再点分组按钮时关闭弹窗。点击设置页内空白区（`NavigationView`/`ScrollViewer`/`SettingsGroup`/`SettingsRow` 等容器默认不夺走键盘焦点）、Win32 非客户区标题栏或切出窗口均不转移 `SearchInput` 键盘/逻辑焦点，导致弹窗常驻或在切回窗口时因逻辑焦点仍停在搜索框而自动弹回。
- **修复**　在 `SettingsWindow` 新增窗口级 `OnPreviewMouseDown`（排除 `SearchSurface` 与 `SearchPopup.Child` 后立即收起弹窗且不置 `e.Handled`；延迟至 `DispatcherPriority.Input` 复查，若自然鼠标路由未将焦点移给外部可获焦控件则调 `CancelSearch()` 将焦点安全交还页面，保留 `Ctrl+F`/`Tab` 键盘路由与外部控件首击生效）；非客户区标题栏左右键点击直接调 `CancelSearch()`；`OnDeactivated` 关闭弹窗并同步更新 `FocusManager.SetFocusedElement`（不抢外部窗口激活）防切回窗口时弹回。
- **回归锚点**　SettingsSearchPopupTests.Bug722_ClickOutsideSearchSurfaceOrPopupDismissesWithoutBreakingInternalTargets 覆盖搜索区/弹窗内保留、空白区与非 Visual `Run`/外部按钮判定，以及无 `Keyboard.ClearFocus()`、延迟 `CancelSearch()`、非客户区收起与失活清理逻辑焦点守卫。

### BUG-723｜YouTube Music PWA 诊断面板漏识别，且切歌瞬间易断连并停留在未连接状态

- **复现**　DBG-030。使用浏览器安装的 YouTube Music PWA 时，未连上状态下的连接诊断与手动指引里没有 YouTube Music 项；带空格的 `YouTube Music` 标识未被专用音乐来源表与进程解析表收录；走网页兼容轮询切歌时，若新歌 DOM 加载短暂返回空读或触发停滞断开，胶囊直接掉线且后续切歌不再自动恢复，必须手动点「重新连接播放器」。
- **根因**　四处叠加：① `MediaSourceKindPolicy.YouTubeMusicIdFragments` 缺少 `"youtube music"`，`MediaSourceProcessResolver` 未复用该表且漏掉 `"pear-desktop"`，`RunningPlayerDiagnosticPolicy.KnownPlayers` 与 `ConnectionPanelStatePolicy.ManualGuideOptions` 未收录 YouTube Music；② `YouTubeMusicWebPollPolicy.SmtcMismatchNullGraceMilliseconds` 仅 1,000 ms，且空读计时基于距上次成功轮询耗时，在常规 1s/Idle 3s/低配档位下首次空读即可直接越过阈值断连；③ 断连后浏览器 SMTC 再次上报新歌 `MediaPropertiesChanged` 时，`QueueMediaChange` 在默认关闭「允许浏览器网页与其他播放器」下提前返回，未触发 `DiscoverPlayingBrowsers`；④ 曲末停滞触发 `DismissStalledPage` 时，新歌元数据往往已提前发出，冷却后缺少单次自愈复查。
- **修复**　补全 `youtube music` 来源片段、进程解析表、诊断目录（同时识别独立封装进程与已发现的 Chrome/Edge PWA 会话）及三语简明指引；空读宽限改从首次空读打点计时并提至 2,200 ms，且将空读保持期纳入 `ResolvePollInterval` 稳定维持 500 ms 快轮询不被 `PollSelected` 覆写；仅在近期刚从该浏览器断连的 15 秒恢复窗内允许有效元数据/播放事件清除冷却（配 600 ms 防抖）并触发后台重发现，普通无 YTM 历史的浏览器事件严格保持 5s/15s/档位冷却；`DismissStalledPage` 冷却到期补一次单次不循环的 `StallRecoveryDue` 复查（复用 `OnBrowserPlaybackReady` 尊重手动选源与活跃播放器）。
- **回归锚点**　VerifiedYouTubeMusicFallbackTests.Bug723_YouTubeMusicPwaDetectionDiagnosticAndTrackSwitchReconnect 与 MediaSourceKindPolicyTests / SourcePolicyCopyIsAlignedAcrossAllThreeLocalesWithoutDeadKeys 覆盖来源片段、进程解析、进程与 PWA 诊断、三语指引、Idle 下首次空读保活与 500ms 快轮询稳定、普通浏览器冷却不击穿、断连恢复窗清冷却与 600ms 节流。

### BUG-724｜专注（全屏）歌词区域在窗口化或全屏失焦时鼠标进入即消失，必须点击才可见

- **复现**　DBG-041（小红书 3 群 `心海寰宇` 反馈窗口化与全屏均会遇到「鼠标进入全屏歌词区域就消失，不点一下看不到」）。隔离桌面真实 WPF + WebView2 复现：窗口化进入 `is-quiet` 后鼠标移入歌词区即 `cursor: none` 且非底边 44px 移动永不唤醒；全屏失焦态（如副屏全屏同时在主屏操作，或单屏全屏背后有浮窗）同样带着 `cursor: none`；窗口化/失焦打开 `#photo` 定格浮层亦无条件 `cursor: none`；窗口化静默态悬停可跳转 `.verse` 歌词行时时间戳与二层译文被 `body:not(.is-quiet)` 屏蔽。物理双屏硬件光标与系统浮层切回表现仍待真机确认。
- **根因**　`Assets/Focus/stage.css` 将电影院光标隐藏写成全局 `body.is-quiet { cursor: none; }`、`body.is-quiet .verse:not(:disabled) { cursor: none; }` 与无条件 `#photo { cursor: none; }`，未区分窗口化与失焦态（仅顶栏有局部 `:hover { cursor: default; }` 补丁）；`FocusLyricsWindow` 亦未向前端同步窗口激活态 `IsActive`；`Assets/Focus/viewer.js` 在 `pointerleave` 时未清零 `lastPtrX/Y`，全屏跨屏从原位像素重入首帧可能命中 `dist < 1` 跳过唤醒；`Assets/Focus/verse-art.css` 两处悬停提示仍硬写 `body:not(.is-quiet)`。
- **修复**　在 `FocusLyricsWindow.FocusState` 新增 `IsWindowActive`（随 `PublishState` 写入 `IsActive`，并在 `OnWindowActivated` / `OnWindowDeactivated` 轻量同步且保持不重发全量歌词与封面）；`viewer.js` 新增 `syncWindowActive()`（宿主读 `state.isWindowActive`，浏览器独立预览用 `window` `focus`/`blur` + `document.hasFocus()`）并在 `pointerleave` 清零 `lastPtrX/Y = -999`；`stage.css` 将主体、`.verse` 与 `#photo` 的 `cursor: none` 严格收窄到 `body.is-fullscreen.is-window-active`（其中主体与 `.verse` 另需 `.is-quiet`），`stage.css` 与 `verse-art.css` 的多句悬停高亮/时间戳/二层译文统一放开窗口化与失焦态；`focus.html` 四处资源版本统一升至 `?v=20261225-cursor` 避开 WebView2 持久化缓存。
- **回归锚点**　`tests/focus-interface.test.mjs`（`BUG-724`）与 `FocusHandshakeAndWin10CardTests.Bug724_FocusHostPublishesWindowActiveStateOnActivationAndDeactivation` 覆盖四象限光标规则、`#photo` 与 `verse-art.css` 悬停规则、全屏合成移动防误唤醒与离场原位重入首帧唤醒、宿主激活态推送及缓存版本号对齐。

### BUG-725｜浏览器及其他 SMTC 来源延迟推送真实专辑封面时，胶囊停留在占位图标不更新

- **复现**　DBG-043 / GitHub #47（`jeremyzejunchen`，`V2.0.21` / Win11 26200 / Chrome + Navidrome）。自动切歌时 Chrome 先发布新歌名与 `256×256` 浏览器占位图标，约 1.14 秒后再以相同歌名/歌手/专辑推送 `150×150` 真实专辑封面，但任务栏胶囊仍停留在 Chrome 图标。
- **根因**　`MediaSessionService.Metadata.cs` 的 `ShouldRefreshArtworkAfterMetadata` 在 `BUG-566` / `BUG-677` 后仍将「同曲目纯缩略图刷新」限定为 Apple Music 与网易云专用，浏览器与其他 SMTC 来源的二次缩略图事件在已有占位封面时被直接丢弃。若仅泛化该开关，还会放大另一隐藏路径：当在线高清封面（`>= 200px`）已替换低清 SMTC 缩略图并命中 `_artworkCache` 后，同曲目再次收到相同低清缩略图时，`MediaSnapshotBuilder.Build` 因 `_smtcArtworkLookup` 在途而跳过在线缓存导致双闪回退糊图，`LoadSmtcArtworkAsync` 也会无条件把全局 `ArtworkLoader._currentHashCode` 与 `BitmapHelper.SavedDominantColors` 冲刷回低清图；另同曲目在首张缩略图解码在途期间收到 `Thumbnail == null` 刷新会打断在途解码。
- **修复**　将 `ShouldRefreshArtworkAfterMetadata` 的同曲目缩略图放行条件泛化为 `properties?.Thumbnail is not null`（仍只在元数据读取路径触发，不在时间轴跳动触发，相同字节直接命中 `ArtworkLoader` SHA-256 缓存）；在 `MediaSnapshotBuilder` 提取共享 `BuildOnlineArtworkKey` 与 `UpdateSmtcArtworkAndResolve`：同曲目（`sameArtworkIdentity && !albumTitleChanged`）在途 SMTC 解码期间若已有非空在线高清缓存则保持展示高清封面不回退，`LoadSmtcArtworkAsync` 对仍被缓存高清图覆盖的低清结果跳过全局哈希/主色覆写与多余 `EnrichmentCompleted` 通知（换歌返回缓存曲目及延迟到达的清晰 `>= 200px` SMTC 真封面仍正常通知并更新），并通过 `ShouldPreserveInFlightSmtcRead` 保护同曲目在途解码不被 `Thumbnail == null` 取消。
- **回归锚点**　`ArtworkRecoveryTests.Bug725_BrowserAndWebSourcesReplacePlaceholderIconOnDelayedThumbnailOnlyMetadataUpdate`、`Bug725_RedundantLowResSmtcRefreshPreservesCachedOnlineHdArtworkHashAndColors`、`Bug725_SameTrackNullThumbnailRefreshDoesNotCancelInFlightSmtcDecode`，覆盖浏览器/PWA 延迟换图、在途锁门防双闪与全局哈希/主色防冲刷、换歌返回恢复高清、清晰 SMTC 封面覆盖在线缓存与在途无缩略图保护。真实 Chrome + Navidrome 自动切歌待原反馈者在下一正式版实测确认。

### BUG-726｜账号凭据使用框架提供的 Windows 用户保护

- **触发与原因**　手写系统接口混用窄字符描述与宽字符接口，输出缓冲释放方式也不匹配。
- **处理**　改用随运行时提供的 ProtectedData，保留当前用户范围和原密文前缀，成功或异常均擦除临时明文数组。
- **回归锚点**　QQMusicFavoritePolicyTests.Bug726_CurrentUserDpapiHandlesUnicodeAndRejectsCorruptBlobs、DataProtector_RoundtripAndPassthrough

### BUG-727｜设置弹窗互斥、小屏适配与焦点恢复

- **触发与原因**　点击空白恢复离屏焦点会回滚页面，模态显示期间搜索可抢焦点，原缩放只看宽度，分组动画和方向键有残留状态。
- **处理**　指针收起清除历史焦点，保留 Esc 返回焦点。检查宿主空闲和页面加载状态，约束小屏内容尺寸，滚动跳转可中止并释放动画，统一四方向步长。
- **回归锚点**　AuditRecoveryTests.Bug727_SearchAndGroupingRespectViewportAndInput、SettingsSearchPopupTests

### BUG-728｜旧配置、缺项和页面恢复默认

- **触发与原因**　较早的配置段缺项会清空开关，损坏主文件和未来版本识别混淆，部分卡片偏好无法单独重置。
- **处理**　先分辨架构，再按原字段补缺并跳过空分隔符。按材质恢复默认，极端灵敏度先夹取。重置保留账号，恢复心形开关与未覆盖的卡片选项。安装前允许最后一次重读被占用的配置。
- **回归锚点**　SettingsPersistenceServiceTests.Bug728_PartialSectionsRetainIntentAndSchemaIsCheckedFirst、SettingsResetBoundaryTests、备份与恢复套件

### BUG-729｜账号状态按本机可读结果显示

- **触发与原因**　换机后密文仍在时会把无法读取的登录信息显示为已保存。
- **处理**　QQ 音乐和网易云依据读取结果显示状态，扫码后无法保存时给出提示，不清空旧凭据。
- **回归锚点**　AuditRecoveryTests.Bug729_UnreadableLoginIsNotReportedAsSignedIn

### BUG-730｜更新版本别名、地区下载、分段容错与取消恢复

- **触发与原因**　短标签与版本字段不一致，尾块失败后完整主流仍可能判失败。启动回调及下载旧帧可覆盖较新的就绪或取消状态。
- **处理**　只接受对应版本的完整标签或标准显示别名，保留双源路径、长度和摘要校验。地区优选及可信线路记录覆盖国内源，直连失败后可经现有系统代理整包重试，启动只替换未变状态，取消回到邀请页。
- **回归锚点**　AuditRecoveryTests.Bug730_FailedSuffixKeepsOnlyCompletePrimaryDownloads、UpdateDownloadRoutingTests、cnb-release.test.mjs

### BUG-731｜发布与离线资源核验覆盖完整测试集

- **触发与原因**　原流程按固定列表选测，旧场景残留和两段版本漏检。
- **处理**　从文件列表发现脚本用例，打包前对比双向清单，清单文本按 UTF-8 读取，重启证据接受两段版本。
- **回归锚点**　DeliveryBoundaryTests、verify-focus-assets.tests.ps1、read-restart-evidence.tests.ps1

### BUG-732｜退出日志、账号隐私与单实例生命周期

- **触发与原因**　队列取走尚未落盘时刷新可能抢先返回，历史文件短暂锁定会被当作空文件，进程尚未清理就释放互斥体。
- **处理**　让刷新经过同一写入队列，延后释放，重读受阻的历史记录并用独立临时文件替换。扫码日志不写账号，过滤参数和主目录。路径使用独立参数。激活不依赖可选前台映射，收尾后再释放安装互斥。
- **回归锚点**　SettingsPersistenceServiceTests.Bug732_CrashFlushIsOrderedAndRedacted、AuditRecoveryTests.Bug732_OwnerMapUnavailableStillAllowsActivation

### BUG-733｜远程唤醒、卡顿探针与托盘输入恢复

- **触发与原因**　远程桌面与物理显示器状态不同，回收暂停、按键抬起消息丢失和在途托盘查询会影响手势。
- **处理**　远程会话不因物理屏休眠停采，唤醒校核输入时间。长时间强制回收后在钩子线程重装，按键用系统状态校验，合并同代托盘定位。关闭时停止申请回收，探针识别睡眠与过期回执。
- **回归锚点**　AuditRecoveryTests.Bug733 系列、TrayWheelDispatchTests、TrayBoundsQueryTests、Stage1LyricDrumAndWatchdogTests

### BUG-734｜歌词匹配与坏数据降级

- **触发与原因**　重复时间戳覆盖译文，破损 XML 和异常时间戳会阻断回退，复合歌手与不同宽度标点影响匹配。
- **处理**　保留同刻各行顺序、原文间距及原始搜索写法，仅比对时折叠繁简和标点。畸形时间轴返回无匹配，统一自定义分隔符，取词超时前复选有效逐字结果，去掉标题正则嵌套回溯。
- **回归锚点**　AuditRecoveryTests.Bug734_DamagedXmlAndLocalizedCreditsKeepTheirContent、LyricHighlightPolicyTests、歌词和目录匹配套件

### BUG-735｜取词和名单连接、取消、响应上限与并发释放

- **触发与原因**　过期查询仍会继续，代理和地址族切换连不上时无诊断，取消中的名单请求可能撞上资源释放。
- **处理**　受管连接按同一目标错峰尝试地址族，限制缓冲并记录来源和异常类型。取词回到原上下文发布，淘汰时取消子请求。限制头像下载来源、缓存和大小，名单门闩等所有在途请求退出后释放。
- **回归锚点**　AuditRecoveryTests.Bug735_ShareAndAccountRequestsHaveLimits、LyricsService 与 Credits 回归套件

### BUG-736｜音频设备热插拔、阻塞恢复与编辑隔离

- **触发与原因**　列表、预览和写操作使用不同的设备世代，且设备和音量共用队列，端点长时间不返回会连带拖慢操作。
- **处理**　换输出时重读可见浮窗并关闭旧菜单，按来源和会话校验写入。区分外部静音与主动取消静音，同步滑杆缓存。默认设备读取有时限和在途上限，迟到失败被观察，设备队列独立，熄屏跳过预取。
- **回归锚点**　AuditRecoveryTests、PanelVolumeDragTests、AudioRefreshTests。需真实热插拔和异常驱动回测。

### BUG-737｜音频信息、资源图标与滚轮预览

- **触发与原因**　关闭空间音效仍可能记录默认格式。无路径会话和 DLL 资源的占位内容被显示，旧选择延后覆盖新预览。
- **处理**　零格式按关闭显示，未知会话使用本地化名称，带索引 DLL 改用进程图标。设备预览立即显示，过期操作不再回填名称。
- **回归锚点**　AuditRecoveryTests、音频与托盘回归。当前 SDK 无 DTSXForHomeTheater 成员，未识别的有效格式保留通用已启用状态。

### BUG-738｜低刷新率、并行频谱与进程回环恢复

- **触发与原因**　低频消费者读到已过期的上一帧，不同柱数反复重建边界并争用峰值。高采样率和窄带设备使用同一窗长，数字静音与停流混淆。
- **处理**　按柱数保留边界及随时间衰减的峰值，覆盖 5 Hz 读数。按采样率调节分析窗，跳过带外频段。分开音频包到达与可听信号，设备失效快速重连，成功接入清空长冷却。
- **回归锚点**　AuditRecoveryTests、SpectrumAutoGainPolicyTests、SpectrumCancellationTests。需蓝牙、USB 声卡与音频增强实机回测。

### BUG-739｜负载采样、驱动返回和托盘消息边界

- **触发与原因**　计数器回退或空闲增量偏大可造成无符号回绕，驱动传回的字符串缺少边界，瞬时失败后不再采样。
- **处理**　防止回绕，以采样开始计时。依据 PDH 实际缓冲验证项数、指针、终止符和有限值，先分配再换缓冲，查询失效后限速重建。统一钩子消息宽字符与托盘错误捕获。
- **回归锚点**　AuditRecoveryTests.CpuAndGpuRejectInvalidSnapshots、系统监控回归。未触发驱动故障。

### BUG-740｜启动目标、外链及进程版本查询

- **触发与原因**　远端或配置目标需限定协议和参数边界，提权进程的模块路径可能不可读。
- **处理**　外链只用规范化的 HTTP(S) 地址，应用身份校验后通过 ArgumentList 传入。升级和诊断优先读取受限查询句柄能提供的路径。
- **回归锚点**　AuditRecoveryTests.CachedFontAndLaunchTargetsAreValidated、QuickLaunch、Update 组。

### BUG-741｜字体缓存、高对比度切换和封面热路径

- **触发与原因**　仅校验字体大小，固定主题没有跟随辅助功能，后台取色预热无实际使用方。
- **处理**　同长字体逐段比对，写入落盘失败退回内嵌资源。保持未知任务栏主题，刷新固定主题下的高对比资源，修正控件文字与系统底色配对。移除后台冗余取色，分开深浅缓存。
- **回归锚点**　AuditRecoveryTests、SettingsGlassPaletteTests、PerformanceAndStabilityRemediationTests。

### BUG-742｜更新卡片缩放、辅助显示与系统关闭行为

- **触发与原因**　小屏和工作区变更可能切掉操作区，禁用动画残留硬阴影，系统关闭没有沿用下载时的最小化规则。
- **处理**　按可用空间等比约束，响应 DPI、屏幕和工作区变化。高对比使用系统色并停用纹理噪点，关闭动画时收起两层阴影，下载与校验中按 Alt+F4 收回到胶囊。
- **回归锚点**　UpdateWindowAndCapsuleTests、AuditRecoveryTests。

### BUG-743｜安装器跨账号提权、卸载占用与便携隔离

- **触发与原因**　所有用户安装时，管理员的缓存、运行库和启动项不代表发起升级的账户。会话内互斥体也不能覆盖远程会话。
- **处理**　机器安装仅认可机器运行库并跳过用户缓存清理，无法访问发起进程时限时等其确认退出。仅匹配已加载配置中本安装路径的启动命令。机器版额外保留跨会话存在标记，便携版不再阻挡卸载。
- **回归锚点**　安装器编译、安装边界回归。未实际执行跨账号提权、卸载或 RDP。离线用户配置不加载。

### BUG-744｜长更新日志挤占操作区与专辑配色不一致

- **触发与原因**　更新卡片的标题跟随日志滚动。只列四项且有链接时，剩余内容必须另开页面。空日志后收到内容仍可能保持折叠。
- **处理**　固定标题、版本和底部操作，日志区在清单原有上限内完整展示并可滚动，首四项参与动效，保留外部详情。沿用大卡片取色，按弹窗打开时的封面一次生成克制的暗色底、唱片封套与进度色，无图回落中性灰。下载时切歌不会改变对话框配色。高对比模式服从系统颜色，减弱动效时停用装饰。
- **回归锚点**　UpdateAlbumCardTests、UpdateWindowAndCapsuleTests、AuditRecoveryTests.UpdateCardAdaptsWithoutChangingSystemSettings。覆盖三语、空日志到长日志、下载、核对、错误、就绪、小工作区及系统配色恢复。

### BUG-745｜后台换图后异步上下文仍引用上一张专辑颜色

- **触发与原因**　在线高清图已生效，异步读入更清晰的 SMTC 封面后，先前调用上下文内的缩略图标识仍优先于新图，导致取色或修剪命中旧缓存。
- **处理**　统一读取已提交的当前图标识。仅在需要时取色，保留独立哈希、采样数量和主题缓存键，避免为冗余低清图触发额外通知。
- **回归锚点**　ArtworkRecoveryTests.Bug725_RedundantLowResSmtcRefreshPreservesCachedOnlineHdArtworkHashAndColors、PerformanceAndStabilityRemediationTests。覆盖跨曲返回、低清刷新、清晰原图替换与后台解码。

### BUG-750｜权限变化和弹窗销毁中断播放器控制

- **复现**　酷狗管理员窗口切模式可能向界面抛出访问异常。取消喜欢时短命弹窗使枚举提前停止。网易云在读取进程启动时间失败时失去按钮引用。
- **根因**　无障碍错误过滤不全，跨进程资源的所有权移交过早，空白文档没有激活。
- **修复**　将拒绝访问、失效对象及错误字段归入操作失败，逐弹窗隔离。网易云先验证收藏再转移按钮，复用空树唤醒。
- **回归锚点**　MediaAuditRegressionTests.Bug750、KugouClientControlsTests、NetEaseTransportTests。高权限客户端未操作。

### BUG-751｜音乐来源和浏览器进程错配

- **复现**　桌面封装客户端与浏览器同开时，音量可能误调浏览器。部分音乐应用漏报。
- **根因**　品牌映射混入浏览器，Edge 和 360 家族标识不一致，诊断目录漏项。
- **修复**　优先显式宿主，桌面进程别名与 PWA 分开。复用音乐标识并补充独立源过滤诊断。
- **回归锚点**　MediaAuditRegressionTests.Bug751、MediaSourceCompatibilityTests、MediaSourceKindPolicyTests。

### BUG-752｜网页切歌断连及同曲封面固定

- **复现**　已验证的 YouTube Music 网页在标题过渡空读、跨冷却、息屏或补发缩略图后仍显示旧内容。
- **根因**　一次性复查早退，封面已缓存即不再读，时间戳回退校正被当作乱序。
- **修复**　以实际发现冷却重排待执行的单次复查，空读断线和唤醒也可复查。仅元数据事件触发替换，旧封面保留到成功。允许串行网页校时，逐窗隔离权限拒绝。
- **回归锚点**　VerifiedYouTubeMusicFallbackTests.Bug752、Bug723。使用注入图像与模拟快照。

### BUG-753｜切歌事件、会话和菜单读取清理

- **复现**　QQ 音乐只更新封面时被缓存遮挡。元数据读提前结束时菜单仍被持有，重启或切源可能遇到跨线程订阅。
- **根因**　只比较文字，事件注册包在锁内，菜单回调没有覆盖退出路径。
- **修复**　让缩略图更新驱动一次快照，订阅移到锁外并在代际改变时退订。窗口和进程成对发布，清理只针对本次读取，销毁时解除静态订阅。
- **回归锚点**　MediaAuditRegressionTests.Bug753、QQMusicPlaybackMonitorTests、SessionMetadataReadTests。

### BUG-754｜播放状态短读和文件占用

- **复现**　网易云更新播放列表、写入电台队列或退出时，半截读数会被当作有效数据。
- **根因**　缺少返回字节数校验，文件共享方式过窄。
- **修复**　验证完整读取与原生类型，读取和回收串行化。列表允许并发写入和替换，拒绝访问按缺失处理。
- **回归锚点**　MediaAuditRegressionTests.Bug754、LegacyAnchorTests.Bug046。只对单测自身进程的无效地址执行失败验证。

### BUG-755｜系统媒体会话重建、异常时钟和命令回读

- **复现**　同 ID 的会话替换后可能命中旧缓存。超长时长和无时间戳的会话导致跳转异常、状态确认延迟。
- **根因**　缓存只跟随包装层事件，跳转直接做 TimeSpan 算术，回读反复建目录。
- **修复**　监听原生列表变化，隔离失效条目，过滤哨兵值，回读每轮只建一次目录，空基线不证明跳转。任务超时继续观察迟发异常。
- **回归锚点**　MediaAuditRegressionTests.Bug755、NativeMediaTransportTests、NetEaseTransportTests、PlayerPresenceProbeTests。

### BUG-756｜专注封面清晰度、在途图片读取和超时回退

- **复现**　全屏放大胶囊预览。一个挂起的播放器会阻塞后续封面。
- **根因**　解码与网络尺寸都按缩略图处理，所有来源共用单槽，HTTP 超时按用户取消抛出。
- **修复**　保留最多三张、合计不超过 4 MiB 的压缩原图供专注后台按最长边 1024 以内解码。保持胶囊预算与配色。按来源独立限流，限制流长度为 16 MiB，超时后可走回退。
- **回归锚点**　ArtworkRecoveryTests.Bug756、Bug725、Rc5UserReportsRegressionTests。模拟图与信号量验证，实际原图像素仍取决于播放器。

### BUG-757｜Spotify 任务栏远端切歌封面闪空

- **复现**　切换新曲后短时间只收到文字，任务栏图像与底色闪空。
- **根因**　封面晚于元数据，空帧直接清除视觉内容。
- **修复**　仅 Spotify 桌面任务栏保持上一封面及标题至多 450ms。新曲状态、取消跳转立即生效，换源、离开任务栏及卸载清理等待。
- **回归锚点**　ArtworkRecoveryTests.Bug757。未合外部 PR，Spotify 实机远端切歌待验。

### BUG-758｜Spotify Connect 跳转、授权及限流

- **复现**　小步拖动假成功，跨语区同曲或授权更新后收藏与绑定失效，切号后可能续用旧设备。
- **根因**　依据静态位置判成功，语言及设备跨曲跨账号共用，失败读写污染缓存。
- **修复**　对照自然进度与真实位移确认，限制语言回退范围，读请求仅 401 续一次，有界退避并绑定连接代次，临时解密失败保留原文件和后续持久化机会。
- **回归锚点**　SpotifyTransportTests.Bug758、SpotifyTrackTests，使用内存 HTTP 替身，未接 Spotify。

### BUG-759｜云端账号切换、超时与重定向

- **复现**　续期或登录网络超时误判退登，切号可遗留前一账号写入。
- **根因**　手动 Cookie 允许自动跳转，超时与用户取消未区分，后台写入脱离账号生命周期。
- **修复**　关闭自动跳转并校验 QQ 回调，隔离取消与网络超时，重置时中止旧写入、清内存票、更新渠道和过期字段，等待不再分配内核事件。
- **回归锚点**　MediaAuditRegressionTests.Bug759、QQMusicQrLoginServiceTests、NetEaseAndWeChatLogin，仅离线校验。

### BUG-760｜QQ 音乐歌单别名和续票

- **复现**　同名不同人假亮红心，短暂续期失败或下架曲导致整张歌单失效。
- **根因**　别名拒绝后撤回宽松分词，换票冷却过早建立，分页仅信声明数量。
- **修复**　严格原生映射，歌手按真实分隔符，内存新票优先并串行换票，确认成功的尾部空页允许前缀，限制最大页数。
- **回归锚点**　MediaAuditRegressionTests.Bug760、QQMusicFavorite 与 QQMusicCatalogJson 离线测试。

### BUG-761｜网易云同名曲目与专辑红心

- **复现**　旧 FM 短标题干扰本地曲、播客与同名多专辑识别，短时故障整曲不复查。
- **根因**　标题使用任意子串，专辑未传，失败状态复用。
- **修复**　限制附加标题词界并核对歌手，两条查询传专辑，并对暂时失败安排延迟重查。
- **回归锚点**　MediaAuditRegressionTests.Bug761、NetEaseTrackMetadata、NetEaseFavorite。

### BUG-762｜切源、息屏与时钟回拨下的模式采样

- **复现**　QQ 单独面板不显循环，切歌或唤醒丢辅助状态，校时后模式停更。
- **根因**　模式首次触发遗漏 QQ，争锁直接放弃，若干 TTL 假定墙钟不回拨，显示关闭仍会触发辅助采样。
- **修复**　首次显示同步 QQ，合并在途刷新后的补读。停止熄屏采样，唤醒重发来源并校准进度，时效使用单调时钟或校验负差。
- **回归锚点**　MediaSourceSelectionTests、VerifiedYouTubeMusicFallbackTests、SpotifyTransportTests。

### BUG-763｜独立播放器轮询退出、唤醒和来源过滤

- **复现**　熄屏后强制刷新可能重开句柄，旧读取覆盖新一代播放状态，屏蔽来源后继续查询。
- **根因**　轮询所有权与取消未原子交接，过滤器和屏幕状态缺失。
- **修复**　原子取得和释放轮询所有权，过滤变更撤销查询，网易云锁内先验取消和所有权，空闲裁剪保留当前曲。
- **回归锚点**　MediaAuditRegressionTests.Bug763、NetEaseTransportTests、BodianMusicProviderTests、LegacyAnchorTests。

### BUG-764｜独立播放器回环连接、播放顺序和歌词身份

- **复现**　代理拦截本机接口，洛雪查词期冻首行和切歌串词，foobar 汉化顺序判错，AIMP 歌词偏好未生效。
- **根因**　回环走默认代理，临时歌词和完整歌词混存，缺身份检查、语言映射和用户设置。
- **修复**　回环直连，洛雪实时歌词每轮更新并在整词返回后复读状态，AIMP 传完整偏好，三家对照曲目再跳转，foobar 支持中文并隔离旧轮询。
- **回归锚点**　MediaAuditRegressionTests.Bug764、FoobarAdaptationTests 与 LegacyAnchorTests，本地假 HTTP 响应。

### BUG-765｜多源保活与跨源播控

- **复现**　双开时未选中播放器误启独立轮询或抢占，切源后旧命令和读回仍占队列。
- **根因**　将未选中等同于无原生会话，来源切换未传递到在途任务，空目录消耗恢复机会。
- **修复**　按原生目录抑制后台探测，独立正在播放源保持优先，手选清旧基线，转走后终止 QQ 恢复，切换时取消旧命令并限制跳转等待，唤醒及 RPC 断开重连。
- **回归锚点**　MediaAuditRegressionTests.Bug765、MediaCommandSourceTests、MediaSourceSelectionTests.Bug284、StandaloneMediaSelectionTests、PanelSeekConfirmationTests。

### BUG-766｜QQ 自动切歌的前后时间轴

- **复现**　自动切歌时下一曲进度先到数秒，旧标题短暂采用下一曲时长，反向顺序也可能继承旧时长。
- **根因**　候选满三秒直接晋升，旧时长位置归零即当成新曲证据。
- **修复**　由上一曲预计末尾与时钟归零共同辨认自动切换，到达标题前不晋升，标题先到时同长归零等待新样本。
- **回归锚点**　MediaAuditRegressionTests.Bug766、QQMusicPlaybackMonitorTests、QQMusicRecordingHandoverTests。未复现用户实机现场。

### BUG-767｜后台播放器临时窗口、多宿主与混合缩放

- **复现**　切模式或拖动时隐藏窗口显形、任务栏闪出按钮，网易云迷你窗遮挡正确主窗，两屏缩放不同导致错误坐标。
- **根因**　先恢复窗口再关闭菜单，临时样式未抑制任务栏，按 Z 序首个窗口或过期尺寸缓存选取。
- **修复**　关闭新建菜单后再归还原样式，隐藏态临时抑制任务栏。QQ 采用目标窗口 DPI，隐藏态唤醒后重读控件，限制可见预热缓存。网易云同进程优先有 CEF 树的主窗口并核对 DPI 与客户区。
- **回归锚点**　MediaAuditRegressionTests.Bug767、QQMusicFooterReaderTests、NetEaseTransportTests。模拟窗口和源码范围验证，混合缩放与托盘实际体验待测。

### BUG-768｜有声内容、分隔符及无歌手标题

- **复现**　有声书和带多处分隔符的曲名在窗口标题、恢复或红心验证时断链。
- **根因**　只接受单个分隔符及非空歌手，未区分已知曲目和无依据猜测。
- **修复**　有已知曲目时精确比对完整标题，含分隔符亦可匹配。网易云支持本地 origin 和创作者字段，纯标题兜底需本机活跃音频。
- **回归锚点**　MediaAuditRegressionTests.Bug768、QQMusicTrackPreviewTests、QQMusicClientFavoriteTests、NetEaseMediaProviderTests。

### BUG-769｜汽水音乐与 Apple Music 的辅助功能超时

- **复现**　慢速 MSAA 读取使汽水高频空转，红心可能与播控重叠，Apple Music 红心遇隐藏窗口或卡顿永久占用。
- **根因**　超时只清快照，红心未纳入限时互斥，主窗口句柄不足以确定 Apple 播放器。
- **修复**　汽水超时退避，底层调用退出后立即恢复。红心与播控互斥。Apple Music 同会话枚举窗口，核对歌曲后只调用一次，真正的调用退出才释放锁。
- **回归锚点**　MediaAuditRegressionTests.Bug769、SodaMusicContentionTests。假工作线程验证超时不并发，未操作真实播放器。

### BUG-770｜波点增量日志和同进程多窗口

- **复现**　日志半写导致中文被拆坏，迷你窗和主窗并存时汽水和波点误判多实例。
- **根因**　分块解码丢失 UTF-8 半字符，按窗口计数而未按 PID 区分。
- **修复**　保持解码器状态，轮换重置，超长残行丢弃到下个换行。同进程优先主窗口，跨进程维持歧义拒绝。
- **回归锚点**　MediaAuditRegressionTests.Bug770 在中文第一个字节中断写入并接续、BodianMusicProviderTests。

### BUG-771｜洛雪收藏的本地曲身份

- **复现**　无歌手本地曲或字符串时长使收藏读取失败。
- **根因**　null 与空字符串比较失配，仅能解析数字。
- **修复**　允许空歌手等价，时长按固定文化解析有效数字，偏差超一秒仍不接受。
- **回归锚点**　MediaAuditRegressionTests.Bug771。Apple 路径见 BUG-769。

### BUG-772｜管理员播放器权限及酷我混合缩放

- **复现**　管理员启动的 QQ/酷我/MusicPlayer2 可能有按钮但动作无反馈，酷我移动到不同缩放显示器仍沿用旧底栏。
- **根因**　使用 MainModule 获取路径，命令未检查目标权限，底栏缓存只关联尺寸。
- **修复**　采用有限查询权限读取路径，目标权限较高时拒绝指针或命令并节流记录。酷我缓存关联 DPI，发送前有变化则重读。MusicPlayer2 缺目录不构建监听。
- **回归锚点**　KuwoFooterWindowTests、PlayerFavoritesAndKuwoTests、MusicPlayer2 目录及 QQ 回归。未提升权限或实际操作播放器。

### BUG-773｜iTunes 退出期被再次激活的窗口保护

- **复现**　经典 iTunes 保存资料库时进程仍存在，ROT 已无实例，可能再次激活本地类厂。
- **根因**　WaitForInputIdle 首次空闲后无法表明播放器仍能交互。
- **修复**　ROT 优先，仅在原进程仍拥有已启用主窗口时允许原有本地类厂回退。
- **回归锚点**　ITunesMediaProviderTests.Bug688 验证活动对象可用。未实测经典客户端退出，窗口检查与调用分属两个 API，仍有微小退出竞态。

### BUG-780｜任务栏重建后截断或位置过期（DBG-042）

- **现象**　任务栏重建后截断或位置过期（DBG-042）（SWM-278、281、313）
- **原因**　显示器目录与占用区刷新脱节，设置和显示变更共用派发标记，旧恢复任务可能误清新任务。原机固定横坐标硬裁切未复现。
- **修复**　重载同步清缓存、拆分环境与设置派发。用已确认客户区和 WPF 实际 DPI 校正仍为初始尺寸的宿主，恢复回调受当前任务身份保护。
- **回归**　DockedRootDoesNotRetainStartupWidthOnMixedDpiMonitors、CapsuleKeepsAllForegroundPixelsAcrossHorizontalOffsetsAt192Dpi，左竖屏 150% + Nexus 原机待验

### BUG-781｜跳转后保护提前停止（DBG-037、BUG-719）

- **现象**　跳转后保护提前停止（DBG-037、BUG-719）（SWM-165）
- **原因**　重排经 Dispatcher 派发，读回旧空区域立即停表。
- **修复**　按下一次受限检查读取新区域，输入优先级执行，保留曲目及宿主失效退出。
- **回归**　TaskbarWindow.SeekRecovery、TaskbarObservationRecoveryTests，真实网易云与 Explorer 待验

### BUG-782｜呼出慢、遮图标与息屏清理不全（DBG-031）

- **现象**　呼出慢、遮图标与息屏清理不全（DBG-031）（SWM-167、309、312、321、334）
- **原因**　自动隐藏仅等位置事件，外层矩形没变时丢掉图标刷新，隐藏/丢失托盘未完整退订。
- **修复**　监听显隐，运动期 24 ms 确认，隐藏期低频兜底，尾次探测防吞变更。息屏卸钩，停止校验和引导手势，恢复时重新绑定。
- **回归**　TaskbarWindow.WindowProc、RegisterTaskbarLocationHook、ApplyBackgroundPruneLevel，Win10/11 实机时延待验

### BUG-783｜跨屏归属和展开卡清理错误

- **现象**　跨屏归属和展开卡清理错误（SWM-055、279、310、317）
- **原因**　配置键可能为空或与实际宿主设备不同，自动隐藏跨缝时 HWND 大部在邻屏。
- **修复**　统一实际任务栏设备标识，空键也可关闭清理。归属先看边长，再看主副栏、触发边和重叠。校验副任务栏有效性。
- **回归**　TaskbarPlacementRecoveryTests、TaskbarMonitorPolicy.ResolveOwner、MainWindow.ResolveEffectiveTaskbarTargets

### BUG-784｜全屏误判和独立停靠层级丢失

- **现象**　全屏误判和独立停靠层级丢失（SWM-164、166、318、320）
- **原因**　更新、通知、主窗的全屏检测分叉，截图与游戏覆盖层干扰。受保护前驱窗口可能拒绝插入。
- **修复**　统一客户区和边界全屏规则，排除透明及系统覆盖层。仅当前驱未覆盖托盘且托盘置顶时补位。
- **回归**　FullscreenSuspensionPolicy、TaskbarDockService.AlignIndependent，管理员前驱、Win+G 与实体游戏待验

### BUG-785｜拖出重入、右键误提交与自动隐藏中断

- **现象**　拖出重入、右键误提交与自动隐藏中断（SWM-060、142、314、330、331）
- **原因**　创建窗口会同步泵入消息，迟到的回调忽略取消，隐藏时误杀拖出，固定角仍可拖动。
- **修复**　按手势代次校验并关闭无主窗口，异常清理。隐藏时保留已捕获的拖出，右键取消半途预览，锁定贴角位置。
- **回归**　TaskbarWindow.CardPull、Window_ContextMenuOpening，实机长按拖出待验

### BUG-786｜悬浮胶囊跨屏错位、抢点或丢失

- **现象**　悬浮胶囊跨屏错位、抢点或丢失（SWM-057、058、059、061、143、332、333）
- **原因**　初始屏和实际屏不同，拖拽原点、被动态、断连与专注遮挡未随目标屏重算。
- **修复**　创建前以系统 DPI 放置，拓扑变更找回，按所在屏判断全屏和专注，缩放同步原点。手动形态断连给短宽限，落地保留最新被动态。
- **回归**　GameCapsuleWindow.Motion、Resize、TaskbarWindow.GameCapsule，实机跨屏待验

### BUG-787｜悬浮外观、声光剧场采样和性能档未跟随

- **现象**　悬浮外观、声光剧场采样和性能档未跟随（SWM-144、285、286）
- **原因**　音频请求遗漏剧场和独立悬浮面，配置与档位变更没有完整转发。
- **修复**　同步外观、体验、档位和采样需求，受遮挡的任务栏不重复订阅。
- **回归**　TaskbarWindow.ApplyExperienceSettings、TaskBarMediaControl.Spectrum，未操作真实 WASAPI 会话

### BUG-788｜展开卡、偏好侧栏及音量弹层错位

- **现象**　展开卡、偏好侧栏及音量弹层错位（SWM-010、011、038、039、040、041、178、181）
- **原因**　分区、条幅、DPI 和恢复滑块后沿用旧尺寸。捕获失败、关闭反转遗留缩放状态。
- **修复**　重定位紧凑弹层和侧栏，重新计算锚点、舞台与双条幅高度。取得捕获后再启动缩放，反转时重置变换。
- **回归**　BothStripsContributeHeightOnlyWhenVisible、FullPanelResizeTests，异 DPI 热插拔待验

### BUG-789｜展开卡跳转、焦点和热切换失步

- **现象**　展开卡跳转、焦点和热切换失步（SWM-009、012、042、179、180、182、218）
- **原因**　隐藏控制区不继续消费超时，弹出控件收尾缺焦点复核，动效档位和配色基值滞后。
- **修复**　让待确认跳转继续计时，交互尾声复核焦点，语言更新保留齿轮提示，刷新系统动效/高对比及性能档，颜色动画使用新终值。
- **回归**　TaskbarFullPanelWindow.Interactions、Preferences、Appearance、PanelSeekConfirmation。真实前台失焦和高刷待验

### BUG-790｜卡片切句重复布局、同时间跳转与 RTL 文字断开

- **现象**　卡片切句重复布局、同时间跳转与 RTL 文字断开（SWM-008、231、233）
- **原因**　全局同步布局并多次重算。相同起点被当作上一句，RTL 拆字后连写失效。
- **修复**　只测量歌词子树，合并同批波形刷新。展开卡与桌面唱机跳过相同时间并忽略空行，RTL 保持连写方向。
- **回归**　DuplicateAndBlankCuesDoNotTrapReverseTurntableSelection、KineticLyricPresenter。胶囊预告和 Focus 由对应组复核

### BUG-791｜桌面卡缩放舞台、放大窗及副屏位置异常

- **现象**　桌面卡缩放舞台、放大窗及副屏位置异常（SWM-032、076、077、109、220、221、303）
- **原因**　DIP 坐标和 HWND 像素混用，阴影外溢被判屏外，副屏窗口激活抢焦点，拓扑变化遗留隐藏状态。
- **修复**　用目标屏 DPI 计算可见尺寸，允许阴影越界，建窗前预定位，按副屏锚点复位，非激活放大，显示器变化收回舞台。
- **回归**　ShadowOverhangKeepsTheSystemCoordinateOnPortraitMonitor、DesktopCardPlacementPolicy，拔屏和真实全屏待验

### BUG-792｜桌面卡弹层丢锚点、指针误避让及动效失效

- **现象**　桌面卡弹层丢锚点、指针误避让及动效失效（SWM-078、080、213、216、223）
- **原因**　使用脱树按钮定位，弹层中继续自动隐藏。内容动效绑到背景漂浮预算，着色器重叠。
- **修复**　使用仍在视觉树的锚点，弹层期间保持可操作，区分内容与环境动效预算，热切跟随系统设置，对不透明遮挡和自带噪点材质停额外绘制。
- **回归**　DesktopMusicCardWindow.Styles、SyncDitherGrain、OnAmbientRendering，真实核显档和高对比热切待验

### BUG-793｜桌面卡片未同步歌词误跳转、逐字开关与双语失步

- **现象**　桌面卡片未同步歌词误跳转、逐字开关与双语失步（SWM-232、234）
- **原因**　把纯文本合成时间当作可导航时间，个别唱机和封套分支直接取原文。
- **修复**　桌面卡导航、擦亮检查同步资格，使用当前语言和逐字偏好，按所选文本确定可用时序。
- **回归**　DesktopMusicCardWindow.Turntable、Sleeve、KineticLyricPresenter，Focus 和共享歌词服务见对应组

### BUG-794｜灵动岛、悬浮球跨屏落点、收起与设置恢复问题

- **现象**　灵动岛、悬浮球跨屏落点、收起与设置恢复问题（SWM-033、034、035、110、222、280、306、316）
- **原因**　延迟 DPI 回调覆盖新坐标，贴边忽略邻屏和保留区，菜单失焦时误收起，非采样模式持续唤醒。
- **修复**　用系统坐标持久化并拒绝过期回调，尺寸即时变化也按贴边重算，邻屏或任务栏接缝不外伸，菜单期间保持展开。补齐五字段重置、关卡与高对比响应，按需启停采样。
- **回归**　DisplayModesRestoreAlsoCopiesIslandPositionAndAppearance、DynamicIslandWindow，原机跨屏拖放待验

### BUG-795｜主题跟随、竖排、绘制生命周期及覆盖层互斥缺漏

- **现象**　主题跟随、竖排、绘制生命周期及覆盖层互斥缺漏（SWM-037、053、054、140、141、207、226、311、315）
- **原因**　系统强调色覆盖专辑色，关闭后仍写无效渲染目标，按压/拖动和绘制资源未完整收尾。
- **修复**　禁用系统强调色覆写并按主题重算，释放过期资源，冻结热路径图形，限制竖排字号，水流和更新覆盖层先撤销进度捕获。
- **回归**　WindowAppearanceService、LayoutRenderEngine、TaskBarMediaControl、CapsuleGestureGuide。GPU 资源长期占用未实测

### BUG-796｜内嵌音频栏异极性字色和按钮交互失效

- **现象**　内嵌音频栏异极性字色和按钮交互失效（SWM-224、338）
- **原因**　设备名继承独立弹层色，模板命名和触发器顺序阻断反馈。
- **修复**　内嵌按钮使用色场前景，接通 BorderBrush 与居中变换，按下态优先。
- **回归**　HiFiPanelResources.xaml、TaskbarFullPanelWindow.xaml，键盘与真实系统主题待验

### BUG-797｜通知窗口无封面留残光、竖栏方形胶囊错轴

- **现象**　通知窗口无封面留残光、竖栏方形胶囊错轴（SWM-036、305）
- **原因**　清空图片未恢复占位，宽高相等一律按横栏计算，边距可能大于工作区。
- **修复**　隐藏时同步清理光晕和占位，按最近工作区边推断方形锚点，限制边距及非有限输入。
- **回归**　SquareAnchorUsesNearestTaskbarEdgeAndClampsOversizedMargins，四角等距时按横栏

### BUG-798｜Explorer 重启后托盘图标可能长期缺失

- **现象**　Explorer 重启后托盘图标可能长期缺失（SWM-079）
- **原因**　NIM_ADD 失败后没有后续尝试，注册消息为零也可能误响应。
- **修复**　失败后延时重试，间隔递增至 32 秒，成功或退出停止。注册消息判非零。
- **回归**　ShellTrayIconService.RetryRegistration，真实 Explorer 重启未执行

### BUG-799｜水纹除零、竖胶囊裁切和软件缩放卡顿

- **现象**　水纹除零、竖胶囊裁切和软件缩放卡顿（SWM-120、138、214）
- **原因**　三角函数除数可能为零，边界圆角固定用高度，软件帧逐次替换图像。
- **修复**　WPF、CPU 与 WebGL 给除数下限，字形留 3px，圆角按短边，软件模式复用 Image 并合并连续小幅缩放，宽高比明显改变即重画。已用本地 fxc 更新两份 ps_3_0 字节码。
- **回归**　VerticalFlowClipUsesTheShortSideForBothRadii、GradFlowCompatibilityTests，真实显卡与 WebGL 联调待验

### BUG-800｜透明 PNG 干扰强调色

- **现象**　透明 PNG 干扰强调色（SWM-137）
- **原因**　索引与高位深格式被转为不含透明度的 Bgr32。
- **修复**　使用 Bgra32 保留 alpha，清空统计栈缓冲，只计算可见像素。
- **回归**　TransparentIndexedAndHighDepthPixelsCannotSupplyAnAccent

### BUG-801｜分数 DPI 下蓝噪点被放大

- **现象**　分数 DPI 下蓝噪点被放大（SWM-217）
- **原因**　固定 128 DIP 的视口与物理像素不一致。
- **修复**　六处噪点面按实际 DPI 计算物理像素视口，随窗口 DPI 更新，卸载退订。
- **回归**　NoiseTileMatchesPhysicalPixelsAtFractionalScales，纹理观感待实屏

### BUG-802｜居中副栏、旧式任务栏和内嵌工具栏锚点问题

- **现象**　居中副栏、旧式任务栏和内嵌工具栏锚点问题（SWM-304、319）
- **原因**　位置阈值是固定像素，旧列表误信居中注册表，兼容 Start 与真实按钮混淆。
- **修复**　按缩放识别小组件留白并按区间中心选边，检测可见经典任务列表，保留真实 Start 及可见独立 DeskBand。
- **回归**　CenteredTrayWithWidgetsAndOneFreeSpanKeepsLeftAnchor，第三方任务栏实机待验

### BUG-803｜窄槽单键整条隐藏、非法长度和溢出

- **现象**　窄槽单键整条隐藏、非法长度和溢出（SWM-307、308）
- **原因**　首个圆形控件被双扣边距，整数距离和间隙扩张可能回绕，非有限缩放传播。
- **修复**　首个圆键留 2 DIP，过窄改用图标布局，长整数裁剪，拒绝非法长度并回退无效缩放。
- **回归**　NarrowSlotPreservesSingleRoundControl、InvalidOrLargeCoordinatesDoNotWrapIntoFreeSpace

### BUG-804｜高对比下读数或描边不清、更新环不停

- **现象**　高对比下读数或描边不清、更新环不停（SWM-205、225）
- **原因**　卡片材质与系统前景不匹配，胶囊和更新覆盖层沿用装饰色。
- **修复**　双卡片切系统底板与文字，更新标记跟随系统色和减弱动效，切换时重算计时，胶囊使用不透明边线。
- **回归**　SolidCardThemePalette.SystemPalette、CapsuleUpdateOverlay，Windows 真实热切待验

### BUG-805｜歌词专辑色与纯色背景对比度不足

- **现象**　歌词专辑色与纯色背景对比度不足（SWM-273、275）
- **原因**　只校验主文字，最终透明叠加使歌词与控件不足阈值。
- **修复**　保留底色，校验相应文字在最终混合底上的可读性，按需提高透明度或使用清晰墨色。
- **回归**　AlbumLyricInkIsCheckedAfterTintAndAlphaComposition、SolidSurfaceKeepsCustomizedBackgroundAndProtectsTextContrast
- **合并复测**　原有中性灰逐色测试保持通过。彩色背景先按样式透明度校验实际合成对比度，只有低于 4.5 时才提高到刚好可读的透明度，切回可读的背景会恢复原值。

### BUG-806｜水流音量读数窄槽裁切和静态空刷

- **现象**　水流音量读数窄槽裁切和静态空刷（SWM-206、215）
- **原因**　宽度不足仍画水平扬声器，静态显示仍挂逐帧回调，隐藏没有结束状态。
- **修复**　窄槽居中显示百分比，低动效以一次定时器收尾，隐藏立即清理，冻结绘制变换并合并上下边缘共用蒙版。
- **回归**　CapsuleVolumeWaterOverlay，保留反光和滚字的独立蒙版，未进行 GPU 性能计数

### BUG-807｜Win10 透明窗口可能出现灰色外框

- **现象**　Win10 透明窗口可能出现灰色外框（SWM-219）
- **原因**　部分窗口使用 Fluent 默认客户区装饰。
- **修复**　LayeredGlassWindow 使用无边框内容模板，Win10 透明窗口禁用非客户区渲染。
- **回归**　LayeredGlassWindow.OnSourceInitialized，未使用实体 Windows 10

### BUG-808｜进度跳转等待期间读数停住，超时没有反馈

- **现象**　进度跳转等待期间读数停住，超时没有反馈（SWM-228）
- **原因**　忽略 PanelSeekPresentation 的等待投影和超时结果。
- **修复**　定时更新时采用推演位置，未确认时用本地化进度提示并限时关闭，保留专用网易云错误信息。
- **回归**　NetEaseRouteTests、RefreshTaskbarTimeline，真实播放器超时待验

### BUG-809｜歌名悬停后卡在旧宽度

- **现象**　歌名悬停后卡在旧宽度（SWM-337）
- **原因**　跑马灯结束将展开前尺寸写回，视口缩放后的绑定值丢失。
- **修复**　恢复时让现有宽度绑定重新读取源，无绑定才还原旧值。
- **回归**　HoverTitleMarquee.Restore，鼠标动态实机待验

### BUG-810｜专注高刷切句

每句重复量字、扫描像素与烘焙画布，切场时明暗读取错误。只量新行或贴纸变化的行，预先按空闲预算烘焙下一行与星尘接力，中止过时预热并回收图层，超长句回退原生排版，统一读取展示中的场景。回归见 Bug810、focus-verse-art.test。

### BUG-811｜专注笔刷

光晕和文字变换不同，纹理与语义光束重复重建，银纤未使用裁切。共用变换及静态底板，银尘缩放增加迟滞，光束和彩虹缓存局部图层，纤维按范围绘制。回归见 Bug811、focus-verse-art.test。

### BUG-812｜专注宿主恢复

浏览器故障、用户目录不可用与打开失败后可能卡住。GPU单次重载、卡死降级、隔离临时目录重试与失败释放。回归见 Bug812_Bug813_Bug814。

### BUG-813｜专注挂起与恢复

遮挡只看前台，调整大小重复发全量，异常吞掉后续同步，灭屏轮询未停。检查本屏上层窗，恢复时才重送，异常后按最新状态补同步，灭屏停表。回归见 Bug813_VisibleResize、Bug812_Bug813_Bug814。

### BUG-814｜跨屏飞入

直接打开、重复入口、目标断开漏清理或落空。统一回调和失败回收，飞行中阻止重入，落地按实时屏幕修正。回归见 Bug814_Landing、Bug812_Bug813_Bug814。

### BUG-815｜专注键盘与底栏

短停顿定格丢锚点，弹层穿透、键盘不可达、重复触发，悬停时底栏消失。保留短停顿上下文，弹层拦截与Tab导航，忽略长按、修饰键及输入法，补悬停判断。回归见 Bug815、focus-photo.test。

### BUG-816｜专注歌词与跳转

近距离跳转被旧进度误确认，重复时间戳卡住，纯文本伪时序、双向文字断连。按方向和确认序列判断，上一句跳过同时间，纯文本禁用时间操作，RTL使用原生整句排版。回归见 Bug816、focus-interface.test、focus-verse-art.test。

### BUG-817｜专注面板及指针

面板预览层级、提示、极端长宽比可达性及底栏翻译错误。修正预览层序、顶层提示、竖屏和矮窗布局、底栏文本，保留全屏且激活时隐藏光标。回归见 Bug817。

### BUG-818｜专注资源更新

动态资源遗漏版本，换屏只刷新海光。统一入口和动态资源修订号，所有场景跟随像素密度。回归见 Bug818_DynamicFocusAssets。

### BUG-819｜专注光影恢复与释放

编译失败卡在过渡，恢复后静止帧不刷新，过渡资源与闲置预热残留。失败回退，释放过渡帧缓冲，恢复后主动重绘，限有效面板预热。回归见 Bug819。

### BUG-820｜专注背景视频

播放拒绝、换源及异常回退造成黑屏或过时回调。按版本限制重试，等待新元数据，超高清降至高清再用静态图，薄雾错误降级。回归见 Bug820。

### BUG-821｜官网试听

音量与错误提示被遮挡，只读音量设备静音失效，加载失败重试和试听结束资源异常。提高层级，同步静音状态，首次点击即可重试，结束和隐藏时挂起音频。回归见 Bug821、website build。

### BUG-822｜官网图形资源

背景上下文丢失不能恢复，卸载与静止水波占用资源。监听恢复，确认脱离页面后释放，水波平静停帧。回归见 Bug822。

### BUG-823｜官网拖曳与滚轮

失焦或多指粘连，滚轮微动误调。主指针归属检查、失捕清理，归一化并累积滚轮位移。回归见 Bug823。

### BUG-824｜官网下载

镜像顺序假设，短暂断线、越界分片和取消重开造成失败或大缓冲叠加。按包和摘要匹配，有限重试，越界回滚，等待上一笔结束后分配，未知内存直接下载。回归见 Bug824、cnb-release.test。

### BUG-825｜官网导航与复制

剪贴板降级失败无提示，菜单章节、快捷键与弹窗边界错误。同步复制与手动提示，补章节、修饰键保护、断点及失焦收起、弹窗幂等。回归见 Bug825、website build。

### BUG-826｜中文文案

官网与应用中文出现工程术语。改用用户可读说明，保留指向播放器设置项的实际名称。回归见 Bug826、ConnectionFeedbackTests、website build。

### BUG-827｜关于页许可

清单、发布与重启脚本漏项，备注含开发说明。补 WebView2 及 AMLL、Atmosphere、Twemoji 条目，发布与安装携带声明和许可，核对全部包名及版本。回归见 Bug427_PublishAndRelaunch、Bug159 和离线暂存输出 Licenses。

### BUG-828｜设置搜索跳转

任务栏选项被隐藏或前置开关关闭时搜索失焦。定位任务栏形态或对应开关，用户启用后再跟随，保留设置。回归见 Bug828_HiddenAndDisabledOptions。

### BUG-829｜设置索引与标点

漏桌面卡片材质、形态、分隔符及英文句末句号。补索引、按钮定位和材质引导，允许句末句号与顿号并保留异常数字拒绝。回归见 Bug269、SettingsSymptomSearchTests。

### BUG-830｜设置及更新本地化

硬件、浏览器名称固定语言，失败提示沿用原语言。三语资源覆盖硬件与来源，更新状态保留原因键和参数，展示时按当前语言格式化。回归见 HardwarePerformanceTierTests、Bug830_RetainedErrors。

### BUG-831｜检查更新动画

模板触发器读取错误宿主。绑定进度条自身可见性和不确定状态，保留系统动效门控。回归见 Bug831_IndeterminatePulse。

### BUG-832｜设置联动与系统动效

手动折叠破坏主开关联动，外观与频谱预览不跟随系统。附加属性独立绑定，加载时刷新并订阅系统参数，卸载解绑。回归见 Bug832_ManualExpansion、AppearancePage、SpectrumSettingsPreview。

### BUG-833｜点击任务栏后独立胶囊的层级复核有首帧空档（DBG-044）

- **现象**　Win11 26H2 在 V2.0.17 起点击开始菜单或其他任务栏位置瞬闪。与独立停靠版本分界一致，原机未复现。
- **原因**　鼠标按下通知可早于 Shell 抬高任务栏。若首次异步对齐时层级仍正常，随后又没有有效重排事件，原先要等第一个 48 ms 检查。代码和调度模型能证实这段空档，不能据此确定每次闪烁都由它引起。
- **修复**　保留 BUG-670 独立顶层窗口、BUG-699 的异步处理和每轮六次上限。将六次复核的名义累计时间前移到 8、24、48、96、176、288 ms，活动期间按渲染优先级合并请求。检查到遮挡或剪枝即停，不改变焦点、鼠标命中、常驻轮询和 Shell 线程隔离。实际延迟受系统计时器与调度负荷影响。优先覆盖前 48 ms，后段检查间隔比原先长。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug833、TaskbarDeadlockAndAutoHideTests.Bug650/667/686/699。Release 隔离专项与下项合计 75/75 通过。Win11 26H2、Win10 22H2 实际点击和逐帧观感待验。

### BUG-834｜全屏视频控件获焦或重新启用时的普通胶囊让位（DBG-045）

- **现象**　全屏视频左下角控件可能被普通胶囊覆盖，尚无版本、全屏保留开关和 HWND 状态证据。
- **原因**　BUG-695 已覆盖全屏前台画面。若焦点进入播放器的独立小型 WS_POPUP，原检测只测当前小窗，就会丢失仍然铺满屏幕的所属窗口。重新启用胶囊也可能等到下次两秒轮询才更新覆盖状态。两条为可达分支，尚未证实反馈设备命中哪一条。
- **修复**　原路径未判全屏时，检查前台弹窗所属根窗口。限同进程、同显示器、可见且未最小化的非工具、非透明窗口，复用 BUG-695 的客户区、工作区和外壳排除规则。监听该全屏窗口边界，不因小窗新建游戏胶囊。重新启用时立即复核一次，不增加常驻轮询或改动用户的全屏保留设置。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug834、FullscreenSuspensionPolicyTests、TaskbarInputBoundaryTests。验证同进程归属、负坐标屏、工具窗和跨屏排除、全屏客户区与最大化工作区的区别。与上项共 75 项隔离测试通过。未开启真实播放器或操纵用户前台，网页端和客户端原机仍待验。

### BUG-835｜DBG-047 开机设置写入后没有核实登记结果

- **现象**　“已选择开启，但当前版本未登记。”对应设置偏好开启，安装路径匹配且读取到的当前用户 Run 命令为空。未登记的便携副本、另一副本与状态未知各有独立文案。
- **原因**　当前代码写入或删除后直接返回成功。若写入立即被外部策略撤销、被其他副本替换，设置层收到的成功结果与实际登记可能不一致。内存替身已覆盖该路径。现有截图不足以判定该用户机器具体是哪种原因。SWM-322 的安装器提权账号与清理边界未覆盖此路径。
- **修复**　StartupRegistrationService 在写入及删除前复核登记所有者，关闭写入句柄后独立重读。未生效时返回已有本地化错误并保留重试路径。非字符串项按未知处理。StartupRegistrationPolicy 忽略等价路径大小写，接受制表符参数边界，拒绝带引号路径后直接拼接异物。自动恢复保留便携版与其他副本限制，关停只删除当前程序自己的命令，不碰 Windows 启动应用审批或循环强制重写。
- **回归锚点**　StartupRegistrationAuditTests.Bug835 系列、Bug385_AutomaticRestoreCannotMoveAnEntryOrAdoptAPortableCopy、Bug217_StartupOnlyRequestsWriteAccessForAnActualChange、StartupCommandLineQuotesThePathAndMatchingIgnoresDecorations。隔离 Release 8/8 通过，检查仅用内存替身与纯策略，未读写真实启动项、重启登录或在反馈设备验证。若条目在复读后才被移除，仍需靠现有页面刷新识别。

### BUG-836｜时长未知或系统动效恢复后，胶囊歌词停在同一句

- **触发与原因**　SMTC 允许结束时间未知而当前位置有效。过去按总时长判断播放游标，导致有效位置也退到零。系统重新开启动画时，低频跟随可能已停，连续计时器未重启。
- **处理**　将歌词显示游标与跳转游标分开。只对已连接、有歌词、有有效位置的未知时长曲目保留进度。暂停或缺时间戳不外推，无位置不编造时钟。胶囊、展开卡片、桌面卡片与专注模式复用同一逻辑。控件加载期间监听系统动效变化，卸载时注销。跳转仍须有总时长。
- **回归锚点**　FixedWidthLyricLayoutTests.Bug836_UnknownEndKeepsReportedLyricClockWithoutEnablingSeek。未知结束时间、长行滚动、重新计时、换句、暂停及无跳转均有离屏或纯策略验证。原机动效设置与播放器待核实。

### BUG-837｜DBG-042 跟随内容缩短再拉长时，右边缘可能被竖切

- 现象与复现。用户补充胶囊长短变化时容易触发。离屏 WPF 测试在 150% 显示器、200% 画布的混合比例下，靠右从 380 缩至 190 DIP，第二帧预期右边缘为 1872 px，实测 1892 px。仅改对齐可消除偏移，但重新拉长第一帧仍出现 RenderSize 宽 208 DIP、VisualTreeHelper.GetClip 宽仅 190 DIP 的竖切。
- 原因与处理。Canvas 在仅重新排列的帧仍可用上一次 DesiredSize 作为子控件的布局槽，导致收缩时居中偏移、扩展时裁掉右侧。TaskbarWindow.ApplyCapsuleDpi 在实际宽高变化时只使所属画布测量失效，交给 WPF 本帧合并处理，保留默认对齐。PositionBar 在确认视口的动画帧也校正失配的根宽高，继续避开拖动，不强制同步 UpdateLayout。
- 另测了原生裁剪缓存。弹簧展开从首帧即预留目标矩形，若中途原生 HRGN 被改窄，终帧与缓存键相同会跳过纠正。仅在动画结束且矩形缓存命中时核对实际窗口区域，发现不符才重设。隐藏测试窗口人为注入缩窄 90 px 的 HRGN，验证恢复。未证明用户 Explorer 曾改写该区域。
- 回归锚点。ShellAuditTests.Bug837_RightAlignedShrinkThenGrowRepairsMixedDpiHostAndNativeClipAtSettle 用实际 TaskBarMediaControl、CapsuleResizeCoordinator、放置计算、WPF 逐帧测量与隐藏 HWND，覆盖 380→190→380 DIP、靠右 End 与 Start 右移 1100 px、显示器/画布 150%/200%、200%/150%、100%/150%、100%/100%。无真实双屏桌面、播放器或第三方任务栏复测，不将离屏重现等同于确认报告机唯一根因。

### BUG-838｜SWM-357 专属滚轮被水流层截断

- 触发与处理。媒体层切到水流时参与命中的按钮消失，下一格可能触发切歌。记录首次专属音量滚轮的控件矩形，水流中只在该区域内延续音量手势。五处输入携带真实按键，宿主终止拖动并按本次按压抑制释放时菜单。
- 回归锚点。Shell416Tests.Bug838_WaterKeepsDedicatedWheelAndButtonIdentity。

### BUG-839｜SWM-358 角落按钮截走滚轮与还原更新入口

- 触发与处理。左下角命中热区是独立按钮。转发悬停、滚轮，点击优先还原更新卡片。用目标屏比例与画布比例换算热区宽高。
- 回归锚点。Shell416Tests.Bug839_CornerUsesUpdateRestoreAndTargetDpi。

### BUG-840｜SWM-359 悬停预览和首次引导显示不一致

- 触发与处理。三条字幕动画统一限帧。高对比状态图标与底色取系统色，退出恢复原画刷。引导在创建窗口句柄后、显示前再次确认归属与锚点。192 DPI 播放及暂停预览离屏检查通过，系统高对比仍待实测。
- 回归锚点。Shell416Tests.Bug840_TrayUsesLimitedAnimationAndStableStatusAt192Dpi。

### BUG-841｜SWM-360 / 365 混合缩放采样和离屏锚点异常

- 触发与处理。仅乘画布 DPI 会漏掉祖先的布局变换。改以屏幕双角坐标确定范围，脱树返回空边界。菜单、紧凑弹层、异步面板与唱机缩放校验目标，锚点无效时放弃显示或回收。隐藏 HWND 测试验证 1.5 × 2 非等比变换及脱树。
- 回归锚点。Shell416Tests.Bug841_AncestorTransformAndDetachedScreenBounds。

### BUG-842｜SWM-361 / DBG-042 胶囊首次建窗落在混合缩放接缝

- 触发与处理。目标屏内缩后按目标比例换算，建窗时如原生坐标仍不符，在安装环境变化钩子前一次校准，不激活窗口。保留 BUG-837。原测试把 200% 副屏逻辑坐标直接当物理坐标校验，已按目标 DPI 换回物理单位。需要原机双屏重载。
- 回归锚点。Shell416Tests.Bug842_SeedInsideTargetAvoidsSharedEdges。

### BUG-843｜SWM-362 多屏拖动互相覆盖

- 触发与处理。新拖动按显示器保存逻辑偏移、方向与槽位中心，最多记住 16 屏。旧版没有保存 DPI，保留原物理像素作为无记录屏幕的全局回退。主动重选位置清空各屏覆盖，设置复制、重置和待合并编辑一起处理。
- 回归锚点。Shell416Tests.Bug843_PerMonitorDockUsesDipAndResetKeepsLegacyFallback。

### BUG-844｜SWM-363 / 372 / 392 探测扩张延迟、失败风暴与句柄缓存

- 触发与处理。待扩张时在 350 ms 快缓存后主动复核，等值二次样本也通知，稳态不重复通知。普通首次重试和冷启动补测保留，连续失败同键 500 ms 至 4 秒退避，异常限频记录。覆盖窗签名缓存满 16 条先淘汰死句柄。
- 回归锚点。Shell416Tests.Bug844_CooldownIsBoundedAndSecondIdenticalExpansionWakesHost。

### BUG-845｜SWM-364 / 366 偏好拖动与缩放位图异常

- 触发与处理。偏好窗口退出或主键已松开时拒绝拖动并捕获生命周期竞态。桌面卡截图遇到内存或设备异常沿用矢量路径，保留画刷断开和装饰恢复。不主动耗尽显存。
- 回归锚点。Shell416Tests.Bug845_DragAndSnapshotCanFailIndependently。

### BUG-846｜SWM-367 进度与尺寸拖动的失捕和取消

- 触发与处理。底轨必须取得鼠标捕获才进入拖动。松键、取消与失捕终止预览。两张卡片在失捕时回滚未提交缩放，Esc 优先取消进度，不关闭卡片。
- 回归锚点。Shell416Tests.Bug846_LostCaptureNeverCommitsAndEscapeCancelsBeforeDismissal。

### BUG-847｜SWM-368 字体列表与唱机不同步

- 触发与处理。隔离坏字体的读取和枚举异常，过滤常见符号字族，系统字体变化时重取列表。唱机按播放器同步开关、实际可用字体和预设选择字形。保留未定制时唱机原有衬线字。
- 回归锚点。Shell416Tests.Bug847_SymbolFamiliesDoNotReplaceLyrics。

### BUG-848｜SWM-409 独立胶囊状态滞后

- 触发与处理。创建和设置变化时同步快捷启动、收藏状态与展示内容。全屏胶囊在非拖动期间按新保存位置恢复，包括重置为默认位置。
- 回归锚点。Shell416Tests.Bug848_DetachedCapsulesReceiveCurrentSettingsAndFavorites。

### BUG-849｜SWM-412 桌面切换误结束全屏会话

- 触发与处理。仅当无前景且系统通知状态为用户离席时暂停全屏状态更新，保留游戏胶囊、副屏自动卡片与关闭记忆，暂不显示自动更新卡。普通前景切换仍走原判定，未主动触发 UAC。
- 回归锚点。Shell416Tests.Bug849_OnlyAbsentDesktopWithNoForegroundKeepsState。

### BUG-850｜DBG-044 前景关闭后独立胶囊延迟恢复

- 触发与处理。原快速复核仅校层级，无法还原被外壳隐藏的原生窗口。绑定前景线程的隐藏通知，退场时重用有界复核，发现原生窗口隐藏则走现有异步探活及区域校验。保持独立窗口及全屏避让。原机 Win11 26H2 开始菜单与固定图标仍需实测。
- 回归锚点。Shell416Tests.Bug850_ClosingForegroundCanRepairHiddenNativeDockWithoutPositionPolling。

### BUG-858｜酷狗和 foobar2000 在首帧读不到时间轴时持续快轮询

- 处理。前两次保持快速恢复，第三次未读到时记一次诊断，之后按暂停、空闲和连续失败次数逐级延长到最多 15 秒。定时器与事件刷新共用冷却，换曲和唤醒重试。
- 回归锚点。MediaRecovery416Tests.Bug858_UnreadableTimelineIsBoundedWhileRetainingRecovery。计时策略测试，未接入真实 MSAA 窗口。

### BUG-859｜QQ 音乐系统会话反复初始化或超时

- 处理。按单调时钟将连续失败退避至最多 30 秒。超时挂起请求未完成时不在同一连接堆叠，显式重连允许恢复，过期样本不回写。
- 回归锚点。MediaRecovery416Tests.Bug859_NativeFailureBacksOffAndReconnectBypassesDelay。模拟初始化异常、计时及显式重连。

### BUG-860｜波点和网易云持续调用不可用的本机组件

- 处理。SQLite 加载或入口永久缺失时只记录一次并停用对应读取，临时文件占用可恢复。网易云读取异常也沿用按实例退避，成功读完再清零。
- 回归锚点。MediaRecovery416Tests.Bug860_OptionalSqliteAndTransientStateFailuresHaveDifferentRecovery。源码检查，未卸载系统组件。

### BUG-861｜浏览器视频标签切集后无法恢复手选来源

- 处理。选择时记录是否为视频。原有来源、唯一会话和时间窗口都成立后，只重连同媒体类别，保留图片和自动跟随门禁。
- 回归锚点。MediaRecovery416Tests.Bug861_ManualVideoRecoversOnlyWithVideo。策略测试，浏览器实机待验。

### BUG-862｜手选浏览器断开期间来源列表停更

- 处理。在宽限期内继续刷新会话与播放状态，菜单沿用差异去重，失联期间展开卡保留恢复自动跟随。
- 回归锚点。MediaRecovery416Tests.Bug862_ManualReconnectKeepsAnExitAndPublishesNewOptions。模拟宽限期与入口检查。

### BUG-863｜Firefox 默认安装标识显示为十六进制

- 处理。已知的 64 位与 32 位安装标识统一按 Firefox 处理，接入手选、显示名和音量进程解析。
- 回归锚点。MediaRecovery416Tests.Bug863_KnownFirefoxIdsAreNotGenericDesktopPlayers。两个已知标识及未知标识测试，自定义路径未确认。

### BUG-864｜音乐网页应用出现错误的未连接提示

- 处理。按来源标识判断浏览器，独立音乐网页按专属标识参与诊断。未出现会话但受允许列表阻止的来源优先提示限制。
- 回归锚点。MediaRecovery416Tests.Bug864_WebAndBlockedPlayersGetAccurateDiagnostics。模拟 QQ 网页、Chrome、Spotify 允许列表。

### BUG-865｜连续播放暂停和切歌导致旧意图回写

- 处理。播放、暂停和切换均递增意图版本，派发前及回读时复核。桌面卡片、悬浮球与专注模式按在途目标反向操作，保留切歌队列顺序。
- 回归锚点。MediaRecovery416Tests.Bug865_RapidPressesWhileNextIsPendingDeliverOnlyTheFinalTarget。模拟阻塞切歌后连按两次、时序及路径测试。

### BUG-866｜云端收藏切歌再切回后显示旧红心

- 处理。将账号缓存版本与当前歌曲代次分开，迟到的同账号写入令缓存失效，回到同曲且未忙时重新核对。不同账号、不同曲目不发布旧结果。
- 回归锚点。MediaRecovery416Tests.Bug866_StaleCloudWriteOnlyReevaluatesTheSameTrack。代次测试，未写真实收藏。

### BUG-867｜播放模式连按并发读取同一个旧状态

- 处理。系统重复模式与原生入口共用串行门，进入后重验来源并限制等待。桌面卡在途期间拒绝重复点击，结束后解除。
- 回归锚点。MediaRecovery416Tests.Bug867_SystemAndDesktopRepeatUsePendingGate。入口与队列检查，客户端菜单待验。

### BUG-868｜不同窗口并发切换音频输出

- 处理。串行化默认输出读取与角色写入，轮到写入前重新核对窗口、设备版本和最新请求，窗口状态经所属调度器读取。
- 回归锚点。MediaRecovery416Tests.Bug868_OutputDeviceCommandsStaySerializedUntilWriteCompletes。源码检查，未切换系统实际音频输出。

### BUG-869｜YouTube Music 私有歌词缓存遗漏空闲回收

- 处理。面板空闲或系统空闲时保留当前歌词并释放网页历史封面，息屏取消在途歌词、清除私有缓存，避免干扰其它播放器共享图像。
- 回归锚点。MediaRecovery416Tests.Bug869_YouTubeTrimsPrivateBuilderAndArtworkOnIdle。离屏执行剪枝入口和源码检查。

### BUG-870｜网易云复用堆分配的短曲目标识解析错误

- 处理。按长度和容量判断字符串存储，读取前后核对状态并拒绝损坏的编码。仅接受已知架构、合法区间和唯一匹配。进程创建时间变化时撤销旧实例及退避。
- 回归锚点。MediaRecovery416Tests.Bug870_NetEaseShortIdCanStillUseHeapAndAmbiguousSamplesAreRejected。合成短标识、损坏数据与歧义匹配，未接入真实网易云。

### BUG-871｜部分播放器高权限运行时进程识别失效

- 处理。复用有限查询权限核对路径与创建时间。洛雪负缓存并发安全且绑定进程实例，不改变跨权限控制限制。
- 回归锚点。MediaRecovery416Tests.Bug871_ProcessIdentityUsesLimitedInformation。本进程身份及创建时间实调，提权客户端待测。

### BUG-872｜AIMP 切歌导致新旧元数据拼接

- 处理。核对远端窗口进程，两次文件信息一致且为有效曲目、时长相符后才发布，忽略损坏的文本。
- 回归锚点。MediaRecovery416Tests.Bug872_AimpRejectsTornFilesAndInactiveRecords。合成卸歌、切歌及时间冲突。

### BUG-873｜MusicPlayer2 半写列表与不安全路径

- 处理。列表半写引起的解码失败纳入既有重试，列表、音频与歌词文件共同过滤远程路径、设备名、重解析点和数据流。
- 回归锚点。MediaRecovery416Tests.Bug873_LocalLyricsRejectDevicesAndRemotePaths。路径策略与原有本地文件集，未实操目录链接。

### BUG-874｜收藏匹配参数与无关设置页重置混淆

- 处理。逐项比较收藏配置、歌手分隔符与匹配要求。参数变化时仅重算匹配，无关页面替换保留当前会话和喜欢缓存。
- 回归锚点。MediaRecovery416Tests.Bug874_LayoutResetDoesNotClearCredentialsWhileLyricsSettingsRefreshMatch。实际替换布局配置及两项歌词参数。

### BUG-875｜长休眠唤醒后进度卡在结尾

- 处理。在已有重连前清理旧元数据与歌词请求，触发封面重取，重置补充时钟。仅在旧时间戳会把曲目推至结尾时以唤醒时刻重新计时。
- 回归锚点。MediaRecovery416Tests.Bug875_WakeDoesNotProjectASongThroughEightHoursOfSleep。模拟 8 小时与短时息屏，未休眠真机。

### BUG-876｜音乐网页来源与桌面版收藏规则混淆

- 处理。将 QQ 音乐和网易云专属音乐网页识别纳入已有账号的云端收藏，保留客户端命令独立门禁。YouTube Music 按明确的宿主前缀查找浏览器。
- 回归锚点。MediaRecovery416Tests.Bug876_MusicWebAppsDoNotUseDesktopTransport。网页与桌面门禁、四种额外宿主标识，未写真实账号。

### BUG-880｜分享口令的表情、日韩文和尾标点被并入网址

- **触发与原因**　单条裸链接绕过尾标点修剪，混合文案的分词只覆盖中文和部分标点。
- **处理**　裸链复用尾标点修剪，识别假名、韩文、补充字符和间隔号，仍拒绝嵌入无效外链的目标 URL。
- **回归锚点**　LyricsFocusFollowupTests.Bug880_ShareCopyAndSingleRawLinkRespectBoundaries。

### BUG-881｜部分品牌酷狗来源和官方单曲分享无法导入

- **触发与原因**　分享模块独立枚举进程名，直链拒绝追踪参数，汽水短链重定向有不同路径写法。
- **处理**　酷狗复用桌面端来源识别，保留精确可执行文件名限制。接受追踪参数和片段，拒绝重复或伪装的曲目标识。汽水仅将官方跳转目标重建为 HTTPS 请求，支持尾斜杠和短链接下划线、连字符。
- **回归锚点**　LyricsFocusFollowupTests.Bug881_OnlyKnownPlayersAndUpgradedRedirects。

### BUG-882｜同时间戳译文被跳过且分享导入忽略信息行设置

- **触发与原因**　酷我只接收递增时间戳，汽水直接构建文档，歌词页未将过滤与歌手分隔设置传给匹配器。
- **处理**　酷我把同一时间的其余行送入译文轨，酷狗与酷我收到同一播放请求。汽水保留原音节并按公共信息行与占位策略过滤。
- **回归锚点**　LyricsFocusFollowupTests.Bug882_SameStampTranslationAndPlaceholderFiltering。

### BUG-883｜跨播放手选歌词失效且切换单曲选词清空所有缓存

- **触发与原因**　客户端和系统时钟可能在不同时刻补齐，试听曲也会在搜索时主动省略时长。单曲偏好变更曾按来源优先级变更处理。
- **处理**　保留原始精确键，容许唯一的邻近整秒记录。新存 Spotify 与 foobar 记录另存播放器、标题、艺人、专辑的摘要，系统无时长时仅接纳唯一记录，联网结果仍校验条目 ID。酷我保留仅供查偏好的试听时长。七条取词路径在查询开始绑定偏好，偏好变化后只在读到对应条目时重算，仅在有录音时长或稳定曲目编号且条目标识吻合时从弱引用取回手选词。无时长的覆盖匹配仍须由来源核实条目，自动词仍可恢复。旧记录若缺摘要，须在有时长时命中或重新选择。
- **交叉回归**　系统会话归一化时保留洛雪等独立来源的歌词标识与匹配时长，避免按系统进程名误查手选记录。
- **回归锚点**　LyricsFocusFollowupTests.Bug883_RecordingLookupsAndCacheAreScopedToTheSelectedTrack。

### BUG-884｜正常英文歌词被识别为无歌词占位行

- **触发与原因**　去空格后的短句可跨词命中英文标记。
- **处理**　英文标记只接受归一化整行相等，短句包含规则只对非英语标记使用。
- **回归锚点**　LyricsFocusFollowupTests.Bug884_EnglishMarkersMustFillTheWholeLine。

### BUG-885｜专注页捏合或滑动导航后工具栏偏出窗口

- **触发与原因**　常规缩放开关未覆盖触控板捏合和滑动导航。
- **处理**　初始化时复位浏览器比例，关闭捏合和滑动导航，并在根节点保留水平、垂直平移。
- **回归锚点**　LyricsFocusFollowupTests.Bug885_Bug886_Bug887_FocusBrowserAndResourceLifecycle。另有 tests/focus-resource-recovery.test.mjs。

### BUG-886｜专注页可意外拖入长文本或触发额外浏览器交互

- **触发与原因**　内嵌浏览器保留默认拖放、弹窗、下载等行为。
- **处理**　关闭拖放、宿主对象和浏览器自动填写，拦截新窗、框架跳转、下载、权限请求和外部协议，销毁时对称解绑。为本地脚本限定内容安全策略，限制预览输入长度并拒绝图片拖动。
- **回归锚点**　LyricsFocusFollowupTests.Bug885_Bug886_Bug887_FocusBrowserAndResourceLifecycle。另有 tests/focus-resource-recovery.test.mjs。

### BUG-887｜专注长时间运行持有贴纸、离屏表面和重复封面消息

- **触发与原因**　贴纸无淘汰，溶解与绘图表面销毁时未主动释放像素，歌词修正也会重发大图。
- **处理**　贴纸上限 32 张，隐藏时清空贴纸、歌词绘图表面和可恢复的封面引用，息屏释放宿主封面和歌词文档。每次丢弃离屏图都重置像素尺寸，仅在封面变化、换曲或完整恢复时重发图像。
- **回归锚点**　LyricsFocusFollowupTests.Bug885_Bug886_Bug887_FocusBrowserAndResourceLifecycle。另有 tests/focus-resource-recovery.test.mjs。

### BUG-888｜唱机纹理和媒体缩略图反复分配大缓冲区

- **触发与原因**　绘制 512 像素纹理直建 1 MiB 数组，已知大小的缩略图流从零扩容。
- **处理**　临时纹理由数组池借出，清零透明区域，在 finally 归还。按已验证的流长度预分配并保留实际读取的上限检查。
- **回归锚点**　LyricsFocusFollowupTests.Bug888_Bug889_PooledSleevesKeepTransparentPixelsAndDetachedDecoder。

### BUG-889｜头像、图标和登录码冻结后仍持有原始图片

- **触发与原因**　缓存解码后的图像仍可通过流引用原始字节，感谢页唱片也按原始尺寸解码。
- **处理**　头像、图标与登录码复用借用流，初始化后解除对原始字节的引用。感谢页 360 DIP 唱片按 192 DPI 的 720 像素解码。
- **回归锚点**　LyricsFocusFollowupTests.Bug888_Bug889_PooledSleevesKeepTransparentPixelsAndDetachedDecoder。

### BUG-890｜增强 LRC 内联时间戳直接显示在正文

- **触发与原因**　行级解码器未解析尖括号里的逐字时间戳。
- **处理**　行级解析后清除真实内联标记并还原音节，沿用文件偏移、词边界修复、过滤、翻译与时间窗处理。
- **回归锚点**　LyricsFocusFollowupTests.Bug890_EnhancedLrcCuesAndOffsets。

### BUG-891｜重叠音节、早入行和负时长导致逐字跳动

- **触发与原因**　反转非法起止值产生错误音节，重叠区只计算首个未完成音节，短前奏首行相对偏移可能被丢弃。
- **处理**　负时长 QRC 先归零再过滤，保留正文。较早行允许从零开始且能完整落入行窗的相对音节。两个擦亮路径按已经开始的音节分别计算贡献，非重叠胶囊仍走二分查找。
- **回归锚点**　LyricsFocusFollowupTests.Bug891_NegativeDurationsAndOverlappingSyllables。

### BUG-892｜会话名、系统提示和滚动文本切开组合字符

- **触发与原因**　按 UTF-16 下标截取且快速判断遗漏连接符后的 BMP 图符与韩文字母。
- **处理**　两处截断复用完整字素边界，扩展连接符与谚文字母检测。
- **回归锚点**　LyricsFocusFollowupTests.Bug892_SessionTruncationAndRotationRespectGraphemeBoundaries。

### BUG-893｜歌词候选忽略部分日韩现场、伴奏标记与排版等价关系

- **触发与原因**　发行版本识别和搜索标题标签使用不同词表，专辑冲突判定未统一繁简。
- **处理**　扩展日韩、英俄版本词，归一常用标点及部分字形。专辑冲突使用统一文本归一。版本后缀前的客串歌手在已有基线可识别，补入回归。
- **回归锚点**　LyricsFocusFollowupTests.Bug893_VersionMarkersAndPunctuation。

### BUG-894｜带拉丁重音和英日混合艺名的括号别名无法匹配

- **触发与原因**　脚本分类仅接受 ASCII 拉丁字母且未识别日语叠字符及英日混排。
- **处理**　补充拉丁扩展与叠字符分类，仅在歌手主名允许混排，不放宽曲名和发行版本限制。
- **回归锚点**　LyricsFocusFollowupTests.Bug894_ArtistScriptAliasesRemainSeparateFromVersions。

### BUG-895｜专注模式选取自定义背景时可能先分配超大解码表面

- **触发与原因**　压缩文件不超过 20 MiB 并不意味着解码开销也小。之前在调用 createImageBitmap 后才按 2560 像素缩放，16384 × 16384 像素的单张图仅 RGBA 像素就需要约 1 GiB。未在用户设备上诱发内存不足。
- **处理**　解码前读取 PNG、JPEG 和 WebP 头部尺寸，保留原有文件大小限制，额外拒绝零尺寸及超过 67,108,864 像素的原图。JPEG 可跳过较大的 EXIF 和 ICC 段，支持渐进式照片。保留解码后的缩放、回收和现有失败提示。
- **回归锚点**　tests/focus-interface.test.mjs 验证超大图未调用解码器，tests/focus-resource-recovery.test.mjs 验证含大段元数据的 JPEG、三种 WebP 及约 6300 万像素图的头部判断。测试不分配超大真实表面。

### BUG-900｜锁屏后仍在调度，恢复时重复回收或错过更新提示

- **触发与原因**　隐藏消息窗口需要单独[注册挂起与恢复通知](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registersuspendresumenotification)。同一轮睡眠可能先后收到息屏、锁定、挂起与恢复事件，原先多处计时器只考虑了其中一种信号。
- **SWM-413**　注册并释放原生挂起通知，锁屏及挂起停表，未锁定息屏保留低频补救。连续息屏、睡眠与开盖仍锁屏不重复深度回收。S0ix 真实硬件耗电待验。
- **SWM-414**　设置背景与更新卡停帧，自动检查停表。息屏期间返回的可用更新在唤醒后重新检查展示条件，不中断手动下载。
- **回归锚点**　MaintenanceBoundaryTests.Bug900_ExplicitSuspendRegistrationIsReleasedWithHiddenWindow、UpdatePackageRecoveryTests.Bug900_AutoUpdateTimersStopOnLockAndResumeWithGracePeriod、MemoryPrunePolicyTests.Bug900_LockedResumeAndLongScreenOffDoNotRetrim、PerformanceAndStabilityRemediationTests.Bug900_MissedDisplayMessageRequiresAnAwakeUnlockedSession。

### BUG-901｜重置展开卡片后主题和专注双语保留旧值

- **触发与原因**　配色和双语选项已经出现在编辑界面，重置和撤销缺少对应的分组。
- **SWM-415**　展开卡片重置新增配色与主题、专注双语两个可选分组。恢复个人默认与撤销覆盖，不改滚轮与时间校准。
- **回归锚点**　SettingsResetBoundaryTests.Bug901_PanelResetAndUndoIncludeThemeAndBilingualFocus、SurfaceEditHistoryTests.Bug901_ThemeSupportsResetAndUndoWhileVisibilityOnlySupportsUndo。

### BUG-902｜测试版升级排序、缓存复用和旧安装包回收不一致

- **触发与原因**　忽略预发布标识会把测试版当成同号正式版。按原始字符串复用已下载记录又会漏掉等价写法。安装程序运行时，立即清理可能因独占而失败。
- **SWM-395**　同数字版本正式版高于测试版，构建元数据不参与排序。拒绝含内部空白的脏版本，覆盖最低支持版本判断。
- **SWM-396**　复用、下载及启动安装前统一按版本等价比较，保留摘要与校验门禁。
- **SWM-397**　新下载统一受管文件名，旧包被占用时保留退役凭据供下次启动清理，成功替换记录后再回收旧包。文件锁与提交测试。
- **回归锚点**　MaintenanceBoundaryTests.Bug902_PrereleaseOrderingAndEquivalentVersions、UpdatePackageRecoveryTests.Bug902_PreviousPackageRetiresOnlyAfterReplacementOrUnlock。

### BUG-903｜强调色和字体切换后部分界面仍沿用旧值

- **触发与原因**　旧的全局布尔值和局部资源未读取实时设置，弹层按同一封面复用颜色时也会漏刷新。
- **SWM-407**　强调色读取实时偏好，展开卡、弹层与专注模式刷新细节色，同封面换色不替换底色。指定材质及高对比优先。
- **SWM-408**　默认保留原设置字体链，自选预设采用全局字体，设置、通知和菜单正文跟随字重。保留图标、等宽色值等用途。
- **回归锚点**　MaintenanceBoundaryTests.Bug903_AccentSelectionReflectsLivePreferenceAndExplicitMaterialsRemainSeparate、MaintenanceBoundaryTests.Bug903_PopupAccentChangeDoesNotRequireChangingAlbumOrReplaceItsSurface。

### BUG-904｜采集反复重建与正式版故障诊断缺失

- **触发与原因**　部分异常原先只写调试输出，设备持续不可用时采集线程又会频繁重试。诊断只记录操作、异常类型或状态码，不复制原始异常消息。
- **SWM-373**　更新、Spotify、音频与系统外壳关键错误按操作每分钟限记。连续采集失败退避到 60 秒，换设备清零。已验证报错信息去敏和时间序列，未人为破坏音频设备。
- **回归锚点**　MaintenanceBoundaryTests.Bug904_CaptureRestartsBackOffAndDiagnosticsExcludePayloads。

### BUG-905｜后台跳转缺少当前控件与录音核验，iTunes 退出时仍可进入激活路径

- **触发与原因**　窗口尺寸不能证明进度条仍是原来的控件。同名歌曲也可能存在多个录音版本。iTunes 曾经空闲不代表退出时仍可交互。
- **SWM-017**　只对仍有可响应主窗口的进程使用本地类厂，拒绝对话框、挂起和窗口更换。进程可能在最后检查之后退出，真实 iTunes 存库竞态待验。
- **SWM-244**　可见缓存只指导 UIA 查找顺序，原生时间行双时钟、总时长、滑块位置及尺寸重新取证。隐藏后禁用提示路径。原机同尺寸切页与托盘首拖待验。
- **SWM-247**　多分隔符歌名依赖已有曲目信息，缺艺人精确匹配标题。已知专辑或曲号冲突则拒绝。保留 BUG-581 规定的无佐证歧义保护。
- **回归锚点**　MaintenanceBoundaryTests.Bug905_TrayAndShutdownGuards、HistoricalBugRegressionTests.Bug568_OnlyDispatchMayUseTheLongFooterBudget。

### BUG-906｜检出凭据暴露范围与安装器探测

- **触发与原因**　GitHub 检出默认可保留凭据，打包脚本还依赖特定预装目录。备用安装使用 [WinGet 的 Inno Setup 6.6.1 清单](https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/j/JRSoftware/InnoSetup/6.6.1/JRSoftware.InnoSetup.installer.yaml)。
- **SWM-393**　构建和发布均禁用检出凭据落盘，发布令牌只在清单步骤传递，CNB 同步不接触 GitHub 写令牌。未执行线上写入。
- **SWM-394**　探测 Inno 6 与 7，缺失时只允许 WinGet 从固定源按固定版本安装一次，编译器缺失明确终止。未在 CI 触发自动安装。
- **回归锚点**　MaintenanceBoundaryTests.Bug906_RestrictedCheckoutAndFiniteCompilerDiscovery。

### BUG-907｜手机安全区、内置浏览器下载及旧版 WebKit 兼容

- **触发与原因**　内置浏览器可能阻止安装包下载，旧引擎缺少部分 Canvas 和 CSS 接口，横屏和底部手势区域还会与控件重叠。
- **SWM-384**　指定 CSS 编译目标，产物核对 WebKit 前缀与不支持混色时的重点控件回退。
- **SWM-385**　Windows 内置浏览器优先复制页面，手机与内置浏览器显示单包复制入口，普通桌面仍可下载。微信和小红书真实客户端待验。
- **SWM-386**　导航、底栏及正文边距纳入安全区域，复核编译产物，刘海屏真机待验。
- **SWM-387**　五处绘制复用圆角降级路径，移除 instant 参数，JS 编译到 ES2020。旧系统浏览器待验证。
- **回归锚点**　MaintenanceBoundaryTests.Bug907_EmbeddedBrowsersOfferLinksAndOldEnginesCanRender。

### BUG-908｜iTunes 查询已经超时或切换来源，后台仍可能发起激活

- **触发与原因**　SWM-017。经典播放器仅提供本地类厂时，查询运行对象耗时可能跨过息屏、换源或命令超时。原先只在连接前和回调内判断请求，来不及阻止连接中途的激活。模拟阻塞后还发现一次等待者已返回、后台仍获准激活的情况。仅看高精度计时不能保证等待者仍在等待。
- **处理**　将同一个请求有效性检查传到连接层。进入类厂回退前和核验原窗口后均判断请求是否过期，超时返回前用可跨线程读取的标识使请求失效。命令同时要求来源与录音仍匹配。保留优先读取运行对象以及工作线程真正退出后才释放通道的约束。
- **回归锚点**　ITunesMediaProviderTests.Bug908_ActivationRequiresTheSameWindowAndALiveRequestAtDispatch、Bug908_ChangingSourceDuringDiscoveryRetiresActivation、DisplayOffRetiresPendingReadAndResumesOnWake、BlockedAutomationTimesOutWithoutQueuingWorkersOrSendingLateClicks。首次模拟发现 1 次过期激活尝试，补强后四个场景连续十轮全部通过。未启动经典 iTunes。最后一次窗口检查和系统激活之间仍有进程退出的时间差。

### BUG-909｜卸载后可能遗留带制表符或额外参数的本安装启动项

- **触发与原因**　SWM-322。客户端按可执行文件路径及参数边界判断启动项，安装器仅匹配四条固定字符串。路径正确但带制表符或其他参数的登记可能遗留在当前账号及已加载的其他账号。
- **处理**　按完整带引号路径或不含空白的裸路径匹配，可执行文件后只认结尾、空格或制表符。保留旧版精确命令。删除前再次读取原值，若其他副本已改写就保留。仍只查看已加载的用户配置，不离线挂载注册表。
- **回归锚点**　InstallerPrerequisiteTests.Bug909_UninstallMatchesAnExecutableBoundaryAndRechecksTheLoadedEntry、StartupRegistrationAuditTests.Bug835_ChangedOwnerAndMalformedCommandsDoNotGrantOwnership。提取实际 Inno 函数在隔离进程验证 28 组输入，含大小写、空格、引号、制表符、路径前缀、不同盘符、其他程序与旧命令。正式安装脚本通过编译，未执行跨账号提权安装或卸载。

### BUG-925｜待机连接卡选定播放器后可能打开另一款软件

- **触发与原因**　FEAT-033。更换教程没有改变启动目标，快捷列表只有一项时会直接打开它。列表超过显示上限时，目标也可能被截掉。
- **处理**　先在完整列表按选中的播放器标识、应用标识或可执行文件名精确筛选。未配置时按该播放器查询本地安装登记，只使用存在的对应程序文件。唯一匹配才提供直开，歧义时保留选择菜单。切换教程后忽略过期结果。网页教程走原有入口。
- **回归锚点**　ConnectionLaunchTests.Bug925 三例覆盖无关默认项、菜单上限、标识及路径。只读探测找到三款播放器，未实际启动它们。

### BUG-926｜Spotify Connect 闲置时播控失效与同名录音误复用

- **触发与原因**　GitHub #39。桌面客户端正在播放时 Connect 仍可能报告没有活跃设备。等待远端确认也会延迟本机切歌。只用曲名和歌手匹配缓存会误认不同时长的同名录音。
- **处理**　结合 PR #37、#44 的复测线索，限制本地通道使用条件。核对唯一会话、控件能力、录音和连接，最近匹配本机的证据最多沿用 5 秒。无设备应答时需另有本地音频与播放状态证据，已知远程设备不能走这条分支。不对同一次请求重复下发。收到切歌应答后仅在原会话、原录音仍显示时有限次刷新元数据。已知时长相差超过两秒的缓存分开。
- **回归锚点**　SpotifyTransportTests.Bug926 三例覆盖无设备、远程、选择变化、连接与曲目变化、同名不同时长和请求次数。使用模拟应答，未验证真实 Spotify 账号。

### BUG-927｜Spotify 远程切歌等待封面时，歌词先换成了下一首

- 关联 GitHub #45，补充 BUG-757，本地候选。触及 TaskBarMediaControl.xaml.cs、TaskBarMediaControl.Lyrics.cs、FixedWidthLyricLayoutTests.cs。
- 复现。离屏任务栏显示 A 歌已有封面和歌词，播放中的 B 歌歌词先到、封面为空。原代码仅跳过一次直接换行，同轮进度回调仍把 A 歌歌词换成 B 歌。手动播控及布局回调也可触发。
- 处理。等待原有 450 毫秒封面期间保留标题和歌词，逐字高亮与滚动沿用上一帧时间。按键和进度跟随新歌。图到后沿用原换图动效，超时使用新歌文字与默认唱片。
- 回归。FixedWidthLyricLayoutTests.Bug927 两例修前失败、修后通过。192 DPI 离屏查看等待、补图及超时，首帧保留原有封面过渡，390 毫秒后新封面和文字均到位。未连接远端 Spotify 设备。

### BUG-928｜浏览器切歌后未再通知时，迟到的封面可能一直停在浏览器图标

- 关联 GitHub #47 和 DBG-043，补充 BUG-725，本地候选。触及 MediaSessionService.cs、ArtworkRecoveryTests.cs。
- 线索。报告中读取到同一首歌的 256 像素图标约 1.14 秒后变为 150 像素真图。BUG-725 已接受二次通知，但没有该通知时仅靠时间轴不会再次读取。原机是否丢通知尚未确认。
- 处理。选中浏览器会话或换歌后复用一次性计时器，1.6 秒后核对当前曲目。连切合并，读取冲突沿用一次延后，时间轴与重复封面不续期。沿用退出、息屏、选中会话、读取代次、目录连接和空图检查，标题、歌手、专辑不符时不覆盖。Apple Music 与网易云原有 1.2 秒不变。
- 回归。ArtworkRecoveryTests.Bug928 覆盖 Chrome、Edge、Firefox 的换歌、重复、会话与错配条件及 WinRT 内存流大图标换小封面，未运行用户 Chrome + Navidrome 实机。无后续通知且真实封面在复核之后才到时仍可能保留图标。

验收目录为 %LOCALAPPDATA%\Melos\验收记录\2026-12-26-P1日用\art。Release 专项 ArtworkRecoveryTests、FixedWidthLyricLayoutTests、MediaRecovery416Tests、NativeSnapshotReadsTests 共 81 项通过。另有独立 192 DPI 离屏两例与首尾帧。未改动安装、线上、实际媒体或主仓。

### BUG-929｜启动时隐藏的托盘宿主和恢复的桌面卡可能申请前台焦点

- **触发与原因**　宿主先 Show，再在 Loaded 收起。恢复上次打开的桌面卡也会经过默认激活路径，且创建窗口句柄时会重算交互属性。
- **处理**　托盘宿主首次显示禁用激活。桌面卡在启动恢复及创建句柄期间保持不激活，显示完成后恢复原有交互策略。用户主动打开、穿透和副屏自动卡沿用各自逻辑。
- **回归锚点**　PassiveWindowDpiTests.Bug929_StartupNeverActivatesTheTrayHostOrRestoredDesktopCard。覆盖启动入口和首次显示顺序。未在用户游戏内诱发旧版焦点切换。

### BUG-930｜酷狗切歌只给标题时，窗口能看到歌手但取词请求缺少歌手

- **触发与原因**　系统媒体记录有歌名、无歌手，窗口却使用「歌手 - 歌名」格式。严格匹配把该窗口排除，歌词检索也可能直接跳过。
- **处理**　只在唯一系统会话、单一曲目窗口、前后歌名含版本及歌手一致、底栏时间可信且没有进度或时长冲突时补齐歌词查询。保留原来的播放、跳转和收藏身份。
- **回归锚点**　MediaSnapshotBuilderLyricsTests.Bug930 覆盖同名现场版、多窗、错版和旧时钟。未读取反馈者的原机媒体属性。

### BUG-931｜酷狗报告可以拖动但没有有效播放时间时，歌词停在开头

- **触发与原因**　可跳转与时钟有效是两个条件。Windows 的空时间戳会归零，旧逻辑在播放器支持跳转时仍忽略底栏的有效进度。
- **处理**　播放中、系统零位无时间、同曲最新底栏读数与已知时长相符时，沿用系统时长并补全进度。真正归零时撤销之前的读数。
- **回归锚点**　KugouTimelineRecoveryTests.Bug931。修前可复现两处失败，补充真实零位、旧结果、时长冲突及末端舍入回归。

### BUG-932｜酷狗换曲后第一次空结果会挡住随后可用的歌词

- **触发与原因**　有完整署名的换曲请求在首次查空时直接进入空缓存。即使短时故障已恢复，胶囊也会较久只显示歌名。
- **处理**　在仍有歌词视图、同一首歌且尚无任何可显示结果时，三秒后只重试一次。切歌会取消旧任务，失败仍遵守缓存，不循环请求。
- **回归锚点**　MediaSnapshotBuilderLyricsTests.Bug932_KugouMissRetriesOnceAndCancelsThePreviousRecording。模拟旧录音和新录音连续查空，仅新录音重试命中。

### BUG-933｜Windows 检出后，下载安全回归测试在执行断言前报错

- **触发与原因**　BUG-824 用 LF 匹配首行导入。Windows 检出 CRLF 时导入语句残留，构造测试函数时报语法错误，阻断构建与发布。
- **处理**　同时匹配 CRLF 与 LF。两种换行都运行真实下载实现，校验写入溢出、最后可用线路重试和完整结果。未改下载逻辑。
- **回归锚点**　tests/cnb-release.test.mjs 的 BUG-824 两种换行用例。修复前 LF 通过、CRLF 失败。

### BUG-934｜酷狗用播放器名称代替歌手时没有尝试补全取词信息

- **触发与原因**　歌手字段为「酷狗音乐」或「酷狗概念版」时，在元数据清洗前就错过了空歌手补全。原机截图也可能来自界面回退，尚未读取真实字段。
- **处理**　仅把去除前后空白后的完整应用名视为占位。仍要求唯一会话、匹配标题与底栏时钟，不把推断的歌手写入播放控制身份。
- **回归锚点**　MediaSnapshotBuilderLyricsTests.Bug934，两种占位名修前失败，保留真实艺名与控制边界。

### BUG-935｜CI 确定性构建后专注回归用例无法定位源码和图片

- **触发与原因**　持续集成把编译期源路径映射为 /_/，CallerFilePath 不再对应实际检出目录。
- **处理**　从测试输出目录逐层寻找应用项目文件，再读取同一检出树里的源码与封面。文件缺失仍会失败。
- **回归锚点**　LyricsFocusFollowupTests 的 BUG-885 至 BUG-889，使用 ContinuousIntegrationBuild 验证。

### BUG-936｜酷狗全屏歌词页和托盘模式缺少底栏进度

- **触发与原因**　只按进度滑块定位底栏，漏掉独立的全屏播放时钟。退到托盘后还会失去同曲已校准的时间和歌手，或仅收到已播时间。
- **处理**　只读取带播控和唯一时间的面板，遇到空滑块继续找，遇到冲突拒绝。核对唯一会话、进程、窗口、曲名和歌手，以原始时钟推进，用独立时间记录最近一次同曲确认。切歌、有效回零或超过曲长不继承。后台读取有时限，超时由原调用保留独占权。无可靠时钟时不猜进度。
- **回归锚点**　KugouFooterScanTests、KugouTimelineRecoveryTests、KugouClockContentionTests 和 MediaSnapshotBuilderLyricsTests 的 Bug936，含托盘超过 15 秒、无总时长、切歌和忙态。

### BUG-937｜汽水音乐长暂停后恢复，系统播控可能与窗口探测重叠

- **触发与原因**　系统操作未与底栏和收藏共享互斥，暂停后开卡可触发红心重读。恢复命令及迟到探测完成后会在 100 毫秒内重扫窗口。第三方播放器无响应的内部原因尚未确认。
- **处理**　汽水系统会话查找、命令和回读在后台串行，单次操作共用新会话管理器，限时退出等待。原操作实际结束前不释放许可。暂停期间跳过悬停重读，访问窗口前限时探活，检查取消。恢复播放留出一次常规轮询间隔，超时后的读取保留退避。
- **回归锚点**　SodaMusicContentionTests.Bug937、Bug675，FavoriteSelectionBoundaryTests.Bug937，QQMusicFooterReaderTests.Bug526 的无响应测试窗口。覆盖迟到调用、跨来源、暂停悬停、线程切换、超时和恢复。

### BUG-938｜商店版 Apple Music 有音频和时长但无时间戳，或暂时缺少歌名

- **触发与原因**　只有时长、没有时间戳的原生会话无法使用音频佐证。系统初次连接以后出现空歌名时，频繁的时间轴通知可能延后补读。
- **处理**　仅对确切的商店应用身份、系统报告播放且有对应音频的会话放行。通过现有定时器限次重读空标题。诊断仅在主程序运行时计入辅助进程音频，保留来源筛选，不生成虚假曲目。
- **回归锚点**　MediaSourceCompatibilityTests.Bug938 和 MediaSourceSelectionTests.Bug938，覆盖时间戳缺失与过期、播放与暂停、音频归属及重读次数。

### BUG-939｜同一首现场录音仅因专辑名多写通用现场后缀而匹配失败

- **触发与原因**　两边的曲名都带现场标记，专辑仅一边带通用现场标记，原版本检查仍然拒绝。
- **处理**　双侧曲名均明确标注现场、专辑主体一致、分级一致、演唱人员一致且时长差小于 1.5 秒时，最多按均衡匹配。保留场次、年份、伴奏和不同专辑的限制。
- **回归锚点**　LyricsRecordingSearchTests.Bug939，两个正例修复前均返回 NoMatch。另测版本冲突、歌手不同、时长缺失和阈值。

### BUG-940｜Windows 媒体会话长挂后积累订阅和并发枚举失败（SWM-762）

- **触发与原因**　第三方管理器在关闭、同源重连、并发刷新时可能遗留指向旧 WinRT 会话的事件或读写同一可变字典。
- **处理**　用 WinRT 原生目录取代 WindowsMediaController。一个连接只创建一个管理器，后台串行合并扫描，原子发布快照，按系统焦点选同名来源。逐个解绑订阅，单项失败继续其余清理，回调通过弱引用转交，停用后丢弃旧信号。
- **回归锚点**　NativeSessionDirectoryTests 覆盖并发、退订异常和同名候选。本机只读 SMTC 连续连接/释放 30 次，每轮 50 次并发刷新，1 个真实会话，重复开启/关闭通知 0，回收后存活目录 0/30。未在多个播放器持续长挂或不同系统版本做耐久测试。

### BUG-941｜空标题 SMTC 压制后台播放器、自动网页回读倒卷（SWM-431、629）

- **触发与原因**　原生会话只要存在就压制独立播放器，且自动跟随网页漏用手动选源已有的时钟防倒卷。
- **处理**　同一来源须唯一、对应当前控制对象、取得非占位曲名后才能停后台检测。自动网页和手动选源共享同曲目、同播放状态、时间戳新旧判断，保留较新回读。
- **回归锚点**　NativeSessionDirectoryTests 覆盖单/多会话、空白和加载占位。连同媒体选择与兼容回归 316 项通过，未实际操作酷狗/iTunes 后台切歌与浏览器播放。

### BUG-942｜SMTC 长暂停回读卡住界面、单个无响应播放器拖住后续播控（SWM-520、521）

- **触发与原因**　SMTC 发现与状态轮询回到 WPF 线程、重复请求管理器，酷狗/酷我/波点的外部调用可能超出全局播控队列的可接受等待时间。
- **处理**　通用 SMTC 与网易云系统分支改为后台发现、单管理器写入和回读，恢复播放给足 2.5 秒观察时间，命令链有界等待。酷狗/酷我/波点增加窗口探活和独立的 3 秒调用期限。超时停止等待、取消未发出的操作，仍在原生调用中的同源操作实际退出后才再开放。不能保证中断已经发送的 Windows 原生调用。
- **回归锚点**　NativeSessionDirectoryTests、NativeMediaTransportTests、NetEaseTransportTests、MediaCommandSourceTests 与相关播放器 600 项专项通过。挂起和跨源验证用控制任务模拟，未操控用户的真实播放器。

### BUG-943｜QQ、网易云、酷狗的模式读取阻断其他播放器（SWM-522）

- **触发与原因**　各播放器共享一个无期限的访问锁，单个窗口的辅助功能调用若卡住，可能同时阻断 Spotify 刷新与其他模式按钮。
- **处理**　按播放器隔离模式访问，轮询遇忙跳过，用户操作限时排队。QQ、网易云、酷狗探活后再访问辅助功能，延迟结果提交前校验当前来源和有效期。
- **回归锚点**　NativeSessionDirectoryTests 覆盖超时、切换客户端、过期操作不得补发，MediaCommandSourceTests 保留同源顺序及切源失效规则。未在真实挂起客户端上做故障注入。

### BUG-944｜空闲跟随网页误接过期、静音或视频标签（SWM-763）

- **触发与原因**　浏览器多个标签共享音频进程，播放状态可能停留在旧页。按进程有声直接接管，可能用旧标题查歌词。
- **处理**　自动跟随要求近期播放时间线和未静音、音量非零的活动音频，排除视频、图片、未知扩展及短视频壳。仅自动跟随期间每两秒复核，息屏停表。无效的旧音乐声明不再抢回网页。保留手动选择和默认关闭。
- **回归锚点**　BrowserSelectionRegressionTests.Bug944、原选源与音频探针专项。WASAPI 仍只提供进程级证据，多个同浏览器标签同时报新鲜在播时无法证明具体哪一页发声。

### BUG-945｜同浏览器多个标签遮住实际在播的音乐（SWM-765）

- **触发与原因**　检查前四个媒体标签并逐个等两秒，暂停页可挤掉后面的在播页。
- **处理**　优先处理在播页，再用暂停页补齐四个候选。并行数最多四个，所有读取共用两秒预算，关闭及超时保留其他成功结果。Ego 发现要求唯一在播候选。
- **回归锚点**　BrowserSelectionRegressionTests.Bug945 覆盖第五标签、暂停兄弟页、并发、超时及取消。

### BUG-946｜便携播放器被误拦、诊断跨登录会话与播放器缺项（SWM-753/754）

- **触发与原因**　Windows 可能用完整路径上报可执行文件。诊断扫描还会看到别的桌面用户的进程。
- **处理**　按完整路径取文件名比对，不改变播控原始标识。诊断仅枚举本次 Windows 会话的进程，补 MyPlayerGO 和 AIMP2 至 AIMP5、AIMP64。
- **回归锚点**　BrowserSelectionRegressionTests.Bug946 覆盖路径、网址、近似名、桌面诊断和在播去重。未切换真实 RDP 会话。

### BUG-947｜浏览器权限随配置文件变化失效，专用网页和桌面播放器缺少诊断（SWM-764）

- **触发与原因**　同浏览器变更配置文件会换来源标识。四款桌面应用缺进程名，专用音乐网页只有浏览器进程。
- **处理**　识别已知浏览器家族，隔离不同浏览器、未知扩展及音乐 PWA。补齐 TIDAL、Qobuz、Deezer、Cider，显式网页宿主参与音频诊断。视频及即时通讯壳不自动接管。
- **回归锚点**　BrowserSelectionRegressionTests.Bug947，连同 BUG-944 至 946 的相关专项 Release 182 项通过。模拟验证，未控制真实浏览器及播放器。

### BUG-948｜不支持采音时专注模式持续往返音频请求（SWM-769）

- **触发与原因**　不支持采音时专注模式持续往返音频请求。
- **处理**　WPF 在下发状态时检查当前来源是否支持伴随采音，切换到不支持的来源时停止泵，忽略在途请求。JS 取消等待，不再逐帧请求空包。支持的客户端沿用现有采样。
- **回归锚点**　回归在 FocusHandshakeAndWin10CardTests 与 focus-gold-music.test.mjs。WebView2 125% 隐藏宿主用不支持采音的播放态切换场景，未收到新的 focusPulse。

### BUG-949｜画廊和海景缓存跨版残留（SWM-761）

- **触发与原因**　画廊和海景缓存跨版残留。
- **处理**　三处缩略图引用和海景视频、封面统一使用 20261227-focus，与宿主页和动态资源同步。
- **回归锚点**　扩展 Bug818 覆盖多入口。

### BUG-950｜定格后控件继续刷新、隐藏时画布未释放（SWM-766）

- **触发与原因**　定格后控件继续刷新、隐藏时画布未释放。
- **处理**　鼠标触发定格时允许退出悬停态，停止进度时钟和预绘。隐藏和退出页面释放快照与文字，返回前台才恢复舞台。对话框可聚焦，连写文字沿用自然字距。
- **回归锚点**　回归在 focus-photo.test.mjs。WebView2 隐藏宿主实际打开和退出定格，画面和文字均按预期切换。

### BUG-951｜自定义背景重开闪海景与隐藏后位图残留（SWM-767）

- **触发与原因**　自定义背景重开闪海景与隐藏后位图残留。
- **处理**　恢复个人背景前先保留暗底，图片缺失清理旧选择。隐藏时释放解码图、撤销 Blob URL、废弃在途结果。允许无 MIME 的合法图片，仍核验文件签名、尺寸和解码。减弱动效下手动选景可持久化。
- **回归锚点**　回归在 focus-interface.test.mjs。WebView2 载入合成 PNG 并重载，恢复 personal 时无海景请求。

### BUG-952｜长音擦除字后光效（SWM-768）

- **触发与原因**　长音擦除字后光效。
- **处理**　语义光效叠加长音时，专用行宽画布承接字形和擦除，合成回原背景。普通播放沿用原通道，清理时释放复用画布。
- **回归锚点**　回归在 focus-resource-recovery.test.mjs，覆盖长音内外及无光效。未逐种目视所有光效。

### BUG-953｜跳转确认后时间读数不再前进（SWM-722）

- **触发与原因**　跳转确认后时间读数不再前进。
- **处理**　确认成功和失败都恢复进度时钟，长曲时间按时分秒显示。回归在 focus-resource-recovery.test.mjs。
- **回归锚点**　这一组通过 Node 专项 98 项和 Release Focus 148 项。WebView2 离屏验证使用合成文本和本地图片，未操作用户播放器。

### BUG-954｜歌词辅助库间接引用未能核准分发依据的转换组件

- **触发与原因**　原依赖链带入无法确认授权的二进制文件。
- **处理**　以独立编写的 Windows NLS 适配项目满足现有双向调用。构建检查引用来自本地项目，发行包随附歌词辅助库 Apache 2.0 文本。
- **回归锚点**　ChineseConversionTests.Bug954、DeliveryBoundaryTests 和两种发布输出的依赖清单。

### BUG-955｜局部设置缺省值、灵动岛重置及显示器停靠状态不一致（SWM-417、418、419、757）

- **触发与原因**　部分设置节遗漏补全，重置及界面通知没有包含新增的布局字段。
- **处理**　补齐字段范围，保留旧主题和透明度约定，识别占锁期间的显式归位。
- **回归锚点**　SettingsPersistenceServiceTests.Bug955 与原有外观兼容测试。

### BUG-956｜息屏时仍唤醒界面、早期开窗错过回收和退出时重复剪枝（SWM-421、423、696）

- **触发与原因**　窗口构造早于协调器，诊断时钟另订阅电源事件，关闭先于 Dispatcher 停止。
- **处理**　提前接入协调器，复用一次活跃期的探针，息屏和锁定停表，退出前拒绝新剪枝。
- **回归锚点**　R3LifecycleTests.Bug956 模拟挂起、重启心跳、旧回执与退出。

### BUG-957｜扫码结束后加载动画继续运行（SWM-444）

- **触发与原因**　隐藏加载环时未关闭不确定进度。
- **处理**　仅在加载阶段激活动画，卸载对话框和取消时关闭。
- **回归锚点**　MusicQrDialogTests.Bug957。

### BUG-958｜残缺色值可能引起材质转换异常（SWM-620）

- **触发与原因**　数字解析允许空格，颜色转换器却不接受。
- **处理**　规范化后要求六个 ASCII 十六进制字符。
- **回归锚点**　R3LifecycleTests.Bug958。

### BUG-959｜设置隔离标记与实际路径不一致（SWM-424）

- **触发与原因**　接受相对路径或设备名称，单例入口未核对实际回退目录。
- **处理**　使用相同的本机绝对目录解析结果。
- **回归锚点**　R3LifecycleTests.Bug959。

### BUG-960｜胶囊下句预览错位和着色越界（SWM-685）

- **触发与原因**　胶囊下句预览错位和着色越界。
- **处理**　主行修剪空白或选择语言后，胶囊与卡片共用实际呈现文本建立计时槽。滚动进度、预览字号与着色边界使用同一主行长度。WPF 着色调用再校验范围。
- **回归锚点**　CapsuleLyricCuesTests.Bug960 用多种前后空格和短预览做 STA 字形排版，覆盖过期坐标。

### BUG-961｜贴角模式在临界宽度反复切换（SWM-580）

- **触发与原因**　贴角模式在临界宽度反复切换。
- **处理**　选槽和定位统一按目标厚度测算封面与左侧留白，移除当前表面厚度对下一轮决策的影响。无封面不加额外占位。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug961 在 3 组 DPI、3 种任务栏高度扫描临界槽宽。

### BUG-962｜自动停靠悬停或切换长句时跨槽跳跃（SWM-581）

- **触发与原因**　自动停靠悬停或切换长句时跨槽跳跃。
- **处理**　仅连接状态下水平自动停靠且跟随内容时，用稳定阅读宽度与控件下限选槽。实际歌词和悬停扩宽仍按所选空位展开，保留手动停靠和拖动逻辑。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug962 覆盖双侧空位与 328、351、800 DIP 连续变化。

### BUG-963｜自动隐藏任务栏收走独立菜单（SWM-778）

- **触发与原因**　自动隐藏任务栏收走独立菜单。
- **处理**　任务栏滑动时暂停原胶囊输入和绘制，让独立菜单自行处理点外、Esc 与窗口销毁。关闭程序等清理路径不变。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug963 锚定生命周期，未在实体自动隐藏任务栏上操作。

### BUG-964｜负坐标副屏弹卡跨过全屏分界（SWM-566）

- **触发与原因**　负坐标副屏弹卡跨过全屏分界。
- **处理**　常驻、自动弹卡、恢复可见位置按目标屏 DPI 一次设置物理原点与尺寸。自动弹卡 DPI 变化后重新定位，按设备标识核对工作区。
- **回归锚点**　DesktopCardPlacementPolicyTests.Bug964 模拟右 225% 左 100% 与多种宽度。

### BUG-965｜缩放舞台和唱机放大跨屏尺寸及焦点异常（SWM-567）

- **触发与原因**　缩放舞台和唱机放大跨屏尺寸及焦点异常。
- **处理**　窗口隐藏时先装好非激活保护再定位，显示后核对物理矩形。WPF 跨屏同步改写建议矩形时限次纠正。同屏专注全屏时关闭唱机放大层。
- **回归锚点**　PassiveWindowDpiTests.Bug965 真实隐藏 HWND 检查目标尺寸与隐藏状态。此组 Release 专项 170 项通过，缺少实际右高左低双屏与全屏游戏焦点验收。

### BUG-966｜在设置文件被占用时拖动某一屏导致其他屏幕记录丢失（SWM-503）

- **触发与原因**　恢复时直接覆盖整个列表，重置也漏复制默认列表。
- **处理**　按设备名合并本次修改与旧记录，显式重置时使用默认停靠列表。
- **回归锚点**　SettingsPersistenceServiceTests.Bug966。

### BUG-967｜用户默认配置重复键导致错误分类（SWM-502）

- **触发与原因**　嵌套节点延迟加载时抛出的参数异常绕过损坏检测。
- **处理**　拒绝重复属性，将冲突键归入 JSON 损坏处理，保留原件。
- **回归锚点**　SettingsPersistenceServiceTests.Bug967。

### BUG-968｜日志字段含换行与凭据，写盘失败反复重试（SWM-448、601、800）

- **触发与原因**　外部字段进入记录头，日期格式受区域影响，阻塞式刷新占有生命周期锁。
- **处理**　规整外部文本、过滤常见凭据和个人目录、固定日期格式、限制自动重试，刷新等待移出生产者锁。
- **回归锚点**　R3LifecycleTests.Bug968、AppLogServiceFlushCadenceTests。未模拟真实磁盘满及所有区域格式。

### BUG-969｜系统时钟回拨后错误占据当前播放源（SWM-420）

- **触发与原因**　大幅未来时间戳一直算作新鲜，等待时长为负。
- **处理**　检测回拨并使过期的恢复、选择和播控等待失效，保留两秒时钟容差。
- **回归锚点**　MediaPlaybackClaimPolicyTests.Bug969。

### BUG-970｜Spotify Connect 空响应时错过在途的本机音频结果（SWM-463）

- **触发与原因**　Connect 回 204 时，较高优先级的播控可能先于后台音频结果抵达。
- **处理**　复用现有扫描，异步等候至多 600 毫秒，必须仍是原会话且本机 Spotify 活动、未静音、音量大于零。到时无证据就放弃。
- **回归锚点**　Bug970 在真实 Dispatcher 上模拟慢扫描，覆盖超时、共用在途任务和命中缓存。

### BUG-971｜Spotify 本地文件、播客与 Connect 限流期间的 Windows 播控（SWM-507）

- **触发与原因**　只能识别曲库歌曲的检查也阻止了本机 Windows 处理合法播控。
- **处理**　已绑定本机的活跃设备、项目类型和标题等相符才允许播客和本地文件转交 Windows。限流、离线和 204 跳转需当前本机音频证据。继续拦截已知远程设备、广告、禁用动作与过期选择，不在发送后重试不明结果。
- **回归锚点**　Bug971 覆盖非空快照、限流内不重连、断网、播放项变化、远程设备及禁止操作。未使用真实 Connect 账号。

### BUG-972｜QQ 音乐短暂失联后已恢复仍需等退避（SWM-462）

- **触发与原因**　连续读取失败延长重试至 30 秒，会话切换和用户命令无法提前恢复。
- **处理**　切会话、切歌、播控、已确认跳转和原生播放事件清除退避。事件之前发起的读取若迟到失败，不能再锁住新会话。
- **回归锚点**　Bug972 以模拟时钟和迟到失败核对重试窗口。

### BUG-973｜洛雪未开本地接口时反复尝试读取红心（SWM-755）

- **触发与原因**　面板轮询和悬停均可发请求，客户端未运行或接口未开启也持续尝试。
- **处理**　复用洛雪进程检查，失败后退避十秒，单次请求上限 900 毫秒。写入串行，读不排队，保留曲名、歌手、时长和写后读回检查，忽略英文大小写。
- **回归锚点**　Bug973 模拟进程缺失、端口未开、冷却恢复以及重复写入。

### BUG-974｜Spotify 短暂失败锁住五秒负缓存（SWM-707）

- **触发与原因**　发请求前预写空结果并清除本机播放证明。
- **处理**　只缓存成功匹配的曲目。临时请求失败不刷新也不抹掉旧证明，收到空设备或新设备回复时及时撤销。
- **回归锚点**　Bug974 覆盖 204 后立刻恢复、503 不破坏有效缓存、手机接管撤销本机证明。

### BUG-975｜Spotify 登录回调预连接阻塞与凭据文件读写范围（SWM-642）

- **触发与原因**　浏览器预连接会占住唯一回调读者，凭据文件没有大小和重解析路径检查。
- **处理**　最多四条并发回调读取，完成后取消并等待读者退出。增量查找请求头结尾、定时比较登录状态。拒绝重解析路径和超过 64 KiB 的凭据。
- **回归锚点**　Bug975 仅在本地回环上模拟预连接及重定向，检查超限文件拒读和拒写保留原件。

### BUG-976｜同步歌词无单曲键时播放器校准丢失（SWM-688）

- **触发与原因**　歌词未提供单曲键时即使已配置播放器延迟也统一取零。洛雪逐行回退和完整歌词均缺少校准键。
- **处理**　非空同步歌词均解析播放器默认偏移。洛雪同一录音的实时行与完整歌词使用相同键，避免把歌名等明文存进偏移设置。
- **回归锚点**　Bug976 检查无键时的播放器基准、不同专辑隔离及单曲增量。BUG-970 至 976 合计相关 Release 专项 231 项通过。洛雪仅提供单行实时内容时，播放器尚未发来的歌词不能提前显示。

### BUG-977｜播放器进程权限查询失败仍放行桌面控制（SWM-429）

- **触发与原因**　可查询进程路径不代表可读其令牌。此前遇到令牌查询失败时仍会继续执行桌面播控。
- **处理**　补齐 Win32 错误保存，进程无法打开、任一方令牌状态无法验证或播放器权限高于 Melos 时拒绝该操作，并限频记录原因。正常同级控制继续可用。
- **回归锚点**　NativeSessionDirectoryTests.Bug977 覆盖权限矩阵和本进程实际令牌查询。未用提权播放器实测。

### BUG-978｜QQ 音乐及网易云在途云端收藏随切歌取消（SWM-430）

- **触发与原因**　歌曲切换会取消识别与原曲目对账，云端写收藏和续期错误复用了相同的令牌。
- **处理**　绑定已解析歌曲编号的云端写入独立于曲目生命周期，账号凭据重置或服务关闭时取消。桌面客户端操作、确认框及写后读仍随切歌失效，旧曲响应不得更新新曲 UI。
- **回归锚点**　FavoriteSelectionBoundaryTests.Bug978 验证切歌、凭据重置、关闭三处边界。未登录或改动真实云端收藏。

### BUG-979｜播放器发现依赖过高的进程查询权限（SWM-432）

- **触发与原因**　多个播放器在有限权限查询之前先访问 HasExited、StartTime 或 MainModule，某些配置下可能提前失败。
- **处理**　统一用受限查询读取进程路径、创建时间和存活状态，保留原有身份、窗口归属和版本校验。QQ 和网易云启动辅助命令前重验进程，iTunes 发现多个同会话实例不再抛出异常。
- **回归锚点**　NativeSessionDirectoryTests.Bug979 对比本进程实际创建时间与路径。覆盖 MusicPlayer2、QQ、汽水、Apple Music、网易云、iTunes、激活与快捷启动代码，未逐台验证管理员态和登录切换场景。

### BUG-980｜汽水恢复播放后红心采样抢占客户端（SWM-519）

- **触发与原因**　既有 BUG-937 已处理窗口探活、共享互斥、暂停悬停、超时重试间隔。解锁后，排队的红心采样仍可能立即要求刚恢复的 Chromium 重绘。
- **处理**　系统和独立播控结束后给渲染器 500 毫秒恢复时间，被动红心读取在锁外等待，进锁再次核对，显式收藏仍保留确认流程。可访问性角色、名称与子节点访问补取消检查，写入前验证权限。仍以原生调用真正退出为重新开放的条件，避免后台释放 COM 时与新命令重叠。
- **回归锚点**　SodaMusicContentionTests.Bug980 验证系统播控释放许可和被动读取间隔，既有挂起、切源、息屏和超时回归一同验证。未在真实汽水长暂停客户端实测，无法保证终止进程外已发出的同步调用。

### BUG-981｜多个受保护 Shell 窗口导致任务栏胶囊无法复位（SWM-441）

- **触发与原因**　多个受保护 Shell 窗口导致任务栏胶囊无法复位。
- **处理**　前邻窗口拒绝调序时逐个检查最多六个邻窗。只越过明确不遮挡任务栏的窗口，遇真实遮挡、跨层级、循环、绑定变化就停止。已置顶胶囊也能恢复同层顺序。可见窗仅校正排序未成功时不再报告已修好。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug981 模拟 3 层拒绝、遮挡、中途失效和环路，搭配现有隐藏 HWND 回归。仍需 Win11 对应版本实测系统弹层。

### BUG-982｜视频播放控制条获焦时全屏判定分歧（SWM-481）

- **触发与原因**　视频播放控制条获焦时全屏判定分歧。
- **处理**　主屏、任意屏、通知与任务栏共用同进程同屏可见根窗检查。补齐独占 D3D 提示，排除 Shell 和透明遮罩。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug833、Bug834 复查根窗、客户区与调用路径，未操作全屏游戏。

### BUG-983｜左手鼠标按住失效及托盘横轮方向相反（SWM-615）

- **触发与原因**　左手鼠标按住失效及托盘横轮方向相反。
- **处理**　物理按键校验读取 SM_SWAPBUTTON，按系统主副键映射。Shift 横轮复用胶囊手势方向换算。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug983 覆盖主副键与有符号轮量，未更改系统鼠标偏好。

### BUG-984｜息屏和解锁后鼠标监听可能失效（SWM-616）

- **触发与原因**　息屏和解锁后鼠标监听可能失效。
- **处理**　订阅已有电源状态服务，在休眠、锁定、息屏全部退出时通过现有专属线程重挂一次鼠标钩子，释放时退订。没有持续轮询。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug984 验证组合恢复只触发一次，此组 Release 专项 337 项通过，未实际锁屏或休眠。

### BUG-985｜托盘按键等待已超时却继续等待同一次系统调用

- **触发与原因**　按键和窗口探测两条等待路径可能先后到期。
- **处理**　超时时明确结束相同批次及其探针，重用探针不能延长原期限，迟到结果不得写入缓存。
- **回归锚点**　TrayWheelDispatchTests.Bug386_BlockedShellNeverHoldsTheHookOrAccumulatesWorkers 首轮整合曾失败，未放松时限。

### BUG-986｜环境变量可替换生产更新清单（SWM-422）

- **触发与原因**　客户端启动时继承的清单环境变量可改写更新来源，本地文件探测还会先尝试访问网络路径。
- **处理**　生产客户端始终使用内置项目清单。验收通过内部构造函数显式注入单个地址，取消全局环境覆盖。注入的本地文件必须是固定磁盘绝对路径，UNC、设备路径与文件 URI 在访问前拒绝。同步修改安装器验收说明及原有测试。
- **回归锚点**　Bug986、UpdateManifestClientTests、UpdatePackageRecoveryTests 及 About 重试行为。

### BUG-987｜弱网分片相互挤占，主动限速被误判为线路慢（SWM-427）

- **触发与原因**　分片按时间固定扩容，单路低于固定速率便反复重连，主动让带宽也算进耗时。
- **处理**　大包分片按实测总吞吐调整并发。只有确有更快备选才允许因速度换线，已续传的分片不因速度再次重启。测速和判断均扣除主动让带宽的等待。保留强 ETag 与完整安装包摘要校验。
- **回归锚点**　Bug987、Bug492、Bug518、Bug634、Bug644 和国内源范围隔离。使用模拟下载流，没有在真实受限网络安装。

### BUG-988｜普通线路失败后分片能力和代理回退丢失（SWM-425/426）

- **触发与原因**　慢速让路和分片校验失败共用一个标记，保留整包重试后也会提前结束。系统代理接口的绕行标记不能可靠说明是否存在代理。
- **处理**　仅分片摘要失败才禁用后续混合分片。整包重试失败仍可走系统代理，要求代理返回不同于目标地址的明确线路。代理仅复试非加速整包。
- **回归锚点**　Bug988、UpdateDownloadRoutingTests 和原摘要失败回退用例。

### BUG-989｜预发布后缀丢失及加速模板、镜像长度校验缺口（SWM-428/527）

- **触发与原因**　测试版与正式版同号时显示相同。模板端口被丢弃，第一包未声明长度时其余镜像可以互相矛盾。
- **处理**　显示和默认文件名保留预发布标识，去除构建元数据。保留非默认端口，拒绝含用户凭据的模板。以首个有效已声明长度约束其他镜像。
- **回归锚点**　Bug989 和版本、清单解析测试。

### BUG-990｜安装包探测和下载自动跳转并复用 Cookie（SWM-537）

- **触发与原因**　加速站点可把后续请求引向意外地址，且原传输层共用 Cookie。
- **处理**　禁用自动跳转和 Cookie。手工限制五跳，保留范围和校验头，不转发凭据。只跟随 HTTPS，拒绝回环、字面 IP、单标签及常见内网名称。加速源只能同源或回 GitHub 发布资源，国内直连仍允许动态 HTTPS 对象存储域名。
- **回归锚点**　Bug990 模拟签名资源跳转、回环拒绝、头部隔离和跳数上限。更新专项 243 项，补入跳转后相关专项 42 项均通过，两批含重叠。未在线验证真实 CDN 跳转，域名检查不覆盖 DNS 私网解析。

### BUG-991｜只改字体后胶囊尺寸和跑马灯没刷新（SWM-756）

- **触发与原因**　只改字体后胶囊尺寸和跑马灯没刷新。
- **处理**　外观重放仅在实际字体或字重变化时请求几何重排、重新发布尺寸并刷新跑马灯，竖栏走真实栏宽的分支。横向、竖向、浮动和游戏复用同一媒体控件。
- **回归锚点**　FixedWidthLyricLayoutTests.Bug991 在离屏 WPF 宿主切换字体，验证横竖重排和相同外观去重。

### BUG-992｜还原位置后唱机放大层仍停在副屏（SWM-758）

- **触发与原因**　还原位置后唱机放大层仍停在副屏。
- **处理**　卡片位置还原前立即关闭旧屏的放大层，保留唱机样式。
- **回归锚点**　PassiveWindowDpiTests.Bug992 锚定调用顺序。尚未在双屏实测。

### BUG-993｜偏好侧栏和悬浮胶囊设置未完整继承字重（SWM-759）

- **触发与原因**　偏好侧栏和悬浮胶囊设置未完整继承字重。
- **处理**　两扇根窗采用设置字体族和常规字重，标题与次标题按现有中等、强调字重资源。
- **回归锚点**　MaintenanceBoundaryTests.Bug903 直接读取六扇根窗 XAML 属性，局部引用不能掩盖遗漏。

### BUG-994｜运行期卸载字体后选项空白及切换语言未重新排序（SWM-820）

- **触发与原因**　运行期卸载字体后选项空白及切换语言未重新排序。
- **处理**　已选字体运行期缺失时以三语“未安装”标记保留，其他外观编辑不再顺带抹掉。无效新字体继续被拒，实际渲染回退预设。按简中、繁中、英文独立名称与文化排序刷新选择。
- **回归锚点**　Stage4LyricsAndFontTests.Bug994 通过模拟运行期缺失检查保留、回退、主动清空。未卸载真实字体，重新启动后仍遵守现有未安装字体校验策略。

### BUG-995｜专注模式旗帜字符在 DOM 退化为字母（SWM-611）

- **触发与原因**　专注模式旗帜字符在 DOM 退化为字母。
- **处理**　CSS 和画布共用限字符范围的本地字体，按需加载。字体就绪后重算多行几何、译文和定格。WebView2 159 隐藏宿主 125% 的实际定格截图显示彩色旗帜，退出正常。
- **回归锚点**　该组 Release 专项 279 项、专注 Node 98 项通过。

### BUG-996｜网站发布未清陈旧资源且构建共享发布权限（SWM-760）

- **触发与原因**　生成与部署共享写权限，增量复制未清旧资源。
- **处理**　把只读构建、Pages 写入、Azure 部署与验证分开，限制清理目标并保护更新清单和验证文件。
- **回归锚点**　website/scripts/publish-sites.test.mjs 的 BUG-996。本地检查，未部署或删除线上文件。

### BUG-997｜经典 iTunes 托盘识别与退出保护（SWM-017、669）

- **触发与原因**　托盘隐藏后 MainWindowHandle 可能为空。保存资料库时进程尚在，输入队列曾经空闲也不能证明仍可激活。
- **处理**　查找当前 PID 下唯一启用、响应的 iTunes 类顶层窗口，允许隐藏主窗。可见模态对话框、多候选、窗口改变或过期请求均停止类厂激活。BUG-979 已排除双进程 SingleOrDefault 异常。
- **回归锚点**　AppleSessionGuardTests.Bug997、ITunesMediaProviderTests.Bug908。未启动 iTunes、未改资料库或系统注册表。系统激活与最后一次窗口检查不能原子执行，SWM-017 保留退出保存时的真实环境复验。

### BUG-998｜停用独立来源后后台仍定时查询（SWM-669）

- **触发与原因**　iTunes、酷狗及汽水在允许列表禁用后仍启动计时器，恢复允许后可能等多个轮询间隔。
- **处理**　沿用媒体服务已有设置订阅，通知三家提供器立即重评。禁止来源停表、撤销旧代请求并清除快照，放行后再按原策略恢复，汽水在抢占共享访问许可前判断。
- **回归锚点**　三家提供器的停启、切换来源及息屏回归。未在真实播放中改动用户允许列表。

### BUG-999｜Apple Music 桌面来源识别和无曲目提示（SWM-675）

- **触发与原因**　只匹配一个固定商店标识，独立桌面标识漏用苹果播放器的时钟和封面路径。有声无曲目时仍提示开始播放。
- **处理**　识别 Apple Music 桌面可执行文件、空格名称与商店主应用标识变体，三语增加有声无曲目引导。后台代理、网页以及 LibraryServer 不授予桌面应用控制权限。按 BUG-938，只有商店主应用可使用缺失时间戳的音频佐证。
- **回归锚点**　AppleSessionGuardTests.Bug999 与 MediaSourceCompatibilityTests.Bug938。未登录商店客户端实测。

### BUG-1000｜Apple Music 重启后残留暂停会话（SWM-675）

- **触发与原因**　重复来源在目录可能选中旧句柄，发命令则一律拒绝。
- **处理**　同来源多个句柄中仅唯一明确在播的会话可用于优先展示和播控，状态未知或多个同时在播时仍拒发。暂停回读核对原句柄，避免误认旧会话。
- **回归锚点**　AppleSessionGuardTests.Bug1000 验证暂停、未知、重复在播组合。无真实双会话切换验证。

### BUG-1001｜唤醒后系统校时导致进度、歌词和跳转确认停滞（SWM-727）

- **触发与原因**　校时后上一条时间戳可能落在未来，旧唤醒锚点反复覆盖后续快照，跳转等待时间变成负值。
- **处理**　失效的唤醒锚点立即清空，Apple Music 重建校时后的本曲时钟，确认窗遇挂钟倒退撤销保持。
- **回归锚点**　AppleSessionGuardTests.Bug1001 模拟回拨 8 小时，旧事件防倒卷与普通休眠场景继续保留。未实际调整系统时钟。

### BUG-1002｜会话目录重扫与唯一会话缓存不同步（SWM-015）

- **触发与原因**　原生变更通知的到达早于后台扫描完成，重复来源未必生成新的展示行。
- **处理**　目录公开整批原生句柄快照，保留重复项。唯一性判断使用快照，不在界面线程调用 GetSessions，后台完成每轮扫描后再次清除唯一性缓存。
- **回归锚点**　NativeSessionDirectoryTests、Rc5UserReportsRegressionTests 与 AppleSessionGuardTests。多客户端长挂仍待实测。

### BUG-1003｜Apple Music 红心读取前检查窗口响应（SWM-266）

- **触发与原因**　前序已覆盖非主窗枚举、有界等待与权限异常，但无响应窗口仍可进入 UIA。
- **处理**　在候选窗口进入自动化前用 WM_NULL 验证当前 PID 和响应性，沿用原有曲目核对和只发一次的点击保护。
- **回归锚点**　Apple Music 相关专项测试。未对用户真实收藏执行写操作。

### BUG-1004｜对唱译文、音译错位与署名抢占首句（SWM-434/794）

- **触发与原因**　副轨用自身时间戳计数，两个主唱同戳而译文错开几毫秒时会争用同一行，反过来也会丢词。
- **处理**　按主轨时间对应的行数一对一分配，优先保留最近候选和原有顺序，空余副轨只补近邻空位。副轨读取伴唱全文并按开关过滤署名。主副来源相差不超过一个 LRC 百分秒时保留首选，否则采用更近的译文。
- **回归锚点**　Bug1004、Bug617、Bug734，含对唱双向偏差和时间等距时靠后的副轨优先。

### BUG-1005｜主轨声明偏移而副轨未声明时整曲翻译错位（SWM-435）

- **触发与原因**　主时间线已经平移，独立副轨可能仍使用原时钟。
- **处理**　没有自带偏移的副轨分别比较原时钟与继承主轨偏移的匹配数量，再比较总误差。显式零偏移也保留。
- **回归锚点**　Bug1005 和 Bug616 独立偏移测试。

### BUG-1006｜同时间双语行截断最后一个词（SWM-436/799）

- **触发与原因**　逐字 LRC 直接拿相邻行当结束点，碰到同戳译文就丢掉尾词。
- **处理**　使用下一个不同起点。末行优先用已知曲长，未知时复用歌词统一尾时长。
- **回归锚点**　Bug1006 覆盖伴随行和长音尾字。

### BUG-1007｜文件头编码标记导致整首识别失败（SWM-437）

- **触发与原因**　BOM 会挡住 XML、JSON 和 LRC 的格式首字符。
- **处理**　识别和解包入口统一去掉文件头 BOM，保留歌词内部字符。
- **回归锚点**　Bug1007，覆盖 TTML、QRC Full、YRC Full 和 LRC。

### BUG-1008｜异常 XML、署名 JSON 或空和声中断歌词加载（SWM-538/633/634）

- **触发与原因**　格式识别阶段和第三方歌词库都可能遇到不可处理的数据。
- **处理**　XML 禁用 DTD 和解析器外部访问，限制字符数和嵌套深度。解析异常转为空结果，清除没有音节的和声。异常 YRC 包不能阻断后续歌词来源。
- **回归锚点**　Bug1008 覆盖格式异常、过深结构、非法代理字符和空伴唱。

### BUG-1009｜重复副歌词戳、前置文字和极端偏移（SWM-691）

- **触发与原因**　同一行多个起点共用第一次的词戳，正文前置字符遇到同戳标记还会丢失。逐字格式解析极端数值时可能溢出。
- **处理**　按原始重复行起点差值重定词戳。零时长前缀并入下一有效片段。各格式剥离和校验偏移后统一应用，先读原始音节，避免逐字行起点被提前缓存。
- **回归锚点**　Bug1009、Bug616，含多起点副歌、QRC、KRC 和 YRC。

### BUG-1010｜QRC 包尾部属性混入歌词和重复解码（SWM-693）

- **触发与原因**　不规范 XML 的兜底提取直接按标签尾截断，继而又解码已经处理的文本。
- **处理**　按引号和完整属性边界结束识别，解析结果只解码一次。
- **回归锚点**　Bug1010 和 Bug734，含混用引号、字面连接符和双重转义。

### BUG-1011｜TTML 译文污染主唱音节，和声反标主唱（SWM-692）

- **触发与原因**　角色标注被拼进最后一个音节，伴唱与主唱共用行标志。
- **处理**　先从 TTML 正文移出译文及音译，段落与解析行数一致时按行附回。伴唱使用自己的起点和背景标识，不占独立译文的位置。
- **回归锚点**　Bug1011 覆盖带词戳的 TTML 与独立伴唱。

### BUG-1012｜只有署名的逐字歌词阻止普通歌词回退（SWM-702）

- **触发与原因**　保护全篇信息行的保守策略会把纯署名候选当有效正文。
- **处理**　仅在启用信息行过滤时，对仅剩明确署名的 QRC、YRC 或含占位符的文档返回空结果。普通纯文本 LRC 原有防误删行为保留。
- **回归锚点**　Bug1012 和 EveryLineFlaggedAsInfoKeepsTheLyrics。
  相关 Release 专项共 847 项通过，未跳过。使用合成输入与仓库既有用例，未做真实用户歌词库验收。

### BUG-1013｜背景就绪后折射未更新，非 GradFlow 景笔触停在原地（SWM-609）

- **触发与原因**　背景就绪后折射未更新，非 GradFlow 景笔触停在原地。
- **处理**　背景就绪和调色变化时废弃定型缓存。只有 GradFlow 场景读取引擎时间，其他场景用当前帧时间。
- **回归锚点**　focus-resource-recovery.test.mjs 检查四处时钟和两处失效入口。

### BUG-1014｜切场景和退出时离屏图层残留（SWM-610）

- **触发与原因**　切场景和退出时离屏图层残留。
- **处理**　释放海景过桥与焦散图、模糊缓存、旧预览、贴纸和专辑光效画布。个人背景明确退出丝绸专辑过渡，避免切歌时重复拉长淡化。
- **回归锚点**　回归在专注资源释放专项，另用 WebView2 离屏重载个人图片。

### BUG-1015｜切歌淡出末帧和打开弹层时旧歌词闪回（SWM-814）

- **触发与原因**　切歌淡出末帧和打开弹层时旧歌词闪回。
- **处理**　在动画完成或中断时，先清除旧歌词画布、多句、译文和过渡快照，再撤去旧曲遮罩。
- **回归锚点**　focus-resource-recovery.test.mjs 动态核对退场和清理顺序。

### BUG-1016｜试一句期间无法切换试播设置、暂停时焦点丢失（SWM-785、817）

- **触发与原因**　试一句期间无法切换试播设置、暂停时焦点丢失。
- **处理**　试播保留入口和 L 键，后台状态更新不再强制折叠已展开的工具。播放标记跟随本地试播。
- **回归锚点**　focus-resource-recovery.test.mjs 验证试播暂停和工具栏保留。

### BUG-1017｜短暂间隙粒子停滞，多句贴纸与底色不符（SWM-613、614）

- **触发与原因**　短暂间隙粒子停滞，多句贴纸与底色不符。
- **处理**　有接力粒子正在绘制时继续申请动画帧，结束后按原场景降频。多句文本与画布使用同一阅读极性，长时曲目读数见 BUG-953。
- **回归锚点**　回归在专注多句与粒子专项。

### BUG-1018｜超长原生歌词无法滚动或拖动滚动条误跳转（SWM-815）

- **触发与原因**　超长原生歌词无法滚动或拖动滚动条误跳转。
- **处理**　分离滚动与跳转资格。不可跳转但有溢出的行允许聚焦，点击跳转排除滚动条区域。
- **回归锚点**　回归在多句专项，未实测 RTL 滚动条。

### BUG-1019｜专注面板键盘焦点溢出、提示遮挡和短触控屏挤压（SWM-786）

- **触发与原因**　专注面板键盘焦点溢出、提示遮挡和短触控屏挤压。
- **处理**　Tab 在打开的面板内按可见控件循环。面板打开时状态提示留在底部可用区域，小高度触控屏允许面板滚动并保留场景列表空间。
- **回归锚点**　回归在专注界面专项，未实测真实触屏。

### BUG-1020｜高对比模式进度条、正文与控制层重叠（SWM-783）

- **触发与原因**　高对比模式进度条、正文与控制层重叠。
- **处理**　将高对比规则放到基础规则之后，使用系统色滑轨与滑块。隐藏冲突的顶部重复信息，面板打开时收起背景正文。
- **回归锚点**　focus-resource-recovery.test.mjs 复核规则顺序。

### BUG-1021｜高对比模式自动笔触开关、选中态和画廊不可辨（SWM-784）

- **触发与原因**　高对比模式自动笔触开关、选中态和画廊不可辨。
- **处理**　滑钮、轨道与图块使用系统色和可见边界。工具与试播选项补选中轮廓，隐藏缩略图时保留图块名称。
- **回归锚点**　未修改本机高对比设置。

### BUG-1022｜封面网格加载失败、恢复后空帧和长停顿跳相（SWM-816）

- **触发与原因**　封面网格加载失败、恢复后空帧和长停顿跳相。
- **处理**　在现有渲染适配层先解码图片，失败时回退内置封面。恢复 WebGL 后由绘制完成事件通知，暂停重置时钟，长间隔单帧推进上限 100 毫秒。保留第三方原始包。
- **回归锚点**　focus-album-light.test.mjs，未人为触发 GPU 故障。

### BUG-1023｜虚拟桌面或被遮住的全屏窗口持续占用（SWM-670）

- **触发与原因**　虚拟桌面或被遮住的全屏窗口持续占用。
- **处理**　检查专注窗自身 DWM 隐藏状态，挂起页面时不再宣告覆盖当前屏幕。遮挡变化时通知其余窗口。
- **回归锚点**　回归在 Focus 遮挡及挂起专项，待虚拟桌面实测。

### BUG-1024｜专注页面挂起、显卡恢复和漏亮屏通知（SWM-671）

- **触发与原因**　专注页面挂起、显卡恢复和漏亮屏通知。
- **处理**　挂起中的短暂 COM 异常进入原有有限重试，后台 GPU 失败推迟至恢复前台再重载，有成功确认后重新允许下一轮恢复。打开或激活时校正漏发亮屏通知。
- **回归锚点**　未改变系统电源策略。

### BUG-1025｜跳转被吞、挂起后迟到回执和同名不同时长识别（SWM-672）

- **触发与原因**　跳转被吞、挂起后迟到回执和同名不同时长识别。
- **处理**　无法跳转的请求按原序号即时反馈，异步回执再次核对页面可见和挂起状态。录音时长独立于发送缓存，完整重放不再丢失时长依据。
- **回归锚点**　LegacyAnchorTests.Bug029 保留版本取消检查，并增加不可跳转与挂起守卫。

### BUG-1026｜全屏同 DPI 跨屏与最小化后还原尺寸不符（SWM-673）

- **触发与原因**　全屏同 DPI 跨屏与最小化后还原尺寸不符。
- **处理**　监听位置变化，在还原时也触发原有合并定位队列。调用既有显示器物理尺寸定位及窗口通知。仍需混合方向双屏热拔实测。
- **回归锚点**　本批 Release Focus 148 项、Node 102 项通过。WebView2 隐藏宿主验证定格进出、个人图片重载、无采音 IPC 及无脚本错误。以上代码候选未替代原机验收。

### BUG-1027｜本地歌词 UTF-32 和四字节中文编码读取失败（SWM-453）

- **触发与原因**　UTF-32 的文件头被当作 UTF-16，GBK 无法表示扩展汉字。
- **处理**　先判断四字节文件头，严格解码 UTF-8 与 GB18030。
- **回归锚点**　LocalLyricsFolderTests.Bug1027。无标记的日、韩、繁体和西文旧编码自动识别尚未完整覆盖。

### BUG-1028｜本地同戳双语颠倒，三行时丢失原文（SWM-454）

- **触发与原因**　依赖中文字形固定翻转前两行。
- **处理**　保留原文顺序，识别外文、罗马音及中文译文的常见组合。
- **回归锚点**　LocalLyricsFolderTests.Bug1028。无法推断所有非标准排版。

### BUG-1029｜播放器更新媒体标签时本地歌词读不到（SWM-455、746、813）

- **触发与原因**　只读标签流拒绝共用写句柄，部分元数据解码错误。
- **处理**　用允许共享写与删除的只读流，处理合唱分隔、错标文本、标签异常、同步时间与额外歌词字段。
- **回归锚点**　MusicPlayer2LocalLyricsTests.Bug1029、Bug473 和 MusicBee 回归。未全覆盖旧日文编码。

### BUG-1030｜暂停时恢复自动仍显示已删除的手选歌词（SWM-791）

- **触发与原因**　原自动歌词仍在缓存中，恢复时缓存命中导致跳过刷新，已发布的手选文本一直留在面板。
- **处理**　按当前曲目单独跟踪选择变化，通知刷新和淘汰缓存分开处理。恢复时撤销旧请求并重新发布，自动命中不重复查词。
- **回归锚点**　LyricsChoiceCacheTests.Bug1030 验证自动命中、手选、普通回读、恢复自动完整顺序，只发一次模拟取词请求。

### BUG-1031｜列表首项重选后仍取旧的失败结果（SWM-791）

- **触发与原因**　重选同一来源和条目时记录值相等，旧记录没有本次取得的歌词对象，设置通知被跳过。
- **处理**　允许新取得的同标识歌词替换旧记录，缓存按相同标准核对。只保留内存弱引用，持久化字段不变。
- **回归锚点**　LyricsChoiceCacheTests.Bug1031 验证首项重选替换负缓存，其他歌曲不受影响。

### BUG-1032｜独立播放器选词变化后缺少唤醒（SWM-791）

- **触发与原因**　AIMP、波点、酷我、网易云、foobar、洛雪的设置订阅没有处理单曲选词。
- **处理**　当前独立音源的曲目选择发生变化时停止旧查询并唤醒轮询，保留其他录音的缓存。来源、匹配规则等导致原有缓存清空时也通知轮询。
- **回归锚点**　LyricsChoiceCacheTests.Bug1032 验证当前歌曲的选词、恢复各唤醒一次，其他歌曲的选择不触发。

### BUG-1033｜酷狗取词已恢复歌手但选择歌词仍查不到（SWM-694）

- **触发与原因**　窗口标题恢复的歌手只用于自动查词，比较与保存仍取播放器的空白或品牌占位。
- **处理**　歌词专用歌手字段只传递已核对时钟的标题信息，不覆盖原播放器歌手，不放宽播控权限。
- **回归锚点**　MediaSnapshotBuilderLyricsTests.Bug930 同时核对自动请求、选词请求、记录键和原始歌手。

### BUG-1034｜酷我试听片段长度误作整曲筛选条件（SWM-694）

- **触发与原因**　手动查词把 29–30 秒试听时长作为完整录音长度。
- **处理**　比较候选沿用酷我自动取词的时长规则，试听长度只用于识别已保存选择。
- **回归锚点**　LyricsChoiceCacheTests.Bug1034 覆盖两种试听长度、模拟查词、保存和恢复。

### BUG-1035｜取词异常留下无法随选词变化的负缓存（SWM-626）

- **触发与原因**　系统来源和六个独立提供器的异常回退没有记录查询开始时的选择状态。
- **处理**　七处异常路径与成功路径使用同一选择绑定，尚未形成请求时不写入无归属的失败结果。
- **回归锚点**　LyricsChoiceCacheTests.Bug1031 覆盖负缓存切换，结合七个入口代码核对及提供器回归。未人为阻断真实在线接口。

### BUG-1036｜窗口恢复歌手变化时选词面板沿用旧上下文（SWM-694）

- **触发与原因**　选择面板沿用标题和播放器歌手的比较结果，歌词专用歌手发生变化时旧选择仍可能留在界面。
- **处理**　缓存的选词行比较歌词专用歌手。两次都存在且不同的已核验专用歌手不得沿用先前歌词比较上下文。
- **回归锚点**　SharedLyricsPlayback 与歌词选择面板回归，未在真实播放器窗口执行 UI 操作。

### BUG-1037｜汽水底栏独立播放及网页音乐绕过同一首歌的歌词选择

- **触发与原因**　独立底栏快照未进入取词，网页手选遗漏专辑和歌手规范化。
- **处理**　仅为选中的汽水独立源建立取词，退出与息屏释放。网页保存与查找使用同一专辑信息。
- **回归锚点**　LocalLyricsFolderTests.Bug1037 和 VerifiedWebTrackQueriesOnceAndPublishesLyricsOnlyForTheSameRecording。

### BUG-1038｜同路径更新歌词后无法重选

- **触发与原因**　稳定的校准标识也被用来判断本地文件内容。
- **处理**　允许重新应用本地候选，选择同一目录时刷新索引与现有歌词。
- **回归锚点**　LocalLyricsFolderTests.Bug1038。

## 2026-12-27 第四轮本地候选

本轮收口到 SWM-876。以下按问题组保留触发条件、处理和回归入口。未正式发布，模拟与本机检查不能代替反馈设备验收。

### BUG-1040｜Spotify 播客与暂停恢复无法交回本机（SWM-850）

- **触发与原因**　未请求播客项目，受限设备、刷新错误和离线恢复未进入已选会话路径。
- **处理**　读取时明确请求 episode。匹配受限本机可交回 Windows，离线或限流暂停时允许所选桌面恢复，跳转和切歌仍须本机证据。
- **回归锚点**　SpotifyTransportTests.Bug1040、Bug971 模拟 HTTP。缺少项目的播客仍拒绝无法比对的切歌，待真实设备验证。

### BUG-1041｜Spotify 无法解密的凭据阻塞重新绑定（SWM-803）

- **触发与原因**　连接只校验密文前缀，更新或删除失败会锁住本机控制。
- **处理**　无法解密时保留文件并允许重新授权。绑定区分请求失败，临时保护失败在内存保留轮换令牌再试，退出清内存并重试删除。
- **回归锚点**　SpotifyTransportTests.Bug1041、BindRequiresUniqueActiveLocalDesktop。未模拟系统加密组件失效。

### BUG-1042｜QQ 音乐切歌取消了上一首的云端红心核验（SWM-851）

- **触发与原因**　校验重写令牌并强制依赖当下曲目代次。
- **处理**　云端写后校验沿用原账号令牌，切歌后只更新原曲缓存，桌面确认保留曲目检查。
- **回归锚点**　FavoriteSelectionBoundaryTests.Bug1042 用模拟 HTTP 在发送途中换曲并核验缓存。

### BUG-1043｜酷狗读回超时误记为锁忙（SWM-852）

- **触发与原因**　等待运行中读取超时也返回了锁争用结果。
- **处理**　仅未取得许可返回忙，已执行超时按空读累计，真实工作线程返回前保留占位。
- **回归锚点**　KugouClockContentionTests.Bug936 模拟占锁、超时和迟到返回。

### BUG-1044｜汽水唤醒、红心与网易云读写互相干扰（SWM-853）

- **触发与原因**　唤醒预算含排队，红心进队后未等待重绘，网易云读回占用命令槽。
- **处理**　汽水唤醒预算扩至五秒，排队后遇重绘等待释放槽再试。网易云读回与写命令使用独立槽。
- **回归锚点**　SodaMusicContentionTests.Bug937 和 PlayerOperationGate 回归，待客户端操作。

### BUG-1045｜foobar2000 循环切换途中取消抛异常（SWM-829）

- **触发与原因**　补取播放模式时未处理会话切换。
- **处理**　读取状态期间被取消时安静返回失败，写入前复查可用性。
- **回归锚点**　MediaR4Tests.Bug1045 模拟 HTTP 读取途中取消。

### BUG-1046｜播放器重启轮询重叠与界面同步等待读取（SWM-433、SWM-464、SWM-528）

- **触发与原因**　快速切换电源档位可启动两代读取，网易云停表及主动刷新会争用扫描锁，AIMP 命令在 UI 发出。
- **处理**　网易云、洛雪、AIMP、foobar2000 按实例串行轮询并核对所有者。网易云工作线程释放读取器，AIMP 原生命令和跳转在后台执行。
- **回归锚点**　FoobarAdaptationTests、AimpAndDiagnosticPolicyTests、NetEaseMediaProviderTests，待快速休眠复现。

### BUG-1047｜选中独立来源和息屏仍刷新后台系统会话（SWM-508、SWM-841）

- **触发与原因**　旧会话未通过断开流程，重连与命令确认缺少剪枝守卫。
- **处理**　手选独立源断开旧系统快照并保留同播放器重新接入。息屏清理重连和确认计时器并防重启。
- **回归锚点**　MediaRecovery416Tests、MediaSourceSelectionTests，待真实息屏验证。

### BUG-1048｜同名不同录音共享时钟、封面或通知（SWM-459、SWM-460、SWM-543）

- **触发与原因**　独立播放器与系统会话同时存在时，合并依据缺少录音信息。
- **处理**　异曲优先使用独立快照，拒绝跨曲拼接。冲突专辑、时长与录音标识用于提示和展示，连续后缀保留 Explicit 或 Clean。
- **回归锚点**　MediaR4Tests.Bug1048 及 CommunityFixesTests.Bug628。

### BUG-1049｜AIMP 占位歌手与版本标签干扰检索（SWM-704、SWM-737）

- **触发与原因**　占位歌手盖过标题内歌手，文件名和纯享版标签被提前截除。
- **处理**　改用已有音频后缀规范化，保留纯享标签，AIMP 选取有效歌手并将专辑纳入曲目键。
- **回归锚点**　MediaR4Tests.Bug1048、TrackMetadataNormalizerTests。

### BUG-1050｜独立源播控线程归属复核（SWM-830）

- **触发与原因**　审计引用了旧版续体。
- **处理**　当前 MediaSessionService.SendTransportAsync 已在两条独立源路径保留界面上下文，跨进程路径只读版本。
- **回归锚点**　MediaSessionService.SendTransportAsync、MediaRecovery416Tests。

### BUG-1051｜酷狗占位歌手补读复核（SWM-542）

- **触发与原因**　审计未覆盖现行原始快照分支。
- **处理**　ReadKugouStateAsync 已在唯一会话、KugouSession 和曲目匹配后将 raw 设为 _lastResolvedSnapshot，旧采样另传 previous。
- **回归锚点**　MediaSessionService.PlaybackMode.cs 的 ReadKugouStateAsync 和 KugouTimelineRecoveryTests。

### BUG-1052｜低帧率声纹过期和自动增益衰减过快（SWM-471、SWM-495）

- **触发与原因**　旋律刷新间隔超过旧有效期，衰减帧长混用 60 Hz 与 20 Hz。
- **处理**　旋律帧有效期扩至 280 毫秒，增益按 50 毫秒基准衰减并过滤无效间隔。
- **回归锚点**　AuditRecoveryTests、SpectrumAutoGainPolicyTests。

### BUG-1053｜高采样率设备反相声道恢复频段漂移（SWM-570）

- **触发与原因**　声道和旋律窗口未同步降采样。
- **处理**　按采样率扩充样本及静音窗口，对反相声道和旋律应用相同的分组均值与频率步长。
- **回归锚点**　SpectrumCancellationTests.Bug1053 模拟 96、192、384 kHz。

### BUG-1054｜系统声音和子进程音频错归属（SWM-497、SWM-749）

- **触发与原因**　只按进程名和零 PID 归类，未判断共享会话或播放器父进程。
- **处理**　系统声音按会话标识处理，非系统跨进程会话跳过。仅同会话唯一 MyPlayerGO 的 mpv 子进程计入其音量和音频。
- **回归锚点**　SpectrumCancellationTests.Bug1054，待实际应用与 CoreAudio 复测。

### BUG-1055｜采集恢复等待过长与浏览器无效采样（SWM-571、SWM-750）

- **触发与原因**　捕获重试复用过期枚举器，争锁按失败处理，音乐网页可触发独占进程探测。
- **处理**　失败后下次采样重建枚举器与订阅，保留退避期间设备唤醒，最长等待十秒，音量锁忙后 125 毫秒重试。网页来源不触发进程采样。
- **回归锚点**　MaintenanceBoundaryTests.Bug904、BrowserSelectionRegressionTests.Bug944，未插拔设备。

### BUG-1056｜MyPlayerGO 瞬态读取误判与长消息拒读（SWM-558、SWM-739）

- **触发与原因**　混合播放器读取失败会持久标记为视频，已消费事件一直占用接收缓冲。
- **处理**　显式视频继续排除，未知不暴露标题且有限重试。紧缩已消费数据，单行上限 256 KiB，补五种音频扩展名。
- **回归锚点**　MyPlayerGoAudioTests 本机管道、SessionMetadataReadTests。

### BUG-1057｜浏览器别名在网页进程与来源名称中丢失（SWM-524、SWM-863）

- **触发与原因**　来源显示名按目录命中，代理进程与桌面别名不一致。
- **处理**　清理目录、空白与通用包后缀，处理 Ego Lite、360 极速 X 的代理、音量及网页查找别名。
- **回归锚点**　BrowserSelectionRegressionTests.Bug944、MediaSourceCompatibilityTests。

### BUG-1058｜空闲浏览器别名复核（SWM-556）

- **触发与原因**　审计版本遗漏了新增的 IsBrowserAlias。
- **处理**　CanFollowBrowser 已覆盖 Ego Lite、OperaGX、Chrome 和 Edge 测试版并拒绝假冒后缀。保留产品要求的明确名单。
- **回归锚点**　BrowserSelectionRegressionTests.Bug944。

### BUG-1059｜手选浏览器视频与同名多会话重连（SWM-628）

- **触发与原因**　Resolve 已随已选会话更新音视频类型，但同名多标签缺少通用在播优先，初次复核把 Apple 专用分支误认为通用。
- **处理**　结合 BUG-1088 按在播状态、焦点时间轴、更新时间选择同源标签，监听被遮蔽标签的播放变化并重扫；指令保留多标签歧义限制。
- **回归锚点**　NativeSessionDirectoryTests.Bug1088、MediaSourceSelectionTests。待浏览器多标签切换、刷新实测。

### BUG-1060｜YouTube Music 站内导航、直播及其他语言控件失效（SWM-509、SWM-559、SWM-731）

- **触发与原因**　底栏不变时地址会丢视频 ID，直播没有可推进总时长，控件只按中英文名称识别。
- **处理**　同窗同曲保留已核对的视频标识，直播停止按静止时钟重绑。补控件标识、多语播放标签、主题频道和播放量词。
- **回归锚点**　MediaR4Tests.Bug1057、VerifiedYouTubeMusicFallbackTests，待多语浏览器复测。

### BUG-1061｜倍速播放后跳转和暂停时间误差（SWM-545、SWM-726）

- **触发与原因**　若干回读路径按一倍速外推，网易云直接相减可能溢出。
- **处理**　透传网页 Windows 播速，酷我、酷狗、Spotify 按有效倍速外推，网易云时间读回复用夹取和哨兵处理。
- **回归锚点**　MediaR4Tests.Bug1057、SpotifyTransportTests 与 KuwoClientControls 回归。

### BUG-1062｜连续点击输出设备取消最新选择（SWM-752）

- **触发与原因**　前序成功回调改变版本，等待缺少期限，失败留下预览。
- **处理**　仅允许明确选择衔接自身完成的切换，限时等锁并响应取消，失败恢复实际选择，滚轮更新音量快照，空标识不调用原生接口。
- **回归锚点**　AudioApplyPolicyTests，未实际切换输出设备，原生双角色半失败重置采集后重读。

### BUG-1063｜应用启动遗漏音乐 PWA 及句柄清理（SWM-533、SWM-534、SWM-644）

- **触发与原因**　仅识别含感叹号的应用，恢复命令覆盖最大化，外链和启动对象未统一管理。
- **处理**　已知 Chromium 音乐 PWA 经 AppsFolder 启动，最小化时才恢复，使用既有外链检查并释放启动对象。
- **回归锚点**　MediaR4Tests.Bug1057、ExternalLinkLauncherTests，未启动外部应用。

### BUG-1064｜自定义快捷方式无法匹配所选播放器（SWM-442）

- **触发与原因**　手动添加的快捷方式缺少目标，安装位置同名难区分。
- **处理**　添加本地快捷方式时只读目标可执行文件名。安装项使用路径区分并标出多个安装位置。既有无标识快捷方式未迁移。
- **回归锚点**　ConnectionLaunchTests 和 MediaR4Tests.Bug1057。

### BUG-1065｜激活网页和托盘播放器时错选宿主或重新拉起多实例（SWM-632）

- **触发与原因**　已选 YouTube 页面 HWND 丢失，托盘隐藏窗不在 MainWindowHandle，有歌词工具窗时误激活。
- **处理**　优先使用已选网页 HWND，限定本会话并筛选目标 PID 无属主的正常顶层窗口，隐藏主窗仅在有标题、尺寸和主窗口样式时恢复。若 VLC、mpv、PotPlayer 仍在运行但没有可靠主窗则不再启动。
- **回归锚点**　MediaR4Tests.Bug1065；未实际操作用户托盘播放器。

### BUG-1066｜第三方凭据混入无效字段或续票缺少微信字段（SWM-465、SWM-635、SWM-643）

- **触发与原因**　旧解析保留无关头、空键覆盖并误判微信；续期遗漏 wxaccess_token。
- **处理**　QQ 与网易云只接纳白名单 ASCII 值，空字段不覆盖，扫码与续票沿用校验，读取微信专用 access token。
- **回归锚点**　MediaR4Tests.Bug1066、QQMusicFavoritePolicyTests、NetEaseAndWeChatLoginTests。

### BUG-1067｜QQ 搜索误删尖括号内的真实曲名（SWM-636）

- **触发与原因**　原表达式会删除任意尖括号内容。
- **处理**　仅去掉高亮标记，保留 <Live> 等版本名。
- **回归锚点**　MediaR4Tests.Bug1066、QQMusicFavoriteMatchTests。

### BUG-1068｜QQ 强制续票并发、切歌取消及写入过期（SWM-804）

- **触发与原因**　旧强刷串行但不去重，同票不恢复节流，写入过期直接返回。
- **处理**　同账号票据轮换不随曲目取消，按版本与旧票去重，同票恢复节流，写明示未登录且换票后只重试一次。
- **回归锚点**　FavoriteSelectionBoundaryTests、QQMusicCredentialPrivacyTests，真实账号轮换仍待实机。

### BUG-1069｜客户端悬停回读与点击、账号验证相互覆盖（SWM-805）

- **触发与原因**　回读仅部分客户端重验曲目，确认态附加了零时长限制，手动验证与后台续期并发时比较密文。
- **处理**　统一重验选曲、点击取消旧读、同录音保留确认窗，验证提交检查操作代次、账号与本实例轮换。
- **回归锚点**　QQMusicFavoriteRecordingTests、QQMusicCredentialPrivacyTests、FavoriteSelectionBoundaryTests。

### BUG-1070｜登录轮询抖动中断和网易云云端收藏状态缺失（SWM-557、SWM-806）

- **触发与原因**　单次网络失败中断，自动解析缺少资料补全、未匹配重试和 PWA 提示。
- **处理**　已建会话限两次网络或 5xx 退避重试，补齐网易云账号及属主匹配的喜欢歌单并重验账号后提交，延后曲目查询避免早退遗留任务，未匹配进入重试，PWA 独立提示。
- **回归锚点**　MusicQrDialogTests、FavoriteSelectionBoundaryTests.Bug199、NetEaseAndWeChatLoginTests。

### BUG-1071｜本地歌词非 UTF-8 与损坏标签回退（SWM-453、SWM-455、SWM-746）

- **触发与原因**　现树已有 UTF-32 优先、GB18030、SYLT 空结束与占位处理，仍漏旧编码和短行。
- **处理**　保留现有 SYLT/GB18030 与合唱顺序约束，增加 Shift-JIS、韩文、繁体和西文特征选择，短 UTF-8 标签复原，TagLib 失败允许同曲旁挂。短文本编码仍有歧义。
- **回归锚点**　MediaR4Tests.Bug1071、MusicPlayer2LocalLyricsTests。

### BUG-1072｜同一时间戳纯汉字日语原文仍可能丢失（SWM-454）

- **触发与原因**　现树已有原词优先和三行合并，但原词纯汉字的组仍被当成两条中文。
- **处理**　按整份文档假名证据与三行结构补合并，保留首行及时间。
- **回归锚点**　MediaR4Tests.Bug1072。

### BUG-1073｜MusicPlayer2 错文件翻转收藏（SWM-705、SWM-738）

- **触发与原因**　文件名或单行变化无法唯一标识录音，标题还会抹去版本。
- **处理**　读取 recent_list.dat、核对录音、按完整路径读取收藏，写前重查列表与选曲，写后仅接受目标路径变化。未知、CUE 等无法确证者拒绝盲翻。保留标题版本及 AC/DC。
- **回归锚点**　MediaR4Tests.Bug1073、Stage4MusicPlayer2AndCrashGuardTests、MusicPlayer2FavoriteSyncTests.Bug498。

### BUG-1074｜foobar2000 无插件回读卡住与标题分隔误判（SWM-529、SWM-747）

- **触发与原因**　状态栏无统一超时，命令可能拉起已退出播放器，专辑嵌套被截断。
- **处理**　面板与轮询共用 900ms 有界等待、WM_NULL 探活及单读锁，迟归释放；命令重验进程路径和权限；平衡解析专辑与完整曲名。
- **回归锚点**　MediaR4Tests.Bug1074、FoobarAdaptationTests。

### BUG-1075｜系统挂钟回拨延长读写等待和界面锁止（SWM-474、SWM-729、SWM-730）

- **触发与原因**　部分间隔直接相减，负值仍被认作新鲜结果。
- **处理**　滚轮、鼠标抑制、封面负缓存、网易云内存重试和 foobar 探针改用 TickCount64，Apple、QQ、汽水和会话复用改为回拨时失效。保留已有 YouTube 时钟及面板 Stopwatch 补丁。
- **回归锚点**　MediaR4Tests.Bug1081、FoobarAdaptationTests、NetEaseTransportTests。

### BUG-1076｜波点时钟回拨水位、时间戳下溢（SWM-708、SWM-711）

- **触发与原因**　进程开始水位和旧日志锚点可能高于回拨后的事件，极小本地时间构造 DateTimeOffset 抛错。
- **处理**　回拨时续接进度并重置增量读水位，探针和乐观窗口拒绝负间隔，时间戳直接走 DateTimeOffset.TryParseExact。
- **回归锚点**　Bodian 系列解析与播放测试。

### BUG-1077｜双语歌词与第三方播放功能说明过期（SWM-475）

- **触发与原因**　官网与中英文 README 仍指向旧版限制。
- **处理**　更新横向双行开关、网易云 64 位适配及降级条件、酷狗跳转和红心的双语说明。未上线。
- **回归锚点**　README.md、README.en-US.md、website/src/data/content.ts。

### BUG-1078｜网易云窗口探测与红心读写冲突（SWM-530、SWM-706）

- **触发与原因**　跳转没有传递队列时限，后台同步调用 UI 调度器，红心只查第一个候选。
- **处理**　传递 8s 外部令牌，按源版本和请求检查新鲜度，WM_NULL 探活并限制等锁，红心共用 CEF 门控、异步冷启且遍历 1200 个节点。录音 ID 仍否决冲突，匹配标题允许装饰。
- **回归锚点**　NetEaseTransportTests、FavoriteSelectionBoundaryTests；卡死的 COM 调用持锁直至真实退出。

### BUG-1079｜非同权限客户端可操作性与酷我最小化回读（SWM-531、SWM-668）

- **触发与原因**　部分桥接暴露无法操作的控件，酷我最小化无共享内存时没有播放态依据。
- **处理**　在客户端发现或命令入口核对 CanControl，波点据此发布能力；酷我在共享内存和底栏都不可用时，以同 PID 的 WASAPI 会话活动变化核验，读不到则保持未知。
- **回归锚点**　Kuwo、Kugou、NetEase、Soda 适配回归；未用提权进程和真实最小化窗口验证。

### BUG-1080｜播放器临时窗口和指针消息恢复（SWM-665、SWM-666、SWM-667）

- **触发与原因**　QQ 跳过同 HWND 和 PID 重用检测，临时菜单与网易云遮罩未妥善处理，取消可能漏抬起事件。
- **处理**　QQ 重验创建时间并通知布局，发现新菜单后透明处理并在 finally 关闭；网易云临时去除任务栏样式，鼠标移动不视为用户主动打开；酷我酷狗取消配对释放，酷狗详情页补时钟和标题校验。
- **回归锚点**　NetEaseTransportTests.Bug515、QQMusicProcessRecoveryTests，弹窗首帧与原生交互需真机观察。

### BUG-1081｜本地播放器和第三方 JSON 畸形数据中断（SWM-641、SWM-709、SWM-710）

- **触发与原因**　未过滤 null 行，延迟解码未配对代理项异常，部分文件、SQLite 列没有边界。
- **处理**　播放器配置和列表复用本地路径逐段检查并限制大小，SQLite 旁文件检查及列长度限制；跳过网易云空行，JSON 解码异常按无效数据处理，支持者刷新 finally 复位。
- **回归锚点**　MediaR4Tests.Bug1081、NetEaseTrackMetadataTests、SupporterRollServiceTests。

### BUG-1082｜切换语言后媒体来源与红心标签仍为旧语言（SWM-682）

- **触发与原因**　已发现来源按 ID 去重且展示名被缓存。
- **处理**　切语言时刷新来源列表、会话和当前快照，重新翻译红心与歌词校准显示名，保留未知来源名称。
- **回归锚点**　MediaSourceNameFormatter、MediaSessionService、PlaybackFavoritePresentation；未操作用户界面。

### BUG-1083｜来自媒体元数据的封面 URL 可访问非公网或自动跨域重定向（SWM-536）

- **触发与原因**　旧请求只检查 URI 能否解析，跳转后缺少相同限制。
- **处理**　封面仅接受无用户信息的公网 HTTP(S)，逐跳验证、禁 Cookie 和自动跳转，使用独立直连套接字绑定已筛选的地址，拒绝回环、私网与链路本地。目录查询用限额客户端和受限 ID。系统代理独占网络下直连可能不可用。
- **回归锚点**　MediaR4Tests.Bug1083、ArtworkLoaderTests.Bug615，使用本地伪端点验证解码。

### BUG-1084｜播放器接口与二维码下载缺少缓冲限制（SWM-540）

- **触发与原因**　业务及 SDK HTTP 客户端使用默认大缓冲，二维码解码未检查尺寸。
- **处理**　按业务限制响应，普通池禁 Cookie，扫码仅使用会话私有 Cookie；二维码限制 1 MiB 与 2048×2048。酷狗按哈希查询改用目录池，Lyricify 初始化时限制 SDK 缓冲、Cookie 和跳转。
- **回归锚点**　MediaR4Tests.Bug1084、LyricsShareAndHttpHygieneTests、MusicQrDialogTests；SDK handler 适配限当前 .NET 10。

### BUG-1085｜在线封面误用其他录音且连续慢查询没有总预算（SWM-744）

- **触发与原因**　低阈值未单独核验歌手和版本，专辑后缀及慢目录查询会干扰结果。
- **处理**　有歌手时严格核对标题与艺人，专辑独立按录音规则过滤，无歌手保留整曲名匹配；六端传来源和专辑，复用有界并发查询并限制目录总时长 7 秒。
- **回归锚点**　OnlineArtworkRecordingTests.Bug182、Bug1085。

### BUG-1086｜独立播放器切歌后封面工作滞留与补图缺失（SWM-745）

- **触发与原因**　六端请求仅绑定提供器寿命，网易云失效直链及酷狗后补歌手缺少降级搜索。
- **处理**　六端按当前曲目撤销过期查图，网易云直链失效再走在线，酷狗等待核实或补齐歌手后再补封面。
- **回归锚点**　MediaR4Tests.Bug1086、ArtworkRecoveryTests。

### BUG-1087｜QQ 切歌占满缩略图读锁、当前封面裁剪与色彩重试缺失（SWM-630、SWM-631）

- **触发与原因**　缓存键与会话读锁混用，空快照吞刷新，有效封面原图未续鲜。
- **处理**　读锁使用稳定会话 ID，非空快照后消费刷新，同曲无冲突专辑补齐保留解码；选中快照更新活动哈希并续鲜原图，专注封面损坏 ICC 时忽略配置重试。
- **回归锚点**　ArtworkRecoveryTests、ArtworkLoaderTests、MediaSourceSelectionTests。

### BUG-1088｜多会话同源时选中已暂停的首条并漏掉后台标签变化（SWM-869）

- **触发与原因**　WinRT 焦点与枚举代理并无稳定对象身份，原逻辑仅 Apple 有在播优先，未选中标签也没有状态订阅。
- **处理**　同源优先在播，再按焦点的状态、更新时间和时长匹配及更新时间排序。为所有重复来源订阅播放变化，切换后重新绑定选中句柄，扫描和释放时解绑。
- **回归锚点**　NativeSessionDirectoryTests.Bug940_Bug1088、Bug1088。Win11 只读单会话确认焦点与枚举的引用、Equals、IUnknown 均不同，状态、时间戳、时长均相等，连续两次枚举身份一致。待真实多标签验证。

### BUG-1089｜浏览器持续出声却在 16 秒后掉线（SWM-870）

- **触发与原因**　把争抢播放源使用的 15 秒新鲜窗口用于留存，浏览器不持续更新时间戳。
- **处理**　空闲跟随和留存允许旧时间戳及无时间戳的在播音频，保留音频会话、静音、视频、未来时间和来源校验。普通播放器抢占策略不变。
- **回归锚点**　BrowserSelectionRegressionTests.Bug944_Bug1089 覆盖 16 秒、1 小时、零时间、暂停和静音；待真实浏览器连播。

### BUG-1090｜洛雪红心点击被读退避拦截，写失败拖累读通道（SWM-871）

- **触发与原因**　状态值大小写判断不一致，轮询和操作共用故障计时。
- **处理**　Playing、PAUSED 等按大小写无关判定。仅状态接口故障触发被动轮询退避，显式操作可立即重新读状态，收藏写失败后不自动重试且允许立即刷新。
- **回归锚点**　PlayerRecoveryRegressionTests.Bug1090、Bug973，模拟刚开启服务、写 500、即时读取和手动再次点击。待实际洛雪 OpenAPI 验证。

### BUG-1091｜Apple Music 多暂停会话无法恢复，后台会话和浏览器允许列表漏匹配（SWM-872）

- **触发与原因**　重复 Apple 会话仅接受唯一在播，桌面精确身份缺 AMPLibraryAgent，允许列表又错用禁止夸克的自动跟随条件。
- **处理**　Apple 双暂停选择更新时间唯一最新的会话，双在播、未知和同时间歧义不写。桌面精确识别 AMPLibraryAgent，不放行伪装和网页。手动允许列表独立匹配夸克、360se6、Firefox Nightly 和 Developer Edition，夸克仍不自动跟随。
- **回归锚点**　AppleSessionGuardTests.Bug999_Bug1091、Bug1000_Bug1091 和 BrowserSelectionRegressionTests.Bug1091；Firefox 使用两类 Program Files 默认路径推算，已对照 Release 两个 ID。待 Apple 重启及浏览器各通道实机验证。

### BUG-1140｜独立胶囊跨置顶带错序（SWM-859）

- **触发与原因**　拒绝访问的相邻窗口可能导致错误置顶或隐藏态虚报排序成功。
- **处理**　降级强制使用 HWND_NOTOPMOST，隐藏态仅跨过已验证无遮挡的窗口，排序失败保持隐藏。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1140。

### BUG-1141｜桌面卡贴缝与副屏切换时裁切（SWM-860、SWM-862）

- **触发与原因**　透明阴影误判归属屏，自动副屏热切 DPI 未重算尺寸。
- **处理**　按各显示器缩放下实际可见比例选择归属，覆盖上下和左右接缝。 副屏 DPI 变化走 RefreshAutoSecondaryMonitor 重算适屏规格。
- **回归锚点**　DesktopCardPlacementPolicyTests.Bug1141、VisualR4Tests.Bug1142。

### BUG-1142｜译文擦亮宽度（SWM-861）

- **触发与原因**　非字形层仍测量原文。
- **处理**　以当前显示的 _activeLyric 同步计算宽度与缓存键。
- **回归锚点**　VisualR4Tests.Bug1142。

### BUG-1143｜鼠标钩子恢复（SWM-865）

- **触发与原因**　首装失败退出线程，漏发亮屏时无法恢复。
- **处理**　唤醒自愈后通知订阅者，消息队列就绪后发布线程号，首装与热重装失败均退避重试。
- **回归锚点**　VisualR4Tests.Bug1143。

### BUG-1144｜官网胶囊调音（SWM-467、SWM-602）

- **触发与原因**　触控板微小增量直接触发步进，重挂水囊从固定值动画。
- **处理**　滚轮归一化并累计增量，百分比整数步进可落到精确零。 嵌入水囊从当前手势起始音量初始化。
- **回归锚点**　website-r4-capsule.test.mjs。

### BUG-1145｜官网试听浮层遮挡（SWM-554、SWM-555、SWM-603）

- **触发与原因**　错误提示与进度区域覆盖播控，回到首屏浮层未退出。
- **处理**　错误提示移到控件上方，窄屏允许换行。 进度起点下移至 84%，避开播控下沿。 滚回首屏及试听区同步隐藏底栏并收起卡片和开始菜单。
- **回归锚点**　website-r4-capsule.test.mjs。

### BUG-1146｜不可见动效和跳转提示未收尾（SWM-440、SWM-476、SWM-477、SWM-483）

- **触发与原因**　永久时钟与浮层未跟随实际子控件可见性及系统设置。
- **处理**　系统动效热切同时通知音频呈现。 按封面与环境光可见性启停，角落和灵动岛不启动流光。 按播放键可见性、遮挡和显示状态启停光环，限制动画帧率。 每个控件重用一只反馈定时器，卸载、挂起及悬停时取消，顶部提示下移。
- **回归锚点**　VisualR4Tests.Bug1146。

### BUG-1147｜悬浮与游戏胶囊宿主转发不完整（SWM-482、SWM-573、SWM-587、SWM-724、SWM-821、SWM-828）

- **触发与原因**　独立承载的胶囊没有接入部分任务栏控件事件、交互和设置。
- **处理**　被动状态按播放、断连和配置即时同步可见性。 额外功能热切后悬浮与游戏胶囊都重建频谱布局。 同步当前更新状态与后续更新消息，点击还原转发到原宿主。 命中红心并经原有按下曲目校验与收藏事件触发。 锁定时禁用角落选择并在落位前再校验，主动移动后关闭浮层。 注册游戏胶囊所需宽度回调，首次及设置热更新时重测最小长度。
- **回归锚点**　VisualR4Tests.Bug1147。

### BUG-1148｜灵动岛交互和性能预算（SWM-473、SWM-653、SWM-654）

- **触发与原因**　独立窗口沿用硬编码切歌与自动菜单。
- **处理**　灵动岛与悬浮窗口接入 Shift 右键策略，灵动岛滚轮接入全局手势。 菜单经 OpenInputMenuAsync 托管前台焦点及键盘位置。 同步硬件性能档、采样间隔、外观和更新动画。
- **回归锚点**　VisualR4Tests.Bug1148。

### BUG-1149｜隐身呈现和时钟（SWM-445、SWM-790）

- **触发与原因**　避开指针后仍渲染，滚轮与尺寸动画未使用真实帧间隔。
- **处理**　指针避让时停桌面卡帧和计时，挂起胶囊并重查采样，息屏停止避让轮询。 连续调音沿用帧时间，灵动岛尺寸用单调时钟。
- **回归锚点**　VisualR4Tests.Bug1149。

### BUG-1150｜跨槽定位与复位（SWM-779、SWM-780）

- **触发与原因**　拖放按未收窄宽度过滤候选，旧选区未让位。
- **处理**　所有可用槽参与拖放，在目标槽内按实际收窄尺寸保存锚点。 明确开始和结束位置在两次独立采样确认足够空间后归位。
- **回归锚点**　VisualR4Tests.Bug1150。

### BUG-1151｜窄槽图标被提前裁去（SWM-781）

- **触发与原因**　隐藏文字后仍使用之前删减过的控件表。
- **处理**　恢复配置顺序并按纯图标空间判断保留完整播控或播放按钮。
- **回归锚点**　VisualR4Tests.Bug1151。

### BUG-1152｜混合缩放及隐藏任务栏弹窗定位（SWM-493、SWM-782）

- **触发与原因**　跨屏只改原点，自动隐藏时正方形锚点默认底边。
- **处理**　目标缩放下重设尺寸与坐标，空锚点重居中，悬浮设置接入 DPI 变化。 近正方形托盘图标按最近屏幕边选择展开方向。
- **回归锚点**　VisualR4Tests.Bug1152。

### BUG-1153｜时钟回拨冻结任务栏探测（SWM-728）

- **触发与原因**　任务栏有效期和指标未识别未来时间戳。
- **处理**　拒绝未来缓存与探针并重算失效冷却时间，指标超出一个周期立即重采样。
- **回归锚点**　VisualR4Tests.Bug1153。

### BUG-1154｜任务栏原生停靠及控件占位（SWM-582、SWM-583、SWM-584、SWM-501、SWM-500）

- **触发与原因**　不完整探针和旧停靠句柄会产生错误覆盖区域。
- **处理**　子树读取不全时整批不发布，保留原有失败恢复。 识别 WorkerW 经典副栏任务列表和 ClockButton，并跟踪布局变化。 独立弹窗精确对位，物理宽高向上取整。 顶栏展开手柄翻边，静置手柄优先于重叠进度区。 副屏在场却缺任务栏时不借主栏，跨缝按 Shell 和触发带确认归属。 环境挂起即清除旧停靠句柄，未取到新任务栏时不发起停靠。在途广播见 BUG-1168。
- **回归锚点**　VisualR4Tests.Bug1154。

### BUG-1155｜强调色与弱封面对比不足（SWM-787、SWM-788）

- **触发与原因**　强调色派生状态和部分背景未按文字对比度校正。
- **处理**　底色中间带补纯黑，悬停和按下约束对比度，心形和轨道尾色校正。 所有自动色场检测歌词与图标，无法分析的半透明图回待机配色。
- **回归锚点**　VisualR4Tests.Bug1155。

### BUG-1156｜胶囊极性及旧材质污染（SWM-496、SWM-572、SWM-740、SWM-741、SWM-807）

- **触发与原因**　旧的极光设置影响非材质主题，子控件复用错误的明暗状态。
- **处理**　纯色及透明声纹跟随实际文字。 水囊在最终文字极性更新后同步色板。 无胶囊色场时关闭流动暗底。 仅极光和水波读取着色器材质，运行与预览共用判断。 按合成底色算极性，预览传入任务栏底色。
- **回归锚点**　VisualR4Tests.Bug1156。

### BUG-1157｜桌面卡配色和颜色编辑状态（SWM-484、SWM-512、SWM-505、SWM-823）

- **触发与原因**　桌面卡忽略外观热切，取色器撤销只还原色值。
- **处理**　桌面卡外观变化重取配置强调色并更新进度轨。 双卡在浅色底加深滑块与轮廓，桌面焦点框使用动态资源。 取消取色恢复编辑前跟随封面和自定义颜色。 编辑期间禁止封面刷新重写取色器 Hex。
- **回归锚点**　VisualR4Tests.Bug1157。

### BUG-1158｜音频会话与音量交互（SWM-498、SWM-574、SWM-774、SWM-775）

- **触发与原因**　会话版本改变后音频行仍指向旧端点，滚轮和静音边界未处理。
- **处理**　灵动岛失败后重新读取当前媒体音量，任务栏水囊回写实际音量。 语言变化重算状态和托盘提示，可见时重读空间音频。 下拉展开时放行设备滚轮，混音滑块仅聚焦且有非零滚动量时调音。 切源刷新可见混音，满音量静音可解，首字按完整字素显示。
- **回归锚点**　VisualR4Tests.Bug1158。

### BUG-1159｜切歌通知未收起或跨屏偏移（SWM-492、SWM-697、SWM-776）

- **触发与原因**　旧通知跟随状态和显示设备变化不完整。
- **处理**　依目的屏尺寸移动并在 DPI 变化后二次定位，补悬浮与灵动岛锚点。 息屏即时关闭通知并拦截排队中的创建。 音量重试复用预览重排，切歌清除旧通知，断连清待播状态。
- **回归锚点**　VisualR4Tests.Bug1159。

### BUG-1160｜长曲目时间及播放模式（SWM-510、SWM-725）

- **触发与原因**　时间和模式控件省略了部分合法值。
- **处理**　桌面卡与封套显示小时，foobar 时间允许三位以上分钟和小时。 桌面卡复用大卡模式字形、提示及可用性守卫。
- **回归锚点**　VisualR4Tests.Bug1160。

### BUG-1161｜卡片缩放手柄与复位（SWM-494、SWM-586、SWM-789）

- **触发与原因**　非底边停靠时覆盖胶囊，缩放结束依赖延迟回调。
- **处理**　四侧按对应停靠边扣除工作区和禁用邻角，侧栏居中时纵向拖动加倍。 结束缩放时直接释放手柄捕获，不等待舞台延迟回调。 弹簧按完整时间收尾，允许从适屏下限复位。
- **回归锚点**　VisualR4Tests.Bug1161、FullPanelResizeTests.Bug034。

### BUG-1162｜卡片呈现和输入不同步（SWM-490、SWM-565、SWM-627、SWM-720、SWM-751）

- **触发与原因**　切换样式、挂起或关闭动画时仍保留之前的交互状态。
- **处理**　间奏关闭时保留尾句及上下文并允许点句。 样式切换后强制重建材质与重查运动。 静止封套与静态点阵不单独申请帧，交互和歌词换行时按需恢复。 音频层打开时禁用播放快捷键，拖动和缩放时禁止打开唱机放大层。 订阅统一输出变化，唤醒强制刷新，切换完成释放挂起标记后再读。
- **回归锚点**　VisualR4Tests.Bug1162。

### BUG-1163｜托盘和弹层退场与文字方向（SWM-589、SWM-590、SWM-772、SWM-777）

- **触发与原因**　退出动画、反馈和双向文本滚动未独立管理。
- **处理**　重悬、息屏、退出时关闭退场预览，息屏拦截新预览。 快捷启动失败回退悬浮胶囊或指针锚点，错误显露后重新定位。 长标题根据首个强方向字符选择滚动方向。 恢复歌手栏时重新测量，DPI 热切后重算双行，RTL 翻转滚动和渐隐。
- **回归锚点**　VisualR4Tests.Bug1163。

### BUG-1164｜展开卡焦点及弹窗归属（SWM-491、SWM-585、SWM-569、SWM-721）

- **触发与原因**　弹层结束时丢失外部点击检测，拖动后的设置窗保留旧屏坐标。
- **处理**　鼠标留在卡上时恢复被动守卫，侧栏关闭后保留新登记的前台句柄。 按实际卡面 HeroDeck 的物理边界判外部点击。 拖动后检查标题区是否仍可达，拔屏或重新激活时重新定位，跨屏关侧栏后复核旧卡焦点。 保存文件期间保护侧栏与所有者，主卡关闭同时关闭动态菜单。托盘缺锚用光标，无宿主退回完整音频窗。
- **回归锚点**　VisualR4Tests.Bug1164。

### BUG-1165｜跨屏被动卡片和工作区恢复（SWM-678、SWM-679、SWM-680、SWM-732、SWM-736）

- **触发与原因**　DPI 事件嵌套移动会激活可点击窗口，原屏工作区可能已失效。
- **处理**　展开卡接入同线程单次 DPI 激活否决。 桌面卡在非活动态也拦截 DPI 抢焦，保留日常点击激活。 补全飞行幕布的被动守卫，缩放舞台已有 SetNoActivate。 桌面卡与展开卡应用工具窗口样式，虚拟桌面切换待实机验证。 用户卡按当前工作区临时适屏，显示与 DPI 更改重算，失去任务栏锚点时转贴新工作区对应边。
- **回归锚点**　VisualR4Tests.Bug1165。

### BUG-1166｜进度条拒绝播放器已核实的时钟（SWM-723）

- **触发与原因**　通用 1.25 秒容差比部分播放器原生读回窄，导致跳转成功仍提示超时。
- **处理**　仅在请求、曲目和时钟匹配时同步应用已核实读回。酷我三条派发路径共用实测位置，未收到快照时保留点击目标。
- **回归锚点**　NetEaseRouteTests.Bug477、KuwoClientControls.IsSeekConfirmed。

### BUG-1167｜全屏时浮层与引导退让（SWM-719、SWM-733、SWM-735）

- **触发与原因**　录屏或系统游戏叠加层抢焦，原先只在游戏模式识别，菜单和教学也会重叠。
- **处理**　打开菜单立即撤下引导，按 Esc 可短按退出，未达到展示时长不记录已看。 主屏和任务栏共享游戏叠加层判定，独占全屏按悬浮胶囊所在屏幕退让。 灵动岛和球复用全屏检测计时器，同屏隐藏、取消置顶并暂停显示与前景采样。
- **回归锚点**　VisualR4Tests.Bug1167。

### BUG-1168｜副屏暂失、复位和工作区变化（SWM-734、SWM-568、SWM-619、SWM-684）

- **触发与原因**　副屏失联时窗口按主屏坐标写回原锚点，尺寸变化和恢复广播可能乱序。
- **处理**　按目标屏物理位置与缩放恢复，临时缺屏禁止重写原锚，两个菜单关闭后重查收起。 恢复期间的 Explorer 广播合并再检查。 工作区变化排队复位，显示挂起时停止恢复和位置写回。 位置重置同步球和灵动岛，空坐标回主屏，悬浮胶囊先恢复目标屏再调外观。
- **回归锚点**　VisualR4Tests.Bug1168。

### BUG-1169｜运行时语言和辅助浮窗外观（SWM-646、SWM-647、SWM-683、SWM-648）

- **触发与原因**　部分代码拼接的提示在首次创建后不随语言或系统设置更新。
- **处理**　切语言更新音量、QQ 旧版横幅、纯色徽标和取色校验，清除过期导出状态。 闲置封面和放大唱机使用新语言，更新演示进度态重译，诊断页清空旧状态。 胶囊重算收藏、输出、音量和缩放提示及无障碍名称。 悬浮设置、音频和紧凑菜单监听主题、高对比与系统动效，卸载退订。
- **回归锚点**　VisualR4Tests.Bug1169。

### BUG-1170｜歌词方向、折行和擦亮坐标（SWM-488、SWM-489、SWM-686、SWM-748）

- **触发与原因**　滚动裁剪和高亮使用了不同的局部坐标，纵向折行仍按单行推进。
- **处理**　唱机和封套的 RTL 文字按右缘绘制，滚动与擦亮基准跟随书写方向。 反转右向文字的读窗、字形、边缘淡出和擦亮，桌面歌词读窗从右端开始。 竖栏多行按 WPF 排版的实际字素范围生成高亮区域。 跟唱读窗对齐字素边界，擦亮宽度补偿部分移出视口的字宽。
- **回归锚点**　VisualR4Tests.Bug1170。

### BUG-1171｜竖栏水囊和光流（SWM-575、SWM-677、SWM-689、SWM-690）

- **触发与原因**　竖向胶囊沿用了水平端帽和文字遮光坐标。
- **处理**　水面按真实圆角求接触点，竖向端部重建双圆角及直边。 纵轴转置光流和文字压暗区，按纵向阅读范围减弱反射。 材质、更新层、边光轮廓和水囊继承宿主圆角，运动光点沿真实圆角，竖栏折射改用上下端帽。 高对比水囊只画系统底色、边框和读数，更新轨改用系统高亮色。
- **回归锚点**　VisualR4Tests.Bug1171。

### BUG-1172｜原生任务栏边界及按钮按下归属（SWM-618、SWM-771）

- **触发与原因**　跨进程不能依赖 HTTRANSPARENT 穿透外光，跨面拖动后抬起可能误触。
- **处理**　原生区域收窄到胶囊本体，保留内侧轮廓。外侧光晕随独立窗口边界裁切。 覆盖五种表面的按下抬起归属，五个按钮纳入无捕获点击补偿。
- **回归锚点**　VisualR4Tests.Bug1172、TaskbarInputBoundaryTests.Bug116。

### BUG-1173｜原生托盘、显示器和指针（SWM-824、SWM-825、SWM-826、SWM-827）

- **触发与原因**　隐藏消息窗口错误归屏、DWM 采回自身像素，指针掩码和设备名退回旧接口默认值。
- **处理**　消息窗定位主屏，监听系统更改和重试重查像素，结合右键事件区分键盘上下文菜单。 灵动岛在自身外部取样同时验遮挡，胶囊横向或纵向间隙不足时取侧带，无隔离带跳过。 保留预乘像素，按透明度生成单色掩码，读取系统光标大小，高对比时恢复系统指针并刷新两卡。 用活动显示路径取得设备名称，旧接口筛选活动项并按设备 ID 保底，过滤无效屏幕。
- **回归锚点**　VisualR4Tests.Bug1173。

### BUG-1174｜高刷新率预算和降档静态画面（SWM-480、SWM-657、SWM-659）

- **触发与原因**　渲染回调未限制帧率，关闭动效后仍保留旧关键帧。
- **处理**　播放图标动画接入帧率预算并缓存缩放、画笔，冻结多处绘制变换及静态几何。 停动画或降低性能档时复位光斑、银光和护套，重查滚筒姿态及桌面动效门控。 胶囊伸缩、两卡复位和悬浮移动按当前预算限频，极简档跳过展开卡弹簧。
- **回归锚点**　VisualR4Tests.Bug1174。

### BUG-1175｜高对比按压态和无障碍提示（SWM-514、SWM-594、SWM-835）

- **触发与原因**　宿主切换高亮时，图标和副标题仍锁定静态前景。
- **处理**　空间音频、选择箭头和标题栏跟随宿主前景，凭据状态圆点使用系统控件文字色。 取色按钮继承前景，按下同步文字，校验使用对比色及朗读提示，树上阴影随高对比隐藏，通道名三语化。 手势引导以系统颜色绘制标题和外壳，选中磁贴加双像素焦点框，高对比隐藏菜单和选卡的阴影层。
- **回归锚点**　VisualR4Tests.Bug1175。

### BUG-1176｜桌面卡的键盘与弹层高对比（SWM-595、SWM-596）

- **触发与原因**　方封套播控依赖鼠标悬停，快捷开关不提供切换状态。
- **处理**　样式弹窗按高对比着色和降动效，方封套工具图标跟随父级前景。 补齐八个图标的读屏名称，方封套响应键盘焦点，细进度条支持键盘，样式弹窗移交焦点并使用真实开关。
- **回归锚点**　VisualR4Tests.Bug1176。

### BUG-1177｜高对比主题互切及唱机配色（SWM-773、SWM-808）

- **触发与原因**　高对比保持开启时缓存继续引用旧系统色，唱机使用固定墨色。
- **处理**　待机封面与旋律按系统色键重建，补桌面旋律与预览的高对比同步。 放大唱机与封套增加系统色分支，放大窗尊重自选纯色，非默认主题文字、译文和针按色场中点校准。实际材质逐像素对比待实机复核。
- **回归锚点**　VisualR4Tests.Bug1177。

### BUG-1240｜本地目录未命中后在线预览脱离 UI 线程（SWM-854）

- **触发与原因**　本地目录未命中后在线预览脱离 UI 线程。
- **处理**　恢复目录查询后的调用上下文，防止预览回调在线程池修改播放器状态。
- **回归锚点**　LocalLyricsFolderTests.Bug1240 实测 Dispatcher 回调线程。

### BUG-1241｜本地双歌手、破折号及同路径重选判定不一致（SWM-856）

- **触发与原因**　本地双歌手、破折号及同路径重选判定不一致。
- **处理**　按用户分隔符比对完整歌手集合，优先拆两侧留空的连接符。保留个人目录，遗忘时换掉索引。同路径按行与音节区分修改。
- **回归锚点**　LocalLyricsFolderTests.Bug1241，未操作真实设置窗口。

### BUG-1242｜重选后释放临时歌词会重新命中旧失败缓存，酷我路径未识别（SWM-857）

- **触发与原因**　重选后释放临时歌词会重新命中旧失败缓存，酷我路径未识别。
- **处理**　按用户选择对象的注册状态失效缓存，酷我试听复用统一来源策略。
- **回归锚点**　LyricsChoiceCacheTests.Bug1242 强制 GC 和路径变体。

### BUG-1243｜和声抢占主唱窗口，空 TTML 段使译文错位（SWM-692、SWM-855）

- **触发与原因**　和声抢占主唱窗口，空 TTML 段使译文错位。
- **处理**　独立保留和声音节，主唱时长与选择避开和声，过滤空段与和声译文。
- **回归锚点**　LyricsParserRecoveryTests.Bug1243 及 Bug1011。

### BUG-1244｜署名壳、反序时间戳和尾属性干扰逐字解析（SWM-633、SWM-634、SWM-693、SWM-702、SWM-858）

- **触发与原因**　署名壳、反序时间戳和尾属性干扰逐字解析。
- **处理**　兼容署名标题、逆序重复逐字、同戳向上舍入和字面闭合符，修正拼音与译文、合作歌手识别。沿用原有畸形 JSON 与空音节保护。
- **回归锚点**　LyricsParserRecoveryTests.Bug1244、Bug1008 至 Bug1012 与 LocalLyricsFolderTests.Bug1244。

### BUG-1245｜无效译文覆盖歌词或遮蔽音译（SWM-438、SWM-712、SWM-793）

- **触发与原因**　无效译文覆盖歌词或遮蔽音译。
- **处理**　统一清理占位符、隐形字符及纯音乐变体，双语回退音译并保留原时段标志。
- **回归锚点**　LyricsParserRecoveryTests.Bug1245。

### BUG-1246｜合法重音加标点被重解码，旧接口正文译文互相干扰（SWM-456、SWM-457）

- **触发与原因**　合法重音加标点被重解码，旧接口正文译文互相干扰。
- **处理**　孤立排版符保留，QQ 两字段分别尝试严格 UTF8 解码。
- **回归锚点**　LyricTextEncodingTests.Bug1246、Bug528。

### BUG-1247｜去专辑补查复用已取消的查询令牌（SWM-625）

- **触发与原因**　去专辑补查复用已取消的查询令牌。
- **处理**　补查创建独立限时令牌，已取消的可中断请求可重发。
- **回归锚点**　LyricsRecordingSearchTests.Bug1247。

### BUG-1248｜同一现场单曲跨专辑失配，Smartbox 可越过版本限制（SWM-461、SWM-701）

- **触发与原因**　同一现场单曲跨专辑失配，Smartbox 可越过版本限制。
- **处理**　现场单曲仅在双标题同版、曲长差低于 1.5 秒且分级一致时允许普通匹配，QQ 采纳策略否决与分数上限。
- **回归锚点**　LyricsRecordingSearchTests.Bug1248、Bug939 及 QQMusic 目录模拟。

### BUG-1249｜曲目身份受格式字符、区域和超长元数据影响（SWM-458、SWM-681、SWM-798）

- **触发与原因**　曲目身份受格式字符、区域和超长元数据影响。
- **处理**　折叠换行与不可见标记，保留连字。为重型匹配增加长度限制、线性正则或限时，播放器固定标识按不变区域比对。
- **回归锚点**　LyricsRecordingSearchTests.Bug1249 及 Metadata 回归。

### BUG-1250｜同录音无效时间轴挡住 LRCLIB 同步结果（SWM-703）

- **触发与原因**　同录音无效时间轴挡住 LRCLIB 同步结果。
- **处理**　先保留无时长冲突判定，首条不可用时按专辑时长与匹配策略再查同录音。
- **回归锚点**　LyricsProviderCandidateTests.Bug1250。

### BUG-1251｜QQ 搜索预算耗尽丢失已获候选（SWM-544）

- **触发与原因**　QQ 搜索预算耗尽丢失已获候选。
- **处理**　区分调用方取消和内部总预算，后者返回已有候选。
- **回归锚点**　QQMusicFavoriteRecordingTests.Bug1251。

### BUG-1252｜分享导词时间与选择状态丢失（SWM-695、SWM-792）

- **触发与原因**　分享导词时间与选择状态丢失。
- **处理**　分享导词先排序再筛选，处理汽水毫秒误差、长录音与独立校准键，复用酷我试听与酷狗歌手信息，选词时记录同步重入前状态并刷新列表。
- **回归锚点**　SodaShareLyricsTests 与 KuwoShareLyricsTests.Bug1252、LyricsLookupOrderingTests，未操作在线分享。

### BUG-1253｜分享链接内中文参数被截断（SWM-525）

- **触发与原因**　分享链接内中文参数被截断。
- **处理**　保留中文参数，按格式符分词，拒绝空协议。
- **回归锚点**　SodaShareLyricsTests.Bug1253。

### BUG-1254｜和声短句提前截断长句并进入间奏（SWM-796）

- **触发与原因**　和声短句提前截断长句并进入间奏。
- **处理**　胶囊合并人声覆盖区间，面板与专注按最长有效尾音判断间奏。
- **回归锚点**　PanelMelodyPolicyTests.Bug1254、focus-resource-recovery。

### BUG-1255｜零时长和交叠音节丢失文本偏移（SWM-797）

- **触发与原因**　零时长和交叠音节丢失文本偏移。
- **处理**　按源顺序记录 UTF16 位置，跨校准和前后端复用位置，缺位时优先匹配词界。
- **回归锚点**　LyricTimingPolicyTests.Bug1255、focus-resource-recovery。

### BUG-1256｜后台释放后我的背景消失或持久化失效场景（SWM-846）

- **触发与原因**　后台释放后我的背景消失或持久化失效场景。
- **处理**　清空懒检标记并在恢复失败时清理失效的个人场景设置。
- **回归锚点**　focus-resource-recovery。

### BUG-1257｜多句布局误用步数和缓存，缩放命中与原生分词不一致（SWM-447、SWM-478、SWM-547、SWM-548、SWM-549、SWM-847、SWM-848）

- **触发与原因**　多句布局误用步数和缓存，缩放命中与原生分词不一致。
- **处理**　跨深度重测字墨，忽略零矩形，按缩放换算滚动条。暂停试句保留进度，复杂文字与长词回退原生布局，修正触控矮窗和高对比样式。
- **回归锚点**　focus-resource-recovery 等 Node 回归，未实机测 WebView2。

### BUG-1258｜跳转确认误判与长音裁切粒子（SWM-443、SWM-849）

- **触发与原因**　跳转确认误判与长音裁切粒子。
- **处理**　补偿异步回读耗时，确认同位新时钟。旧曲先验身份再递增版本号。粒子场景避开长音紧框与二次合成。
- **回归锚点**　focus-resource-recovery、FocusHandshakeAndWin10CardTests.Bug1261。

### BUG-1259｜切景离屏画布、视频与封面 GPU 资源滞留（SWM-479、SWM-515、SWM-517、SWM-518、SWM-606）

- **触发与原因**　切景离屏画布、视频与封面 GPU 资源滞留。
- **处理**　解包释放字墨、转场与星尘画布，修正清理顺序。薄雾失败清理上下文，恢复后卸下视频，封面恢复失效旧缓存并限制过渡状态数。
- **回归锚点**　focus-resource-recovery 及 Node 资源合约，未实测显存曲线。

### BUG-1260｜着色器冷启动与失败后场景回跳，海光缩放黑屏（SWM-516、SWM-607、SWM-608）

- **触发与原因**　着色器冷启动与失败后场景回跳，海光缩放黑屏。
- **处理**　等待 Morph 可用后才切换，帧缓冲失败结束过渡，降级同步目标，停用清理状态。海光在溶解期改尺寸后重绘。
- **回归锚点**　focus-resource-recovery，未实机压测显卡。

### BUG-1261｜专注过渡异常、跨屏 DPI、恢复同步与同屏退让遗漏（SWM-546、SWM-550、SWM-612、SWM-645、SWM-652）

- **触发与原因**　专注过渡异常、跨屏 DPI、恢复同步与同屏退让遗漏。
- **处理**　过渡失败交给统一清理，按实际 DPI 校正飞行与选屏位置。去重近期全量、允许未知时长推进，热更新主题。同屏浮窗退让并抑制通知。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug1261 等，未实机混合屏和全屏验收。

### BUG-1262｜RTL 歌词前缀与本地负号解析错误，复杂文字分词破碎（SWM-487、SWM-687、SWM-801）

- **触发与原因**　RTL 歌词前缀与本地负号解析错误，复杂文字分词破碎。
- **处理**　按 RTL 字形负左界计算前缀并限于句内，保留多语种词形。校准输入归一化双向控制符与负号。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug1262。

### BUG-1263｜动态帧率与着色预算漏用，多种底色丢失可读性（SWM-655、SWM-676、SWM-742、SWM-743、SWM-809、SWM-810）

- **触发与原因**　动态帧率与着色预算漏用，多种底色丢失可读性。
- **处理**　为高频动画创建时应用当前预算，限制软件渲染、隐藏特效与轮廓。按投影曝光、主题底色和舞台中间色校准歌词、强调色与收藏，恢复自定义材质和静止主题选择。
- **回归锚点**　FocusHandshakeAndWin10CardTests.Bug1263、DesktopSecondaryLyricTests。未测物理屏实际亮度。

### BUG-1264｜第二行父开关、预览与子集设置失配（SWM-506、SWM-795）

- **触发与原因**　第二行父开关、预览与子集设置失配。
- **处理**　依父开关折叠并禁用子操作，同步属性通知。预览补音译样例，保留子集与显式空顺序，重置才补齐。
- **回归锚点**　LyricSettingsJourneyTests.Bug1264 及 LyricsPageInteractionTests。

### BUG-1265｜首曲多源首访字典与无 BOM 首句丢失（SWM-811）

- **触发与原因**　首曲多源首访字典与无 BOM 首句丢失。
- **处理**　应用启动单线程预热转换字典。仅在 SDK 返回完整首句时序头且缺左括号时补齐，空响应沿用失败回退。未更换 SDK。
- **回归锚点**　LyricsParserRecoveryTests.Bug1265，未连接真实酷狗。

### BUG-1266｜官网首屏短视口和旧版浏览器布局，导航锚点采样偏差（SWM-466、SWM-552、SWM-553）

- **触发与原因**　官网首屏短视口和旧版浏览器布局，导航锚点采样偏差。
- **处理**　补 mask、位移和视口高度兼容写法，收紧短屏字号和间距。控件入屏后再开始过渡，导航按实际滚动内外边距取色。
- **回归锚点**　render-recovery.test.mjs、lyrics-home.json 四尺寸 Chrome 本地测试，未跑旧浏览器。

### BUG-1267｜官网标题缺字，中文首屏资源抢载与过期资产入包（SWM-604、SWM-605）

- **触发与原因**　官网标题缺字，中文首屏资源抢载与过期资产入包。
- **处理**　保留原字集并补足 17 字，按已保存语言预载胶囊，延迟其余封面。生产构建剔除七个已退役图片，保留源素材。
- **回归锚点**　本机 Vite 和 SSR 渲染，已查 270 字形和中英文网络请求。未正式签发部署。

### BUG-1268｜官网音量触摸移出后锁死及画布恢复失效（SWM-551、SWM-714、SWM-715）

- **触发与原因**　官网音量触摸移出后锁死及画布恢复失效。
- **处理**　窗口级收尾未捕获手势。编译前注册 WebGL 恢复，旧世代跳过失效句柄释放。按倍率刷新两处画布并监听字体加载。
- **回归锚点**　render-recovery.test.mjs、lyrics-gfx.json。Chrome 模拟 DPR 1 到 2、字体完成、两次 WebGL 丢失与恢复及外部抬手，未实机跨屏。

### BUG-1269｜双向混排词尾空格反转逐字扫光（SWM-874）

- **触发与原因**　双向混排词尾空格反转逐字扫光。
- **处理**　以最宽的可见字形段决定音节方向，忽略尾部纯空白段，擦亮、扫光与位移沿用同一判定。
- **回归锚点**　CapsuleLyricCuesTests.Bug1269，实际 WPF 绘制的英文、数字、希伯来文和阿拉伯文画刷方向。

### BUG-1270｜本地歌词文件名与标签缺少简繁、大小写和文件名替代匹配（SWM-875）

- **触发与原因**　本地歌词文件名与标签缺少简繁、大小写和文件名替代匹配。
- **处理**　复用 Windows 简繁映射，折叠土耳其语 I 变体与德语双 S。仅为含 Windows 禁用字符的元数据增补下划线与省略形式，保留歌手冲突过滤。
- **回归锚点**　LocalLyricsFolderTests.Bug1270，七个真实文件名查找及错误标签和普通下划线反例。

### BUG-1271｜本地歌词目录控件缺少读屏上下文且报错被刷新清空（SWM-876）

- **触发与原因**　本地歌词目录控件缺少读屏上下文且报错被刷新清空。
- **处理**　选择和移除按钮无障碍名称随目录及语言更新，错误区使用 Assertive 并主动通知监听者。仅在选取成功、取消关联或目录设置重置后清除报错。
- **回归锚点**　LyricSettingsJourneyTests.Bug1271，多语言 UIA 属性与可见性检查，未用真人读屏软件验收。

### BUG-1340｜占锁恢复会覆盖撤销或其他屏幕的位置（SWM-839、SWM-845）
- **触发与原因**　占锁恢复会覆盖撤销或其他屏幕的位置。
- **处理**　快照撤销清空重选记录，移除已删除键，区分整组重置和单屏归位，统一空目标语义。
- **回归锚点**　Bug1340_StartupSnapshotsKeepOtherScreens。

### BUG-1341｜配置升级会覆盖旧偏好或因异常枚举重置整份设置（SWM-621、SWM-622、SWM-639、SWM-840、SWM-842）
- **触发与原因**　配置升级会覆盖旧偏好或因异常枚举重置整份设置。
- **处理**　隔离未知枚举和异常容器，区分缺失与显式空值，保留缺席字体和旧初值，处理应用配置文件只读属性。
- **回归锚点**　Bug1341_LegacyConfigurationKeepsPreferences。

### BUG-1342｜日志重试拥塞、隐私过滤和异常记录遗漏（SWM-448、SWM-449、SWM-451、SWM-601、SWM-700、SWM-800、SWM-843）
- **触发与原因**　日志重试拥塞、隐私过滤和异常记录遗漏。
- **处理**　保留紧急队列空间，定时写入退避，错误立即重试，统一时间与凭据过滤，隔离异常格式化与终结器，补充故障分类及封面和省电事件。
- **回归锚点**　Bug1342_CrashLogIsPrivateEvenIfFormattingFails。

### BUG-1343｜休眠与退出期间仍报警，恢复时页面保持冻结（SWM-450、SWM-452、SWM-698、SWM-699、SWM-864）
- **触发与原因**　休眠与退出期间仍报警，恢复时页面保持冻结。
- **处理**　在 UI 派发前通知看门狗，提前结束回收与托盘，按经过时间计时，重新连接检查显示状态，交互时补偿遗漏唤醒。
- **回归锚点**　Bug1343_PowerSignalDisarmsProbeWithoutDispatcher。

### BUG-1344｜更新暂缓、镜像跳转和备路重试判据不一致（SWM-468、SWM-537、SWM-867、SWM-868）
- **触发与原因**　更新暂缓、镜像跳转和备路重试判据不一致。
- **处理**　保留未到期暂缓，校验跳转主机与代理例外，修正整包重试与长度补齐。
- **回归锚点**　UpdateResilienceTests、UpdatePackageRecoveryTests。

### BUG-1345｜提权安装未就绪时过早退出，安装目录可被意外替换（SWM-560、SWM-563、SWM-598、SWM-831、SWM-836）
- **触发与原因**　提权安装未就绪时过早退出，安装目录可被意外替换。
- **处理**　安装期间锁定上级目录，机器级安装等安装器就绪再退出，取消恢复互斥体，区分手动与自动关闭并传递语言。
- **回归锚点**　Bug1345_SetupPinsTheSelectedFolderAndUsesTheMachineRecord、InstallerPrerequisiteTests。

### BUG-1346｜许可清单遗漏传递依赖和专注场景来源（SWM-638）
- **触发与原因**　许可清单遗漏传递依赖和专注场景来源。
- **处理**　补入三项传递依赖许可、PixiJS 和海面来源，以实际构建依赖图核对替代转换项目。
- **回归锚点**　DeliveryBoundaryTests.Bug427。

### BUG-1347｜感谢名单写入和桌面读取边界不一致（SWM-591、SWM-664）
- **触发与原因**　感谢名单写入和桌面读取边界不一致。
- **处理**　接受 UTF-8 文件头，校验公开名单顺序、容量与字节限制，构建更新站点地图日期。
- **回归锚点**　supporters.test.mjs。

### BUG-1348｜国内镜像和官网发布可能竞态或中止（SWM-469、SWM-562、SWM-837、SWM-838、SWM-866）
- **触发与原因**　国内镜像和官网发布可能竞态或中止。
- **处理**　使用作业令牌读取公开资产、关闭上传流并重试可安全重放请求，完整版本号与根目录文本可同步，过期构建跳过双站发布。
- **回归锚点**　cnb-release.test.mjs、release-consistency.test.mjs、publish-sites.test.mjs。

### BUG-1349｜发行包、诊断和回滚校验范围不完整（SWM-561、SWM-576、SWM-577、SWM-578、SWM-579、SWM-640）
- **触发与原因**　发行包、诊断和回滚校验范围不完整。
- **处理**　补齐源码测试输入、三四段版本比较、目录与隐藏项检查、独立清单校验、滚动回退指纹及多安装路径诊断，更新贡献说明。
- **回归锚点**　DeliveryBoundaryTests、relaunch-app.tests.ps1、read-restart-evidence.tests.ps1。

### BUG-1350｜WebView2 损坏和跨权限实例冲突时无恢复路径（SWM-564、SWM-600）
- **触发与原因**　WebView2 损坏和跨权限实例冲突时无恢复路径。
- **处理**　校验浏览器组件文件与版本，保留修复入口；用按用户、目录和会话隔离的独占写文件公布随机激活事件，核验进程路径、账号与完整性，独占清理无主锁。卸载按目标文件和 Restart Manager 判断占用。
- **回归锚点**　InstallerPrerequisiteTests、SingleInstanceActivationTests。

### BUG-1351｜前置组件验证没有绑定已打开文件（SWM-599）
- **触发与原因**　前置组件验证没有绑定已打开文件。
- **处理**　使用只读句柄校验文件及父路径，绑定下载散列和原始文件名，按微软应用根校验签名链与吊销。未运行提权安装。
- **回归锚点**　InstallerPrerequisiteTests。

### BUG-1352｜更新卡跨屏抢焦点或退到后台仍持续刷新（SWM-439、SWM-446、SWM-485、SWM-617、SWM-651、SWM-656）
- **触发与原因**　更新卡跨屏抢焦点或退到后台仍持续刷新。
- **处理**　以工作区内透明首帧展示，按缩放复测，拖动不抢定位，收起和息屏暂停，按系统及性能档降动效，演示避让真实更新。
- **回归锚点**　UpdateCeremonyCardWindowTests。

### BUG-1353｜取消下载与安装交接时按钮错误锁死（SWM-649、SWM-650）
- **触发与原因**　取消下载与安装交接时按钮错误锁死。
- **处理**　失败恢复按钮，取消等待服务确认，安装交接保持锁定，修正未保存设置的弹窗判据。
- **回归锚点**　UpdateCardWindowPolicyTests。

### BUG-1354｜更新和歌词交互缺少高对比反馈及键盘入口（SWM-486、SWM-832、SWM-834）
- **触发与原因**　更新和歌词交互缺少高对比反馈及键盘入口。
- **处理**　补齐按钮名称与歌词键盘入口，按系统色绘制进度、光标和勾选。
- **回归锚点**　Bug1354_ContextButtonsExposeText。

### BUG-1355｜官网预览初次定位被清空且缩放与键盘访问受阻（SWM-470、SWM-660、SWM-661、SWM-662、SWM-663、SWM-713、SWM-716、SWM-717）
- **触发与原因**　官网预览初次定位被清空且缩放与键盘访问受阻。
- **处理**　加载元数据后应用预选进度，补充失焦收起、高对比和窄屏回退，统一中英文检索及内置浏览器提示。
- **回归锚点**　website/scripts/preview-accessibility.test.mjs。

### BUG-1356｜凭据失效后无法清理，连接与快捷方式反馈失真（SWM-472、SWM-623、SWM-818、SWM-532）
- **触发与原因**　凭据失效后无法清理，连接与快捷方式反馈失真。
- **处理**　区分已保存和可用凭据，失效后可移除，订阅账号变化，连接和断开互斥，保留 Spotify 错误与快捷方式原目标。
- **回归锚点**　Bug241、Spotify 连接及快捷启动测试。

### BUG-1357｜设置搜索误入禁用项，隐藏场景仍绘制，字体不随用户选择（SWM-504、SWM-593、SWM-511、SWM-674、SWM-844）
- **触发与原因**　设置搜索误入禁用项，隐藏场景仍绘制，字体不随用户选择。
- **处理**　定位到前置开关和可用入口，修复导航焦点及菜单状态，隐藏时停绘，主要窗口使用应用字重资源，标题栏初始按钮直接读取主题前景色。
- **回归锚点**　SettingsJourneyTests、Bug641、SupporterRollServiceTests。

### BUG-1358｜引导与托盘热切换时机、菜单文本和系统配色失步（SWM-588、SWM-592、SWM-718、SWM-822、SWM-535、SWM-812、SWM-833）
- **触发与原因**　引导与托盘热切换时机、菜单文本和系统配色失步。
- **处理**　推迟全屏或熄屏引导，过滤滞后的关闭请求，保留标题下划线与选屏器，主题消息刷新调色板并避免重复应用系统材质。
- **回归锚点**　Bug393、主题与首次使用回归。

### BUG-1359｜不受信任的路径、资源号与启动登记判断错误（SWM-539、SWM-541、SWM-637、SWM-802）
- **触发与原因**　不受信任的路径、资源号与启动登记判断错误。
- **处理**　限制会话图标路径和解码大小，在音量锁外取图。启动目标限制为本地盘符或有效应用 ID，启动登记兼容带空格的旧项并按现用语言展示错误。
- **回归锚点**　Bug1359_LocalTargetsAndIconResourcesUseWindowsSyntax。

### BUG-1360｜临界亮度文字与轨道极性分裂，色值编辑中预览跳黑（SWM-513、SWM-523、SWM-526、SWM-597、SWM-819）
- **触发与原因**　临界亮度文字与轨道极性分裂，色值编辑中预览跳黑。
- **处理**　用相同亮度界限选墨色，拒绝内部空白，无效草稿保留有效预览并在离页时丢弃。三组色样支持焦点和双色选中环，补任务栏、Spotify 和高对比按压态。
- **回归锚点**　Bug1360_ValidateSolidInkAndRejectWhitespaceInsideHex、DisplayModes。

### BUG-1361｜滚轮撤销只回退一格，按压与性能状态滞留（SWM-624、SWM-658、SWM-770）
- **触发与原因**　滚轮撤销只回退一格，按压与性能状态滞留。
- **处理**　合并同一滑杆 500 毫秒内的滚轮事务，捕获丢失、禁用或隐藏复位，页面生存期内同步电源与性能变化。
- **回归锚点**　SurfaceEditHistory、SliderInputBehavior、GlassControlMotion。

### BUG-1362｜横竖方向偏好影响占用检测导致整条胶囊隐藏（SWM-499）
- **触发与原因**　横竖方向偏好影响占用检测导致整条胶囊隐藏。
- **处理**　贴靠时布局与 UIA 探测统一沿物理任务栏方向，保留独立浮窗的方向偏好。
- **回归锚点**　TaskbarMonitorPolicy、TaskbarOccupiedAreaProbe。

### BUG-1363｜语言或字体目录变化后字体框空白（SWM-873）
- **触发与原因**　语言或字体目录变化后字体框空白。
- **处理**　保留可观察字体集合和选择行，原地调整顺序、标签与新增移除条目。
- **回归锚点**　Bug1363_FontSelectorSurvivesRefresh 绑定真实 ComboBox 验证默认、可用与缺失字体。

### BUG-1364｜更新无法选择安装位置，直接改目录可能留下旧版
- **触发与原因**　应用内手动更新与启动更新共用静默命令行。手动运行安装包改盘时，原安装目录和自启项可能被遗留。未证实正常更新会强制回到 C 盘。
- **处理**　下载就绪后允许显式打开交互向导，保留安装范围和原路径。按相同范围的安装记录检查改盘，先引导卸载再重新检查，静默安装遇到异址不覆盖登记。设置和缓存留在用户目录。
- **回归锚点**　UpdateScheduleAndInstallPolicyTests、InstallerPrerequisiteTests、UpdateAlbumCardTests。

### BUG-1365｜开始菜单收起后胶囊仍被压住，点击任务栏短暂闪动
- **触发与原因**　独立停靠遇到拒绝重排的窗口时，只看 WS_VISIBLE 会将 DWM 已隐藏的菜单误作遮挡。对齐失败也可能让已就位的胶囊失去位置凭据，进而折叠并清空点击区。另有 Explorer 在首次重排后再次抬高任务栏的短时错序。原机是否同时触发这些路径仍待核实。
- **处理**　区分 DWM 隐藏与真实遮挡，监听前台窗口隐藏和合成退场。只有已显示、同一停靠绑定、同置顶带、实测位置、DPI 和裁剪均未变的胶囊才能延后重排。首显、换屏、移动和全屏继续走原保护。点击后仅在前两帧且 48 毫秒内补查层级，保留原有六次延时复核。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1365、TaskbarPopupRecoveryTests.Bug1365。离屏测试使用真实窗口及 DWM 隐藏状态，拒绝码由测试注入。

### BUG-1366｜水纹与极光的间奏预告及逐字高光在暗处变黑
- **触发与原因**　逐字高亮开启且允许连续动画时，间奏会用未唱颜色显示预告。配色算法把材质最亮区域的上界当成固定灰底，向黑色调整半透明预告和高光。即使灰底对比度合格，移至暗处也会几乎不可见。
- **处理**　仅在动态材质色板中按合成后的实际亮度计算，向不透明白色提亮到所需下限。保留已合格的颜色及未唱和已唱的区别。原有背景、封面取色、纯色及浅色纸面不变。
- **回归锚点**　KineticLyricViewportTests.Bug1366。覆盖水纹、极光、封面跟色、自定义色与柔和配色，检查中英预告、逐字刷色、暗部与高亮边界。

### BUG-1367｜汽水系统会话短断后底栏读取抢入重绘期
- **触发与原因**　系统播控结束后的 500 毫秒重绘保护仅约束了收藏读取。系统会话短暂消失后，独立源会在约 100 毫秒后尝试读取底栏。没有证据表明这是播放途中卡死的原因。
- **处理**　底栏定时器获取共享许可后复核保护剩余时间。未到期则释放许可，顺延读取，后续命令可延长保护。普通播放不增加固定延时。
- **回归锚点**　SodaMusicContentionTests.Bug1367。模拟会话消失和连续命令，验证不提前读取、不阻塞后续命令及保护结束后恢复轮询。

### BUG-1368｜纯色卡片深浅反转时歌词短暂融进背景，副行在中灰底偏淡

- **触发与原因**　切换纯色主题或跟随封面跨过明暗分界时，背景和前景同时反向渐变，过渡中对比度接近 1。副行画刷已做对比度保护，控件再乘一次透明度会让中灰底重新失去对比。
- **处理**　展开卡片、桌面卡片共同检查底色明暗和云粉文字效果。切换到另一种文字明暗时同时落定，同类颜色保留动效。纯色副行按实际底色和画刷透明度设置静止与入场终点的下限，隐藏、预告和退场仍可归零。
- **回归锚点**　Stage4FullscreenCardAndThemeTests.Bug1368。采样深浅过渡的 101 个位置，验证 256 级灰阶副行合成后的对比度以及 192 DPI 离屏样张。

### BUG-1369｜酷狗独立源在窗口读取挂起后可能一直显示旧曲目

- **触发与原因**　没有系统媒体会话时，独立源等待底栏无障碍读取返回。一次长时间未返回会卡住轮询，后面拿不到许可也无法清除旧曲。
- **处理**　独立源共用有时限的播放器读取，等待两秒后清掉过期曲目。底层调用退出前仍独占读取许可，争锁和一次普通空读保持原来的容错。
- **回归锚点**　KugouClockContentionTests.Bug1369。覆盖超时、取消、锁忙、单次空读、迟到释放和旧曲退场。

### BUG-1370｜网易云封面缩图失效后没有尝试可用的原图

- **触发与原因**　目录查询提前把原图地址替换成缩图地址。下载端无法找回原图，缩图返回成功但内容无法解码时也过早结束。
- **处理**　保留目录原始地址，图片加载时再请求缩图。缩图状态异常或内容不可解码时允许回退原图一次。重定向去重，沿用地址检查、体积上限和取消行为。
- **回归锚点**　ArtworkLoaderTests.Bug1370。离线响应覆盖缩图不可用、无效图片、已有查询参数、重定向和取消。目录查询本身查不到地址仍须单独排查。

### BUG-1371｜系统隐藏的全屏窗口仍可能让当前桌面的胶囊退场

- **触发与原因**　切换桌面或全屏所有者隐藏后，窗口仍可能保留可见样式和旧的全屏矩形。部分前台、弹窗所属窗口和游戏胶囊保持逻辑只看可见样式。
- **处理**　统一排除系统合成器已隐藏的窗口，保留原有同屏、最小化和前台判断。没有修改任务栏层级策略。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1371。离屏窗口覆盖前台弹窗依赖的全屏所有者，不能替代用户切换虚拟桌面的现场验证。

### BUG-1372｜粤语同一句有两份注音时，逐句择时可能混用带调和无数字写法

- **触发与原因**　同一行的两套音译已通过时间和同行序号匹配，数十毫秒的差异会让择优结果来回切换。带调音译写在翻译栏时还会盖住已有的普通注音。
- **处理**　任一网易云响应已带两份音译就保留两份候选。在汉字原文和两份逐字音节数量相符、带调候选各音节确有 1 至 6 声调数字时优先现成无数字注音。双语副行采用同一判断，保留真实翻译、单一来源、时间窗和预告顺序，不删调号或合成读音。
- **回归锚点**　NetEaseLyricMergeTests.Bug1372、Stage4LyricsAndFontTests.Bug1372。合成样例覆盖两路顺序、时间偏差、超窗、单响应、真实译文、型号和单路带调。

### BUG-1373｜酷狗已取到逐字歌词仍无进度，恢复播放后沿用长退避

- **触发与原因**　V2.0.22 记录显示已有歌名、歌手和歌词，时间轴连续空读。V2.0.23 已对正常歌手放开标题栏核验，但无滑块时仅识别按钮同层时钟，时间写在值字段时也会漏读。长暂停后首读落空仍可能沿用 15 秒退避。尚无反馈机窗口树，无法确认是哪一种情况。
- **处理**　核验播放控件和唯一时钟，补读按钮旁一层分组及时间标签的值。排除内嵌页和列表，矛盾时钟不再触发百分比回退。当前有效时长优先于同名旧缓存。无时钟恢复播放时重启快探，连续空读按探测起点计冷却，第三次仅记录失败阶段。无可靠锚点时不凭歌词伪造进度。
- **回归锚点**　KugouFooterScanTests.Bug1373、KugouTimelineRecoveryTests.Bug1373、MediaRecovery416Tests.Bug1373。模拟时钟布局、队列误读、同名时长、0/0 后恢复、六分钟暂停、长退避重置和只读状态。酷狗 20.1.75 实机仍待回测。

### BUG-1374｜常规封面检索落空后缺少补查，本机代理环境下 QQ 专辑图下载失败

- **触发与原因**　常规检索或网易云缩图与原图均失败后，QQ 的已有搜索建议仍可能命中同一首歌。本机代理把 QQ 图片域名解析为保留地址，通用图片下载器会拦截，出现歌曲命中却无封面的情况。
- **处理**　在剩余查询预算内使用歌名、歌手请求现有 QQ 搜索建议，详情须对应同一歌曲、艺人和已知发行版本。候选有歧义就放弃。仅固定 HTTPS 主机与专辑图片路径、限长字母数字 MID 的地址走现有无 Cookie、禁跳转的目录客户端。复用原有图片大小及解码限制，保留任意外部链接的地址检查。
- **回归锚点**　OnlineArtworkRecordingTests.Bug1374、ArtworkLoaderTests.Bug1374。覆盖错误专辑、同名歧义、取消、非目标地址和跳转。本机同一路径实查命中，解码得到 256 × 256 封面。

### BUG-1375｜汽水曲末切换期间后台读取争用，排队的切歌可能跨曲执行

- **触发与原因**　报告顺序为自然播完未续播，在 Melos 全屏卡片点下一首后双方无响应。专注与展开卡片共用切歌入口。自然换曲时系统会话短断可能在 100 毫秒后启动底栏扫描，曲末也能触发红心读取。会话恢复只拦截旧结果，未及时取消旧扫描。此前排队只确认播放器，切歌前未复核曲目、系统是否正在切换和按钮是否可用。上述问题可独立验证，原机双进程无响应尚未定位。
- **处理**　会话短断留出 500 毫秒，恢复或熄屏即取消旧扫描，未返回的调用继续独占访问位。暂停、切换及最后半秒不启动红心读取，延迟读取在锁外等候。上一首和下一首在排队后、发送前核验当前曲目和控件状态，不向明确忙碌或禁用的控件发命令。允许曲终且按钮有效时手动切换。不代替播放器续播，不补发。已拿到稳定新歌时省去一次冗余刷新。日志区分请求、系统或底栏派发、完成及排队耗时。
- **回归锚点**　SodaMusicContentionTests.Bug1375、Bug675，FavoriteSelectionBoundaryTests.Bug1375、Bug937，tests/focus-interface.test.mjs。覆盖自然换曲空档、失效取消、暂停与曲末、排队中换歌、禁用和可用状态、单击单发。原机仍需自然出现时的时间及诊断记录。

### BUG-1376｜汽水启动时底栏与收藏可能过早读取窗口

- **触发与原因**　先运行 Melos 再启动汽水。窗口能回应探活消息时，播放器页面仍可能在初始化。独立底栏与系统会话下的红心都能进入首次无障碍读取。3.5 秒是无快照或失败后的轮询间隔，不保证首次读取与启动之间隔了 3.5 秒。本机用正式版启动汽水 3.9.0 未复现无响应，首次窗口读取是否导致原机挂起仍缺证据。
- **处理**　共用进程启动时间和渲染窗口检查。新进程启动前 5 秒暂不读取，新出现或替换的渲染窗口至少稳定 1 秒，启动 Melos 前已运行满 5 秒的客户端可直接读取。按单调时钟计算剩余等待，不占用访问许可，不阻塞系统播控。仅对明确暂缓的被动读取安排复查，红心等待可取消，有时限和次数上限。命令、收藏写入和实际失败的读取均不补发。日志记录首次请求及返回耗时。
- **回归锚点**　SodaMusicContentionTests.Bug1376、Bug1375、Bug1367，FavoriteSelectionBoundaryTests。覆盖同时启动、旧客户端、时钟跳变、进程号复用、渲染窗口替换、红心连续暂缓、系统会话接管及息屏。候选未在真实汽水冷启动时复测。

### BUG-1377｜点击开始键后错过任务栏再次抬高和菜单退场时的恢复

- **触发与原因**　旧版记录到胶囊可见、裁剪未变而短时落在任务栏后方。按下时启动的两帧检查可能早于松开结束，高刷新率还会缩短覆盖时间。普通重排已排队时，后到的高优先级请求被合并掉。任务栏切换置顶状态且重排失败后，因安全条件暂不满足而折叠的胶囊还可能跳过菜单退出时的复核。反馈截图不能确定版本或长时间消失的原因。
- **处理**　只对命中任务栏且按下、释放属于同一次的点击，在原任务栏内松开时再次复核。前 48 毫秒至多查 12 帧，保留六次定时复核。同一绑定的排队请求可提优先级，旧绑定取消。只为已确认过位置且因重排失败的绑定保留重新测量机会，显示仍须重新通过几何、裁剪、宿主响应和全屏等检查。不挂接 Explorer 输入队列，不跨越可见菜单，不覆盖全屏。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug1377、TaskbarDeadlockAndAutoHideTests.Bug1377、TaskbarPlacementRecoveryTests.Bug1365。覆盖离屏真实窗口的左右裁剪、连续两次抬高、菜单层级、旧绑定、队列优先级、高刷时序与折叠后重新测量。仍需反馈机实测。

### BUG-1378｜浏览器前台打开开始菜单后，胶囊可能一直被任务栏挡住

- **触发与原因**　反馈为点别处后才恢复。离屏复现了其中一条路径。在相邻窗口拒绝重排时，V2.0.25 按整个外框判断遮挡，连已裁掉的边缘也会拦住胶囊恢复。只监听任务栏所属线程还会漏掉其他线程发起的桌面重排。菜单动画期间一次测量不稳也可能提前清掉重测资格。尚未确定反馈机命中了哪条路径。
- **处理**　仅在拒排后核对裁剪边界，普通最大化窗口无显式裁剪时核对可见边框。跨过多层窗口前复验，真实遮挡一像素也让位。沿用六轮短时复核，在这期间补收其他线程的桌面重排。同一绑定可在后续事件重测。先修复丢失的裁剪，再经宿主响应和可见性检查恢复，不强制置顶或夺取焦点。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug1378、TaskbarPopupRecoveryTests.Bug1378、TaskbarPlacementRecoveryTests.Bug1365。离屏真实窗口注入拒排，检查左右两侧、普通和置顶层、隐藏并丢裁剪、菜单展开及过期回调。另有跨进程通知对照。未操作真实浏览器或开始菜单。

### BUG-1379｜弹窗的裁剪外框吃掉空位，菜单动画后胶囊可能无法重现

- **触发与原因**　任务栏上方的窗口扫描按外框计算占用，未命中鼠标的浮层即使裁剪在任务栏之外，也可能占走最后一段空位。此前没有空位时，两次测量的可用区间即使都够宽，只要交集比期望宽度少一个像素，回到左、右或自定义位置的判断仍可能反复返回空。
- **处理**　占用扫描统一核对稳定的原生裁剪。实际命中、真实相交和裁剪不明仍按原规则让位。仅从空位恢复时允许一个物理像素的舍入误差，只使用两次独立探测都确认的交集。已有位置的搬移门槛保持不变。
- **回归锚点**　TaskbarOccupiedAreaServiceTests.Bug1379、TaskbarPlacementRecoveryTests.Bug1379。离屏覆盖水平和垂直任务栏、真实命中、部分相交、缓存复用、连续十次交替边界和只剩一像素的交集。

### BUG-1380｜窗口重排返回成功后，胶囊仍可能在任务栏后面

- **触发与原因**　设置窗口位置时，窗口过程可能在调用返回前再次改变顺序。原路径只看调用返回值，漏掉已经被任务栏盖住的胶囊。跨过多个拒排窗口时，原有参照窗也可能被新出现的菜单隔开。直接降到普通层最前方还可能越过可见菜单。
- **处理**　成功后复核当前绑定、任务栏可见性、层级及实际顺序。被重新盖住时只再取一次参照窗，避免连续争抢。受保护窗口前的最后一段顺序也要复核，拒排且有重叠时退让，不能把降层当成显示成功。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug1380、TaskbarPlacementRecoveryTests.Bug1380。离屏窗口在 WM_WINDOWPOSCHANGED 中再次抬高模拟任务栏，单次可恢复，持续抬高最多两次尝试且上报失败。另覆盖菜单插入和跨层退让。

### BUG-1381｜受裁剪的满屏外框影响任务栏显示，退出全屏时首轮重排可能丢失

- **触发与原因**　无标题窗口外框铺满屏幕、实际裁剪仅覆盖工作区时，原路径仍判为全屏。真正退出全屏时，胶囊尚在折叠，第一次重排被拒可能失去下一次快速重测的资格。
- **处理**　任务栏、桌面卡片及所属窗口共用覆盖判断。只有明确存在保留区域、稳定非空裁剪完全落在工作区内时，才排除外框误判。仍尊重真实全屏、独占状态与自动隐藏。系统菜单不借用全屏所属窗口。保留同一宿主的重测资格，仍须重新确认几何和裁剪后才能显示。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1381、Bug1365、FullscreenSuspensionPolicyTests。离屏验证工作区裁剪、延伸至任务栏、空裁剪、无保留区域和重新覆盖全屏。尚未在反馈者的浏览器上操作。

### BUG-1382｜Win11 居中任务栏上的自动胶囊贴着开始按钮，短句时向右缩

- **触发与原因**　BUG-802 为识别经典任务栏检查可见的原生任务带。Win11 居中任务栏也可同时保留 ReBarWindow32、MSTaskSwWClass 和覆盖整栏的 XAML 宿主。误判后按右端定位，仅左侧能放下时贴着开始按钮，左右都够宽时还可能换到右侧空位。
- **处理**　仅在可见的 XAML 宿主覆盖整栏时排除兼容任务带。副屏沿用最多六层的查找范围，父窗口也必须可见且覆盖整栏，防止把时钟或通知区内被裁切的子窗口误当成整条任务栏。保留经典主副栏、原生开始按钮和探测失败时的避让。沿用既有自动边距、宽度及手动选位，不迁移配置。
- **回归锚点**　WeatherTaskbarTests.Bug1382。离屏模拟 3840 像素、175% 缩放，左槽 10～890，宽 811 的胶囊修前起点 79，修后长短句均从 21 开始。初版只查直接子窗，模拟副栏第二层、第六层仍选错方向。补测 Win10 与 Win11 靠左及居中、100%～250% 缩放、两侧均可放、手动靠右、兼容开始按钮、经典主副栏及隐藏或局部的现代通知区。

### BUG-1383｜更换歌词时连接失败、来源关闭与无匹配显示相同，诊断摘要缺少取词记录

- **触发与原因**　歌名和时间轴正常，但自动与手动查词均无结果。两者共用来源设置和检索器。接口为继续尝试备用来源会把多种失败变成空结果，原摘要也不收歌词日志。原机在调整联网许可并重启应用后已恢复，缺少调整前的日志，无法单独归因。
- **处理**　按请求和来源隔离错误分类，只有最终无可用歌词时记录自动或手动查询结果。区分关闭来源、无适用来源、连接异常、超时、服务不可用及普通空结果。只允许固定来源名与结果码进入摘要，原始日志正文、歌名、异常信息和地址不进入该字段。保留本地歌词、授权范围、原超时、取消与备用来源，不增发请求。
- **回归锚点**　SongLyricsChoiceTests、SupportDiagnosticsTests、LyricSettingsJourneyTests 的 Bug1383 用例。模拟域名解析、访问被拒、并行来源、请求超时、HTTP 404、407、429、504、成功备用和三语文案，验证私密字段被拒绝。

### BUG-1384｜独占全屏时看不见胶囊，原位置仍可能拦截鼠标

- **触发与原因**　打开「全屏时保留胶囊」和「全屏时允许点击」后，部分游戏的独占全屏画面不合成桌面浮窗，窗口仍可能命中鼠标并显示移动光标。原机改用窗口全屏后可见。旧逻辑只看点击开关，未在独占状态下撤销交互。
- **处理**　系统报告独占全屏且覆盖胶囊所在屏幕时，自动胶囊及进入全屏的桌面胶囊取消拖动与播控按压，切回鼠标穿透并停下完整动效。退出独占时重新应用用户设置。保留不激活窗口的样式，不强制覆盖独占画面。
- **回归锚点**　CapsuleCardGestureTests.Bug1384_ExclusiveOverlayReleasesNativeInputAndNeverActivates 和 FullscreenCapsule_OptInRetainsOnlyConnectedTracksAndStopsWhenExclusive。模拟独占状态切换，在离屏原生窗口检查 WS_EX_TRANSPARENT、WS_EX_NOACTIVATE、暂停保留与断开收起。尚未实测独占游戏。

### BUG-1385｜最大化应用前打开开始菜单，胶囊可能在多层隐藏窗口后无法复位

- **触发与原因**　开始菜单重排任务栏时，原生调用可能返回成功而实际落点不同。紧邻任务栏的输入法、提示窗和桌面合成器暂时隐藏的窗口可能排成一串。旧逻辑把六次重排预算也当成核对层级的深度，可能看不到已在任务栏上方的胶囊，或连续两次请求同一个无效位置。本机后台采样有 17 个连续隐藏窗口，隐藏测试窗出现过返回成功与实际位置不符。尚未确认反馈机的具体窗口顺序。
- **处理**　把只读核对与实际重排分开。只隔着隐藏窗口且层级正确时不再移动。原请求未生效且邻居仍隐藏时，合并跨过连续隐藏窗口的尝试，复查窗口关系和遮挡，遇到真实遮挡仍让位。最多查 48 个位置，保留原来的六次回退上限。不改任务栏所属窗口、焦点或输入队列。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1385、TaskbarPopupRecoveryTests.Bug1385。离屏真实窗口模拟系统接受请求后落点偏移，验证普通与置顶、混合隐藏、再次核对不移动、裁剪与焦点不变。补查首尾窗口突然展开和过长链路。未在反馈机验证。

### BUG-1386｜从全屏打开开始菜单，胶囊重新显示后可能错过任务栏再次抬高

- **触发与原因**　开始菜单获得前台时，胶囊可能还按上次全屏状态折叠，前台事件无法启动短时复核。稍后清除全屏遮挡并异步恢复时只对齐一次，可能错过菜单动画中任务栏再次抬高。
- **处理**　仅在本屏退出全屏遮挡时记住当前停靠关系。重新测量、恢复裁剪、确认任务栏响应并重新显示后，沿用已有的短时层级复核，消费一次即清除。再次全屏、注销钩子或换宿主时不对旧窗口补显。不增加常驻轮询，不改变全屏保留和自动隐藏设置。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1386。离屏模拟胶囊先隐藏、重新测量和显示后任务栏再抬高，核对层级修复、焦点和裁剪。源码约束补查前台通知与显示回调的衔接，实机开始菜单动画仍待验证。

### BUG-1387｜开始菜单失去焦点后才真正隐藏，桌面与最大化应用都可能错过恢复通知

- **触发与原因**　视频显示桌面上打开开始菜单也会消失，菜单关闭后胶囊晚一些才回来。原前台变化探测约 64 毫秒后转去监听新窗口，旧菜单的隐藏与合成器隐藏通知一并解绑。如果实际退场晚于六次短时复核，下一次定位前就可能留白。视频没有窗口事件或版本信息，无法从画面单独确认原因。
- **处理**　对正在退场且还可见的独立系统菜单，暂留该窗口原有的两项线程限定通知。只接受同一停靠关系、同一窗口及对应的隐藏事件，收到后释放并触发原来的短时复核。两秒后不再接受，现有探测器负责释放，前台再次切换或注销时一并回收。没有新增全局监听或轮询。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug1387，覆盖迟到通知、过期、替换宿主、不同窗口和子对象。另在本机用不激活的离屏窗口，模拟 64 毫秒后切换监听、约 420 毫秒后隐藏，分别收到 Windows 的 HIDE 和 CLOAKED 事件。未操作真实开始菜单，待反馈机复测。

### BUG-1388｜手机确认 QQ 扫码后，电脑仍可能拿不到 QQ 音乐票据

- **触发与原因**　手机确认只说明扫码通过。V2.0.26 可以直接读取一次跳转返回的授权码，但拒绝 ssl.ptlogin2.graph.qq.com 的 check_sig，忽略中间跳转，也会漏掉仅对授权路径生效的 Cookie。旧版还会从无关地址或正文里提取同名 code 字段。反馈截图不能区分其中哪一步失败。
- **处理**　QQMusicQrLoginService 保持自动跳转关闭。校验 HTTPS、主机、端口及路径，分别允许签名确认和授权阶段最多三次受限跳转。只向原地址提交一次表单，不访问携带授权码的最终回调。按真实请求路径读取 Cookie，只有换票业务成功且返回音乐票据才接受，失败只记录阶段与类别。拒绝重复参数、错误来源、循环及中途失败时残留的旧票。
- **回归锚点**　QQMusicQrLoginServiceTests.Bug1388 覆盖直接回调、转义地址、路径限定票据、两阶段跳转、错误业务码、重放和伪造目标。离线应答，未扫码登录真实账号。

### BUG-1389｜贴左下角时缩放测宽与实际定位相差一道左边距

- **触发与原因**　水平底栏已确认左端空闲，定位能从零开始，但动画重测仍从预留边距开始计算长度。长句或固定宽度可能提前被压缩。
- **处理**　TaskbarWindow 的定位和可用宽度计算共用 ResolveCornerRange。仅贴角已开启、非拖动且安全槽容纳最小宽度时回收左侧边距。保持右端、开始键与占用区限制。
- **回归锚点**　TaskbarDeadlockAndAutoHideTests.Bug1389 覆盖五种缩放、关闭、过窄和左端被占用。FixedWidthLyricLayoutTests.Bug1389 用明暗两套真实控件核对画布宽度，可输出 192 DPI 贴角预览。

### BUG-1390｜菜单和任务栏之间夹着隐藏窗口时，降层可能越过菜单

- **触发与原因**　任务栏回到普通层、独立胶囊仍置顶，相邻窗口拒绝定位或已销毁时，仅凭相邻窗口不遮挡就使用 HWND_NOTOPMOST，胶囊会排到普通窗口最前，可能越过菜单。移动路径还可能直接判成功。
- **处理**　仅此类降层失败时先让到普通层底部，再复核绑定、任务栏和实际相邻窗口，按可用锚点恢复并核对结果。保留开始菜单退场后的短时复核，不抢焦点。测试先明确设置模拟任务栏的置顶状态，避免依赖其他置顶窗口是否存在。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1390 在离屏 Windows 窗口上模拟相邻窗口拒绝定位或消失，核对移动与纯重排的最终顺序。保留 Bug1140、Bug1380 和 Bug1385～1387。故障注入只验证该分支，真实开始菜单仍待复测。

### BUG-1391｜跨屏视频的控制浮窗获焦后副屏胶囊可能误显

- **触发与原因**　播放器覆盖两块显示器时，单屏控制浮窗获得焦点，原逻辑把已核实的播放窗口替换成浮窗所在的一块屏幕，误判另一屏未被覆盖。
- **处理**　DisplayMonitorService 把已校验的播放窗口客户区传回 TaskbarWindow，客户区不可用时采用窗口外框。保留同进程、同屏与系统浮层检查。
- **回归锚点**　TaskbarPopupRecoveryTests.Bug1391 对照跨屏和单屏、负坐标以及外框跨屏而客户区只覆盖一屏。尚无证据表明此前单个视频遮挡反馈属于此情形。

### BUG-1392｜QQ 扫码回调页面和换票应答存在多种格式，可能漏认新票或误认旧票

- **触发与原因**　BUG-1388 之后，授权页面可能先声明不含授权码的回调模板，后续才有实际结果。换票只比较前后第一项 Cookie，旧字段仍在时会漏掉其他名称下发的新票，旧字段被删时又可能把剩余的旧票当作新票。旧版可读的 musickey 或缺少 data 的纯 Cookie 成功应答也可能失败。均为离线可达分支，不能据此判断具体用户命中哪一条。
- **处理**　QQMusicQrLoginService 跳过未包含结果的合法模板，要求有效回调结果一致。保留 HTTPS、精确来源与跳转限制。优先采用有效业务应答中的音乐票据。仅当两层业务码明确成功时，才允许从实际请求地址可用的 qm_keyst、qqmusic_key 和 musickey 中读取本次新增的有效值，任何旧值都不能因改名或另一个字段被删而重新生效。保留服务端错误与无效结构的拒绝逻辑。
- **回归锚点**　QQMusicQrLoginServiceTests.Bug1392 覆盖模板、冲突、业务失败、不同票名同时存在、路径限定、新旧值、仅发 Cookie 和旧版 JSON 字段。修复前 20 个场景中有 11 个失败，修复后全部通过。真实授权与原反馈机验收分开记录。

### BUG-1393｜全屏胶囊的切歌提示会隐藏暂停和播控选项，设置里看不出原因

- **触发与原因**　游戏模式把「仅切歌时」和两种歌词布局放在一起。选择后暂停保留和鼠标操作均被屏蔽，搜索这些选项也只能跳回样式选择。两个独立全屏开关会互相隐藏，难以判断哪种场景生效。退出播放器后的断连收起仍属预期。
- **处理**　显示范围、显示时机和内容分开。游戏可以选切歌提示 4 秒，想暂停后继续操作可选「暂停也显示」并开启「允许鼠标操作」。从短提示切回常驻时恢复之前的布局和操作偏好。保留托盘和右键的游戏快捷开关、原全屏偏好和默认穿透。搜索旧名称会定位新控件，受限时先指向生效条件，不替用户修改选项。
- **回归锚点**　DesktopCapsuleTests 覆盖暂停和断连、旧设置、完整和单行重启后恢复、游戏与普通全屏隔离。SettingsSearchQueryTests 验证三语检索与前置选择。GameCapsuleVolumeTests 验证滚轮只响应允许操作的全屏胶囊，提示、独占、穿透、失联和切换音源均不调音量。

### BUG-1394｜设置侧栏的英文更新入口在默认窗口中显示不全

- **触发与原因**　旧版英文设置在离屏验收中出现 About & updates 尾字母被裁掉。导航项扣除图标、边框和左右留白后，系统回退字体的标题没有足够余量。原测试只测了内置字体。
- **处理**　调整导航栏宽度和两侧留白，搜索框与选中项同宽。保留更新角标的位置，收紧行间空隙，最小窗口里九项都能看到。
- **回归锚点**　SettingsTextLayoutTests.Bug165_NavigationLabelsFitWithAndWithoutTheUpdateDot 在三语、带或不带更新角标下增加系统回退字体的自然宽度检查。检查 720 × 496 英文和繁中设置，另验收 192 DPI 深浅色窗口。

### BUG-1395｜独立运行设置玻璃折射测试时资源加载失败

- **触发与原因**　单独运行选中块像素测试时，WPF 尚未注册 pack 协议，构造绝对地址抛出 UriFormatException。先运行其他 WPF 测试会掩盖此问题。仅在独立测试宿主中复现。
- **处理**　SettingsLensEffect 通过 WPF 的相对组件路径读取嵌入资源，加载后关闭流并冻结共享着色器。
- **回归锚点**　单独运行 SettingsSelectionLensTests.LensBendsLightFromInsideTheRimButLeavesTheCentreUndisturbed，校验边缘折射和中心像素。无需提前创建设置窗口。

### BUG-1396｜开始菜单收起，焦点回到 Melos 设置后胶囊仍可能被挡住

- **触发与原因**　DBG-044 的 V2.0.27 原机视频显示，设置没有最大化也会丢失胶囊。本机从设置用 Ctrl+Esc 唤起开始菜单，先记录到窗口仍可见且带命中区，但原位置命中任务栏，随后窗口隐藏、区域变空。焦点回到设置后本机自行恢复，未复现必须点桌面。代码另有可复现的漏洞。可见但不相交的相邻窗口可能接受重排请求却不改变位置，复核会重复使用同一位置。回到本进程或经任务栏中转时，旧菜单的隐藏事件也可能被提前解绑。失去有效裁剪后若没有挂起重测，点击不能触发恢复。
- **处理**　仅当顺序仍然错误且旧锚点不遮挡时，复核整段窗口关系后再尝试下一个位置。遇到实际遮挡立即让位。保留退场菜单原有的两项监听，收到通知、超时、重新打开、换宿主或注销时释放。先前有安全位置的胶囊临时失去裁剪时可重新测量，不能用旧坐标直接显示。诊断摘要按严格格式收录 dock.blocked 与 dock.recovered。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1396 覆盖普通和置顶窗口、可见和隐藏相邻窗口、连续回报成功但排序未变、点击区丢失与重新测量。TaskbarPopupRecoveryTests.Bug1396 覆盖焦点回到设置与晚到的菜单退场。SupportDiagnosticsTests.Bug1396 拒绝多余字段及任意文本。待原机鼠标点击复验。

### BUG-1397｜搜索关闭后点击原位无响应，窗口测量成功仍没有可点击区域

- **触发与原因**　DBG-044 在 V2.0.27 又收到设置窗开关开始、播放时搜索按 Esc 的两条人工记录。只有后者明确尝试了原位点击，不能混作同一次复现。日用日志中 6 次重排受阻后都记录了占位读取 InvalidOperationException。原实现枚举不到任务栏会主动抛出此异常，导致该次有效的 UIA 和命中样本也不能发布。旧日志没有调用栈，无法断定每次失败都来自此处。另确认 BUG-1396 的几何重测成功时会清掉重试资格，即便本次裁剪仍为空。动画改变尺寸时也会遇到同一问题。
- **处理**　枚举未到任务栏时从任务栏窗口反向复核前序窗口，丢弃原枚举结果。拒绝身份或位置变化、断链、循环、超限与读取失败。保留控件测量和遮挡校验。普通定位和宽度动画共用裁剪丢失处理，几何与裁剪分开恢复。首次丢失才启动限时复查，恢复中相同的有效空位也能通知重测。没有新位置前不开放旧点击区。诊断摘要只收录 dock.probeUnavailable 和 dock.probeRecovered 两个固定结果。
- **回归锚点**　TaskbarOccupiedAreaServiceTests.Bug1397、TaskbarPlacementRecoveryTests.Bug1396_EmptyClip、SupportDiagnosticsTests.Bug1397。离屏窗口在两次几何成功后仍能申请重测，未取得允许前窗口没有恢复旧命中区。原机开始和搜索两条路径均待复验。

### BUG-1398｜待机圆标展开为播放胶囊，覆盖移动后的开始按钮或搜索框

- **触发与原因**　打开播放器时，任务栏可在外框不动时重排。旧版可能按待机时的整段空位扩展动画。空位同时收回一端、放宽另一端时还会绕过二次确认。独立模拟中旧槽 [6,200) 第一次收到 [35,450) 就扩到 450。另有 175% 缩放取整后多占 1 px 的独立边界问题，不能单独解释大面积遮挡。
- **处理**　启用图标避让时，连接或切换来源先清当前任务栏的旧探测。等待新结果时限制在原生已绘制区内。横向居中任务栏读取可信的开始按钮边界，仅用于缩小可用区，忽略最左兼容代理。两端同时变化先让出被占用的像素，新空位经独立读数确认再扩大。横竖主轴在物理像素取整后都受当前槽长度限制。
- **回归锚点**　TaskbarOccupiedAreaServiceTests.Bug1398 覆盖左移和右移、同一缓存重复读取、真实与兼容开始按钮、负坐标副屏、旧窗口失效、待机转播放及 125% 和 175% 缩放。待反馈机核对实际按钮位置、歌词伸缩和点击。

### BUG-1399｜开始按钮挤掉旧位置后，有空位仍反复等待

- **触发与原因**　开始按钮在控件列表刷新前移动时，先选位置再裁短，会选到已经消失的左槽，或坚持等待被挡住的自定义居中点。测试中先前可用的左侧 [220,630) 被开始按钮占用，右侧 [1340,1720) 仍可用，两次测量却都返回空。居中点 400 被挤出 [12,200) 后也出现同一结果。
- **处理**　先按实时开始按钮边界缩减全部空位，再计算自动停靠、贴角和居中偏好。保留原始测量身份，反复查看同一记录不能当作两次确认。子窗口移动时先按可见按钮边界收窄已绘制区域，控件列表仍延后合并读取。
- **回归锚点**　TaskbarOccupiedAreaServiceTests.Bug1399 覆盖左槽消失与右槽可用、偏好点被覆盖、新旧探测区别。修前两例失败。192 DPI 离屏检查覆盖中英文、深浅色、宽窄胶囊与长短标题。真实系统菜单仍需单独复测。

### BUG-1400｜开始菜单或搜索关闭后错过快速恢复检查

- **触发与原因**　连续五次控件读取失败后，最长会等待 4 秒才允许重试，系统菜单退场的六次快速检查只持续 288 毫秒。在较慢的定位周期下，关掉菜单后仍可能多等数秒。
- **处理**　仅对等待恢复且已隐藏的对应任务栏，响应前台切换、菜单退场或任务栏按下，在已排队的复查里提前允许一次探测。500 毫秒内合并，保留连续失败次数、在途请求和其他屏幕状态。未发现控件时仍不开放未经确认的点击区。诊断摘要区分控件读取失败和控件列表为空。
- **回归锚点**　TaskbarOccupiedAreaServiceTests.Bug1400 模拟两块屏幕连续失败、唤醒、再次失败和成功。TaskbarPopupRecoveryTests.Bug1396 与 TaskbarDeadlockAndAutoHideTests.Bug699 核对事件回调只发起延后修复。SupportDiagnosticsTests.Bug1400 拒绝摘要附加字段。

### BUG-1401｜播放时退出开始或搜索，任务栏先恢复，胶囊仍可能等不到点击区

- **触发与证据**　DBG-044。V2.0.28-test.1 在 Win11 23H2、双屏扩展、主屏 175% 下播放时，用户实测鼠标点开始或搜索、Esc 后 5 秒仍未恢复。快捷键对照中，搜索期间任务栏从系统桌面层切到更高层，胶囊仍标为可见，实际点击命中 Explorer。控件读空后点击区被撤回。该次 Esc 后约 400 ms 恢复，不能据此关闭原报告。
- **原因与处理**　旧代码按隐藏标志决定是否唤醒，层级已回正时也可能只改顺序。前台回切可能早于任务栏归位，上一轮控件读取的晚失败会留下冷却，等值成功又可能不通知窗口。仅对受影响的停靠窗口在确认归位后重新测量，以归位时刻起算一次 560 ms 补查。等待中的同屏请求复用原调度器，晚失败允许一次复核，等值结果也通知。保留全屏退让、冷却限频和原裁剪安全条件。摘要仅列层级、点击区或显示阶段，不导出窗口标题。
- **回归锚点**　TaskbarOccupiedAreaServiceTests.Bug1401 覆盖双屏隔离、晚失败、同范围成功、撤销及更换宿主。TaskbarPopupRecoveryTests.Bug1401 约束前台与层级时序。SupportDiagnosticsTests.Bug1401 确认仅输出已知阶段。原机仍需分开核对鼠标点开始、搜索后按 Esc 的结果。

### BUG-1402｜开始和搜索抬高任务栏时，独立胶囊反复调层，退出后仍可能排在任务栏后

- **触发与证据**　DBG-044。Win11 23H2 搜索打开时系统将任务栏切到带 6，独立窗口仍在带 1。此时两窗都可有置顶样式，点击仍命中 Explorer。菜单关闭时前台可先返回。另用离屏窗口覆盖系统接受降层但置顶标志未变的情形。
- **原因与处理**　可选读取已加载 user32 的 GetWindowBand，只识别实测的 6 与 1 组合，不按编号大小排序。缺失或读取失败沿用常规位置校验。系统接管时不抢置顶，恢复普通层后对降层未生效先让位再重读相邻窗口。自绘最大化窗口无需标准标题栏，仍需 DWM 可见框在外、窗口稳定、未最小化且无冲突裁剪。真实全屏继续退让。
- **回归锚点**　TaskbarPlacementRecoveryTests.Bug1402 覆盖可选接口、注入升降层、真实离屏窗口、置顶标志未按请求改变、可见边缘重合 1 像素。

### BUG-1403｜系统菜单期间读空可能消耗重试，慢读或同位置回报无法唤醒播放胶囊

- **触发与证据**　DBG-044。实机见控件读空。模拟高层停留、旧回调晚到、500–800 毫秒探测与同范围结果，覆盖等待期间反复作废读、成功坐标相等却没有通知的路径。
- **原因与处理**　短时系统占用与普通读取失败分开。只保留几何匹配的健康样本，不续时间。降回时仅撤销本屏旧结果与退避，旧回调不能覆盖新一轮。无可用结果、等扩宽或失败后恢复时也通知。相同任务栏外框的重复变化等有效在途读取结束再尾查，不延后换屏、宿主重建或真实降层。普通失败不再叠加两段旧位置宽限。
- **回归锚点**　TaskbarOccupiedAreaServiceTests.Bug1403 覆盖多屏、长开、无历史空位、失败恢复、过期、换代、取消、降层前后的请求次序与慢探测。

### BUG-1404｜播放宽度改变的首帧可能压住移动后的开始或搜索

- **触发与证据**　DBG-044。播放时任务栏控件平移，缓存尚未更新就可能预留最终宽度。175% 缩放下 6 DIP 换算为 10.5 物理像素，原取整只留 10。离屏子窗和负坐标验证左侧收窄与右侧避让。
- **原因与处理**　每次布局和动画首帧均拿实测开始与搜索边界限制已确认的空位。只收窄，不凭空制造另一侧空间。裁剪保留原样本身份，扩宽仍需独立新证据。安全间距向上取整。仅放宽按钮和输入框的有效宽度。控件树瞬变时丢弃整次结果，在后台限重读一次。枚举漏任务栏时从实际任务栏向上最多 512 窗，双遍核对，普通层链接变化再读一次，环路、超限仍失败。
- **回归锚点**　TaskbarLiveButtonTests.Bug1404、TaskbarOccupiedAreaServiceTests.Bug1397 和 Bug1404 覆盖 100% 至 175%、双屏、隐藏搜索、移动按钮、假扩张、长窗口链及中途变更。

### BUG-1405｜播放时歌词测宽改变占位状态，菜单降层晚于前台返回时容易错过恢复

- **触发与证据**　DBG-044。用户报告播放时鼠标打开开始或搜索，Esc 后 5 秒仍无胶囊，暂停可恢复。旧代码测歌词宽度也调用完整定位和探测流程。已有快捷键采样见前台领先任务栏，未复现 5 秒长空白，不能认定每次均经历 4 秒退避。
- **原因与处理**　测宽只读上次确认的同屏空间与当前按钮边界。系统接管期间停止长度动画，保留最后一次尺寸请求，真实几何失效、全屏与自动隐藏仍撤回。渲染回调只排队。恢复后重新核对层级、剪裁与显示。短时跟查有上限，副屏全屏也保留低频恢复。拖动控件期间即时收窄，昂贵探测延后合并。扩宽确认独立于显示复核。诊断只记录固定阶段及退出时 Melos 是否在前台。
- **回归锚点**　TaskbarBandElevationRecoveryTests.Bug1405、TaskbarPopupRecoveryTests、SupportDiagnosticsTests.Bug1405。待原机分别验证鼠标开始、搜索、非最大化设置仅激活与原地切页，不能用快捷键结果替代。

### BUG-1406｜只留浮动胶囊时，全屏滚轮可能失效，切换音频设备后残留旧读数

- **触发与证据**　FEAT-049 集成检查。关闭任务栏胶囊仍可保留桌面浮动胶囊，全屏时若允许操作，原回调会拦下滚轮后因任务栏关闭而退出。切换默认设备时只清理了任务栏上的反馈，旧音量还可能多显示约一秒。代码路径和离屏验证，未在真实游戏中复现。
- **原因与处理**　以当前窗口归属判定是否受理滚轮，保留的独立浮动窗口不受任务栏开关影响。失效、已被替代、息屏或不允许操作时不受理。音源或默认设备变化同时清理两类全屏窗口及待处理的反馈。
- **回归锚点**　GameCapsuleVolumeTests.Bug1406 与 FullscreenWheel 覆盖关闭任务栏、换窗、拒绝滚轮、清除旧读数和鼠标穿透。

### BUG-1407｜应用图标挤占横向任务栏时，能放下唱片的窄空位也会收起胶囊

- **触发与证据**　DBG-055。Win10 用户反馈 V2.0.28 打开微信后胶囊消失。模拟经典任务栏的搜索、应用、天气与托盘组合，增加一个 48 像素按钮后，两侧之间仍有 20 像素，旧版扣除间距只剩 8，按胶囊整高门槛隐藏。其他软件新建、合并或关闭任务栏按钮也会改变同一组边界。仅切换已存在且位置不变的窗口未触发，原机尚未验收。
- **原因与处理**　先按实测障碍与物理间隔确定安全范围，再分配通常的 6 DIP 留白。缩小时即时让位，扩张须两次独立测量确认，不把同一缓存或动画当新证据。保留屏幕边距和开始、搜索的即时裁剪。允许显示封面时，窄到放不下其他组件就只显示唱片，最小 18 DIP 外框配 16 DIP 唱片。可用空间更少则让出点击区，恢复时使用完整字号、封面和原宽度请求。副屏全屏时，可见任务栏仍处理图标变化与收窄后的恢复，同屏全屏与自动隐藏照旧。
- **回归锚点**　TaskbarRecordSpaceTests.Bug1407 覆盖 100%～200% 双向逐像素收放、缓存重复、临界无位、开始与搜索、组件改序、待机、隐去封面、固定与自动宽度、跨歌字号及唱片中心命中。Rc5UserReportsRegressionTests 校验全屏时按当前任务栏覆盖情况延后刷新。

### BUG-1408｜设置里的深色开关悬停时，白色滑块和轨道边界变淡

- **触发与证据**　FEAT-031 设置 test.15。开启深色玻璃后悬停已打开的开关，最亮色标 `#A8BDDB` 与白色滑块的计算对比度只有 1.91∶1。关闭的轨道还会透出底色。调色板与离屏画面均可核对，未在用户日用环境实测。
- **原因与处理**　常态与悬停用了不同亮度上限。主窗和独立设置窗共用不透明开关轨道，保留滑块的位置、按压与回弹。深色悬停最高亮度的色标改为 `#7F96B6`，与白色滑块的计算对比度为 3.03∶1。高对比度沿用系统色。
- **回归锚点**　`SettingsFirstLookTests.Bug1408_SwitchThumbRemainsDistinctAtEveryHoverStopAndOnSolidSurfaces` 检查深浅、玻璃和纯色的开关两端及全部悬停色标。另检查选中、悬停、按下和禁用文字。运行时复看快捷菜单、歌词开关以及独立设置窗。

### BUG-1409｜任务栏上方的系统窗口可能让胶囊一直排在任务栏之后

- **触发与证据**　DBG-055 在 V2.0.29 仍能被空白处点击和右侧图标触发，不能只检查可用宽度。DBG-044 也有菜单收起后要点桌面才回来的报告。离屏真实窗口重放相邻系统窗口和被忽略的排序请求，旧路径会将不同窗口层级的窗口当作插入参照，或只移动到正确坐标就判定成功。层级切换为模拟输入，反馈机具体路径待查。
- **原因与处理**　任务栏和胶囊都在桌面层时，复查相邻窗口是否仍是另一系统层的边界，只在本层寻找合法位置。任务栏再次升层时等待，邻窗失效只重读一次。可调整大小的窗口要连续两次证实可见边框与任务栏没有交叠。实际覆盖的同层菜单、全屏应用和其他窗口仍然优先。移动后回读真实顺序，不能凭坐标清除重试。
- **回归锚点**　TaskbarShellReturnTests.Bug1409、TaskbarPlacementRecoveryTests 覆盖普通与置顶、层级切换、相邻窗口退回本层、遮挡、裁剪和只移动不排序。保留 BUG-1407 在确实放不下时的避让。

### BUG-1410｜点击任务栏或关菜单后，迟到的窗口变化会让胶囊消失或点不到

- **触发与证据**　DBG-044、DBG-055。Win11 22631 实际窗口受控重放，在短期检查结束后改变本程序窗口顺序、清空可见区域或两者同时发生。暂停常规位置计时以分离恢复机制，V2.0.29 在延后约 870 毫秒注入的 15 项中均未在第二次采样前恢复。另可单独模拟位置和顺序正常、封面仍然点到任务栏。未据此推断反馈者系统的唯一病因。
- **原因与处理**　按下和松开、菜单收起与实际归位后均核实顺序、可见区域和封面中心命中。收到本窗迟到的位置或裁剪变化只投递合并检查，修复自身不再递归。作废失效的裁剪缓存，重新计算合法位置。仅在可呈现且层级和裁剪核实、封面仍命中任务栏或确认窗口仍在穿透时才恢复输入与绘制，遵守自动隐藏、拖动、全屏和其他窗口的遮挡。长菜单沿用已有计时器。诊断摘要只记录阶段、层号、耗时、次数和结果类别。
- **补测**　快速切换前台可以推迟命中检查，检查结束后才出现的穿透也可能没有位置变化。分别在待机、播放、暂停时重放一次切窗、连续切窗及按下约 1.84 秒后才出现的穿透。补修前 9 项第二次采样都命中任务栏，其中迟到的 3 项在稳定采样时仍未恢复。现将本窗口的扩展样式变化纳入同一个合并队列，复查时读取实际穿透位，恢复输入不依赖下一次点击。
- **回归锚点**　TaskbarShellReturnTests.Bug1410、SupportDiagnosticsTests.Bug1410 及 TaskbarPopupRecoveryTests。补测有常规计时的隐藏、快速重排、延迟变化和单独穿透，检查回到封面、可展开资格、不抢前台和稳定后无多余重排。原机仍需分别验证空白、左右图标、开始、搜索和快速设置。
- **再验证**　动画和图标待测期若错过唯一一次样式变化，曾在 2.39 秒后仍命中任务栏。现由已有位置计时补查真实扩展样式。确认封面被托盘挡住而没有穿透时，安全重测后重写一次裁剪。纯文字的透明间隙不视作消失，别的程序遮挡不越层。普通成功点击不冲掉最近的失败，摘要分开保留系统占用、异常和恢复，增加固定前台类别、置顶标志和占用总时长。

### BUG-1411｜切视频时声音短断，任务栏胶囊可能闪回待机

- **触发与证据**　DBG-058。用户在 V2.0.28 和 V2.0.29 观察到切条时短暂失声才闪。离屏重放播放、断开、同源空标题和新标题，直接呈现断开会清掉封面和文字，默认只剩黑胶。原视频来源与选源方式未知。
- **原因与处理**　真实媒体状态和音量立即更新。可见任务栏短暂保留原画面，通常为 750 毫秒，停止进度、旧曲输入和拖动，连续空读不续期。同源空标题仍有封面时也保护画面，同源恢复不重置任务栏图标占位缓存，实际换源仍重测。已获准自动跟随的网页确实无声时先释放，间隔 350 毫秒最多复查两次，只为该过程预留探测、原有 1 秒接入确认及调度时间。手选网页沿用原断开宽限。撤权、切源、全屏遮挡、息屏或关闭及时结束。
- **回归锚点**　TaskbarTrackGapTests.Bug1411、MediaSourceSelectionTests.Bug1411 覆盖 192 DPI 深浅色交接帧、旧封面空标题、换源重测、暂停、撤销权限、旧命令与过期回调、更新提示、息屏及异步探针。待原机按连续有声和切条短断分别复测。

### BUG-1412｜独立播放器一次空读可能让任务栏退到待机数秒

- **触发与证据**　DBG-060。已确认 V2.0.29 和网易云音乐。歌曲仍在播放，胶囊周期性只剩唱片后自行恢复。仅凭截图无法排除任务栏空间短暂收窄。模拟读数确认网易云同一读取器短暂读不到曲目就会清缓存，下一次常规读取要等 2 秒。
- **原因与处理**　同一有效读取器短暂空读，或同进程且创建时间相同的标题回退遇到暂时无法核实的音频时，立即撤销操作，只保留当前曲目的封面和歌词，按原性能档最多复查两次。任务栏等候 750 至 1132 毫秒。第三次空读、曲目标识变化、息屏、暂停或退出清理。读取异常仍会退避，可用同一窗口的有效标题和已核实音频接管，不推测进度。超时后遵循用户的待机或完全隐藏设置。
- **回归锚点**　NetEaseMediaProviderTests.Bug1412 经过 FinalizePublishDisplay 实测空源发布，修前缓存只剩 0 项，修后只留当前曲目，覆盖同曲恢复、同名异曲、暂停、连续空读、退出及息屏。TaskbarTrackGapTests.Bug1412 验证四档计时与完全隐藏。现场原因仍需原机验证。

### BUG-1413｜全屏胶囊收到鼠标消息后，暂停按钮仍可能没有响应

- **触发与证据**　向离屏自动胶囊的暂停按钮发送一次按下和松开，实际光标停在窗外。音量提示可见，窗口收到两条消息，原版 WPF 没有触发点击。修复后歌词和完整样式均只发出一次暂停请求。尚未在反馈人的游戏和播放器中验证。
- **原因与处理**　全屏允许操作时，用窗口消息自带的客户区坐标核对按钮。按下和松开命中同一按钮后异步执行原有操作，发送前再次核对前台、来源、录音、播放状态和操作权限。保留鼠标穿透和独占全屏限制，不捕获鼠标、不激活窗口。
- **回归锚点**　GameCapsuleTransportTests.Bug1413 覆盖音量提示期间暂停、播放、上下曲，移出、取消、换歌、换源、状态先变和禁用操作。GameCapsuleVolumeTests 继续核对滚轮和穿透。
- **补测**　全屏浮动窗尚未撤回时，原输入可被不覆盖该屏的前台受理。现从按下到投递均核对可见光标和全屏归属，原生与 WPF 入口采用相同条件。按住容许系统拖动阈值内的轻微抖动，松开仍需命中原按钮。离窗、进入其他按钮或切换前台会取消，丢失松手消息后无按键滚轮可清掉残留。

### BUG-1414｜同一应用有多个会话时，暂停可能走到播放器不支持的命令

- **触发与证据**　同一来源有多个会话，用户所选会话正在播放且只支持播放暂停切换。原多会话分支直接发送专用暂停命令，绕过了对可用控件的判断。通过选路测试和调用点检查确认，未绑定具体播放器。
- **原因与处理**　仍只操作原选中的会话。专用命令不可用、支持切换且播放状态明确相反时，才改发一次切换。保留的会话可能回报旧状态，不据此判定操作已经成功。切歌仍走原路径。
- **回归锚点**　NativeMediaTransportTests.Bug1414 覆盖原会话、同源其他会话、仅支持切换、无目标和旧状态判断。
- **补测**　QQ 音乐和 Spotify 本机回退保留的会话可能仍报告旧状态，导致未发命令便返回成功。直接回退和多会话现在共用投递判断，发送前复核选择。状态冲突时只试目标命令，被拒就返回失败，不再补发切换。NativeMediaTransportTests.Bug1414_DirectFallback 覆盖拒绝、换源和切换限制。

### BUG-1415｜网易云缺少总时长时，合并歌词可能丢掉系统提供的真实播放位置

- **触发与证据**　系统报告同一首歌已播放 12 秒但没有总时长，本地读取到录音和歌词，时间为零。原合并返回零，歌词停在第一行。这条路径不能证明特定客户端的版本或权限异常。
- **原因与处理**　只有唯一系统会话、曲名和歌手一致、录音标识有效、播放状态一致且时间戳新鲜时才保留系统位置。新录音需要新的时间证据。重复采样不延长旧时间戳。无时长仍不显示进度条，也不开放拖动。
- **回归锚点**　NetEaseRouteTests.Bug1415 覆盖真实位置按倍速换行、重复采样、同名换录音、延迟到达的封面和歌词回调、多会话、无效时间、仅有窗口标题和本地时钟恢复。
- **补测**　NetEaseRouteTests.Bug1415_UnknownDurationAlone 在有无本地读取器时分别验证无总时长但有系统位置仍可换行。两端都失去位置后不沿用旧时间。

### BUG-1416｜实际贴角时，右键菜单选择材质没有说明背景为何仍然隐藏

- **触发与证据**　DBG-062。任务栏左下角有可用空位并启用贴角后，右键菜单的四个材质按钮能切换选中项，背景仍按贴角设计隐藏。设置页有解释，快捷菜单没有提示。该行为可重现，尚未确认反馈者是否启用了贴角。
- **原因与处理**　菜单区分保存的材质和当前实际生效的位置。仅在胶囊已贴角时显示取消贴角的入口，选择材质不会自行移动胶囊。显式取消时只关贴角，保留材质、浓度、边缘光和其他偏好。设置页说明关闭选项的位置。
- **回归锚点**　QuickPanelTests.Bug1416 校验角落被占、实际贴角、逐项选择和显式退出。隔离窗口重放四种材质并检查可见性和保存的不透明度，复看 192 DPI 简中、繁中、英文深浅色菜单。
- **设置预览**　原预览忽略实际贴角。沿用目标屏幕上报的布局状态，只在实占左下角时隐藏预览材质和边缘。设置仍保留原材质，角落被占或关闭后恢复。SettingsPersistenceServiceTests.Bug1416 配合真实设置页、目标屏和 WPF 胶囊联动验证。

### BUG-1417｜读取应用音频状态失败会被当成静音

- **触发与证据**　DBG-058、DBG-060 的短断排查。音量锁占用 750 毫秒、音频端点枚举中断或扫描失败时，空集合可能导致已播放网页被误判静音。网易云窗口标题兜底也会读音频活动。该故障能在受控条件下触发，反馈机是否遇到尚不确定。
- **原因与处理**　区分实际静音和暂时无法核实。仅已核实播放且仍获准的同一网页可以等待一次正常复查，设 4 秒上限。权限撤销、暂停、过滤或新来源不能靠未知状态接入。网易云标题兜底不等待音量锁，不从未知结果推断暂停或播放位置。
- **回归锚点**　MediaSourceSelectionTests.Bug1417、PlayerPresenceProbeTests.Bug606、AudioRefreshTests.Bug692 覆盖锁竞争、部分端点、真实静音和选择权限。

### BUG-1418｜任务栏按钮已经能命中，繁忙时点开卡片仍可能失败

- **触发与证据**　排查 DBG-044、DBG-055 时，隔离宿主出现两次封面已命中但展开检查被拒。受控阻塞本进程 UI 线程 154、186、220 毫秒均可复现，Explorer 已答复，恢复执行时答复已超过 120 毫秒有效期。
- **原因与处理**　旧逻辑只在未答复时复查。答复排队过期后，若请求仍有效且宿主未换，使用原有的一次重试机会重新取证，仍受 500 毫秒总时限和 120 毫秒新鲜度约束。过期回复、换窗、取消和系统无响应均不能授权展开。
- **回归锚点**　SettingsActivationGuardTests.Bug1418 和 TaskbarDeadlockAndAutoHideTests。三种短时阻塞复查通过，620 毫秒仍拒绝。仅验证展开前的宿主条件。

### BUG-1419｜右侧通知区域扩张或溢出面板消失时，任务栏可能暂用旧边界

- **触发与证据**　DBG-055。离屏 HWND 模拟右侧 TrayNotifyWnd 左移，原同步读取只限制开始与搜索。经典溢出面板在栏外，未获焦就关闭时可能没有对应前台变化。未证实反馈用户使用了该面板。
- **原因与处理**　同一横向任务栏的可见通知区域只可从已有安全区中扣除占用，给图标保留一个物理像素。空白增加仍等占用探测确认。只认同一进程和屏幕且窗口类正确的独立溢出面板，按下、匹配的松手或隐藏时请求原有复查，不提升系统层级，不从整条任务栏推断可用空位。
- **回归锚点**　TaskbarLiveButtonTests.Bug1419、Bug1404_RealStartAndSearchChildrenProtectTheFirstExpandedFrame、TaskbarShellReturnTests.Bug1409。覆盖负坐标、镜像位置、隐藏通知区、错误进程和线程、空区、扩张及层级变化。

### BUG-1420｜系统菜单停留较久后，单独到达的本窗变化未唤醒胶囊

- **触发与证据**　DBG-044。V2.0.29 在 Win11 26300 的诊断中，进入系统层与观察到归位的记录相隔约 8 秒，缺少菜单收起时间。Win11 22631 受控重放将等待状态分别设为 8、1、8.2 秒，停用常规位置和全屏轮询，单独清空测试窗口的区域。补修前 3 次首次采样均显示窗口可见、顺序正确，但区域为 0×0，命中任务栏。重放没有改变真实系统层。
- **原因与处理**　等待归位期间过滤了本窗的原生通知。改为只投递合并检查，派发后重新读取实际层级。系统仍在占用时继续等待，归位后重新测量，不激活、不覆盖应用底边。每轮分开记录已识别的系统浮窗和普通前台的隐藏或遮蔽通知、收到通知时的相对毫秒数及下一次读层的间隔。通知不证明菜单确切关毕时刻。
- **回归锚点**　TaskbarShellReturnTests.Bug1420、SupportDiagnosticsTests.Bug1420。覆盖跨任务栏、重复隐藏、两个信号同时到达、计时耗尽后归位、重入与诊断白名单。相同窗口重放的 3 次首次采样均恢复绘制、封面命中与卡片锚点，不抢焦点。

### BUG-1421｜图标重测期间丢失裁剪会把原有胶囊暂时收成零宽

- **触发与证据**　DBG-055、DBG-044。借用已有的 400 毫秒任务栏动画探测冷却，配合按钮变动标志与本窗区域丢失，在 Win11 22631 真窗口受控重放。仅等待重测时播放、暂停、待机均可见。同时清空区域后，修前 3 种状态均在 117 至 122 毫秒采到不可见、0×0、命中任务栏，约 1.2 秒后自行恢复。不能由该重放断定用户现场发生了同一组事件。
- **原因与处理**　失效的原生区域缓存和上次实际绘制边界一起被清空，图标位置尚未确认时安全范围只能取零。原生缓存仍立即作废，另保留上一次实绘区和已核实空位的交集，作为下一次绘制的上限。必须仍在同一任务栏、同一宿主、同一屏幕坐标、缩放与方向，且再次扣除实时按钮占用。绘制、失去定位依据或重新绑定时即清除。不能靠旧边界恢复输入、扩张或跳过原生写入。
- **回归锚点**　TaskbarShellReturnTests.Bug1421、TaskbarOccupiedAreaServiceTests.Bug1398。覆盖切屏、缩放、移位、竖栏、空位被占用及当前区域缺少实绘证据。修后 3 组对照及 3 组叠加故障均通过，播放与暂停保持 436×63，待机保持 86×63，重测期间未越过原边界。

### BUG-1422｜设置窗口将「应用主题」按钮判成拖动区域

- **复现**　DBG-063。V2.0.29 和 V2.0.30-test.1 的鼠标反馈。离屏 FluentWindow 在按钮中央返回 HTCAPTION，键盘可达。
- **原因与处理**　标题栏先把叠放的按钮当作拖窗区域。仅当同一窗口的按钮可见且接受输入时，按控件实际屏幕边界返回 HTCLIENT，保留空白拖动及原生标题按钮，关闭窗口时解除监听。
- **回归锚点**　SettingsAppearanceInputTests.Bug1422。真实窗口中心、内边距、空白、禁用、缩小及未激活状态和三枚原生按钮命中，Enter 只派发一次。未在反馈机上点击。

### BUG-1423｜浅色「关于与更新」产品标识不可见

- **复现**　DBG-065。实图显示浅色页标识消失。原蒙版由设置窗口动态提供，独立视图未拿到图源时没有可见像素。反馈机的具体加载顺序未知。
- **处理**　改用内嵌图标中最大帧的透明轮廓，按主题主文字颜色着色。冻结并复用高分辨率图像。
- **回归锚点**　SettingsAppearanceInputTests.Bug1423 和 SettingsContrastStateTests.Bug349。192 DPI 浅、深、再浅，检查像素、前景与中英文产品信息。

### BUG-1424｜鼠标点击设置导航后出现白色边框

- **原因与处理**　DBG-066。鼠标点击也能使 IsKeyboardFocused 成立。导航保留选中底色与原有轻描边，额外的键盘提示改由 FocusVisualStyle 绘制。
- **回归锚点**　SettingsAppearanceInputTests.Bug1424。检查模板、192 DPI 深浅色键盘焦点和文字可读性。

### BUG-1425｜胶囊接触光越过圆角后被任务栏窗口的矩形边界切断

- **复现**　DBG-064。指针靠近两端时，接触光超出轮廓，边光仍按整条任务栏的可绘范围扩散。
- **处理**　贴在任务栏的接触光、轮廓和移动光效按实际胶囊形状限制绘制，保留脱离任务栏时需要的外部空间。
- **回归锚点**　FixedWidthLyricLayoutTests.Bug1425。深浅两种前景下检查边缘高亮和角落透明像素，核对缩放及停靠切换。待反馈机复测。

### BUG-1426｜没有媒体时重测任务栏空位，唱片短暂跑向开始按钮

- **复现**　DBG-068、GitHub #50。反馈的 Win11 25H2 视频未上传。Win11 22631 下用 4K、175% 的真实窗口受控重测，待机唱片横坐标从 20 跳到 300 再回来。12 轮采样修前 317 次偏移，修后 0 次。不能由此认定原机触发链完全相同。
- **原因与处理**　重测期间重复扣掉已保留的内边距，厚度变化时又可能先以预设的整条宽度居中。只复用同一停靠关系、旧绘制区和当前安全区交集内已核实的边距，重新适配厚度时保留待机横向宽度。不得由旧绘制区扩大可点击范围。
- **回归锚点**　TaskbarShellReturnTests.Bug1426、CapsuleCoverTransitionTests.Bug1426。覆盖贴角、正常停靠、原生区域丢失、按钮占位与厚度重排。

### BUG-1427｜明确选择封面取色仍使用固定强调色，贴角时预览和实物有差别

- **复现**　DBG-062、067、GitHub #50。实图中设置预览有色，实际停靠在左下角。另用合成红、空、蓝封面和固定强调色重现主色不更新。没有在反馈者的 QQ 音乐上独立复现。
- **原因与处理**　显式选择封面取色时，实际胶囊和预览均从当前封面提取主色。封面暂失时清掉旧色。隐藏背景的贴角胶囊在预览中说明原因，允许用户显式恢复背景。
- **回归锚点**　CapsuleCoverTransitionTests.Bug1427、SettingsPersistenceServiceTests.Bug1427。覆盖固定强调色、封面变化、缺图与贴角选项保持。

### BUG-1428｜更新失败后重试可能继续使用已过期的下载信息

- **触发**　复核 GitHub #7、#8。旧提示中的版本、下载地址或可用更新可能已经改变。取消重新检查时原失败状态也需要保留。
- **处理**　重试先重新读取并校验正式清单。同版本用新的已核实信息，更高版本重新交给用户选择，需要手动下载时保留页面入口。取消、离线和无可用版本分别处理。
- **回归锚点**　UpdatePackageRecoveryTests.Bug1428。8 种模拟清单与重试结果，未触发真实安装。

### BUG-1429｜任务栏频谱会跟着其他程序响动

- **复现**　GitHub #44。原胶囊和独立浮层一起读取设备混音，游戏、浏览器或通知可在暂停歌曲后带动任务栏频谱。
- **处理**　多屏停靠胶囊共用单独的播放器采样器。只接受当前播放且能确认唯一进程的支持来源，切换、暂停及断开清除旧帧。无法单独采集时保持静止。其他音效、浮层和专注模式沿用各自的采样路径。
- **回归锚点**　TaskbarPlayerSpectrumTests.Bug1429、PerfAlignmentAndCommunityPrTests.Bug1429、FocusPlayerAudioTests。合成频带验证双屏、换源、5 Hz、息屏、设备变更和关闭。未实测不同声卡的混合播放。

### BUG-1430｜系统与应用明暗不同时，任务栏缺少单独的系统样式

- **触发**　FEAT-008、GitHub #20。Windows 的任务栏和应用可以采用相反明暗，强调色、透明和动画偏好也能各自改变。
- **处理**　任务栏可单独跟随系统样式，默认关闭。按系统明暗、强调色、透明、动画和高对比度更新，合并通知并在关闭时退订。保留手动材质、色值与动效，选择手动材质即恢复，独立桌面和全屏副本不变。
- **回归锚点**　TaskbarSystemStyleTests.Bug1430、TaskbarForegroundSamplingTests.Bug438。受控输入覆盖通知、资源回收、相反明暗、重置和贴角，192 DPI 中英文离屏验图。未更改用户的 Windows 设置。

### BUG-1431｜搜索「其他显示模式」找不到原来的切换入口

- **复现与处理**　GitHub #10。原抽屉已由顶部选择器替代，旧搜索词却仍指向任务栏分组。将简中、繁中和英文旧词定位到编辑选择器，聚焦当前项且不改变原选择。具体编辑项保留跨页导航。
- **回归锚点**　SettingsEditorSearchTests.Bug1431、SettingsLyricsAndThemeSearchTests.Bug305。覆盖三种编辑对象、无上下文和副屏、游戏胶囊目标。

### BUG-1432｜Spotify 快速连切时旧文字停留过久，到图后歌词与标题再次闪空

- **触发**　GitHub #45、#46，补充 BUG-757、927。实际等待上限为 450 毫秒，等待期间逻辑曲目已更新。到图或超时的那一帧仍可能从全透明重新开始，播放器迟交封面时可能缺下一次通知。
- **处理**　同来源视觉等待改为最多 150 毫秒，连续切歌不续期，显示最新标题时跳过二次淡入，保留新曲播控与进度。复用已有一次性封面复核，只更新同一会话和同一曲目、歌手、专辑的缩略图。切换来源、切离任务栏、卸载或断开即结束等待。
- **回归锚点**　FixedWidthLyricLayoutTests.Bug1432 与 Bug927、SpotifyTransportTests.Bug1432、ArtworkRecoveryTests。离屏控件修前两例均读到 450 毫秒，修后快切、超时、迟到、换源和过期回调通过。未连接真实 Spotify 账号。

### BUG-1433｜Spotify 暂停后已有空闲结果，点播放还要再等一次网络查询

- **触发**　GitHub #39、#37、#44。桌面长暂停，查询返回无活动设备后，按钮仍要再次等待查询或收藏请求。闲置结果也不能借给同名不同时长的另一首录音。
- **处理**　只为当前绑定、连接代次和同一首暂停录音的恢复播放短暂保留本机交接依据，最多五秒。检测到远端、切换录音、解绑或重新绑定即按新状态核对。继续使用有语言选择的曲目标识核对和收藏写入后回读，不凭空闲结果切歌。
- **回归锚点**　SpotifyTransportTests.Bug1433、Bug689、Bug926、Bug971、Bug974 和 Bug1040。模拟 180 秒与 240 秒同名录音、迟到的空闲应答、切换手机、收藏超时和切歌并行。未用真实账户回放。

### BUG-1434｜Spotify 网络读回较晚会覆盖本机进度与控件状态

- **触发**　GitHub #39、#44。HTTP 完成时间较新不代表播放器进度较新。可用的本机进度和按钮可能被旧结果覆盖，或需要等待网络读回。
- **处理**　优先保留有效本机时间和按钮，仅补缺失数据或采用同一录音已确认的跳转。唯一选中会话支持、已核实本地播放或当前能确认本机音频时走 Windows。阻止已知远端误派，继续核对动作权限、连接代次和曲目，交给 Windows 后不再经网络重发。网络变更模式与读回校验仍需绑定设备。
- **回归锚点**　SpotifyTransportTests.Bug1434、Bug1433、NativeMediaTransportTests。模拟旧进度、同一或不同跳转目标、无曲目标识、禁用动作、受限设备和远端。手机刚接管而本机状态尚未变化的极短窗口仍需双端实测。

### BUG-1435｜设置文件启动时被占用，恢复后可能丢失歌词目录或错配本机授权

- **复现与处理**　本轮开发态。占用文件时临时配置看不到旧目录，直接覆盖会丢失旧项，分开合并还会混用不同授权的令牌与端口。恢复时只合并明确的目录增删，出现未展示的旧目录时关闭内嵌标签读取，授权和端口作为整体更新。
- **回归锚点**　SettingsPersistenceServiceTests.SpwLyricsRecoveryKeepsGrantAndPortTogetherAndMergesOnlyExplicitFolderEdits。临时文件实际独占、编辑、解锁并刷新。

### BUG-1436｜同一曲目时长轻微漂移，SPW 无歌词时普通来源一直等待

- **复现与处理**　本轮开发态。119.6 秒和 120.35 秒对应同一歌词缓存键，订阅却按相差超过半秒区分成两首歌。两处现共用 LyricsRequest.DurationKey。
- **回归锚点**　SpwLyricsTests.SameRoundedDurationNeverHoldsTheFallbackBehindANonexistentSubscription。真实回环模拟空歌词，普通来源及时接手且只调用一次。未连接真实插件。

### BUG-1437｜增加播放器联动后，缺少联动程序的发布目录被误用，或空文件被带入安装

- **复现与处理**　本轮开发态。原重启测试仍按旧文件列表搭包，13 条用例在到达原先的锁定和回退路径前即被拦下。补齐联动程序，在停止监听或关闭应用前检查发布目录与暂存副本。通过逐文件摘要核对的历史回退包可以没有此文件。
- **回归锚点**　PlayerLinkTests.Bug1437、tests/relaunch-app.tests.ps1。检查实际生成的程序集、空文件、缺件、占用、回退到旧包和启动失败后的恢复。使用隔离安装目录与模拟进程。

### BUG-1438｜固定卡片时整片拖动会和封面、歌词、进度操作抢同一次按下

- **复现与处理**　适配 [#24](https://github.com/Yourkaikai/Melos/pull/24)（@Kyloren-Sweet）。固定后仅右上角的四向箭头能移动卡片。小幅移动仍按单击处理，拉动、缩放或其他手势占用时不能启动移动。Esc 和丢失捕获结束操作。
- **回归锚点**　FullPanelDragTests.Bug1438_DragOnlyOwnsTheDedicatedHandleOnAnIdlePinnedPlayer。离屏窗口检查移动手柄与其他操作的命中位置。

### BUG-1439｜固定卡片跨屏移动或显示器移除后，只有极小部分可见仍可能被视作位置有效

- **复现与处理**　本轮开发态。按鼠标抓住的位置选择目标屏幕，在相邻屏幕和间隙之间换算坐标。将移动手柄、操作提示和可见卡片约束在工作区，靠近边沿时吸附。原屏移除后结束旧手势并收回窗口。
- **回归锚点**　FullPanelDragTests.Bug1439_*。模拟不同缩放、负坐标、工作区缺口与屏幕边界。真实多屏拔插待复测。

### BUG-1440｜移开的卡片仍按停靠方向限制缩放，替换任务栏后可能重复打开或无法归位

- **复现与处理**　本轮开发态。移开后开放八向缩放和双击复位，任务栏替换优先复用已显示卡片。取消固定时返回当前胶囊位置，结束旧的缩放提示。临时位置只在本次窗口存续期间保留。
- **回归锚点**　FullPanelDragTests.Bug1440_*、FullPanelResizeTests.Bug658_*。覆盖缩放中断、失去原屏、停靠边界切换和恢复当前锚点。

### BUG-1441｜扩展任务栏点击区域后，旧配置可能意外把空白处和频谱变成播放键

- **复现与处理**　适配 [#44](https://github.com/Yourkaikai/Melos/pull/44)（@22Goose）。显式指定配置构造方法并逐项检查动作。可在整条或分区之间切换，保留原来的分区选择，关闭展开时不会从新入口绕开限制。待机和灵动岛保留各自原有操作。
- **回归锚点**　CapsuleClickRoutingTests.Bug1441_*、SettingsPersistenceServiceTests.Bug1441_*。五类动作、五个区域、整体与分区、旧配置、无效值、保存、重置及三语设置。

### BUG-1442｜点封面打开播放器时还可能拉出卡片或切换后的另一款播放器

- **复现与处理**　本轮开发态。新入口默认关闭，仅支持 Spotify 与网易云音乐桌面版。按下与松开要在同一封面，超过位移或长按阈值、切歌、滚轮和中断会取消。只尝试恢复可唯一确认的同会话桌面窗口，完成前复核来源版本、前台与归属。
- **回归锚点**　CapsuleClickRoutingTests.Bug1442_*。四种来源标识重复点击，验证跨区、失效会话、浏览器拒绝与竖栏预览。未操作真实播放器窗口。

### BUG-1443｜常驻和悬停控件、贴角补位与整条胶囊点击可能互相遮挡

- **复现与处理**　本轮开发态。播放按键组、进度条和设备等专用控件优先，贴角补位放到胶囊后面。悬停进度只读，常驻拖动沿用原开关。封面换位后仍按实际绘制位置判断。
- **回归锚点**　CapsuleClickRoutingTests.Bug1443_*。覆盖普通及贴角、四个开关的 16 种组合、独立命令和 192 DPI 两层命中。

### BUG-1444｜关闭再次点击收起后，卡片已在按下时失焦，松开仍被误吞

- **复现与处理**　本轮开发态。按屏幕记录同一次鼠标按下，只消费一次。再次点击收起默认开启。关闭时保留当前卡片，若已开始收起则从当前进度反向展开。
- **回归锚点**　CapsuleClickRoutingTests.Bug1444_DismissalsAreConsumedOnlyOnceForTheirOwnMonitorAndCanBeReversed。覆盖两屏、不匹配、重复与无效编号。

### BUG-1445｜静止唱片或圆角封面在反复按下和抬起之后逐渐转偏

- **复现与处理**　本轮开发态。静止模式和圆角封面统一复位旋转角，拖动开始、抬起和动画结束都遵守同一设置。
- **回归锚点**　CapsuleShapeTests.Issue44_StillCoverCannotAccumulatePressOrCarryRotation。黑胶和圆角封面反复操作 40 次，保留允许旋转时的正常动画。

### BUG-1446｜预览先收到歌名再收到封面时，圆角和文字颜色没有一起更新

- **复现与处理**　本轮开发态。封面到达时也刷新遮罩和配色，统一预览、胶囊、进度和滚轮反馈的外框。
- **回归锚点**　CapsuleShapeTests.Issue44_LateCoverAndLiveManualInkChangesUpdateAllLayers、Issue44_ChangingOutlineReplacesOldCornersWithoutResizingOrChangingTheHitBox。覆盖切换轮廓、迟到封面及实时更换文字颜色。

### BUG-1447｜关闭铺满高度再调整封面和频谱，实绘宽度可能超出已分配边界

- **复现与处理**　本轮开发态。尺寸计算和绘制共用柱数、柱间距、边距及可用高度，贴角与铺高分开处理，避免重复扣除留白。
- **回归锚点**　FixedWidthLyricLayoutTests.Issue44_SquareArtworkAndCustomSpectrumStayInsideTheMeasuredEdge、CapsuleShapeTests.Issue44_VolumeFollowsCornersAndCoverStaysCenteredAcrossDockChanges。多档高度、封面缩放、左右排布、贴角及背景组合。

### BUG-1448｜任务栏已能命中，但在最后一次核对窗口时答复过期，第一次展开仍被拒绝

- **触发与证据**　BUG-1418 后的联合复测。暂停状态下模拟系统菜单返回，胶囊顺序、裁剪、命中和窗口归属均已恢复，卡片检查曾在 196 毫秒后拒绝，紧接着再试成功。原现场没有每次探测的耗时记录。单独在已收到答复后的窗口核对处加入短暂停顿，154、196、220 毫秒均能重现旧版首次失败。
- **处理**　先核对同一请求和窗口归属，再检查答复是否仍在 120 毫秒内。把末次核对一起计入 500 毫秒总期限，在原请求内最多再询问一次。移除额外的异步返回和位于重试范围外的过期检查。窗口已换、长时间无响应或第二次也过期时仍拒绝，不补发点击。
- **回归锚点**　SettingsActivationGuardTests.Bug1448_*、TaskbarDockRequestTests.Bug1448_*。模拟时钟和真实隔离窗口均通过。实窗三档短暂停顿恢复，另验连续超时、请求失效及 620 毫秒过期均不激活。

### BUG-1449｜正式构建映射源码路径后，固定卡片的三项测试找不到窗口文件

- **触发与证据**　GitHub 构建把编译器文件路径映射到 `/_/`。固定卡片测试从 `CallerFilePath` 计算出的目录在运行时不存在。本地从暂存区导出的副本没有 Git 元数据，原预检没有重现映射。手动指定同一映射可复现三项失败。
- **处理**　测试从运行目录逐级查找应用工程，再读取窗口文件。发布预检显式使用与 CI 一致的虚拟源码根目录，保留原有拖动、取消固定和切屏断言。
- **回归锚点**　FullPanelDragTests.Bug1449_MappedBuildReadsTheCompiledPanelAndHostSourceFromDisk。验证两扇窗口的 XAML 类名、代码文件和已编译类型一致。

### BUG-1450｜缩略图解码结束与通知送达之间，封面测试偶发提前计数

- **触发与证据**　同一提交的两台构建机上，BUG-725 的第一次封面通知一次通过，一次读取到 0。读取任务先清除进行中标志，再调用完成事件，因此只等待标志消失不足以判断观察方已经收到通知。
- **处理**　首张缩略图和在线高清升级分步触发。需要通知的步骤同时等待回调和读取结束，保留精确次数判断并补查切歌和升级次数。同曲重复低分辨率刷新仍要求不重复通知。应用逻辑未改。
- **回归锚点**　ArtworkRecoveryTests.Bug1450_SmtcCompletionObserverSeesTheFinishedReadAndCommittedArtwork、Bug725_*。用真实 WinRT 内存缩略图核对回调时的读取状态和当前封面标识。

### BUG-1451｜开始菜单或控制中心遮住任务栏时，胶囊在菜单打开期间消失

- **触发与证据**　[#51](https://github.com/Yourkaikai/Melos/issues/51) 报告 Win11 26300 打开开始菜单或控制中心时胶囊消失。系统把任务栏提到桌面窗口上方时，即使原位置、裁剪和可见标志都正常，封面处仍可能命中任务栏。关菜单后恢复是另一段时序。隔离窗口重放还发现控件相对父元素的偏移会裁掉画面，快速切换菜单时最后一次避让检查可能被跳过。
- **处理**　只在确认同屏系统面板、原处被遮挡和有效绘制范围后，在任务栏旁显示同一控件的实时内容。临时窗口不激活、不拦截点击，不更改原窗口和已保存的设置。避开同时存在的面板和置顶窗，空间不足时只显示完整封面或让位。合并频繁通知时保留最后一次检查。面板先关、任务栏仍遮挡时只保留已验证的空位。原位恢复、全屏、挂起或停靠失效时移除。诊断单列菜单状态，不记录窗口标题、坐标或标识。
- **回归锚点**　ShellCapsulePlacementTests、ShellCapsulePreviewTests、ShellMenuDiagnosticsTests 的 Bug1451_*。覆盖混合缩放、负坐标、四边任务栏、无焦点面板、窗口释放和诊断过滤。Win11 22631 隔离实窗以受控菜单身份、层级和时序重放，待机、播放、暂停各测三个菜单，另测连续开关、菜单直切、全屏和延迟归位。尚未在反馈者的 26300 环境验证。

### BUG-1452｜单实例启动失败缺少记录，最后一次清理旧锁后未能接管

- **触发与证据**　其他实例正在退出、会话文件一直被占用或备用通知通道不可用时，启动过程可能在常规日志初始化前结束。将重试次数设为一次并留下旧锁，前台和后台启动都能复现清理旧锁后直接退出。另有 Windows 事件指向运行时的 CET 检查，发生于进入 Main 之前，应用内的日志无法覆盖这一阶段。
- **处理**　正常唤醒已有实例保持安静。重试耗尽或备用通道也失败时，在 crash.log 记录阶段、次数和脱敏异常分类。仅在使用备用通道成功启动后写入普通日志。最后一次成功清理旧锁时再尝试一次独占创建，保留原有通知、权限校验与文件释放规则。保留运行时默认保护，启动帮助补充系统更新和无日志时的反馈方法。
- **回归锚点**　SingleInstanceActivationTests.Bug1452_ReclaimAtLastAttemptStillElectsAnOwnerWithoutFalseCrash、HotLockRetryExhaustionWritesSanitizedStartupDiagnosticWithoutLeakingPaths、NormalHandoffWritesNoStartupDiagnosticForInteractiveOrBackgroundLaunches、StartupDiagnosticRotatesSanitizesControlCharactersAndSwallowsUnwritablePaths。覆盖通知、重试、日志轮转和写入受阻。进入 Main 前的退出仍需在反馈设备验证。

### BUG-1453｜Spotify 在浏览器授权后仍未连接，切换设置页会中断操作并丢失结果

- **触发与证据**　浏览器回到本机后仍需向 Spotify 完成授权。原流程与日常播控共用短时限，页面卸载还会取消请求。设置页重开后无法区分正在连接、用户取消、超时或登录信息保存失败。测试还发现，若把用于日志展示的规范化错误码直接用来判定授权失效，带空格或大小写异常的响应也会误删已有连接。
- **处理**　浏览器返回后的请求独立限时 20 秒，日常请求保留 5 秒。连接状态随应用保存，切页只移除监听，退出应用才释放等待中的回调。设置页分开提示浏览器授权、连接、保存、绑定及重试。输入无效时不跨页面保存原文。界面状态不含刷新凭据和设备标识，诊断只保留白名单字段。保留目录重定向检查，刷新时仅接受 HTTP 400 的原始精确错误码 invalid_grant 作为撤销依据。
- **回归锚点**　SpotifyConnectDiagnosticsTests、SpotifySettingsUiTests、SupportDiagnosticsTests、SpotifyTransportTests.Bug1453_OnlyAnExactRevocationCanRemoveASavedConnection。覆盖本机回调、关闭和重开、取消、端口释放、超时、权限、存储受阻、诊断过滤及三语显示。远端服务使用模拟响应。

### BUG-1454｜Spotify 的取消点击可能误断开刚绑定的设备，删除登录信息失败后无法重试

- **触发与证据**　绑定完成但界面仍显示「取消」时点击，同一个按钮按后台的新状态执行了断开操作。另一次测试占用登录文件，内存里的连接已清空，文件仍然存在，界面却无法再次断开。此时再次发起连接，输入无效或浏览器打开失败都能覆盖原错误，导致重试入口消失。
- **处理**　按钮按当前显示的操作响应。取消已完成的操作不会断开连接。文件删除受阻时停止本次连接，保留断开重试入口，明确提示重启后可能重新连接。删除成功前，新的登录请求和清除普通错误的操作都不会覆盖重试提示。诊断区分文件占用和目录重定向。
- **回归锚点**　SpotifySettingsUiTests.Bug1454_StaleCancelButtonCannotDisconnectAFinishedBinding、SpotifyConnectDiagnosticsTests.Bug1454_DisconnectWithALockedFileStopsPlaybackAndOffersRetry、Bug1454_IncompleteDisconnectKeepsRetryUntilSavedAccountIsRemoved。验证完成消息尚未刷新时点击、明确断开、文件占用期间再次连接与释放后重试。

### BUG-1455｜重新授权 Spotify 时会拖住当前设备的播控

- **触发与证据**　已有设备继续播放时，新授权请求在整个等待期间占用播控锁。测试暂停新请求后，原连接的切歌操作也无法完成。新登录遭拒或受限还可能让原连接的访问凭据或请求频率受到影响。
- **处理**　独立完成新授权请求，成功后才串行替换连接。新授权失败不会更改现有设备、访问凭据或播控限速。异常响应标注在实际发生的授权阶段。
- **回归锚点**　SpotifyTransportTests.Bug1455_FailedReauthorizationCannotStallOrRevokeExistingPlayback。模拟新登录返回 401、429 或异常网页，验证等待中和失败后各能切歌一次，旧登录文件逐字节不变。

### BUG-1456｜打开开始菜单时，胶囊跳到任务栏上方

- **触发与原因**　V2.0.31 打开开始菜单时，系统将任务栏临时抬到胶囊前面。BUG-1451 曾在相邻空位绘制只读副本。原窗口和裁剪范围保持不变，用户看到的副本却离开了任务栏。只检查原窗口坐标无法发现这次跳动。
- **处理**　撤下异位副本、选位计算和重试计时器。系统菜单在场时只保留原位独立窗口，延后尺寸变化。Windows 可能暂时遮挡原位。任务栏恢复后重新核对安全范围、窗口顺序、裁剪和首次点击。保留全屏、自动隐藏、显示器变化和旧诊断摘要的处理。
- **回归锚点**　TaskbarInPlaceTests.Bug1456_*、ShellMenuDiagnosticsTests、TaskbarShellReturnTests。覆盖横竖任务栏、不同宽度和位置、连续切菜单、提前收到隐藏通知、歌词尺寸变化、原位裁剪及重复窗口检查。

### BUG-1457｜开始菜单打开时，胶囊留在原位却仍然看不见

- **触发与证据**　V2.0.32-test.1 实机打开开始菜单，任务栏进入系统菜单层，原胶囊的 863 × 63 像素裁剪不变。三个检测点都落到任务栏，收起菜单才重新命中原胶囊。BUG-1456 仅消除了异位显示。
- **处理**　只有确认任务栏遮住已核准区域时，才从 Melos 自己的画面取一帧，由一次性独立进程在任务栏内同一矩形显示。只读、禁用、穿透，不挪动原窗、不转发输入。先验明父进程、管道、任务栏、裁剪、缩放和响应。原位失效、管道关闭或任务栏恢复即撤回。短时看护和随父进程关闭的独立作业限制故障范围。启动失败或菜单很快关闭时只保留原窗口。显示期间画面静止，收起菜单后原窗口恢复交互。禁止把主界面线程关联到任务栏。
- **回归锚点**　MenuFrameHostTests、MenuFrameProcessTests、MenuFrameTests、ShellMenuDiagnosticsTests.Bug1457_*、TaskbarInPlaceTests。覆盖负坐标、单像素偏差、越界及错误输入、进程退出、应答超时、鼠标穿透、同位与隐私。实测需同时核对菜单在场的实际画面、退出后首击和显示进程清理，不能只看坐标或命中。

### BUG-1458｜打开开始菜单后原位画面启动过晚或未显示

- **触发与证据**　V2.0.32-test.2 实机任务栏进入系统菜单层并持续约 7.14 秒。辅助进程发出 Ready 后 6 毫秒报告 Failed，未达到 Shown。正常桌面上的同位透明测试可以创建并显示，具体失败步骤尚不能由旧日志确定。等菜单打开才启动，在独立打包台架中也有可见的首帧延迟。
- **处理**　沿用已有左键通知。居中任务栏上，按下范围符合开始按钮且命中任务栏时，准备原位隐藏画面，等待最多 550 毫秒。未确认为系统菜单遮挡时不显示，超时、位置失效或取消即撤回。左对齐、键盘和无法识别按下位置时仍按真实遮挡处理。看护限定等待状态和时长。新增固定失败阶段，便于区分创建、绘制、边界与显示失败。
- **回归锚点**　MenuFramePreparationTests.Bug1458_*、ShellMenuDiagnosticsTests.Bug1458_*。覆盖按下边界、兼容窗口、隐藏准备、超时、撤回、异常消息和只读首帧。实机需单独核对菜单期间像素、焦点及退出后点击。

### BUG-1459｜菜单中途有其他窗口盖住中心会提前撤销整条原位画面

- **触发与证据**　隔离桌面上临时用一个 18 × 18 像素的小窗盖住胶囊中心，原位显示立即撤回，小窗离开后仍然隐藏。持续以中心点命中作为存活条件把临时遮挡当成了关闭。
- **处理**　显示前仍要求真实遮挡。显示后核对原窗口、任务栏、系统层级、裁剪范围和缩放。外部窗口仍按正常顺序显示。显示进程正常撤回时唤醒现有恢复逻辑。同一次菜单切换期间最多再确认一次，对超时或创建被拒不循环重试。
- **回归锚点**　MenuFramePreparationTests.Bug1459_ATooltipCannotCancelTheFrameOrCreateARecoveryLoop、MenuFrameHostTests、TaskbarInPlaceTests。独立桌面测试中需覆盖临时遮盖、无前台通知、连续切换及进程清理。

### BUG-1460｜跨进程读取裁剪范围时，一次读取失败会被误当作胶囊消失

- **触发与证据**　隔离桌面连续切换后保持菜单，几何检查在两组中读到 GetWindowRgnBox 返回 0。立即重读均得到原来的矩形，窗口仍然可见，期间没有申请重设裁剪。若辅助进程此时误判会导致提前退出。该证据不能确定此前实机所有失败的原因。
- **处理**　主界面和显示进程仅在读取失败时立刻再读一次。当次结果为空、有变化，或连续两次失败时仍拒绝旧裁剪。其他窗口的全屏识别和遮挡判断不变。
- **回归锚点**　MenuFramePreparationTests.Bug1460_ARealEmptyRegionIsNeverReplacedByAPreviousRead。覆盖失败后正常、持续失败、有效空区及形状变化。

### BUG-1461｜快速点击和 Win 键打开开始菜单时，临时创建原位画面来不及

- **触发与证据**　Win11 175% 实机，作者确认鼠标连点和键盘 Win 键都能复现。test.3 同一进程在 05:00 到 05:03 的十二次系统菜单里，四次提前建窗并显示，八次在任务栏进入系统菜单层后才收到 Ready，随即 CreateDenied。其中第一次按下到系统升层为 51 毫秒，Ready 晚了 54 毫秒。一次成功的 6 秒停留期间，420 个有效样本都位于原裁剪，左右像素相符。不能把收到按下或 Ready 当作显示成功。
- **处理**　仅在 Win11 两个窗口都位于普通桌面、胶囊实际可见且布局通过校验时，独立进程才建立禁用、透明、不激活的空子窗。首包不传画面。按键、点击和其他菜单由同一遮挡事件驱动，无键盘钩子、无按下时长要求、不修改系统窗口层级。显示前再核对任务栏及原窗身份、缩放、实际裁剪和遮挡，每次只从本应用取当前画面。收起后清空位图，继续用原窗口交互。原位画面仅只读，菜单在场时歌词与进度暂停刷新。冷启动未准备好、原位不再有效或系统不允许时不显示替代位置。
- **回归锚点**　MenuFrameTests.Bug1461_*、MenuFramePreparationTests.Bug1461_*、MenuFrameHostTests、MenuFrameProcessTests、ShellMenuDiagnosticsTests。隔离桌面还需覆盖无按下信号、零间隔、51 毫秒按压、重复开关、换宽度、临时小窗及关菜单后首次操作。真实开始菜单须独立验收。

### BUG-1462｜待命显示窗口必须休眠，收到消息、失联或退出时必须及时释放

- **触发与证据**　为避免 BUG-1461，原位显示窗口的寿命跨过单次开关。保持旧有 16 毫秒轮询会影响静置功耗。隐藏、禁用窗口仍可能与任务栏关联输入队列。独立桌面故障注入中，若显示线程在报忙前人为停顿 1 秒，模拟任务栏关闭也可能等约 1 秒。另有同名子进程比主程序先被更新脚本枚举的情况。
- **处理**　空闲时显示端无限等待本地管道信号或窗口消息，父端阻塞等通知。消息泵开启前先报忙，工作期受 96 毫秒看护，发帧时另设 120 毫秒响应期限，不由无关的窗口消息刷新。写管道、读应答、计时看护及主界面互不等待。仅回收自己创建的显示进程。失效、挂起、屏幕关闭和宿主退出时撤销。更新脚本按启动时间先通知主程序。系统延迟调度及外部窗口首先发起同步销毁仍可能超过看护期限。
- **回归锚点**　MenuFrameProcessTests.Bug1462_*、MenuFramePreparationTests.Bug1462_*、tests/relaunch-app.tests.ps1 的 parked-worker。检查长时空闲、健康与故障消息、消息竞争、写满、挂起、父进程退出、同名进程回收。

### BUG-1463｜连续开关后长留菜单，收起时原胶囊会短时清空

- **触发与证据**　隔离桌面先短开再隔 45 毫秒长开，第一次返回请求的占用区测量尚未完成。菜单停留 5.6 秒被计入前一次连续读取失败的 4 秒期限，导致上一次可用区域被清掉、原窗口隐藏、显示进程被撤销。两轮均约 200 毫秒后才得到新结果。
- **处理**　仅当已提交显示的区域与返回时重新核实的窗口、任务栏、缩放及裁剪完全一致，两窗均返回普通桌面时，扣除该次受遮挡的等待时间。之前累计的未确认时间保留，已过期区域不复活。新布局仍检查实时按钮边界及下一次测量。
- **回归锚点**　MenuFramePreparationTests.Bug1463_*、TaskbarPlacementRecoveryTests、TaskbarOccupiedAreaServiceTests。覆盖长短开关、连续打断、过期、时间倒退、换屏与首击。

### BUG-1464｜鼠标打开开始菜单瞬间，胶囊留在原位但会短闪

- **触发与证据**　Win11 175% 本机，test.4 三次真实打开都能看到原位画面，菜单收起后左右及中央均恢复命中。作者指出打开瞬间短闪。三次从应用确认遮挡到收到显示回执分别为 19、14、11 毫秒，可能跨过一次屏幕刷新。回执不能当作屏幕已合成的证据。
- **处理**　沿用现有任务栏按下通知。只在点击落在开始按钮可能所在的区域、确实命中当前任务栏、原窗及任务栏同在普通桌面时，提前绘制 Melos 自己的可见部分。提前准备的画面始终隐藏，最多等待 320 毫秒。只有实际遮挡且窗口身份、原位、裁剪和缩放仍匹配才可显示，超时撤掉并丢弃。预备期仍有心跳与独立硬期限。菜单从键盘打开、按下未命中、超时或预备失败时，继续使用当前遮挡事件取新画面。没有键盘监听、桌面取图和常驻刷新。
- **回归锚点**　MenuFramePreparationTests.Bug1464_*、MenuFrameTests.Bug1464_*、MenuFrameProcessTests.Bug1464_*、ShellMenuDiagnosticsTests。覆盖普通帧与预备帧互斥、坏包/失联、长按超时、取消、位置改变、快速再开、无按下信号、临时遮挡及收起后首击。分别记录原生窗口可见用时和实际闪烁反馈。

### BUG-1465｜播放中打开开始菜单，歌声继续但胶囊停在打开时的一帧

- **触发与证据**　Win11 作者在 test.5 确认原位与短闪改善后，用播放中的歌曲复测，打开菜单后歌词和进度停止。test.5 仅在进入遮挡时传一次画面，之后只检查窗口状态和心跳。
- **处理**　仅当原位画面已显示且播放中或刚发生状态变化时，从原胶囊重绘。复用主窗绘制缓冲，按性能预算限频，上一帧未应答时跳过。显示端核对窗口、位置、区域和缩放，只替换同一窗口的内容。暂停过渡结束、菜单收起或验证失败后停止刷新。收起恰好消耗唤醒信号时先处理遗留帧再休眠，旧帧不能用于下次打开。
- **回归锚点**　MenuFrameTests、MenuFrameProcessTests、MenuPlaybackTests 的 Bug1465_*。隔离桌面另核对歌词换行、进度、暂停与恢复、快速收起及重复打开，真实系统菜单需另测。

### BUG-1466｜开始菜单打开时，点原位播放按钮只有菜单响应

- **触发与证据**　同次播放复测，作者确认音乐正常，胶囊无法点击。覆盖期间系统任务栏收到点击，原位画面本身不接收鼠标事件。
- **处理**　沿用已有任务栏鼠标通知，按下和抬起均须在原胶囊同一可用控件。检查输入序号、这次菜单、显示进程、播放器来源、位置与缩放，复用原操作。允许抬起前系统菜单已收起。排除已由原窗口处理的点击、拖动、长按、滚轮、进度条及无法核实的目标。未在抬起前核实按下时放弃操作。
- **回归锚点**　MenuInteractionTests、MenuPlaybackTests 的 Bug1466_*。覆盖不同缩放、主副屏坐标、禁用和隐藏、重复抬起与过时输入。实机需用播放中的歌曲检查单击暂停、继续、切歌及收起后的第一次操作。

### BUG-1467｜按 Win 后能点播放按钮，鼠标仍是箭头

- **触发与证据**　作者在 Win11 的 test.6 上确认开始菜单场景能操作，悬停缺少手型。实机日志中有一次菜单失焦后，任务栏仍处于遮挡位置，直到整次遮挡达到 7.66 秒。原位窗口禁用且穿透，正常收不到设置鼠标形状的消息。原胶囊普通播放按钮的公共样式也未指定手型。
- **处理**　普通按钮启用时使用手型，禁用时恢复箭头。遮挡时，显示助手只在已显示胶囊内查询原窗的实际点击目标。双方异步核对同一点，旧请求、超时、非本次显示进程不采信。只在任务栏仍接收该处鼠标、未捕获且原指针为箭头时临时使用系统手型。退出或撤回时仅归还自己改变且仍属原任务栏的手型。无全局样式改动，不截获点击，不在空闲时新增定时器。
- **回归锚点**　MenuCursorTests.Bug1467_*、MenuInteractionTests.Bug1467_*。覆盖跨屏坐标、过期答复、禁用、重新打开和不同缩放。隔离桌面另核对播放、暂停、跨按钮、非点击区域、移出与恢复。真实 Win11 菜单和连续移动时的指针有待实机复测。
