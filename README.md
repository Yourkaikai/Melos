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
    <a href="COPYING"><img src="https://img.shields.io/badge/license-GPL--3.0--or--later-3F3F46?style=flat-square" alt="GPL-3.0-or-later"></a>
    <a href="https://github.com/Yourkaikai/Melos/stargazers"><img src="https://img.shields.io/github/stars/Yourkaikai/Melos?style=flat-square&color=18181B" alt="Stars"></a>
    <a href="https://github.com/Yourkaikai/Melos/releases"><img src="https://img.shields.io/github/downloads/Yourkaikai/Melos/total?style=flat-square&label=Downloads&color=27272A" alt="Downloads"></a>
  </p>

  <p>
    <b>简体中文</b> · <a href="README.en-US.md">English</a>
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download"><b>互动官网下载</b></a> ·
    <a href="https://cnb.cool/Yourkaikai/Melos/-/releases/download/V2.0.32/Melos-Setup-V2.0.32.exe"><b>国内直连安装版</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/download/V2.0.32/Melos-Setup-V2.0.32.exe"><b>直下 V2.0.32 安装版</b></a> ·
    <a href="https://github.com/Yourkaikai/Melos/releases/tag/V2.0.32">Releases</a> ·
    <a href="RELEASE_NOTES.md">发行说明</a> ·
    <a href="CHANGELOG.md">更新日志</a> ·
    <a href="https://github.com/Yourkaikai/Melos/issues">反馈与建议</a>
  </p>

  <img src="website/public/assets/site-share.jpg" alt="Melos Windows 任务栏音乐伴侣与专辑光场预览" width="880">

</div>

## 下载 Melos V2.0.32

