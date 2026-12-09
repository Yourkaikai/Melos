param(
    [Parameter(Mandatory)][string]$Probe,
    [Parameter(Mandatory)][string]$Evidence,
    [switch]$PanelStartup,
    [switch]$PanelProfile
)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'Only use a disposable, GitHub-hosted Windows session; never run on a normal desktop profile.'
}
$probePath=(Resolve-Path -LiteralPath $Probe).Path
$edge=[string](@(
    "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    "C:\Program Files\Microsoft\Edge\Application\msedge.exe"
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1)
if (!$edge) { throw 'Preinstalled Windows Edge was not found' }
$sig=Get-AuthenticodeSignature -LiteralPath $edge
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation') {
    throw 'Preinstalled Edge publisher signature could not be validated'
}
New-Item -ItemType Directory -Path $Evidence -Force | Out-Null
$root=Join-Path $env:RUNNER_TEMP ('native-idle-own-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
$netRule='Melos native idle QA ' + [guid]::NewGuid().ToString('N')
$ruleMade=$false
try {
    foreach ($service in @('AudioEndpointBuilder','Audiosrv')) {
        try { Start-Service -Name $service -ErrorAction Stop } catch {
            Write-Output "Audio service $service could not be started: $($_.Exception.GetType().Name)"
        }
    }
    $version=(Get-Item -LiteralPath $edge).VersionInfo
    $header=[ordered]@{
        edgeVersion=$version.FileVersion; edgeSha256=(Get-FileHash -LiteralPath $edge).Hash;
        signedByMicrosoft=$true; osVersion=[Environment]::OSVersion.Version.ToString();
        osArch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();
        audio=@(Get-Service -Name AudioEndpointBuilder,Audiosrv | Select-Object Name,@{Name='Status';Expression={[string]$_.Status}})
    }
    $header | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $Evidence 'host.json') -Encoding utf8NoBOM
    Write-Output ('NATIVE_IDLE_HOST ' + ($header | ConvertTo-Json -Depth 4 -Compress))
    $offlineMedia=Join-Path $root 'media'
    & python (Join-Path $PSScriptRoot 'fixture.py') $offlineMedia
    if ($LASTEXITCODE) { throw 'Could not generate local WAV' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'fixture.html') -Destination $offlineMedia
    $env:AFMEDIABAR_DATA_DIR=Join-Path $root 'ephemeral-melos-profile'
    # Restrict outbound network of the isolated probe; the loopback-only test uses a fresh player profile.
    New-NetFirewallRule -DisplayName $netRule -Direction Outbound -Program $probePath -Profile Any -Action Block | Out-Null
    $ruleMade=$true
    $node=(Get-Command node -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $scriptFile=Join-Path $PSScriptRoot 'edge-fixture.mjs'
    if ($PanelProfile) {
        $toolFolder=Join-Path $root 'trace-tool'
        dotnet tool install dotnet-trace --tool-path $toolFolder --version 10.0.750501 --source https://api.nuget.org/v3/index.json
        if ($LASTEXITCODE) { throw 'Could not install the pinned Microsoft dotnet-trace' }
        $tracer=Join-Path $toolFolder 'dotnet-trace.exe'
        $path=Join-Path $root 'open.nettrace'
        $stats=Join-Path $Evidence 'traced-process.ndjson'
        & $tracer collect --profile 'dotnet-sampled-thread-time,dotnet-common' --format Speedscope --output $path             --show-child-io -- $probePath $edge $node $scriptFile $root $stats cold
        if ($LASTEXITCODE) { throw 'QA-only stack recorder did not complete' }
        $s=Get-ChildItem -LiteralPath $root -File -Filter '*.speedscope.json'
        if (@($s).Count -ne 1) { throw 'Expected exactly one resolved managed stack export' }
        $last=Get-Content -LiteralPath $stats -Tail 1 | ConvertFrom-Json
        if ($last.stage -ne 'result' -or $last.data.conditionCoverage -ne 'complete') { throw 'Traced child did not verify complete native panel path' }
        & python (Join-Path $PSScriptRoot '../panel-open-attribution/analyze_stacks.py') $s.FullName (Join-Path $Evidence 'stack-attribution.json')
        if ($LASTEXITCODE) { throw 'Trace did not contain enough usable named panel frames' }
    } elseif (!$PanelStartup) {
        & $probePath $edge $node $scriptFile $root (Join-Path $Evidence 'measurement.ndjson') |
            Tee-Object -FilePath (Join-Path $Evidence 'summary.ndjson')
        $code=$LASTEXITCODE
        if ($code -ne 0) { throw "Native idle probe did not finish (exit=$code); check the measurement scope and log, not a performance pass." }
    } else {
        # Alternate process-cold variants on the same image, tempering OS/file-cache order.
        $k=0
        $outcomes=[Collections.Generic.List[object]]::new()
        foreach ($kind in @('cold','template-warm','template-warm','cold','cold','template-warm')) {
            $k++
            $key='{0:D2}-{1}' -f $k,$kind
            $env:AFMEDIABAR_DATA_DIR=Join-Path $root ('settings-'+$key)
            $at=[Diagnostics.Stopwatch]::StartNew()
            & $probePath $edge $node $scriptFile $root (Join-Path $Evidence ($key+'.ndjson')) $kind
            $exit=$LASTEXITCODE
            $outcomes.Add(@{key=$key;kind=$kind;exit=$exit;supervisorElapsedMs=$at.Elapsed.TotalMilliseconds})
            if ($exit -ne 0) { Write-Output "Panel experiment $key inconclusive or failed with exit $exit; proceed with independent runs." }
        }
        $outcomes | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $Evidence 'outcomes.json') -Encoding utf8NoBOM
        if (@($outcomes|Where-Object {$_.exit -ne 0}).Count -gt 0) { throw 'Some individual panel runs failed; analyze complete runs only.' }
    }
} finally {
    if ($ruleMade) { Remove-NetFirewallRule -DisplayName $netRule -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
