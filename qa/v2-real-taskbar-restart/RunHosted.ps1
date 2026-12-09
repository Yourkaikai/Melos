[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or
    $env:GITHUB_REF -ne 'refs/heads/qa/melos-v2-real-taskbar-20261209') {throw 'Owned ephemeral GitHub Windows only'}
$root=Join-Path $env:RUNNER_TEMP 'melos-v2-real-restart'
$proof=Join-Path $env:RUNNER_TEMP 'melos-v2-real-restart-evidence'
$null=New-Item -ItemType Directory -Force $root,$proof
$os=Get-CimInstance Win32_OperatingSystem
[ordered]@{tag='87de4b108e848b898929a6796325bde43242093b';checkedOut=$env:GITHUB_SHA;productTree=(git rev-parse 'HEAD:src');os=$os.Caption;type=$os.ProductType;
  build=$os.BuildNumber;arch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()} |
  ConvertTo-Json -Compress | Tee-Object -FilePath (Join-Path $proof 'host.ndjson')
$explorer=Join-Path $env:WINDIR 'explorer.exe'
$sig=Get-AuthenticodeSignature -LiteralPath $explorer
if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Microsoft') {throw "Authenticity of the signed Explorer executable not proved: $($sig.Status)"}
$env:MELOS_QA_SHELL_VERIFIED=$explorer
$bundle=Join-Path $root 'Melos-V142-official.zip'
Invoke-WebRequest -TimeoutSec 85 -Uri 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' -OutFile $bundle
$sha=(Get-FileHash -LiteralPath $bundle -Algorithm SHA256).Hash
if ($sha -cne '61088A49A1DBB9D8907CC0CCF94961FA50F4C0C0455996EFD6DC8A6BCC9A20B2') {throw 'Official public portable package mismatch'}
$baseline=Join-Path $root 'v142'
Expand-Archive -LiteralPath $bundle -DestinationPath $baseline
$baselineExe=@(Get-ChildItem -Path $baseline -Filter AFMediaBar.exe -Recurse -File)
if($baselineExe.Count -ne 1){throw 'Expected exactly one official published package executable'}
$compiled=Join-Path $root 'c48-isolated'
dotnet publish src/AFMediaBar/AFMediaBar.csproj -c Release -r win-x64 --self-contained true -o $compiled
if($LASTEXITCODE){throw 'Expected taskbar-only candidate build failed'}
$probeDir=Join-Path $root 'audit'
dotnet build qa/v2-real-taskbar-restart/MelosRealShellRestartAudit.csproj -c Release -o $probeDir
if($LASTEXITCODE){throw 'Native shell restart and WPF proof build failed'}
$probe=Join-Path $probeDir 'MelosRealShellRestartAudit.exe'
function TestOne([string]$exe,[string]$variant) {
  $profile=Join-Path $root ('clean-profile-'+$variant)
  $null=New-Item -ItemType Directory -Force $profile
  $env:AFMEDIABAR_DATA_DIR=$profile
  $cfg=[ordered]@{schemaVersion=2;settings=@{taskbarBarEnabled=$true;taskbarBarAvoidIcons=$false;dynamicIslandEnabled=$false;lyricsEnabled=$false;launchAtStartup=$false}}
  $cfg|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
  $rule='Melos offline Explorer restart QA '+[Guid]::NewGuid().ToString('N')
  try{
    $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $exe -Profile Any -Action Block
    & $probe $exe $variant 2 | Tee-Object -FilePath (Join-Path $proof ($variant+'.ndjson'))
    return $LASTEXITCODE -eq 0
  }finally{
    Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue
  }
}
$first=@(TestOne $baselineExe[0].FullName 'original-v142')
$first|ForEach-Object{Write-Host $_}
$second=@(TestOne (Join-Path $compiled 'AFMediaBar.exe') 'isolated-c48')
$second|ForEach-Object{Write-Host $_}
if($first[-1] -ne $true -or $second[-1] -ne $true){throw 'Both packages did not complete two verified shell, visible rebind and actual click cycles; inspect exact blocked observations'}
