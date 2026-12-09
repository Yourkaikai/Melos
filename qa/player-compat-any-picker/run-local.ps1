param(
    [Parameter(Mandatory)][ValidateSet('any')][string]$Player,
    [Parameter(Mandatory)][string]$Probe,
    [Parameter(Mandatory)][string]$Evidence
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP){throw 'Disposable GitHub-hosted Windows only'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Evidence must be within runner temp'}
$null=New-Item -ItemType Directory -Path $Evidence -Force
$work=Join-Path $root ('melos-exp-'+$Player+'-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $work
$script:children=[Collections.Generic.List[Diagnostics.Process]]::new()
$script:firewalls=[Collections.Generic.List[string]]::new()
$os=Get-CimInstance Win32_OperatingSystem
$arch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
$summary=[ordered]@{os=$os.Caption;build=$os.BuildNumber;architecture=$arch;target=$Player;productCommit='87de4b108e848b898929a6796325bde43242093b';
    interactive=[Environment]::UserInteractive;session=(Get-Process -Id $PID).SessionId;officialDownload=$null;install=$null;plugin=$null;
    launch=$null;localInput=$null;renderer=$null;sourceProbe=$null;release=$null;audioDevices=$null;block=$null}
function Say([string]$text) { Write-Host $text; Add-Content -LiteralPath (Join-Path $Evidence 'run.txt') -Value $text }
function Quote([string]$value) { '"'+$value+'"' }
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
function Sign([string]$file) {
    $signature=Get-AuthenticodeSignature -LiteralPath $file
    $publisher=if($signature.SignerCertificate) { $signature.SignerCertificate.Subject } else { $null }
    Say "Authenticode $([IO.Path]::GetFileName($file)): $($signature.Status); subject=$publisher"
    return @{ status=[string]$signature.Status; publisher=$publisher }
}
function StartOwned([string]$exe,[string]$arg='') {
    $start=@{ FilePath=$exe; WorkingDirectory=(Split-Path -Parent $exe); PassThru=$true }
    if ($arg) { $start.ArgumentList=$arg }
    $child=Start-Process @start
    $script:children.Add($child)
    return $child
}
function AwaitResult([Diagnostics.Process]$child,[int]$seconds) {
    if (!$child.WaitForExit($seconds*1000)) { throw "Owned process $($child.Id) timed out after $seconds seconds" }
    $child.Refresh()
    if ($child.ExitCode -ne 0) { throw "Owned process $($child.Id) returned $($child.ExitCode)" }
}
function ResolveProgram([string[]]$paths) {
    foreach($file in $paths) { if (Test-Path -LiteralPath $file -PathType Leaf) { return $file } }
    throw ('Installer run did not produce expected program: '+($paths -join ', '))
}
function PeMachine([string]$file) {
    $r=[IO.BinaryReader]::new([IO.File]::OpenRead($file))
    try {
        $r.BaseStream.Position=60; $pe=$r.ReadInt32()
        $r.BaseStream.Position=$pe+4
        switch ($r.ReadUInt16()) { 0x8664 {'x64'}; 0x14c {'x86'}; 0xaa64 {'ARM64'}; 0xa641 {'ARM64EC'}; 0xa64e {'ARM64X'}; default {'unknown'} }
    } finally { $r.Dispose() }
}

function OwnWindows([int]$ownId) {
    $ae=[Windows.Automation.AutomationElement]
    $own=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$ownId)
    $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$own)
}
function FindUia($window,$property,$value) {
    $cond=[Windows.Automation.PropertyCondition]::new($property,$value)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$cond)
}
function InvokeUia($control) {
    if ($null -eq $control -or !$control.Current.IsEnabled) { return $false }
    $pattern=$null
    if (!$control.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) { return $false }
    $pattern.Invoke()
    return $true
}

