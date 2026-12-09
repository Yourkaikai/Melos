param([Parameter(Mandatory)][ValidateSet('kugou','kuwo')][string]$Player,
      [Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
   $env:GITHUB_REF -cne 'refs/heads/qa/melos-kugou-kuwo-native-20261209' -or
   ![Environment]::UserInteractive -or (Get-Process -Id $PID).SessionId -eq 0) {throw 'Exact disposable interactive GitHub-hosted QA branch only'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Evidence must be within runner temp'}
$null=New-Item -ItemType Directory -Path $Evidence -Force
$work=Join-Path $root ('kakwa-work-'+$Player)
$null=New-Item -ItemType Directory -Path $work
$children=[Collections.Generic.List[Diagnostics.Process]]::new()
$rules=[Collections.Generic.List[string]]::new()
$session=(Get-Process -Id $PID).SessionId
$setup=$null;$app=$null
$summary=[ordered]@{
  player=$Player; host=(Get-CimInstance Win32_OperatingSystem).Caption; build=[Environment]::OSVersion.Version.ToString();
  architecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();
  originalRelease='V1.4.2'; ref=$env:GITHUB_SHA; audioEndpoint=$null; origin=$null;
  setup=$null; client=$null; sourcePositive=$null; releasedMelos=$null; blocker=$null
}
function Say([string]$s) { Write-Host $s; Add-Content -LiteralPath (Join-Path $Evidence 'raw.txt') -Value $s }
function Record([string]$kind,$v) { Say ($kind+' '+($v|ConvertTo-Json -Depth 11 -Compress)) }
function Quote([string]$p) { '"'+$p+'"' }
if($Player -eq 'kugou'){
  $vendor=[ordered]@{page='https://download.kugou.com/pc.html';uri='https://download.kugou.com/dl/kugou_pc';
    hosts=@('download.kugou.com','.kugou.com','.kgimg.com','pcpackagebssdlbigapk.cosama.cn');
    cert='(?i)(?:CN|O)\s*=\s*"?Guangzhou KuGou Computer Technology Co\.,\s*Ltd\.'; names=@('KuGou.exe','KuGouMusic.exe','KGMusic.exe')}
}else{
  $vendor=[ordered]@{page='https://www.kuwo.cn/static/page/downloadPage/index.html';uri='https://down.kuwo.cn/mbox/KwMusicSetup_bd.exe';
    hosts=@('down.kuwo.cn','.kuwo.cn'); cert='(?i)(?:CN|O)\s*=\s*"?BEIJING KUWO TECHNOLOGY CO\.,\s*LTD\.';names=@('KwMusic.exe')}
}
function Signature([string]$path,[string]$pattern){
  $sig=Get-AuthenticodeSignature -LiteralPath $path
  $subject=if($sig.SignerCertificate){$sig.SignerCertificate.Subject}else{''}
  $result=[ordered]@{status=[string]$sig.Status; subject=$subject; sha256=(Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash;
                     bytes=(Get-Item -LiteralPath $path).Length; fileVersion=(Get-Item -LiteralPath $path).VersionInfo.FileVersion}
  Record 'SIGNATURE' $result
  if($sig.Status -ne 'Valid' -or $subject -notmatch $pattern){throw 'Invalid/unexpected Authenticode signer: executable will not start'}
  return $result
}
function Download([uri]$uri,[string]$dest,[string[]]$allow){
  $h=[Net.Http.HttpClientHandler]::new();$h.AllowAutoRedirect=$false;$c=[Net.Http.HttpClient]::new($h);$c.Timeout=[TimeSpan]::FromSeconds(120)
  $c.DefaultRequestHeaders.UserAgent.ParseAdd('Melos-Local-Playback-QA/1.0')
  try{
    for($i=0;$i -lt 7;$i++){
      $dns=$uri.DnsSafeHost
      $allowed=@($allow|Where-Object { if($_.StartsWith('.')){$dns.EndsWith($_,[StringComparison]::OrdinalIgnoreCase)}else{$dns -ieq $_} }).Count -gt 0
      if(!$allowed -or $uri.Scheme -cne 'https' -or $uri.UserInfo -or !$uri.IsDefaultPort){throw ('Refused package host: '+$dns)}
      Say ('HTTPS '+$dns+$uri.AbsolutePath)
      $r=$c.GetAsync($uri,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
      try{
        if([int]$r.StatusCode -ge 300 -and [int]$r.StatusCode -lt 400 -and $r.Headers.Location){
          $uri=[Uri]::new($uri,$r.Headers.Location);continue
        }
        $null=$r.EnsureSuccessStatusCode()
        $stream=$r.Content.ReadAsStream()
        try{
          $o=[IO.File]::Open($dest,[IO.FileMode]::CreateNew)
          try{$stream.CopyTo($o)}finally{$o.Dispose()}
        }finally{$stream.Dispose()}
        return [string]($uri.GetLeftPart([UriPartial]::Path))
      }finally{$r.Dispose()}
    }
    throw 'Official download redirect chain exceeded limit'
  }finally{$c.Dispose()}
}
function RestrictOutbound([string]$exe){
  # A scoped block only for this executable on the throwaway VM; it does not weaken a Windows protection.
  $rule='Melos original player local QA '+[guid]::NewGuid().ToString('N')
  $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $exe -Profile Any -Action Block
  $rules.Add($rule)
}
function StartOwned([string]$exe,[string]$arg=''){
  $s=@{FilePath=$exe;WorkingDirectory=(Split-Path -Parent $exe);PassThru=$true}
  if($arg){$s.ArgumentList=$arg}
  $p=Start-Process @s;$children.Add($p);return $p
}
function CloseOwned([Diagnostics.Process]$p){
  if(!$p){return}
  try{if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(1200)){$p.Kill($true);$null=$p.WaitForExit(2500)}}}catch{}
}
Add-Type -Path (Join-Path $PSScriptRoot 'WinApi.cs')
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing.Common,System.Windows.Forms
function SaveWindow([IntPtr]$hwnd,[string]$name,$bounds){
  try{
    $area=[Drawing.Rectangle]::FromLTRB($bounds.Left,$bounds.Top,$bounds.Right,$bounds.Bottom)
    $area.Intersect([Windows.Forms.SystemInformation]::VirtualScreen)
    if($area.Width -lt 20 -or $area.Height -lt 20 -or $area.Width -gt 1900 -or $area.Height -gt 1300){return $null}
    $img=[Drawing.Bitmap]::new($area.Width,$area.Height)
    try{
      $g=[Drawing.Graphics]::FromImage($img)
      try{$g.CopyFromScreen($area.X,$area.Y,0,0,$area.Size)}finally{$g.Dispose()}
      $file=$name+'.png';$img.Save((Join-Path $Evidence $file),[Drawing.Imaging.ImageFormat]::Png);return $file
    }finally{$img.Dispose()}
  }catch{Say ('SCREEN_EVIDENCE_UNAVAILABLE '+$_.Exception.Message);return $null}
}
function InspectWindows([Diagnostics.Process]$p,[string]$tag,[bool]$pixels=$true){
  $p.Refresh()
  if($p.HasExited){return [ordered]@{pid=$p.Id;exited=$true;exitCode=$p.ExitCode;windows=@()}}
  $out=[Collections.Generic.List[object]]::new()
  $ae=[Windows.Automation.AutomationElement]
  $i=0
  foreach($h in [KQ]::Windows($p.Id)){
    $i++;$box=[KQ+RECT]::new();$null=[KQ]::GetWindowRect($h,[ref]$box)
    # Only capture a controlled process window once it owns the foreground, not the entire desktop.
    $null=[KQ]::SetForegroundWindow($h)
    Start-Sleep -Milliseconds 130
    $image=if($pixels -and [KQ]::GetForegroundWindow() -eq $h){SaveWindow $h ($tag+'-'+$i) $box}else{$null}
    $controls=@()
    try{
      $element=$ae::FromHandle($h)
      foreach($e in @($element.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition))|Select-Object -First 120){
        $c=$e.Current; if(!$c.Name -and !$c.AutomationId){continue}
        $r=$c.BoundingRectangle
        $controls+=@(@{name=$c.Name;id=$c.AutomationId;class=$c.ClassName; type=$c.ControlType.ProgrammaticName; enabled=$c.IsEnabled;
                      visible=!$c.IsOffscreen; xywh=@($r.X,$r.Y,$r.Width,$r.Height)})
      }
    }catch{Say ('WINDOW_UIA_UNAVAILABLE '+$_.Exception.Message)}
    $out.Add([ordered]@{hwnd=$h.ToInt64();title=[KQ]::Title($h);class=[KQ]::Class($h);foreground=([KQ]::GetForegroundWindow() -eq $h);
             rect=@($box.Left,$box.Top,$box.Right,$box.Bottom); screenshot=$image; controls=$controls})
  }
  $answer=[ordered]@{pid=$p.Id;exited=$false;windows=$out.ToArray()}
  Record $tag $answer
  return $answer
}
try{
  $endpoint=Join-Path $env:RUNNER_TEMP 'kakwa-endpoint-evidence/verified-render.json'
  if(Test-Path -LiteralPath $endpoint){
    $raw=Get-Content -LiteralPath $endpoint -Raw|ConvertFrom-Json
    $summary.audioEndpoint=@{ready=$raw.ready;clock=$raw.clock;pcm=$raw.pcm}
    Record 'ENDPOINT_GATE' $summary.audioEndpoint
  }
  $exe=Join-Path $work 'OfficialPlayerSetup.exe'
  $source=Download $vendor.uri $exe $vendor.hosts
  $summary.origin=[ordered]@{page=$vendor.page; direct=$vendor.uri; final=$source; proof=(Signature $exe $vendor.cert)}
  Record 'ORIGINAL_PACKAGE' $summary.origin
  RestrictOutbound $exe
  $setup=StartOwned $exe
  $summary.setup=[ordered]@{normalSetupOpened=$true; flags='none'; noConsentAction=$true; installed=$false;
                            samples=@()}
  Start-Sleep -Seconds 3
  $summary.setup.samples+=@(InspectWindows $setup 'SETUP_FIRST')
  Start-Sleep -Seconds 4
  $summary.setup.samples+=@(InspectWindows $setup 'SETUP_LATER')
  if($Player -eq 'kugou' -and $summary.origin.proof.sha256 -ceq '57534864E4AD91B18EB05E4B3C1D6200CD71B8675B7CC0FB592291210B8A9A6B'){
    $w=@($summary.setup.samples[-1].windows|Where-Object {$_.class -eq '#32770' -and $_.title.Trim() -ceq '酷狗音乐安装程序'})
    if($w.Count -eq 1 -and $w[0].screenshot -and ($w[0].rect[2]-$w[0].rect[0]) -eq 600 -and ($w[0].rect[3]-$w[0].rect[1]) -eq 400){
      $h=[IntPtr]$w[0].hwnd
      $png=[Drawing.Bitmap]::new((Join-Path $Evidence $w[0].screenshot))
      try{
        $blue=$png.GetPixel(31,368)
        # Same pinned installer, title, HWND, dimensions, and true blue checkmark region verified from the first screenshot.
        $checkboxChecked=$blue.B -gt 170 -and $blue.B - $blue.R -gt 60
      }finally{$png.Dispose()}
      if($checkboxChecked -and [KQ]::Click($h,$w[0].rect[0]+31,$w[0].rect[1]+370)){
        $summary.setup.checkboxUntickOnly=$true
        Start-Sleep -Milliseconds 510
        $summary.setup.samples+=@(InspectWindows $setup 'SETUP_CONSENT_CLEARED')
        $current=@($summary.setup.samples[-1].windows|Where-Object {$_.hwnd -eq $h.ToInt64()})
        if($current.Count -eq 1 -and $current[0].screenshot -and ($current[0].rect[2]-$current[0].rect[0]) -eq 600 -and ($current[0].rect[3]-$current[0].rect[1]) -eq 400){
          # Open only the observed "Custom install" disclosure, never the install button.
          if([KQ]::Click($h,$current[0].rect[0]+549,$current[0].rect[1]+370)){
            Start-Sleep -Milliseconds 550
            $summary.setup.samples+=@(InspectWindows $setup 'SETUP_CUSTOM_OPEN_ONLY')
          }
        }
      }else{Say 'No action on the prechecked installer: uncheck transition not safely verified.'}
    }
  }
  CloseOwned $setup
  if($Player -eq 'kugou'){
    $summary.blocker='Verified original Setup defaults to agreeing to three vendor policies. No agreement, install button, sign-in, or installer automation proceeded.'
  }else{
    $dest=Join-Path $work 'official-extraction'
    $lookup=Get-Command '7z.exe' -ErrorAction SilentlyContinue
    $seven=if($lookup){$lookup.Source}else{Join-Path $env:ProgramFiles '7-Zip/7z.exe'}
    if(!(Test-Path -LiteralPath $seven -PathType Leaf)){throw 'Hosted 7-Zip is not available to inspect the verified archive'}
    & $seven x "-o$dest" -y $exe|Out-Null
    if($LASTEXITCODE){throw 'Verified original package extraction failed (not an install)'}
    $client=@(Get-ChildItem -LiteralPath $dest -Force -Recurse -File|Where-Object {$_.Name -ieq 'KwMusic.exe'} | Sort-Object @{Expression={$_.FullName.Length}},FullName)
    if(!$client.Count){
      $packageParts=@(Get-ChildItem -LiteralPath $dest -Force -Recurse -File | Where-Object {$_.Extension -in @('.7z','.zip') -and $_.Length -gt 20000000} | Sort-Object Length -Descending | Select-Object -First 2)
      $j=0
      foreach($part in $packageParts){
        $j++;$sub=Join-Path $dest ('original-inner-'+$j)
        & $seven x "-o$sub" -y $part.FullName|Out-Null
        if(!$LASTEXITCODE){
          $client=@(Get-ChildItem -LiteralPath $sub -Force -Recurse -File|Where-Object {$_.Name -ieq 'KwMusic.exe'}|Sort-Object FullName)
          if($client.Count){break}
        }
      }
    }
    Record 'EXTRACTED_MEMBERS' @($client|ForEach-Object { $_.FullName.Substring($dest.Length) })
    if(!$client.Count){throw 'Original signed extraction did not expose KwMusic.exe (not an install or playback)'}
    $entry=$null
    foreach($candidate in $client){
      try{
        $verified=Signature $candidate.FullName $vendor.cert
        if($verified.fileVersion -eq '9.3.9.0'){$entry=$candidate;break}
      }catch{Say ('Skipping nonmatching executable from archive: '+$candidate.Name)}
    }
    if(!$entry){throw 'Original Kuwo 9.3.9.0 app signature unverified; not launched'}
    $summary.client=[ordered]@{installed=$false; route='official signed archive extract only'; proof=$verified;
                               WAVArg=$false; samples=@()}
    $fx=Join-Path $env:RUNNER_TEMP 'melos-real-audio-work/wav/MelosQA-Tone-Alpha.wav'
    $arg='';if(Test-Path -LiteralPath $fx){$arg=Quote $fx;$summary.client.WAVArg=$true}
    RestrictOutbound $entry.FullName
    $app=StartOwned $entry.FullName $arg
    Start-Sleep -Seconds 3
    $summary.client.samples+=@(InspectWindows $app 'CLIENT_FIRST')
    Start-Sleep -Seconds 7
    $summary.client.samples+=@(InspectWindows $app 'CLIENT_LATER')
    if(!$app.HasExited){
      $tools=Join-Path $work 'native-reader'
      & dotnet build (Join-Path $PSScriptRoot 'NativeRead/NativeRead.csproj') -c Release -o $tools
      if(!$LASTEXITCODE){
        $clock=Join-Path $tools 'MelosQaNativeKgKwClock.dll'
        $summary.client.Clock1=(& dotnet $clock state $Player "$($app.Id)" $entry.FullName |Select-Object -Last 1|ConvertFrom-Json)
        Start-Sleep -Seconds 2
        $summary.client.Clock2=(& dotnet $clock state $Player "$($app.Id)" $entry.FullName |Select-Object -Last 1|ConvertFrom-Json)
        Record 'OFFICIAL_PLAYER_STATE' @($summary.client.Clock1,$summary.client.Clock2)
      }
    }
    $summary.blocker='Kuwo diagnostic GUI or path argument alone is not proof of native playback; inspect the original client UI.'
  }
}catch{
  $summary.blocker=$_.Exception.Message
  Say ('BLOCKER '+$summary.blocker)
  Say $_.ScriptStackTrace
}finally{
  $summary|ConvertTo-Json -Depth 14|Set-Content -LiteralPath (Join-Path $Evidence 'vendor-result.json') -Encoding utf8
  Record 'EVIDENCE_STATE' @{vendor=$Player; setupStarted=($null -ne $summary.setup); extractedClient=($null -ne $summary.client); nativePlayback=$false; melosLaunched=$false; blocker=$summary.blocker}
  foreach($p in $children){CloseOwned $p}
  foreach($rule in $rules){Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue}
}
