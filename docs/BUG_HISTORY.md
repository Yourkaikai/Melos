# Melos 历史 Bug 复盘与防回归台账（V1.0 → V1.4.2-dev）

> 本台账覆盖 Melos 从首个公开版本 **V1.0（2026-12-04）** 至 **V1.4.1 / V1.4.2-dev（2026-12-09）** 的全部真实历史缺陷、红队 P0/P1 审计项与社区值守事故，供后续开发者与 AI Agent 在改动前检索历史踩坑，杜绝同类回归再次引入。
>
> **统计总览**：共收录 **77 条**已核实历史 Bug（`BUG-001` ~ `BUG-077`），横跨 6 大子系统；所有提交哈希、代码路径、类名与反馈人昵称均核实自 `C:\Users\XOS\Melos-Release` Git 提交历史、源码及 `C:\Users\XOS\Melos-Marketing\monitors\escalation_queue.jsonl` / `xhs_unified_hub.log`。

---

## 目录与总览

| 分区 | 子系统 | 编号范围 | 数量 |
| --- | --- | --- | --- |
| **一** | 使用约定与回归单测准入门禁 | — | — |
| **二** | 红线禁区清单（10 条架构铁律） | `RULE-01` ~ `RULE-10` | 10 |
| **A** | 任务栏挂载、Win10/Win11 兼容性与跨进程死锁 | `BUG-001` ~ `BUG-010` | 10 |
| **B** | 多平台进度跳转与时间轴（QQ / 网易云 / 酷狗 / 酷我 / foobar2000 / 洛雪 / AIMP / 波点 / 通用确认器） | `BUG-011` ~ `BUG-030`, `BUG-064` ~ `BUG-077` | 34 |
| **C** | 白条残留、UI 渲染、缩放动效、3D 歌词与封面隐藏 | `BUG-031` ~ `BUG-041` | 11 |
| **D** | 内存泄漏、句柄泄漏、并发崩溃与资源安全 | `BUG-042` ~ `BUG-051` | 10 |
| **E** | 歌词源、专注模式、设置搜索与安装包 | `BUG-052` ~ `BUG-058` | 7 |
| **F** | 社区自动化值守守护（Melos-Marketing） | `BUG-059` ~ `BUG-063` | 5 |

---

## 一、使用约定与回归单测准入门禁

### 1.1 何时必须更新本台账

凡满足以下任一条件，提交代码前**必须**同步在本文件追加或更新对应 `BUG-NNN` 条目：

1. 修复任何用户反馈（交流群 / 评论区 / 私信 / GitHub Issue）或内部红队审计定位到的真实缺陷；
2. 修复任何并发竞态、跨进程死锁、内存/句柄/COM 泄漏、Win10/Win11 平台兼容问题或打包发布异常；
3. 改动触及下方「10 条架构铁律」任一条边界，导致既有不变量演进。

### 1.2 强制回归测试门禁

- **每修复一个 Bug，必须同步编写至少一条可自动化执行的回归单测**，不允许只靠手工点测或“看起来修好了”合入。
- **测试挂载规范**：
  - 优先挂载到对应子系统的专项测试类（位于 `tests/AFMediaBar.Layout.Tests/`），例如：
    - 任务栏挂载与布局：`TaskbarDeadlockAndAutoHideTests.cs`、`FixedWidthLyricLayoutTests.cs`、`TaskbarOccupiedAreaServiceTests.cs`、`TaskbarVerticalAndLeftAlignTests.cs`
    - 跳转与时间轴：`PanelSeekConfirmationTests.cs`、`QQMusicSeekConfirmationTests.cs`、`KugouClientControlsTests.cs`、`NetEaseMediaProviderTests.cs`、`NetEaseTrackMetadataTests.cs`、`BodianMusicProviderTests.cs`、`AppleMusicTimelineTests.cs`
    - 渲染、缩放与 3D 歌词：`FullPanelResizeTests.cs`、`DesktopCardResizeInteractionTests.cs`、`OpticalResizeAndCursorTests.cs`、`LyricDrumProjectionPolicyTests.cs`、`FocusHandshakeAndWin10CardTests.cs`
    - 性能、内存与稳定性：`PerformanceAndStabilityRemediationTests.cs`、`MemoryAndIgpuPerfTests.cs`、`HardwarePerformanceTierTests.cs`、`PlayerFavoritesAndKuwoTests.cs`
  - 若缺陷横跨多模块或缺乏既有专项测试类，统一追加到 **`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`**，并在测试方法名或注释中显式标注 `BUG-NNN`。
- **静态护栏与行为单测并重**：涉及难以在无头 CI 复现的 Win32 / UIA / WPF 运行时陷阱（如禁用 `_sharedManager`、禁止覆盖 `ProgressSlider.ToolTip`、禁止在 `Idle` 档停掉酷狗时间轴）时，应同时编写策略行为单测与源码级不变量断言。

### 1.3 新增条目标准格式

```markdown
### BUG-NNN｜一句话标题（现象 + 根因关键字）
- **版本 / 提交**：引入版本 / 修复版本（`commitHash` 或 `V1.4.2-dev 当前开发批次`） · **严重度**：P0 / P1 / P2
- **来源**：真实用户昵称与渠道 / 内部红队审计
- **涉及文件**：`src/AFMediaBar/...`
- **根因**：直接写明触发条件与底层机制（精确到 API、锁、消息、坐标或状态机）。
- **修复**：写明最终落地机制与关键不变量。
- **回归锚点**：对应测试类与测试方法（或 `HistoricalBugRegressionTests.cs`）。
```

---

## 二、红线禁区清单（10 条架构铁律）

> 以下 10 条铁律全部提炼自 Melos 线上血泪故障。**任何 PR 若违反其中任一条，视为直接阻塞级回归。**

1. **`RULE-01` 绝不复用长生命周期 SMTC 管理器做跳转回读，也绝不在后台轮询定时器里循环新建管理器**：长生命周期 `GlobalSystemMediaTransportControlsSessionManager` 对 QQ 音乐时间轴存在 5~10 秒缓存滞后（`BUG-012`）；反之，在高频后台定时器里反复 `RequestAsync()` 会导致 WinRT 线程与句柄持续泄漏（`BUG-046`）。正确做法是后台监控用单一事件驱动实例，仅在用户主动拖拽跳转期间按需 `RequestAsync()`。
2. **`RULE-02` 绝不在跳转等待首 400ms 内触发跨进程 UIA `FindBar`，也绝不让悬停预热抢占跳转互斥锁 `Gate`**：跨进程 UIA 树遍历会同步锁住 QQ 音乐 `TXGuiFoundation` 主 UI 线程，导致调进度瞬间卡顿；预热若与真实跳转共用同一 `SemaphoreSlim Gate`，悬停即点会被慢扫描阻塞（`BUG-013`）。
3. **`RULE-03` 绝不用 `string` 覆盖 XAML `<ToolTip>` 控件实例**：把声明式 `<ToolTip>` 替换成字符串并在过期后 `SetValue` 还原，会触发 WPF 致命异常 `ToolTip cannot have a logical or visual parent` 导致进程闪退（`BUG-042`）。临时状态提示必须走独立内联文本条。
4. **`RULE-04` 绝不在 WPF UI（STA）线程的 `WndProc` / `WM_POWERBROADCAST` 回调内同步执行压缩 GC 或 `GC.WaitForPendingFinalizers()`**：锁屏/息屏电源广播在 STA 线程同步等待 COM 终结器会引发跨线程互等死锁（`BUG-044`）。UI 线程只做无阻塞节流，重度 LOH 压缩与工作集交还必须下放串行后台工作线程。
5. **`RULE-05` 绝不在 `MemoryPruneLevel.Idle` 档停掉轮询型播放器时间轴**：酷狗音乐、foobar2000 DUI 依赖周期读取窗口状态推进进度与歌词；用户静听不操作键鼠进入 `Idle` 后若停表，第 2 首歌起进度与歌词永久停摆（`BUG-017`）。只允许在 `Idle` 降频保活，直到 `MemoryPruneLevel.DisplayOff` 才停表。
6. **`RULE-06` 绝不在悬停预热时 `ShowWindow` 唤醒隐藏/最小化播放器，且后台探测窗口释放时必须同步隐藏伴生辅助窗**：后台 `SW_SHOWNOACTIVATE` 唤醒 QQ 音乐主窗会带出附属绿点白条辅助窗，仅隐藏主窗会残留不可点击的白色小条（`BUG-031`）；网易云 CEF 宿主一旦调用 `ShowWindow` 更会弹窗抢焦点（`BUG-022`）。
7. **`RULE-07` 绝不对跨进程 `SetParent` 到 `Shell_TrayWnd` 的子窗执行同步重绘、同步 `ShowWindow` 或跨线程 `Dispatcher.Invoke`**：跨进程 `SetParent` 会隐式 `AttachThreadInput`，与 Explorer 构成 AB-BA 死锁温床（`BUG-001`、`BUG-002`、`BUG-003`）。必须做到：`SetParent` 前置 `WS_EX_NOPARENTNOTIFY`、`WM_MOUSEACTIVATE` 直返 `MA_NOACTIVATE`、`SetWindowRgn` 必传 `bRedraw: false` + 异步 `InvalidateRect`（失败退回 `0×0` 空区域而非 `IntPtr.Zero`）、`Visibility` 与 `SHAppBarMessage` 前先用 `SendMessageTimeoutW(WM_NULL, 120ms)` 探活、所有非 UI 线程改走 `BeginInvoke`。
8. **`RULE-08` 绝不在 240 Hz 拖拽缩放逐帧修改 HWND 尺寸，绝不在固定包络激活时覆写 `PanelRoot.Margin` / `Window.Width`，绝不在热路径分配未冻结画刷或漏解绑 `VisualBrush`**：逐帧 `SetWindowPos` 会与 WPF MIL 异步位图错位引发跳闪（`BUG-032`）；固定包络下改写边距/宽度会导致按 `Esc` 裁切右侧 110 DIP（`BUG-034`）；未冻结画刷与未置空的 `VisualBrush.Visual` 会直接引发内存与句柄上涨（`BUG-048`）。
9. **`RULE-09` 绝不让高频只读刷新消费单次确认状态机，也绝不用纯半径容差放行未移动的跳转回读**：歌词帧刷新必须调无副作用 `PanelSeekConfirmation.Peek` 而非 `Read`，防止提前吞掉 `TimedOut` 反馈（`BUG-011`）；长曲目像素容差大于小步长跳转量时，必须校验朝目标方向的真实位移并排除自然播放轨迹（`BUG-011`、`BUG-021`）。
10. **`RULE-10` 绝不在单页 SPA 社区值守中无校验信任切会话后的 DOM，也绝不用嵌套外壳进程管理守护进程**：小红书网页版切会话异步渲染未就绪时会把上一条私信 DOM 串读进群聊并误发自动回复（`BUG-059`）；PowerShell 外壳包 `python.exe` 会浪费 ~178 MB 内存且杀父留孤儿（`BUG-060`）。

---

## A. 任务栏挂载、Win10/Win11 兼容性与跨进程死锁

### BUG-001｜Win11/Win10 任务栏胶囊 `SetParent` 跨进程死锁，整个任务栏卡死 1 分钟+
- **版本 / 提交**：V1.0–V1.4 潜伏 → V1.4.1 修复（`8fc9084`） · **严重度**：P0
- **来源**：群二 `八六拍少年会在shuffle节奏里遇见时值警察吗`（V1.4 高负载操作 1~2 次必卡死，关 TranslucentTB 照样卡）、评论区 `菠萝猫`、`Rexxsill`（Win11 23H2 拖动/调字号卡死超 1 分钟）、`不吃披萨边边`（Win10 点任务栏失效）、群三 `小尾晕晕`、`林小雨（听歌版）`、群二 `momo`、私信 `咬口软糖🔮`（V1.4 运行 1 分钟卡死）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Taskbar/TaskbarDockService.cs`、`TaskbarHostMessagePolicy.cs`、`src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs`、`DynamicIslandWindow.xaml.cs`、`TaskbarFullPanelWindow.xaml.cs`
- **根因**：`TaskbarDockService.DockWindow` 调用跨进程 `SetParent(hwnd, Shell_TrayWnd)` 会触发 Windows 内核隐式 `AttachThreadInput`，将 Melos WPF UI 线程与 Explorer 任务栏线程强绑定；随后点击胶囊时 `WM_MOUSEACTIVATE` 向上同步转发给 `Shell_TrayWnd`、未设 `WS_EX_NOPARENTNOTIFY`、未响应 `WM_CANCELMODE` 释放拖拽鼠标捕获、`SHAppBarMessage` 未先探活、以及 `DynamicIslandWindow.ApplySnapshotCore` / `ApplySessions` 在后台线程同步调用 `Dispatcher.Invoke`，极易在高负载下触发 **Explorer ↔ Melos AB-BA 互锁死锁**。
- **修复**：`SetParent` 前附加 `WS_EX_NOPARENTNOTIFY`；`TaskbarHostMessagePolicy` 拦截 `WM_MOUSEACTIVATE` 直接返回 `MA_NOACTIVATE (3)` 并响应 `WM_CANCELMODE` 立刻取消拖拽捕获；`SHAppBarMessage` 前先经 `IsTargetWindowResponsive` 探活；全部后台线程 UI 回写由 `Dispatcher.Invoke` 改为非阻塞 `Dispatcher.BeginInvoke`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/TaskbarDeadlockAndAutoHideTests.cs`

