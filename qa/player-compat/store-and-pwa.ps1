param([ValidateSet('arc','apple','youtube')][string]$Target,[string]$Evidence,[string]$Probe)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP){throw 'Requires disposable Windows'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Invalid evidence location'}
$null=New-Item -ItemType Directory -Path $Evidence -Force
$work=Join-Path $root ('melos-store-'+$Target+'-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $work
$os=Get-CimInstance Win32_OperatingSystem
$test=[ordered]@{target=$Target;os=$os.Caption;build=$os.BuildNumber;arch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();stage='initial';data=$null;failure=$null}
try{
 switch($Target){
  'arc' {
   $test.stage='official HTTPS App Installer metadata'
   $uri='https://releases.arc.net/windows/prod/Arc.appinstaller'
   $manifest=Join-Path $work 'Arc.appinstaller'
   Invoke-WebRequest -Uri $uri -MaximumRedirection 0 -TimeoutSec 30 -OutFile $manifest
   [xml]$xml=Get-Content -LiteralPath $manifest -Raw
   $n=$xml.AppInstaller
   $package=$n.MainBundle;if(!$package){$package=$n.MainPackage}
   if(!$package -or !$package.Name -or !$package.Publisher){throw 'No package identity in official manifest'}
   if($package.Publisher -notmatch 'The Browser Company'){throw 'Unexpected publisher in manifest'}
   $test.data=[ordered]@{manifest=$uri;name=$package.Name;publisher=$package.Publisher;version=$package.Version;uri=$package.Uri}
   $test.stage='Windows verified App Installer package registration'
   Add-AppxPackage -AppInstallerFile $manifest -ErrorAction Stop
   $p=Get-AppxPackage -Name $package.Name;if(!$p){throw 'No registered package after install'}
   $a=(Get-AppxPackageManifest $p).Package.Applications.Application|Select-Object -First 1
   $test.data.registration=@{name=$p.Name;version=$p.Version.ToString();architecture=$p.Architecture.ToString();installed=$true}
   $test.stage='launch without entering credentials'
   Start-Process explorer.exe ('shell:AppsFolder\'+$p.PackageFamilyName+'!'+$a.Id)
   Start-Sleep -Seconds 7
   $test.data.windows=@(Get-Process -ErrorAction SilentlyContinue|Where-Object {$_.Path -and $_.Path.StartsWith($p.InstallLocation+'\',[StringComparison]::OrdinalIgnoreCase)}|ForEach-Object {$_.MainWindowTitle})
   $test.data.note='No sign-in, account creation, account bypass, or local playback. Official service limits new accounts and ends Dec. 22.'
  }
  'apple' {
   $test.stage='locate official Microsoft Store package'
   $test.data=[ordered]@{store='https://apps.microsoft.com/detail/9pfhdd62mxs1';product='9PFHDD62MXS1';package='AppleInc.AppleMusicWin'}
   $p=Get-AppxPackage -Name $test.data.package
   if(!$p){
    $wg=Get-Command winget.exe -ErrorAction SilentlyContinue
    if(!$wg){
      $test.stage='Microsoft documented App Installer / WinGet bootstrap for a clean Windows guest'
      $e=Join-Path $Evidence 'bootstrap-errors.txt';$o=Join-Path $Evidence 'bootstrap.txt'
      $cmd='$ErrorActionPreference="Stop"; $ProgressPreference="SilentlyContinue"; Install-PackageProvider -Name NuGet -Force | Out-Null; Install-Module Microsoft.WinGet.Client -Repository PSGallery -Scope CurrentUser -Force | Out-Null; Import-Module Microsoft.WinGet.Client; Repair-WinGetPackageManager -AllUsers'
      $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($cmd))
      $boot=Start-Process powershell.exe -ArgumentList ('-NoLogo -NoProfile -NonInteractive -EncodedCommand '+$encoded) -RedirectStandardOutput $o -RedirectStandardError $e -PassThru
      if(!$boot.WaitForExit(150000)){$boot.Kill($true);throw 'Official WinGet bootstrap did not settle in 150 seconds'}
      $boot.Refresh();$test.data.bootstrapExit=$boot.ExitCode
      Get-Content -LiteralPath $o | Select-Object -Last 24 | Write-Host
      Get-Content -LiteralPath $e | Select-Object -Last 24 | Write-Host
      $wg=Get-Command winget.exe -ErrorAction SilentlyContinue
      if(!$wg){
        $package=Get-AppxPackage -Name 'Microsoft.DesktopAppInstaller'
        if($package -and (Test-Path -LiteralPath (Join-Path $package.InstallLocation 'winget.exe') -PathType Leaf)){
          $wg=@{Source=(Join-Path $package.InstallLocation 'winget.exe')}
        }
      }
      if(!$wg){throw 'Official WinGet bootstrap did not expose a runnable registered App Installer'}
    }
    $test.stage='Microsoft Store native acquisition without credentials'
    $o=Join-Path $Evidence 'winget.txt';$e=Join-Path $Evidence 'winget-errors.txt'
    $job=Start-Process $wg.Source -ArgumentList 'install --id 9PFHDD62MXS1 --exact --source msstore --accept-source-agreements --accept-package-agreements --disable-interactivity' -RedirectStandardOutput $o -RedirectStandardError $e -PassThru
    if(!$job.WaitForExit(95000)){$job.Kill($true);throw 'Official Store CLI did not finish without interaction in 95 seconds'}
    $job.Refresh()
    $test.data.wingetExit=$job.ExitCode
    Get-Content -LiteralPath $o | Select-Object -Last 35 | Write-Host
    Get-Content -LiteralPath $e | Select-Object -Last 20 | Write-Host
    $p=Get-AppxPackage -Name $test.data.package
    if(!$p){throw 'No Apple Music package registered through the official no-account Store route'}
   }
   $test.stage='launch Microsoft Store Apple Music'
   $test.data.registration=@{name=$p.Name;version=$p.Version.ToString();architecture=$p.Architecture.ToString();publisher=$p.Publisher}
   if($p.PackageFamilyName -ne 'AppleInc.AppleMusicWin_nzyj5cx40ttqa' -or $p.Publisher -ne 'CN=5BD5593D-A41B-4F89-884E-B4F3E0FBAA75' -or $p.SignatureKind -ne 'Store'){throw "Unexpected Store identity: $($p.PackageFamilyName), $($p.SignatureKind)"}
   $test.data.registration.signature=$p.SignatureKind.ToString()
   $app=(Get-AppxPackageManifest $p).Package.Applications.Application|Select-Object -First 1
   Start-Process explorer.exe ('shell:AppsFolder\'+$p.PackageFamilyName+'!'+$app.Id)
   Start-Sleep -Seconds 9
   $proc=@(Get-Process -ErrorAction SilentlyContinue|Where-Object {$_.Path -and $_.Path.StartsWith($p.InstallLocation+'\',[StringComparison]::OrdinalIgnoreCase)})
   $test.data.windows=@($proc|ForEach-Object {$_.MainWindowTitle})
   if(!$proc.Count){throw 'Official Apple Music package installed but no owned process observed after launch'}
   $test.stage='official Apple Music desktop local WAV import and playback'
   $pfx=Join-Path $work 'local-media'
   & python (Join-Path $PSScriptRoot 'fixture.py') $pfx
   if($LASTEXITCODE){throw 'Cannot generate the synthetic local WAVs'}
   $wav=Join-Path $pfx 'MelosQA-Tone-Alpha.wav'
   $test.data.localMedia=& (Join-Path $PSScriptRoot 'apple-local.ps1') -Apps $proc -Wav $wav -Evidence $Evidence
   if($test.data.localMedia.playAttempted -and $Probe){
     $test.stage='read Windows SMTC and tagged Melos source after native Apple Music UI activation'
     $launch=Start-Process -FilePath (Resolve-Path -LiteralPath $Probe).Path -ArgumentList 'apple' -PassThru -RedirectStandardOutput (Join-Path $Evidence 'tagged-adapter.ndjson') -RedirectStandardError (Join-Path $Evidence 'tagged-adapter-errors.txt')
     if(!$launch.WaitForExit(95000)){$launch.Kill($true);throw 'Tagged adapter did not finish after 95 seconds'}
     Get-Content -LiteralPath (Join-Path $Evidence 'tagged-adapter.ndjson') | Write-Host
     $adapt=@(Get-Content (Join-Path $Evidence 'tagged-adapter.ndjson') | Where-Object {$_.StartsWith('{')} | ForEach-Object {$_|ConvertFrom-Json -AsHashtable} | Where-Object {$_.stage -eq 'result'})
     if($adapt.Count -eq 1){$test.data.sourceProbe=$adapt[0]}
   }
  }
  'youtube' {
   $test.stage='start stock signed Google Chrome with a new empty profile'
   $family=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
   $paths=@("$env:ProgramFiles\Google\Chrome\Application\chrome.exe","$family\Google\Chrome\Application\chrome.exe")
   $exe=$paths | Where-Object {Test-Path -LiteralPath $_ -PathType Leaf}|Select-Object -First 1
   if(!$exe){throw 'No stock Google Chrome on this Windows guest'}
   $signature=Get-AuthenticodeSignature -LiteralPath $exe
   if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Google LLC'){throw 'Stock Google publisher identity is not valid'}
   $profile=Join-Path $work 'empty-browser-profile'
   $arg='--no-first-run --no-default-browser-check --disable-background-networking --remote-debugging-port=0 --user-data-dir="'+$profile+'" https://music.youtube.com/'
   $chrome=Start-Process -FilePath $exe -ArgumentList $arg -PassThru
   try{
    $test.stage='inspect/try installing real YouTube Music web app in the disposable profile'
    $test.data=& node (Join-Path $PSScriptRoot 'youtube-pwa.mjs') $profile | Tee-Object -FilePath (Join-Path $Evidence 'pwa.json') | ConvertFrom-Json -AsHashtable
    if($LASTEXITCODE){throw 'Google Chrome PWA observation process failed'}
    if(!$test.data.installed -and $test.data.page.origin -eq 'https://music.youtube.com'){
      $test.data.publicMenu=& (Join-Path $PSScriptRoot 'youtube-menu.ps1') -Chrome $chrome
    }
   } finally {
    if(!$chrome.HasExited){$null=$chrome.CloseMainWindow();if(!$chrome.WaitForExit(3500)){$chrome.Kill($true)}}
   }
  }
 }
} catch {$test.failure=$_.Exception.Message}
$test|ConvertTo-Json -Depth 12|Tee-Object -FilePath (Join-Path $Evidence 'result.json')
