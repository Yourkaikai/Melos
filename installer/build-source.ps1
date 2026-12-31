[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputFile)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFile)
$directory = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)).FullName
$temporary = Join-Path $directory ([IO.Path]::GetRandomFileName())

# Include the working copies of the application, its tests and its build inputs.
# Release candidates can contain source and assets that have not been committed yet.
$testInputs = @(
    '.github/workflows/build.yml', '.github/workflows/release.yml',
    '.github/workflows/publish-sites.yml', 'website/vite.config.ts', 'website/src/styles/tokens.css',
    'website/src/components/DownloadSection.tsx', 'website/src/components/WaterOpticsVolume.tsx',
    'website/src/components/usePreviewPlayer.ts', 'website/src/components/LyricsSection.tsx',
    'website/src/components/ArchitectureSection.tsx', 'website/src/motion/GradFlowCanvas.tsx',
    'website/scripts/build.mjs', 'website/scripts/verify-downloads.mjs',
    'website/scripts/publish-sites.mjs', 'tools/release-melos.mjs',
    'website/src/components/MelosCapsule.tsx', 'website/src/components/PersistentTaskbar.tsx',
    'website/src/styles/horizon.css',
    'website/index.html', 'website/src/data/verifiedDownload.ts', 'website/src/components/PackageActions.tsx',
    'docs/supporters.json', 'tools/supporters.mjs', 'tools/read-restart-evidence.ps1'
)
$inputs = @(
    'src', 'tests', 'installer', 'global.json', 'COPYING', 'LICENSE',
    'README.md', 'README.en-US.md', 'RELEASE_NOTES.md', 'CHANGELOG.md', 'CHANGELOG.en-US.md',
    'CONTRIBUTING.md', 'SECURITY.md', '.gitignore', '.gitattributes', 'docs/latest.json', 'docs/contributors.json', 'docs/assets',
    'tools/verify-architecture.ps1', 'tools/relaunch-app.ps1', 'tools/LegacyMelosHost.cs',
    'docs/PLAYER_SETTINGS.md'
) + $testInputs
$paths = @(git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard -- $inputs)
if ($LASTEXITCODE -ne 0 -or $paths -notcontains 'src/AFMediaBar/AFMediaBar.csproj') {
    throw 'Could not enumerate the Melos source checkout.'
}
$paths = @($paths | Where-Object { $_ -notlike 'installer/languages/*.tmp' })
foreach ($inputPath in $testInputs) {
    if ($paths -cnotcontains $inputPath -or ![IO.File]::Exists((Join-Path $root $inputPath))) {
        throw "Missing source archive test input: $inputPath"
    }
}

# BUG-377. Include only reviewed public references. The full ledger contains private reports.
$historyPath = 'docs/BUG_HISTORY.md'
$history = [IO.File]::ReadAllLines((Join-Path $root $historyPath))
$rules = @($history -cmatch '^\d+\. \*\*\x60RULE-(?:0[1-9]|10)\x60 .+')
$titles = @($history -cmatch '^### BUG-0(?:6[4-9]|7[0-7])\uFF5C.+' | Sort-Object -Unique)
if ($paths -contains $historyPath -or $rules.Count -ne 10 -or $titles.Count -ne 14) {
    throw 'Review the public regression excerpt before packaging the source.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
try {
    $zip = [IO.Compression.ZipFile]::Open($temporary, 'Create')
    try {
        $writer = [IO.StreamWriter]::new($zip.CreateEntry($historyPath).Open())
        try {
            $writer.WriteLine('# Melos 回归检查索引（源码包节选）')
            $writer.WriteLine()
            $writer.WriteLine('供开发者核对架构约束与播放器兼容性回归。以下摘录原台账的十条规则正文和第 064 至 077 项问题标题。重复标题仅列一次，省略反馈原文与内部记录。')
            $writer.WriteLine()
            foreach ($rule in $rules) { $writer.WriteLine($rule) }
            $writer.WriteLine()
            $writer.WriteLine('## 播放器兼容性问题')
            foreach ($title in $titles) {
                $writer.WriteLine()
                $writer.WriteLine($title)
            }
        } finally {
            $writer.Dispose()
        }
        foreach ($path in $paths) {
            $file = Join-Path $root $path
            if ([IO.File]::Exists($file)) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file, $path, 'Optimal')
            }
        }
    } finally {
        $zip.Dispose()
    }
    if ([IO.File]::Exists($target)) {
        [IO.File]::Replace($temporary, $target, [NullString]::Value)
    } else {
        [IO.File]::Move($temporary, $target)
    }
} finally {
    if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
}
Get-Item -LiteralPath $target
