# Melos

<div align="center">

  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/icon_white.png">
    <img src="docs/assets/icon_dark.png" alt="Melos 唱片与唱片套标识" width="132" height="132">
  </picture>

  <h3>把桌面的空白，留给一直陪着你的歌。</h3>

  <p>
    开源免费的 Windows 10 / 11 原生任务栏音乐胶囊、独立桌面卡片与 3D 逐字歌词伴侣——无广告、无遥测、零 Explorer 注入。
  </p>

  <p>
    <a href="https://github.com/Yourkaikai/Melos/releases/latest"><img src="https://img.shields.io/github/v/release/Yourkaikai/Melos?style=flat-square&label=Release&color=111111" alt="Latest Release"></a>
    <img src="https://img.shields.io/badge/Windows-10%201809%2B%20%2F%2011%20x64-27272A?style=flat-square" alt="Windows 10 1809+ / 11 x64">
    <a href="COPYING"><img src="https://img.shields.io/github/license/Yourkaikai/Melos?style=flat-square&color=3F3F46" alt="License"></a>
    <a href="https://github.com/Yourkaikai/Melos/stargazers"><img src="https://img.shields.io/github/stars/Yourkaikai/Melos?style=flat-square&color=18181B" alt="Stars"></a>
    <a href="https://github.com/Yourkaikai/Melos/releases"><img src="https://img.shields.io/github/downloads/Yourkaikai/Melos/total?style=flat-square&label=Downloads&color=27272A" alt="Downloads"></a>
  </p>

  <p>
    <b>简体中文</b> · <a href="README.en-US.md">English</a>
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download"><b>互动官网下载</b></a> ·
    <a href="https://pan.quark.cn/s/2d22fe9c3d2a"><b>国内高速下载（夸克，免提取码）</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-Setup-V1.4.2.exe"><b>直下 V1.4.2 安装版</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/tag/V1.4.2">Releases</a> ·
    <a href="RELEASE_NOTES.md">发行说明</a> ·
    <a href="CHANGELOG.md">更新日志</a> ·
    <a href="https://github.com/Yourkaikai/Melos/issues">反馈与建议</a>
  </p>

  <img src="website/public/assets/site-share.jpg" alt="Melos Windows 任务栏音乐伴侣与专辑光场预览" width="880">

</div>

## 立即下载（不懂代码直接看这里）

