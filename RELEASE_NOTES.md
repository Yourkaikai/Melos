# Melos V1.2

集中修复网易云切歌弹窗口、重复双击多开、QQ 音乐扫码登录与软件内自动更新闭环，体验更稳更省心。

## 本次更新重点

- **网易云切歌不再弹窗口**：后台播放/切歌优先走静默 Windows SMTC，不再触发 `orpheus://` 协议拉起主窗口；同步更正软件内、README 与官网指引为实机路径 **`网易云 3.x → 设置 → 系统 → 开启SMTC`**。
- **单实例保护 & 升级清旧副本**：重复双击 Melos 不再产生多个重叠进程，而是直接唤醒当前实例打开设置窗口；开机自启（`--startup`）与手动启动同时发生时安静退出；安装升级时向导可自动关闭旧版残留副本并保留原目录与个人设置。
- **软件内自动更新闭环**：打开「设置 → 关于与更新 → 软件更新」，支持 GitHub API / 官网 / GitHub Raw 多线路检测、国内加速通道自动重试、SHA-256 完整性校验与一键重启安装（便携版也可通过向导平滑转为安装版）。
- **QQ 音乐扫码登录与红心体验修复**：修复手机 QQ 扫码报「请求的应用不存在」并补全 OAuth 换票链路；清除红心按钮遗留的「粘贴 Cookie」提示，未登录或过期时点击红心直接跳转到「额外功能」扫码登录。
- **Apple Music 歌词与酷狗细节打磨**：自动清洗 Windows 版 Apple Music 上报的 `歌手 — 专辑`（含 `- Single` / `- EP`）尾缀提升歌词命中率；酷狗音乐切换循环模式后自动安全收起残留弹窗；修复设置窗口关闭后的排队导航边界问题。

### 升级说明
- **已安装 V1.1 / V1.0 的用户**：运行一次 **`Melos-Setup-V1.2.exe`** 即可覆盖升级（向导会自动关闭旧版运行中的进程，设置与登录态完整保留）；从 V1.2 起，后续版本可直接在「设置 → 关于与更新」内一键自动升级。
- **Edge 下载提示说明**：如遇 Edge 提示「很少有人下载」，将鼠标移到下载项右侧点 **`...` →「保留」→「显示详细信息」→「仍然保留」** 即可。

## English

- **Silent NetEase Cloud Music skipping**: Background transport commands now prefer silent Windows SMTC instead of invoking `orpheus://` protocol launches that popped NetEase to the foreground; updated in-app and documentation setup paths to the verified **NetEase 3.x → Settings → System → Enable SMTC**.
- **Single-instance activation & clean upgrades**: Re-launching Melos brings the existing settings window forward instead of spawning duplicate instances (`--startup` exits quietly when already running), and the V1.2 installer cleanly closes legacy copies while preserving your settings.
- **Restored in-app auto-updater**: Open **Settings → About & updates → Software updates** to check GitHub API / website / Raw endpoints, download with alternate mirror retries, verify SHA-256, and restart to install (portable users can also switch to the installed build through the wizard).
- **QQ Music QR sign-in & heart setup**: Replaced the revoked QQ Connect AppID with active `y.qq.com` OAuth ticket exchange, removed legacy "paste cookie" tooltips, and wired unconfigured/expired heart clicks directly to **Extra features**.
- **Apple Music lyrics & Kugou polish**: Strips Windows Apple Music `Artist — Album` em-dash suffixes (`- Single` / `- EP`) for cleaner lyric matching, safely dismisses Kugou's repeat-mode popup after toggling, and guards queued Settings navigation after window close.