### BUG-002｜`SetWindowRgn` 同步重绘触发死锁，且失败传 `IntPtr.Zero` 误挡整条任务栏点击
- **版本 / 提交**：V1.0–V1.4 → V1.4.1 修复（`8fc9084`） · **严重度**：P0
- **来源**：内部根因剖析 + 上述任务栏点击失效/卡死群友反馈
- **涉及文件**：`src/AFMediaBar/Classes/Services/Taskbar/TaskbarDockService.cs`
- **根因**：`ApplyInputRegionCore` 高频调用 `SetWindowRgn(hwnd, rgn, bRedraw: true)` 会跨进程迫使父窗 `Shell_TrayWnd` 同步重绘；而一旦 GDI 区域构造失败若传入 `IntPtr.Zero`，会解除子窗裁剪，使全宽透明子窗拦截整条任务栏所有点击。
- **修复**：`SetWindowRgn` 一律改传 `bRedraw: false`，紧接非阻塞本窗 `InvalidateRect(hwnd, IntPtr.Zero, false)`；构造失败时绝不传 `IntPtr.Zero`，而是回退创建 `CreateRectRgn(0, 0, 0, 0)` 空输入区域。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/TaskbarDeadlockAndAutoHideTests.cs`

### BUG-003｜`ApplyMediaBarVisibility` 在 Explorer 假死期间同步调 `ShowWindow` 阻塞 UI 线程
- **版本 / 提交**：V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P0
- **来源**：红队并发与跨进程审计
- **涉及文件**：`src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs`
- **根因**：`TaskbarWindow` 在 `ApplyMediaBarVisibility` 中直接对已挂载子窗赋值 `Visibility = target`（底层触发同步 Win32 `ShowWindow`），若此刻父窗 `Shell_TrayWnd` 短暂无响应，WPF UI 线程会同步挂死等待 Explorer。
- **修复**：在切换 `Visibility` 前先通过 `GetParent(hwnd)` 获取父窗句柄并调用 `IsParentWindowResponsive`（`SendMessageTimeoutW(WM_NULL, SMTO_ABORTIFHUNG | SMTO_BLOCK, 120ms)`），若父窗无响应则直接跳过本次切换，待下一节拍自动重试。
- **回归锚点**：`TaskbarWindow.IsParentWindowResponsive` 守卫逻辑及 `tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-004｜Win11 自动隐藏任务栏弹出瞬间胶囊高频向上漂移
- **版本 / 提交**：V1.0–V1.4 → V1.4.1 修复（`8fc9084`） · **严重度**：P1
- **来源**：群二 `momo`（附图实锤：Win11 居中任务栏带天气小组件，每次状态栏弹出时胶囊偶发上漂）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Taskbar/TaskbarDockService.cs`、`TaskbarMotionPolicy.cs`、`src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs`
- **根因**：① `SetWindowPosition` 拿着动画过渡期的过期 `GetWindowRect` 去调 `ScreenToClient(taskbarHandle, ...)`，在任务栏上滑期间算出负 Y 坐标把子窗顶出任务栏；② 高频 `WinEvent` 回调突发推进 `TaskbarMotionPolicy` 的稳定计数，导致任务栏还没滑到位就提前结算定位。
- **修复**：`SetWindowPositionCore` 彻底弃用 `ScreenToClient`，将停靠子窗直接锚定在任务栏客户区原点 `(0, 0)` 并优先使用 `GetClientRect` 尺寸（配 `SWP_ASYNCWINDOWPOS`）；`TaskbarMotionPolicy.ShouldAdvanceObservation` 规定移动期间矩形未变时仅允许定时稳定计时器递增稳定样本。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/TaskbarDeadlockAndAutoHideTests.cs`

### BUG-005｜Win11 副屏任务栏 XAML 宿主检测漏判（`FindWindowEx` 仅查一层）
- **版本 / 提交**：V1.0–V1.3 → V1.4 修复（`f3a5458`） · **严重度**：P1
- **来源**：多屏副屏 Win11 任务栏布局实测
- **涉及文件**：`src/AFMediaBar/Classes/Services/Taskbar/TaskbarOccupiedAreaProbe.cs`
- **根因**：判断任务栏是否为 Win11 XAML 宿主时，原代码只做了一层 `FindWindowEx(taskbarHandle, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null)`，但副屏 `Shell_SecondaryTrayWnd` 下该桥接类嵌套在更深层子窗口中，导致漏判并退回旧版探测路径。
- **修复**：改为递归 `HasDescendantWithClass(taskbarHandle, "Windows.UI.Composition.DesktopWindowContentBridge", maxDepth: 6)`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/TaskbarOccupiedAreaServiceTests.cs`

### BUG-006｜任务栏固定宽度模式下歌词过早截断、右侧留白且跑马灯不重播
- **版本 / 提交**：V1.3–V1.4 → V1.4.1 修复（`b97c46e`） · **严重度**：P0
- **来源**：群二 `Saturn`（V1.4 宽胶囊歌词在 ~35% 处渐隐截断）、群二 `顾君尘`（~40% 处截断，每次重设一次宽度才撑满）
- **涉及文件**：`src/AFMediaBar/Components/TaskBarMediaControl.xaml.cs`、`TaskBarMediaControl.Animation.cs`、`TaskBarMediaControl.Lyrics.cs`
- **根因**：切歌或前奏切入歌词时，固定宽度几何测算沿用了自动宽度缓存或尚未同步的旧 `state.Base`，且 `EnsureMeasuredMediaTextWidth` 依赖 `DesiredSizeChanged` 订阅与指纹去重，在固定宽度外框未变时跳过了完整水平歌词几何重算。
- **修复**：引入单一权威 `ResolveCurrentTitleBaseText()`、`ResolveCurrentPrimaryLength()` 与按文本/字号缓存的 `EnsureMeasuredMediaTextWidth()`，在每次歌词呈现与切歌时强制同步刷新全宽几何与跑马灯重播。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/FixedWidthLyricLayoutTests.cs`

### BUG-007｜Win11 居中任务栏图标较多或开小组件时 `Auto` 误切右对齐贴向「开始」键
- **版本 / 提交**：V1.1–V1.3 → V1.4 修复（`2ddb4aa`） · **严重度**：P1
- **来源**：群二 `清欢挽歌`、群一 `只要芝士满满灌`
- **涉及文件**：`src/AFMediaBar/Classes/Services/Taskbar/TaskbarAutoPositionPolicy.cs`
- **根因**：Win11 居中任务栏应用打开较多导致右侧空隙被挤压仅剩左侧可用时，原策略把“单段可用空闲”一律判为 `End` 右对齐，结果胶囊被吸附到左侧空隙最右端——紧贴「开始」按钮左侧，并随歌词长度伸缩不断向左跳动。
- **修复**：扩展 `TaskbarAutoPositionPolicy`，当目标区间位于任务栏左端、位于居中图标集群左侧（`CenteredIconClusterMinimumPixels = 200`）或完全落在任务栏左半侧时，保持 `TaskbarBarPosition.Start` 左锚定。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/TaskbarVerticalAndLeftAlignTests.cs`、`TaskbarRestLayoutPolicyTests.cs`

### BUG-008｜Windows 10 独立桌面音乐卡片外圈出现 1px 灰色矩形外框
- **版本 / 提交**：V1.3–V1.4 → V1.4.1 修复（`6779efb`） · **严重度**：P1
- **来源**：评论区 `Slivery-9`（「win10 用独立桌面卡片时会有一圈灰色框」）
- **涉及文件**：`src/AFMediaBar/Views/Windows/DesktopMusicCardWindow.xaml`、`DesktopMusicCardWindow.xaml.cs`、`src/AFMediaBar/Classes/Services/Appearance/WindowAppearanceService.cs`
- **根因**：WPF-UI `FluentWindow` 默认 `ControlTemplate` 内嵌 `ClientAreaBorder`，在 Windows 10（build `< 22000`）上 `ApplyDefaultWindowBorder()` 会强制围绕整个透明分层窗口矩形注入 1px 不透明灰框（`#7A7A7A` / `#3A3A3A`），叠加原生 `WS_CAPTION | WS_THICKFRAME` 与 DWM 非客户区绘制。
- **修复**：`DesktopMusicCardWindow.xaml` 覆写精简 `ControlTemplate` 绕过 `ClientAreaBorder`；`WindowAppearanceService.ClearPerPixelWindowBorder` 归零 `BorderThickness`/`BorderBrush`；`DesktopCardWindowFramePolicy` 在 Win10 上清除 `WindowChrome`、剥离 `NativeFrameStyleMask (0x00C4_0000)` 并调用 `DwmSetWindowAttribute(DWMWA_NCRENDERING_POLICY, DWMNCRP_DISABLED)`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/FocusHandshakeAndWin10CardTests.cs`

### BUG-009｜Explorer 重启后 SMTC 媒体会话永久失联与 Win10 1809/22H2 兼容缺口
- **版本 / 提交**：V1.0–V1.2 → V1.3 修复（`3d44bc8`、`bfdca9c`、`73d7f56`） · **严重度**：P1
- **来源**：Windows 10 1809/22H2 兼容审查与 Explorer 重启复测
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/MediaSessionCatalog.cs`、`MediaSessionService.cs`、`MediaSessionService.Metadata.cs`、`src/AFMediaBar/Views/Windows/MainWindow.xaml.cs`
- **根因**：① `explorer.exe` 重启重建任务栏后旧 `MediaManager` 包装会话全部失效，且无退避重试重连机制；② Win10 同步读取 SMTC 元数据与封面易阻塞 UI；③ `MainWindow` 检查全屏窗口是否带标题栏时未验证完整 `WS_CAPTION (WS_BORDER | WS_DLGFRAME == 0x00C0_0000)`，误将仅带 `WS_BORDER` 的无边框全屏游戏/视频当成普通窗口（`73d7f56` 修复）。
- **修复**：`MediaSessionCatalog.ReconnectAsync` 以版本号防竞态重建目录，`MediaSessionService.ReconnectSystemSessions` 按 `[1.2s, 3s, 6s]` 梯度重试重连；异步化元数据与缩略图读取；`MainWindow.HasWindowCaptionStyle` 改为完整掩码比对并引入显示器交集覆盖率 `ComputeMonitorIntersectionCoverage`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/MediaSessionRecoveryPolicyTests.cs`、`SessionMetadataReadTests.cs`

### BUG-010｜多屏副屏桌面卡片缺少角落快选定位
- **版本 / 提交**：V1.3–V1.4.1 体验缺口 → `V1.4.2-dev` 当前开发批次 · **严重度**：P2
- **来源**：群二 `醒`（「能在主屏全屏做别的事情的时候自动显示在副屏左下角吗」）
- **涉及文件**：`src/AFMediaBar/Views/Pages/DisplayModesPage.xaml`、`src/AFMediaBar/Views/Windows/DesktopMusicCardWindow.xaml.cs`
- **根因**：独立桌面卡片仅支持手工拖拽跨屏定位，未在设置面板提供「副屏目标显示器 + 四角快选」交互，导致多屏用户每次换屏或全屏避让时定位繁琐且易偏离工作区边缘。
- **修复**：在 `V1.4.2-dev` 当前批次为桌面卡片补齐副屏角落选择器（支持按目标副屏工作区一键落位四角并持久化）。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

---

## B. 多平台进度跳转与时间轴

### BUG-011｜`PanelSeekConfirmation` 缓冲 >1.25s 误报超时，且歌词帧调用 `Read` 提前吞掉超时提示
- **版本 / 提交**：V1.0–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P0
- **来源**：红队审计 + 在线高码率曲目跳转缓冲实测
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/PanelSeekConfirmation.cs`、`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Lyrics.cs`
- **根因**：① 在线播放点击跳至 `100s` 后，播放器缓冲 `1.4s` 再从 `100.0s` 起播，此时 `held` 已外推到 `101.4s`，超出 `ConfirmationToleranceSeconds (1.25s)` 导致真实成功的跳转被拒并最终误报超时（2× 倍速缓冲 `0.8s` 同理）；② 面板高频 `UpdateLyrics()` 调用了带状态变更副作用的 `_seekConfirmation.Read(...)`，在超时临界帧提前消费并清空 `_pending`，导致随后 `UpdateProgress()` 读到 `None` 而吞掉错误提示。
- **修复**：新增 `IsReportedPositionConfirmed` 接受 `[min(target, held), max(target, held)] ± 1.25s` 区间，同时对比 `unseekedProjected` 拒绝留在原播放轨迹的未跳转心跳；拆分只读无副作用 `Peek(snapshot, now)` 专供 `TaskbarFullPanelWindow.Lyrics.cs` 使用。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/PanelSeekConfirmationTests.cs`（`BufferedAsyncSeekStartingAtTargetConfirmsWhileUnseekedTrajectoryDoesNot`、`PeekReportsTimeoutWithoutConsumingPendingState`）

### BUG-012｜QQ 音乐复用长生命周期 `_sharedManager` 导致 5~10s 进度滞后并反复误报跳转超时
- **版本 / 提交**：V1.4–V1.4.1 早期 → V1.4.1 修复（`5b8f591`） · **严重度**：P0
- **来源**：群三用户回拖进度卡慢反馈 + 真机 QQ 音乐回读抓包实锤
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/QQMusicProgress.cs`、`QQMusicSeekConfirmation.cs`、`QQMusicPlaybackMonitor.cs`
- **根因**：此前为控句柄把 `QQMusicProgress.TryGetFreshQQSessionAsync` 改成了缓存单例 `_sharedManager`，但 Windows SMTC 长生命周期管理器对 QQ 音乐的时间轴刷新滞后高达 5~10 秒，导致用户每次拖动后在超时窗口内始终读回旧进度并弹出「播放器尚未确认跳转」；且托盘唤醒仅等 16ms/35ms 不足以让 TXGui 重建滑块命中区。
- **修复**：彻底删除 `_sharedManager`，严格仅在活跃跳转期间按需调用 `GlobalSystemMediaTransportControlsSessionManager.RequestAsync()`；托盘/最小化唤醒统一留足 `95ms` TXGui 布局恢复时间；引入底部原生时钟整秒确认兜底 `QQMusicSeekConfirmation.IsNativeClockConfirmed` 与单次补点策略 `ShouldRetryNativeClick`，并在确认后清除 `QQMusicPlaybackMonitor.WaitingForCommandSample`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs`（`NativeClockFallbackConfirmsRealJumpAndRejectsUnmovedPlayback`、`QQMusicProgressFreshSessionNeverReusesStaleSharedManagerAndPanelDoesNotSwapSliderToolTip`）

### BUG-013｜QQ 音乐跳转 `attempt == 10/14` 跨进程 UIA 锁死 TXGui + `PrewarmBarCache` 抢 `Gate` + 双重 `ApplySnapshot` 致「调进度卡一下」
- **版本 / 提交**：V1.4.1 (`5b8f591` / `edad78f`) 引入 → `V1.4.2-dev` 当前开发批次修复 · **严重度**：P0
- **来源**：真机 QQ 音乐进度拖拽体感微卡顿复现与性能剖析
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/QQMusicProgress.cs`、`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Interactions.cs`
- **根因**：三处叠加形成明显微卡顿（micro-stutter）：
  1. `QQMusicProgress.SeekAsync` 在点击后仅 `220ms (attempt == 10)` 与 `300ms (attempt == 14)` 就对 QQ 音乐窗口执行跨进程 UIA 全树遍历 `FindBar`，同步阻塞 `TXGuiFoundation` 主 UI 线程，干扰正在进行的跳转解码与界面重绘；
  2. `QQMusicProgress.PrewarmBarCache` 在后台任务里抢占与 `TrySeekAsync` **同一把**静态锁 `SemaphoreSlim Gate = new(1)`，用户鼠标悬停进度条后立刻按下拖拽时，真实点击被迫排队等待预热 UIA 扫描结束；
  3. `TaskbarFullPanelWindow.Interactions.cs` 在 `SeekWithReadbackAsync` 返回 `SeekDispatchResult.Verified` 时，底层已通过 `SnapshotChanged` 发布并调用过一次 `ApplySnapshot`，随后 `CommitSeekAsync` 又同步调用第二次 `ApplySnapshot(confirmed)` 造成冗余布局与歌词重算。
