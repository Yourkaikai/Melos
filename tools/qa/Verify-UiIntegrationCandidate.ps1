# Actual WPF candidate UI. Allowed only on this branch and an expendable GitHub-hosted VM.
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Run only in an isolated GitHub-hosted Windows desktop, never on a personal machine.'
}
$root=Join-Path $env:RUNNER_TEMP 'settings-ui-bundle-evidence'
New-Item -ItemType Directory -Force $root | Out-Null
$journal=Join-Path $root 'observations.txt'
function Note([string]$text) { Write-Host $text; Add-Content -LiteralPath $journal -Value $text -Encoding utf8 }
if($env:GITHUB_REF -ne 'refs/heads/qa/melos-ui-integration-v142-20261209'){throw 'This fixture only executes the authorized settings QA branch.'}
$head=(git rev-parse HEAD).Trim()
if($LASTEXITCODE -ne 0 -or $head -ne $env:GITHUB_SHA){throw 'Checkout mismatch; no UI evaluation performed.'}
$bin=Join-Path $env:RUNNER_TEMP 'melos-wpf-candidate'
$exe=Join-Path $bin 'AFMediaBar.exe'
if(!(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Candidate built from this checkout was not found.'}
if(Get-Process AFMediaBar -ErrorAction SilentlyContinue){throw 'Pre-existing app process on runner; refusing to test another binary.'}
$settings=Join-Path $env:LOCALAPPDATA 'AFMediaBar'
if(Test-Path $settings){throw 'Not a clean disposable profile.'}
Note "WPF candidate source $head, scoped branch. Compiled candidate SHA256 $((Get-FileHash $exe).Hash). Published V1.4.2 is the comparison only."
$proc=Start-Process -FilePath $exe -WorkingDirectory $bin -PassThru
$melosPid=$proc.Id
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

function ReqId([string]$id) {
    $found=Soon { All $node | Where-Object { (Usable $_) -and $_.Current.AutomationId -eq $id } | Select-Object -First 1 } 3
    if(!$found){ throw "Visible native control $id not found." }
    $found
}
function ReqNamed([string[]]$names) {
    $found=Soon { Named $node $names } 3
    if(!$found){ throw ("Visible native control not found: " + ($names -join ', ')) }
    $found
}
function State($ctrl) {
    $pattern=$null
    if($ctrl.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)){
        return [bool]$pattern.Current.IsSelected
    }
    $pattern=$null
    if($ctrl.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)){
        return $pattern.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On
    }
    throw "Native control $($ctrl.Current.AutomationId)/$($ctrl.Current.Name) exposes neither selection nor toggle state."
}
function GoCapsule() { ClickUI (ReqNamed @('Capsule','胶囊','膠囊')) }
function GoLyrics() { ClickUI (ReqNamed @('Lyrics','歌词','歌詞')) }
function Set-Language([string[]]$choices) {
    ClickUI (ReqNamed @('Application','应用程序','應用程式','应用','應用'))
    $language = All $node | Where-Object { (Usable $_) -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.ComboBox' } | Select-Object -First 1
    if(!$language){throw 'Product language selector did not appear.'}
    ClickUI $language
    $option=Soon { Named $desktop $choices } 3
    if(!$option){throw ("Product language option not shown: " + ($choices -join ', '))}
    ClickUI $option
}
function Check-Hero() {
    $t=ReqId 'PreviewTrackTitle'
    $r=$t.Current.BoundingRectangle;$w=WindowRect $window.H
    if($r.Top -lt $w.Top+95 -or $r.Bottom -gt $w.Bottom-48 -or $r.Left -lt $w.Left+185 -or $r.Right -gt $w.Right-12){
        throw "Native capsule preview title out of viewport at $w : $r."
    }
    Note "Original native preview title remains wholly visible at $($w.Width)x$($w.Height): $($t.Current.Name)."
}
function Check-Material([string]$existingName,[string]$copy,[bool]$choose,[string]$slider=''){
    $option=ReqId $existingName
    if($choose){ClickUI $option;$option=ReqId $existingName}
    if(!(State $option)){throw "Original material control $existingName not selected."}
    $help=[string]$option.GetCurrentPropertyValue([System.Windows.Automation.AutomationElement]::HelpTextProperty)
    $hint=ReqId 'CapsuleMaterialHint'
    if($hint.Current.Name -ne $copy -or $help -ne $copy){throw "Visible copy/accessibility help mismatch for $existingName."}
    $w=WindowRect $window.H;$raw=$hint.Current.BoundingRectangle;$or=$option.Current.BoundingRectangle
    if($raw.Top -lt $or.Bottom-2 -or $raw.Bottom -gt $w.Bottom-9 -or $raw.Right -gt $w.Right-8){
        throw "Material cue not below the controls and wholly visible for $existingName."
    }
    if($slider){
        $range=$null;$s=ReqId $slider
        if(!$s.TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern,[ref]$range)){
            throw "Original $slider no longer exposes a slider value."
        }
        Note "Original $slider range: $($range.Current.Minimum)..$($range.Current.Maximum), current $($range.Current.Value)."
    }
    Note "Material selected, contextual inline copy and option accessibility help agree: $existingName : $copy"
}
function Size-Candidate([int]$clientWidth,[int]$clientHeight) {
    $nW=[int]($clientWidth*$dpi/96.0);$nH=[int]($clientHeight*$dpi/96.0)
    if($screen.Width -lt $nW -or $screen.Height -lt $nH){throw 'Runner cannot fit requested settings geometry.'}
    [SettingsLab]::Resize($window.H,[int](($screen.Width-$nW)/2),[int](($screen.Height-$nH)/2),$nW,$nH) | Out-Null
    Start-Sleep -Milliseconds 680
    $rect=WindowRect $window.H
    if($rect.Width -ne $nW -or $rect.Height -ne $nH){throw "Unexpected native rectangle $rect, expected $nW x $nH."}
    Note "Verified settings window $($rect.Width)x$($rect.Height) at $dpi DPI."
}
function Cycle-Toggle([string]$id) {
    $before=State (ReqId $id)
    ClickUI (ReqId $id)
    $after=State (ReqId $id)
    if($after -eq $before){throw "Existing switch $id did not change state."}
    ClickUI (ReqId $id)
    if((State (ReqId $id)) -ne $before){throw "Existing switch $id did not return to its state."}
    Note "Existing $id switch: $before -> $after -> $before."
}
function Theme([string]$id) {
    ClickUI (ReqNamed @('Appearance','外观','外觀'))
    ClickUI (ReqId $id)
    if(!(State (ReqId $id))){throw "Existing theme option $id didn't select."}
    GoCapsule
}
function Pixel([string]$frame) {
    $bitmap=[Drawing.Bitmap]::new((Join-Path $root "$frame.jpg"))
    try { [int]$bitmap.GetPixel(127,33).R }
    finally {$bitmap.Dispose()}
}

