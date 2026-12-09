param([Parameter(Mandatory)][ValidateSet('3.1.45.205680','2.10.11.201538','3.1.38.205386')][string]$Version,[Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REF -cne 'refs/heads/qa/melos-netease-native-20261209' -or ![Environment]::UserInteractive -or
    (Get-Process -Id $PID).SessionId -eq 0){throw 'Interactive disposable GitHub Windows only.'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Run evidence must live in temporary VM volume.'}
$work=Join-Path $root ('melos-netease-'+$Version)
$null=New-Item -ItemType Directory -Force -Path $work,$Evidence
$catalog=@{
        '3.1.45.205680'=@{ url='https://d8.music.126.net/dmusic2/NeteaseCloudMusic_Music_official_3.1.45.205680_64.exe'; hash='9CB227292FDD99BCAC2A46D00C64A822071FE46F3CE5F12E9DE841A5D133C4E6' }
        '3.1.38.205386'=@{ url='https://d8.music.126.net/dmusic2/NeteaseCloudMusic_Music_official_3.1.38.205386_64.exe'; hash='018AA3C92741C7D3F4F4CF6434A62DC7AC47AF8FCB49A50F865069B73FED6D4A' }
        '2.10.11.201538'=@{ url='https://d1.music.126.net/dmusic/NeteaseCloudMusic_Music_official_2.10.11.201538_32.exe'; hash='FB5AA389A66D24B3A258917A67B4D64F1C9EEEDD0EB55B7C1598289887AAC808' }
}
$description=$catalog[$Version]
$setupFile=Join-Path $work ([IO.Path]::GetFileName(([uri]$description.url).AbsolutePath))
function Record($tag,$data){$line=$tag+' '+($data|ConvertTo-Json -Depth 8 -Compress);Write-Host $line;Add-Content -Path (Join-Path $Evidence 'receipt.txt') -Value $line}
function Download([uri]$uri,[string]$out) {
    $handler=[Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect=$false
    $http=[Net.Http.HttpClient]::new($handler)
    $http.Timeout=[TimeSpan]::FromSeconds(80)
    try {
        for($n=0; $n -lt 5; $n++) {
            $hostname=$uri.DnsSafeHost
            if($uri.Scheme -ne 'https' -or $uri.Port -ne 443 -or $uri.UserInfo -or $hostname -notmatch '^d[0-9]+\.music\.126\.net$') {
                throw ('Refusing download outside defined NetEase HTTPS CDN hosts: '+$hostname)
            }
            $response=$http.GetAsync($uri,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            try {
                $status=[int]$response.StatusCode
                Record 'OFFICIAL_HTTP' @{version=$Version;host=$hostname;status=$status}
                if($status -ge 300 -and $status -lt 400 -and $response.Headers.Location) {
                    $uri=[Uri]::new($uri,$response.Headers.Location)
                    continue
                }
                $null=$response.EnsureSuccessStatusCode()
                $src=$response.Content.ReadAsStream()
                try {
                    $output=[IO.File]::Open($out,[IO.FileMode]::Create)
                    try {$src.CopyTo($output)}finally{$output.Dispose()}
                }finally{$src.Dispose()}
                return
            }finally{$response.Dispose()}
        }
        throw 'More than four NetEase redirects.'
    }finally{$http.Dispose()}
}
function RectObj($r){@{x=$r.Left;y=$r.Top;w=$r.Width;h=$r.Height}}
$script:evidenceRun=[ordered]@{version=$Version;url=$description.url;expectedSha256=$description.hash;os=[Environment]::OSVersion.VersionString;
    arch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();winGetManifest='https://github.com/microsoft/winget-pkgs/tree/master/manifests/n/NetEase/CloudMusic/'+$Version;
    signature=$null;installStarted=$false;installationAgreementsClicked=$false;installed=$false;blocker=$null;process=$null;roots=@()}
$knownRoot=$null;$setup=$null;$setupRule=$null
try {
    if ($Version -eq '2.10.11.201538') {
        # The manifest's d1 CDN returned HTTP 403 on the first clean runner.
        # Try the same filename on NetEase d8 /dmusic, the vendor's other distribution CDN. Hash and signature stay pinned.
        $candidates=@($description.url,($description.url -replace '^https://d1\.','https://d8.'))
        $trialErrors=@();$got=$false
        foreach($candidate in $candidates) {
            try {
                Download $candidate $setupFile
                $got=$true
                $evidenceRun.url=$candidate
                break
            }catch{$trialErrors+=@("$candidate $($_.Exception.GetBaseException().Message)")}
        }
        if(!$got){throw ('No usable original 2.10.11 file on either NetEase CDN: '+($trialErrors -join ' | '))}
    }else{Download $description.url $setupFile}
    $hash=(Get-FileHash -LiteralPath $setupFile -Algorithm SHA256).Hash
    if($hash -cne $description.hash){throw "Downloaded bytes do not match pinned independent WinGet manifest ($hash)."}
    $sig=Get-AuthenticodeSignature -LiteralPath $setupFile
    $subject=if($sig.SignerCertificate){$sig.SignerCertificate.Subject}else{''}
    $timestamp=if($sig.TimeStamperCertificate){$sig.TimeStamperCertificate.Subject}else{''}
    $ver=(Get-Item -LiteralPath $setupFile).VersionInfo
    $evidenceRun.signature=@{sha256=$hash;bytes=(Get-Item -LiteralPath $setupFile).Length;status=[string]$sig.Status;subject=$subject;
        timestamp=$timestamp;prodVersion=$ver.ProductVersion;fileVersion=$ver.FileVersion}
    Record 'OFFICIAL_BINARY' $evidenceRun.signature
    if($sig.Status -ne 'Valid' -or $subject -notmatch '(?i)NetEase|网易'){throw 'Refusing any untrusted or non-NetEase publisher before opening Setup.'}
    # No user profile, account, link click, or installer acceptance; simply look at the original signed native setup screen.
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using System;
public static class NebulaInstallerEvidence {
  [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr w,out uint pid);
  [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr w);
  [DllImport("user32")] public static extern bool IsWindow(IntPtr w);
  [DllImport("user32")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
}
'@
    [void][NebulaInstallerEvidence]::SetProcessDpiAwarenessContext([IntPtr](-4))
    $setupRule='Melos QA only Setup '+[guid]::NewGuid().ToString('N')
    $null=New-NetFirewallRule -DisplayName $setupRule -Direction Outbound -Program $setupFile -Profile Any -Action Block
    $setup=Start-Process -FilePath $setupFile -WorkingDirectory $work -PassThru
    $evidenceRun.installStarted=$true
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$setup.Id)
    $tree=[Windows.Automation.TreeScope]::Children
    $deadline=[DateTime]::UtcNow.AddSeconds(24)
    do {
        $setup.Refresh()
        if($setup.HasExited){break}
        $own=@([Windows.Automation.AutomationElement]::RootElement.FindAll($tree,$condition) |
              Where-Object {$_.Current.NativeWindowHandle -ne 0 -and !$_.Current.IsOffscreen -and $_.Current.BoundingRectangle.Width -ge 100})
        if($own.Count){break}
        Start-Sleep -Milliseconds 250
    }while([DateTime]::UtcNow -lt $deadline)
    if($setup.HasExited){
        $evidenceRun.process=@{exited=$true;exit=$setup.ExitCode}
        throw 'Signed stock installer exited before it exposed a setup window; nothing was clicked.'
    }
    $evidenceRun.process=@{exited=$false;name=$setup.ProcessName}
    if($own.Count -eq 0){throw 'Original launcher exposed no inspectable setup window; nothing was clicked.'}
    $evidenceRun.roots=@(foreach($window in $own){
        $current=$window.Current
        $desc=@(foreach($child in ($window.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)|Select-Object -First 140)){
            try{
              $q=$child.Current
              if($q.ProcessId -eq $setup.Id){
                  @{name=$q.Name;help=$q.HelpText;id=$q.AutomationId;control=$q.ControlType.ProgrammaticName;enabled=$q.IsEnabled;off=$q.IsOffscreen;class=$q.ClassName;bounds=(RectObj $q.BoundingRectangle);
                    patterns=@($child.GetSupportedPatterns()|ForEach-Object {$_.ProgrammaticName})}
              }
            }catch{}
        })
        @{title=$current.Name;hwnd=$current.NativeWindowHandle;class=$current.ClassName;bounds=(RectObj $current.BoundingRectangle);elements=$desc}
    })
    foreach($win in $evidenceRun.roots){Record 'SETUP_WINDOW' $win}
    if($evidenceRun.roots.Count -gt 0) {
        $win=$evidenceRun.roots|Sort-Object {$_.bounds.w*$_.bounds.h} -Descending|Select-Object -First 1
        $hwnd=[IntPtr]$win.hwnd
        [void][NebulaInstallerEvidence]::SetForegroundWindow($hwnd)
        Start-Sleep -Milliseconds 700
        [uint32]$actualOwner=0
        $fg=[NebulaInstallerEvidence]::GetForegroundWindow()
        [void][NebulaInstallerEvidence]::GetWindowThreadProcessId($fg,[ref]$actualOwner)
        $r=$win.bounds
        if($actualOwner -eq $setup.Id -and $r.w -le 1500 -and $r.h -le 1500 -and $r.x -ge 0 -and $r.y -ge 0){
            $bitmap=[Drawing.Bitmap]::new([int]$r.w,[int]$r.h)
            try {
                $graphics=[Drawing.Graphics]::FromImage($bitmap)
                try {$graphics.CopyFromScreen([int]$r.x,[int]$r.y,0,0,$bitmap.Size)}finally{$graphics.Dispose()}
                $name=Join-Path $Evidence 'original-setup-crop.png'
                $bitmap.Save($name,[Drawing.Imaging.ImageFormat]::Png)
                Record 'SCREENSHOT_RECORDED' @{width=$r.w;height=$r.h;name=(Split-Path $name -Leaf)}
                # Only the isolated first installer surface clipped by its own window; no desktop/profile context.
                $b64=[Convert]::ToBase64String([IO.File]::ReadAllBytes($name))
                if($b64.Length -le 950000) {
                  Write-Host 'START_SETUP_CROP'
                  for($n=0;$n -lt $b64.Length;$n+=3900){
                    Write-Host ('SETUP_CROP_DATA '+$b64.Substring($n,[Math]::Min(3900,$b64.Length-$n)))
                  }
                  Write-Host 'END_SETUP_CROP'
                }
            }finally{$bitmap.Dispose()}
        }
    }
    $evidenceRun.blocker='Inspection only: requires a verified visible permitted branch before invoking any install or guest/local action.'
}catch{
    $evidenceRun.blocker=$_.Exception.Message
    Record 'OBSERVATION_STOPPED' @{message=$evidenceRun.blocker;detail=$_.ScriptStackTrace}
}finally{
    if($setup){try {if(!$setup.HasExited){$setup.Kill($true);[void]$setup.WaitForExit(2500)}}catch{}finally{$setup.Dispose()}}
    if($setupRule){Remove-NetFirewallRule -DisplayName $setupRule -ErrorAction SilentlyContinue}
    $evidenceRun|ConvertTo-Json -Depth 10|Set-Content -Path (Join-Path $Evidence 'inspection.json') -Encoding utf8
    Record 'NE_SETUP_INSPECTION_END' @{version=$Version;started=$evidenceRun.installStarted;installed=$evidenceRun.installed;blocker=$evidenceRun.blocker}
}
