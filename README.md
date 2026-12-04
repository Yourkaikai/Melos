# Melos

<div align="center">

  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/AFMediaBar/Assets/icon_white.png">
    <img src="src/AFMediaBar/Assets/icon_dark.png" alt="Melos 唱片与唱片套标识" width="160" height="160">
  </picture>

  <p>在 Windows 任务栏看实时歌词、切歌、调音量，也能切换音频设备和查看系统指标。</p>

  <p>
    简体中文 · <a href="README.en-US.md">English</a>
    <br>
    <a href="https://yourkaikai.github.io/Melos/#download">安装 V1.00</a> · <a href="RELEASE_NOTES.md">发行说明</a> · <a href="CHANGELOG.md">更新日志</a>
  </p>

</div>

## 简介

Melos 是一款 Windows 任务栏音乐伴侣。它读取 Windows 全局系统媒体传输控制（GSMTC）会话，把封面、标题、作者、进度与实时歌词放进任务栏。悬停即可调出播放控制，也可打开完整播放器，或把专注模式放到另一台显示器。

程序以独立进程运行，将 WPF 媒体栏挂载为任务栏子窗口。网易云音乐、QQ 音乐、Spotify 和浏览器等应用需要向 Windows 发布媒体会话，部分播放器要先启用「系统媒体控制」或「媒体键」。播放暂停、切歌、进度和随机／循环取决于播放器提供的控制能力。

## 功能

| 类别 | 功能 |
| --- | --- |
| 媒体控制 | 上一首、播放／暂停、下一首、进度跳转和来源切换 |
| 实时歌词 | 任务栏与完整播放器支持逐字歌词，可设置来源、单曲时间偏移和译文显示 |
| 任务栏适配 | 自动避让图标与系统区域，空间缩小时逐步收起内容，支持将胶囊放在指定显示器的任务栏 |
| 完整播放器 | 唱片动效、封面配色、水纹、极光和长虹玻璃材质 |
| 专注模式 | 在独立窗口查看同步歌词和播放控制，可放到另一台显示器 |
| 音频输出 | 调节音量、查看应用音量、切换默认输出设备和访问空间音效设置 |
| 状态显示 | 快速启动、频谱、性能监测和切歌通知 |
| 播放器「我喜欢」 | QQ 音乐和网易云音乐支持曲库收藏。Spotify 的专用控制和收藏需要可用的 Spotify 授权配置 |

酷狗音乐 Windows 20.1 支持播放、暂停、切歌、显示进度，以及顺序播放、列表循环、随机播放、单曲循环和单曲播放。酷狗在 Melos 中的进度条仅供查看。

## 工作方式

```mermaid
flowchart LR
    A[媒体应用] -->|GSMTC 会话| B[Melos]
    C[Windows Core Audio] -->|设备、音量、回环采样| B
    D[Windows 任务栏] -->|位置与自动隐藏状态| B
    B --> E[WPF 任务栏子窗口]
```

Melos 通过 Windows 的公开接口读取播放状态和音频信息，任务栏界面由独立的 WPF 进程绘制。

## 安装

- 系统要求为 Windows 11，或 Windows 10 1809（内部版本 17763）及以上，x64。Microsoft 对 .NET 10 的 Windows 10 支持限于仍在生命周期内的 LTSC 和企业版。两种包均自带 .NET 10 运行时。[Microsoft .NET 支持范围](https://learn.microsoft.com/zh-cn/dotnet/core/install/windows#supported-versions)
- 专注模式使用 Microsoft Edge WebView2 Runtime。如系统缺少该组件，可到微软官网下载。[WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/#download)

从 [Melos 下载页](https://yourkaikai.github.io/Melos/#download)获取 V1.00 对应的文件，可用同页的 `SHA256SUMS.txt` 校验。

1. **安装版**运行 `Melos-Setup-V1.00.exe`，选择安装位置和安装范围。安装程序会创建开始菜单项，桌面快捷方式可选。
2. **便携版**解压 `Melos-V1.00-win-x64.zip`，运行 `AFMediaBar.exe`，并保留同目录下的 `Assets` 文件夹。
3. **源码**见同一下载页的 `Melos-V1.00-source.zip`。

卸载安装版可打开 Windows「已安装的应用」并选择 Melos。便携版退出后删除解压目录即可。设置和缓存位于 `%LOCALAPPDATA%\AFMediaBar`。可在设置中检查更新。

## 隐私与安全

- 媒体信息、系统指标与音量控制在本机处理。程序无广告、遥测和联网分析。
- 启用在线歌词来源后，程序会使用曲名、歌手、专辑或时长搜索匹配的歌词。可在设置中调整或关闭这些来源。
- 播放器的收藏和专用控制取决于播放器提供的接口和账号授权。网易云音乐沿用桌面客户端登录状态，QQ 音乐需使用与桌面客户端一致的账号。
- 程序以当前用户权限运行，使用 Windows 的公开接口。安全问题请按 [SECURITY.md](SECURITY.md) 私下报告。

## 从源码构建

需要 Windows、[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) 和 PowerShell。打开源码根目录运行以下命令。

```powershell
dotnet restore .\src\AFMediaBar.slnx
dotnet build .\src\AFMediaBar.slnx -c Release --no-restore
dotnet test .\src\AFMediaBar.slnx -c Release --no-build
dotnet run --project .\src\AFMediaBar\AFMediaBar.csproj
```

要生成自包含程序及其资源，可运行以下命令。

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

提交改动前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)。错误报告请附 Windows 版本、Melos 版本、媒体播放器与完整复现步骤。产品变更见 [更新日志](CHANGELOG.md)。

## 许可与致谢

Melos 由 Yourkaikai 维护，按 [GPL-3.0-or-later](COPYING) 分发。感谢以下开源项目及其贡献者。随附的第三方组件保留其原有署名和许可。

- AF Media Bar 由 AmorFate 发起，使用 [MIT License](LICENSE)。[上游仓库](https://github.com/Fervent-Tempo/AF-Media-Bar) · [上游贡献者](docs/contributors.json)
- 窗口、任务栏和封面等功能沿用了 FluentFlyout 的 GPL-3.0-or-later 代码。[FluentFlyout](https://github.com/unchihugo/FluentFlyout)
- 水纹及极光等材质使用了 Meer Bahadin 的 GradFlow，采用 MIT 许可。[GradFlow](https://github.com/meerbahadin/gradflow) · [GradFlow 许可声明](src/AFMediaBar/Resources/Shaders/GradFlow-LICENSE.txt)

## 赞助

Melos 的赞赏入口位于网站的「支持 Melos」。上游作者 AmorFate 的赞赏渠道见 [爱发电](https://ifdian.net/a/amorfate)。
