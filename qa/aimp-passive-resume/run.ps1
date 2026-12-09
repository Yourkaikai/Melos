param([string]$Probe,[string]$Evidence,[switch]$Ui)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP){throw 'Use only isolated Github-hosted Windows runners'}
$tmp=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($tmp+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Evidence path outside runner temp'}
New-Item -ItemType Directory -Force -Path $Evidence|Out-Null
$work=Join-Path $tmp ('melos-aimp-passive-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work|Out-Null
$player=$null
$rule=$null
function Say([string]$text){Write-Host $text;Add-Content -LiteralPath (Join-Path $Evidence 'run.txt') -Value $text}
function Download([uri]$uri,[string]$dest,[string[]]$allowed) {
    $handler=[Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect=$false
    $http=[Net.Http.HttpClient]::new($handler); $http.Timeout=[TimeSpan]::FromSeconds(75)
    $http.DefaultRequestHeaders.UserAgent.ParseAdd('Melos-Player-Compatibility-CI/1.0')
    try {
        for($n=0; $n -lt 6; $n++) {
            if ($uri.Scheme -ne 'https' -or $uri.UserInfo -or $uri.Port -ne 443 -or $uri.DnsSafeHost -notin $allowed) {
                throw ('Refused nonofficial package host: '+$uri.DnsSafeHost)
            }
            $response=$http.GetAsync($uri,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            try {
                $status=[int]$response.StatusCode
                if ($status -ge 300 -and $status -lt 400 -and $response.Headers.Location) {
                    $uri=[Uri]::new($uri,$response.Headers.Location)
                    continue
                }
                $null=$response.EnsureSuccessStatusCode()
                $src=$response.Content.ReadAsStream()
                try {
                    $output=[IO.File]::Open($dest,[IO.FileMode]::Create)
                    try { $src.CopyTo($output) } finally { $output.Dispose() }
                } finally { $src.Dispose() }
                Say ('Downloaded from official HTTPS host '+$uri.DnsSafeHost+'; '+(Get-Item -LiteralPath $dest).Length+' bytes')
                return
            } finally { $response.Dispose() }
        }
        throw 'Too many redirects'
    } finally { $http.Dispose() }
}
function CheckHash([string]$file,[string]$want) {
    $hash=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if ($hash -ine $want) { throw "Digest mismatch for $([IO.Path]::GetFileName($file)): actual $hash" }
    Say "Pinned SHA-256 verified: $hash"
    return $hash
}

try {
    $os=Get-CimInstance Win32_OperatingSystem
    Say "$($os.Caption), $($os.BuildNumber), $([Runtime.InteropServices.RuntimeInformation]::OSArchitecture)"
    foreach($service in @('AudioEndpointBuilder','Audiosrv')){
        try{ Start-Service $service -ErrorAction Stop }catch{ Say "Audio service $service status $((Get-Service $service).Status)" }
    }
    $sdkZip=Join-Path $work 'aimp-official-sdk.zip'
    Download 'https://aimp.ru/?do=download.file&id=15' $sdkZip @('aimp.ru','www.aimp.ru')
    $null=CheckHash $sdkZip '5ecf7225f522a4c2de45b7b958d0edb4363b218caccfd141289bd5e675bb50d1'
    $sdk=Join-Path $work 'sdk'
    Expand-Archive -LiteralPath $sdkZip -DestinationPath $sdk
    $head=@(Get-ChildItem -LiteralPath $sdk -Recurse -File -Filter apiRemote.h)
    if($head.Count -ne 1){throw 'Expected a unique official Remote C++ SDK header'}
    $header=Get-Content -Raw -LiteralPath $head[0].FullName
    if($header -notmatch 'AIMP_RA_CMD_BASE\s*=\s*10\s*;'){throw 'SDK base unexpected'}
    foreach($cmd in @{PLAY=3; PLAYPAUSE=4; STOP=6}.GetEnumerator()){
        if($header -notmatch ('AIMP_RA_CMD_'+$cmd.Key+'\s*=\s*AIMP_RA_CMD_BASE\s*\+\s*'+$cmd.Value+'\s*;')){
            throw "SDK definition for $($cmd.Key) does not match the test"
        }
    }
    $pkg=Join-Path $work 'aimp-setup.exe'
    Download 'https://aimp.ru/?do=download.file&id=3' $pkg @('aimp.ru','www.aimp.ru')
    $null=CheckHash $pkg '715b781bd09e08c059ce0495a3a3f2ba540f35168c95cc1ec928f93340140e4b'
    $sig=Get-AuthenticodeSignature -LiteralPath $pkg
    if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'support@aimp\.ru') {throw 'Expected the original signed AIMP installer'}
    $dest=Join-Path $work 'aimp-app'
    $setup=Start-Process -FilePath $pkg -ArgumentList ('/AUTO="'+$dest+'" /SILENT') -PassThru
    if(!$setup.WaitForExit(120000) -or $setup.ExitCode -ne 0){ throw 'AIMP installer did not complete normally' }
    $exe=Join-Path $dest 'AIMP.exe'
    if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'AIMP was not installed in its isolated directory'}
    Say "Installed official AIMP $((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion)"
    $source=Join-Path $work 'source'
    & python (Join-Path $PSScriptRoot 'fixture.py') $source
    if($LASTEXITCODE){throw 'WAV fixture generation failed'}
    $wav=Join-Path $source 'MelosQA-Tone-Alpha.wav'
    $probeExe=(Resolve-Path -LiteralPath $Probe).Path
    $rule='Melos AIMP passive QA offline '+[guid]::NewGuid().ToString('N')
    # Only the test probe is blocked from external network; optional enrichment cannot leave the VM.
    $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $probeExe -Profile Any -Action Block
    $player=Start-Process -FilePath $exe -ArgumentList ('/ADD_PLAY "'+$wav+'"') -WorkingDirectory $dest -PassThru
    Start-Sleep -Seconds 2
    $modeArgs=@()
    if($Ui){
        $profile=Join-Path $work 'ui-profile'
        New-Item -ItemType Directory -Path $profile | Out-Null
        $env:AFMEDIABAR_DATA_DIR=$profile
        $modeArgs+= '--ui'
    }
    & $probeExe $player.Id $exe $wav @modeArgs | Tee-Object -FilePath (Join-Path $Evidence 'samples.ndjson')
    $code=$LASTEXITCODE
    if($code -eq 4){throw 'Reproduced stale Melos presentation despite genuine AIMP provider publication'}
    if($code -ne 0){throw "Probe did not establish the required measurement ($code)"}
} finally {
    if($player -and !$player.HasExited){$null=$player.CloseMainWindow(); if(!$player.WaitForExit(1500)){$player.Kill($true)}}
    if($rule){Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue}
}
