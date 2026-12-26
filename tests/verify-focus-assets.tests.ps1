# BUG-113. Test the same preflight used by installation and the daily build, without invoking either.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$verify = Join-Path $root 'installer\verify-focus-assets.ps1'
$source = Join-Path $root 'src\AFMediaBar'
$temp = [IO.Directory]::CreateTempSubdirectory('MelosSceneCheck- with spaces ')
function Assert-SceneRejected([string]$name, [string]$case) {
    try { & $verify -PublishDir $temp.FullName }
    catch {
        if (-not $_.Exception.Message.Contains($name)) { throw }
        return
    }
    throw "Accepted $case offline scene $name"
}
try {
    $assetDir = Join-Path $temp.FullName 'Assets'
    New-Item -ItemType Directory -Path $assetDir | Out-Null
    Copy-Item -LiteralPath (Join-Path $source 'Assets\Focus') -Destination $assetDir -Recurse
    & $verify -PublishDir $temp.FullName

    $stale = Join-Path $assetDir 'Focus\stale.js'
    [IO.File]::WriteAllText($stale, 'removed')
    Assert-SceneRejected 'stale.js' 'extra'
    Remove-Item -LiteralPath $stale

    # BUG-376. A stale script can match the source length and timestamp.
    $viewer = Join-Path $assetDir 'Focus\viewer.js'
    $stamp = [IO.File]::GetLastWriteTimeUtc($viewer)
    $bytes = [IO.File]::ReadAllBytes($viewer)
    $bytes[-1] = $bytes[-1] -bxor 1
    [IO.File]::WriteAllBytes($viewer, $bytes)
    [IO.File]::SetLastWriteTimeUtc($viewer, $stamp)
    Assert-SceneRejected 'viewer.js' 'same-length'
    Copy-Item -LiteralPath (Join-Path $source 'Assets\Focus\viewer.js') -Destination $viewer -Force

    $sample = Join-Path $assetDir 'Focus\sea\water-4k.mp4'
    [IO.File]::WriteAllBytes($sample, [byte[]]@(0, 1))
    Assert-SceneRejected 'water-4k.mp4' 'truncated'
    Remove-Item -LiteralPath $sample
    Assert-SceneRejected 'water-4k.mp4' 'missing'
} finally {
    if ($temp.Parent.FullName -eq [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') -and
        $temp.Name.StartsWith('MelosSceneCheck-') -and -not ($temp.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $temp.FullName -Recurse -Force
    }
}
Write-Output 'Offline scene checks passed (full, same-length, truncated, missing).'