$clear='CapsuleBackgroundTransparentOption'
$hans='让任务栏原有背景透出来。'
$hant='讓工作列原本的背景透出。'
$en='Lets the taskbar background show through.'
GoCapsule
Check-Hero
Check-Material $clear $en $false
Capture '04-english-original-hero-and-material' (WindowRect $window.H)

Set-Language @('简体中文','Simplified Chinese','Chinese (Simplified)')
GoCapsule
Check-Material $clear $hans $false
$labels=@('胶囊','歌词','外观','交互','媒体与通知','应用','关于与更新','请喝奶茶')
foreach($label in $labels){$null=ReqNamed @($label)}
Note 'All eight original Simplified Chinese navigation labels are visible.'
Theme 'LightThemeOption'
Size-Candidate 840 640
Check-Hero
Capture '05-light-capsule-840x640' (WindowRect $window.H)

Check-Material 'CapsuleBackgroundFrostedOption' '加入均匀雾面，浓度可调。' $true 'CapsuleFrostedIntensitySlider'
Capture '06-light-matte-original-adjustment' (WindowRect $window.H)
Check-Material 'CapsuleBackgroundAlbumColorOption' '有封面时，用封面颜色为背景着色。' $true 'CapsuleAlbumOpacitySlider'
Check-Material 'CapsuleBackgroundSolidColorOption' '自定义底色和不透明度。' $true
Check-Material $clear $hans $true
ClickUI (ReqId 'FixedWidthOption')
$range=$null
if(!(State (ReqId 'FixedWidthOption')) -or !((ReqId 'FixedWidthSlider').TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern,[ref]$range))){
    throw 'Existing fixed-width option and adjustable range no longer reachable.'
}
ClickUI (ReqId 'AutomaticWidthOption')
if(!(State (ReqId 'AutomaticWidthOption'))){throw 'Auto width did not restore.'}
Note 'Existing fixed width slider retained; width restored to original Auto setting.'
Size-Candidate 720 496
Check-Hero
Check-Material $clear $hans $false
Capture '07-light-capsule-720x496' (WindowRect $window.H)
Size-Candidate 840 496
Check-Hero
Check-Material $clear $hans $false
Capture '08-light-capsule-840x496' (WindowRect $window.H)