- **修复**：推迟或消除跳转首 400ms 内的同步跨进程 UIA `FindBar` 扫描，优先依赖轻量 SMTC 轮询；将 `PrewarmBarCache` 与实时跳转的互斥/取消隔离，避免预热阻塞真实用户点击；消除确认回读后的重复 `ApplySnapshot` 调用。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs` & `HistoricalBugRegressionTests.cs`

### BUG-014｜QQ 音乐暂停态跳转恢复暂停硬编码 `v22` 且恢复后未拉取新 SMTC 会话
- **版本 / 提交**：V1.0–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队代码审计
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/QQMusicTransport.cs`、`QQMusicProgress.cs`
- **根因**：QQ 音乐在暂停态被点击进度条后会自动开始播放，需由 `QQMusicTransport.TryLaunchAsync("/playcontrol", "pause", ...)` 恢复暂停；但原代码硬编码 `info.FileMajorPart != 22`，导致非 v22 主版本客户端无法恢复暂停；同时发完 `pause` 指令后未延迟刷新 `activeSession`，继续沿用旧会话读回过期播放状态。
- **修复**：将版本校验放开至 `info.FileMajorPart < QQMusicProgress.MinimumSupportedMajorVersion (20)`；在 `pauseRestored` 后等待 `80ms` 重新拉取 `TryGetFreshQQSessionAsync`，且在原生时钟兜底分支遇到 `pauseRestored` 时强制复测实时原生时钟。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs`（`RedTeamGuardsVerifyQQTransportPrewarmSettingsSearchAndDarkModeBadge`）

### BUG-015｜QQ 音乐连续快拖起点污染、暂停态原生时钟漂移与多僵尸 SMTC 会话消歧失败
- **版本 / 提交**：V1.4.1 → V1.4.2-dev 修复（`67f2428`、`edad78f`） · **严重度**：P1
- **来源**：红队审计 + QQ 音乐连续快拖/崩溃重启实测
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/QQMusicProgress.cs`、`QQMusicPlaybackMonitor.cs`
- **根因**：① 连续快速拖拽时，上一次原生时钟确认后的 `snapshot.TimelineUpdatedAt` 已新于旧 SMTC 的 `timeline.LastUpdatedTime`，但仍用旧 SMTC 位置与旧时间戳做起点计算，引发反转时间戳回弹；② `67f2428` 前无论播放还是暂停，原生时钟确认都硬加 `+0.5s` 导致暂停态时钟前漂；③ QQ 音乐崩溃重启后 Windows 残留多个 `QQMusic.exe` SMTC 会话时，`TryGetFreshQQSessionAsync` 写死 `matches is { Length: 1 }` 直接返回 `null` 放弃刷新。
- **修复**：比较 `snapshot.TimelineUpdatedAt > timeline.LastUpdatedTime`，以较新时钟为 `projectedPosition` 与 `effectivePreviousUpdate`；抽离 `ProjectNativeClock` 在暂停态冻结在 `confirmedSeconds`、播放态按真实耗时外推；`TryGetFreshQQSessionAsync(expected)` 在多会话场景下通过 `TryGetMediaPropertiesAsync()` 按曲名精确消歧唯一存活会话。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs`（`ProjectNativeClockAdvancesPlayingElapsedTimeAndFreezesWhenPaused`）

### BUG-016｜QQ 音乐旧版客户端（`< v20`）静默降级缺少应用内提示
- **版本 / 提交**：V1.4.1 → `V1.4.2-dev` 当前开发批次 · **严重度**：P2
- **来源**：交流群旧版 QQ 音乐用户反馈（进度条拖不动 / 歌词只显第一句）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/QQMusicProgress.cs`、`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.xaml.cs`
- **根因**：`QQMusicProgress.EvaluateClientVersionCore` 检测到 `< MinimumSupportedMajorVersion (20)` 的旧版 `QQMusic.exe` 时，仅设置 `IsLegacyClientDetected = true` 并写入后台诊断日志，用户界面无任何提示，导致用户以为 Melos 故障。
- **修复**：基于 `QQMusicProgress.IsLegacyClientDetected` / `LegacyClientVersion` 在应用内展示明确引导提示，指引升级至最新桌面版 QQ 音乐。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs` & `HistoricalBugRegressionTests.cs`

### BUG-017｜酷狗音乐 / foobar2000 在 `MemoryPruneLevel.Idle` 档停表导致第 2 首歌起时间轴永久停摆
- **版本 / 提交**：V1.3–V1.4.1 → V1.4.2-dev 修复（`67f2428`） · **严重度**：P0
- **来源**：群一 `5rrrr`（「还以为突然修好了，下一首又没进度显示了」）、群二/三 `泰迪熊`（酷狗最新桌面版、非迷你模式、非管理员仍不滚歌词）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/MediaSessionService.cs`、`MediaSessionService.PlaybackMode.cs`
- **根因**：`UpdateKugouTimelineTimer` 与 `UpdateFoobarTimelineTimer` 原启停条件为 `isPlaying && _pruneLevel < MemoryPruneLevel.Idle`。用户放着歌不碰鼠标键盘几分钟后，内存协调器切入 `Idle` 档直接关停了轮询定时器，导致切到下一首歌后 `_kugouState` / `_foobarTimelineState` 被清空却再也不触发新读取，时间轴与歌词永久死在 `00:00` /「暂无进度信息」。
- **修复**：改为 `_pruneLevel < MemoryPruneLevel.DisplayOff && (isPlaying || needsInitialRead)`；新增 `ResolveFallbackTimelinePollInterval`：首帧缺失时 `500ms` 速采，常规 `1250ms`（酷狗）/ `1000ms`（foobar），`Idle` 档降至 `2000ms` 低功耗保活。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`（`FallbackTimelineTimersStayActiveUnderIdleAndRecoverQuicklyWhenInitialStateMissing`）

### BUG-018｜酷狗音乐 / foobar2000 暂停一段时间后恢复播放，进度条瞬间前跳
- **版本 / 提交**：V1.3–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队时间轴状态机审计
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/MediaSessionService.cs`
- **根因**：酷狗与 foobar2000 暂停时不轮询，但暂停瞬间未结算已播时长并刷新 `UpdatedAt`；暂停数分钟后点恢复播放时，外推公式用 `now - 旧 UpdatedAt` 把整段暂停时长直接加进进度条，造成大跨度瞬移。
- **修复**：在 `PreparePublishDisplayLocked` 检测 `playStateChanged`：进入暂停时结算 `Position + elapsed` 并写入 `UpdatedAt = now`；恢复播放时立刻重锚 `UpdatedAt = now` 并异步强制触发一次 `RefreshPlaybackModeAsync` / `RefreshFoobarTimelineAsync(force: true)`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs` & `HistoricalBugRegressionTests.cs`

### BUG-019｜酷狗 / foobar2000 单次读空导致进度闪断，托盘永久隐藏后旧时钟钉死不清除
- **版本 / 提交**：V1.3–V1.4.1 → V1.4.2-dev 修复（`67f2428`、`edad78f`） · **严重度**：P1
- **来源**：红队韧性测试与酷狗托盘态实测
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/MediaSessionService.PlaybackMode.cs`
- **根因**：早期单次 MSAA 读空（如酷狗切皮肤或瞬时缩入托盘）立刻清空 `_kugouState`，引起界面闪烁「暂无进度信息」；`67f2428` 改为读空永久保留旧值后，又引发播放器彻底隐藏不可读时过期时钟永远钉死不释放。
- **修复**：`edad78f` 引入 `_kugouNullReads` / `_foobarNullReads` 与 `MaxConsecutiveFallbackNullReads = 3`：吸收前 2 次瞬时读空，连续 3 次为空即清空过期状态，切歌时计数归零。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`

### BUG-020｜酷狗多 `kugou_ui` 窗口误放弃、跑马灯 0/2 空格与年份折断失配、底栏分组拆分丢时钟
- **版本 / 提交**：V1.1–V1.4.1 → V1.4.2-dev 修复（`67f2428`） · **严重度**：P0
- **来源**：群一 `5rrrr`、群二/三 `泰迪熊` 酷狗进度持续失效排查
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KugouClientControls.cs`、`KugouFavorite.cs`
- **根因**：① 酷狗运行期间会创建多个同类名 `kugou_ui` 辅助窗（桌面歌词/浮窗/隐藏宿主），原代码看到候选窗口数 >1 直接放弃；② 跑马灯标题旋转逻辑仅认单空格且无法匹配带年份后缀（如 `酷狗音乐2024`）或年份被跑马灯截断、多歌手分隔符的场景；③ 新版酷狗皮肤把曲目名与 `MM:SS / MM:SS` 时钟拆进了底栏不同子分组，且原代码固定 2 层遍历找不着深层节点。
- **修复**：新增 `SelectBestWindow`（优先可见主窗与最大面积，仍严格拒绝跨多进程混用）；重构 `TryExtractRotatedCaptionBody` 兼容 0/1/2 空格与版本年份折断、多歌手分隔符 `ArtistSeparators`；新增 `TryReadClockFromFooter` 在窗题已严格匹配曲目时安全采用底栏唯一时钟，并用有界 `Descendants`（`FooterSearchDepth = 6`、`MaxFooterScanNodes = 200`）统一替换 `KugouClientControls` 与 `KugouFavorite` 的硬编码层数遍历。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`（`SelectBestWindowPrefersVisibleMainWindowAndRejectsMultipleProcesses`、`MatchesVersionedEditionCollaborationAndZeroOrDoubleSpaceRotatedCaptions`）

### BUG-021｜酷狗/网易云小步长跳转误确认、酷狗子窗 DPI 偏移与信号量取消 `SemaphoreFullException`
- **版本 / 提交**：V1.4.1 (`67f2428`) → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队 P0/P1 审计
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KugouClientControls.cs`、`NetEaseProgress.cs`
- **根因**：① 长曲目（如 15 分钟电台/交响乐）按滑块像素宽度放大容差后，`requestedDelta <= tolerance` 会直接放行 `±5s` / `+2.5s` 丢点击的未移动进度；② 酷狗滑块可能隶属独立子 HWND，直接向顶层主窗发点击坐标有偏移；③ `Access.WaitAsync(..., token)` 被取消抛出后，`finally` 无条件调 `Access.Release()` 引发 `SemaphoreFullException`。
- **修复**：仅在 `requestedDelta <= 1.0` 免检位移，其余必须满足朝目标方向 `directionalMovement >= min(1.0, requestedDelta * 0.4)`；通过 `oleacc.dll` `WindowFromAccessibleObject` 定位滑块真实子 HWND 并切换其 DPI 上下文；所有 `Access.WaitAsync` 均以 `bool acquired` 守卫 `Access.Release()`，酷狗补点延迟由 `~300ms (attempt == 5)` 调优为 `~400ms (attempt == 7)` 防在线缓冲二次点击。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`、`NetEaseMediaProviderTests.cs`

### BUG-022｜网易云 3.1.44 开启 SMTC 后双会话/单歌手/`localTrack` 失配，后台切歌与跳转弹出主窗口
- **版本 / 提交**：V1.0–V1.3 → V1.2 (`a0eff76`) & V1.4 (`2ddb4aa`) 修复 · **严重度**：P0
- **来源**：群一 `竹子竹`、`阿迪`（切歌弹网易云大窗）、群二 `Rokkor`（网易云 3.1.44 开 SMTC 反而无歌词无进度、关了拖不动进度）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/NetEaseMediaProvider.cs`、`NetEaseProgress.cs`、`NetEaseTransport.cs`、`MediaSessionService.cs`、`src/AFMediaBar/Classes/Services/Players/NetEaseTrackMetadataReader.cs`
- **根因**：① 网易云 3.1.44 同时注册 `winrt_utils.dll` 与 CEF 两个 `cloudmusic.exe` SMTC 会话导致单会话过滤拒绝合并；② 3.1.44 SMTC 仅上报 `artists[0].name` 与 `playingList` 全歌手串不相等，且含括注别名（如 `明知故犯 (You know that I feel bad)`）及 `localTrack.origin` 结构；③ 后台播控/跳转走 `orpheus:// --webcmd` 会触发网易云 `activeWindow({from:"webmsg"})` 强拉主窗口到前台。
- **修复**：`MediaSessionService.ResolveMatchedProviderSnapshot` 允许在多 SMTC 会话下按有效曲名合并内存时钟；`NetEaseMediaProvider` 新增 `TitlesMatch`（兼容全/半角括注别名）与 `ArtistsMatch`（先做原始前缀匹配保护如 `Tyler, The Creator` 含逗号艺名，再按分隔符比对）；`NetEaseTrackMetadataReader` 依次回退 `track → localTrack.origin → localTrack`；`NetEaseTransport` 与 `NetEaseProgress` 改走静默 MSAA 与 CEF 渲染器直接点击（绝不调 `ShowWindow`），仅在网易云已处前台时才允许 `--webcmd`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/NetEaseMediaProviderTests.cs`、`NetEaseTrackMetadataTests.cs`、`NetEaseTransportTests.cs`

### BUG-023｜网易云 3.1.44「相似歌曲推荐 / 心动模式 / 私人漫游」下 `playingList`/`fmPlay` 未命中致「暂无进度信息」
- **版本 / 提交**：V1.3–V1.4.1 → `V1.4.2-dev` 当前开发批次 · **严重度**：P1
- **来源**：群一 `1010`（「不对是相似歌曲推荐 暂无进度信息，版本是 3.1.44，V1.3，日推和歌单是正常的」）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Players/NetEase.cs`、`src/AFMediaBar/Classes/Services/Media/NetEaseMediaProvider.cs`、`MediaSessionService.cs`
- **根因**：网易云 3.1.44 在相似歌曲推荐 / 心动模式 / 私人漫游等推荐流播放时，客户端不把当前曲目写入 `WebData\file\playingList` 或 `fmPlay`。尽管 `NetEase.GetPlayerInfo` 已从进程内存读出有效的 `identity`、`Duration`、`Schedule` 且 SMTC 已提供曲名/歌手，但 `TryLoadTrackMetadata` 查两份本地文件皆未命中即直接返回 `null`，导致整个内存时间轴被丢弃、界面退化为「暂无进度信息」。
- **修复**：在 `V1.4.2-dev` 当前批次为 `NetEase` 内存读数路径增加 SMTC 元数据兜底：当本地列表未命中但内存时钟有效且 SMTC 存在活跃曲目时，允许借用 SMTC 标题/歌手/封面承接内存精确进度与歌词同步。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/NetEaseMediaProviderTests.cs` & `HistoricalBugRegressionTests.cs`

### BUG-024｜网易云缓存滑块坐标在视图切换（底栏 ↔ 黑胶页）后失效与缓冲期重复点击
- **版本 / 提交**：V1.4.1 (`7d07390`) 引入缓存 → V1.4.2-dev 修复（`67f2428`、`edad78f`） · **严重度**：P1
- **来源**：红队实测网易云切换黑胶歌词页后首次拖拽进度条超时
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/NetEaseProgress.cs`、`NetEaseMediaProvider.cs`
- **根因**：网易云底栏视图与黑胶全屏歌词页的 CEF 渲染宿主尺寸完全相同，但进度滑块坐标完全不同，命中旧缓存会点空；若不经时钟二次核验直接重点击，又会在在线音频缓冲期间误触发二次跳转。
- **修复**：`67f2428` 为 `NetEaseProgress` 增加悬停预热 `PrewarmBarCache` 与 `CachedBarFastPollAttempts` 快速未命中探测，自动重扫滑块并静默补点；`edad78f` 在重定位滑块后先读一次实时时钟确认是否缓冲已落地，未落地且确实偏移或时钟未动才补点，并将总轮询提升至 `ReadbackPollAttempts = 50`（1s）。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/NetEaseMediaProviderTests.cs`（`CachedBarMissRetryDetectsViewGeometryChangeOrUnmovedClock`）

### BUG-025｜网易云 `TrySeekAsync` 未校验快照连贯性，跨曲/空标题时错发点击
- **版本 / 提交**：V1.4–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队审计
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/NetEaseMediaProvider.cs`
- **根因**：旧校验仅做 `PanelSeekConfirmation.SameTrack(current, snapshot with { SourceId = MemoryPlayerSourceId })`，未拦截 `snapshot.Title` 为空、时长为 0 或与内存曲目时长偏差超过 2s 的半初始化状态，也不兼容 3.1.44 单歌手截断匹配。
- **修复**：升级前置守卫为 `snapshot.IsConnected`、`current.Duration > 0`、拒绝空标题覆盖、走 `MatchesSystemRecording(snapshot, current)` 且要求时长差 `< 2s`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/NetEaseMediaProviderTests.cs`

### BUG-026｜洛雪音乐（LX Music）与 AIMP 跳转后缺 `SignalWake()` 导致回读迟缓
- **版本 / 提交**：V1.1–V1.4.1 → V1.4.2-dev 修复（`67f2428`） · **严重度**：P2
- **来源**：多播放器跳转一致性巡检
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/LxMusicMediaProvider.cs`、`AimpMediaProvider.cs`
- **根因**：两款独立提供器发送跳转指令成功后未主动唤醒后台轮询循环，必须干等到下一个轮询周期结束 UI 才能收到新进度，易拉长确认等待甚至触发误超时。
- **修复**：跳转成功分支立即调用 `SignalWake()` 触发即时回读。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-027｜波点音乐重缓冲发出重复 `mpv playing=true` 日志导致时间轴倒退
- **版本 / 提交**：V1.3 (`0e71de1`) → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队审计波点音乐本地日志状态机
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/BodianLocalStateReader.cs`
- **根因**：`TryParseMpvPlayingEvent` 仅在 `!playing`（切暂停）时把 `timestamp - _anchorTimestamp` 结算进累计播放时长；在线流媒体重缓冲时 mpv 会连续打印多条 `playing=true`，代码直接覆写 `_anchorTimestamp` 却丢弃了前一段已播时间，导致进度与歌词向前回退。
- **修复**：去掉 `!playing` 限制，只要 `_hasPlayedCurrentTrack && _logIsPlaying == true && _anchorTimestamp != default` 即先累加已播耗时再重设锚点。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/BodianMusicProviderTests.cs`

