[CmdletBinding()]
param([Parameter(Mandatory)][string]$Evidence, [string]$CandidateExe)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {throw 'Disposable hosted Windows only'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Evidence must be within runner temp'}
$null=New-Item -ItemType Directory -Force $Evidence
$work=Join-Path $root 'real-explorer-taskbar-qa'
$null=New-Item -ItemType Directory -Force $work
$tag='87de4b108e848b898929a6796325bde43242093b'
$os=Get-CimInstance Win32_OperatingSystem
$facts=[ordered]@{os=$os.Caption; build=$os.BuildNumber; architecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();
  session=(Get-Process -Id $PID).SessionId; interactive=[Environment]::UserInteractive; exactTag=$tag}
$facts | ConvertTo-Json -Compress | Tee-Object -FilePath (Join-Path $Evidence 'host.json')
$zip=Join-Path $work 'Melos-V1.4.2-win-x64.zip'
Invoke-WebRequest -Uri 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' -OutFile $zip -TimeoutSec 65
$fixed='61088A49A1DBB9D8907CC0CCF94961FA50F4C0C0455996EFD6DC8A6BCC9A20B2'
if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -cne $fixed){throw 'Exact original published V1.4.2 zip verification failed'}
$distribution=Join-Path $work 'official-v142'
Expand-Archive -LiteralPath $zip -DestinationPath $distribution
$app=@(Get-ChildItem -LiteralPath $distribution -Filter AFMediaBar.exe -Recurse -File)
if($app.Count -ne 1){throw 'The official verified distribution did not contain one app'}
dotnet build qa/taskbar-autohide-shell/ShellAutoHideAudit.csproj -c Release -o (Join-Path $work 'probe')
if($LASTEXITCODE){throw 'Native audit build failed'}
$probe=Join-Path $work 'probe/MelosShellAutoHideAudit.exe'
function Case([string]$label,[string]$exe,[bool]$avoid){
    $profile=Join-Path $work ('profile-'+$label)
    $null=New-Item -ItemType Directory -Force $profile
    $env:AFMEDIABAR_DATA_DIR=$profile
    $settings=@{schemaVersion=2;settings=@{taskbarBarEnabled=$true;taskbarBarAvoidIcons=$avoid;dynamicIslandEnabled=$false;lyricsEnabled=$false}}
    $settings|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
    $rule='Melos Shell QA offline '+[guid]::NewGuid().ToString('N')
    try {
        $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $exe -Profile Any -Action Block
        & $probe $exe 10 $label | Tee-Object -FilePath (Join-Path $Evidence ($label+'.ndjson'))
        if($LASTEXITCODE){throw "Genuine auto-hide audit rejected the environment for $label"}
    } finally {
        Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue
    }
}
Case 'official-v142-default-avoid-icons' $app[0].FullName $true
Case 'official-v142-avoid-icons-off' $app[0].FullName $false
if($CandidateExe){
    $candidate=(Resolve-Path -LiteralPath $CandidateExe).Path
    Case 'candidate-default-avoid-icons' $candidate $true
    Case 'candidate-avoid-icons-off' $candidate $false
}