Size-Candidate 840 640
$position=ReqNamed @('位置','Position','位置設定')
ClickUI $position
if(!(State (ReqNamed @('位置','Position','位置設定')))){throw 'Existing position header did not expand.'}
Capture '09-capsule-position-expanded-without-rule' (WindowRect $window.H)
ClickUI (ReqNamed @('位置','Position','位置設定'))
if(State (ReqNamed @('位置','Position','位置設定'))){throw 'Existing position header did not collapse.'}
Note 'Original Position foldout expanded and collapsed.'
Capture '10-capsule-position-collapsed' (WindowRect $window.H)

GoLyrics
$globalCue='Windows 动画效果已关闭，任务栏流光和逐字高亮不会播放。'
$visualAction=Named $node @('打开视觉效果设置')
if($visualAction){
    $globalText=ReqNamed @($globalCue)
    Note 'With system animations off, native global note still names both effects and retains the original Windows action.'
}else{
    Note 'Global animation note is hidden on this Windows run; its enabled-animation condition is not modified.'
}
Capture '11-light-lyrics-global-note' (WindowRect $window.H)
Cycle-Toggle 'ShowLyricsToggle'
Cycle-Toggle 'SyllableHighlightToggle'
Cycle-Toggle 'LyricDrumToggle'
$next=All $node | Where-Object { (Usable $_) -and $_.Current.AutomationId -eq 'CapsuleNextLineToggle' } | Select-Object -First 1
if(!$next){
    $box=WindowRect $window.H
    [SettingsLab]::Wheel($box.Right-130,$box.Top+420,-130);Start-Sleep -Milliseconds 600
}
Cycle-Toggle 'CapsuleNextLineToggle'

[SettingsLab]::SetForegroundWindow($window.H) | Out-Null
[Windows.Forms.SendKeys]::SendWait('^f');Start-Sleep -Milliseconds 320
$search=ReqId 'SearchInput'
if(!$search.Current.HasKeyboardFocus){throw 'Native Ctrl+F did not focus the original search.'}
$v=$null
if(!$search.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern,[ref]$v)){throw 'Original search does not expose input ValuePattern.'}
$v.SetValue('字号');Start-Sleep -Milliseconds 440
Capture '12-native-keyboard-find' (WindowRect $window.H)
[Windows.Forms.SendKeys]::SendWait('{ESC}');Start-Sleep -Milliseconds 380
if($v.Current.Value -ne '字号' -or $search.Current.HasKeyboardFocus){throw 'Existing native Escape did not retain search text and leave search focus.'}
[Windows.Forms.SendKeys]::SendWait('^f');Start-Sleep -Milliseconds 300
if(!((ReqId 'SearchInput').Current.HasKeyboardFocus)){throw 'Native Ctrl+F did not return to the retained query.'}
[Windows.Forms.SendKeys]::SendWait('{ENTER}');Start-Sleep -Milliseconds 840
if($v.Current.Value -ne ''){throw 'Existing native Enter did not activate a search result.'}
$content=ReqNamed @('胶囊内容','Capsule content','膠囊內容')
if(!(State $content)){throw 'Existing font-search open-group behavior changed; no search route was supposed to change.'}
Capture '13-native-keyboard-search-existing-target' (WindowRect $window.H)
Note 'Real Ctrl+F / Escape / Enter crossed pages and reached the existing default Capsule content group. Search routing, including other hits, was not redesigned.'

Theme 'DarkThemeOption'
$scroll=ReqId 'PageScroll'
$sp=$null
if($scroll.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern,[ref]$sp) -and $sp.Current.VerticallyScrollable){
    $sp.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll,0)
    Start-Sleep -Milliseconds 500
}
Check-Material $clear $hans $false
Check-Hero
Capture '14-dark-capsule-840x640' (WindowRect $window.H)
if(((Pixel '05-light-capsule-840x640')-(Pixel '14-dark-capsule-840x640')) -lt 60){
    throw 'App theme had not visibly switched between the light and dark captures.'
}
Note 'Light and dark captures differ in the window background, not just a selected setting.'
GoLyrics
Size-Candidate 720 496
Capture '15-dark-lyrics-720x496' (WindowRect $window.H)
Size-Candidate 840 640
Set-Language @('繁體中文','Traditional Chinese','Chinese (Traditional)')
GoCapsule
Check-Material $clear $hant $false
Capture '16-traditional-chinese-material' (WindowRect $window.H)
Note 'Scope: real QA WPF through the real entry, Windows Server desktop only. No mixed DPI, Narrator speech, third-party taskbar compatibility or playback timing tested. No executable attached.'
Note 'NATIVE-CANDIDATE-PASS'


