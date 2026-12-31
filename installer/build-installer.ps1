# Melos 安装包构建脚本 / Melos installer build script
#
# 本地与 CI 共用同一条链路：读取项目版本 -> 单文件自包含发布 -> Inno Setup 编译 -> 校验产物与哈希。
# The local and CI paths are the same chain: read the project version, publish the self-contained single
# file, compile with Inno Setup, then verify the artifact and its hash.
#
# Compare the package version with the published executable before invoking Inno Setup.

[CmdletBinding()]
param(
    # 可选的数字版本断言。 / Optional assertion of the numeric project version.
    [string]$Version,

    [string]$Configuration = 'Release',
    [ValidateSet('win-x64')]
    [string]$RuntimeIdentifier = 'win-x64',

    # 单文件发布目录，与 AFMediaBar.iss 的 PublishDir 对应。 / Single-file publish directory, matching PublishDir in AFMediaBar.iss.
    [string]$PublishDir = 'artifacts\publish',

    # 安装包输出目录，与 AFMediaBar.iss 的 OutputDir 对应。 / Installer output directory, matching OutputDir in AFMediaBar.iss.
    [string]$OutputDir = 'artifacts',

    # Inno Setup 编译器路径；留空时按 PATH、Program Files 顺序查找。 / Inno Setup compiler path; searched in PATH and Program Files when omitted.
    [string]$IsccPath,

    # 复用已存在的发布目录，不再调用 dotnet publish。 / Reuses an existing publish directory instead of running dotnet publish.
    [switch]$SkipPublish,

    # 缺少编译器时安装固定版本。 / Bootstrap a pinned compiler only if missing.
    [switch]$EnsureIscc,

    # 跳过 restore（要求调用方已经用同一个 RID restore 过）。 / Skips restore (the caller must already have restored for the same RID).
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$projectPath = Join-Path $repoRoot 'src\AFMediaBar\AFMediaBar.csproj'
$solutionPath = Join-Path $repoRoot 'src\AFMediaBar.slnx'
$issPath = Join-Path $PSScriptRoot 'AFMediaBar.iss'
$publishPath = [IO.Path]::GetFullPath([IO.Path]::Combine($repoRoot, $PublishDir))
$outputPath = [IO.Path]::GetFullPath([IO.Path]::Combine($repoRoot, $OutputDir))
$exeName = 'AFMediaBar.exe'

function Invoke-DotNet {
    param([string[]]$Arguments)

    Write-Host "> dotnet $($Arguments -join ' ')"
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

function Resolve-Iscc {
    if ($IsccPath) {
        if (-not (Test-Path -LiteralPath $IsccPath)) {
            throw "ISCC.exe was not found at '$IsccPath'."
        }
        return (Resolve-Path -LiteralPath $IsccPath).Path
    }

    $command = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($command) {
        return $command.Source
    }

    # 只在变量存在时参与拼接：32 位 Windows 上 ProgramFiles(x86) 未定义。
    # Only joined when the variable exists: ProgramFiles(x86) is undefined on 32-bit Windows.
    $candidates = @()
    foreach ($root in @(${env:ProgramFiles(x86)}, $env:ProgramFiles, (Join-Path $env:LOCALAPPDATA 'Programs'))) {
        if ($root) {
            $candidates += (Join-Path $root 'Inno Setup 6\ISCC.exe')
            $candidates += (Join-Path $root 'Inno Setup 7\ISCC.exe')
        }
    }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }

    if ($EnsureIscc -and (Get-Command 'winget.exe' -ErrorAction SilentlyContinue)) {
        # Pin the package and source. WinGet verifies the installer against its manifest SHA-256.
        & winget.exe install --id JRSoftware.InnoSetup --exact --version 6.6.1 --source winget --scope user --silent --disable-interactivity --accept-source-agreements --accept-package-agreements
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup install failed ($LASTEXITCODE)." }
        foreach ($candidate in $candidates) {
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return (Resolve-Path -LiteralPath $candidate).Path }
        }
    }

    throw @'
Inno Setup 6 or 7 was not found. Specify -IsccPath or run -EnsureIscc on a runner with WinGet.
'@
}

