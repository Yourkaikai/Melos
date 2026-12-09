# Actual release UI, not source-instrumented UI. Allowed only on an expendable GitHub-hosted VM.
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Run only in an isolated GitHub-hosted Windows desktop, never on a personal machine.'
}
$root=Join-Path $env:RUNNER_TEMP 'settings-design-evidence'
New-Item -ItemType Directory -Force $root | Out-Null
$journal=Join-Path $root 'observations.txt'
function Note([string]$text) { Write-Host $text; Add-Content -LiteralPath $journal -Value $text -Encoding utf8 }
$installer=Join-Path $env:RUNNER_TEMP 'Melos-Setup-V1.4.2.exe'
$target=Join-Path $env:RUNNER_TEMP 'MelosSettingsAudit'
$sha='5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1'
$url='https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-Setup-V1.4.2.exe'
Invoke-WebRequest -Uri $url -OutFile $installer -TimeoutSec 120
$bytes=(Get-Item $installer).Length
$downloadDigest=(Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
Note "Observed published installer size $bytes and SHA256 $downloadDigest."
if ($bytes -ne 125048417 -or $downloadDigest -ne $sha) { throw 'Unexpected release artifact; no execution.' }
Note "Published V1.4.2 installer: SHA-256 $sha; pinned source tag commit 87de4b108e848b898929a6796325bde43242093b."
$settings=Join-Path $env:LOCALAPPDATA 'AFMediaBar'
if (Test-Path $settings) { throw 'Product profile is not empty; screenshots must use a fresh disposable user profile.' }
$setup = Start-Process -FilePath $installer -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/MERGETASKS=!desktopicon',('/DIR="' + $target + '"')) -PassThru
if (!$setup.WaitForExit(130000)) { Stop-Process -Id $setup.Id; throw 'Official installer timed out.' }
if ($setup.ExitCode -ne 0) { throw "Official setup exit code $($setup.ExitCode)." }
$exe=Join-Path $target 'AFMediaBar.exe'
if (!(Test-Path $exe)) { throw 'Installed AFMediaBar.exe not found.' }
Note ("Installed product version: " + [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion)
$proc = Get-Process AFMediaBar -ErrorAction SilentlyContinue | Select-Object -First 1
if (!$proc) { $proc=Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru }
$melosPid = $proc.Id
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName UIAutomationClient
Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class SettingsLab {
  public delegate bool Visit(nint hwnd,nint arg);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,R,B; }
  [DllImport("user32.dll")] static extern bool EnumWindows(Visit fn,nint arg);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out int pid);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h,out RECT r);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h,StringBuilder t,int n);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint h,StringBuilder t,int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] static extern void mouse_event(uint flags,int x,int y,uint data,nuint extra);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(nint h);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint h);
  [DllImport("user32.dll")] static extern bool ShowWindow(nint h,int command);
  public static void TidyConsoleBackground() {
    EnumWindows(delegate(nint h,nint a) {
      if (!IsWindowVisible(h)) return true;
      var c=new StringBuilder(260); GetClassName(h,c,c.Capacity);
      if(c.ToString()=="ConsoleWindowClass" || c.ToString()=="CASCADIA_HOSTING_WINDOW_CLASS") ShowWindow(h,6);
      return true;
    },0);
  }
  [DllImport("user32.dll")] static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int t,uint flags);
  public static bool Resize(nint h,int x,int y,int w,int t) { return SetWindowPos(h,0,x,y,w,t,4); }
  public static void Move(int x,int y) { SetCursorPos(x,y); }
  public static void Wheel(int x,int y,int delta) { SetCursorPos(x,y); mouse_event(0x800,0,0,unchecked((uint)delta),0); }
  public static void Click(int x,int y,bool right=false) {
    if (!SetCursorPos(x,y)) throw new InvalidOperationException("Pointer move was blocked.");
    mouse_event(right ? 8u:2u,0,0,0,0); mouse_event(right ? 16u:4u,0,0,0,0);
  }
  public sealed class Window { public nint H; public int L,T,W,B; public string Title,Class; }
  public static Window[] Scan(int target) {
    var list=new List<Window>();
    EnumWindows(delegate(nint h,nint a) {
      int pid; GetWindowThreadProcessId(h,out pid);
      if (pid!=target || !IsWindowVisible(h)) return true;
      RECT r; if (!GetWindowRect(h,out r)) return true;
      var s=new StringBuilder(260); var c=new StringBuilder(260);
      GetWindowText(h,s,s.Capacity); GetClassName(h,c,c.Capacity);
      list.Add(new Window { H=h,L=r.L,T=r.T,W=r.R-r.L,B=r.B-r.T,Title=s.ToString(),Class=c.ToString() });
      return true;
    },0);
    return list.ToArray();
  }
}
'@
function Soon([scriptblock]$check,[int]$seconds=8) {
    $deadline=[DateTime]::UtcNow.AddSeconds($seconds)
    do { $found=& $check; if ($found) { return $found }; Start-Sleep -Milliseconds 280 } while ([DateTime]::UtcNow -lt $deadline)
}
function WindowRect([IntPtr]$hwnd) {
    $rc=[SettingsLab+RECT]::new()
    if (![SettingsLab]::GetWindowRect($hwnd,[ref]$rc)) { throw 'Cannot locate audited window.' }
    [Drawing.Rectangle]::FromLTRB($rc.L,$rc.T,$rc.R,$rc.B)
}
function All([System.Windows.Automation.AutomationElement]$node) {
    $node.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
}
function Usable($e) { try { $e -and !$e.Current.IsOffscreen -and !$e.Current.BoundingRectangle.IsEmpty -and $e.Current.BoundingRectangle.Width -ge 4 } catch { $false } }
function Named($node, [string[]]$names) {
    All $node | Where-Object { (Usable $_) -and $_.Current.Name -in $names } |
        Sort-Object { 
            switch ($_.Current.ControlType.ProgrammaticName) {
                'ControlType.MenuItem' {0}; 'ControlType.TabItem' {1}; 'ControlType.ListItem' {2}; 'ControlType.Button' {3}; default {4}
            }
        } | Select-Object -First 1
}
function ClickUI($node) {
    $bounds=$node.Current.BoundingRectangle
    if (!(Usable $node)) { throw "Control not on screen: $($node.Current.Name)" }
    Note ("Click " + $node.Current.ControlType.ProgrammaticName + " '" + $node.Current.Name + "'")
    [SettingsLab]::Click([int]($bounds.Left+$bounds.Width/2),[int]($bounds.Top+$bounds.Height/2))
    Start-Sleep -Milliseconds 700
}
function UiNames($node,[string]$step) {
    Note "Automation-visible $step controls:"
    All $node | Where-Object { Usable $_ } | ForEach-Object {
        try {
            if ($_.Current.Name -or $_.Current.AutomationId) {
                "{0} | {1} | {2}" -f $_.Current.ControlType.ProgrammaticName, $_.Current.Name, $_.Current.AutomationId
            }
        } catch {}
    } | Select-Object -Unique -First 65 | ForEach-Object { Note $_ }
}
function Capture([string]$step,[Drawing.Rectangle]$requested) {
    $screen=[Windows.Forms.SystemInformation]::VirtualScreen
    $r=[Drawing.Rectangle]::Intersect($requested,$screen)
    if ($r.Width -lt 80 -or $r.Height -lt $(if ($step -eq '01-taskbar-entry') { 36 } else { 60 })) { throw "Unusable $step capture rect $r" }
    $b=[Drawing.Bitmap]::new($r.Width,$r.Height)
    $g=[Drawing.Graphics]::FromImage($b)
    $path=Join-Path $root "$step.jpg"
    try {
        $g.CopyFromScreen($r.Location,[Drawing.Point]::Empty,$r.Size)
        $colors=[Collections.Generic.HashSet[int]]::new()
        for ($y=0;$y -lt $b.Height;$y+=7) {
            for ($x=0;$x -lt $b.Width;$x+=7) { [void]$colors.Add($b.GetPixel($x,$y).ToArgb()) }
        }
        if ($colors.Count -lt 10) { throw "Discarded almost-flat frame: $step; $($colors.Count) sampled colors." }
        $params=[Drawing.Imaging.EncoderParameters]::new(1)
        $params.Param[0]=[Drawing.Imaging.EncoderParameter]::new([Drawing.Imaging.Encoder]::Quality,[long]77)
        $codec=[Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
        $b.Save($path,$codec,$params)
        $params.Dispose()
    } finally { $g.Dispose(); $b.Dispose() }
    $bytes=[IO.File]::ReadAllBytes($path)
    Note "Frame ${step}: $($r.Width)x$($r.Height), $($bytes.Length) bytes, $($colors.Count) sampled colors."
    $encoded=[Convert]::ToBase64String($bytes)
    for($i=0;$i -lt $encoded.Length;$i+=5200) { Write-Host ("FRAME_" + $step + ":" + $encoded.Substring($i,[Math]::Min(5200,$encoded.Length-$i))) }
}
$screen=[Windows.Forms.Screen]::PrimaryScreen.Bounds
Note "Windows version $([Environment]::OSVersion.VersionString), viewport $($screen.Width)x$($screen.Height). Fresh settings; no real user data."
$desktop=[System.Windows.Automation.AutomationElement]::RootElement
# The release can draw the idle icon under Explorer's taskbar rather than owning a top-level HWND.
# For this exact runner viewport, the prior frame put the published Melos idle disc at (29, 744).
# Take a new baseline frame and still require a Melos-owned Settings item after this right-click.
[SettingsLab]::TidyConsoleBackground()
[SettingsLab]::Move([int]($screen.Width/2),70)
Start-Sleep -Seconds 6
$bar = [SettingsLab]::Scan($melosPid) |
    Where-Object { $_.W -ge 18 -and $_.W -le 520 -and $_.B -ge 18 -and $_.B -le 70 -and $_.T -gt $screen.Bottom-100 } |
    Sort-Object L | Select-Object -First 1
[SettingsLab]::Scan($melosPid) | ForEach-Object { Note "Visible app window: '$($_.Title)' $($_.Class) [$($_.L),$($_.T) $($_.W)x$($_.B)]" }
$cBar=[Drawing.Rectangle]::new($screen.Left,$screen.Bottom-46,$screen.Width,46)
Capture '01-taskbar-entry' $cBar
if ($bar) {
    [SettingsLab]::Click([int]($bar.L+$bar.W/2),[int]($bar.T+$bar.B/2),$true)
} elseif ($screen.Width -eq 1024 -and $screen.Height -eq 768) {
    Note 'The release uses an Explorer-hosted taskbar icon. Testing the observed idle icon position.'
    [SettingsLab]::Click($screen.Left+29,$screen.Bottom-24,$true)
} else {
    throw 'No verified taskbar interaction point on this screen size.'
}
$menu = Soon {
    $owner=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$melosPid)
    $desktop.FindAll([System.Windows.Automation.TreeScope]::Children,$owner) |
        ForEach-Object { Named $_ @('Settings','设置','設定') } | Select-Object -First 1
} 8
if (!$menu) {
    Start-Sleep -Milliseconds 450
    throw 'The right-click menu did not expose its Settings item to Windows UI Automation.'
}
$walk=[System.Windows.Automation.TreeWalker]::ControlViewWalker
$parent=$walk.GetParent($menu)
$menuRect=$null
for ($hop=0;$hop -lt 7 -and $parent;$hop++) {
    $bounds=$parent.Current.BoundingRectangle
    if (!$bounds.IsEmpty -and $bounds.Width -ge 170 -and $bounds.Width -le 330 -and
        $bounds.Height -ge 190 -and $bounds.Height -le 500) {
        $menuRect=[Drawing.Rectangle]::FromLTRB([int]($bounds.Left+2),[int]($bounds.Top+2),[int]($bounds.Right-2),[int]($bounds.Bottom-2))
        break
    }
    $parent=$walk.GetParent($parent)
}
if ($menuRect) { Capture '02-settings-menu' $menuRect }
elseif ($screen.Width -eq 1024 -and $screen.Height -eq 768) { Capture '02-settings-menu' ([Drawing.Rectangle]::new(39,376,260,352)) }
else { Note 'Settings item was verified, but its menu bounds were unavailable for a tight screenshot.' }
ClickUI $menu
$window=Soon { [SettingsLab]::Scan($melosPid) | Where-Object { $_.Title -eq 'Melos' -and $_.W -ge 700 -and $_.B -ge 470 } | Select-Object -First 1 } 12
if (!$window) { throw 'Settings window did not open through the real taskbar menu.' }
[SettingsLab]::SetForegroundWindow($window.H) | Out-Null
Start-Sleep -Milliseconds 600
$node=[System.Windows.Automation.AutomationElement]::FromHandle($window.H)
$dpi=[SettingsLab]::GetDpiForWindow($window.H)
Note "Settings window effective DPI = $dpi."
Capture '03-settings-default' (WindowRect $window.H)
UiNames $node 'settings default'
# Prefer actual Chinese interface; the fresh settings flow above remains preserved.
$application=Named $node @('Application','应用程序','應用程式','应用')
if ($application) {
    ClickUI $application
    $language = All $node | Where-Object {
        (Usable $_) -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.ComboBox'
    } | Select-Object -First 1
    if ($language) {
        ClickUI $language
        $zh=Soon { Named $desktop @('简体中文','Simplified Chinese','Chinese (Simplified)','簡體中文') } 3
        if ($zh) {
            ClickUI $zh
            Note 'Changed only the test UI language through its actual Application page.'
        } else { [Windows.Forms.SendKeys]::SendWait('{ESC}'); Note 'Chinese selector not confirmed; continuing via the displayed language.' }
    }
}
$capsule=Named $node @('Capsule','胶囊','膠囊')
if (!$capsule) { UiNames $node 'unmatched navigation'; throw 'Capsule navigation not visible.' }
ClickUI $capsule
Capture '04-capsule' (WindowRect $window.H)
UiNames $node 'capsule'
# The official capsule is still at its initial offset here; grab the true short-window hero
# before any search or scroll interaction, then return to the exact normal geometry.
$wideCapsule=WindowRect $window.H
$nativeNW=[int](720*$dpi/96.0);$nativeNH=[int](496*$dpi/96.0)
if($screen.Width -lt $nativeNW -or $screen.Height -lt $nativeNH){throw 'Runner cannot show official short capsule window.'}
[SettingsLab]::Resize($window.H,[int](($screen.Width-$nativeNW)/2),[int](($screen.Height-$nativeNH)/2),$nativeNW,$nativeNH) | Out-Null
Start-Sleep -Milliseconds 650
Capture '04b-native-short-capsule' (WindowRect $window.H)
[SettingsLab]::Resize($window.H,$wideCapsule.Left,$wideCapsule.Top,$wideCapsule.Width,$wideCapsule.Height) | Out-Null
Start-Sleep -Milliseconds 650
$lyrics=Named $node @('Lyrics','歌词','歌詞')
if (!$lyrics) { throw 'Lyrics navigation not visible.' }
ClickUI $lyrics
Capture '05-lyrics' (WindowRect $window.H)
UiNames $node 'lyrics'
$search=All $node | Where-Object {
    (Usable $_) -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit' -and (
        $_.Current.AutomationId -eq 'SearchInput' -or $_.Current.Name -in @('搜索设置','搜尋設定','Search settings','搜索設定'))
} | Select-Object -First 1
if (!$search) { throw 'Search field not visible or does not expose an Edit automation element.' }
$search.SetFocus()
$state=$null
if (!$search.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern,[ref]$state)) { throw 'Search field has no ValuePattern.' }
$query=if ($search.Current.Name -eq 'Search settings') { 'font' } else { '字号' }
$state.SetValue($query)
Start-Sleep -Milliseconds 650
Capture '06-search-results' (WindowRect $window.H)
UiNames $node 'search'
[Windows.Forms.SendKeys]::SendWait('{ENTER}')
Start-Sleep -Milliseconds 850
Capture '07-search-target' (WindowRect $window.H)
UiNames $node 'search target'
$search.SetFocus()
$state.SetValue('zzq-melos-none')
Start-Sleep -Milliseconds 450
Capture '08-search-empty' (WindowRect $window.H)
[Windows.Forms.SendKeys]::SendWait('{ESC}')
$scale=$dpi/96.0
$nw=[int](720*$scale);$nh=[int](496*$scale)
if ($screen.Width -lt $nw -or $screen.Height -lt $nh) { throw 'Runner cannot fit the true minimum settings size.' }
[SettingsLab]::Resize($window.H,[int](($screen.Width-$nw)/2),[int](($screen.Height-$nh)/2),$nw,$nh) | Out-Null
Start-Sleep -Milliseconds 650
Capture '09-narrow-search-target' (WindowRect $window.H)
$fold = Named $node @('胶囊内容','膠囊內容','Capsule content')
if ($fold) {
    $bounds = $fold.Current.BoundingRectangle
    $real = WindowRect $window.H
    if ($bounds.Top -ge $real.Top+60 -and $bounds.Bottom -lt $real.Bottom-8) {
        ClickUI $fold
        Capture '09b-narrow-capsule-collapsed' (WindowRect $window.H)
    }
}
$lyrics = Named $node @('Lyrics','歌词','歌詞')
if ($lyrics) { ClickUI $lyrics; Capture '10-narrow-lyrics' (WindowRect $window.H) }
$area=WindowRect $window.H
$advanced=$null
for ($scroll=0;$scroll -lt 6;$scroll++) {
    $advanced=Named $node @('更多歌词选项','更多歌詞選項','More lyric options','More lyrics options','More lyrics settings','Additional lyric options')
    if ($advanced) {
        $r=$advanced.Current.BoundingRectangle
        if ($r.Top -ge $area.Top+70 -and $r.Bottom -le $area.Bottom-16) { break }
        $advanced=$null
    }
    [SettingsLab]::Wheel($area.Right-120,$area.Top+245,-270)
    Start-Sleep -Milliseconds 500
}
if ($advanced) {
    Capture '11-narrow-collapsed-group' (WindowRect $window.H)
    ClickUI $advanced
    Capture '12-narrow-toggled-group' (WindowRect $window.H)
    UiNames $node 'narrow, toggled group'
} else {
    Note 'The More lyric options group header could not be proved visible in the narrow flow.'
}

