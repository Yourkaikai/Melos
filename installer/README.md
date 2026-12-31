# Melos 安装包

## 维护者发布正式版

在 Windows 的主仓根目录使用 Node 24、PowerShell 7、Git、已登录的 GitHub CLI、.NET 10、Inno Setup 和 pnpm。脚本适用于 `main` 上的非强制更新。发布前先按项目约定确认版本范围、人工验收和提交内容。

将两种语言的更新条目按相同顺序放在仓库外的一份 JSON 文件中。例如

```json
{
  "version": "2.0.30",
  "changelog": ["改善了关闭开始菜单后胶囊迟迟不出现的问题。"],
  "englishChangelog": ["Improved capsule recovery after closing Start."]
}
```

1. 运行 `node tools/release-melos.mjs prepare ..\notes.json`，检查项目版本、双语日志、发布说明和应用内更新条目。将这些文件及本轮已审阅的代码逐项暂存，用 `git diff --cached` 核对。不要暂存 `docs/latest.json`、站点版本快照、README、本机记录或其他工作。
2. 可单独执行 `node tools/release-melos.mjs check V2.0.30`。脚本将暂存内容导出到临时目录，重新构建和测试，检查架构，生成安装包。检查结束清除临时副本，不发布。
3. 获得发布授权后运行 `node tools/release-melos.mjs publish V2.0.30 --push`。它包含第 2 步，通过后提交并推送主分支和标签。GitHub Actions 制作正式包并发布清单。脚本等候正式发布，校验并保存附件到 `artifacts/V2.0.30/`，回填中英文 README 和官网资料，构建并推送这三份文件，等双站发布并回读公开下载和清单。
4. 标签已经推送时，不重打标签。若 Actions 失败，先核对失败步骤并重跑对应任务。运行 `node tools/release-melos.mjs finish V2.0.30 --push` 从该标签接续，只核验可运行 `node tools/release-melos.mjs verify V2.0.30`。同名附件若校验失败会保留现场并停止，先核对来源。

命令中的版本均须换成本次目标。脚本不修改日用安装、独立备用清单、网盘或商店。发布后回填双表和交接文档，原机反馈单独跟进。

## 构建安装包

当前源码中，手动安装向导仅在缺少 VC++ x64 或 WebView2 时提供联网补装选项。可以取消勾选离线安装。安装系统组件可能触发单独的权限提示，静默升级不会下载或安装这两项。两项分别下载，一项失败仍可继续处理另一项。文件未完成下载、本机信任检查失败或证书主体不匹配 Microsoft Corporation 都会跳过该项。离线证书链信息不全也可能导致跳过。联网后重新运行向导即可再次尝试。

该检查使用 Inno Setup 6 的 32 位安装进程调用 Windows 信任验证接口。切换到其他安装器架构前须核对结构大小，并在目标架构上重做微软原包、其他发布者、签名缺失及中断文件的测试。这里检查的是微软组件。Melos 安装包的签名与校验说明见项目主页。

下列命令以 V1.1.1 为示例，运行时将所有版本号换成对应标签。

在仓库根目录运行以下命令，构建 Windows x64 自包含应用和 Inno Setup 安装包。

```powershell
.\installer\build-installer.ps1 -PublishDir artifacts\publish-V1.1.1 -OutputDir artifacts\V1.1.1
```

构建需要 .NET 10 SDK 和 Inno Setup 6.3 或更高版本。可用 `-IsccPath` 指定 `ISCC.exe`。CI 可用 `-EnsureIscc` 在缺少编译器时通过 winget 安装。简体中文向导文件随源码分发。

复用现有发布目录时使用 `-SkipPublish`。使用 `-NoRestore` 前需用同一 RID 还原依赖。脚本核对 `AFMediaBar.exe` 及安装器的数字文件版本和产品版本，并检查 `Assets\Focus` 和许可文件。`-Version` 可选，用来断言项目的数字版本。