| 下载渠道 | 推荐文件 | 说明 |
| --- | --- | --- |
| **国内直连（CNB）** | [安装版](https://cnb.cool/Yourkaikai/Melos/-/releases/download/V2.0.32/Melos-Setup-V2.0.32.exe) · [便携版](https://cnb.cool/Yourkaikai/Melos/-/releases/download/V2.0.32/Melos-V2.0.32-win-x64.zip) | 无需登录。与 GitHub 同版文件的 SHA-256 一致 |
| **中国大陆镜像** | [夸克网盘（免提取码）](https://pan.quark.cn/s/2d22fe9c3d2a) | 请核对文件名。若未看到 `Melos-Setup-V2.0.32.exe`，请使用上方国内直连 |
| **GitHub 官方直连** | [直接下载 `Melos-Setup-V2.0.32.exe`](https://github.com/Yourkaikai/Melos/releases/download/V2.0.32/Melos-Setup-V2.0.32.exe)（123.4 MiB） | 双击即装，后续可在「设置 → 关于与更新」一键升级 |
| **免安装版** | [下载 `Melos-V2.0.32-win-x64.zip`](https://github.com/Yourkaikai/Melos/releases/download/V2.0.32/Melos-V2.0.32-win-x64.zip)（146.7 MiB） | 完整解压后运行 `AFMediaBar.exe`。默认与同一 Windows 用户的安装版共用设置 |
| **互动官网** | [yourkaikai.github.io/Melos](https://yourkaikai.github.io/Melos/#download) | 在线体验播放器质感并获取下载 |

> [!CAUTION]
> **请勿点击本页右上角绿色的 `Code → Download ZIP`，也不要在 Releases 里下载 `Source code`**——那是开发者源代码压缩包，里面没有可直接运行的 `.exe` 安装程序。

> [!IMPORTANT]
> **试用免安装版前**　安装版与免安装版默认共用设置。安装版正在运行时，打开另一份会唤起已有窗口。要切换版本，请先从托盘退出。开机自动启动仍使用原来登记的程序，需在新版本中手动开启才会更改。

> [!TIP]
> **已安装 Melos？** 打开「设置 → 关于与更新 → 检查更新」。也可以在 [GitHub 发布页](https://github.com/Yourkaikai/Melos/releases/latest) 查看最新版本。

---

## V1.3 实机形态一览

<div align="center">
  <img src="docs/assets/showcase_v13.jpg" alt="Melos V1.3 展开 3D 圆柱歌词播放器、无边框动态光影专注模式与独立桌面音乐卡片实机展示" width="880">
</div>

Windows 11 任务栏居中后，左侧常空出一截；双屏办公或游戏时，副屏也常闲置。Melos 以独立 WPF 进程原生呈现音乐与歌词，**零 Explorer 注入**：

- **任务栏常驻极简胶囊**：旋转黑胶封面、逐字擦亮歌词、实时镜像频谱与常驻播控键融为一体，自动适配 Win11 居中/靠左、Win10 及四边任务栏。
- **展开 3D 光学圆柱歌词卡片**：左键点胶囊即展开随专辑变色的完整播放器（支持**原色光场、水纹、极光**三种蓝噪防色带材质）与 3D 圆柱景深歌词滚筒。
- **独立桌面音乐卡片（V1.3 新增）** 可拖到其他显示器，并记住上次的位置。图钉控制卡片是否始终置顶。
- **悬停滚轮水波调音**：光标放在胶囊上滚轮即可伴随玻璃水光学涟漪调节当前播放器音量；按住 `Shift + 滚轮` 直接切歌。
- **无边框动态光影专注模式**：内置 **29 款实时光影背景**（冰蓝云烟、长虹玻璃、北境极光、泻湖水纹等），秒开画廊、无白边融合窗口，多屏支持留在主屏或一键滑向副屏。
- **极致克制的资源占用**：空闲稳态任务管理器专用工作集约 **8.5 MB**、CPU 约 **0%**；**平时零 WebView2 进程**，仅打开专注模式时按需加载，最小化/息屏自动挂起，关闭立即回收。

## 核心功能一览

| 模块 | 能力亮点 |
| --- | --- |
| **常驻媒体控制** | 上一首 / 播放暂停 / 下一首、进度跳转、播放模式同步、来源切换与「恢复自动跟随」 |
| **实时逐字歌词** | 任务栏与完整面板均支持逐字擦亮，可自定义词源优先级、单曲时间偏移校准与双语译文/音译 |
| **四边与智能定位** | 居中 Win11 停靠左侧，左对齐 Win11 / Win10 及竖向任务栏稳靠托盘侧；支持固定宽度滑杆、自动避让图标、自由拖动与 48px 纯封面竖栏 |
| **多形态界面** | 任务栏胶囊、3D 光学圆柱展开面板和 **独立桌面音乐卡片**，兼容透明任务栏 |
| **专注模式** | 无边框融合窗口 / 全屏同步歌词与播控、**29 款实时光影背景**、多屏位置选择 |
| **游戏模式** | 右键胶囊或托盘图标开启。在「胶囊与卡片 → 全屏胶囊」里可选「暂停也显示」或「切歌提示 4 秒」。选单行歌词或完整胶囊，开启「允许鼠标操作」后，可点击暂停、切歌，或把鼠标放在胶囊上滚动，每格调节 2% 音乐音量。 |
| **独立音频控制** | 胶囊悬停滚轮调当前应用音量、应用音量合成器、音频输出设备一键切换与空间音效直达 |
| **多平台红心收藏** | 支持网易云音乐、QQ 音乐、Apple Music、酷狗、酷我、汽水等播放器。Spotify 桌面端需授权并绑定本机，详见下表。 |

## 3 步快速上手

1. **安装运行**：双击 **`Melos-Setup-V2.0.32.exe`**。Melos 自带 .NET 10，默认只为当前用户安装，无需管理员权限。为所有用户安装需要管理员权限。若需补装 Visual C++ 组件，微软安装程序也可能单独请求管理员权限。
2. **播放一首歌**。在下方支持列表中的播放器里开始播放。普通网页不会自动接管胶囊。
3. **没看到歌名？** 右键单击系统托盘里的 Melos 图标，打开「切换媒体源」。如果看到播放器旁的排查提示，点它查看对应步骤。否则选「找不到歌名？查看连接指引」。按提示调整播放器后，点「我开好了，重新连接」。

**使用本地歌词**　在「设置 → 歌词 → 歌词来源」选择文件夹。推荐用「歌手 - 歌名.lrc」命名。如果歌词保存在音频文件里，打开「优先使用音频内嵌歌词」。Melos 会先读所选目录中同名音频的歌词，找不到时再查找 LRC。若之前手动指定过歌词，在「当前歌曲 → 更换歌词」中点「恢复自动」。

**换盘安装**　安装版默认在原目录更新。从 V2.0.23 开始，更新下载完成后可点「更改安装位置」。旧版用户可以手动运行新安装包。选择新目录后，按向导提示在 Windows 应用列表中卸载原版，再回到向导继续。个人设置和缓存仍在用户目录。

<details>
<summary><b>下载后怎样核对安装包？</b></summary>

GitHub 上的 **V2.0.32 安装包没有数字签名**。在下载文件夹中打开 PowerShell，运行下面的命令。结果应与 [V2.0.32 发布页](https://github.com/Yourkaikai/Melos/releases/tag/V2.0.32) 中 `SHA256SUMS.txt` 对应文件的值一致。

```powershell
Get-FileHash .\Melos-Setup-V2.0.32.exe -Algorithm SHA256
# 87573e38a4c32f053da0da12d27be34ad899dad8a35fb87a4187ef7c430dbda2
```

校验值只用于检查文件内容是否一致。如果结果不符或 Windows 阻止运行，请停止安装，保留系统防护，向项目反馈文件名和提示内容。

</details>

<details>
<summary><b>系统要求与高频常见问题速查（FAQ）</b></summary>

- **系统要求**：Windows 11，或 Windows 10 1809（内部版本 17763）及以上，64 位（x64）。仅专注模式依赖 Microsoft Edge WebView2 Runtime（部分精简版 Win10 若缺失，可于 [微软官网](https://developer.microsoft.com/microsoft-edge/webview2/#download) 安装）。
- **离线安装或升级**：手动运行安装向导时，会尝试联网补装缺少的 Microsoft Visual C++（x64）或 WebView2 组件。下载失败仍会继续安装 Melos。静默升级不会下载或安装这两项。若 Melos 无法启动，可联网后重新运行安装向导。
- **一启动就退出，托盘里也找不到 Melos？** 在 Windows 设置里搜索「检查更新」，安装可用的系统更新，重启电脑后再试。请保持系统防护开启。程序退出过早时可能来不及写日志，反馈时可以提供 Windows 版本、Melos 版本和启动时间。
- **网易云连不上 / 切歌或拖进度弹窗？**：网易云 3.x 进「设置 → 系统」往下滚勾选 **「开启 SMTC」** 后切一首歌；V1.4 已完整适配网易云 3.1.44 多歌手 SMTC 与后台静默拖进度，不再弹出主窗口。
- **QQ 音乐或酷狗歌词不动？** 请更新 Melos 和音乐客户端。酷狗请使用标准桌面版 20.1 或更新版本。建议两边都以普通权限运行。
- **胶囊点不动？** 在设置里搜索「点不动」，选择「检查遮挡」。如果提示有其他窗口遮挡，请先收起对应的浮窗。
- **胶囊太窄或宽度变化频繁？** 在「设置 → 胶囊与卡片」选择「固定宽度」，再拖动滑杆。任务栏空间不足时也可使用独立桌面音乐卡片。
- **怎样看双语歌词？校准能保存吗？** 在「设置 → 歌词」将「歌词语言显示」设为「双语」，再打开「双行歌词」。歌词有译文时，胶囊会优先在第二行显示译文。专注模式的译文单独设置。歌词校准按单曲自动保存。
- **安装后启动报 `Unknown Hard Error`？**：按 `Win+R` 输入 `%TEMP%` 回车，删除 `.net\AFMediaBar` 缓存文件夹并检查杀软隔离区；若系精简版 Win10 可补装微软官方 **VC++ 2015–2022（x64）运行库** 后重启。
- **是否支持 macOS / Linux？**：当前仅支持 Windows 10 1809+ / 11（64 位），跨平台暂未排期。

</details>

## 支持的音乐软件与开启速查

从 V2.0 起，可在「设置 → 媒体与通知」开启「允许浏览器网页与其他播放器」，再从「切换媒体源」手动选择浏览器。开关默认关闭。普通网页不会自动接管胶囊。

> 改完播放器设置后请**切一首新歌**，再点 Melos 内的 **「重新连接」**。请勿以「管理员身份」单独运行音乐软件，高权限进程会阻断普通权限下的音量与本地状态读取。

| 软件 | 连接方式 | 开启步骤与说明 | 歌名 | 切歌 | 进度 | 歌词 |
| --- | --- | --- | :---: | :---: | :---: | --- |
| **网易云音乐** | Windows SMTC（首选） / 标题兜底 | 3.x 新版打开「设置 → 系统」勾选 **「开启 SMTC」**，切一首歌连上（支持红心与静默后台切歌不弹窗）；未开 SMTC 时自动进入仅识别歌名兜底模式。 | ✅ | SMTC 时 ✅ | SMTC 时 ✅ | 在线逐字 |
| **QQ 音乐** | Windows SMTC | 「设置 → 常规设置 → 通知」开启「显示系统媒体传输控件（SMTC）」，切歌重连；支持扫码红心、四态循环与进度拖动。 | ✅ | ✅ | ✅ | QQ / 在线逐字 |
| **Apple Music（Windows）** | Windows SMTC | 商店版开箱即用；V1.3 已修复时钟延迟导致的歌词慢一拍与暂停失灵，并打通红心收藏与音量控制。 | ✅ | ✅ | ✅ | 在线逐字 |
| **iTunes（Windows 经典桌面版，试用）** | Windows 媒体会话或 iTunes 桌面接口 | 在 iTunes 里播放一首歌。如果只显示播客和有声书，请改用 Apple Music。循环与随机播放取决于当前列表。 | ✅ | ✅ | 有进度的可跳转曲目 | 在线匹配 |
| **酷狗音乐** | Windows SMTC + 桌面适配 | 使用酷狗 **20.1+ 标准桌面版**，退出迷你模式。支持切歌、红心与 5 种播放模式。 | ✅ | ✅ | SMTC 支持跳转或能识别进度滑块时可拖动 | 酷狗 / 在线逐字 |
| **酷我音乐** | Windows SMTC + 桌面适配 | 使用红心时请让酷我窗口保持可见，勿最小化。桌面适配不提供播放模式切换。 | ✅ | ✅ | 客户端提供可调进度时可拖动 | 在线匹配 |
| **汽水音乐** | Windows SMTC + 后台控制 | 无 SMTC 时仍可后台切歌，能读取播放状态时也可播放和暂停。 | ✅ | ✅ | 需 SMTC 支持跳转 | 汽水 / 在线逐字 |
| **波点音乐** | 桌面原生适配（免 SMTC） | V1.3 原生适配，正常/最小化/隐藏托盘全态无焦点播控与读歌（需保留波点默认媒体快捷键）；进度条仅供查看。 | ✅ | ✅ | 仅供查看 | QQ / 在线逐字 |
| **foobar2000** | 内置 SMTC + DUI 状态栏 / `foo_beefweb` | 零插件即支持播控与默认界面（DUI）只读进度和歌词滚动；装官方组件 `foo_beefweb`（`127.0.0.1:8880`）可解锁全界面与托盘态的精确进度、绝对拖动、循环/随机双向同步与内嵌封面。 | ✅ | ✅ | 零插件仅查看 / `foo_beefweb` ✅ | 在线匹配 |
| **Spotify** | Windows SMTC | 若有「使用媒体键时显示桌面叠加层」，请在「设置 → 显示」中开启。红心仅限桌面端，需在 Melos「媒体与通知 → Spotify Connect」授权 Premium 账号并「绑定本机」。 | ✅ | ✅ | ✅ | 在线逐字 |
| **YouTube Music（PWA / 桌面端）** | Windows SMTC（一等音乐源） | 自动识别并清洗 `- YouTube` / `Official MV` / `- Topic` 后缀精准匹配歌词，支持红心与手动选源。 | ✅ | ✅ | ✅ | 在线逐字 |
| **洛雪音乐（LX Music）** | SMTC / 官方 OpenAPI | 安装版原生 SMTC；绿色版或同步原生歌词请在「设置 → 开放 API」开启本地服务（默认端口 `23330`）后重连。 | ✅ | ✅ | ✅ | 洛雪 / 在线逐字 |
| **MyPlayerGO** | Windows 媒体会话 | 选择播放音乐。只有视频或没有可用曲目信息时不会自动匹配歌词。 | 视会话而定 | 视会话而定 | 视会话而定 | 在线匹配 |
| **AIMP** | 官方 Remote SDK 原生直连 | **无需插件**，直接播放本地音乐即可读取歌名、进度、拖动与切歌（适配官方 5.40 SDK）。 | ✅ | ✅ | ✅ | 在线匹配 |
| **AnyListen / MusicBee / 椒盐** | Windows SMTC / 插件 SMTC | 保持播放器 SMTC / 媒体键集成开启（MusicBee 需装 `mb_MediaControl` 插件），自动清理文件名后缀匹配歌词。 | ✅ | ✅ | ✅ | 在线匹配 |

安装版可在 Windows「已安装的应用」中卸载。免安装版退出后可删除解压目录，更新时请另行解压新版，或通过安装向导安装。两种版本默认共用 `%LOCALAPPDATA%\AFMediaBar` 中的设置与缓存。遇到问题请提交 [GitHub Issues](https://github.com/Yourkaikai/Melos/issues)。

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

- 打开「设置 → 感谢名单」时，Melos 会从官网或 GitHub 读取[公开代号](docs/SUPPORTERS.md)。搜索和填写在本机完成。想留名或补登时，请自行将生成的申请私信给作者。
- 手动安装时，缺少微软组件的电脑可取消勾选联网补装。向导只会启动下载完成、签名可信且发布者为 Microsoft Corporation 的组件。跳过后部分功能可能暂不可用，联网后可重新运行安装包。
- 「设置 → 歌词 → 更换歌词」只查询已开启的来源，使用和日常匹配相同的歌曲信息。选择后，本机最多保存 64 条曲目标识摘要、来源和条目编号，不保存歌词正文。没有固定编号的选择只对本次播放生效。点击「恢复自动」可清除当前曲目的选择。

- 选择「国内直连」时，浏览器直接向 CNB 及其分发网络请求文件。对方会收到 IP 地址和文件路径。网站无法读取浏览器保存的文件，可按「下载后怎样核对安装包？」中的步骤自行核对。
- 选择「多线下载」或「快速下载」时，浏览器会联系第三方加速站点（`v4.gh-proxy.org`、`cdn.gh-proxy.org`、`gh-proxy.com`）。站点会收到 IP 地址、公开的 GitHub 链接和请求的文件区间。请求不携带登录凭据或来源页。保存前会核对完整文件的 SHA-256。暂停或中断后可在同一页面继续，刷新、关闭或取消会丢弃未完成的分片。
- Melos 在本机读取播放状态和调节音量，无广告、无遥测。
- 点击「下载更新」后，如果本机没有可复用的安装包，Melos 会同时试读最多四条下载线路，可能包括第三方加速站点。站点会收到 IP 地址和公开安装包地址。每条线路最多试读 512 KiB，选中后继续下载。更新清单只从官方来源获取，安装前会核对完整文件的 SHA-256。
- 自动检查更新和在线歌词来源默认开启，均可在设置中关闭。检查更新先访问 GitHub，三个地址均无法提供有效清单时，才从 Melos 的 CNB 仓库读取备用清单。请求会向对应服务提供 IP 地址、文件路径和 Melos 版本号，不含播放记录。在线取词可能向服务商发送曲名、歌手、专辑、时长或歌曲标识。只隐藏胶囊歌词仍可能在线取词，若要停用自动取词，请关闭全部在线歌词来源。
- 封面缺失或清晰度不足时，Melos 可能自动向 QQ 音乐或网易云音乐查询封面。这项查询独立于歌词来源，暂无单独开关。
- 收藏功能取决于播放器和账号授权。网易云音乐可沿用桌面客户端状态，也可扫码登录。QQ 音乐可扫码或用 Cookie 登录对应账号。使用 Spotify Connect 时，若未预置 Client ID，需先创建 Spotify Web API 应用、登记设置页所示的回调地址并填写 Client ID，再在浏览器中完成 OAuth 授权。登录和同步操作会与相应服务通信。
- 程序以当前用户权限运行。安全问题请按 [SECURITY.md](SECURITY.md) 私下报告。

### Code signing policy（代码签名声明）

V2.0.32 的 Windows 安装包未签名。签名服务与证书计划见 [SignPath.io](https://signpath.io/) 和 [SignPath Foundation](https://signpath.org/)。

- **Team roles / 维护者角色**：
  - **Authors**: [Yourkaikai](https://github.com/Yourkaikai)
  - **Reviewers**: [Yourkaikai](https://github.com/Yourkaikai)
  - **Approvers**: [Yourkaikai](https://github.com/Yourkaikai)
- **Privacy policy / 隐私声明** — By default, Melos checks for updates and may request lyrics and cover art online. Account sign-in and syncing contact the relevant music service. 具体设置见上方「隐私与安全」。

## 从源码构建

可下载 [V2.0.32 源码包](https://github.com/Yourkaikai/Melos/releases/download/V2.0.32/Melos-V2.0.32-source.zip) 构建和测试桌面应用。要同时开发官网，请使用 [完整仓库](https://github.com/Yourkaikai/Melos/archive/refs/tags/V2.0.32.zip)。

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

Melos 由 Yourkaikai 维护，按 [GPL-3.0-or-later](COPYING) 分发。第三方代码保留原有署名和许可。

- [随附代码的 MIT 许可与版权声明](LICENSE)
- 窗口、任务栏和封面等功能沿用了 FluentFlyout 的 GPL-3.0-or-later 代码。[FluentFlyout](https://github.com/unchihugo/FluentFlyout)
- 水纹及极光等材质使用了 Meer Bahadin 的 GradFlow，采用 MIT 许可。[GradFlow](https://github.com/meerbahadin/gradflow) · [GradFlow 许可声明](src/AFMediaBar/Resources/Shaders/GradFlow-LICENSE.txt)

## 赞助

Melos 的赞赏入口位于官网的「支持 Melos」或软件设置页左侧「请喝奶茶」。