### BUG-028｜独立桌面卡片暂停跳转永久卡死、细条跨曲误跳与歌词行点击未串行确认
- **版本 / 提交**：V1.3–V1.4.1 → V1.4.2-dev 修复（`67f2428`、`edad78f`） · **严重度**：P1
- **来源**：红队审计桌面卡片跳转链路
- **涉及文件**：`src/AFMediaBar/Views/Windows/DesktopMusicCardWindow.xaml.cs`、`DesktopMusicCardWindow.Styles.cs`
- **根因**：① 桌面卡片未引入 `PanelAudioCommandQueue` 与 `ConfirmationTimeout` 超时退出，且暂停态跳转无法按 `SeekDispatchResult` 区分确认/失败，造成进度条锁死在等待态；② 极简细条进度条（`HairlineProgress`）与上下句歌词点击直接裸调 `_mediaSessionService.SeekAsync(...)`，跨曲切换时可能把旧歌比例跳到新歌上且未释放鼠标捕获。
- **修复**：桌面卡片全面接入 `_seekCommandQueue`、`SeekWithReadbackAsync`、`ConfirmationTimeout` 与 `SameTrack` 校验；所有入口（滑块、细条、前后歌词按钮）统一收口至 `CommitDesktopSeekAsync` 并在按下时预热及推进 `_seekDispatchVersion`，切歌/关窗时显式 `ReleaseMouseCapture()`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs`（`DesktopCardSeekHandlersUseUnifiedCommitAndPrewarm`）

### BUG-029｜专注模式快速连续跳转未做版本覆盖，旧请求晚到倒拨新进度
- **版本 / 提交**：V1.0–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队并发审计
- **涉及文件**：`src/AFMediaBar/Views/Windows/FocusLyricsWindow.cs`
- **根因**：Focus 页面 `seek` 消息直接 `await _media.SeekAsync(target)`，连续点击歌词行或拖进度条时多个异步跳转并发执行，先发慢到的旧请求会覆盖后发的新目标，且 `_closed` 非 `volatile` 存在跨线程可见性风险。
- **修复**：引入递增 `_seekVersion` 与 `volatile bool _closed`，改调 `_media.SeekWithReadbackAsync(target, () => !_closed && version == Volatile.Read(ref _seekVersion))` 使被覆盖的旧请求在队列或回读前即时放弃。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-030｜任务栏胶囊底条拖动缺少预热且手动选中 YouTube Music 标签断连后阻断自动发现
- **版本 / 提交**：V1.1–V1.4.1 → V1.3 (`31e31c2`) & V1.4.2-dev (`edad78f`) 修复 · **严重度**：P2
- **来源**：跨入口跳转延迟核查 & YouTube Music 网页端断连实测
- **涉及文件**：`src/AFMediaBar/Components/TaskBarMediaControl.xaml.cs`、`src/AFMediaBar/Views/Windows/TaskbarWindow.xaml.cs`、`src/AFMediaBar/Classes/Services/Media/MediaSessionService.cs`
- **根因**：① 胶囊底部进度条按下时未通知 `MediaSessionService.PrewarmSeekTarget()`，首次直接拖任务栏进度条总落入冷扫描；② `31e31c2` 前手动选中 `YouTubeMusicWebProvider` 后网页标签关闭，选择状态未清除导致阻断后续会话自动发现。
- **修复**：`TaskBarMediaControl` 新增 `ProgressSeekPrewarmRequested` 事件由 `TaskbarWindow` 路由至 `MediaSessionService.Current?.PrewarmSeekTarget()`；`31e31c2` 修复 `ResolveSnapshot` 在断连时清理残留手工选态。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/StandaloneMediaSelectionTests.cs`

### BUG-064｜网易云 `3.1.44` 在跨屏 / 混合 DPI 副屏下 CEF MSAA 坐标垂直偏移 156 px 导致全部拖动跳转失效并误抢焦点
- **版本 / 提交**：V1.3–V1.4.1 → V1.4.2-dev 实机排查修复 · **严重度**：P0
- **来源**：本机实测网易云 `3.1.44.205670`（4K 175% 主屏 + 1080p 100% 副屏：`ClientToScreen = (-1920, 363)`，而 Chromium MSAA `document.accLocation = (-1920, 207)`，整体向上偏移 156 px）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/NetEaseProgress.cs`、`src/AFMediaBar/Classes/Services/Media/KugouClientControls.cs`
- **根因**：`NetEaseProgress.TryFindWidestBarInRenderer` 直接用 `barTop - ClientToScreen.Y` 计算 `Chrome_RenderWidgetHostHWND` 客户区点击 Y 坐标，在混合 DPI 副屏下将真实位于 `y=950` 的 3px 进度条误点到 `y=794`（命中中间歌单卡片，导致跳转 100% 超时且意外激活网易云窗口抢焦点）。
- **修复**：新增 `NetEaseProgress.TryMapAccessibleBarToClient`，优先以同坐标系 `document.accLocation` 为原点并按 `clientSize / docSize` 等比映射为渲染器客户区像素坐标（同步在 `KugouClientControls` 中补齐根文档相对映射兜底）。实机复测 4 组前跳/回跳/暂停跳转全部由 4s 超时变为 `50ms` 确认、误差 `±0.15s`、`fgChanged=False`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`（`NetEaseProgressMixedDpiAndRole57AndSimilarSongsStaleSmtcAreProtected`）

### BUG-067｜网易云 `3.1.44` 切歌时 `WindowsMediaController` 事件延迟 6–8 秒且兜底空读误落入 2 秒空闲休眠，导致新曲元数据与进度卡滞
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P1
- **来源**：本机实测网易云 `3.1.44.205670`「相似歌曲」切下一首（`05:34:43.267` 切到《遐想 - 郑润泽》`id=2018733994`，探针 `05:34:44.526` 已直接从 WinRT SMTC 与主窗口标题读到新歌，而运行中的 Melos 直到 `05:34:51.123` 才收到 `OnAnyMediaPropertyChanged`，期间先睡了 2.0s 空闲周期，又被旧 SMTC 拦住 6.6s）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Players/NetEase.cs`、`src/AFMediaBar/Classes/Services/Media/NetEaseMediaProvider.cs`、`src/AFMediaBar/Classes/Services/Media/MediaSessionService.cs`、`src/AFMediaBar/Classes/Services/Media/MediaSessionService.Metadata.cs`
- **根因**：① `NetEase.GetPlayerInfo` 在切歌后进入 450ms 元数据宽限返回 `null` 时，`NetEaseMediaProvider.PollAsync` 直接走 `IdlePollIntervalMilliseconds`（2000ms）休眠；② `ReadMemoryPlayerInfo` 仅读取滞后的 `_sessionSnapshot.Title`，忽视已实时切至新曲的主窗口标题（且关闭 SMTC 时无法识别相似歌曲）；③ 当内存提供器已切到新歌或刚退出旧歌而缓存 SMTC 仍停留在上一首时，`MediaSessionService` 未主动触发限频 `RefreshSnapshot(refreshMetadata: true)` 刷新 WinRT SMTC，只能干等 6–8 秒后的迟到事件。
- **修复**：① `NetEase.IsAwaitingMetadataFallback` 标记切歌宽限等待态，期间轮询维持 `233ms` 快拍；② `NetEaseMediaProvider.ResolveExpectedTrackMetadata` 在 SMTC 关闭、或 SMTC 仍滞留上曲而主窗口标题已切换为新曲时，优先采用主窗口标题兜底；③ `MediaSessionService.ShouldRequestNetEaseSmtcMetadataRefresh` 在网易云内存快照与缓存 SMTC 错配时按 1000ms 间隔最多主动拉取 3 次最新 SMTC 属性，并在标题变更时同步置位 `_artworkRefreshNeeded`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`（`NetEaseProgressMixedDpiAndRole57AndSimilarSongsStaleSmtcAreProtected`）

### BUG-065｜网易云 `3.1.44` 底部播放/暂停按钮 MSAA Role 变为 `57`（`ROLE_SYSTEM_BUTTONMENU`）导致关 SMTC 后台播控失效
- **版本 / 提交**：V1.3–V1.4.1 → V1.4.2-dev 实机排查修复 · **严重度**：P0
- **来源**：本机实测网易云 `3.1.44.205670`（`TrySendAsync("play"/"pause")` 在窗口前台和最小化态下均返回 `null`）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/NetEaseTransport.cs`
- **根因**：网易云 `3.1.44` 将底栏 40×40 红色播放/暂停大圆钮的 MSAA 角色从 `43`（`ROLE_SYSTEM_PUSHBUTTON`）改为 `57`（`ROLE_SYSTEM_BUTTONMENU`），而 `NetEaseTransport.CollectButtonsForward` 与锚点查找仅匹配 `Role == 43`，跳过主播放/暂停钮导致后台播控永远找不到目标。
- **修复**：`NetEaseTransport.IsTransportButtonRole` 同时接受 `43` 与 `57`，实机验证无论窗口在后台还是最小化至任务栏（`iconic=True`），`play/pause` 均 100% 即时生效且不弹窗不抢焦点。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`（`NetEaseProgressMixedDpiAndRole57AndSimilarSongsStaleSmtcAreProtected`）

### BUG-066｜网易云 `3.1.44`「相似歌曲」切歌时 SMTC 标题滞后数秒，兜底逻辑误把上一首歌名贴到新 song id 上
- **版本 / 提交**：V1.4.2-dev (`565d1db`) → V1.4.2-dev (`798dd15`) · **严重度**：P1
- **来源**：本机实测网易云 `3.1.44.205670` 点击首页「相似歌曲」（内存从 `id=3436855494`《自由的你》296.9s 切到 `id=300055`《你快乐所以我快乐》258.3s 后，网易云延迟约 7 秒才更新 SMTC 标题）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Players/NetEase.cs`
- **根因**：内存已切换至未入 `playingList`/`fmPlay` 的新 `song id`，但 450ms 宽限期满时网易云 SMTC 仍挂着上一首的旧歌名/歌手；旧逻辑未核对上曲缓存直接采用旧 SMTC 标题，导致错误拉取上一首歌的歌词与封面持续数秒。
- **修复**：新增 `NetEase.IsStalePreviousTrackSmtcFallback`：当 `identity` 已变且 SMTC 标题/歌手仍与上曲完全一致、且总时长偏差 `>2s` 时，等待 SMTC 翻转后再锁定新曲元数据（最长 12s，同长翻唱仅缓等 1.5s）。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`（`NetEaseProgressMixedDpiAndRole57AndSimilarSongsStaleSmtcAreProtected`）

### BUG-067｜网易云 `3.1.44` 切歌时 `WindowsMediaController` 事件延迟 6–8 秒且兜底空读误落入 2 秒空闲休眠，导致新曲元数据与进度卡滞
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev (`798dd15`) · **严重度**：P1
- **来源**：本机实测网易云 `3.1.44.205670`「相似歌曲」切下一首（`05:34:43.267` 切到《遐想 - 郑润泽》`id=2018733994`，探针 `05:34:44.526` 已直接从 WinRT SMTC 与主窗口标题读到新歌，而运行中的 Melos 直到 `05:34:51.123` 才收到 `OnAnyMediaPropertyChanged`，期间先睡了 2.0s 空闲周期，又被旧 SMTC 拦住 6.6s）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Players/NetEase.cs`、`src/AFMediaBar/Classes/Services/Media/NetEaseMediaProvider.cs`、`src/AFMediaBar/Classes/Services/Media/MediaSessionService.cs`、`src/AFMediaBar/Classes/Services/Media/MediaSessionService.Metadata.cs`
- **根因**：① `NetEase.GetPlayerInfo` 在切歌后进入 450ms 元数据宽限返回 `null` 时，`NetEaseMediaProvider.PollAsync` 直接走 `IdlePollIntervalMilliseconds`（2000ms）休眠；② `ReadMemoryPlayerInfo` 仅读取滞后的 `_sessionSnapshot.Title`，忽视已实时切至新曲的主窗口标题（且关闭 SMTC 时无法识别相似歌曲）；③ 当内存提供器已切到新歌或刚退出旧歌而缓存 SMTC 仍停留在上一首时，`MediaSessionService` 未主动触发限频 `RefreshSnapshot(refreshMetadata: true)` 刷新 WinRT SMTC，只能干等 6–8 秒后的迟到事件。
- **修复**：① `NetEase.IsAwaitingMetadataFallback` 标记切歌宽限等待态，期间轮询维持 `233ms` 快拍；② `NetEaseMediaProvider.ResolveExpectedTrackMetadata` 在 SMTC 关闭、或 SMTC 仍滞留上曲而主窗口标题已切换为新曲时，优先采用主窗口标题兜底；③ `MediaSessionService.ShouldRequestNetEaseSmtcMetadataRefresh` 在网易云内存快照与缓存 SMTC 错配时按 1000ms 间隔最多主动拉取 3 次最新 SMTC 属性，并在标题变更时同步置位 `_artworkRefreshNeeded`。实机验证切歌延迟由 8s 降至 `0.74s`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`（`NetEaseProgressMixedDpiAndRole57AndSimilarSongsStaleSmtcAreProtected`）