| 下载渠道 | 推荐文件 | 说明 |
| --- | --- | --- |
| **中国大陆高速（推荐）** | [夸克网盘直达（免提取码）](https://pan.quark.cn/s/2d22fe9c3d2a) → 选 **`Melos-Setup-V1.4.2.exe`** | 无需代理，打开文件夹认准 `V1.4.2` 最新版 |
| **GitHub 官方直连** | [直接下载 `Melos-Setup-V1.4.2.exe`](https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-Setup-V1.4.2.exe)（119.3 MiB） | 双击即装，后续可在「设置 → 关于与更新」一键升级 |
| **绿色免安装版** | [下载 `Melos-V1.4.2-win-x64.zip`](https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip)（143.0 MiB） | 解压后双击 `AFMediaBar.exe`（保留同目录 `Assets`） |
| **互动官网** | [yourkaikai.github.io/Melos](https://yourkaikai.github.io/Melos/#download) | 在线体验播放器质感并获取下载 |

> [!CAUTION]
> **请勿点击本页右上角绿色的 `Code → Download ZIP`，也不要在 Releases 里下载 `Source code`**——那是开发者源代码压缩包，里面没有可直接运行的 `.exe` 安装程序。

> [!TIP]
> **已安装 V1.2 / V1.3 / V1.4 / V1.4.1 的用户**：无需重新下载，打开 Melos **「设置 → 关于与更新 → 检查更新」** 即可一键平滑升级至 **V1.4.2**（设置与登录态自动保留）。

---

## V1.3 实机形态一览

<div align="center">
  <img src="docs/assets/showcase_v13.jpg" alt="Melos V1.3 展开 3D 圆柱歌词播放器、无边框动态光影专注模式与独立桌面音乐卡片实机展示" width="880">
</div>

Windows 11 任务栏居中后，左侧常空出一截；双屏办公或游戏时，副屏也常闲置。Melos 以独立 WPF 进程原生呈现音乐与歌词，**零 Explorer 注入**：

- **任务栏常驻极简胶囊**：旋转黑胶封面、逐字擦亮歌词、实时镜像频谱与常驻播控键融为一体，自动适配 Win11 居中/靠左、Win10 及四边任务栏。
- **展开 3D 光学圆柱歌词卡片**：左键点胶囊即展开随专辑变色的完整播放器（支持**原色光场、水纹、极光**三种蓝噪防色带材质）与 3D 圆柱景深歌词滚筒。
- **独立桌面音乐卡片（V1.3 新增）**：不想挤占任务栏？一键切为自由悬浮桌面卡片，支持拖拽定位、锁位与多屏摆放。
- **悬停滚轮水波调音**：光标放在胶囊上滚轮即可伴随玻璃水光学涟漪调节当前播放器音量；按住 `Shift + 滚轮` 直接切歌。
- **无边框动态光影专注模式**：内置 **28 款实时着色器舞台**（长虹玻璃、北境极光、泻湖水纹等），秒开画廊、无白边融合窗口，多屏支持留在主屏或一键滑向副屏。
- **极致克制的资源占用**：空闲稳态任务管理器专用工作集约 **8.5 MB**、CPU 约 **0%**；**平时零 WebView2 进程**，仅打开专注模式时按需加载，最小化/息屏自动挂起，关闭立即回收。

## 核心功能一览

| 模块 | 能力亮点 |
| --- | --- |
| **常驻媒体控制** | 上一首 / 播放暂停 / 下一首、进度跳转、播放模式同步、来源切换与「恢复自动跟随」 |
| **实时逐字歌词** | 任务栏与完整面板均支持逐字擦亮，可自定义词源优先级、单曲时间偏移校准与双语译文/音译 |
| **四边与智能定位** | 居中 Win11 停靠左侧，左对齐 Win11 / Win10 及竖向任务栏稳靠托盘侧；支持固定宽度滑杆、自动避让图标、自由拖动与 48px 纯封面竖栏 |
| **多形态界面** | 任务栏胶囊、灵动岛、3D 光学圆柱展开面板与 **独立桌面音乐卡片** 随心切换，兼容透明任务栏 |
| **专注模式** | 无边框融合窗口 / 全屏同步歌词与播控、**28 款实时动态光影舞台**、多屏位置选择 |
| **独立音频控制** | 胶囊悬停滚轮调当前应用音量、应用音量合成器、音频输出设备一键切换与空间音效直达 |
| **多平台红心收藏** | 支持网易云音乐（桌面态 / 扫码登录）、QQ 音乐（扫码或 Cookie 登录）、Apple Music、酷狗、酷我、汽水与 Spotify |

## 3 步快速上手

1. **安装运行**：双击 **`Melos-Setup-V1.4.2.exe`**（默认按当前用户安装，**无需管理员权限**，已自包含 .NET 10 运行时）。
2. **开始听歌**：打开任意音乐软件播放歌曲，任务栏胶囊会自动亮起；未播歌时自动收起为一枚安静的黑胶待机图标。
3. **没识别到歌名？点一下待机图标**：点击任务栏小图标或右键托盘选 **「找不到歌名？」**，内置向导会自动检测正在运行的播放器并给出精确设置步骤，改完点 **「我开好了，重新连接」** 即刻生效。

<details>
<summary><b>遇到 Edge / Windows 蓝框 / Win11 智能应用控制拦截怎么放行？（含 SHA-256 校验）</b></summary>

Melos 为个人开源免费软件，代码公开可审计，正在推进开源代码签名审核。核对哈希一致后按对应弹窗放行即可：

- **Edge 提示「很少有人下载」**：鼠标移到下载项右侧 → 点 **`...` →「保留」→「显示详细信息」→「仍然保留」**。
- **Windows 蓝框「已保护你的电脑」（SmartScreen）**：点左下角 **「更多信息」→「仍要运行」**。
- **Win11 灰黑框「智能应用控制已阻止」**：先右键安装包 → **属性** → 底部勾选 **「解除锁定」** 后再试；若系统处于强制模式仍拦截，可前往 **「Windows 安全中心 → 应用和浏览器控制 → 智能应用控制设置」** 关闭后再装。

可在 [V1.4.2 Releases](https://github.com/Yourkaikai/Melos/releases/tag/V1.4.2) 或夸克网盘获取 `SHA256SUMS.txt` 并用 PowerShell 校验：

```powershell
Get-FileHash .\Melos-Setup-V1.4.2.exe -Algorithm SHA256
# GitHub Releases V1.4.2 预期值：5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1
```

</details>

<details>
<summary><b>系统要求与高频常见问题速查（FAQ）</b></summary>

- **系统要求**：Windows 11，或 Windows 10 1809（内部版本 17763）及以上，64 位（x64）。仅专注模式依赖 Microsoft Edge WebView2 Runtime（部分精简版 Win10 若缺失，可于 [微软官网](https://developer.microsoft.com/microsoft-edge/webview2/#download) 安装）。
- **网易云播放时，Melos 只有一个小图标？** 先播放并切一首歌，再点 Melos 任务栏待机图标，或在托盘右键选 **「找不到歌名？」**。排查面板会区分播放器正在播放但没报歌名、会话标题为空、以及被来源列表拦截等情况；改好后点 **「重新连接」**。
  - **已核对的网易云 Windows 版本：3.1.41 / 3.1.44。** 在网易云打开 **「设置 → 系统 → 开启SMTC」**（「关闭主面板」下方），不是「常规」或「快捷键」。
  - **网易云 3.0.0 找不到这个开关？** 已在 3.0.0.201446 核对「系统」分组，确实没有这一项。没有系统媒体信息时，Melos 只能在主窗口提供可识别的「歌名 - 歌手」时回退显示歌名；这个兜底不提供准确进度或拖动。仍只有图标就用 [网易云官方 Windows 下载页](https://music.163.com/#/download) 升到有此开关的版本；3.0.0 不承诺完整兼容。
  - **完整播放器与专注模式：** 有歌名后，点任务栏封面或歌名打开完整播放器，再从卡片打开「专注模式」。没歌名时点待机图标打开的是排查面板。
- **QQ / 酷狗不滚歌词、卡片右下角显示「暂无进度信息」？**：请把 Melos 升到 V1.4、播放器升到官方最新版；酷狗需使用 **20.1+ 标准桌面版**（非概念版、勿切迷你模式），且**勿以管理员身份单独运行音乐软件**。
- **任务栏胶囊太窄 / 被图标挤短 / 左右晃？**：在「设置 → 显示模式」把宽度设为 **「固定宽度」** 并用滑杆调宽；若空间局促可关闭「避开任务栏图标」，或切 **灵动岛 / 独立桌面音乐卡片**。
- **想看双语翻译 / 歌词校准能否保存？**：横向任务栏胶囊受高度限制为单行，双语翻译可切 **灵动岛或展开/独立桌面卡片**（在歌词页开启「双行歌词」）；展开面板的「歌词校准」按单曲自动保存。
- **安装后启动报 `Unknown Hard Error`？**：按 `Win+R` 输入 `%TEMP%` 回车，删除 `.net\AFMediaBar` 缓存文件夹并检查杀软隔离区；若系精简版 Win10 可补装微软官方 **VC++ 2015–2022（x64）运行库** 后重启。
- **是否支持 macOS / Linux？**：当前仅支持 Windows 10 1809+ / 11（64 位），跨平台暂未排期。

</details>

## 支持的音乐软件与开启速查

> 改完播放器设置后请**切一首新歌**，再点 Melos 内的 **「重新连接」**。请勿以「管理员身份」单独运行音乐软件，高权限进程会阻断普通权限下的音量与本地状态读取。

| 软件 | 连接方式 | 开启步骤与说明 | 歌名 | 切歌 | 进度 | 歌词 |
| --- | --- | --- | :---: | :---: | :---: | --- |
| **网易云音乐** | Windows SMTC（首选） / 标题兜底 | 3.1.41 / 3.1.44 可在「设置 → 系统」开启 SMTC；未传歌名时，只有可识别的主窗口曲目标题才会进入仅歌名模式。旧版 3.0.0 见上面的排查说明。 | ✅ | SMTC 时 ✅ | SMTC 时 ✅ | 在线逐字 |
| **QQ 音乐** | Windows SMTC | 「设置 → 常规设置 / 热键」开启「系统媒体控制（SMTC）」，切歌重连；支持扫码红心、四态循环与进度拖动。 | ✅ | ✅ | ✅ | QQ / 在线逐字 |
| **Apple Music（Windows）** | Windows SMTC | 商店版开箱即用；V1.3 已修复时钟延迟导致的歌词慢一拍与暂停失灵，并打通红心收藏与音量控制。 | ✅ | ✅ | ✅ | 在线逐字 |
| **酷狗音乐** | Windows SMTC + 桌面适配 | 需 Windows **20.1+ 标准桌面版**（非概念版/迷你模式），支持四键播控、红心与 5 态循环；进度条仅供查看。 | ✅ | ✅ | 仅供查看 | 酷狗 / 在线逐字 |
| **酷我音乐** | Windows SMTC + 桌面适配 | V1.3 完整适配，打通播放控制、播放模式与「我喜欢」红心收藏。 | ✅ | ✅ | ✅ | 酷我 / 在线逐字 |
| **汽水音乐** | Windows SMTC + 后台控制 | 桌面端开始播放即自动同步，补齐无 SMTC 后台播控与红心收藏，优先匹配汽水词源。 | ✅ | ✅ | ✅ | 汽水 / 在线逐字 |
| **波点音乐** | 桌面原生适配（免 SMTC） | V1.3 原生适配，正常/最小化/隐藏托盘全态无焦点播控与读歌（需保留波点默认媒体快捷键）；进度条仅供查看。 | ✅ | ✅ | 仅供查看 | QQ / 在线逐字 |
| **foobar2000** | 内置 SMTC + DUI 状态栏 / `foo_beefweb` | 零插件即支持播控与默认界面（DUI）只读进度和歌词滚动；装官方组件 `foo_beefweb`（`127.0.0.1:8880`）可解锁全界面与托盘态的精确进度、绝对拖动、循环/随机双向同步与内嵌封面。 | ✅ | ✅ | 零插件仅查看 / `foo_beefweb` ✅ | 在线匹配 |
| **Spotify** | Windows SMTC | 头像 →「设置 → 显示」开启「使用媒体键时显示桌面叠加层」。 | ✅ | ✅ | ✅ | 在线逐字 |
| **YouTube Music（PWA / 桌面端）** | Windows SMTC（一等音乐源） | 自动识别并清洗 `- YouTube` / `Official MV` / `- Topic` 后缀精准匹配歌词，支持红心与手动选源。 | ✅ | ✅ | ✅ | 在线逐字 |
| **洛雪音乐（LX Music）** | SMTC / 官方 OpenAPI | 安装版原生 SMTC；绿色版或同步原生歌词请在「设置 → 开放 API」开启本地服务（默认端口 `23330`）后重连。 | ✅ | ✅ | ✅ | 洛雪 / 在线逐字 |
| **AIMP** | 官方 Remote SDK 原生直连 | **无需插件**，直接播放本地音乐即可读取歌名、进度、拖动与切歌（适配官方 5.40 SDK）。 | ✅ | ✅ | ✅ | 在线匹配 |
| **Chrome / Edge / Firefox / Brave / Arc** | Windows SMTC | 无桌面播放器时自动接管；桌面暂停时点面板 **「跟随浏览器」** 可一键切换。如不报歌名请检查 `chrome://flags/#hardware-media-key-handling`。 | ✅ | ✅ | ✅ | 在线逐字（自动去噪） |
| **AnyListen / MusicBee / 椒盐 / PotPlayer / VLC** | Windows SMTC / 插件 SMTC | 保持播放器 SMTC / 媒体键集成开启（MusicBee 需装 `mb_MediaControl` 插件），自动清理文件名后缀匹配歌词。 | ✅ | ✅ | ✅ | 在线匹配 |

卸载安装版请前往 Windows「已安装的应用」选择 Melos；便携版退出后删除目录即可。设置与缓存保存在 `%LOCALAPPDATA%\AFMediaBar`。在软件内打开 **「设置 → 关于与更新 → 检查更新」** 即可自动检查并无缝升级；老版本也可直接运行新版 `Setup` 覆盖安装，个人配置与登录态会自动保留。遇到问题或有好点子，欢迎提交 [GitHub Issues](https://github.com/Yourkaikai/Melos/issues)。

## 工作方式

```mermaid
flowchart LR
    A[媒体应用] -->|GSMTC 会话 / 官方本地接口| B[Melos]
    C[Windows Core Audio] -->|设备、音量、回环采样| B
    D[Windows 任务栏] -->|四边位置与自动隐藏状态| B
    B --> E[独立 WPF 任务栏子窗口 / 桌面卡片]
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

Melos 的赞赏入口位于官网的「支持 Melos」或软件设置页左侧「请喝奶茶」。上游作者 AmorFate 的赞赏渠道见 [爱发电](https://ifdian.net/a/amorfate)。
