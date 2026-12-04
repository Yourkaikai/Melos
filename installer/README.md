# Melos 安装包

在仓库根目录运行以下命令，构建 Windows x64 自包含应用和 Inno Setup 安装包。

```powershell
.\installer\build-installer.ps1 -PublishDir artifacts\publish-V1.02 -OutputDir artifacts\V1.02
```

构建需要 .NET 10 SDK 和 Inno Setup 6.3 或更高版本。可用 `-IsccPath` 指定 `ISCC.exe`。CI 可用 `-EnsureIscc` 在缺少编译器时通过 Chocolatey 安装。简体中文向导文件随源码分发。

复用现有发布目录时使用 `-SkipPublish`。使用 `-NoRestore` 前需用同一 RID 还原依赖。脚本核对 `AFMediaBar.exe` 及安装器的数字文件版本和产品版本，并检查 `Assets\Focus` 和许可文件。`-Version` 可选，用来断言项目的数字版本。

- 安装包为 `Melos-Setup-V1.02.exe`，输出目录同时生成 `installer-sha256.txt`。
- 便携包为 `Melos-V1.02-win-x64.zip`。将发布目录的顶层条目压入 ZIP，保留 `AFMediaBar.exe`、`Assets`、`COPYING`、`LICENSE`、`THIRD-PARTY-NOTICES-GradFlow.txt` 和 `Licenses`。解压后运行 `AFMediaBar.exe`。
- 源码包为 `Melos-V1.02-source.zip`。从仓库根目录运行 `.\installer\build-source.ps1 -OutputFile artifacts\V1.02\Melos-V1.02-source.zip`。
- 正式发布工作流使用与项目一致的 `V1.02` 标签，在 Melos 仓库中生成以上产物及 `SHA256SUMS.txt`。

## 安装行为

- 默认给当前用户安装到 `%LOCALAPPDATA%\Programs\AFMediaBar`。向导可选择所有用户安装或其他位置。
- 安装器沿用已有应用标识及安装目录。开始菜单创建 Melos 快捷方式，桌面快捷方式为可选项。升级时清理对应的旧名称快捷方式。
- 支持简体中文和英语向导，许可页面使用 `COPYING`。上游许可证和第三方许可随应用安装。
- 卸载保留 `%LOCALAPPDATA%\AFMediaBar` 中的设置和更新记录。

## 更新入口

客户端从 Melos 公开发行仓库读取更新清单。发布清单使用 `"product": "melos"` 与数字版本 `1.2.0`。有实际发布地址后，可在 `docs/latest.json` 中填写发布页和安装包直链，并使用当次生成的安装包长度和 SHA-256。使用 `AFMEDIABAR_UPDATE_MANIFEST_URL` 可向更新客户端提供本地清单路径或实际清单地址以供验收。Melos 的待装记录存放在 `%LOCALAPPDATA%\AFMediaBar\updates\melos`。

安装器保留更新调用契约。

```text
Melos-Setup-V1.02.exe /SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /AUTORELAUNCH=1 /LOG="<日志路径>"
```

`/SILENT` 保留进度窗口。`/AUTORELAUNCH=1` 在安装后启动程序。安装器用 `AFMediaBar.InstallCoordinator` 识别应用运行状态。全用户安装所需的写权限沿用系统的 UAC 流程。