### BUG-068｜酷狗 `20.1.61` 限免/VIP 试听曲目将底栏时间文本覆写为 `'限时免费听'` 且锁争用误算空读清零进度，导致「下一首没进度/歌词不动」
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P0
- **来源**：社区高频反馈（`5rrrr`、`泰迪熊`）+ 本机实测酷狗 `20.1.61.28014`（播放《林俊杰 - 愿与愁》切歌返回后，底栏 `TextRole(41)` 连续 3 分钟被替换为 `'限时免费听'`，全树 338 节点零 `MM:SS/MM:SS`，但进度条 `accValue` 仍实时输出 `'21%' → '38%' → '72%'`；且红心/循环锁争用返回 `null` 触发 3 次空读清零 `_kugouState`）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KugouClientControls.cs`、`src/AFMediaBar/Classes/Services/Media/MediaSessionService.PlaybackMode.cs`、`src/AFMediaBar/Classes/Services/QQMusic/QQMusicFavoriteService.Client.cs`
- **根因**：① `TryReadClockFromFooter` 拿不到 `MM:SS/MM:SS` 直接返回 `null`，彻底放弃进度、跳转与循环模式；② `ReadAsync` 的 `Access.Wait(0)` 锁争用返回 `null` 与不可读无法区分，在红心（且因 `Duration 0→actual` 重复拉取两次）与切模式期间被累计进 `MaxConsecutiveFallbackNullReads=3` 并清空 `_kugouState`；③ 首次切歌空读误写入 `_kugouReadAt` 导致 500ms 快拍被 450ms 门禁跳过。
- **修复**：① 增加 64 条目曲目时长 LRU 缓存 + 外部 `knownDurationSeconds` 兜底，时钟缺失时解析进度条 `accValue` 百分比并做 1% 区间内单调平滑推进（`TryParseSliderPercent` / `ResolvePercentFallbackPosition`）；② `TryReadAsync` 返回 `KugouReadOutcome(State, IsBusy)`，锁争用不计空读不改时间戳，首次空读不节流；③ 酷狗红心去重键忽略 `Duration` 避免切歌双查抢锁；④ 放宽 `IsSource` 兼容微软商店/品牌 AUMId。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`、`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-069｜酷狗 `20.1.61` `kugou_ui` 常驻 `WS_EX_LAYERED` 且最小化客户区缩为 `276×45`，导致最小化/托盘态拖动进度 100% 失效
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P0
- **来源**：本机实测酷狗 `20.1.61.28014`（`exStyle=0x00080100`，最小化与托盘隐藏态 `TrySeekAsync` 均在 0–3ms 秒退 `confirmed=False`）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KugouClientControls.cs`
- **根因**：① `BackgroundPlayerWindow.TryOpen` 对已带 `WS_EX_LAYERED` 的窗口直接返回 `null`；② 最小化态 `GetClientRect` 缩为 `276×45` 任务栏占位矩形，而 `root.accLocation` 保持真实内部尺寸 `(-32000,-32000) 1855×1260`，按客户区比例缩放会把坐标压毁。
- **修复**：`KugouClientControls.TrySeekAsync` 不再依赖 `BackgroundPlayerWindow.TryOpen` 唤醒/透明化窗口；新增 `TryMapSliderInWindow`，在最小化/隐藏态直接采用未缩放的 `root.accLocation` 相对坐标直发 `WM_MOUSEMOVE/LBUTTONDOWN/LBUTTONUP`（零闪烁、不弹窗、不抢焦点），并兼容精简模式滑块名 `'调整歌曲进度'`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`

### BUG-070｜酷狗 `FindFooter` 未跳过不可见的歌词写真子树 `root/2`，导致 MSAA 扫描与拖动卡滞 2.5–15 秒
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P1
- **来源**：本机实测酷狗 `20.1.61.28014`（打开一次歌词写真页后，即使关闭写真页，正常态拖动耗时也从 `386ms` 退化至 `2,452ms`，写真页内甚至超时 `15,139ms`）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KugouClientControls.cs`
- **根因**：`FindFooter` 倒序遍历子节点时未检查 `STATE_SYSTEM_INVISIBLE (0x8000)`，每次轮询先爬完含数百节点的不可见 `root/2` 子树。
- **修复**：`FindFooter` 拆为「可见优先 + 不可见兜底」两阶段遍历，首轮跳过带 `0x8000` 标志的隐藏容器节点。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`

### BUG-071｜酷狗取消喜欢触发模态「安全验证」后禁用主窗并霸占信号量锁 3.4 秒
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P1
- **来源**：本机实测酷狗 `20.1.61.28014`（调用 `KugouFavorite.ApplyAsync(target=false)` 后弹出模态 `'安全验证'` 禁用主窗，轮询空转 3.4s 饿死进度读取）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KugouFavorite.cs`
- **根因**：点击前与确认循环内未检测 `IsWindowEnabled(player)` / `GetLastActivePopup(player)`。
- **修复**：新增 `HasBlockingModalPopup` 与 `IsBlockingModalCaption`，在主窗被模态弹窗禁用时立即在 ~200ms 内中止重试并释放锁（放行不禁用主窗的非模态 `'歌曲收藏成功'` 提示）。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`

### BUG-072｜酷狗跑马灯标题 `shift=9` 必判失配，且 SMTC 将专辑名置于 `AlbumArtist` `《...》` 削弱高清封面匹配
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P2
- **来源**：本机实测酷狗 `20.1.61.28014`（16 位跑马灯全轮换扫描中 `shift=9` `"- 酷狗音乐 杨丞琳 - 雨爱 "` 100% 误判 `false`；9/9 曲目 SMTC 缩略图仅 `120×120` 且 `AlbumTitle=""`、`AlbumArtist="《黑马》"`）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KugouClientControls.cs`、`src/AFMediaBar/Classes/Services/Media/MediaSnapshotBuilder.cs`
- **根因**：`TryExtractRotatedCaptionBody` 用含前导空格的 `match.Index` 判重，导致首字符为 `'-'` 时二次匹配前导空格偏移小 1 被误判重复；`MediaSnapshotBuilder` 未从酷狗 `AlbumArtist` 剥离 `《...》`。
- **修复**：改为比较连字符真实位置（并兼容全角空格、无空格 `Artist-Title` 与多歌手首名匹配）；新增 `MediaSnapshotBuilder.ResolveEffectiveAlbumTitle` 为酷狗提取 `《...》` 专辑名参与高清封面与歌词匹配。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/KugouClientControlsTests.cs`

### BUG-073｜酷我 `9.6.0.0` 在 175% DPI 屏下内部量化缩放为 `1.50x`，`KuwoFooter.Read` 硬用系统 DPI 导致 100% 返回 `null`
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P0
- **来源**：本机实测酷我 `9.6.0.0_W1`（4K 175% 屏 `GetDpiForWindow=168 -> 1.75x`，但酷我 `config.ini` `LastScale=1.500000`，`KuwoFooter.Read` 连续 8 首 100% 返回 `null`，Melos 全程无酷我记录）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KuwoFooter.cs`
- **根因**：`KuwoFooter` 硬编码 `scale = GetDpiForWindow / 96.0`，采样点落在 `±96px` 背景区而非真实 `±82.5px` 按钮区。
- **修复**：新增 `BuildScaleCandidates`（优先缓存档位，依次试探窗口缩放与酷我量化档位 `[1.5, 1.0, 1.25, 2.0, 1.75, ...]`，加黄色按钮宽比兜底）。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/PlayerFavoritesAndKuwoTests.cs`

### BUG-074｜酷我 `VipMusicPageDlg` 弹窗禁用主窗拦断播控，且最小化/托盘态 `KuwoFooter` 与 `WM_APPCOMMAND` / `TryOpen` 全失效
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P0
- **来源**：本机实测酷我 `9.6.0.0_W1`（播试听曲弹 VIP 窗后 `IsWindowEnabled=False`；最小化后 `WM_APPCOMMAND` 返回 `0`、`exStyle=0x00080100` 令 `BackgroundPlayerWindow.TryOpen` 返回 `null`）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KuwoFooter.cs`、`src/AFMediaBar/Classes/Services/Media/KuwoClientControls.cs`
- **根因**：① `KuwoFooter` 在 `!IsWindowEnabled` / `IsIconic` 时直接拒绝读取与点击；② 未缓存客户区按钮坐标。
- **修复**：按 `(hwnd, ClientWidth, ClientHeight)` 在窗口自身 DPI 上下文中缓存 `KuwoFooterClientLayout` 客户区坐标；最小化及 VIP 弹窗禁用态均直发 `WM_LBUTTONDOWN/UP` 到主窗（实测播/停/切歌/跳转 100% 生效且 `fgChanged=False`、不还原窗口）。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/PlayerFavoritesAndKuwoTests.cs`

### BUG-075｜酷我 `KuwoFooter.FindHeart` 5 个单像素边缘探针在 `1.50x` 下全部落空导致红心 100% 失效
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P1
- **来源**：本机实测酷我 `9.6.0.0_W1`（即使强行用 `1.50x` 找到底栏，`FindHeart` 仍 100% 返回 `(null, 0, 0)`）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KuwoFooter.cs`、`src/AFMediaBar/Classes/Services/Media/KuwoFavorite.cs`
- **根因**：1.50x 缩放下 1.5px 空心描边与抗锯齿灰阶（RGB 152）避开了 5 个固定单像素采样点。
- **修复**：改用限定在 `BT_Fav` 槽位内的区域统计 `FindHeartInBuffer`（实心红心像素计数 vs 浅/深色主题通用的空心轮廓四象限与中心背景对比度检测），并接入 `KuwoClientControls.Access` 锁与最小化安全退出。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/PlayerFavoritesAndKuwoTests.cs`

### BUG-076｜酷我真实音频由 `KwService.exe` 输出而非 `kwmusic.exe`，导致音频会话/频谱/独立音量失配
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查修复 · **严重度**：P1
- **来源**：本机实测酷我 `9.6.0.0_W1`（WASAPI 枚举显示 `kwmusic.exe` 始终 `Inactive/0.0000`，实际音频峰值为 `KwService.exe` `0.12–0.59`）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Audio/MediaSourceProcessResolver.cs`
- **根因**：`KnownSources` 中 `["kwmusic", "kuwo"]` 仅配置了 `["KwMusic"]`。
- **修复**：补齐为 `["KwMusic", "KwService"]`（保持 `KwMusic` 在前以确保点击来源名优先激活主窗口，同时匹配 `KwService` 音频会话）。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-077｜酷我独立模式缺少共享内存实时进度、拖动跳转、在线逐字歌词与高清封面，且保留无效循环死钮
- **版本 / 提交**：V1.3–V1.4.2-dev → V1.4.2-dev 实机排查升级 · **严重度**：P2
- **来源**：本机实测酷我 `9.6.0.0_W1`（发现零提权只读共享内存 `Local\kwplayobject.section`：`+0x000` 速率、`+0x658` 时长 ms、`+0x760` 状态 `3=播放/4=暂停`、`+0x764` 实时毫秒进度，最小化也连续走字）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KuwoSharedMemory.cs`、`src/AFMediaBar/Classes/Services/Media/KuwoMusicMediaProvider.cs`、`src/AFMediaBar/Classes/Services/Media/KuwoClientControls.cs`、`src/AFMediaBar/Classes/Services/Media/MediaRepeatAvailability.cs`、`src/AFMediaBar/Classes/Services/Lyrics/LyricsSourcePolicy.cs`
- **根因**：旧版仅靠 600ms 全窗 `PrintWindow` 推断播停，无时间线/跳转/在线歌词/封面，且闲时未释放静态位图。
- **修复**：① 新增 `KuwoSharedMemory` 实现零 `PrintWindow` 稳态轮询与毫秒级精确时间线；② 接入进度条静默拖动跳转（经共享内存回读确认）；③ 注入 `LyricsService`（优先 TME 逐字词库）与 `OnlineArtworkService`（LRU=4）及 `IPanelIdleMemoryPrunable` 位图回收；④ 在 `MediaRepeatAvailability` 中隐藏酷我无后端的禁用循环按钮。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/PlayerFavoritesAndKuwoTests.cs`、`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

---

## C. 白条残留、UI 渲染、缩放动效、3D 歌词与封面隐藏

### BUG-031｜QQ 音乐 `TXGuiFoundation` 绿点白条残留与悬停预热误唤醒隐藏窗口
- **版本 / 提交**：V1.3–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P0
- **来源**：私信 `布吉丢`（多张实拍图：`monitors/vision_cache/zoom_bujidiu_3.jpg`、`zoom_bujidiu_4.jpg`；「为什么会有这个白色的条条呀，感觉是 QQ 音乐退出后残留的一个小窗口但是点击没反应」）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/BackgroundPlayerWindow.cs`、`src/AFMediaBar/Classes/Services/Media/QQMusicProgress.cs`
- **根因**：`BackgroundPlayerWindow.TryOpen` 为对托盘/最小化态的 QQ 音乐执行 UIA 查找或点击，将主窗口设为全透明并调用 `ShowWindow(window, SW_SHOWNOACTIVATE)`；QQ 音乐 `TXGuiFoundation` 在主窗显示时会顺带把同进程附属工具/提示小窗一并显示出来（呈带绿点的不可点击白色小条），而 `BackgroundPlayerWindow.Dispose` 仅把 `mainWindow` 隐藏回去，留下了孤立的伴生小窗。同时 `PrewarmBarCache` 悬停预热若允许唤醒隐藏/最小化窗口，会在日常鼠标划过时频繁触发该现象。
- **修复**：① `BackgroundPlayerWindow.TryOpen` 在唤醒前执行 `SnapshotVisibleOwnedWindows(processId)` 记录原有可见窗，在 `Dispose()` 隐藏主窗后立刻调用 `HideNewlyVisibleAuxiliaryWindows`（`SetWindowPos(..., SWP_HIDEWINDOW | SWP_NOACTIVATE | ...)`）把新冒出的同进程辅助窗全部静默隐藏；② `QQMusicProgress.PrewarmBarCache` 严格检查 `IsWindowVisible(window) && !IsIconic(window)`，绝不唤醒任何隐藏或最小化窗口。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs`（`RedTeamGuardsVerifyQQTransportPrewarmSettingsSearchAndDarkModeBadge`）

### BUG-032｜240 Hz 高刷屏拖拽缩放闪烁、瞬移与拖拽包络下坠盖住任务栏胶囊
- **版本 / 提交**：V1.4.1 开发期 (`dbdd6b8` / `75d1cd7` / `7d07390`) → V1.4.1 根治（`6ea5015`、`f2b7a8d`） · **严重度**：P0
- **来源**：240 Hz 高刷真机拖拽缩放验收实测
- **涉及文件**：`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Resize.cs`、`TaskbarFullPanelWindow.Visuals.cs`、`DesktopCardResizeStageWindow.cs`、`DesktopMusicCardWindow.Styles.cs`
- **根因**：① 早期拖拽缩放每帧修改分层窗口 `Width`/`Height` 或调用 `SetWindowPos`，与 WPF MIL 异步位图提交不同步，在 240 Hz 屏上肉眼可见频繁跳闪与坐标瞬移；② 展开面板进入拖拽时先改逻辑宽高再移位、退出时先清 `_gpuResizeActive` 再恢复 `PanelRoot.Margin`，触发中间态 `Panel_SurfaceSizeChanged` 把窗口向下撑进任务栏区域遮挡胶囊。
- **修复**：① 展开面板改用预分配的点击穿透固定包络（`_panelFixedEnvelopeActive`），按下/拖动/松手/复位全程零 `SetWindowPos`，只更新 GPU `RenderTransform`；② 独立桌面卡片新增双缓冲点击穿透合成舞台窗口 `DesktopCardResizeStageWindow`，拖动期间隐藏主卡片并在离屏快照上跑 240 Hz 纯 GPU 变换，松手原子提交后再切回；③ `6ea5015` 修正退出期先恢复边距与缩放再清空状态标志，并在缩放期屏蔽 `PositionNear` 重锚。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/FullPanelResizeTests.cs`、`DesktopCardResizeInteractionTests.cs`

