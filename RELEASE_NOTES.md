# Melos V1.4.1

一次围绕 **240 Hz 零闪烁自由缩放、QQ / 网易云秒速精准跳转、隐藏专辑封面、任务栏防卡死与设置页零模糊切页** 打造的深度精修更新。

## 本次更新重点

- **展开面板 & 独立桌面卡片自由缩放（240 Hz 零闪烁）**：两张卡片均支持四边四角自由拖拽缩放、记忆缩放比例、100% 磁吸刻度与双击物理弹簧复位；配备高分屏精工指针与严丝合缝贴合圆角倒角的专辑配色折射边光；以固定展开画布与双缓冲离屏舞台彻底根除 240 Hz 高刷闪烁、拖角跳变、下坠挡住任务栏胶囊与画刷内存增长。
- **面板设置新增「隐藏专辑封面」& 3D / 平面歌词分档更清晰**：在展开面板的「面板设置」中可一键隐藏专辑封面切为纯净歌词卡片，并优化弹窗高度不再裁切底部「更多设置」；关闭「3D 歌词滚轮」后彻底回归纯粹锐利的平面歌词，与 3D 圆柱滚筒拉开层次感。
- **QQ 音乐 & 网易云秒速跳转根治**：修复 QQ 音乐因长生命周期 SMTC 缓存滞后导致的「播放器尚未确认跳转」误报，补齐托盘唤醒布局时序与底部原生时钟兜底自动恢复，叠加滑块预热缓存实现跟手秒跳；同步根除提示条过期触发的 `ToolTip` 异常与音频刷新跨线程异常。
- **任务栏防卡死、自动隐藏偏移与固定宽度歌词修复**：消除 Win11 Explorer 跨进程死锁和自动隐藏任务栏弹出时的胶囊上漂；修复任务栏固定宽度模式下前奏期截断与长歌词跑马灯不重播。
- **专注模式首帧握手、Win10 卡片去灰框、设置页零糊切页与轻薄本瘦身**：专注模式增加首帧状态握手 ACK 重放，根治偶发只显示动态流光不出歌词；彻底去除 Win10 独立桌面卡片灰框；设置窗口切换分页实现零位移零模糊；进一步收紧首帧与核显轻薄本内存/CPU 占用。

### 升级说明
- **已安装 V1.2 / V1.3 / V1.4 的用户**：直接打开 **「设置 → 关于与更新 → 检查更新」** 即可一键自动升级到 **V1.4.1**（个人设置与登录态完整保留）。
- **首次安装或更早版本用户**：下载运行 **`Melos-Setup-V1.4.1.exe`** 即可安装或覆盖升级。
- **Edge 下载提示说明**：如遇 Edge 提示「很少有人下载」，将鼠标移到下载项右侧点 **`...` →「保留」→「显示详细信息」→「仍然保留」** 即可；首次运行若遇 Windows SmartScreen 蓝色提示，点 **「更多信息 → 仍要运行」**。

## English

- **Zero-flicker 240 Hz free-drag resize (Expanded Panel & Desktop Card)**: Persisted 8-way scaling with 100% magnetic detent, double-click spring reset, HiDPI precision cursors, bevel-locked album-harmonized rim lighting, fixed panel envelope, and double-buffered card stage — zero flicker, zero taskbar overlap, and zero brush leaks.
- **Hide Album Artwork & distinct 3D vs Flat lyrics**: Added the **Hide album artwork** toggle in Panel Settings with non-clipped sheet sizing, and sharpened the visual separation between the 3D lyric drum and crisp flat lyrics.
- **Reliable instant QQ Music & NetEase seeking**: Restored on-demand fresh SMTC readback with native footer-clock recovery and safe tray-wakeup timing for QQ Music, added slider prewarm caching, and fixed the `HideAudioFeedback` ToolTip crash and cross-thread audio refresh guard.
- **Taskbar deadlock, auto-hide drift & fixed-width lyrics**: Eliminated Win11 Explorer cross-process deadlocks, auto-hide capsule upward drift, and fixed-width lyric truncation/marquee stalls.
- **Focus Mode handshake, Win10 borderless card, crisp Settings & iGPU budgets**: Added Focus Mode JS state ACK replay for blank first-open stages, removed the Windows 10 Desktop Card grey frame, eliminated Settings tab-switch text blur/shift, and trimmed frame-1/iGPU budgets.