- 安装包为 `Melos-Setup-V1.1.1.exe`，输出目录同时生成 `installer-sha256.txt`。
- 便携包为 `Melos-V1.1.1-win-x64.zip`。将发布目录的顶层条目压入 ZIP，保留 `AFMediaBar.exe`、`Assets`、`COPYING`、`LICENSE`、`THIRD-PARTY-NOTICES-GradFlow.txt` 和 `Licenses`。解压后运行 `AFMediaBar.exe`。
- 源码包为 `Melos-V1.1.1-source.zip`。从仓库根目录运行 `.\installer\build-source.ps1 -OutputFile artifacts\V1.1.1\Melos-V1.1.1-source.zip`。
- Release 工作流使用与项目一致的版本标签，在 Melos 仓库中生成以上产物及 `SHA256SUMS.txt`。

### 更新时换盘

安装版默认在原目录更新。从 V2.0.23 开始，新版本下载完成后，可以在更新卡片或「设置 → 关于与更新」点「更改安装位置」。向导会预选当前目录，并保留原来的安装范围。选好新目录后，按提示打开 Windows 应用列表，卸载原版 Melos，再回到向导点「下一步」。如果不想换盘，返回原目录即可继续更新。

从更旧的版本换盘，请手动运行新安装包，选择与原来相同的安装范围。程序文件和个人设置分开保存，换盘不会移动用户目录中的设置与缓存。便携版解压到所需目录即可。


## 安装行为

- 默认给当前用户安装到 `%LOCALAPPDATA%\Programs\AFMediaBar`。向导可选择所有用户安装或其他位置。
- 安装器沿用已有应用标识及安装目录。开始菜单创建 Melos 快捷方式，桌面快捷方式为可选项。升级时清理对应的旧名称快捷方式。
- 已改动的设置请先保存。手动覆盖安装时，如果目标目录的 Melos 仍在运行，向导会列出占用程序。选择“自动关闭应用程序”并继续，可一次关闭该目录运行的多个旧版实例。此时取消会保留正在运行的实例。若自动关闭失败，可在通知区域右键单击仍在运行的 Melos 图标，选择“退出”，再回到向导重试。
- 静默安装先检查目标主程序能否替换。目标正在使用或无法确认时，安装会在替换文件前停止，不会主动关闭正在运行的程序。保存设置并退出后可以重试。其他目录的便携副本不受影响。
- 支持简体中文和英语向导，许可页面使用 `COPYING`。第三方代码与字体的许可声明随应用安装。
- 卸载保留 `%LOCALAPPDATA%\AFMediaBar` 中的设置和更新记录。

## 更新入口

打标签前在 `installer/update-release.json` 填写与项目一致的数字版本、标题和更新亮点。在安装包公开前，客户端继续读取上一版已发布清单。

Release 工作流处理新构建和已有的公开稳定 Release。它从 GitHub 读取该标签下 Setup 的直链、长度和 SHA-256，下载公开直链并重新校验，再从安装器的 Windows 版本资源核对产品名、文件版本和显示版本。由工作流构建的安装包还会与上传前记录的长度和哈希核对。校验通过后，工作流只更新 `main:docs/latest.json` 与 `gh-pages:latest.json`。两份文件用同一次 Git 推送提交，较旧的标签重跑时会跳过已发布的新版本。发布官网时保留 `gh-pages` 上的 `latest.json`。

### 官网自动发布

[Publish websites](../.github/workflows/publish-sites.yml) 在 Release 成功结束后运行，包括补发清单和可选的国内镜像校验。合入 main 的官网或感谢名单改动也会触发。它从 main 的已发布清单确定正式版本，核对 GitHub Release 附件和摘要，通过官网现有校验后构建一次。中英文更新说明沿用清单和该版本的英文更新记录，夸克入口按已核验的版本显示。