function Record([string]$tag,$value) { Say ($tag+' '+($value|ConvertTo-Json -Depth 12 -Compress)) }
function CheckSignatureOrDigest([string]$file,[string]$wantSha,[string]$publisherRegex) {
    $signature=Sign $file
    $hash=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if($wantSha){ $null=CheckHash $file $wantSha }
    elseif($publisherRegex -and ($signature.status -ne 'Valid' -or $signature.publisher -notmatch $publisherRegex)) {
        throw "Verified publisher signature required for unpinned file $([IO.Path]::GetFileName($file)); $($signature.status)"
    }
    return @{sha256=$hash;authenticode=$signature;pinnedDigest=[bool]$wantSha}
}
function BlockExternal([string]$file) {
    $rule='Melos expanded QA offline '+[guid]::NewGuid().ToString('N')
    $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $file -Profile Any -Action Block
    $script:firewalls.Add($rule)
}
function Isolate7Zip([string]$archive,[string]$target) {
    $seven=(Get-Command '7z.exe' -ErrorAction SilentlyContinue)
    $path=if($seven){$seven.Source}else{Join-Path $env:ProgramFiles '7-Zip\7z.exe'}
    if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw 'Hosted image has no 7-Zip to extract the official installer payload'}
    & $path x "-o$target" -y $archive | Out-String | Write-Host
    if($LASTEXITCODE){throw "Official archive extraction failed ($LASTEXITCODE)"}
}
function ExploreExe([string]$target,[string[]]$names) {
    $all=@(Get-ChildItem -LiteralPath $target -Recurse -File | Where-Object {$_.Name -in $names} | Sort-Object FullName)
    if($all.Count -lt 1){throw ('Verified official package did not produce app '+($names -join ', '))}
    return $all[0].FullName
}
function Get-MusicBeePublic {
    # The public MusicBee author-linked archive is on MEGA; download via MEGA's own signed command-line client with no account.
    $helper=Join-Path $work 'MEGAcmdSetup64.exe'
    Download 'https://mega.nz/MEGAcmdSetup64.exe' $helper @('mega.nz','mega.io','megalink.nz','www.mega.nz','www.mega.io')
    $proof=CheckSignatureOrDigest $helper '' '(?i)Mega Limited|MEGA Privacy'
    $helperHome=Join-Path $work 'megacmd'
    $script:helper=(StartOwned $helper "/S /D=$helperHome")
    AwaitResult $script:helper 120
    $candidates=@((Join-Path $helperHome 'mega-get.bat'),(Join-Path $env:LOCALAPPDATA 'MEGAcmd\mega-get.bat'),(Join-Path $env:ProgramFiles 'MEGAcmd\mega-get.bat'))
    $get=ResolveProgram $candidates
    $share='https://mega.nz/file/pg1mlDpD#et8P9lFUpnyui66oO7q1Yj3osJGaXZeBg0HnC1Y027U'
    $loc=Join-Path $work 'bee-package'
    $null=New-Item -ItemType Directory -Path $loc
    $workItem=Start-Process -FilePath $env:ComSpec -ArgumentList ('/D /S /C ""'+$get+'" "'+$share+'" "'+$loc+'""') -PassThru
    $script:children.Add($workItem); AwaitResult $workItem 100
    $archives=@(Get-ChildItem -LiteralPath $loc -Recurse -File -Filter '*.zip')
    if($archives.Count -ne 1){throw 'MusicBee author share did not produce exactly one zip'}
    $archive=$archives[0].FullName
    $summary.officialDownload=@{source='https://www.getmusicbee.com/downloads/ (MusicBee author-linked portable MEGA share; no account)';helper=$proof;
        sha256=(Get-FileHash -LiteralPath $archive).Hash;integrity='official share; SHA-256 recorded, not a vendor-published digest'}
    Record 'VERIFIED_ORIGIN' $summary.officialDownload
    $unzip=Join-Path $work 'bee-unzip'
    Expand-Archive -LiteralPath $archive -DestinationPath $unzip -Force
    $apps=@(Get-ChildItem -LiteralPath $unzip -Recurse -File -Filter 'MusicBee.exe')
    if($apps.Count -eq 1){ return $apps[0].FullName }
    $wrapper=ExploreExe $unzip @('MusicBeePortable_3_7.exe','MusicBeePortable_3_7_9796.exe','MusicBee_Setup_3_7_9796.exe')
    $null=Sign $wrapper
    $dest=Join-Path $work 'bee-extract'
    Isolate7Zip $wrapper $dest
    return ExploreExe $dest @('MusicBee.exe')
}
function InstallCurrent {
    $gh=@('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
    $dest=Join-Path $work 'app'
    $package=Join-Path $work 'installer.exe'
    $goal=''
    $binary=''
    $origin=''
    $sha=''
    switch($Player){
        'lx' {
            $a=if($arch -eq 'Arm64'){'arm64'}else{'x64'}
            $sha=if($a -eq 'arm64'){'9d7bcdf9f954133b6b7e20febfe2ee5f748cdbd13da33485b0260bdd2800ed8b'}else{'bd71c6c5438fdedef6bfee81e6ccc2a3ffaea768c47c87aaf4e40f3010dc0e04'}
            $origin="https://github.com/lyswhut/lx-music-desktop/releases/download/v2.12.7/lx-music-desktop-v2.12.7-$a-Setup.exe"
            Download $origin $package $gh
            $proof=CheckSignatureOrDigest $package $sha ''
            $summary.officialDownload=@{source=$origin;verification=$proof}
            Record 'VERIFIED_ORIGIN' $summary.officialDownload
            # NSIS installer, not the separate green edition. /D is last.
            $i=StartOwned $package "/S /D=$dest"; AwaitResult $i 100
            $binary=ResolveProgram @((Join-Path $dest 'lx-music-desktop.exe'),(Join-Path $env:LOCALAPPDATA 'Programs\lx-music-desktop\lx-music-desktop.exe'))
            $goal='official NSIS installed edition'
        }
        'any' {
            $a=if($arch -eq 'Arm64'){'arm64'}else{'x64'}
            $sha=if($a -eq 'arm64'){'7a4d615415d055f97ec1f0e3e37abb97baf24c499b5dfe89027892a524b5265e'}else{'63a857830db4d8e64229301248125a9256e543f07578fe35fc9ee5d586bfc65b'}
            $origin="https://github.com/any-listen/any-listen-desktop/releases/download/v0.11.0-beta.1/any-listen-0.11.0-beta.1-$a-Setup.exe"
            Download $origin $package $gh
            $proof=CheckSignatureOrDigest $package $sha ''
            $summary.officialDownload=@{source=$origin;verification=$proof}
            Record 'VERIFIED_ORIGIN' $summary.officialDownload
            $i=StartOwned $package "/S /D=$dest"; AwaitResult $i 100
            $binary=ResolveProgram @((Join-Path $dest 'any-listen.exe'),(Join-Path $env:LOCALAPPDATA 'Programs\any-listen\any-listen.exe'))
            $goal='official NSIS installed beta'
        }
        'pot' {
            $edition=if($arch -eq 'Arm64'){'ARM64'}else{'64'}
            $origin="https://t1.kakaocdn.net/potplayer/PotPlayer/Version/Latest/PotPlayerSetup$edition.exe"
            Download $origin $package @('t1.kakaocdn.net')
            $proof=CheckSignatureOrDigest $package '' '(?i)kakao|daum'
            $summary.officialDownload=@{source=$origin;verification=$proof}
            Record 'VERIFIED_ORIGIN' $summary.officialDownload
            # Extract the vendor-signed installer payload, never opt into codec or third-party bundles.
            Isolate7Zip $package $dest
            $binary=ExploreExe $dest @('PotPlayerMini64.exe','PotPlayerMiniARM64.exe','PotPlayerMini.exe')
            $goal='official signed setup payload extracted and runnable; no full installer or optional addons'
        }
        {$_ -in @('musicbee','musicbee-plugin')} {
            $binary=Get-MusicBeePublic
            $goal='official portable edition from author-published share'
            $info=(Get-Item -LiteralPath $binary).VersionInfo
            if("$($info.ProductVersion) / $($info.FileVersion)" -notmatch '3\.7(\.0)?\.9796'){
                throw "MusicBee extracted app does not match verified 3.7.9796 listing: $($info.ProductVersion) / $($info.FileVersion)"
            }
            if($Player -eq 'musicbee-plugin'){
                $folder=Join-Path (Split-Path -Parent $binary) 'Plugins'
                $null=New-Item -ItemType Directory -Path $folder -Force
                $dll=Join-Path $folder 'mb_MediaControl.dll'
                $pluginSource='https://github.com/HenryPDT/mb_MediaControl/releases/download/1.0/mb_MediaControl.dll'
                Download $pluginSource $dll $gh
                $summary.plugin=@{source=$pluginSource;version='1.0';sha256=(Get-FileHash -LiteralPath $dll).Hash;authenticode=(Sign $dll);
                    scope='original upstream README-named plugin, in disposable portable folder; no upstream checksum published'}
            }
        }
    }
    if([string]::IsNullOrWhiteSpace($binary)){throw 'No native app verified'}
    $v=(Get-Item -LiteralPath $binary).VersionInfo
    $summary.install=@{kind=$goal;file=[IO.Path]::GetFileName($binary);version=$v.ProductVersion;fileVersion=$v.FileVersion;
        architecture=(PeMachine $binary);authenticode=(Sign $binary);success=$true}
    Record 'APP' $summary.install
    return $binary
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Pod {
    [DllImport("kernel32.dll", SetLastError=true)]
    public static extern bool IsWow64Process2(IntPtr h, out ushort machine, out ushort native);
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder b,int n);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint owner);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, EntryPoint="SendMessageTimeoutW")]
    static extern IntPtr Write(IntPtr h,uint msg,UIntPtr w,string s,uint flags,uint timeout,out UIntPtr answer);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, EntryPoint="SendMessageTimeoutW")]
    static extern IntPtr Read(IntPtr h,uint msg,UIntPtr w,System.Text.StringBuilder b,uint flags,uint timeout,out UIntPtr answer);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, EntryPoint="SendMessageTimeoutW")]
    static extern IntPtr Action(IntPtr h,uint msg,UIntPtr w,IntPtr value,uint flags,uint timeout,out UIntPtr answer);
    public static string FillAndOpenOwnedPicker(IntPtr edit,IntPtr open,uint owner,string first,string second) {
       if(edit==IntPtr.Zero||open==IntPtr.Zero|| first==null||second==null||
          !first.EndsWith("MelosQA-Tone-Alpha.wav",StringComparison.OrdinalIgnoreCase)||
          !second.EndsWith("MelosQA-Tone-Beta.wav",StringComparison.OrdinalIgnoreCase))return "fixture path";
       uint e,b;
       GetWindowThreadProcessId(edit,out e);GetWindowThreadProcessId(open,out b);
       if(e!=owner||b!=owner)return "window owner";
       var eClass=new System.Text.StringBuilder(32);var bClass=new System.Text.StringBuilder(32);
       GetClassName(edit,eClass,32);GetClassName(open,bClass,32);
       if(!eClass.ToString().Equals("Edit",StringComparison.OrdinalIgnoreCase)||
          !bClass.ToString().Equals("Button",StringComparison.OrdinalIgnoreCase)||
          GetDlgCtrlID(edit)!=1148||GetDlgCtrlID(open)!=1)return "control check";
       var names="\""+first+"\" \""+second+"\"";UIntPtr result;
       if(Write(edit,0x000C,UIntPtr.Zero,names,2,1400,out result)==IntPtr.Zero)return "set text timed out";
       var actual=new System.Text.StringBuilder(4096);
       if(Read(edit,0x000D,new UIntPtr(4096),actual,2,1400,out result)==IntPtr.Zero||actual.ToString()!=names)
          return "filename field did not echo both fixture paths";
       if(Action(open,0x00F5,UIntPtr.Zero,IntPtr.Zero,2,1800,out result)==IntPtr.Zero)return "Open click timed out";
       return "submitted after verified field readback";
    }
}
'@
function ProcModes([Diagnostics.Process]$app) {
    [ushort]$machine=0;[ushort]$native=0
    $okay=[Pod]::IsWow64Process2($app.Handle,[ref]$machine,[ref]$native)
    return @{observed=$okay;processMachine=('0x{0:x}' -f $machine);nativeMachine=('0x{0:x}' -f $native)}
}
function KeepPlayer([Diagnostics.Process]$p,[string]$file,[int]$seconds=8){
    $until=[DateTime]::UtcNow.AddSeconds($seconds)
    $name=[IO.Path]::GetFileNameWithoutExtension($file)
    do {
        $p.Refresh()
        if(!$p.HasExited -and $p.Path -ieq $file -and $p.MainWindowHandle -ne 0){return $p}
        $same=@(Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object {$_.Path -ieq $file -and $_.SessionId -eq $summary.session -and $_.MainWindowHandle -ne 0 })
        if($same.Count){ return $same[0] }
        Start-Sleep -Milliseconds 260
    }while([DateTime]::UtcNow -lt $until)
    $p.Refresh()
    if(!$p.HasExited -and $p.Path -ieq $file){return $p}
    throw 'No owned verified player executable remained alive'
}
function LocalPort {
    $t=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    try{$t.Start();return ([Net.IPEndPoint]$t.LocalEndpoint).Port}finally{$t.Stop()}
}
function AppWindows([Diagnostics.Process]$p) {
    $ae=[Windows.Automation.AutomationElement]
    $outputs=[Collections.Generic.List[object]]::new()
    foreach($w in @(OwnWindows $p.Id)){
        $short=[Collections.Generic.List[string]]::new()
        foreach($el in @($w.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition))|Select-Object -First 170){
            $label=$el.Current.Name
            if($label -and !($short.Contains($label))){$short.Add($label.Substring(0,[Math]::Min(130,$label.Length)))}
        }
        $outputs.Add(@{title=$w.Current.Name;labels=@($short | Select-Object -First 80)})
    }
    return $outputs.ToArray()
}
function OpenNativeFixture([Diagnostics.Process]$p,[string]$wav) {
    # Act only if an actual standard file-open dialog appears under the launched player PID.
    if(!$p.MainWindowHandle){return @{attempted=$false;reason='player window is not visible'}}
    Add-Type -AssemblyName System.Windows.Forms
    $null=[Pod]::SetForegroundWindow($p.MainWindowHandle)
    Start-Sleep -Milliseconds 120
    if([Pod]::GetForegroundWindow() -ne $p.MainWindowHandle){return @{attempted=$false;reason='could not verify the owned foreground window'}}
    [System.Windows.Forms.SendKeys]::SendWait('^o')
    $ae=[Windows.Automation.AutomationElement]
    $until=[DateTime]::UtcNow.AddSeconds(2.2)
    do {
        $all=@(OwnWindows $p.Id)
        foreach($w in $all){
            if($w.Current.ClassName -ne '#32770'){continue}
            $edit=FindUia $w ($ae::AutomationIdProperty) '1148'
            $ok=FindUia $w ($ae::AutomationIdProperty) '1'
            $pattern=$null
            if($edit -and $ok -and $edit.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$pattern)){
                $pattern.SetValue($wav)
                $invoked=InvokeUia $ok
                return @{attempted=$true;actualDialog=$w.Current.Name;submitted=$invoked}
            }
        }
        Start-Sleep -Milliseconds 180
    }while([DateTime]::UtcNow -lt $until)
    return @{attempted=$true;submitted=$false;reason='no verified owned file-open control'}
}