### BUG-033｜缩放折射边光方形裁切与暖色专辑被强染冷蓝
- **版本 / 提交**：V1.4.1 (`fd09a6a`) → V1.4.1 修复（`e6b03c6`） · **严重度**：P2
- **来源**：高分屏视觉精修验收
- **涉及文件**：`src/AFMediaBar/Classes/Services/Appearance/OpticalResizeVisualPolicy.cs`、`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.xaml`、`DesktopMusicCardWindow.xaml`
- **根因**：边光层置于带矩形布局边界的容器内，高光在卡片大圆角处被硬切出方形锯齿边缘；且色彩提亮逻辑对暖铜/琥珀/绯红专辑强行混入冷蓝折射色。
- **修复**：重建贴合卡片圆角倒角的共形双层边光结构，并修正 `OpticalResizeVisualPolicy` 沿专辑自身色相提亮，绝不向暖色封面注入冷蓝杂色。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/OpticalResizeAndCursorTests.cs`

### BUG-034｜展开面板按 `Esc`/减弱动效右侧裁切 110 DIP、自动隐藏任务栏遮挡与偏好侧栏脱节
- **版本 / 提交**：V1.4.1 (`f2b7a8d`) → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队缩放边界审计
- **涉及文件**：`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Resize.cs`、`FullPanelPreferencesWindow.xaml.cs`
- **根因**：① 固定包络激活期间，按 `Esc` 取消拖拽或在 Windows「减弱动效」下双击复位直接调用了 `ApplyPanelLiveScale`，改写了 `PanelRoot.Margin` 与 `Window.Width`，导致视觉卡片右侧约 110 DIP 被截断；② 底部自动隐藏任务栏的 `workDip.Bottom` 等于屏幕底边，未按 `anchorDip.Top - PanelGap (8 DIP)` 限高导致展开卡压住任务栏；③ 固定包络下 HWND 外框尺寸不变，旁侧「面板设置」浮窗监听不到 `SizeChanged` 从而与缩放后卡片位置脱节。
- **修复**：固定包络激活时通过 `ApplyGpuEnvelopeScaleTransform` 仅改 GPU 变换、绝不覆盖 `PanelRoot.Margin` 与 `Window.Width`；`FullPanelResizePolicy.ResolveEffectiveWorkArea` 底部硬限在 `anchorDip.Top - PanelGap` 并禁用贴近任务栏一侧的底角拖拽；新增 `PanelVisualBoundsChanged` 事件实时回调 `FullPanelPreferencesWindow.RepositionToOwner()`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/FullPanelResizeTests.cs`

### BUG-035｜桌面卡片非置顶缩放被遮挡、4 样式双角标错位与跨混合 DPI 副屏瞬移
- **版本 / 提交**：V1.4.1 (`f2b7a8d`) → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队多屏与 Z-order 审计
- **涉及文件**：`src/AFMediaBar/Views/Windows/DesktopCardResizeStageWindow.cs`、`DesktopMusicCardWindow.Styles.cs`
- **根因**：① 非置顶桌面卡片进入 `DesktopCardResizeStageWindow` 缩放时未临时提权 `Topmost`，拖动过程被任务栏或胶囊盖住；② 舞台内倍率胶囊位置写死单一锚点，与宿主 4 种卡片样式（方形黑胶、宽幅旗舰、极简歌词条、竖版唱片）不对齐且缺少 100% 磁吸闪光环；③ 跨 100%/150% 混合 DPI 副屏计算相对位移时直接乘主屏缩放因子，导致松手提交瞬间跳变；④ 连续快速拖拽时旧舞台淡出未追踪易留残窗。
- **修复**：舞台展示期强制 `Topmost = true` 且将包络钳制在目标屏工作区内；新增 `DesktopCardStageBadgeAnchor` 4 样式精准锚点与 `_detentFlashRim`；改用 `PointToScreen + TransformToDevice` 换算真实物理偏移；维护 `_dismissingResizeStages` 与 `_desktopResizeSessionVersion` 确保快速连拖立清旧舞台。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/DesktopCardResizeInteractionTests.cs`

### BUG-036｜「3D 歌词滚轮」关闭态残留缩放/渐隐遮罩与桌面卡片热切换失效
- **版本 / 提交**：V1.3 (`10c7f27`) → V1.4.1 (`7d07390`) & V1.4.2-dev (`edad78f`) 修复 · **严重度**：P1
- **来源**：用户体验对比验收 + 红队测试
- **涉及文件**：`src/AFMediaBar/Classes/Services/Lyrics/LyricDrumProjectionPolicy.cs`、`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.LyricMotion.cs`、`DesktopMusicCardWindow.xaml.cs`、`DesktopMusicCardWindow.Styles.cs`
- **根因**：关闭「3D 歌词滚轮」后，歌词切行仍沿用 `Scale 0.98 -> 1.0` 微缩放、抓取顶部翻滚幽灵行，且桌面卡片的 `WideLyricsStageHost` / `LyricsFadeHost` 保留着圆柱渐隐 `OpacityMask`、热切换开关不会即时重绘。
- **修复**：拉开 3D 圆柱景深与平面模式差异——关闭态严格锁定 `Scale = 1.0`、采用 150ms 4~5 DIP 纯平切行、零幽灵翻滚；桌面卡片缓存 `_wideLyricsCylinderFadeMask` / `_portraitLyricsCylinderFadeMask`，关闭时清空 `OpacityMask`、开启时无损恢复并即时重排。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/LyricDrumProjectionPolicyTests.cs`、`Stage1LyricDrumAndWatchdogTests.cs`

### BUG-037｜`HideArtwork` 切布局状态冲突、设置窗裁切与无控制栏变空白卡
- **版本 / 提交**：V1.4.1 (`7d07390`) → V1.4.1 (`5b8f591`) & V1.4.2-dev (`edad78f`) 修复 · **严重度**：P1
- **来源**：面板设置交互验收 + 红队组合开关测试
- **涉及文件**：`src/AFMediaBar/Views/Windows/FullPanelPreferencesWindow.xaml`、`FullPanelPreferencesWindow.xaml.cs`、`TaskbarFullPanelWindow.Preferences.cs`、`TaskbarFullPanelWindow.xaml`、`TaskbarFullPanelWindow.xaml.cs`
- **根因**：① 新增「隐藏专辑封面」行后 `FullPanelPreferencesWindow` 最大高度仍锁在 `568` DIP 裁掉了底部「更多设置」，且 `HideArtworkCheckBox` 误设 `Grid.ColumnSpan="3"` 与列布局冲突；② 开启 `HideArtwork` 后再切回方形/宽幅封面布局时未自动复位 `HideArtwork = false` 造成状态打架；③ 当用户同时关闭封面、关闭歌词或关闭播放控制栏时，整张 `HeroDeck` 折叠成空白卡片且双行歌名被裁切。
- **修复**：高度上限提至 `616` DIP 并修复列跨度；切至非歌词预设自动将 `HideArtwork` 复位为 `false`；新增 `PanoramicCaption` 居中歌名/歌手区，在 `textOnlyNoLyricsCard = !infoVisible && (!lyricsOn || !controlsVisible)` 组合下强制保持 `PanoramicCaption` 与 `HeroDeck` 可见。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-038｜任务栏胶囊与独立桌面卡片缺少「隐藏专辑封面」极简纯词切换
- **版本 / 提交**：V1.4.1 仅支持展开大面板 → `V1.4.2-dev` 当前开发批次扩展 · **严重度**：P2
- **来源**：评论区 `Os`（「能设置把封面去掉吗，只想要留着歌词」）
- **涉及文件**：`src/AFMediaBar/Classes/Settings/ExperienceSettings.cs`、`src/AFMediaBar/Components/TaskBarMediaControl.xaml.cs`、`src/AFMediaBar/Views/Windows/DesktopMusicCardWindow.Styles.cs`
- **根因**：V1.4.1 的 `HideArtwork` 仅作用于 `FullPanelPresentationSettings`（展开大面板），任务栏胶囊与独立桌面卡片无法单独隐藏专辑封面。
- **修复**：在 `V1.4.2-dev` 当前批次为任务栏胶囊与独立桌面卡片补齐隐藏专辑封面开关与纯文字/歌词排版适配。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-039｜切歌中途封面闪一下后回落默认白色黑胶圆盘
- **版本 / 提交**：V1.0–V1.3 → V1.4 修复（`eb06995`） · **严重度**：P1
- **来源**：群二 `怀青🥕`（附图 `358x72`；「歌曲刚开始播放的时候会显示一下，然后就变回默认的白色了」）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/MediaSnapshotBuilder.cs`
- **根因**：部分播放器（如网易云 / QQ / 浏览器）在同一首曲目播放中途会二次推送不含 `Thumbnail` 的 SMTC 属性更新；原逻辑直接把 `_lastSmtcArtwork` 置空，导致封面与封面取色瞬间闪回待机白色黑胶图标。
- **修复**：引入 `SelectRetainedArtworkAfterEmptyRefresh(existingArtwork, sameTrack)` 与 `SelectRetainedArtworkAfterDecode(existingArtwork, decodedArtwork)`：同一首曲目中途收到空缩略图刷新或解码失败时，保留已解码封面不退回占位盘。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/MediaSnapshotBuilderLyricsTests.cs`

### BUG-040｜高 DPI 缩放下设置页切页文字微颤且先糊后清
- **版本 / 提交**：V1.0–V1.4 → V1.4.1 修复（`f2b7a8d`） · **严重度**：P2
- **来源**：群三 `李木头`（「设置菜单里切换不同设置项时，里面的文字会有很细微的挪动并伴随有轻微的模糊到清晰的渐变过程」）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Appearance/SettingsRevealPolicy.cs`、`src/AFMediaBar/Classes/Utils/SettingsRevealAnimator.cs`、`src/AFMediaBar/Views/Windows/SettingsWindow.xaml`
- **根因**：切页揭示动效执行 `EntranceOffsetDip = 8` DIP 纵向位移叠加不透明度淡入，在高 DPI 分数缩放（125%/150%）下引发 WPF 文本子像素对齐抖动与重栅格化，视觉表现为先糊后清。
- **修复**：将 `SettingsRevealPolicy.EntranceOffsetDip` 归零并取消切页位移动画与淡入过渡，确保设置分页文字瞬间满不透明度清晰落位。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-041｜V1.0 音量/设备菜单淡出中不可重开与灵动岛/后台点击误弹源播放器窗口
- **版本 / 提交**：V1.0 (`b274447`) → V1.0 (`358dfb3`) & V1.4 (`2ddb4aa`) 修复 · **严重度**：P2
- **来源**：V1.0 交互实测 & 群二 `Rokkor`（「为什么我点插件就必须会弹出网易云音乐的主界面」）
- **涉及文件**：`src/AFMediaBar/Views/Windows/FlyoutMotion.cs`、`AudioControlFlyoutWindow.xaml.cs`、`TaskbarCompactFlyoutWindow.xaml.cs`、`src/AFMediaBar/Classes/Services/Input/GlobalInteractionRouter.cs`、`NetEaseTransport.cs`
- **根因**：① 早期浮层退出淡出期间锁定了关闭标志，用户在淡出途中再次点击无法立即打断并重开；② 灵动岛点击路由与网易云后台命令错误触发了源播放器窗口激活。
- **修复**：`358dfb3` 引入可逆 `FlyoutMotion` 支持淡出中即时反转重开；`2ddb4aa` 修正 `GlobalInteractionRouter` 与网易云静默播控逻辑，杜绝误弹源播放器主窗。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/FlyoutMotionTests.cs`、`TaskbarVolumeSessionTests.cs`

---

## D. 内存泄漏、句柄泄漏、并发崩溃与资源安全

### BUG-042｜WPF `ToolTip` 逻辑父级异常导致进度条提示过期瞬间崩溃
- **版本 / 提交**：V1.0–V1.4.1 早期 → V1.4.1 修复（`5b8f591`） · **严重度**：P0
- **来源**：真机拖拽进度条触发提示 4.2 秒后闪退堆栈捕获
- **涉及文件**：`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Interactions.cs`
- **根因**：`ProgressSlider.ToolTip` 在 XAML 中绑定的是一个完整的 `<ToolTip>` 控件实例。`ShowAudioFeedback` 先缓存该实例再执行 `ProgressSlider.ToolTip = text`（替换为 `string`），`4.2s` 后 `HideAudioFeedback` 试图 `ProgressSlider.SetValue(ToolTipProperty, _progressTooltipBeforeFeedback)` 还原时，WPF 抛出未处理异常 `ToolTip cannot have a logical or visual parent`，直接导致整个应用崩溃。
- **修复**：彻底禁止代码侧覆写 `ProgressSlider.ToolTip`，改用布尔标志 `_seekFeedbackActive` 配合内联 `AudioFeedbackText` 提示条展示与过期清理。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs`（静态源码守卫断言不存在 `ProgressSlider.ToolTip =`）

### BUG-043｜WinRT/CoreAudio 回调跨线程调用 `ApplyVolumeToUi` / `ShowAudioFeedback` 崩溃
- **版本 / 提交**：V1.0–V1.4.1 早期 → V1.4.1 修复（`5b8f591`） · **严重度**：P0
- **来源**：音频设备热插拔 / 后台刷新崩溃日志
- **涉及文件**：`src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Interactions.cs`
- **根因**：`RefreshAudioCoreAsync` 经过后台 `await` 恢复到非 UI 线程后，直接操作 `ApplyDeviceOptions`、`ApplyVolumeToUi`、`VolumeUnavailableText.ToolTip` 与 `IsVisible` 等 WPF `DependencyObject`，触发 `InvalidOperationException`（跨线程访问 UI 控件）；窗口关闭期间亦缺少 `Dispatcher.HasShutdownStarted` 与 `ObjectDisposedException` 守卫。
- **修复**：在 `RefreshAudioCoreAsync`、`ApplyAudioRefreshResult`、`ShowAudioFeedback`、`HideAudioFeedback` 入口及恢复点统一加 `Dispatcher.CheckAccess()` 封送回 UI 线程，并捕获 `ObjectDisposedException` 与检查 `Dispatcher.HasShutdownStarted`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-044｜`WM_POWERBROADCAST` 在 UI 线程同步双次 LOH-GC 与 `WaitForPendingFinalizers` 卡死
- **版本 / 提交**：V1.1–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P0
- **来源**：红队并发与电源管理审计
- **涉及文件**：`src/AFMediaBar/Classes/Services/Diagnostics/MemoryPruneCoordinator.cs`
- **根因**：系统休眠/锁屏/息屏触发 `WM_POWERBROADCAST` 时，回调落在 WPF STA UI 线程上，而 `MemoryPruneCoordinator` 原逻辑直接在调用线程同步运行大对象堆压缩 GC 与 `GC.WaitForPendingFinalizers()`。一旦终结器队列里挂着需要封送回 STA 线程释放的 COM/WinRT RCW，UI 线程与终结器线程立即互相死等卡死。
- **修复**：UI 线程仅同步执行无阻塞 `_trimmer.ApplyIdleThrottling()`；深度压缩 GC、等待终结器与工作集交还统一经 `EnqueueDeepReclaim` 排入单一串行后台工作线程 `RunTrimWorker`，并以 `_levelGeneration` 合并过期任务与 `ReconcileTrimmerAfterSupersededReclaim` 对账节流状态。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/MemoryPrunePolicyTests.cs`、`MemoryTrimPolicyTests.cs`

