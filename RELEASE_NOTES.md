# Melos V1.4.2

一次围绕 **四大主流音乐软件实机全链路根治（QQ / 网易云 3.1.44 / 酷狗 20.1 / 酷我 9.6）** 与 **纯色专辑取色回归 + 自定义调色** 打造的稳定性与质感大更新。

## 本次更新重点

- **纯色卡片回归「默认跟随封面取色」+ 自由调色**：展开面板与独立桌面卡片的「纯色」外观默认自动提取专辑封面纯色（亮色封面柔和提亮、深色/彩色封面保留 OKLCH 精准色调，零光球零 Shader）；面板设置内新增「跟随封面取色」开关、实时色值徽标、8 组精选预设色块与 RGB 自由调色微调器。
- **酷狗音乐 `20.1+` 高频「下一首没进度/歌词不动」与最小化拖动彻底根治**：破案修复酷狗在 VIP/限免曲把底栏时间覆写为「限时免费听」导致进度归零的根因（接入时长缓存 + 进度条百分比平滑兜底与锁争用隔离）；最小化与托盘隐藏态支持零弹窗不抢焦点精准拖动进度；跳过不可见歌词写真子树将查询速度提速 3–10 倍；修复取消喜欢触发「安全验证」占锁、跑马灯标题 `shift=9` 失配及 SMTC 糊图专辑名提取。
- **酷我音乐 `9.6` 全面升级至一等体验**：修复 175% 高 DPI 屏下因酷我内部 `1.50x` 缩放导致完全失联的致命问题；接入零提权只读共享内存（`Local\kwplayobject.section`）实现实时毫秒级进度、拖动跳转、在线逐字歌词（兼容非 VIP 29 秒试听流）与高清封面补全；支持最小化及 VIP 弹窗态静默播控、区域红心识别与 `KwService` 音频进程绑定，并隐藏无效循环按钮。
- **网易云音乐 `3.1.44` 跨屏拖动、后台播控与「相似歌曲」全修**：修复混合 DPI 副屏下 CEF 坐标垂直偏移 156 px 导致拖动全失效且误抢焦点（实测由 4s 超时降至 50ms、零抢焦点）；兼容 3.1.44 `Role=57` 恢复关 SMTC 后台及最小化态静默播/停；引入主窗口标题兜底与错配主动刷新，将「相似歌曲」切歌延迟从 8 秒压至 0.74 秒且零歌名串台。
- **QQ 音乐丝滑跳转与白条残留清零**：消除 QQ 音乐拖进度时 UIA 回读带来的顿挫感与 `TXGuiFoundation` 托盘唤醒绿点白条残留，补齐旧版 QQ 音乐提示横幅；同步完成多轮红队 P0/P1 审计修复（含任务栏胶囊圆角与多项并发/UI 细节），并将全部 77 条历史缺陷沉淀至回归测试套件。

### 升级说明
- **已安装 V1.2 / V1.3 / V1.4 / V1.4.1 的用户**：直接打开 **「设置 → 关于与更新 → 检查更新」** 即可一键自动升级到 **V1.4.2**（个人设置与登录态完整保留）。
- **首次安装或更早版本用户**：下载运行 **`Melos-Setup-V1.4.2.exe`** 即可安装或覆盖升级。
- **Edge 下载提示说明**：如遇 Edge 提示「很少有人下载」，将鼠标移到下载项右侧点 **`...` →「保留」→「显示详细信息」→「仍然保留」** 即可；首次运行若遇 Windows SmartScreen 蓝色提示，点 **「更多信息 → 仍要运行」**。

## English

- **Album-sampled Pure Solid card theme + custom RGB tuning**: Pure Solid mode on both Expanded Panel and Desktop Music Card now defaults to **Follow album artwork** with OKLCH-calibrated flat tones (zero shaders/glare), plus 8 curated swatches, live hex readout, and a built-in RGB color tuner.
- **KuGou Music `20.1+` full live-verified overhaul**: Fixed the #1 *"no progress / frozen lyrics on next track"* bug caused by KuGou replacing footer timestamps with `'限时免费听'` (via track-duration LRU caching, slider-percentage smooth fallback, and `IsBusy` semaphore isolation); enabled zero-flash minimized & tray-hidden seeking, skipped invisible lyric subtrees (3–10× faster reads), guarded modal `'安全验证'` unlike popups, fixed marquee `shift=9` rotation, and extracted `《Album》` from `AlbumArtist` for crisp online artwork.
- **KuWo Music `9.6` first-class upgrade**: Fixed 175% DPI detection failure (`1.50x` quantized scale auto-detection), added read-only `Local\kwplayobject.section` shared memory for millisecond timeline, seeking, online syllable-synced lyrics (with 29s preview guard), and HD artwork; restored minimized & modal-disabled silent transport, region-based heart detection, and `KwService` WASAPI audio binding.
- **NetEase Cloud Music `3.1.44` live-verified fixes**: Fixed mixed-DPI secondary-monitor CEF seek offset (4s timeout/focus-steal → 50ms, zero focus-steal), added `Role=57` support for silent background & minimized play/pause, and cut Similar Songs track-switch lag from ~8s down to 0.74s with live window-caption rescue and rate-limited SMTC refresh.
- **QQ Music smooth seek, zero residue & 77-bug regression ledger**: Eliminated QQ Music seek stutter and `TXGuiFoundation` white-bar residue on tray wakeups, added legacy-client guidance banner, resolved red-team P0/P1 UI/concurrency findings, and archived all 77 historical bugs with automated regression tests.
