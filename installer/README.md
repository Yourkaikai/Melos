# Melos 安装包

在仓库根目录运行以下命令，构建 Windows x64 自包含应用和 Inno Setup 安装包。

```powershell
.\installer\build-installer.ps1 -PublishDir artifacts\publish-V1.1.1 -OutputDir artifacts\V1.1.1
```

构建需要 .NET 10 SDK 和 Inno Setup 6.3 或更高版本。可用 `-IsccPath` 指定 `ISCC.exe`。CI 可用 `-EnsureIscc` 在缺少编译器时通过 Chocolatey 安装。简体中文向导文件随源码分发。

复用现有发布目录时使用 `-SkipPublish`。使用 `-NoRestore` 前需用同一 RID 还原依赖。脚本核对 `AFMediaBar.exe` 及安装器的数字文件版本和产品版本，并检查 `Assets\Focus` 和许可文件。`-Version` 可选，用来断言项目的数字版本。

- 安装包为 `Melos-Setup-V1.1.1.exe`，输出目录同时生成 `installer-sha256.txt`。
- 便携包为 `Melos-V1.1.1-win-x64.zip`。将发布目录的顶层条目压入 ZIP，保留 `AFMediaBar.exe`、`Assets`、`COPYING`、`LICENSE`、`THIRD-PARTY-NOTICES-GradFlow.txt` 和 `Licenses`。解压后运行 `AFMediaBar.exe`。
- 源码包为 `Melos-V1.1.1-source.zip`。从仓库根目录运行 `.\installer\build-source.ps1 -OutputFile artifacts\V1.1.1\Melos-V1.1.1-source.zip`。
- Release 工作流使用与项目一致的版本标签，在 Melos 仓库中生成以上产物及 `SHA256SUMS.txt`。

## 安装行为

- 默认给当前用户安装到 `%LOCALAPPDATA%\Programs\AFMediaBar`。向导可选择所有用户安装或其他位置。
- 安装器沿用已有应用标识及安装目录。开始菜单创建 Melos 快捷方式，桌面快捷方式为可选项。升级时清理对应的旧名称快捷方式。
- 手动覆盖安装时，如果目标目录的 Melos 仍在运行，向导会列出占用程序。选择“自动关闭应用程序”并继续，可一次关闭该目录运行的多个旧版实例。此时取消会保留正在运行的实例。若自动关闭失败，可在通知区域右键单击仍在运行的 Melos 图标，选择“退出”，再回到向导重试。
- 支持简体中文和英语向导，许可页面使用 `COPYING`。上游许可证和第三方许可随应用安装。
- 卸载保留 `%LOCALAPPDATA%\AFMediaBar` 中的设置和更新记录。

## 更新入口

打标签前在 `installer/update-release.json` 填写与项目一致的数字版本、标题和更新亮点。在安装包公开前，客户端继续读取上一版已发布清单。

Release 工作流处理新构建和已有的公开稳定 Release。它从 GitHub 读取该标签下 Setup 的直链、长度和 SHA-256，下载公开直链并重新校验，再从安装器的 Windows 版本资源核对产品名、文件版本和显示版本。由工作流构建的安装包还会与上传前记录的长度和哈希核对。校验通过后，工作流只更新 `main:docs/latest.json` 与 `gh-pages:latest.json`。两份文件用同一次 Git 推送提交，较旧的标签重跑时会跳过已发布的新版本。发布官网时保留 `gh-pages` 上的 `latest.json`。

手工发布时，先确认 GitHub Release 已公开，随后在 Windows 上用 PowerShell 7 从对应版本的源码目录运行：

```powershell
.\installer\publish-update-manifest.ps1 -Tag V1.1.1 -LocalInstaller artifacts\V1.1.1\Melos-Setup-V1.1.1.exe -OutputFile artifacts\V1.1.1\latest.verified.json
.\installer\publish-update-manifest.ps1 -Tag V1.1.1 -LocalInstaller artifacts\V1.1.1\Melos-Setup-V1.1.1.exe -Publish
```

第一条命令校验并输出可用于本地验收的清单。第二条命令使用有写权限的 Git 和 GitHub CLI 登录身份同步两份更新清单，并检查公开 Pages 已提供该版本。本机没有用于上传的安装包时，可省略 `-LocalInstaller`，脚本仍会比较公开直链的下载字节与 GitHub 记录。

Release 工作流默认使用 `GITHUB_TOKEN`。若仓库的分支部署没有接受 Pages 构建请求，可在仓库配置 `MELOS_PUBLISH_TOKEN`，使用仅授权给 Melos 的细粒度令牌，赋予 Contents 和 Pages 的写权限，然后重跑工作流。已登录的维护者也可以在本机重跑带 `-Publish` 的命令完成 Pages 发布。

使用 `AFMEDIABAR_UPDATE_MANIFEST_URL` 可向客户端提供本地清单路径或清单地址以供验收。Melos 的待装记录存放在 `%LOCALAPPDATA%\AFMediaBar\updates\melos`。

在已安装版中点击“立即重启并安装”会使用现有安装范围与目录。以下为当前用户安装的调用示例。

```text
Melos-Setup-V1.1.1.exe /SILENT /NORESTART /CLOSEAPPLICATIONS /AUTORELAUNCH=1 /CURRENTUSER /DIR="<现有安装目录>" /WAITFORPID=<Melos 进程号> /LOG="<日志路径>"
```

全用户安装使用 `/ALLUSERS`，并沿用系统 UAC 流程。`/SILENT` 保留进度窗口，`/WAITFORPID` 让安装器等待发起更新的 Melos 进程退出，`/AUTORELAUNCH=1` 在安装后启动程序。便携版在用户主动选择安装时打开完整安装向导。

普通退出后，已校验的待装包会留到下次启动前处理。同一安装目录还有其他 Melos 实例时，客户端会暂缓自动安装。启动时自动安装使用 `/SUPPRESSMSGBOXES /NOCLOSEAPPLICATIONS`，即使此时又有人启动旧版，安装器也会保留该进程。