# The following handoff stays inside the same real AFMediaBar process with no media account.
# Track/timing-dependent geometry and deliberate writer failures are checked separately by
# the unchanged native WPF probes supplied by the two card QA branches.
function Find-AppCard([string]$label) {
    $found=Soon { [SettingsLab]::Scan($melosPid) | Where-Object { $_.Title -eq $label -and $_.W -gt 240 -and $_.B -gt 220 } | Select-Object -First 1 } 9
    if(!$found){throw "The real process did not open $label through the existing taskbar route."}
    $found
}
function AppId([string]$id, [bool]$popup=$false, [bool]$required=$true) {
    $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
    $realm=if($popup){$desktop}else{[System.Windows.Automation.AutomationElement]::FromHandle($script:card.H)}
    $read={
        $realm.FindAll([System.Windows.Automation.TreeScope]::Descendants,$condition) |
            Where-Object { (Usable $_) -and $_.Current.ProcessId -eq $melosPid } | Select-Object -First 1
    }
    $found=if($required){Soon $read 3}else{& $read}
    if(!$found -and $required){
        UiNames ([System.Windows.Automation.AutomationElement]::FromHandle($script:card.H)) "visible native card controls"
        throw "Native candidate did not expose $id in its visible card/popup."
    }
    $found
}
function Intersects($a,$b) {
    [Math]::Min($a.Right,$b.Right)-[Math]::Max($a.Left,$b.Left) -gt 0.75 -and
    [Math]::Min($a.Bottom,$b.Bottom)-[Math]::Max($a.Top,$b.Top) -gt 0.75
}
function Layout-Check([string]$prefix,[string]$more,[string]$lyric) {
    $windowBox=WindowRect $script:card.H
    $tools=@((AppId $more),(AppId $lyric))
    $protectedIds=if($prefix -eq 'wide'){ @('WidePrevButton','WidePlayButton','WideNextButton','WideProgressSlider') }
        else {@('PreviousButton','PlayButton','NextButton','ProgressSlider')}
    $physicalBounds=@()
    foreach($id in $protectedIds){
        $el=AppId $id $false $false
        if(!$el){
            # An idle card does not prove playback-dependent input. Actual non-overlap
            # with synthetic active track is required independently by the rail fixture.
            Note "Connected-media rectangle $id not exposed by this idle app card."
            continue
        }
        $physicalBounds+=@{Id=$id;Rect=$el.Current.BoundingRectangle}
    }
    $r=$tools[0].Current.BoundingRectangle
    if(($r.Left+$r.Width/2) -lt $windowBox.Left+$windowBox.Width*0.52 -or
       ($r.Top+$r.Height/2) -lt $windowBox.Top+$windowBox.Height*0.68){
        throw "Actual $prefix More action did not land at the lower right."
    }
    $q=$tools[1].Current.BoundingRectangle
    if(Intersects $r $q){throw "Actual $prefix More/lyrics hit boxes overlap."}
    foreach($b in $physicalBounds){
        if((Intersects $r $b.Rect) -or (Intersects $q $b.Rect)){
            throw "Actual $prefix bottom tools overlap $($b.Id)."
        }
    }
    Note "Actual $prefix bottom-right More, lyric checkbox, and $($physicalBounds.Count) exposed primary/seek rectangles have no shared hit area."
}
function Focus-Card([string]$id) {
    [SettingsLab]::SetForegroundWindow($script:card.H) | Out-Null
    $control=AppId $id
    $control.SetFocus()
    Start-Sleep -Milliseconds 145
    if(!((AppId $id).Current.HasKeyboardFocus)){throw "Real $id did not receive native keyboard focus."}
}
function Native-Lyrics([string]$kind,[string]$id) {
    $el=AppId $id
    if($el.Current.ControlType.ProgrammaticName -ne 'ControlType.CheckBox'){
        throw "Actual $id lost the native checkbox role."
    }
    $before=State $el
    Focus-Card $id
    [Windows.Forms.SendKeys]::SendWait(' ');Start-Sleep -Milliseconds 700
    if((State (AppId $id)) -eq $before){throw "Native Space did not change the visible $kind lyric state."}
    if(!((AppId $id).Current.HasKeyboardFocus)){throw "Native $kind lyrics lost keyboard focus after toggle."}
    Capture "23-$kind-actual-lyrics-after-space" (WindowRect $script:card.H)
    [Windows.Forms.SendKeys]::SendWait(' ');Start-Sleep -Milliseconds 700
    if((State (AppId $id)) -ne $before){throw "Native $kind lyrics did not restore with the same shortcut."}
    Note "$kind real lyrics checkbox changed state and restored, with native focus preserved."
}
function Native-Actions([string]$kind,[string]$id) {
    # Use Windows keyboard on the real focused WPF utility button.
    Focus-Card $id
    [Windows.Forms.SendKeys]::SendWait(' ');Start-Sleep -Milliseconds 450
    $wide=AppId 'PopStyleWide' $true
    $popupAction=AppId 'PopCloseCardButton' $true
    if(!$wide.Current.HasKeyboardFocus){throw "Actual $kind card More menu did not focus the first style action."}
    $trigger=(AppId $id).Current.BoundingRectangle
    if($wide.Current.BoundingRectangle.Top -gt $trigger.Top){throw "Actual $kind settings menu did not open above its bottom anchor."}
    Capture "24-$kind-actual-bottom-settings" (WindowRect $script:card.H)
    [Windows.Forms.SendKeys]::SendWait('{ESC}');Start-Sleep -Milliseconds 600
    if((AppId 'PopCloseCardButton' $true $false) -or !((AppId $id).Current.HasKeyboardFocus)){
        throw "Actual $kind Escape did not close the settings menu and restore its bottom-anchor focus."
    }
    Note "$kind real bottom-right settings menu opened above its anchor; Esc restored keyboard focus."
}

