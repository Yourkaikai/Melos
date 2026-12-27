[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('\AV[0-9]+(?:\.[0-9]+){1,3}\z')][string]$Tag,
    [string]$ExpectedVersion,
    [string]$LocalInstaller,
    [ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ExpectedInstallerSha256,
    [long]$ExpectedInstallerSize,
    [ValidatePattern('\A(?:[A-Za-z0-9_][A-Za-z0-9_.-]*/)+[A-Za-z0-9_][A-Za-z0-9_.-]*\z')][string]$CnbRepository,
    [string]$OutputFile,
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
if (!$IsWindows) {
    throw 'Run this script with PowerShell 7 on Windows to verify the installer version resources.'
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$repository = 'Yourkaikai/Melos'
$releaseBase = "https://github.com/$repository/releases"
$pagesManifest = 'https://yourkaikai.github.io/Melos/latest.json'

function ConvertTo-ReleaseVersion([string]$VersionText) {
    if ($VersionText -cnotmatch '\A(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2,3}\z') {
        throw "Expected a numeric release version, got '$VersionText'."
    }
    $version = [version]$VersionText
    return [version]::new($version.Major, $version.Minor, $version.Build, [Math]::Max(0, $version.Revision))
}

function Invoke-Git {
    $result = & git -C $root @args
    if ($LASTEXITCODE -ne 0) {
        throw "git $($args[0]) failed (exit $LASTEXITCODE)."
    }
    return $result
}

function Test-InstallerRecord($Package, $ExpectedPackage) {
    return (
        $Package.url -ceq $ExpectedPackage.url -and
        $Package.sha256 -eq $ExpectedPackage.sha256 -and
        $Package.size -eq $ExpectedPackage.size
    )
}

function Publish-Manifest([string]$File, [version]$Version, $Package) {
    $paths = [ordered]@{ main = 'docs/latest.json'; 'gh-pages' = 'latest.json' }
    $text = [IO.File]::ReadAllText($File)
    $previousIndex = $env:GIT_INDEX_FILE
    $index = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
    try {
        # The temporary index changes only the manifest in each branch, without switching the checkout.
        $env:GIT_INDEX_FILE = $index
        $blob = Invoke-Git hash-object --no-filters -w -- $File
        for ($attempt = 1; $attempt -le 4; $attempt++) {
            Invoke-Git fetch --no-tags origin '+refs/heads/main:refs/remotes/origin/main' '+refs/heads/gh-pages:refs/remotes/origin/gh-pages' | Out-Host
            $updates = [System.Collections.Generic.List[string]]::new()
            $changed = $false
            foreach ($branch in $paths.Keys) {
                $parent = Invoke-Git rev-parse "refs/remotes/origin/$branch"
                $path = $paths[$branch]
                $previousText = ((Invoke-Git show "$($parent):$path") -join "`n") + "`n"
                $previous = ConvertFrom-Json -InputObject $previousText -AsHashtable
                if ($previous.product -cne 'melos' -or $previous.schemaVersion -ne 1) {
                    throw "Unexpected product or schema in origin/$($branch):$path."
                }
                $previousVersion = ConvertTo-ReleaseVersion $previous.version
                if ($previousVersion -gt $Version) {
                    Write-Host "Skipping $Tag because origin/$branch already advertises $($previous.version)."
                    return $false
                }
                if ($CnbRepository -and $previousVersion -ne $Version) {
                    throw "Publish the GitHub-only manifest for $Tag before enabling a mirror."
                }
                if ($previousVersion -eq $Version) {
                    $previousPackage = @($previous.packages | Where-Object { $_.url -ceq $Package.url })
                    if ($previousPackage.Count -ne 1 -or !(Test-InstallerRecord $previousPackage[0] $Package)) {
                        throw "origin/$branch advertises a different installer for $Tag. Publish a new version for changed packages."
                    }
                }
                $commit = $parent
                if ($previousText -cne $text) {
                    Invoke-Git read-tree $parent
                    Invoke-Git update-index --add --cacheinfo "100644,$blob,$path"
                    $tree = Invoke-Git write-tree
                    $commit = Invoke-Git commit-tree $tree -p $parent -m "Publish Melos $Tag update manifest"
                    $changed = $true
                }
                $updates.Add("$($commit):refs/heads/$branch")
            }
            if (!$changed) {
                Write-Host "Both release manifest branches already match $Tag."
                return $true
            }
            # The public fetch needs no credential. Git consults gh only for this push.
            $pushConfig = @()
            if ($env:GITHUB_ACTIONS -eq 'true' -and $env:GH_TOKEN) {
                $pushConfig = @('-c', 'credential.helper=', '-c', 'credential.https://github.com.helper=!gh auth git-credential')
            }
            & git -C $root @pushConfig push --atomic origin @updates | Out-Host
            if ($LASTEXITCODE -eq 0) {
                return $true
            }
            if ($attempt -lt 4) {
                Write-Warning 'The manifest push failed. Refreshing both branches before retrying.'
            }
        }
        throw 'Could not push the update manifest to main and gh-pages atomically.'
    } finally {
        $env:GIT_INDEX_FILE = $previousIndex
        [IO.File]::Delete($index)
    }
}

function Confirm-PagesManifest([version]$Version, [string]$ExpectedText) {
    $buildRequested = $false
    # Pages builds can queue behind a previous deployment. Allow five minutes of retries.
    $maxChecks = 31
    for ($attempt = 1; $attempt -le $maxChecks; $attempt++) {
        try {
            $response = Invoke-WebRequest -Uri $pagesManifest -Headers @{ 'Cache-Control' = 'no-cache' } -TimeoutSec 15
            $publishedText = $response.Content.Replace("`r", '')
            $published = $publishedText | ConvertFrom-Json -AsHashtable
            if ($publishedText -ceq $ExpectedText -or
                ($published.product -ceq 'melos' -and $published.schemaVersion -eq 1 -and
                    (ConvertTo-ReleaseVersion $published.version) -gt $Version)) {
                Write-Host "GitHub Pages is serving Melos $($published.version)."
                return
            }
        } catch {
            Write-Verbose "GitHub Pages check failed: $_"
        }
        if (!$buildRequested) {
            # Pushes made with the Actions token do not trigger legacy Pages builds.
            & gh api --method POST "repos/$repository/pages/builds" --silent
            if ($LASTEXITCODE -ne 0) {
                Write-Warning 'GitHub did not accept a Pages build request. Checking whether the branch deployment still starts.'
            }
            $buildRequested = $true
        }
        if ($attempt -lt $maxChecks) {
            Start-Sleep -Seconds 10
        }
    }
    throw "GitHub Pages has not served $Tag at $pagesManifest. The branch manifests are updated. Re-run with a Pages-enabled MELOS_PUBLISH_TOKEN or the maintainer's gh login."
}

$stage = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'update-release.json') -Raw | ConvertFrom-Json -AsHashtable
if ($stage.product -cne 'melos' -or $stage.schemaVersion -ne 1 -or
    $stage.Contains('packages') -or $stage.Contains('releasePageUrl') -or $stage.Contains('downloads')) {
    throw 'installer/update-release.json must contain schema 1 Melos metadata without release URLs or packages.'
}
$numericVersion = ConvertTo-ReleaseVersion $stage.version
$displayVersion = "V$($numericVersion.Major).$($numericVersion.Minor)"
if ($numericVersion.Revision -gt 0) {
    $displayVersion += ".$($numericVersion.Build).$($numericVersion.Revision)"
} elseif ($numericVersion.Build -gt 0) {
    $displayVersion += ".$($numericVersion.Build)"
}
if ($Tag -cne $displayVersion -or ($ExpectedVersion -and $stage.version -cne $ExpectedVersion)) {
    throw "installer/update-release.json version $($stage.version) does not match $Tag or the project version."
}

$assetName = "Melos-Setup-$Tag.exe"
$assetUrl = "$releaseBase/download/$Tag/$assetName"
$releaseUrl = "$releaseBase/tag/$Tag"
# Avoid the shared runner's anonymous API quota. Only the metadata request uses the Actions token.
$metadataHeaders = @{ Accept = 'application/vnd.github+json' }
if ($env:GITHUB_ACTIONS -eq 'true' -and $env:GH_TOKEN) {
    $metadataHeaders.Authorization = "Bearer $env:GH_TOKEN"
}
$release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/tags/$Tag" `
    -Headers $metadataHeaders -MaximumRedirection 0 -TimeoutSec 30 -MaximumRetryCount 3 -RetryIntervalSec 5
if ($release.tag_name -cne $Tag -or $release.draft -ne $false -or
    $release.prerelease -ne $false -or $release.html_url -cne $releaseUrl) {
    throw "$Tag must be a publicly available stable Melos release."
}
$matchingAssets = @($release.assets | Where-Object { $_.name -ceq $assetName })
if ($matchingAssets.Count -ne 1) {
    throw "$Tag must contain one $assetName."
}
$asset = $matchingAssets[0]
if ($asset.state -cne 'uploaded' -or $asset.browser_download_url -cne $assetUrl -or
    [long]$asset.size -le 0 -or $asset.digest -cnotmatch '\Asha256:([0-9a-f]{64})\z') {
    throw "$assetName must have an official download URL, a positive size, and a GitHub SHA-256 digest."
}
$assetSha256 = $Matches[1]
if ($LocalInstaller) {
    $localFile = Get-Item -LiteralPath $LocalInstaller
    $ExpectedInstallerSha256 = (Get-FileHash -LiteralPath $localFile.FullName -Algorithm SHA256).Hash
    $ExpectedInstallerSize = $localFile.Length
}
if ($ExpectedInstallerSha256 -or $ExpectedInstallerSize) {
    if (($ExpectedInstallerSha256 -and $ExpectedInstallerSha256 -ne $assetSha256) -or
        ($ExpectedInstallerSize -and $ExpectedInstallerSize -ne [long]$asset.size)) {
        throw "GitHub's installer size or SHA-256 differs from the local release package for $Tag."
    }
}

$downloadedFile = [IO.Path]::GetTempFileName()
$manifestFile = [IO.Path]::GetTempFileName()
try {
    # Use the public URL the client receives, with no token, and verify the downloaded bytes.
    Invoke-WebRequest -Uri $assetUrl -OutFile $downloadedFile -TimeoutSec 180 -MaximumRetryCount 3 -RetryIntervalSec 5
    $downloadedSize = (Get-Item -LiteralPath $downloadedFile).Length
    $downloadedHash = (Get-FileHash -LiteralPath $downloadedFile -Algorithm SHA256).Hash
    if ($downloadedSize -ne [long]$asset.size -or $downloadedHash -ne $assetSha256) {
        throw "The publicly downloaded $assetName does not match GitHub's size or SHA-256."
    }
    # Validate the PE resources using the same version fields as the installer build.
    $fileInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($downloadedFile)
    $fileVersion = [version]::new($fileInfo.FileMajorPart, $fileInfo.FileMinorPart, $fileInfo.FileBuildPart, $fileInfo.FilePrivatePart)
    $productName = ([string]$fileInfo.ProductName).TrimEnd()
    $productVersion = ([string]$fileInfo.ProductVersion).TrimEnd()
    if ($productName -cne 'Melos' -or $fileVersion -ne $numericVersion -or $productVersion -cne $Tag) {
        throw "$assetName identifies itself as '$productName' '$productVersion' / '$fileVersion'. Expected Melos '$Tag' / '$numericVersion'."
    }
    $package = [ordered]@{ url = $assetUrl; size = [long]$asset.size; sha256 = $assetSha256 }
    $stage['releasePageUrl'] = $releaseUrl
    $stage['packages'] = @($package)
    if ($CnbRepository) {
        # Only add a mirror after an independent, unauthenticated read of all
        # four files. Never use the mirror to choose the version, size or hash.
        $proof = & node (Join-Path $PSScriptRoot 'cnb-release.mjs') verify $Tag $CnbRepository
        if ($LASTEXITCODE -ne 0 -or !$proof) { throw 'CNB public read-back failed. Keeping the GitHub manifest.' }
        $mirror = ConvertFrom-Json -InputObject $proof -AsHashtable
        $prefix = "https://cnb.cool/$CnbRepository/-/releases/download/$Tag"
        $installerCopy = [ordered]@{ url = "$prefix/$assetName"; size = $package.size; sha256 = $package.sha256 }
        $portableName = "Melos-$Tag-win-x64.zip"
        $portable = @($release.assets | Where-Object { $_.name -ceq $portableName })
        if ($portable.Count -ne 1 -or $portable[0].state -cne 'uploaded' -or
            $portable[0].browser_download_url -cne "$releaseBase/download/$Tag/$portableName" -or
            [long]$portable[0].size -le 0 -or $portable[0].digest -cnotmatch '\Asha256:([0-9a-f]{64})\z') {
            throw 'The portable GitHub asset is missing or invalid.'
        }
        $portableCopy = [ordered]@{ url = "$prefix/$portableName"; size = [long]$portable[0].size; sha256 = $Matches[1] }
        if (!(Test-InstallerRecord $mirror.installer $installerCopy) -or !(Test-InstallerRecord $mirror.portable $portableCopy)) {
            throw 'Verified CNB links do not match the GitHub release.'
        }
        # Old clients sample the first four sources and expand GitHub in place.
        # Listing the copy first prevents the three proxies from crowding it out.
        $stage['packages'] = @($installerCopy, $package)
        $stage['downloads'] = [ordered]@{ portableMirror = $portableCopy }
    }
    $json = ((ConvertTo-Json -InputObject $stage -Depth 10 -WarningAction Stop) + "`n").Replace("`r", '')
    [IO.File]::WriteAllText($manifestFile, $json)
    if ($OutputFile) {
        $OutputFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputFile)
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($OutputFile))
    Copy-Item -LiteralPath $manifestFile -Destination $OutputFile
    }
    Write-Host "Verified $assetName ($downloadedSize bytes, SHA-256 $assetSha256)."
    if ($Publish -and (Publish-Manifest $manifestFile $numericVersion $package)) {
        Confirm-PagesManifest $numericVersion $json
    }
} finally {
    [IO.File]::Delete($downloadedFile)
    [IO.File]::Delete($manifestFile)
}