function Fill-RealOpenDialog([Diagnostics.Process]$p,[string]$alpha,[string]$beta){
    $ae=[Windows.Automation.AutomationElement]
    $allScope=[Windows.Automation.TreeScope]::Descendants
    $end=[DateTime]::UtcNow.AddSeconds(9)
    $geometry=@()
    do {
        foreach($window in @(OwnWindows $p.Id)){
            try{
                # Some Electron/Win32 file-picker providers nest their owned dialog in the main UIA window.
                # The standard visible dialog title and its file-name label authenticate this inert QA target.
                $dialog=if($window.Current.Name -match '^(Select audio files|选择音频文件|选择歌曲文件)$'){$window}else{
                    FindUia $window ($ae::NameProperty) 'Select audio files'
                }
                if(!$dialog -or $dialog.Current.ProcessId -ne $p.Id){continue}
                $scope=$dialog
                $nameLabel=FindUia $scope ($ae::NameProperty) 'File name:'
                if(!$nameLabel){$scope=$window;$nameLabel=FindUia $scope ($ae::NameProperty) 'File name:'}
                if(!$nameLabel){continue}
                $field=$null;$value=$null;$open=$null
                $all=@($scope.FindAll($allScope,[Windows.Automation.Condition]::TrueCondition))
                $geometry=@($all | Where-Object {$_.Current.IsEnabled -and
                  ($_.Current.Name -match '^(File name:?|Open|Select audio files)$' -or $_.Current.AutomationId -in @('1148','1001','1','FileNameControlHost'))}
                  | Select-Object -First 35 | ForEach-Object {
                      @{id=$_.Current.AutomationId;name=$_.Current.Name;class=$_.Current.ClassName;type=$_.Current.ControlType.ProgrammaticName}
                  })
                foreach($c in $all){
                    if($c.Current.ProcessId -ne $p.Id -or !$c.Current.IsEnabled -or $c.Current.IsOffscreen){continue}
                    $label=$c.Current.Name;$id=$c.Current.AutomationId;$type=$c.Current.ControlType
                    if($type -eq [Windows.Automation.ControlType]::Button -and ($label -match '^(&?Open|打开)$' -or $id -eq '1')){$open=$c}
                    if($type -notin @([Windows.Automation.ControlType]::Edit,[Windows.Automation.ControlType]::ComboBox)){continue}
                    $associated=$c.Current.LabeledBy
                    if(!($label -match '^File name:?' -or $id -in @('1148','1001','FileNameControlHost') -or
                        ($associated -and $associated.Current.Name -eq 'File name:'))){continue}
                    $current=$null
                    if($c.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$current) -and !$current.Current.IsReadOnly){
                        $field=$c;$value=$current
                        if($type -eq [Windows.Automation.ControlType]::Edit){break}
                    }
                }
                if(!$open){
                    $open=@($all | Where-Object {$_.Current.ProcessId -eq $p.Id -and $_.Current.IsEnabled -and
                       $_.Current.ControlType -eq [Windows.Automation.ControlType]::Button -and $_.Current.Name -match '^(&?Open|打开)$'} |
                       Select-Object -First 1)[0]
                }
                if(!$open -or !$field){
                    # On the hosted image the verified Edit/Open HWNDs report UIA's generic Pane role.
                    # Send only these standard control messages to the already verified owned audio chooser.
                    $hEdit=@($all|Where-Object {$_.Current.ProcessId -eq $p.Id -and $_.Current.ClassName -eq 'Edit' -and
                        $_.Current.AutomationId -eq '1148' -and $_.Current.IsEnabled }|Select-Object -First 1)
                    $hOpen=@($all|Where-Object {$_.Current.ProcessId -eq $p.Id -and $_.Current.ClassName -eq 'Button' -and
                        $_.Current.AutomationId -eq '1' -and $_.Current.Name -eq 'Open' -and $_.Current.IsEnabled }|Select-Object -First 1)
                    if(!$hEdit.Count -or !$hOpen.Count){continue}
                    $e=[IntPtr]$hEdit[0].Current.NativeWindowHandle; $b=[IntPtr]$hOpen[0].Current.NativeWindowHandle
                    $why=[Pod]::FillAndOpenOwnedPicker($e,$b,[uint32]$p.Id,$alpha,$beta)
                    $sent=$why -eq 'submitted after verified field readback'
                    return @{dialog='Select audio files';sent=$sent;via='verified native Edit and Open controls';result=$why;fixtureFiles=2;fields=$geometry}
                }
                $label=$field.Current.Name;$id=$field.Current.AutomationId
                $value.SetValue(('"'+$alpha+'" "'+$beta+'"'))
                $labelAfter=$value.Current.Value
                if($labelAfter -notlike '*MelosQA-Tone-Alpha*' -or $labelAfter -notlike '*MelosQA-Tone-Beta*'){continue}
                $sent=InvokeUia $open
                return @{dialog='Select audio files';sent=$sent;editId=$id;editLabel=$label;fixtureFiles=2;fields=$geometry}
            }catch{Say ('Actual native picker inspection: '+$_.Exception.Message)}
        }
        Start-Sleep -Milliseconds 210
    }while([DateTime]::UtcNow -lt $end)
    return @{sent=$false;reason='the owned Select audio files dialog did not expose a verified writable filename and Open control';fields=$geometry}
}
function RunProbe([string]$name,[bool]$inspect=$false) {
    $probeExe=(Resolve-Path -LiteralPath $Probe).Path
    $out=Join-Path $Evidence ($name+'.ndjson')
    $err=Join-Path $Evidence ($name+'-errors.txt')
    $args=$Player;if($inspect){$args+=' --inspect'}
    $p=Start-Process -FilePath $probeExe -ArgumentList $args -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    $script:children.Add($p)
    if(!$p.WaitForExit(95000) -or $p.ExitCode -ne 0){throw 'Tagged readback probe did not complete normally'}
    $outRows=@(Get-Content -LiteralPath $out | ForEach-Object {Write-Host $_;if($_.StartsWith('{')){$_|ConvertFrom-Json -AsHashtable}})
    return @($outRows|Where-Object {$_.stage -eq 'result'})[0]
}
function ReleaseCheck {
    $zip=Join-Path $work 'MelosOfficial.zip'
    Download 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' $zip @('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
    $sha=CheckHash $zip '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
    $dist=Join-Path $work 'release'
    Expand-Archive -LiteralPath $zip -DestinationPath $dist
    $exe=ExploreExe $dist @('AFMediaBar.exe')
    BlockExternal $exe
    $profile=Join-Path $work 'release-profile'
    $null=New-Item -ItemType Directory -Path $profile
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"left":40,"top":40}}}' |
        Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
    $old=$env:AFMEDIABAR_DATA_DIR;try{$env:AFMEDIABAR_DATA_DIR=$profile;$m=StartOwned $exe '--startup'}finally{$env:AFMEDIABAR_DATA_DIR=$old}
    $ae=[Windows.Automation.AutomationElement]
    $until=[DateTime]::UtcNow.AddSeconds(14)
    do {
        $m.Refresh();if($m.HasExited){break}
        foreach($win in @(OwnWindows $m.Id)){
            foreach($line in @('MelosQA-Tone-Alpha','MelosQA-Tone-Beta','MelosQA-Tone-Alpha.wav','MelosQA-Tone-Beta.wav')){
                $x=FindUia $win ($ae::NameProperty) $line
                if($x -and !$x.Current.IsOffscreen){return @{started=$true;titleVisible=$line;transportTested=$false;sha256=$sha}}
            }
        }
        Start-Sleep -Milliseconds 350
    }while([DateTime]::UtcNow -lt $until)
    return @{started=!$m.HasExited;titleVisible=$null;transportTested=$false;sha256=$sha;note='No visible exact fixture title in official desktop card; no UI transport claim'}
}
try {
    Record 'HOST' @{os=$summary.os;build=$summary.build;architecture=$arch;interactive=$summary.interactive;session=$summary.session}
    foreach($id in @('AudioEndpointBuilder','Audiosrv')){try {Start-Service $id}catch {Say ('Audio service blocked: '+$_.Exception.Message)}}
    $summary.audioDevices=@(Get-CimInstance Win32_SoundDevice | Select-Object -ExpandProperty Name)
    $fx=Join-Path $work 'fixture'
    & python (Join-Path $PSScriptRoot '../player-compat/fixture.py') $fx
    if($LASTEXITCODE){throw 'Fixture generation failed'}
    $a=Join-Path $fx 'MelosQA-Tone-Alpha.wav'
    $b=Join-Path $fx 'MelosQA-Tone-Beta.wav'
    $m3u=Join-Path $fx 'play.m3u8'
    $bin=InstallCurrent
    BlockExternal $bin
    $pExe=(Resolve-Path -LiteralPath $Probe).Path; BlockExternal $pExe
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $cdp=$null;$rendererFile=Join-Path $Evidence 'player-renderer.ndjson'
    if($Player -in @('lx','any')){
        $cdp=LocalPort
        $proc=StartOwned $bin ("--force-renderer-accessibility --remote-debugging-address=127.0.0.1 --remote-debugging-port=$cdp "+(Quote $a))
    }else{
        $launchArguments=if($Player -in @('musicbee','musicbee-plugin')){ '/Play '+(Quote $a) }else{Quote $a}
        $proc=StartOwned $bin $launchArguments
    }
    $p=KeepPlayer $proc $bin
    if($p.Id -ne $proc.Id){$script:children.Add($p)}
    $summary.launch=@{success=$true;pid=$p.Id;title=$p.MainWindowTitle;processMode=(ProcModes $p);ownedExe=[IO.Path]::GetFileName($bin)}
    Record 'LAUNCHED' $summary.launch
    if($cdp){
        & node (Join-Path $PSScriptRoot 'context-local.mjs') $cdp $a 'native-choose' | Tee-Object -FilePath $rendererFile
        $selected=Fill-RealOpenDialog $p $a $b
        $summary.localInput=@{method='actual app My Lists right-click native chooser';filePicker=$selected;fixture=$true;rendererScriptExit=$LASTEXITCODE}
        Record 'Genuine_Picker' $selected
        Start-Sleep -Milliseconds 1700
        & node (Join-Path $PSScriptRoot 'context-local.mjs') $cdp $a 'select-and-play' | Tee-Object -Append -FilePath $rendererFile
    } else {
        $summary.localInput=@{method='passed the original tagged WAV with the player file-open command';fixture=$true}
        if($Player -in @('musicbee','musicbee-plugin')){
            $null=StartOwned $bin ('/Play '+(Quote $a))
        }
    }
    Start-Sleep -Milliseconds 1200
    $carrier=RunProbe 'initial' $true
    if(!$cdp -and !$carrier.engineFixture -and !$carrier.nativeFixture){
        try{$summary.localInput.openFileDialog=OpenNativeFixture $p $a}catch{$summary.localInput.openFileDialog=@{error=$_.Exception.Message}}
    }
    $first=@(AppWindows $p);Start-Sleep -Milliseconds 2100;$second=@(AppWindows $p)
    $summary.renderer=@{first=$first;second=$second;note='actual owned app UIA only; no media state is inferred just from a title'}
    $summary.renderer|ConvertTo-Json -Depth 9|Set-Content -LiteralPath (Join-Path $Evidence 'player-windows.json')
    foreach($w in $second){Record 'WINDOW_DETAIL' @{title=$w.title;keyLabels=@($w.labels | Where-Object {$_ -match 'MelosQA|play|audio|error|device|login|agreement|file|setup|output|scan|permission|[0-9]:[0-9]{2}|加载|错误|登录|许可|打开'} | Select-Object -First 14)}}
    $summary.sourceProbe=RunProbe 'tagged-source'
    if($summary.sourceProbe.engineFixture -or $summary.sourceProbe.nativeFixture){ $summary.release=ReleaseCheck }
    else {$summary.release=@{started=$false;note='Source fixture not detected; not counted as a packaged Melos failure without verified source input'}}
} catch { $summary.block=$_.Exception.Message; Say ('BLOCKED '+$summary.block) }
finally {
    $summary|ConvertTo-Json -Depth 16|Set-Content -LiteralPath (Join-Path $Evidence 'result.json') -Encoding utf8
    $s=[ordered]@{os=$summary.os;build=$summary.build;target=$Player;architecture=$arch;download=$summary.officialDownload;install=$summary.install;plugin=$summary.plugin;launch=$summary.launch;
     localInput=$summary.localInput;readback=$summary.sourceProbe;release=$summary.release;block=$summary.block}
    Record 'RESULT' $s
    foreach($p in $script:children){try{if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(1300)){$p.Kill($true)}}}catch{}}
    foreach($r in $script:firewalls){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
