param([Parameter(Mandatory=$true)][string]$Evidence,[switch]$AuditDriver)
$ErrorActionPreference='Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true' -or
    $env:GITHUB_REF -cne 'refs/heads/qa/real-playback-endpoint-20261209' -or !(Test-Path $env:RUNNER_TEMP)) {throw 'Disposable Windows QA only'}
$work=Join-Path $env:RUNNER_TEMP 'melos-real-audio-work'
$null=New-Item -ItemType Directory -Force $Evidence,$work
$out=Join-Path $Evidence 'endpoint.txt'
function Log($line) { $line | Out-Host; $line | Out-File -LiteralPath $out -Append -Encoding utf8 }
Log ('HOST '+([Runtime.InteropServices.RuntimeInformation]::OSArchitecture)+' '+[Environment]::OSVersion.VersionString+' session='+((Get-Process -Id $PID).SessionId))
foreach ($service in @('AudioEndpointBuilder','Audiosrv')) {
    $state=Get-Service $service
    Log ("stock service {0}: {1}/{2}" -f $service,$state.StartType,$state.Status)
    # A normal installed service may be started; a disabled service is not reconfigured.
    if($state.Status -ne 'Running' -and $state.StartType -ne 'Disabled') {
        try {Start-Service $service; Log ('started stock audio service '+$service)} catch {Log ('stock start unavailable: '+$_.Exception.Message)}
    }
}
Log ('stock PnP endpoint count: '+@(Get-PnpDevice -Class AudioEndpoint -PresentOnly -ErrorAction SilentlyContinue).Count)
& python 'qa/player-compat/fixture.py' (Join-Path $work 'wav')
if($LASTEXITCODE){throw 'Synthetic WAV creation failed'}
& dotnet build 'qa/real-playback-endpoint/AudioWitness/AudioWitness.csproj' -c Release -o (Join-Path $work 'bin')
if($LASTEXITCODE){throw 'Audio witness build failed'}
$bin=Join-Path $work 'bin/MelosQaAudioWitness.dll'
$a=Join-Path $work 'wav/MelosQA-Tone-Alpha.wav'
$b=Join-Path $work 'wav/MelosQA-Tone-Beta.wav'
& dotnet $bin selftest $a $b | ForEach-Object {Log $_}
$status=$LASTEXITCODE
Log ("STOCK_WAV_RESULT_CODE=$status (0=PCM confirmed; 23=no active default render endpoint; 24=PCM check failed; 25=setup/capture error)")
if ($status -eq 0 -or !$AuditDriver) {exit 0}

# Read-only preflight against the current direct link on the vendor's own product page.
# Extract into runner temp for signature inspection. Do not install, stage drivers, or change trust.
$uri='https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip'
$zip=Join-Path $work 'vendor.zip'
try {
    $reply=Invoke-WebRequest -Uri $uri -MaximumRedirection 0 -TimeoutSec 35 -OutFile $zip -PassThru
    $length=(Get-Item $zip).Length
    if($reply.StatusCode -ne 200 -or $length -lt 100kb -or $length -gt 5mb){throw 'Unexpected direct vendor response or archive size'}
    Log ("VENDOR_READ_ONLY origin=$uri bytes=$length sha256="+(Get-FileHash $zip -Algorithm SHA256).Hash)
    $directory=Join-Path $work 'vendor'
    Expand-Archive -LiteralPath $zip -DestinationPath $directory
    foreach ($file in (Get-ChildItem $directory -Recurse -File | Sort-Object FullName)) {
        $rel=[IO.Path]::GetRelativePath($directory,$file.FullName)
        if($file.Extension -notin '.cat','.sys','.exe','.inf'){ continue }
        if($file.Extension -eq '.inf'){
            $interesting=@(Select-String -LiteralPath $file.FullName -Pattern '^\s*(CatalogFile|Provider|DriverVer|CopyFiles|SourceDisksFiles)|NT(amd64|arm64)|VBAudioVAC' | ForEach-Object {$_.Line.Trim()})
            Log ("VENDOR_INF $rel :: "+($interesting -join ' | '))
        } else {
            $sig=Get-AuthenticodeSignature -LiteralPath $file.FullName
            Log ("VENDOR_SIG $rel :: "+$sig.Status+' :: '+$sig.SignerCertificate.Subject)
        }
    }
} catch {Log ('VENDOR_PREFLIGHT_NOT_READY: '+$_.Exception.Message)}
exit 0
