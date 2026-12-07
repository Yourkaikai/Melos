# Melos

<div align="center">

  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/icon_white.png">
    <img src="docs/assets/icon_dark.png" alt="Melos 唱片与唱片套标识" width="140" height="140">
  </picture>

  <h3>把桌面的空白，留给一直陪着你的歌。</h3>

  <p>
    开源免费的 Windows 10 / 11 任务栏音乐与逐字歌词伴侣——无广告、无遥测、零 Explorer 注入。
  </p>

  <p>
    简体中文 · <a href="README.en-US.md">English</a>
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download"><b>立即下载 V1.3（官网）</b></a> ·
    <a href="https://pan.quark.cn/s/2d22fe9c3d2a"><b>国内高速下载（夸克网盘，免提取码）</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/download/V1.3/Melos-Setup-V1.3.exe"><b>直下安装版 Melos-Setup-V1.3.exe</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/tag/V1.3">GitHub Releases</a> ·
    <a href="RELEASE_NOTES.md">发行说明</a> ·
    <a href="CHANGELOG.md">更新日志</a> ·
    <a href="https://github.com/Yourkaikai/Melos/issues">反馈与建议</a>
  </p>

  <img src="website/public/assets/site-share.jpg" alt="Melos Windows 任务栏音乐伴侣与专辑光场预览" width="840">

</div>