function Resolve-ChineseMessagesFile {
    <#
    .SYNOPSIS
    找到简体中文的语言文件，并返回它的完整路径。
    Locates the Simplified Chinese messages file and returns its full path.

    .DESCRIPTION
    简体中文属于 Inno Setup 的"非官方语言包"：官方安装程序、winget 与 choco 都不带它，因此把 MessagesFile 写成
    "compiler:Languages\ChineseSimplified.isl" 在 CI 上必然失败（真实发生过）。查找顺序：
      1. 仓库缓存 installer\languages\ChineseSimplified.isl —— 该文件随仓库分发，因此 CI 与离线构建都不需要网络；
      2. 本机 Inno Setup 安装目录（有人手工装过语言包时直接用）；
      3. 从上游 kira-96/Inno-Setup-Chinese-Simplified-Translation 下载到该缓存目录（raw 优先、jsDelivr 备用）。

    被采用的每一份文件都必须与 $expectedSha256 一致：语言文件决定向导里全部内建文案，来源不明或被改过的文件宁可让
    构建失败，也不要产出一个文案不对的安装包。
    Simplified Chinese lives in Inno Setup's "unofficial languages" set, which neither the official installer nor winget nor
    choco ships, so writing MessagesFile as "compiler:Languages\ChineseSimplified.isl" always fails on CI (it really happened).
    The order is the repository cache (shipped with the repository, so CI and offline builds need no network), then the local Inno
    installation, then a download from the upstream kira-96 repository into that cache (raw first, jsDelivr as the fallback).
    Every adopted file must match $expectedSha256: the language file decides every built-in string in the wizard, so a file of
    unknown provenance fails the build instead of producing an installer whose wording is wrong.
    #>
    param([string]$IsccPath)

    $cacheDirectory = Join-Path $PSScriptRoot 'languages'
    $cachePath = Join-Path $cacheDirectory 'ChineseSimplified.isl'

    # 随仓库分发的那一份：CI 与离线构建因此完全不依赖网络。换上游版本时必须同一次改动里更新这里的期望哈希。
    # The copy that ships with the repository, so CI and offline builds never depend on the network. Bumping the upstream
    # version means updating the expected hash here in the same change.
    $expectedSha256 = 'bf0751fa176569c6faa2f6e17ed2734617bef325d5cc06eae030fdd0258ee778'

    function Test-MessagesFile([string]$Path) {
        $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -eq $expectedSha256) { return $true }
        Write-Warning "Chinese messages file $Path has SHA-256 $actual but $expectedSha256 was expected."
        return $false
    }

    if (Test-Path -LiteralPath $cachePath) {
        if (Test-MessagesFile $cachePath) {
            Write-Host "Chinese messages file: $cachePath (repository cache)"
            return (Resolve-Path -LiteralPath $cachePath).Path
        }

        # 被改过的缓存文件不能继续用：继续用会让向导文案与预期不符，而失败的构建至少能指出是哪一份文件不对。
        # A modified cache file is not used: it would change the wizard wording, while a failed build at least says which file is
        # wrong. The message deliberately does not fall through to the download, because overwriting a file that a human edited
        # without being asked to would hide the real situation.
        throw @"
The Simplified Chinese messages file in the repository cache does not match the expected content:
  $cachePath
Expected SHA-256 $expectedSha256
Restore the shipped file with: git checkout -- installer/languages/ChineseSimplified.isl
"@
    }

    # 本机 Inno 安装目录里可能已有该文件（例如用户自己装过语言包）。
    # The local Inno installation may already carry the file (a user who installed the language pack by hand).
    $installed = Join-Path (Split-Path -Parent $IsccPath) 'Languages\ChineseSimplified.isl'
    if ((Test-Path -LiteralPath $installed) -and (Test-MessagesFile $installed)) {
        Write-Host "Chinese messages file: $installed (installed Inno Setup)"
        return (Resolve-Path -LiteralPath $installed).Path
    }

    # 上游是简体中文翻译的维护仓库（Inno Setup 官方只登记、不分发）。换地址前先确认它给出的仍是同一份文件。
    # Upstream is the repository that maintains this translation (Inno Setup lists it but does not ship it). Confirm a new address
    # still serves the very same file before replacing these.
    $sources = @(
        'https://raw.githubusercontent.com/kira-96/Inno-Setup-Chinese-Simplified-Translation/main/ChineseSimplified.isl'
        'https://cdn.jsdelivr.net/gh/kira-96/Inno-Setup-Chinese-Simplified-Translation@main/ChineseSimplified.isl'
    )

    New-Item -ItemType Directory -Force -Path $cacheDirectory | Out-Null
    foreach ($source in $sources) {
        try {
            Write-Host "> downloading Chinese messages file from $source"
            $temporary = "$cachePath.$([Guid]::NewGuid().ToString('N')).tmp"
            Invoke-WebRequest -Uri $source -OutFile $temporary -UseBasicParsing
            if (-not (Test-Path -LiteralPath $temporary) -or (Get-Item -LiteralPath $temporary).Length -lt 1024) {
                throw 'the downloaded file is missing or implausibly small.'
            }

            if (-not (Test-MessagesFile $temporary)) {
                throw "the downloaded file is not the expected translation."
            }

            Move-Item -LiteralPath $temporary -Destination $cachePath -Force
            Write-Host "Chinese messages file: $cachePath (downloaded, SHA-256 $expectedSha256)"
            return (Resolve-Path -LiteralPath $cachePath).Path
        }
        catch {
            Write-Warning "Could not fetch the Chinese messages file from $source : $($_.Exception.Message)"
        } finally {
            if ($temporary -and [IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
        }
    }

    throw @"
The Simplified Chinese messages file could not be located or downloaded.

Installers compiled without it would show an English wizard, which is why this fails instead of continuing.
The file normally ships with the repository; restore it with:
  git checkout -- installer/languages/ChineseSimplified.isl
Otherwise place it manually at:
  $cachePath
by copying it from an Inno Setup installation that has the language pack
(<Inno Setup>\Languages\ChineseSimplified.isl), or by downloading it from:
  https://raw.githubusercontent.com/kira-96/Inno-Setup-Chinese-Simplified-Translation/main/ChineseSimplified.isl
The file must have SHA-256 $expectedSha256.
"@
}

$versionProperties = & dotnet msbuild $projectPath -getProperty:Version,ReleaseDisplayVersion -nologo
if ($LASTEXITCODE -ne 0) {
    throw 'Could not read the Melos release version through dotnet msbuild.'
}
$projectVersions = ($versionProperties -join "`n" | ConvertFrom-Json).Properties
$appVersion = $projectVersions.Version
$displayVersion = $projectVersions.ReleaseDisplayVersion
$numericVersion = [version]$appVersion
$expectedDisplayVersion = 'V{0}.{1}' -f $numericVersion.Major, $numericVersion.Minor
if ($numericVersion.Build -gt 0 -or $numericVersion.Revision -gt 0) {
    $expectedDisplayVersion += ".$($numericVersion.Build)"
}
if ($numericVersion.Revision -gt 0) {
    $expectedDisplayVersion += ".$($numericVersion.Revision)"
}
if ($numericVersion.Build -lt 0 -or $displayVersion -cne $expectedDisplayVersion) {
    throw "ReleaseDisplayVersion '$displayVersion' does not match Version '$appVersion'."
}
$requestedVersion = if ($Version) { [version]$Version } else { $numericVersion }
if ($requestedVersion.ToString(3) -ne $numericVersion.ToString(3) -or
    [Math]::Max(0, $requestedVersion.Revision) -ne [Math]::Max(0, $numericVersion.Revision)) {
    throw "Requested version '$Version' does not match project version '$appVersion'."
}
$expectedFileVersion = [version]::new($numericVersion.Major, $numericVersion.Minor, $numericVersion.Build, [Math]::Max(0, $numericVersion.Revision))
Write-Host "Melos $displayVersion ($appVersion)"

# 先找编译器再发布：缺工具的失败应当是即时的，而不是等完整发布跑完才报错。
# The compiler is located before publishing so a missing tool fails immediately instead of after a full publish.
$iscc = Resolve-Iscc
$chineseMessagesFile = Resolve-ChineseMessagesFile -IsccPath $iscc

if (-not $SkipPublish) {
    if (-not $NoRestore) {
        # restore 与 publish 必须使用同一个 RID，否则单文件发布会在 NETSDK1047 上失败。
        # restore and publish must use the same RID, otherwise single-file publish fails with NETSDK1047.
        Invoke-DotNet @('restore', $solutionPath, '-r', $RuntimeIdentifier)
    }

    New-Item -ItemType Directory -Force -Path $publishPath | Out-Null
    Invoke-DotNet @(
        'publish', $projectPath,
        '-c', $Configuration,
        '-r', $RuntimeIdentifier,
        '--self-contained', 'true',
        '--no-restore',
        '-p:BuildInParallel=false',
        '-o', $publishPath
    )
}

# The published executable bundles managed assemblies while sibling Microsoft-signed native DLLs stay alongside it
# (IncludeNativeLibrariesForSelfExtract=false) so runtime never drops DLLs into %TEMP%\.net\AFMediaBar.
if (-not (Test-Path -LiteralPath $publishPath)) {
    throw "Publish directory '$publishPath' does not exist. Run without -SkipPublish first."
}
$publishedFiles = @(Get-ChildItem -LiteralPath $publishPath -Force -File)
$expectedFiles = @($exeName, 'Melos.PlayerLink.exe', 'COPYING', 'LICENSE', 'THIRD-PARTY-NOTICES-GradFlow.txt')
$listener = Get-Item -LiteralPath (Join-Path $publishPath 'Melos.PlayerLink.exe')
if (!$listener.Length -or [Reflection.AssemblyName]::GetAssemblyName($listener.FullName).Name -cne 'Melos.PlayerLink') {
    throw 'Invalid Melos player listener.'
}
$nonDllFiles = @($publishedFiles | Where-Object { $_.Extension -ine '.dll' } | ForEach-Object Name)
if ($nonDllFiles.Count -eq 0 -or (Compare-Object -ReferenceObject $expectedFiles -DifferenceObject $nonDllFiles)) {
    throw "Unexpected non-DLL files in '$publishPath'. Expected: $($expectedFiles -join ', '). Found: $($nonDllFiles -join ', ')."
}
& (Join-Path $PSScriptRoot 'verify-native-runtime.ps1') -PublishDir $publishPath
$publishedFolders = @(Get-ChildItem -LiteralPath $publishPath -Force -Directory | ForEach-Object Name)
if (Compare-Object -ReferenceObject @('Assets', 'Licenses') -DifferenceObject $publishedFolders) {
    throw "Expected only the Assets and Licenses directories in '$publishPath'. Found: $($publishedFolders -join ', ')."
}
& (Join-Path $PSScriptRoot 'verify-focus-assets.ps1') -PublishDir $publishPath
foreach ($item in Get-ChildItem -LiteralPath $publishPath -Force -Recurse) {
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or ($item.Attributes -band [IO.FileAttributes]::Hidden)) {
        throw "Unexpected linked or hidden file in publish output: $($item.Name)"
    }
    $relative = $item.FullName.Substring($publishPath.TrimEnd('\').Length + 1)
    if ($relative -like 'Assets\*' -and $relative -notlike 'Assets\Focus\*' -and
        $relative -notin @('Assets\Focus', 'Assets\Melos-Shortcut.ico')) { throw "Unexpected asset: $relative" }
    if ($relative -like 'Licenses\*' -and $item.Name -notin @('Dependency-LICENSES.txt', 'Lyricify-LICENSE.txt',
        'OFL-Inter.txt', 'OFL-NotoSansSC.txt', 'WebView2-LICENSE.txt', 'WebView2-NOTICE.txt')) { throw "Unexpected notice: $relative" }
}
foreach ($requiredFile in @('Assets\Focus\focus.html', 'Assets\Melos-Shortcut.ico', 'Licenses\Dependency-LICENSES.txt', 'Licenses\Lyricify-LICENSE.txt', 'Licenses\WebView2-LICENSE.txt', 'Licenses\WebView2-NOTICE.txt',
        'Assets\Focus\amll\AMLL-LICENSE.txt', 'Assets\Focus\atmosphere\LICENSE.txt', 'Assets\Focus\lyric-flags-LICENSE.txt',
        'Licenses\OFL-Inter.txt', 'Licenses\OFL-NotoSansSC.txt')) {
    if (-not (Test-Path -LiteralPath (Join-Path $publishPath $requiredFile) -PathType Leaf)) {
        throw "Required payload file '$requiredFile' is missing from '$publishPath'."
    }
}

function Confirm-ReleaseVersion([string]$Path) {
    $fileInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    $fileVersion = [version]::new($fileInfo.FileMajorPart, $fileInfo.FileMinorPart, $fileInfo.FileBuildPart, $fileInfo.FilePrivatePart)
    $productVersion = ([string]$fileInfo.ProductVersion).TrimEnd()
    if ($fileVersion -ne $expectedFileVersion -or $productVersion -cne $displayVersion) {
        throw "Version of '$Path' is '$productVersion' / '$fileVersion'. Expected '$displayVersion' / '$expectedFileVersion'."
    }
}
Confirm-ReleaseVersion (Join-Path $publishPath $exeName)

Write-Host "Inno Setup compiler: $iscc"

New-Item -ItemType Directory -Force -Path $outputPath | Out-Null
Write-Host "> ISCC.exe /DMyAppVersion=$appVersion /DMyAppDisplayVersion=$displayVersion /DPublishDir=$publishPath /DChineseMessagesFile=$chineseMessagesFile"
& $iscc "/O$outputPath" "/DMyAppVersion=$appVersion" "/DMyAppDisplayVersion=$displayVersion" "/DPublishDir=$publishPath" "/DChineseMessagesFile=$chineseMessagesFile" $issPath
if ($LASTEXITCODE -ne 0) {
    throw "ISCC failed with exit code $LASTEXITCODE."
}

$installerName = "Melos-Setup-$displayVersion.exe"
$installerPath = Join-Path $outputPath $installerName
if (-not (Test-Path -LiteralPath $installerPath)) {
    throw "ISCC reported success but '$installerPath' is missing."
}
Confirm-ReleaseVersion $installerPath

$installer = Get-Item -LiteralPath $installerPath
$hash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
$checksumPath = Join-Path $outputPath 'installer-sha256.txt'
"$hash  $installerName" | Set-Content -LiteralPath $checksumPath -Encoding ascii

$sizeMb = [Math]::Round($installer.Length / 1MB, 1)
Write-Host ''
Write-Host "Installer: $installerPath"
Write-Host "Size:      $sizeMb MB"
Write-Host "SHA-256:   $hash"
Write-Host "Checksum:  $checksumPath"
Write-Host ''
Write-Host 'After publishing the installer, verify the release and sync its manifest with installer/publish-update-manifest.ps1.'