# A re-audit of the second native search result: verify that the original slider is real
# and its accessibility range agrees with the official tag. Leave the installed value untouched.
$rw=[int](840*$scale);$rh=[int](640*$scale)
if ($screen.Width -ge $rw -and $screen.Height -ge $rh) {
    [SettingsLab]::Resize($window.H,[int](($screen.Width-$rw)/2),[int](($screen.Height-$rh)/2),$rw,$rh) | Out-Null
    Start-Sleep -Milliseconds 600
}
$appearance=Named $node @('Appearance','外观','外觀')
if (!$appearance) { Note 'Appearance navigation unavailable after narrow-window review; no native slider claim.' }
else {
    ClickUI $appearance
    $box=WindowRect $window.H
    $fontSlider=$null
    $range=$null
    for($j=0;$j -lt 7 -and !$fontSlider;$j++){
        foreach($item in @(All $node | Where-Object {
                (Usable $_) -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Slider'})){
            $candidate=$null
            if(!$item.TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern,[ref]$candidate)){continue}
            if($candidate.Current.Minimum -eq 80 -and $candidate.Current.Maximum -eq 125){
                $r=$item.Current.BoundingRectangle
                if($r.Top -ge $box.Top+96 -and $r.Bottom -le $box.Bottom-10){
                    $fontSlider=$item;$range=$candidate;break
                }
            }
        }
        if(!$fontSlider){[SettingsLab]::Wheel($box.Right-132,$box.Top+215,-120);Start-Sleep -Milliseconds 480}
    }
    if($fontSlider) {
        $mediaSizeLabel=Named $node @('媒体文字大小','媒體文字大小','Media text size')
        if($mediaSizeLabel) {
            Note "Native Appearance media-text-size slider: $($mediaSizeLabel.Current.Name); current=$($range.Current.Value) range=$($range.Current.Minimum)..$($range.Current.Maximum) percent. Read only."
            Capture '16-native-media-text-size' (WindowRect $window.H)
        } else {
            Note "Native Appearance range 80..125, current=$($range.Current.Value). UI Automation did not expose the row name; verify visually in frame 16. Read only."
            Capture '16-native-media-text-size' (WindowRect $window.H)
            UiNames $node 'Appearance around slider'
        }
    } else {
        Note 'The native Appearance 80..125 media text size slider could not be proved visible; source-only evidence for its range.'
    }
}
Note 'This capture does not establish keyboard traversal, screen-reader narration, high DPI scaling, or 100% task completion.'
