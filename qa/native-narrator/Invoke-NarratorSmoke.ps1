# Disposable Microsoft Windows Narrator black-box smoke. No app/UIA text counts as spoken.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REF -ne 'refs/heads/qa/native-narrator-cf8635c4-20261209') {
    throw 'This probe only runs on the scoped expendable GitHub-hosted branch.'
}
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {throw 'Requires an STA thread.'}
$win = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$session = [Diagnostics.Process]::GetCurrentProcess().SessionId
$platform = if ($env:PROCESSOR_ARCHITEW6432) {$env:PROCESSOR_ARCHITEW6432} else {$env:PROCESSOR_ARCHITECTURE}
$head = [String]::Join('', (& git -C (Join-Path $env:GITHUB_WORKSPACE 'candidate') rev-parse HEAD)).Trim()
if ($LASTEXITCODE -or $head -ne 'cf8635c4af7c91af17d9aa0e19b22feea1a1f254') {throw 'Candidate must stay pinned.'}
Write-Host "Exact product=$head; Win $($win.CurrentBuildNumber).$($win.UBR) edition=$($win.EditionID) OS arch=$platform; UI locale=$([Globalization.CultureInfo]::CurrentUICulture.Name) work session=$session."
if ($session -eq 0 -or ![Environment]::UserInteractive) {throw 'No interactive desktop for physical input.'}
Add-Type -AssemblyName WindowsBase, PresentationCore, PresentationFramework, UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class NarratorSmokeInput {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPhysicalPoint(POINT point);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h,uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr h,System.Text.StringBuilder name,int count);
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] events, int size);
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X,Y; public POINT(int x,int y){X=x;Y=y;} }
    [StructLayout(LayoutKind.Sequential)] struct INPUT {public uint Type; public UNION Data;}
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public KI Key; [FieldOffset(0)] public MI Mouse; }
    [StructLayout(LayoutKind.Sequential)] struct KI { public ushort VKey, Scan;public uint Flags,Time;public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MI { public int Dx,Dy;public uint Data,Flags,Time;public UIntPtr Extra; }
    static INPUT Key(ushort k,bool up) {
        uint flags=(up ? 2u : 0u) | ((k==0x2d || k==0x5b) ? 1u : 0u);
        return new INPUT {Type=1,Data=new UNION {Key=new KI {VKey=k, Flags=flags}}};
    }
    public static void Chord(ushort[] keys) {
        var a = new INPUT[2*keys.Length];
        for(int i=0;i<keys.Length;i++){a[i]=Key(keys[i],false);a[a.Length-i-1]=Key(keys[i],true);}
        Send(a);
    }
    public static void Click() {
        Send(new INPUT[] {new INPUT{Type=0,Data=new UNION{Mouse=new MI{Flags=2}}},
            new INPUT{Type=0,Data=new UNION{Mouse=new MI{Flags=4}}}});
    }
    static void Send(INPUT[] a) {
        if(SendInput((uint)a.Length,a,Marshal.SizeOf(typeof(INPUT)))!=a.Length)
            throw new InvalidOperationException("Native key or click events were not fully accepted.");
    }
}
'@
function Pump([int]$ms) {
    $f = [Windows.Threading.DispatcherFrame]::new()
    $timer = [Windows.Threading.DispatcherTimer]::new([Windows.Threading.DispatcherPriority]::ApplicationIdle)
    $timer.Interval = [TimeSpan]::FromMilliseconds($ms)
    $timer.add_Tick({$timer.Stop(); $f.Continue=$false})
    $timer.Start()
    try {[Windows.Threading.Dispatcher]::PushFrame($f)} finally {$timer.Stop()}
}
function Reader {
    @(Get-Process -Name Narrator -ErrorAction SilentlyContinue | Where-Object {$_.SessionId -eq $session})
}
function Set-ForegroundAt([Windows.FrameworkElement]$elem, [IntPtr]$h) {
    $p=$elem.PointToScreen([Windows.Point]::new($elem.ActualWidth/2,$elem.ActualHeight/2))
    $pos=[NarratorSmokeInput+POINT]::new([int]$p.X,[int]$p.Y)
    $hit=[NarratorSmokeInput]::WindowFromPoint($pos)
    $physicalHit=[NarratorSmokeInput]::WindowFromPhysicalPoint($pos)
    $root=[NarratorSmokeInput]::GetAncestor($hit,2)
    $phyRoot=[NarratorSmokeInput]::GetAncestor($physicalHit,2)
    if ($hit -ne $h -and $root -ne $h -and $physicalHit -ne $h -and $phyRoot -ne $h){
        $known=[Text.StringBuilder]::new(128)
        [void][NarratorSmokeInput]::GetClassName($hit,$known,$known.Capacity)
        Write-Host "Scoped hit test failed at $($p.X),$($p.Y); lab foreground=$([NarratorSmokeInput]::GetForegroundWindow() -eq $h); covering class=$known."
        throw 'Refusing to click a covering window. No native scoped click verified.'
    }
    if (![NarratorSmokeInput]::SetCursorPos([int]$p.X,[int]$p.Y)) {throw 'Could not position pointer within test box.'}
    [NarratorSmokeInput]::Click()
    Pump 270
    if ([NarratorSmokeInput]::GetForegroundWindow() -ne $h){throw 'Synthetic window never became foreground.'}
}
function Copy-Spoken([IntPtr]$expectedHwnd, [uint16]$narratorKey) {
    if ([NarratorSmokeInput]::GetForegroundWindow() -ne $expectedHwnd){return ''}
    $sentinel='MELOS_QA_EMPTY_SPEECH_'+[Guid]::NewGuid().ToString('N')
    try {[Windows.Clipboard]::SetText($sentinel)} catch {return ''}
    $seq=[NarratorSmokeInput]::GetClipboardSequenceNumber()
    [NarratorSmokeInput]::Chord([uint16[]]@($narratorKey,0x11,0x58))
    for ($i=0;$i -lt 14;$i++){
        Pump 55
        if ([NarratorSmokeInput]::GetClipboardSequenceNumber() -eq $seq) {continue}
        try {
            $s=([Windows.Clipboard]::GetText() -replace '[\r\n\t ]+',' ').Trim()
            if ($s -and $s -ne $sentinel){return $s}
        } catch {}
    }
    return ''
}
function Emit-Known([string]$step,[string]$heard,[string]$pattern) {
    if ($heard -match $pattern -and $heard.Length -lt 180) {
        # Record only the bounded, opted-in synthetic phrase, never desktop audio/history.
        $m=[regex]::Match($heard,'(?i)(?:cobalt larch qa synthesis|not checked|unchecked|checked|check box|checkbox)(?:[^,;:]*[.,;:]?)')
        if ($m.Success) {
            $redacted=[regex]::Matches($heard,'(?i)cobalt larch qa synthesis|not checked|unchecked|checked|check box|checkbox') |
                ForEach-Object {$_.Value}
            Write-Host ("SPOKEN $step (actual clipboard tokens): "+($redacted -join ' / '))
        }
        return $true
    }
    Write-Host "SPOKEN $($step): supplied=$([bool]$heard), expected synthetic token present=false"
    return $false
}
function Take-StateSnapshot([IntPtr]$owner, [Windows.Controls.CheckBox]$box, [uint16]$key,[string]$phase) {
    Pump 900
    $heard=Copy-Spoken $owner $key
    if (!$heard) {
        # The documented "read current item" may repopulate last phrase; no UIA-as-speech fallback.
        [NarratorSmokeInput]::Chord([uint16[]]@($key,0x09))
        Pump 850
        $heard=Copy-Spoken $owner $key
    }
    return $heard
}
$w=$null
$started=$false
$foregrounded=$false
try {
    $stock=(Join-Path $env:WINDIR 'System32\Narrator.exe')
    $found=Test-Path -LiteralPath $stock
    Write-Host "Stock Narrator.exe exists=$found; spoken output not yet proven."
    if ($found) {Write-Host "Narrator file version=$((Get-Item -LiteralPath $stock).VersionInfo.FileVersion)."}
    if (@(Reader).Count -eq 0) {
        [NarratorSmokeInput]::Chord([uint16[]]@(0x5b,0x11,0x0d))
        $started=$true
        for ($j=0;$j -lt 18 -and @(Reader).Count -eq 0;$j++){Pump 280}
        Write-Host "Win+Ctrl+Enter started a same-session Narrator=$(@(Reader).Count -gt 0)."
        if (@(Reader).Count -eq 0 -and $found) {
            # Standard launcher only, no binary modifications or audio-driver changes.
            try {Start-Process -FilePath $stock} catch {Write-Host "Stock launch refused: $($_.Exception.GetType().Name)"}
            for ($j=0;$j -lt 18 -and @(Reader).Count -eq 0;$j++){Pump 280}
            Write-Host "Standard executable launch started same-session Narrator=$(@(Reader).Count -gt 0)."
        }
    } else {
        throw 'Existing Narrator on a purported disposable desktop; refusing to alter an existing session.'
    }
    if (@(Reader).Count -eq 0){throw 'Narrator process could not start; spoken-text validation remains unverified.'}

    $w=[Windows.Window]::new()
    $w.Title='Melos QA synthetic input'
    $w.Width=420; $w.Height=225
    $w.Left=[Math]::Max(24,[Windows.SystemParameters]::WorkArea.Right-445); $w.Top=34
    $w.WindowStartupLocation='Manual'; $w.Topmost=$true; $w.ShowActivated=$true
    $panel=[Windows.Controls.StackPanel]::new()
    $panel.Margin=[Windows.Thickness]::new(22)
    $anchor=[Windows.Controls.Button]::new()
    $anchor.Content='Synthetic start'; $anchor.FontSize=18
    $anchor.Height=48
    $box=[Windows.Controls.CheckBox]::new()
    $box.Content='Cobalt larch QA synthesis'; $box.FontSize=20
    $box.IsChecked=$false; $box.Height=56; $box.Margin=[Windows.Thickness]::new(0,18,0,0)
    [void]$panel.Children.Add($anchor); [void]$panel.Children.Add($box)
    $w.Content=$panel
    # Give the initial Narrator welcome window time to settle before owning focus.
    Pump 1800
    $w.Show()
    Pump 500
    $h=[Windows.Interop.WindowInteropHelper]::new($w).Handle
    if ($h -eq [IntPtr]::Zero -or !$w.IsVisible){throw 'Synthetic positive window never obtained a native HWND.'}
    [void]$w.Activate()
    Pump 450
    if ([NarratorSmokeInput]::GetForegroundWindow() -ne $h){Set-ForegroundAt $anchor $h}
    $foregrounded=$true
    [void][Windows.Input.Keyboard]::Focus($anchor)
    Pump 220
    if (!$anchor.IsKeyboardFocused -or [NarratorSmokeInput]::GetForegroundWindow() -ne $h){
        throw 'Could not establish starting WPF focus on our synthetic anchor; no input was dispatched elsewhere.'
    }
    [NarratorSmokeInput]::Chord([uint16[]]@(0x09))
    Pump 310
    if (!$box.IsKeyboardFocused -or $box.IsChecked){throw 'Real Tab did not land on the untouched synthetic WPF checkbox.'}
    Write-Host 'Native Tab from the scoped verification button reached the unchecked native checkbox.'
    $who=''
    $modifier=[uint16]0x2d
    foreach ($candidate in @([uint16]0x2d,[uint16]0x14)){
        $who=Take-StateSnapshot $h $box $candidate 'focus'
        if ($who -match '(?i)cobalt larch qa synthesis') {$modifier=$candidate;break}
    }
    $focusOK=Emit-Known 'synthetic focus' $who '(?i)cobalt larch qa synthesis'

    # Native Space preferred; if Narrator scan mode intercepts, click the same checked fixture.
    [NarratorSmokeInput]::Chord([uint16[]]@(0x20))
    Pump 500
    $onSource='Space'
    if (!$box.IsChecked){Set-ForegroundAt $box $h; $onSource='mouse'}
    if (!$box.IsChecked){throw 'Neither actual input changed standard checkbox to On.'}
    $on=Take-StateSnapshot $h $box $modifier 'true'
    $onOK=Emit-Known "synthetic On ($onSource)" $on '(?i)(?<!not )(?<!un)\bchecked\b'
    [NarratorSmokeInput]::Chord([uint16[]]@(0x20))
    Pump 500
    $offSource='Space'
    if ($box.IsChecked){Set-ForegroundAt $box $h; $offSource='mouse'}
    if ($box.IsChecked){throw 'Neither actual input changed standard checkbox to Off.'}
    $off=Take-StateSnapshot $h $box $modifier 'false'
    $offOK=Emit-Known "synthetic Off ($offSource)" $off '(?i)\b(?:not checked|unchecked)\b'

    # Open Microsoft's window after clipboard checks; detect only a foreground HWND owned by Narrator.
    $readerIds=@(Reader | ForEach-Object {[uint32]$_.Id})
    [NarratorSmokeInput]::Chord([uint16[]]@($modifier,0x12,0x58))
    Pump 1250
    $rf=[NarratorSmokeInput]::GetForegroundWindow()
    [uint32]$owner=0
    if($rf -ne [IntPtr]::Zero){[void][NarratorSmokeInput]::GetWindowThreadProcessId($rf,[ref]$owner)}
    $recap=$false
    $recapVerified=$false
    $recapKnownCount=0
    if($owner -in $readerIds -and $rf -ne $h){
        try {
            $ae=[Windows.Automation.AutomationElement]::FromHandle($rf)
            $recap=$ae.Current.Name -match '(?i)speech recap'
            if ($recap -and (!$focusOK -or !$onOK -or !$offOK)) {
                # A UIA read OF Narrator's actual transcript window is not a read of the app UIA tree.
                # Inspect only an owned, verified Speech Recap panel and its first 2,000 chars, keep only synthetic speech tokens.
                $condition=[Windows.Automation.PropertyCondition]::new(
                    [Windows.Automation.AutomationElement]::IsTextPatternAvailableProperty,$true)
                $nodes=$ae.FindAll([Windows.Automation.TreeScope]::Descendants,$condition)
                foreach ($entry in $nodes){
                    $tx=$null
                    if($entry.TryGetCurrentPattern([Windows.Automation.TextPattern]::Pattern,[ref]$tx)){
                        $s=$tx.DocumentRange.GetText(2000)
                        if($s -match '(?i)cobalt larch qa synthesis'){
                            $t=[regex]::Matches($s,'(?i)cobalt larch qa synthesis|not checked|unchecked|\bchecked\b')
                            $recapKnownCount=$t.Count
                            $names=@($t | ForEach-Object {$_.Value.ToLowerInvariant()})
                            $offCount=@($names | Where-Object {$_ -in @('not checked','unchecked')}).Count
                            $recapVerified=$names -contains 'checked' -and $offCount -ge 2
                            Write-Host ("OWNED SPEECH RECAP (synthetic tokens only): "+($names -join ' / '))
                            if($recapVerified){break}
                        }
                    }
                }
            }
        } catch {Write-Host "Owned Recap read unavailable: $($_.Exception.GetType().Name)"}
    }
    Write-Host "Insert/Caps+Alt+X foreground is Narrator's authorized Speech Recap window=$recap. Bounded synthetic tokens from Recap=$recapKnownCount. No unrelated windows or full history were read."
    if ($recap){[NarratorSmokeInput]::Chord([uint16[]]@(0x12,0x73));Pump 200}
    if ((!$focusOK -or !$onOK -or !$offOK) -and !$recapVerified) {
        throw 'Positive control did not capture evolving real Narrator speech; do not infer product spoken output from UIA or positive-state bits.'
    }
    $channel=if ($recapVerified){'Speech Recap'}else{'last spoken phrase clipboard'}
    Write-Host "POSITIVE_CONTROL_PASS: real Narrator $channel captured named native checkbox, checked, unchecked. Modifier VK=$modifier; Recap foreground=$recap."
}
finally {
    if ($w){$w.Close()}
    if ($foregrounded) {try {[Windows.Clipboard]::Clear()} catch {}}
    if ($started -and @(Reader).Count -gt 0){
        [NarratorSmokeInput]::Chord([uint16[]]@(0x5b,0x11,0x0d));Pump 800
    }
}
