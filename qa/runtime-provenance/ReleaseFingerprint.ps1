param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REF -ne 'refs/heads/qa/melos-release-runtime-fingerprint-20261209' -or ![Environment]::UserInteractive -or (Get-Process -Id $PID).SessionId -eq 0){
    throw 'Disposable interactive runner evidence only.'
}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(!([IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase))){throw 'Evidence needs runner scratch.'}
$lab=Join-Path $root ('melos-issued-runtime-'+[guid]::NewGuid().ToString('n'))
$null=New-Item -ItemType Directory -Path $lab,$Evidence -Force
function Record($key,$value){$line=$key+' '+($value|ConvertTo-Json -Depth 10 -Compress);Write-Host $line;Add-Content -LiteralPath (Join-Path $Evidence 'runtime-provenance.txt') -Value $line}
function GetExact($url,$f,$algo,$digest) {
    Invoke-WebRequest -Uri $url -OutFile $f -TimeoutSec 150
    $got=(Get-FileHash -LiteralPath $f -Algorithm $algo).Hash
    if($got -ine $digest){throw ('Refuse wrong asset bytes '+(Split-Path $f -Leaf))}
    Record 'VERIFIED_ASSET' @{name=(Split-Path $f -Leaf);algo=$algo;hash=$got;bytes=(Get-Item -LiteralPath $f).Length}
}
function DescribePE($f){
    $sig=Get-AuthenticodeSignature -LiteralPath $f
    $fi=Get-Item -LiteralPath $f
    $s=& python 'qa/runtime-provenance/pe-metadata.py' $f
    if($LASTEXITCODE){throw ('PE metadata not established for '+$fi.Name)}
    $vendor=if($sig.SignerCertificate){$sig.SignerCertificate.Subject}else{$null}
    $p=$s|ConvertFrom-Json
    return @{file=$fi.Name;version=$fi.VersionInfo.FileVersion;product=$fi.VersionInfo.ProductVersion;
      sha256=(Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash;signature=[string]$sig.Status;publisher=$vendor;pe=$p}
}
$rules=@()
$children=@()
try {
    $release='https://github.com/Yourkaikai/Melos/releases/download/V1.4.2'
    $zip=Join-Path $lab 'Melos-V1.4.2-win-x64.zip'
    $setup=Join-Path $lab 'Melos-Setup-V1.4.2.exe'
    $ms=Join-Path $lab 'dotnet-runtime-10.0.16-win-x64.zip'
    $msHost=Join-Path $lab 'dotnet-apphost-pack-10.0.16-win-x64.zip'
    GetExact "$release/Melos-V1.4.2-win-x64.zip" $zip SHA256 '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
    GetExact "$release/Melos-Setup-V1.4.2.exe" $setup SHA256 '5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1'
    GetExact 'https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/dotnet-runtime-10.0.16-win-x64.zip' $ms SHA512 '49d59abed15d08c1369a9b8b4441dc472ef95a915d38c0c1090d0b2d6b5fa9e430cf4e6a410629afeab54dac4b3b0d102ebcdc07ae3930f5954dcf8fe0c30858'
    GetExact 'https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/dotnet-apphost-pack-10.0.16-win-x64.zip' $msHost SHA512 'fbf4ee9717fbad39cd5da8c6ba2fe13279fb1df0c726e24b596a4ec3bc9a9019d30d3fa9809f0eb70610670b0a94d8378a4d4a5b679e988b9eaf806244fb88e5'
    $hstdir=Join-Path $lab 'officialMicrosoftHost'
    Expand-Archive -LiteralPath $msHost -DestinationPath $hstdir
    $portableRoot=Join-Path $lab 'portable';$msRoot=Join-Path $lab 'officialMicrosoftRuntime';$installedRoot=Join-Path $lab 'installedCase'
    Expand-Archive -LiteralPath $zip -DestinationPath $portableRoot
    Expand-Archive -LiteralPath $ms -DestinationPath $msRoot
    $portable=(Get-ChildItem -LiteralPath $portableRoot -Filter AFMediaBar.exe -Recurse -File | Select-Object -First 1).FullName
    $vp=Split-Path $portable -Parent
    $baseline=Join-Path $msRoot 'shared\Microsoft.NETCore.App\10.0.16\coreclr.dll'
    $f1=DescribePE $baseline
    Record 'MICROSOFT_CORECLR_RAW' $f1
    if($f1.signature -ne 'Valid' -or $f1.publisher -notmatch 'Microsoft'){throw 'Microsoft .NET standalone core runtime could not be verified successfully.'}
    $appPe=DescribePE $portable
    Record 'PORTABLE_EXE_NATIVE_IMAGE' $appPe
    Record 'PORTABLE_IMMEDIATE_NATIVE_NAMES' @(Get-ChildItem -LiteralPath $vp -File | Where-Object Extension -ieq '.dll' | Select-Object -ExpandProperty Name)
    $parts=@(foreach($h in (Get-ChildItem -LiteralPath $hstdir -Filter '*.exe' -File -Recurse | Where-Object Name -in @('singlefilehost.exe','apphost.exe','dotnet.exe'))){
        $m=DescribePE $h.FullName
        Record 'MICROSOFT_OFFICIAL_HOST_METADATA' $m
        $mainText=@($appPe.pe.sections|Where-Object name -eq '.text')[0]
        $referenceText=@($m.pe.sections|Where-Object name -eq '.text')[0]
        @{template=$m.file;templateSignature=$m.signature;templateSigner=$m.publisher;templateVersion=$m.version;
          samePdb=($m.pe.pdb[0].guid -eq $appPe.pe.pdb[0].guid -and $m.pe.pdb[0].age -eq $appPe.pe.pdb[0].age);
          sameCodeRva=($mainText.rva -eq $referenceText.rva);
          byteIdenticalText=($mainText.sectionSHA256 -eq $referenceText.sectionSHA256)}
    })
    Record 'OFFICIAL_HOST_COMPARISON' $parts
    $bundle=& python 'qa/runtime-provenance/bundle-report.py' $portable
    if($LASTEXITCODE){throw 'Validated official bundle manifest could not be parsed.'}
    Record 'SHIPPED_BUNDLE_LAYOUT' ($bundle|ConvertFrom-Json)
    $hasCore=(Test-Path -LiteralPath (Join-Path $vp 'coreclr.dll'))
    if($hasCore){
        $f2=DescribePE (Join-Path $vp 'coreclr.dll')
        Record 'MELOS_PORTABLE_CORECLR_RAW' $f2
        Record 'PEER_RUNTIME_COMPARE' @{coreclr=($f1.sha256 -eq $f2.sha256)}
    }
    $msjit=Join-Path (Split-Path $baseline) 'clrjit.dll';$ownjit=Join-Path $vp 'clrjit.dll'
    if(Test-Path -LiteralPath $ownjit){Record 'CODE_GENERATOR_SIBLING' @{sameMicrosoft16Bytes=((Get-FileHash $msjit).Hash -eq (Get-FileHash $ownjit).Hash);own=DescribePE $ownjit}}
    $sid='Melos Runtime Readback Offline '+[guid]::NewGuid().ToString('n')
    $null=New-NetFirewallRule -DisplayName $sid -Direction Outbound -Program $setup -Action Block -Profile Any
    $rules+=@($sid)
    $opt='/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /DIR="'+$installedRoot+'" /LOG="'+(Join-Path $lab 'Setup.txt')+'"'
    $fix=Start-Process -FilePath $setup -ArgumentList $opt -PassThru
    $children+=@($fix)
    if(!$fix.WaitForExit(90000) -or $fix.ExitCode -ne 0){throw 'Formal V1.4.2 Setup did not complete in its own sandbox.'}
    $installed=Join-Path $installedRoot 'AFMediaBar.exe'
    if(Test-Path -LiteralPath (Join-Path $installedRoot 'coreclr.dll')){
        $f3=DescribePE (Join-Path $installedRoot 'coreclr.dll')
        Record 'MELOS_SETUP_CORECLR_RAW' $f3
    }
    $components=@(foreach($name in @('AFMediaBar.exe','coreclr.dll','clrjit.dll','clrjitilc.dll','clrcompression.dll','hostfxr.dll','hostpolicy.dll','PresentationNative_cor3.dll','wpfgfx_cor3.dll','PenImc_cor3.dll','D3DCompiler_47_cor3.dll','WebView2Loader.dll')){
       $p=Join-Path $vp $name;$s=Join-Path $installedRoot $name
       if((Test-Path -LiteralPath $p -PathType Leaf) -or (Test-Path -LiteralPath $s -PathType Leaf)){
          @{name=$name;both=((Test-Path -LiteralPath $p -PathType Leaf) -and (Test-Path -LiteralPath $s -PathType Leaf));
             same=((Test-Path -LiteralPath $p -PathType Leaf) -and (Test-Path -LiteralPath $s -PathType Leaf) -and
                     (Get-FileHash -LiteralPath $p).Hash -eq (Get-FileHash -LiteralPath $s).Hash)}
       }
    })
    Record 'EXACT_SETUP_ZIP_COMPARISON' $components
    if((Get-FileHash -LiteralPath $portable).Hash -ne (Get-FileHash -LiteralPath $installed).Hash){throw 'Both official pathways did not expose the same native image.'}
    foreach($binary in @($portable,$installed)){
      $mode=if($binary -eq $portable){'portable'}else{'installed'}
      $profile=Join-Path $lab ('profile-'+$mode)
      $null=New-Item -ItemType Directory -Path $profile
      '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"update":{"autoCheckEnabled":false,"lastSeenVersion":"V1.4.2"}}}' | Set-Content (Join-Path $profile 'settings.json') -Encoding utf8
      $owner='Melos Runtime Readback Offline '+[guid]::NewGuid().ToString('n')
      $null=New-NetFirewallRule -DisplayName $owner -Direction Outbound -Program $binary -Action Block -Profile Any
      $rules+=@($owner)
      $env:AFMEDIABAR_DATA_DIR=$profile
      $app=Start-Process -FilePath $binary -ArgumentList '--startup' -WorkingDirectory (Split-Path $binary) -PassThru
      $children+=@($app)
      $actual=$null
      $until=[DateTime]::UtcNow.AddSeconds(15)
      do {
          Start-Sleep -Milliseconds 220
          $app.Refresh()
          if($app.HasExited){break}
          $actual=@($app.Modules|Where-Object {$_.ModuleName -ieq 'coreclr.dll'}|Select-Object -First 1)[0]
      }while((-not (Test-Path (Join-Path $profile 'logs\app.log'))) -and [DateTime]::UtcNow -lt $until)
      $app.Refresh()
      $os=Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
      Record 'REAL_LOADED_CORECLR' @{pathKind=$mode;windowsBuild="$($os.CurrentBuild).$($os.UBR)";source=[string]$os.InstallationType;alive=!$app.HasExited;
       loadedNearApp=($null -ne $actual -and $actual.FileName -ieq (Join-Path (Split-Path $binary) 'coreclr.dll'));
       loadedFileVersion=if($actual){$actual.FileVersionInfo.FileVersion}else{$null};
       loadedImageSize=if($actual){$actual.ModuleMemorySize}else{$null};
       actualNativeModules=if(!$app.HasExited){@($app.Modules | Where-Object {$_.ModuleName -match '^(AFMediaBar\.exe|coreclr\.dll|clrjit\.dll|clrgc\.dll|hostfxr\.dll|hostpolicy\.dll)
       appLog=(Test-Path (Join-Path $profile 'logs\app.log'));crashLog=(Test-Path (Join-Path $profile 'logs\crash.log'))}
      if(!$app.HasExited){$app.Kill($true);[void]$app.WaitForExit(3500)}
    }
}catch{Record 'PROBE_INCONCLUSIVE' $_.Exception.Message;throw}
finally {
    foreach($p in $children){if($p){try {if(!$p.HasExited){$p.Kill($true);[void]$p.WaitForExit(1500)}}catch{}finally{$p.Dispose()}}}
    foreach($r in $rules){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
} |
         ForEach-Object {@{name=$_.ModuleName;version=$_.FileVersionInfo.FileVersion;besideOwnExecutable=((Split-Path $_.FileName -Parent) -ieq (Split-Path $binary));inWindowsSystem=$_.FileName.StartsWith($env:windir,[StringComparison]::OrdinalIgnoreCase)}})}else{@()};
       appLog=(Test-Path (Join-Path $profile 'logs\app.log'));crashLog=(Test-Path (Join-Path $profile 'logs\crash.log'))}
      if(!$app.HasExited){$app.Kill($true);[void]$app.WaitForExit(3500)}
    }
}catch{Record 'PROBE_INCONCLUSIVE' $_.Exception.Message;throw}
finally {
    foreach($p in $children){if($p){try {if(!$p.HasExited){$p.Kill($true);[void]$p.WaitForExit(1500)}}catch{}finally{$p.Dispose()}}}
    foreach($r in $rules){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
