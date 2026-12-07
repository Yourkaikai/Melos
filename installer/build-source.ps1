[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputFile)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFile)
$directory = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)).FullName
$temporary = Join-Path $directory ([IO.Path]::GetRandomFileName())

# Include the working copies of the application, its tests and its build inputs.
# Release candidates can contain source and assets that have not been committed yet.
$inputs = @(
    'src', 'tests', 'installer', 'global.json', 'COPYING', 'LICENSE',
    'README.md', 'README.en-US.md', 'RELEASE_NOTES.md', 'CHANGELOG.md', 'CHANGELOG.en-US.md',
    'CONTRIBUTING.md', 'SECURITY.md', '.gitignore', '.gitattributes', 'docs/latest.json', 'docs/contributors.json', 'docs/assets',
    'tools/verify-architecture.ps1', 'tools/relaunch-app.ps1'
)
$paths = @(git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard -- $inputs)
if ($LASTEXITCODE -ne 0 -or $paths -notcontains 'src/AFMediaBar/AFMediaBar.csproj') {
    throw 'Could not enumerate the Melos source checkout.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
try {
    $zip = [IO.Compression.ZipFile]::Open($temporary, 'Create')
    try {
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