Set-Language @('简体中文','Simplified Chinese','Chinese (Simplified)')
GoCapsule
Size-Candidate 720 496
Check-Hero
Check-Material $clear $hans $false
Capture '20-settings-just-before-card-handoff' (WindowRect $window.H)
[SettingsLab]::SetForegroundWindow($window.H) | Out-Null
[Windows.Forms.SendKeys]::SendWait('%{F4}');Start-Sleep -Milliseconds 530
if([SettingsLab]::Scan($melosPid) | Where-Object { $_.H -eq $window.H }){
    throw 'The app settings window did not close before the real card handoff.'
}
# The settings witness already located the live taskbar entry earlier in this same process.
if($bar){
    [SettingsLab]::Click([int]($bar.L+$bar.W/2),[int]($bar.T+$bar.B/2),$true)
} elseif($screen.Width -eq 1024 -and $screen.Height -eq 768) {
    [SettingsLab]::Click(29,744,$true)
} else { throw 'No verified taskbar position for the settings-to-card handoff.' }
$entry=Soon {
    $match=Named $desktop @('独立桌面卡片')
    if($match -and $match.Current.ProcessId -eq $melosPid){$match}
} 5
if(!$entry){throw 'Actual app taskbar menu did not expose the existing standalone-card action.'}
ClickUI $entry
$script:card=Find-AppCard 'Melos 桌面音乐卡片'
Note "Both native settings and card were opened from the same process PID $melosPid through the existing taskbar."
[SettingsLab]::SetForegroundWindow($script:card.H) | Out-Null
Layout-Check portrait 'StyleButton' 'LyricsToggleButton'
Capture '21-real-card-portrait' (WindowRect $script:card.H)
Native-Actions portrait 'StyleButton'
Native-Lyrics portrait 'LyricsToggleButton'
ClickUI (AppId 'StyleButton')
ClickUI (AppId 'PopStyleWide' $true)
$script:card=Find-AppCard 'Melos 桌面音乐卡片'
Layout-Check wide 'WideStyleButton' 'WideLyricsToggleButton'
Capture '22-real-card-wide' (WindowRect $script:card.H)
Native-Actions wide 'WideStyleButton'
Native-Lyrics wide 'WideLyricsToggleButton'
Note 'LIVE-SETTINGS-TO-CARD-PASS: original taskbar entry, short settings, native portrait/wide card, bottom settings, original focus, and original lyrics toggle.'
Note 'No account, connected playback, external lyric provider, mixed DPI, or Narrator speech was exercised by this process smoke.'
