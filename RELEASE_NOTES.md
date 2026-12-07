# Melos V1.4

一次围绕长稳零泄漏、低配流畅运行、胶囊材质美学、网易云 3.1.44 根治与任务栏精准定位的全面进化。

## 本次更新重点

- **长稳性能与内存深度瘦身**：根治长时间运行下的 SMTC / UIA 线程与句柄增长及 240 Hz 高刷任务栏重绘开销；新增关闭完整面板 60 秒后深度内存回收、播放器封面按需缓存、独立桌面卡片零 GPU 阴影与静止 0 Hz 休眠，实测常驻专用工作集与显存占用大幅下降。
- **新增「极简（30 Hz 省电）」性能档位**：应用页性能档位扩充至 5 档（自动 / 流畅 / 均衡 / 省电 / 极简），明确标注每档刷新率上限，核显轻薄本与低配电脑也能零负担常驻听歌。
- **全新纯平哑光磨砂胶囊 & 顶卡直出材质选择**：彻底去除反光油腻顶光带，带来贴近原生任务栏质感的纯平哑光雾面；「显示模式」顶部主卡直接提供 **全透明 / 哑光磨砂 / 封面取色 / 纯色** 四档材质与独立透明度调节（磨砂浓度 15–90%，封面取色 25–100%）。
- **网易云音乐 3.1.44 完整根治**：修复 3.1.44 开启 SMTC 后多歌手曲目无进度条、无歌词与本地歌曲读取报错；重写后台静默进度跳转（不抢焦点、不弹网易云主窗口），同步修复灵动岛点击触发源播放器弹窗的问题。
- **任务栏精准停靠修复**：修复 Win11 居中任务栏图标较多、右侧缝隙变窄时自动停靠误切右对齐导致胶囊偏离最左边缘、紧贴「开始」按钮的问题，并加固副屏 Win11 任务栏左端探测。
- **专注模式与稳定性加固**：修复专注模式光影舞台细节回归与 WebView2 稳定性，并全面升级各播放器与系统接口的超时与资源回收机制。

### 升级说明
- **已安装 V1.2 / V1.3 的用户**：直接打开 **「设置 → 关于与更新 → 检查更新」** 即可一键自动升级到 V1.4（个人设置与登录态完整保留）。
- **首次安装或更早版本用户**：下载运行 **`Melos-Setup-V1.4.exe`** 即可安装或覆盖升级。
- **Edge 下载提示说明**：如遇 Edge 提示「很少有人下载」，将鼠标移到下载项右侧点 **`...` →「保留」→「显示详细信息」→「仍然保留」** 即可；首次运行若遇 Windows SmartScreen 蓝色提示，点 **「更多信息 → 仍要运行」**。

## English

- **Long-session stability, memory & 240 Hz overhaul**: Resolved SMTC/UIA thread & handle accumulation and 240 Hz taskbar repaint drain; added 60-second post-panel deep memory reclaim, lazy provider artwork caches, bounded cover decoding, GPU shadow removal + 0 Hz idle sleep on Desktop Music Card, OKLCH LUT samplers, and O(log N) lyric lookups.
- **New `Minimal (30 Hz power saver)` performance tier**: Expanded performance tiers to 5 clear options with explicit refresh-rate ceilings so thin-and-light laptops and lower-spec PCs run effortlessly.
- **Flat Matte Frosted Capsule & top-card material selector**: Eliminated the glossy top sheen for a crisp architectural matte finish; promoted **Clear / Matte / Album / Solid** material controls plus live density/opacity sliders (`15–90%` matte, `25–100%` album) directly into the top Display Modes card.
- **NetEase Cloud Music 3.1.44 full fix**: Fixed multi-artist SMTC merge and lyric lockouts, local-track metadata crashes, and silent background seeking without popping up the main window; fixed Dynamic Island click routing to stop unintended player popups.
- **Accurate taskbar Auto docking**: Fixed crowded centered Win11 taskbars flipping `Auto` to `End` (gluing the capsule beside the Start button instead of anchoring cleanly at the far left) and hardened recursive XAML host detection on secondary monitors.
- **Focus Mode & resilience polish**: Hardened Focus WebView2 stages, HTTP timeouts, and lifecycle cleanup across all player adapters.
