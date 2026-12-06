# Melos V1.1

面向 V1.0 首日真实反馈的全面打磨版本：开箱即与宣传片一致、支持四边与左对齐任务栏、接入更多音乐软件，并彻底修复多项内存、句柄与 COM 泄漏。

- **开箱即用体验统一**：全新安装默认常驻极简播控、点胶囊展开完整播放器、悬停滚轮玻璃水调当前应用音量、红心按钮默认开启，并彻底移除任务栏 `MEM XX%` 性能监测组件；全新升级「面板设置」毛玻璃界面。
- **智能自动定位与四边任务栏**：新增 `智能自动` 停靠位置（居中 Win11 停靠左侧，左对齐 Win11 / Win10 及左右竖向任务栏稳定停靠托盘侧，切换系统对齐方式实时跟随）；支持 48px@150% DPI 纯封面极简竖栏与四边向桌面内侧展开动画。
- **10 秒内置连接指引与全音乐软件兼容**：点击待机音符或托盘「找不到歌名？」打开统一排查面板，自动检测正在发声但未传歌名的播放器并给出对应一步指引；原生直连 AIMP 5.40 Remote SDK、洛雪音乐 OpenAPI，一等支持 YouTube Music 与浏览器播歌一键跟随，修复酷狗与网易云桌面端适配。
- **深度内存与稳定性治理**：修复网易云进程句柄泄漏、酷狗 / 网易云 MSAA `IAccessible` COM 释放、QQ 音乐暂停/息屏下 SMTC 轮询空转、独立播放器播放时误触发空闲剪枝，以及 Focus 模式 WebView2 息屏/最小化自动挂起与关窗深度回收；应用内检查更新新增 GitHub Pages 国内可用兜底线路。

**Windows x64** 用户请直接运行 `Melos-Setup-V1.1.exe`（122.1 MiB / 128.0 MB，SHA-256 `bddae13aded2ba7a124503b8e5cc96bc3e814e17f5237a11d72d28e7acc20036`）安装或覆盖升级（无需管理员权限）。便携版请解压 `Melos-V1.1-win-x64.zip`（143.6 MiB / 150.6 MB），保留同目录 `Assets` 文件夹并运行 `AFMediaBar.exe`。对应桌面源码与 `SHA256SUMS.txt` 校验文件随版本提供。

[官网与下载](https://yourkaikai.github.io/Melos/#download) · [国内高速下载（夸克网盘）](https://pan.quark.cn/s/927fe427485d) · [开源许可](https://github.com/Yourkaikai/Melos/blob/V1.1/COPYING)

## English

A comprehensive Day-1 feedback and stability release bringing out-of-the-box visual parity, 4-edge and left-aligned taskbar support, broader player compatibility, and deep memory/handle/COM leak fixes.

- **Out-of-the-box polish**: Fresh installs default to always-inline capsule controls, click-to-open expanded player, scroll-over-capsule optical water volume, heart favorites enabled by default, refreshed frosted-glass Panel Preferences, and complete removal of the taskbar `MEM XX%` metrics clutter.
- **Smart Auto placement & 4-edge taskbars**: New `Auto` dock position (Start on centered Win11, End beside the tray on left-aligned Win11/Win10 and Left/Right vertical bars, updating live on Windows alignment changes), cover-only compact vertical sidebars down to 48px @ 150% DPI, and edge-aligned popup transitions.
- **Built-in 10-second connection guide & broader player support**: Clicking the idle note or tray "Can't find track?" opens a unified troubleshooting panel with live audio-session detection and instant reconnect; adds native AIMP 5.40 Remote SDK and LX Music OpenAPI providers, first-class YouTube Music & one-click browser follow, and improved Kugou / NetEase handling.
- **Memory, handle & WebView2 hardening**: Fixes NetEase process-handle leaks, deterministic MSAA `IAccessible` COM release for Kugou and NetEase, paused/screen-off polling storms on QQ Music and Kugou, standalone playback Idle-pruning bug, Focus WebView2 suspend/close reclaim, and dual-endpoint update checks.

Run `Melos-Setup-V1.1.exe` (122.1 MiB / 128.0 MB, SHA-256 `bddae13aded2ba7a124503b8e5cc96bc3e814e17f5237a11d72d28e7acc20036`) on Windows x64 to install or upgrade per-user without UAC elevation, or extract `Melos-V1.1-win-x64.zip` (143.6 MiB / 150.6 MB) and launch `AFMediaBar.exe` alongside its `Assets` folder.