### BUG-045｜`FoobarClientTimeline` 取消路径 COM `IAccessible` 对象句柄泄漏
- **版本 / 提交**：V1.3 (`facba77`) → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队 COM 生命周期审计
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/FoobarClientTimeline.cs`
- **根因**：`AccessibleChildren(statusBar, 0, childCount, buffer, out received)` 一次性向 `buffer` 填充了全部已 `AddRef` 的子 COM 对象；但原循环先执行 `token.ThrowIfCancellationRequested()` 再执行 `acquired.Add(childObj)`。一旦在迭代中途触发取消，尚未加入 `acquired` 的剩余 COM `IAccessible` 全部绕过 `finally` 中的 `Marshal.ReleaseComObject`，造成原生 COM 引用计数泄漏。
- **修复**：拆分为两趟循环：第一趟无条件将 `0..min(received, buffer.Length)` 中全部 `IAccessible` 收进 `acquired`；第二趟再检查取消令牌并读取节点名称。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-046｜长时运行 SMTC / UIA 线程句柄泄漏、网易云 `OpenProcess` 泄漏与 Lyricify 100s 悬挂连接
- **版本 / 提交**：V1.0–V1.3 → V1.1 (`a9e526b`) & V1.4 (`73d7f56`) 修复 · **严重度**：P0
- **来源**：群二 `过境海`（V1.3 QQ 音乐 1 小时后掉帧、切歌停在上一首）、群一 `rkjh`（任务管理器截图主进程涨至 1.07 GB）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/QQMusicPlaybackMonitor.cs`、`src/AFMediaBar/Classes/Services/Taskbar/TaskbarOccupiedAreaProbe.cs`、`src/AFMediaBar/Classes/Services/Lyrics/LyricifyHttpTimeoutConfig.cs`、`src/AFMediaBar/Classes/Services/Win32/Memory.cs`
- **根因**：① V1.0 网易云 `OpenProcess` 句柄与酷狗/网易云 MSAA `IAccessible` 未闭环释放（V1.1 治理）；② V1.3 `QQMusicPlaybackMonitor` 轮询反复重建 WinRT 会话且未释放事件订阅；③ `TaskbarOccupiedAreaProbe` 每次探测新建 MTA 线程，遇到 Explorer UIA 卡顿时持续攒线程甚至耗尽并发槽位永久停探；④ 第三方 `Lyricify.Lyrics.Helper` 内置 `HttpClient` 默认超时 100 秒，被调用方取消后仍悬挂套接字并触发未观察任务异常。
- **修复**：`QQMusicPlaybackMonitor` 改事件驱动复用管理器并实现 `IDisposable`；`TaskbarOccupiedAreaProbe` 改单常驻合并 MTA 工作线程 + `4000ms` 硬超时剥离卡死线程 + 30s 进程名缓存；新增 `LyricifyHttpTimeoutConfig` 统一收紧内部 `HttpClient` 至 `7s` 超时并用 `ObserveFault` 消化弃置任务异常。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/PerformanceAndStabilityRemediationTests.cs`

### BUG-047｜240 Hz 高刷任务栏空闲功耗高、核显轻薄本 CPU 21.3% 与常驻内存 322 MB
- **版本 / 提交**：V1.0–V1.4 → V1.4 (`73d7f56`、`ad24892`) & V1.4.1 (`749f2ec`) 修复 · **严重度**：P0
- **来源**：群二 `Komorebi`（荣耀核显轻薄本 + QQ 音乐，截图 `komorebi_taskmgr.jpg` 实锤 `CPU 21.3%`、`内存 322.5 MB`、风扇长转）、群一 `鱼鱼酱（接舟代肝）`、群二 `清欢挽歌`（165 Hz 掉帧）
- **涉及文件**：`src/AFMediaBar/Components/TaskBarMediaControl.Animation.cs`、`CapsuleRimLight.cs`、`src/AFMediaBar/Classes/Services/Diagnostics/HardwarePerformanceTierPolicy.cs`、`MemoryPruneCoordinator.cs`、`src/AFMediaBar/Views/Windows/MainWindow.xaml.cs`、`src/AFMediaBar/Classes/Utils/ArtworkLoader.cs`
- **根因**：① 胶囊流光与封面黑胶旋转各挂一条独立 `CompositionTarget.Rendering` 订阅，在 144–240 Hz 屏上交错双倍触发分层窗口 DWM 整窗上传，且 `CapsuleRimLight` 每帧改动 ~60 个未冻结 Freezable 依赖属性；② 所有辅助浮窗、历史封面位图与提供商缓存关闭后长期不释放，首帧还预创建大面板表面；③ 核显轻薄本（Intel Iris Xe/UHD/Arc、AMD Radeon Graphics/680M–890M）被分到 120 Hz 均衡档导致高负载。
- **修复**：合并胶囊单一连续渲染订阅（静止 0 Hz 彻底退订），`CapsuleRimLight` 改为值字段与复用画刷；引入关闭全部浮窗后 `60s`（`ad24892`）→ 缩短为 `15s`（`749f2ec`）的 `AuxiliarySurfaceIdleTimeout` 深度回收（销毁隐藏浮窗 HWND + `PruneAfterPanelIdle` 裁剪历史封面/图标 + LOH 压缩），移除启动首帧完整面板预暖；新增「极简（30 Hz 省电）」第 5 档并由 `IsIntegratedOrLowVramGpu` 自动将核显轻薄本归入 60 Hz 静音省电档。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/MemoryAndIgpuPerfTests.cs`、`HardwarePerformanceTierTests.cs`、`DeepPerformanceOptimizationTests.cs`

### BUG-048｜缩放离屏 `VisualBrush` 未解绑、连接提示层高频分配未冻结画刷与窗体计时器/事件泄漏
- **版本 / 提交**：V1.4.1 (`fd09a6a` / `7d07390` / `f2b7a8d`) → V1.4.1 (`6ea5015`) & V1.4.2-dev (`edad78f`) 修复 · **严重度**：P1
- **来源**：红队内存剖析与资源清理审计
- **涉及文件**：`src/AFMediaBar/Views/Windows/DesktopMusicCardWindow.Styles.cs`、`DesktopMusicCardWindow.xaml.cs`、`TaskbarFullPanelWindow.Resize.cs`、`TaskbarFullPanelWindow.Interactions.cs`、`TaskbarFullPanelWindow.xaml.cs`、`FocusLyricsWindow.cs`
- **根因**：① 桌面卡片抓取缩放离屏位图时创建 `new VisualBrush(CardRoot)` 未在绘制后置空 `visualBrush.Visual = null`，延长整棵可视树存活期；② 缩放倍率胶囊与连接引导浮层（`ConnectionGuideOverlay` / `SourceFollowStrip` / `FirstRunGuideBanner`）每次刷新都新建未冻结 `SolidColorBrush`，造成高频 GC 分配；③ `ProgressSlider` 匿名 `MouseEnter` / `PreviewMouseLeftButtonDown` 委托未在关窗解绑，`_closeFallbackTimer` / `_occlusionTimer` / `_stateAckRetryTimer` 存在关窗未停止风险。
- **修复**：离屏快照结束立即 `visualBrush.Visual = null`；倍率胶囊与连接浮层全量切换为静态预冻结画刷 + 脏值比对缓存；所有鼠标事件改为具名委托并在关窗时显式卸载；关窗路径统一停止所有 `DispatcherTimer` 并释放 `DisposeDesktopResizeResources()` / `DesktopCardResizeStageWindow.OnClosed()` 位图与画刷引用。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/OpticalResizeAndCursorTests.cs`、`FullPanelResizeTests.cs`

### BUG-049｜`UpdateService` 应用退出竞态下 `Dispatcher.Invoke` 抛 `TaskCanceledException`
- **版本 / 提交**：V1.2–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P1
- **来源**：红队并发审计
- **涉及文件**：`src/AFMediaBar/Classes/Services/Updates/UpdateService.cs`
- **根因**：后台更新任务写回设置时，即便前置检查了 `!_dispatcher.HasShutdownStarted`，在检查与 `_dispatcher.Invoke(Apply, ...)` 之间的微小时间窗内若应用开始退出，WPF `Dispatcher.Invoke` 会抛出 `TaskCanceledException` 导致退出期异常。
- **修复**：包裹 `_dispatcher.Invoke` 并安全捕获 `TaskCanceledException`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/UpdateThreadingTests.cs`

### BUG-050｜酷我/汽水/YouTube Music `async void` 轮询逃逸与 GDI+ 窗口抓图崩溃
- **版本 / 提交**：V1.3 开发期 (`31e31c2`) → V1.3 修复（`654a14f`） · **严重度**：P0
- **来源**：多播放器压力与非法窗口句柄回归测试
- **涉及文件**：`src/AFMediaBar/Classes/Services/Media/KuwoFooter.cs`、`SodaFavorite.cs`、`KuwoMusicMediaProvider.cs`、`SodaMusicMediaProvider.cs`、`YouTubeMusicWebProvider.cs`
- **根因**：① 播放器窗口在 `PrintWindow` / `Bitmap` / `LockBits` 捕获瞬间销毁或最小化时抛出 `ExternalException` / `ArgumentException` / `OutOfMemoryException`；② `async void` 定时轮询回调与 `Dispose()` 竞态若无兜底 `try/catch`，未处理异常会直接击穿 WPF `Dispatcher` 令进程崩溃。
- **修复**：为 GDI+ 抓图和三个提供器的 `Poll`/`OnTick`/`ReadAsync`/`TryExecuteCommandAsync` 全面加装异常与释放后状态守卫。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/PlayerFavoritesAndKuwoTests.cs`

### BUG-051｜WASAPI 回环误触发 Wallpaper Engine 静音暂停与 CoreAudio 回退复用失效 `IAudioClient`
- **版本 / 提交**：V1.0–V1.3 → V1.4 修复（`eb06995`、`73d7f56`） · **严重度**：P1
- **来源**：Wallpaper Engine 联动用户反馈 + CoreAudio 错误路径审计
- **涉及文件**：`src/AFMediaBar/Classes/Services/Audio/AudioMonitorService.cs`
- **根因**：① 仅以 `AUDCLNT_STREAMFLAGS_LOOPBACK` 打开回环采集时，Windows 音量合成器与 Wallpaper Engine 会把 Melos 误判为「正在播放声音的应用」，进而触发壁纸自动静音/暂停；② `IAudioClient.Initialize` 首次失败回退重试时复用了同一个 COM 实例，违反 CoreAudio 规范导致必然失败。
- **修复**：组合 `LoopbackHiddenSessionFlags`（`LOOPBACK | EXPIRE_WHEN_UNOWNED | DISPLAY_HIDE`）向系统与壁纸软件隐藏回环会话；回退前通过 `onBeforeFallback` 重新 `Activate` 新 `IAudioClient`；新增 `DigitalSilenceEpsilon (1e-5f)` 静音检测并注册默认音频设备变更回调 `EndpointNotificationClient`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/PerformanceAndStabilityRemediationTests.cs`

---

## E. 歌词源、专注模式、设置搜索与安装包

### BUG-052｜专注模式（Focus）偶发只出蓝色背景流光、歌词空白或首帧冻住
- **版本 / 提交**：V1.2–V1.4 → V1.3 (`a76c052`) & V1.4.1 (`6779efb`) 修复 · **严重度**：P0
- **来源**：群二 `抱枕头睡大觉`（V1.4 QQ 音乐无副屏，拍屏实锤全屏仅蓝色流光无歌词，重开恢复）、群一 `rkjh`、`无情道延毕第八年`
- **涉及文件**：`src/AFMediaBar/Views/Windows/FocusLyricsWindow.cs`、`src/AFMediaBar/Assets/Focus/viewer.js`、`gradflow-engine.js`、`focus.html`
- **根因**：① 早期 WebGL 着色器同步编译链接阻塞页面主线程（`a76c052` 改异步并行）；② WebView2 初次全屏或从遮挡挂起恢复时，JS `postMessage({type:'ready'})` 与 C# 宿主 `PublishState` 之间存在单向无确认竞态：若首帧状态丢在挂起切换窗口中，背景着色器照常运行但歌词 DOM 永收不到首帧数据。
- **修复**：引入双向确定性握手协议 `FocusStateDeliveryCoordinator`——C# 侧每帧状态附带递增 `stateSeq`，若未收到 JS 回传 `stateAck` 则每 `350ms` 重放最多 5 次；JS 侧 `viewer.js` 在未收到首帧前每 `400ms` 重发 `ready` 最多 5 次，并在 `visibilitychange` 恢复时主动发 `requestState`；同时用 `_suspendInFlight` 与 Z-order 遮挡检测避免半挂起吞帧。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/FocusHandshakeAndWin10CardTests.cs`

### BUG-053｜Spotify 英文曲目 `LRCLIB` 沉底导致胶囊与面板缺词留白
- **版本 / 提交**：V1.0–V1.4.1 → `V1.4.2-dev` 当前开发批次 · **严重度**：P1
- **来源**：群一 `GaEuL`（附图 `1920x1440`：Spotify 播 `Ariana Grande - Honeymoon Avenue`，自带歌词正常但 Melos 留白）、群二 `RRRRy`（Spotify 显示「暂无同步歌词」）
- **涉及文件**：`src/AFMediaBar/Classes/Services/Lyrics/LyricsSourcePolicy.cs`、`LyricsSourceCatalog.cs`
- **根因**：`LyricsSourcePolicy.ResolveActive` 仅对 `IsAppleMusicSource(sourceAppId)` 将海外英文曲库命中率极高的 `LRCLIB` 提权至主源梯队（紧邻 QQ 音乐），却遗漏了 Spotify，导致 Spotify 播放英文/欧美曲目时 `LRCLIB` 排在中文曲库末尾，易超时或落空。
- **修复**：在 `V1.4.2-dev` 当前批次将 Spotify（桌面端与网页版）纳入 `LRCLIB` 主源提权分支，显著提升 Spotify 英文曲目歌词命中率。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/LyricsSettingsTests.cs` & `HistoricalBugRegressionTests.cs`

### BUG-054｜设置搜索「开源许可」与「桌面卡片 → 其他模式」索引错位且缺「隐藏封面」词条
- **版本 / 提交**：V1.3–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P2
- **来源**：红队设置页全量搜索跳转核查
- **涉及文件**：`src/AFMediaBar/Classes/Services/Appearance/SettingsSearchIndex.cs`
- **根因**：① `AboutPage` 插入「请喝奶茶」赞助卡片后，`Common.Group.Licenses` 的索引仍停留在旧值 `2` 导致搜「开源许可」跳错卡片；② `Settings.Capsule.OtherModes` 的模式分支漏掉了 `SettingsSearchMode.DesktopCard`，在桌面卡片模式下搜「其他模式」错落到索引 `0`；③ 新增「隐藏专辑封面」功能后搜索词表未补录。
- **修复**：将 `Common.Group.Licenses` 索引修正为 `3`，补全 `SettingsSearchMode.DesktopCard => 1`，并向 `PanelPreferences` 追加 `隐藏封面` / `隱藏封面` / `封面` / `hide artwork` 关键词。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs`（`RedTeamGuardsVerifyQQTransportPrewarmSettingsSearchAndDarkModeBadge`）