> **不懂代码？不用克隆仓库，直接点这里装好就用：**
>
> - **中国大陆推荐**：[点这里去夸克网盘高速下载（免提取码）](https://pan.quark.cn/s/2d22fe9c3d2a)，进入后下载 **`Melos-Setup-V1.3.exe`** 双击安装即可。
> - **GitHub 直连**：[直接下载 `Melos-Setup-V1.3.exe`](https://github.com/Yourkaikai/Melos/releases/download/V1.3/Melos-Setup-V1.3.exe) 或前往 [官网互动下载页](https://yourkaikai.github.io/Melos/#download)。
> - **请不要点页面右上角绿色的 `Code → Download ZIP`**：那是开发者源码压缩包，里面没有可直接双击运行的 `.exe` 安装程序。

---

## 简介

Windows 11 任务栏图标居中后，最左侧常常空着一块；双屏干活或打游戏时，副屏也经常不知道放什么。

Melos 是一款开源免费的 Windows 10 / 11 任务栏音乐伴侣。它读取 Windows 系统媒体控制（GSMTC）会话及部分播放器的官方本地接口，把旋转唱片封面、标题、歌手、实时频谱、进度与逐字歌词放进任务栏，并自动适配居中、靠左及上下左右四边任务栏：

- **常驻极简播控**：切歌与播放键常驻胶囊内，无需悬停切换。
- **点一下展开完整卡片**：点击胶囊任意封面或文字区域，即可弹出随专辑封面变色的完整播放器（支持原色光场、水纹与极光三种材质）。
- **悬停滚轮水波调音**：鼠标放在胶囊上滚动滚轮，用玻璃水光学反馈直接调节当前音乐软件音量；按住 `Shift + 滚轮` 即可切歌。
- **副屏专注模式**：内置 28 款动态光影舞台（含长虹玻璃、北境极光、泻湖水纹等），可一键放到副屏全屏展示同步歌词。

程序以独立 WPF 进程运行，**零 Explorer 注入**。空闲稳态下任务管理器专用工作集约 **8.5 MB**、CPU 占用约 **0%**；**平时不启动任何 WebView2 进程**，仅在打开副屏「专注模式」时按需加载，最小化或息屏自动挂起，关闭窗口立即回收内存。

## 功能

| 类别 | 功能 |
| --- | --- |
| 媒体控制 | 常驻上一首 / 播放暂停 / 下一首、进度跳转、来源切换与「恢复自动跟随」 |
| 实时歌词 | 任务栏与完整播放器支持逐字歌词，可设置词源、单曲时间偏移与双语译文 |
| 四边与左对齐适配 | **智能自动定位**：居中 Win11 停靠左侧，左对齐 Win11 / Win10 与左右竖向任务栏稳定停靠托盘侧，自动避让图标、支持自由拖动与 48px 极简纯封面竖栏 |
| 完整播放器 | 3D 光学圆柱歌词滚筒、唱片动效、蓝噪防色带专辑光场，提供 **原色光场、水纹、极光** 材质与实时声波；另支持 **独立桌面音乐卡片** 自由悬浮 |
| 专注模式 | 无边框融合窗口或全屏展示同步歌词与播控，提供 **28 款动态光影舞台**（秒开画廊，含长虹玻璃等），多屏支持主屏展开或一键滑向副屏 |
| 音频输出 | 胶囊悬停滚轮玻璃水调当前应用音量、应用音量合成器、输出设备切换与空间音效直达 |
| 快捷与视觉 | 打开音乐软件、实时镜像频谱与切歌通知 |
| 播放器「我喜欢」 | 默认开启红心按钮：支持网易云音乐（桌面态 / 扫码登录）、QQ 音乐（扫码或 Cookie 登录）、酷狗音乐、汽水音乐、Spotify 与 Apple Music |

## 3 步快速安装与上手

1. **下载安装**：下载并运行 **`Melos-Setup-V1.3.exe`**（默认安装到当前用户目录，**无需管理员权限**；自带自包含 .NET 10 运行时，无需另装运行库）。若 Edge 提示「很少有人下载」，点该行右侧 **`...` →「保留」→「显示详细信息」→「仍然保留」**；首次运行如遇 Windows SmartScreen 蓝色提醒，点 **「更多信息 → 仍要运行」** 即可。
2. **开始听歌**：打开任意音乐软件播放一首歌，任务栏胶囊会立刻出现。未播歌时任务栏只保留一枚低调小音符。
3. **遇到没出歌名？点小音符即可**：点击任务栏待机音符或右键托盘选择 **「找不到歌名？」**，内置引导面板会自动识别你正在运行的播放器，只展示对应软件的开启步骤，改完设置点 **「我开好了，重新连接」** 立即生效。

### 安装包说明

- **系统要求**：Windows 11，或 Windows 10 1809（内部版本 17763）及以上，x64。安装包与便携包均**自带自包含 .NET 10 运行时**，无需额外安装框架。[Microsoft .NET 支持范围](https://learn.microsoft.com/zh-cn/dotnet/core/install/windows#supported-versions)
- **专注模式依赖**：仅副屏「专注模式」需要 Microsoft Edge WebView2 Runtime（Windows 10 全新安装也可能缺少此组件，可在 [微软官网下载](https://developer.microsoft.com/microsoft-edge/webview2/#download)）。
- **版本文件**（含对应 `SHA256SUMS.txt` 校验）：
  1. **安装版（推荐）**：`Melos-Setup-V1.3.exe`（118.9 MiB / 124.7 MB）
  2. **便携版**：`Melos-V1.3-win-x64.zip`（142.6 MiB / 149.6 MB；解压后运行 `AFMediaBar.exe`，请保留同目录下的 `Assets` 文件夹）
  3. **对应源码**：`Melos-V1.3-source.zip`

<details>
<summary><b>展开查看 SHA-256 校验方法与 SmartScreen 说明</b></summary>

可在 [GitHub Releases](https://github.com/Yourkaikai/Melos/releases/tag/V1.3) 或夸克网盘获取同渠道对应的 `SHA256SUMS.txt`，然后在下载目录运行 PowerShell 核对：

```powershell
Get-FileHash .\Melos-Setup-V1.3.exe -Algorithm SHA256
# GitHub Releases 预期结果：1ff6c04124dac61c7e843c53853c3b6f82360d018fa971cdfd9867fa43e8dd31
```

> **为什么 Edge 提示「很少有人下载」或 Windows 提示「已保护你的电脑」？**
> Melos 是个人开源免费软件，暂未购买商业代码签名证书。核对 `SHA256SUMS.txt` 一致后：
> - **Edge 下载拦截**：把鼠标移到下载项右侧，点 **`...` →「保留」→「显示详细信息」→「仍然保留」**；
> - **Windows 蓝色提醒**：点击弹窗中的 **「更多信息」→「仍要运行」** 即可安全安装。

</details>

## 支持的音乐软件与开启速查

> 如果改完播放器设置仍未显示歌名，请先**切一首新歌**，再在 Melos 面板点击 **「我开好了，重新连接」**。另外请不要以「管理员身份」运行音乐软件（高权限进程会阻断普通权限下的音量调节与部分客户端读取）。

| 软件 | 连接方式 | 开启步骤与说明 | 歌名 | 切歌 | 进度 | 歌词 |
| --- | --- | --- | :---: | :---: | :---: | --- |
| **网易云音乐** | Windows SMTC（首选） / 窗口标题兜底 | 3.x 新版（已实机核对 3.1.41）打开「设置 → 系统」勾选 **「开启SMTC（开启后播放信息同步到系统菜单栏及壁纸等第三方软件）」**；若旧版 3.0.x / 2.x 无此项，请先更新到最新 3.x 或使用 BetterNCM `InfLink-rs`。未开 SMTC 时进入「仅识别歌名」兜底模式（隐藏假进度条且不抢焦点）。 | ✅ | SMTC 时 ✅ | SMTC 时 ✅（兜底隐藏） | 在线逐字 |
| **QQ 音乐** | Windows SMTC | 打开「设置 → 常规设置 / 热键」开启「系统媒体控制（SMTC）」，切一首歌后点击重新连接。 | ✅ | ✅ | ✅ | QQ / 在线逐字 |
| **酷狗音乐** | Windows SMTC + 桌面适配 | 使用 Windows 20.1+ 桌面版开始播放，支持切歌与 5 种循环模式；进度条仅供查看。 | ✅ | ✅ | 仅供查看 | 酷狗 / 在线逐字 |
| **汽水音乐** | Windows SMTC | 桌面端开始播放即可自动同步，优先匹配汽水词源。 | ✅ | ✅ | ✅ | 汽水 / 在线逐字 |
| **波点音乐** | 桌面原生适配（免 SMTC） | 桌面端开始播放即可自动同步，最小化及隐藏至系统托盘仍可实时读取曲目并无抢焦点播控（需保持波点默认媒体快捷键开启）；进度条仅供查看。 | ✅ | ✅ | 仅供查看 | QQ / 在线逐字 |
| **Spotify** | Windows SMTC | 头像 →「设置 → 显示」开启「使用媒体键时显示桌面叠加层（Show desktop overlay when using media keys）」。 | ✅ | ✅ | ✅ | 在线逐字 |
| **Apple Music（Windows）** | Windows SMTC | Windows 商店版原生支持，开始播放即可自动同步。 | ✅ | ✅ | ✅ | 在线逐字 |
| **YouTube Music（PWA / 桌面端）** | Windows SMTC（一等音乐源） | 播放自动接管，自动清洗 `- YouTube` / `Official MV` / `- Topic` 后缀精准匹配歌词。 | ✅ | ✅ | ✅ | 在线逐字 |
| **Chrome / Edge / Firefox / Brave / Arc** | Windows SMTC | 无桌面播放器时自动接管；**桌面暂停且浏览器播歌时**，点面板内 **「跟随浏览器」** 一键切换，随时可点「恢复自动跟随」。若浏览器不报歌名，打开 `chrome://flags/#hardware-media-key-handling` 设为 `Enabled` 并重启浏览器。 | ✅ | ✅ | ✅ | 在线逐字（自动去噪） |
| **洛雪音乐（LX Music）** | SMTC / 官方 OpenAPI | 安装版原生 SMTC；绿色便携版或需同步洛雪歌词，请在洛雪「设置 → 开放 API」开启本地服务（默认端口 `23330`）后点重新连接。 | ✅ | ✅ | ✅ | 洛雪 / 在线逐字 |
| **AIMP** | 官方 Remote SDK 原生直连 | **无需插件**，直接用 AIMP 播放本地音乐即可读取歌名、进度与切歌（适配官方 5.40 SDK 共享内存结构）。 | ✅ | ✅ | ✅ | 在线匹配（自动清理后缀） |
| **AnyListen** | Windows SMTC | 确认客户端内系统媒体控制已开启后点击重新连接。 | ✅ | ✅ | 视版本 | 在线逐字 |
| **foobar2000** | 内置 SMTC + DUI 状态栏 / 官方 `foo_beefweb` | 零插件即支持播放/暂停/切歌及默认界面（DUI）只读进度与歌词滚动；安装官方组件 `foo_beefweb`（默认 `127.0.0.1:8880`）可解锁全界面与托盘态的精确进度、绝对拖动、循环/随机双向控制与封面（也可用 v2 x64 版 `foo_mediacontrol` 并取消勾选内置 UVC）。注：foobar2000 无通用“我喜欢”收藏，WASAPI 独占/ASIO 会绕过系统音量混音器。 | ✅ | ✅ | 零插件仅查看 / `foo_beefweb` ✅ | 在线匹配 |
| **MusicBee** | 插件 SMTC | 安装 `mb_MediaControl` 插件至 `Plugins` 目录并在设置中启用后重启播放。 | ✅ | ✅ | ✅ | 在线匹配 |
| **椒盐音乐 / PotPlayer / VLC / WMP** | Windows SMTC | 确保播放器未关闭系统媒体键 / SMTC 集成，自动清理 `.flac/.mp3` 后缀并拆分 `歌手 - 歌名` 搜歌词。 | ✅ | ✅ | ✅ | 在线匹配 |

卸载安装版可打开 Windows「已安装的应用」选择 Melos；便携版退出后直接删除解压目录即可。设置与缓存位于 `%LOCALAPPDATA%\AFMediaBar`。从 V1.1.1 开始，打开「设置 → 关于与更新 → 软件更新」即可检查新版本、下载并重启安装。连接失败时软件会尝试其他线路，也可以在同一页重试。V1.1 及更早版本可以运行一次 V1.1.2 安装包覆盖安装。如果旧版开了多份，在向导里同意关闭正在使用文件的应用即可，原设置会保留。遇到问题或有建议欢迎前往 [GitHub Issues](https://github.com/Yourkaikai/Melos/issues) 反馈。

## 工作方式

```mermaid
flowchart LR
    A[媒体应用] -->|GSMTC 会话 / 官方本地接口| B[Melos]
    C[Windows Core Audio] -->|设备、音量、回环采样| B
    D[Windows 任务栏] -->|四边位置与自动隐藏状态| B
    B --> E[独立 WPF 任务栏子窗口]
```

Melos 通过 Windows 公开接口与播放器官方本地接口读取播放状态和音频信息，任务栏界面由独立 WPF 进程绘制，零 Explorer 注入。

## 隐私与安全

- 媒体信息与音量控制全部在本机处理，无广告、无遥测、无联网分析。
- 启用在线歌词来源后，程序仅使用清洗后的曲名、歌手、专辑或时长检索匹配歌词，可在设置中调整或全部关闭。
- 播放器收藏与专用控制依赖对应客户端能力或授权：网易云音乐沿用桌面客户端本地状态，QQ 音乐需扫码或配置与桌面客户端一致的账号。
- 程序以当前用户权限运行。安全问题请按 [SECURITY.md](SECURITY.md) 私下报告。
- This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

### Code signing policy（代码签名声明）

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

- **Team roles / 维护者角色**：
  - **Authors**: [Yourkaikai](https://github.com/Yourkaikai)
  - **Reviewers**: [Yourkaikai](https://github.com/Yourkaikai)
  - **Approvers**: [Yourkaikai](https://github.com/Yourkaikai)
- **Privacy policy / 隐私声明**：This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.（本程序无广告、无遥测；仅在用户主动启用在线歌词/封面补全、检查更新或授权播放器收藏时发起对应网络请求。）

## 从源码构建

需要 Windows、[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 PowerShell。打开源码根目录运行以下命令：

```powershell
dotnet restore .\src\AFMediaBar.slnx
dotnet build .\src\AFMediaBar.slnx -c Release --no-restore
dotnet test .\src\AFMediaBar.slnx -c Release --no-build
dotnet run --project .\src\AFMediaBar\AFMediaBar.csproj
```

要生成自包含程序及其资源，可运行：

```powershell
dotnet publish .\src\AFMediaBar\AFMediaBar.csproj -c Release -r win-x64 --self-contained true -o .\artifacts\publish
```

## 项目结构

```text
├── src/AFMediaBar/                 # WPF 应用、媒体与歌词服务、界面资源
├── tests/AFMediaBar.Layout.Tests/  # 布局、策略与设置测试
├── tools/                          # 项目工具与静态检查
├── installer/                      # Inno Setup 安装脚本
├── website/                        # 互动官网
└── docs/                           # 文档、资源与版本清单
```

## 参与贡献

提交改动前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。错误报告请附 Windows 版本、Melos 版本、媒体播放器与复现步骤。产品变更见 [更新日志](CHANGELOG.md)。

## 许可与致谢

Melos 由 Yourkaikai 维护，按 [GPL-3.0-or-later](COPYING) 分发。感谢以下开源项目及其贡献者，随附的第三方组件保留其原有署名和许可：

- AF Media Bar 由 AmorFate 发起，使用 [MIT License](LICENSE)。[上游仓库](https://github.com/Fervent-Tempo/AF-Media-Bar) · [上游贡献者](docs/contributors.json)
- 窗口、任务栏和封面等功能沿用了 FluentFlyout 的 GPL-3.0-or-later 代码。[FluentFlyout](https://github.com/unchihugo/FluentFlyout)
- 水纹及极光等材质使用了 Meer Bahadin 的 GradFlow，采用 MIT 许可。[GradFlow](https://github.com/meerbahadin/gradflow) · [GradFlow 许可声明](src/AFMediaBar/Resources/Shaders/GradFlow-LICENSE.txt)

## 赞助

Melos 的赞赏入口位于官网的「支持 Melos」。上游作者 AmorFate 的赞赏渠道见 [爱发电](https://ifdian.net/a/amorfate)。