先更新 [GitHub Pages](https://yourkaikai.github.io/Melos/)，保留客户端清单和站点验证文件，再向 [Azure](https://blue-mushroom-0c83d8000.5.azurestaticapps.net/) 发布同一构建。两个站点的手机分享链接指向各自的下载区，搜索规范网址保留 GitHub Pages。Azure 的生产环境使用 `melos-azure` 环境中的 `AZURE_STATIC_WEB_APPS_API_TOKEN`，只允许 main 分支部署。

如果官网发布失败，先看失败步骤，再在 Actions 的 Publish websites 中选择 main，执行 Run workflow。它重新读取已发布清单，不需要重新打标签或重发程序。两站的首页、脚本、版本信息、感谢名单和港湾视频分段响应都通过检查后，工作流才会显示成功。

手工发布时，先确认 GitHub Release 已公开，随后在 Windows 上用 PowerShell 7 从对应版本的源码目录运行：

```powershell
.\installer\publish-update-manifest.ps1 -Tag V1.1.1 -LocalInstaller artifacts\V1.1.1\Melos-Setup-V1.1.1.exe -OutputFile artifacts\V1.1.1\latest.verified.json
.\installer\publish-update-manifest.ps1 -Tag V1.1.1 -LocalInstaller artifacts\V1.1.1\Melos-Setup-V1.1.1.exe -Publish
```

第一条命令校验并输出可用于本地验收的清单。第二条命令使用有写权限的 Git 和 GitHub CLI 登录身份同步两份更新清单，并检查公开 Pages 已提供该版本。本机没有用于上传的安装包时，可省略 `-LocalInstaller`，脚本仍会比较公开直链的下载字节与 GitHub 记录。

Release 工作流默认使用 `GITHUB_TOKEN`。若仓库的分支部署没有接受 Pages 构建请求，可在仓库配置 `MELOS_PUBLISH_TOKEN`，使用仅授权给 Melos 的细粒度令牌，赋予 Contents 和 Pages 的写权限，然后重跑工作流。已登录的维护者也可以在本机重跑带 `-Publish` 的命令完成 Pages 发布。

客户端仅使用项目内置更新清单，不读取环境变量覆盖。自动化验收通过测试程序集显式注入本地固定磁盘清单、HTTPS 地址或本机回环 HTTP 地址。使用最终地址，清单请求不跟随重定向，清单大小上限为 256 KiB。Melos 的待装记录存放在 `%LOCALAPPDATA%\AFMediaBar\updates\melos`。

在已安装版中点击“立即重启并安装”会使用现有安装范围与目录。以下为当前用户安装的调用示例。

```text
Melos-Setup-V1.1.1.exe /SILENT /NORESTART /CLOSEAPPLICATIONS /AUTORELAUNCH=1 /CURRENTUSER /DIR="<现有安装目录>" /WAITFORPID=<Melos 进程号> /LOG="<日志路径>"
```

全用户安装使用 `/ALLUSERS`，并沿用系统 UAC 流程。`/SILENT` 保留进度窗口，`/WAITFORPID` 让安装器等待发起更新的 Melos 进程退出，`/AUTORELAUNCH=1` 在安装后启动程序。便携版在用户主动选择安装时打开完整安装向导。

普通退出后，已校验的待装包会留到下次启动前处理。同一安装目录还有其他 Melos 实例时，客户端会暂缓自动安装。启动时自动安装使用 `/SUPPRESSMSGBOXES /NOCLOSEAPPLICATIONS`，即使此时又有人启动旧版，安装器也会保留该进程。

## 可选的国内下载（CNB）

GitHub 提供版本、原文件和 SHA-256。CNB 分发核对通过的同版附件，也可单独配置备用清单。客户端仅在三个 GitHub 地址都读取失败时使用备用清单。未配置国内镜像时仍可正常发版。

1. 在受维护者控制的 CNB 组织下准备一个已初始化 `main` 的公开仓库，专用于分发。确认[存储和用量规则](https://docs.cnb.cool/zh/pricing.html)，不要把同名的陌生仓库当作镜像。
2. 在 GitHub 仓库的 Actions Variables 中设置 `MELOS_CNB_REPOSITORY`，值为组织和仓库路径（项目使用 `Yourkaikai/Melos`，不含域名或 `.git`）。在 Actions Secrets 保存 `MELOS_CNB_TOKEN`。使用[仅限该仓库的令牌](https://docs.cnb.cool/zh/guide/access-token.html)，授予 `repo-basic-info:r` 和 `repo-release:rw`，不要把令牌写入文件、日志或聊天。到期前在同一个密钥名下更换令牌，确认新令牌可用后撤销旧令牌。
3. 带此工作流的正式标签先完成原 GitHub 发布。随后 `mirror-cnb` 从 GitHub 取源代码包、校验表、便携包、安装包，逐一核对后补齐缺失附件。已有同名附件不覆盖，其他人创建的草稿不接管。CNB 步骤失败时，原 GitHub 更新仍可用。
4. 单独的校验步骤不使用 CNB 令牌。它从公开地址重新下载四个附件，核对大小和 SHA-256，再校验 GitHub 安装器的版本信息。只对已经发布的同一版本更新两份清单。确认工作流中三个 CNB 步骤的实际结果，不能只看发版是否成功。
5. 更新官网前先同步最新 `main`，按原流程从已核验的同版附件构建和发布网站。官网只在两个下载地址与构建输入一致时显示 CNB。中文页使用浏览器原生直连，多线下载仍在浏览器内校验。英文页保留独立的 China mirror。分别实际下载一次安装版和便携版并对照 GitHub SHA-256。

只读复核可在仓库根目录使用 Node.js 22 或更高版本运行下列命令。将示例标签和仓库路径换成实际值。第一条只读取公开附件，第二条输出本地验收清单，不推送分支。

```powershell
node installer/cnb-release.mjs verify V2.0.13 Yourkaikai/Melos
.\installer\publish-update-manifest.ps1 -Tag V2.0.13 -CnbRepository Yourkaikai/Melos -OutputFile artifacts\latest.cnb.checked.json
```

需要停用时，移除 Actions 变量，等待正在进行的镜像步骤结束。用同一正式版本的发布脚本按上文方式执行 `-Publish`，省略 `-CnbRepository`，并按无镜像清单重建官网。已下载的安装包仍按原始 SHA-256 校验。不要手改链接或降低校验要求。

### CNB 备用更新清单

备用清单需要单独发布。正式发布任务负责附件和 GitHub 清单，不会自动更新 CNB 的 melos-updates 分支。分支只放 latest.json。GitHub 的正式清单、Pages 和两份安装包均核对成功后，在可信的发布环境中同步 origin/main 与 origin/gh-pages，设置 `GITHUB_REPOSITORY`、`MELOS_CNB_REPOSITORY` 为 `Yourkaikai/Melos`，`GITHUB_REF_NAME` 为正式标签。通过密钥管理工具单独注入仅限该仓库的 `MELOS_CNB_MANIFEST_TOKEN`，权限为 `repo-code:rw`。运行 `node installer/cnb-manifest.mjs`。附件令牌保持原权限。首次上线前应核对分支保护，只允许发布账号写入。参考 [CNB Git 认证说明](https://docs.cnb.cool/zh/guide/git-access.html)。

脚本对比主仓和 Pages 两份清单，只在内容一致时推送。确认匿名直读 [备用清单](https://cnb.cool/Yourkaikai/Melos/-/git/raw/melos-updates/latest.json) 与 GitHub 清单逐字节一致。相同内容重跑不会创建提交，拒绝降版或更换同版安装包。备用步骤失败时，原 GitHub 发布仍有效。尚未包含备用地址的旧客户端仍需要先手动升级一次。