### BUG-055｜深色模式下「显示模式」页 `AUTO` 徽标白字白底不可读
- **版本 / 提交**：V1.4 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P2
- **来源**：红队深浅主题对比度检查
- **涉及文件**：`src/AFMediaBar/Views/Pages/DisplayModesPage.xaml`
- **根因**：`AUTO` 标签 `TextBlock` 硬编码 `Foreground="#FFFFFFFF"`，在深色主题浅色强调底上对比度归零呈白字白底。
- **修复**：改为动态主题前景色 `Foreground="{DynamicResource AfSettingsPopupOnAccentBrush}"`。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/QQMusicSeekConfirmationTests.cs`（`RedTeamGuardsVerifyQQTransportPrewarmSettingsSearchAndDarkModeBadge`）

### BUG-056｜`SettingsWindow` 显式接口 `INavigationWindow.GetNavigation()` 残留抛异常死桩
- **版本 / 提交**：V1.0–V1.4.1 → V1.4.2-dev 修复（`edad78f`） · **严重度**：P2
- **来源**：红队静态审计
- **涉及文件**：`src/AFMediaBar/Views/Windows/SettingsWindow.xaml.cs`
- **根因**：文件末尾残留未实现的显式接口方法 `INavigationView INavigationWindow.GetNavigation() { throw new NotImplementedException(); }`，一旦通过接口引用调用即直接崩溃。
- **修复**：删除该抛异常残桩，统一走已有实现的公共 `GetNavigation()` 方法。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-057｜单文件自解压引发 Win10 `Unknown Hard Error` / 杀软误报与 WebView2 重复打包
- **版本 / 提交**：V1.0–V1.3 → V1.4 修复（`eb06995`、`795b8e8`） · **严重度**：P0
- **来源**：群一 `momo`（Win10 21H2 启动弹 `AFMediaBar.exe - 系统警告：Unknown Hard Error`）、群一 `只要芝士满满灌` & 群二 `Komorebi`（安装器报源文件已损坏）
- **涉及文件**：`src/AFMediaBar/AFMediaBar.csproj`
- **根因**：① 早期发布配置 `IncludeNativeLibrariesForSelfExtract=true` 会使单文件 exe 在启动时动态向 `%TEMP%\.net\AFMediaBar` 自解压 ~10 个原生 DLL，既触发安全软件「释放器（Dropper）」误报拦截，又在旧版 Win10 临时目录受损或文件被锁时直接抛出 `Unknown Hard Error (STATUS_DLL_INIT_FAILED)`；② 切为 `false` 后，`Microsoft.Web.WebView2` 除了在根目录输出 `WebView2Loader.dll` 外，还会重复拷贝一份一模一样的副本到 `runtimes\win-x64\native\` 污染安装包与便携包。
- **修复**：`eb06995` 将 `IncludeNativeLibrariesForSelfExtract` 设为 `false`，托管程序集继续单文件内嵌而微软签名原生 DLL 直接平铺同目录，彻底消除 `%TEMP%` 运行时释放；`795b8e8` 增加 `PruneDuplicateWebView2RuntimesDir` MSBuild Post-Publish 目标自动清除冗余 `runtimes` 子目录。
- **回归锚点**：Release 打包产物目录断言 & `tests/AFMediaBar.Layout.Tests/HistoricalBugRegressionTests.cs`

### BUG-058｜早期 V1.0–V1.2 双实例胶囊重影、QQ 扫码报错与 Apple Music 尾缀丢词
- **版本 / 提交**：V1.0–V1.1 → V1.2 修复（`a0eff76`） · **严重度**：P1
- **来源**：群二 `九三`（任务栏并排出现双胶囊重影）、群二 `jet`（美区 Apple Music 歌词提取失败）、QQ 音乐扫码登录失败反馈
- **涉及文件**：`src/AFMediaBar/Classes/Services/Startup/SingleInstanceActivation.cs`、`src/AFMediaBar/Program.cs`、`src/AFMediaBar/Classes/Services/QQMusic/QQMusicQrLoginService.cs`、`src/AFMediaBar/Classes/Services/Lyrics/TrackMetadataNormalizer.cs`、`installer/AFMediaBar.iss`
- **根因**：① 无前置单实例互斥保护，重复双击或升级覆盖后残存双进程在任务栏画重影；② QQ 音乐扫码登录缺少 `y.qq.com` OAuth 换票步骤报错「请求的应用不存在」；③ Apple Music Windows 在歌手字段拼接 `歌手 — 专辑` 尾缀导致歌词搜索失配。
- **修复**：引入 `SingleInstanceActivation` 前置单实例（重复双击唤起设置窗、自启并发静默退出）与安装器升级关旧进程；补齐 QQ QR OAuth 换票与校验；`TrackMetadataNormalizer` 自动清洗 Apple Music 歌手尾缀。
- **回归锚点**：`tests/AFMediaBar.Layout.Tests/SingleInstanceActivationTests.cs`、`QQMusicQrLoginServiceTests.cs`、`TrackMetadataNormalizerTests.cs`

---

## F. 社区自动化值守守护（Melos-Marketing）

> 对应仓库/目录：`C:\Users\XOS\Melos-Marketing\tools\` 与 `monitors\`（小红书三群 + 私信 + 评论区统一值守枢纽）。

### BUG-059｜小红书跨会话 DOM 竞态导致私信内容串读进「Melos 交流群 3」并误自动发群
- **版本 / 提交**：Unified Hub 初版 → 2026-12-09 加固修复 · **严重度**：P0
- **来源**：实录证据 `monitors/xhs_unified_hub.log`（`2026-12-09 00:46:46` ~ `00:47:44`）与 `monitors/escalation_queue.jsonl` `#225`–`#240`
- **涉及文件**：`C:\Users\XOS\Melos-Marketing\tools\xhs_unified_hub_bridge.mjs`、`xhs_unified_hub.py`
- **根因**：① 统一枢纽刚读完私信 `布吉丢`（含白条拍屏图与「不过这个小插件越做越好了」）后点击侧栏切换至 `Melos 交流群 3`，React SPA 异步渲染尚未切换完 `.xhs-im-msg-list`，抓取脚本即读取了残留的私信 DOM；② 旧解析器在群聊气泡未找到 `.chat-item__name` 时错误回退取 `leftBody.firstElementChild`（气泡正文）充当 `sender`，结果 19 条私信气泡被冒充成 3 群群消息入队，并触发自动回复把“白色小条正在查”公开误发到了 3 群。
- **修复**：建立五道硬防线——① `selectConversation` 改用 `inspectConversationDOM` 强校验目标 Header、侧栏高亮激活项、非 loading 状态以及 `msgSig` 确实相对切换前发生变化，否则报 `CONV_STALE_DOM_MISMATCH` 拒读；② `readConversation` 群聊模式严禁回退气泡正文作 `sender`，若存在入站气泡却 `incomingWithSenderElCount === 0` 或抓后 Header 失配，直接返回 `STALE_DOM_GROUP_MISSING_SENDER` / `STALE_DOM_HEADER_MISMATCH`；③ `sendConversation` 发送前二次校验当前会话 Header 与侧栏高亮防错发；④ `xhs_unified_hub.py` 维护 `RECENT_DM_CONTENT_FPS`（30 分钟 TTL / 上限 300）私信内容指纹墙，命中 ≥2 条直接中止该轮群聊处理；⑤ 遇 `stale_dom_mismatch` 自动回滚 `sidebar_sigs` 待下轮重读。
- **回归锚点**：运行 `xhs_unified_hub.py --once --dry-run` 交叉切会话验证 + `xhs_unified_hub.log` 零 `GROUP_DM_LEAK_ABORT` 串读复核。

### BUG-060｜`start_xhs_unified_hub.ps1` 嵌套 PowerShell 外壳浪费 ~178 MB 且杀父留孤儿 Python
- **版本 / 提交**：Unified Hub 初版 → 2026-12-09 重构修复 · **严重度**：P0
- **来源**：本机任务管理器与 `Win32_Process` 巡检发现重启值守后出现双份 `xhs_unified_hub.py` 并发抢占 Ego Browser 会话，且多余外壳占用 ~178 MB 内存
- **涉及文件**：`C:\Users\XOS\Melos-Marketing\tools\start_xhs_unified_hub.ps1`
- **根因**：旧启动脚本用嵌套 `powershell.exe` 包装拉起 `python.exe` 并把外壳 PID 写入 `xhs_unified_hub.pid`；执行 `stop` 时只 `Stop-Process` 杀掉外层 PowerShell，导致子进程 `python.exe` 沦为孤儿进程继续在后台无限轮询并和后续新拉起的实例争抢同一个 `ego-browser` TaskSpace。
- **修复**：`start` 改为直接 `Start-Process -FilePath $Python`（零嵌套外壳，stdout 重定向至 `NUL` 防管道继承挂起，stderr 写入独立故障日志），启动前调用 `Get-HubProcesses` 拒绝重复拉起；`stop` 改为 `Stop-ProcessTree`（`taskkill /PID ... /T /F`）并全量扫描 `Win32_Process` 清剿所有残留/未追踪孤儿 `xhs_unified_hub.py` 进程；`status` 同时核对 PID 文件与全机存活实例并告警重复进程。
- **回归锚点**：连续执行 `start -> status -> stop -> status` 验证 `HUB_STOP_VERIFY remaining_daemons=0`。

### BUG-061｜作者手动回复私信触发侧栏变化，引起整段历史私信重新告警风暴
- **版本 / 提交**：Unified Hub 初版 → 2026-12-09 修复 · **严重度**：P1
- **来源**：实录证据 `monitors/xhs_unified_hub.log`（`2026-12-09 03:02:00`–`03:02:03`）与 `escalation_queue.jsonl` `#241`–`#246`（回复 `咬口软糖🔮` 后 6 条历史旧私信被重新全部入队告警）
- **涉及文件**：`C:\Users\XOS\Melos-Marketing\tools\xhs_unified_hub.py`（`process_dm`）
- **根因**：作者手动回复私信后，该对话在侧栏的摘要预览发生变化，触发 `changed_dms` 进入 `process_dm`；旧逻辑对整段拉回的来信逐条比对 `dm_seen_fps`，凡之前未种过指纹的历史来信全部被当成新私信重推告警。
- **修复**：扫描会话气泡定位最后一条己方发出消息索引 `last_me_idx`（`side == "me" || is_self`），将 `messages[:last_me_idx + 1]` 全部静默写入 `dm_seen_fps` 绝不告警；若最后一条气泡就是己方发出则直接 `DM_OWNER_LATEST_SKIP` 返回；仅对 `last_me_idx` 之后的 `tail_slice` 检查新来信并同步跳过 `escalation_handled.json` 已处理项。
- **回归锚点**：模拟己方回复私信后的单次 `--once` 轮询，确认日志记录 `DM_OWNER_LATEST_SKIP` 且 `escalation_queue.jsonl` 无新增旧消息。

### BUG-062｜长时值守状态文件、图片缓存、告警队列与 Ego Browser 渲染进程内存膨胀
- **版本 / 提交**：早期 4 守护进程 & Unified Hub 初版 → 2026-12-09 治理 · **严重度**：P1
- **来源**：长时挂机巡检（`monitors/vision_cache` 积压上百张原图、`xhs_unified_hub.log` 与 state 列表无限追加、Chromium `/notification` 页面渲染进程内存缓慢上涨）
- **涉及文件**：`C:\Users\XOS\Melos-Marketing\tools\xhs_unified_hub.py`、`xhs_unified_hub_bridge.mjs`
- **根因**：历史去重指纹数组、`replied_members`、`sidebar_sigs`、下载的视觉识别原图与 `escalation_queue.jsonl` 均只增不减；且长生命周期通知页反复 `reload` 从不销毁标签页，导致 Ego Lite 浏览器渲染进程内存持续攀升。
- **修复**：① `save_state` 自动去重裁剪（各类 `seen_fps` 限 400、`replied_members` / `replied_comment_users` 7 天 TTL 且限 500、`sidebar_sigs` 限 200、`send_timestamps` 限 1 小时 200 条）并采用 `.tmp` + `os.replace` 原子写盘；② 每 20 轮评论周期（~15 分钟）调用 `cleanup_vision_cache`（保留最新 60 张 / 24h TTL）与 `compact_escalation_queue_if_needed`（超 2 MB 或 1200 行自动保留全部未处理 + 最近 200 条已处理）；③ 日志超 `5 MB` 自动轮转；④ 每 120 轮评论周期（~90 分钟）调用 `recycle_tabs` 新建干净 Chat 页并将辅助页卸载至 `about:blank` 释放渲染内存；⑤ 连续 4 次桥接失败熔断退避 120s 保护 Ego Lite。
- **回归锚点**：核查 `xhs_unified_hub.log` 出现 `VISION_CACHE_CLEANUP` 与 `TAB_RECYCLE` 记录且重启后 `xhs_unified_hub_state.json` 体积维持在数 KB 量级。

### BUG-063｜值守脚本产品事实硬编码旧版本号，发版后自动回复报旧版口径
- **版本 / 提交**：V1.3 → V1.4 → V1.4.1 发版窗口期 · **严重度**：P2
- **来源**：实录证据 `monitors/xhs_unified_hub.log`（`2026-12-09 00:38:26` 向 `佛悟`、`01:12:03` 向 `小红帽` 自动回复仍报旧版本号 `V1.4`，早期回复亦曾沿用 `V1.3` 事实清单）
- **涉及文件**：`C:\Users\XOS\Melos-Marketing\tools\xhs_comment_vibe_guardian.py`、`xhs_group_vibe_guardian.py`
- **根因**：评论与群聊值守脚本各自硬编码了一大段静态产品事实 Prompt，软件主仓发版更新 `CHANGELOG.md` / `docs/latest.json` 后若未同步刷新两份脚本，自动回复会持续输出过期版本号与已修复的旧问题排查口径。
- **修复**：同步刷新两份脚本的产品事实清单至当前最新版本，并将「同步更新营销值守脚本版本与已修缺陷口径」纳入每次发版必检清单（后续建议从 `Melos-Release/docs/latest.json` 动态读取版本号）。
- **回归锚点**：发版前核对 `xhs_comment_vibe_guardian.py` 与 `xhs_group_vibe_guardian.py` 版本号与 `docs/latest.json` 完全一致。
