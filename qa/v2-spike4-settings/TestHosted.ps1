$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This fixture automates only a disposable GitHub-hosted Windows desktop.'
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Spike4NativeUi {
    [DllImport("user32.dll")]
    public static extern IntPtr GetDlgItem(IntPtr parent, int id);
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr target, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("kernel32.dll")]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    public static extern uint WaitForSingleObject(IntPtr process, uint millis);
    [DllImport("kernel32.dll")]
    public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr handle);
}
'@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsRoot = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vsRoot -or $LASTEXITCODE -ne 0) { throw 'Windows x64 MSVC toolchain was not found.' }
$work = Join-Path $env:RUNNER_TEMP ('melos-spike4-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -Path $work -ItemType Directory
$env:MELOS_SPIKE4_SOURCE = $PSScriptRoot
$env:MELOS_SPIKE4_BUILD = $work
$env:MELOS_SPIKE4_VSROOT = $vsRoot
& (Join-Path $PSScriptRoot 'Build.cmd')
if ($LASTEXITCODE -ne 0) { throw 'Native fixture build failed.' }
$helperPath = Join-Path $work 'Spike4UiaProbe.dll'
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class Spike4UiaBridge {
    [DllImport(@"$helperPath", CharSet=CharSet.Unicode)]
    public static extern int ProbeEdit(IntPtr handle, StringBuilder text, uint capacity,
        string optionalValue, int setValue, out int controlType, out int namedMemo);
}
"@

function Verify([bool]$Ok, [string]$What) {
    if (!$Ok) { throw "Not verified: $What" }
    Write-Host "PASS $What"
}
function Wait-For([string]$What, [scriptblock]$Where, [int]$Seconds = 14) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $result = & $Where
        if ($result) { return $result }
        Start-Sleep -Milliseconds 35
    } while ([DateTime]::UtcNow -lt $until)
    throw "Did not observe: $What"
}
$nonce = [Guid]::NewGuid().ToString('N')
$pipeName = "MelosSpike4-$nonce"
$logFile = Join-Path $work 'host-stdout.txt'
$fixtureHost = Start-Process -FilePath (Join-Path $work 'Spike4Host.exe') -ArgumentList $nonce -WorkingDirectory $work -WindowStyle Hidden -RedirectStandardOutput $logFile -RedirectStandardError (Join-Path $work 'host-stderr.txt') -PassThru
$settingsExe = Join-Path $work 'Spike4Settings.exe'
$shell = New-Object -ComObject WScript.Shell
$root = [System.Windows.Automation.AutomationElement]::RootElement
$a = [System.Windows.Automation.AutomationElement]
$editRule = New-Object System.Windows.Automation.PropertyCondition ($a::ControlTypeProperty,[System.Windows.Automation.ControlType]::Edit)
$utf8 = New-Object System.Text.UTF8Encoding ($false,$true)
$timings = [System.Collections.Generic.List[object]]::new()

function Snapshot-OwnProcess($Process) {
    $Process.Refresh()
    if ($Process.HasExited) { throw "Fixture process $($Process.Id) exited early." }
    [ordered]@{
        privateBytes = $Process.PrivateMemorySize64
        workingSetBytes = $Process.WorkingSet64
        handles = $Process.HandleCount
        threads = $Process.Threads.Count
        cpuMs = $Process.TotalProcessorTime.TotalMilliseconds
    }
}
function Open-Client {
    $stream = New-Object System.IO.Pipes.NamedPipeClientStream ('.',$pipeName,[System.IO.Pipes.PipeDirection]::InOut,[System.IO.Pipes.PipeOptions]::Asynchronous,[System.Security.Principal.TokenImpersonationLevel]::Identification)
    try { $stream.Connect(2600); return $stream }
    catch { $stream.Dispose(); throw }
}
function Read-Exact($Client, [int]$Size) {
    $bytes = New-Object byte[] $Size
    $read = 0
    while ($read -lt $Size) {
        $request = $Client.BeginRead($bytes, $read, $Size-$read, $null, $null)
        $event = $request.AsyncWaitHandle
        try {
            if (!$event.WaitOne(2200)) { throw 'Response timed out.' }
            $n = $Client.EndRead($request)
            if ($n -le 0) { throw 'Premature IPC EOF.' }
            $read += $n
        } finally { $event.Dispose() }
    }
    return ,$bytes
}
function Send-Raw([uint32]$Declared, [byte[]]$Body) {
    $stream = Open-Client
    try {
        $header = [BitConverter]::GetBytes($Declared)
        $stream.Write($header,0,4)
        if ($Body.Length) { $stream.Write($Body,0,$Body.Length) }
        $replyN = [BitConverter]::ToUInt32((Read-Exact $stream 4),0)
        if ($replyN -lt 1 -or $replyN -gt 256) { throw "Host reported bad response length: $replyN" }
        return ,(Read-Exact $stream $replyN)
    } finally { $stream.Dispose() }
}
function Read-SyntheticMemo {
    [byte[]]$reply = Send-Raw 1 ([byte[]]@(1))
    if ($reply[0] -ne 0 -or $reply.Length -lt 2) { throw 'Host did not return the synthetic memo.' }
    return $utf8.GetString($reply,1,$reply.Length-1)
}
function Find-Edit($OwnUi) {
    $OwnUi.Refresh()
    if ($OwnUi.HasExited) { throw "Native settings returned $($OwnUi.ExitCode) before the EDIT was ready." }
    $OwnerPid = $OwnUi.Id
    if ($OwnUi.MainWindowHandle -ne [IntPtr]::Zero) {
        $control = [Spike4NativeUi]::GetDlgItem($OwnUi.MainWindowHandle, 1001)
        if ($control -ne [IntPtr]::Zero) {
            $realEdit = [System.Windows.Automation.AutomationElement]::FromHandle($control)
            if ($realEdit -and !$realEdit.Current.IsOffscreen) { return $realEdit }
        }
    }
    $byPid = New-Object System.Windows.Automation.PropertyCondition ($a::ProcessIdProperty,$OwnerPid)
    foreach ($win in $root.FindAll([System.Windows.Automation.TreeScope]::Children,$byPid)) {
        if ($win.Current.IsOffscreen) { continue }
        $edit = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$editRule)
        if ($edit -and !$edit.Current.IsOffscreen) { return $edit }
    }
}
function Find-Status([int]$OwnerPid, [string]$Name) {
    $byPid = New-Object System.Windows.Automation.PropertyCondition ($a::ProcessIdProperty,$OwnerPid)
    $byName = New-Object System.Windows.Automation.PropertyCondition ($a::NameProperty,$Name)
    foreach ($win in $root.FindAll([System.Windows.Automation.TreeScope]::Children,$byPid)) {
        $found = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$byName)
        if ($found -and !$found.Current.IsOffscreen) { return $found }
    }
}

function Open-OwnExitHandle($OwnUI) {
    # Windows PowerShell 5.1 can return a blank Process.ExitCode for a GUI child with redirected output.
    # Keep a real kernel handle while the exact fixture PID is still live; do not infer success from HasExited.
    $processHandle = [Spike4NativeUi]::OpenProcess(0x00101000,$false,$OwnUI.Id)
    if ($processHandle -eq [IntPtr]::Zero) { throw "Could not observe fixture process $($OwnUI.Id)." }
    return $processHandle
}
function Wait-OwnNormalExit([IntPtr]$Handle, [uint32]$TimeoutMs) {
    $state = [Spike4NativeUi]::WaitForSingleObject($Handle,$TimeoutMs)
    if ($state -ne 0) { return $false }
    [uint32]$exitCode = 259
    if (![Spike4NativeUi]::GetExitCodeProcess($Handle,[ref]$exitCode)) { return $false }
    Write-Host "UI_EXIT_KERNEL_CODE=$exitCode"
    return $exitCode -eq 0
}

function Run-Settings([int]$Ordinal, [string]$Previous, [string]$Next, [bool]$UnicodeViaUia) {
    $previousHost = Snapshot-OwnProcess $fixtureHost
    $traceFile = Join-Path $work ("settings-$Ordinal.txt")
    $start = [Diagnostics.Stopwatch]::GetTimestamp()
    $ui = Start-Process -FilePath $settingsExe -ArgumentList @($nonce,$fixtureHost.Id,$start) -WorkingDirectory $work -RedirectStandardOutput $traceFile -PassThru
    $exitHandle = [IntPtr]::Zero
    try {
        $exitHandle = Open-OwnExitHandle $ui
        $null = Wait-For "native dialog enabled the actual EDIT after host GET for trial $Ordinal" {
            if ($ui.HasExited) { throw "Native settings returned $($ui.ExitCode) before EDIT loaded." }
            (Test-Path $traceFile) -and ((Get-Content -LiteralPath $traceFile -Raw) -match 'UI_READY .* enabled=1 visible=1')
        }
        $edit = Wait-For "enabled visible native Edit for trial $Ordinal" {
            $e = Find-Edit $ui
            if ($e -and $e.Current.IsEnabled) { return $e }
        }
        $editHandle = [Spike4NativeUi]::GetDlgItem($ui.MainWindowHandle, 1001)
        function Probe-Edit([bool]$Set = $false, [string]$NewValue = '') {
            $buffer = New-Object System.Text.StringBuilder 128
            [int]$type = 0
            [int]$name = 0
            $textToSet = if ($Set) { $NewValue } else { $null }
            $mode = [Spike4UiaBridge]::ProbeEdit($editHandle,$buffer,128,$textToSet,[int]$Set,[ref]$type,[ref]$name)
            if (!$mode) { throw "Native UIA did not return an EDIT value (control type $type)." }
            return @{ Value=$buffer.ToString(); Pattern=$mode; ControlType=$type; NamedMemo=$name }
        }
        $witness = Probe-Edit
        $uiaMs = 1000.0 * ([Diagnostics.Stopwatch]::GetTimestamp() - $start) / [Diagnostics.Stopwatch]::Frequency
        Verify ($witness.Value -ceq $Previous -and $witness.ControlType -eq 50004 -and $witness.NamedMemo -eq 1) "trial $Ordinal native UIA named Memo/Edit (pattern $($witness.Pattern)) reads the previous host value"
        $uiBefore = Snapshot-OwnProcess $ui
        $null = $shell.AppActivate($ui.Id)
        $edit.SetFocus()
        $null = Wait-For 'native EDIT keyboard focus' { $edit.Current.HasKeyboardFocus }

        $firstKeyFromStartMs = $null
        $firstKeyRoundTripMs = $null
        if ($UnicodeViaUia) { $null = Probe-Edit $true $Next }
        else {
            $keyStarted = [Diagnostics.Stopwatch]::GetTimestamp()
            $first = $Next.Substring(0,1)
            [System.Windows.Forms.SendKeys]::SendWait('{HOME}+{END}' + $first)
            $null = Wait-For 'first keyboard character is observable via native UIA' { (Probe-Edit).Value -ceq $first }
            $keySeen = [Diagnostics.Stopwatch]::GetTimestamp()
            $firstKeyFromStartMs = [Math]::Round(1000.0 * ($keySeen - $start) / [Diagnostics.Stopwatch]::Frequency,3)
            $firstKeyRoundTripMs = [Math]::Round(1000.0 * ($keySeen - $keyStarted) / [Diagnostics.Stopwatch]::Frequency,3)
            [System.Windows.Forms.SendKeys]::SendWait($Next.Substring(1))
        }
        $null = Wait-For 'typed synthetic input actually appears in EDIT' { (Probe-Edit).Value -ceq $Next }
        [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
        $null = Wait-For 'keyboard Apply acknowledged' { Find-Status $ui.Id 'Saved' }
        Verify ((Read-SyntheticMemo) -ceq $Next) "trial $Ordinal Enter updated the other process; Unicode via UIA=$UnicodeViaUia"

        $null = $shell.AppActivate($ui.Id)
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        Verify (Wait-OwnNormalExit $exitHandle 4500) "trial $Ordinal native Escape closed the settings process normally"
        $trace = Get-Content -LiteralPath $traceFile -Raw
        Verify ($trace -match 'UI_READY startToUsableMs=([0-9]+\.[0-9]+) enabled=1 visible=1') "trial $Ordinal native usable milestone observed"
        $time = [double]::Parse($Matches[1],[Globalization.CultureInfo]::InvariantCulture)
        $after = Snapshot-OwnProcess $fixtureHost
        $sample = [ordered]@{
            trial = $Ordinal; nativeUsableMs = $time; observedByUiaMs = [Math]::Round($uiaMs,3);
            keyboardFirstFromLaunchMs = $firstKeyFromStartMs; keyboardInputToReadbackMs = $firstKeyRoundTripMs;
            client = $uiBefore; hostBefore = $previousHost; hostAfter = $after;
            settingsExited = $true; unicodeViaUIA = $UnicodeViaUia
        }
        $timings.Add([pscustomobject]$sample)
        Write-Host ('SAMPLE ' + ($sample | ConvertTo-Json -Compress -Depth 5))
    } catch {
        $ui.Refresh()
        Write-Host "UI_FAILURE pid=$($ui.Id) exited=$($ui.HasExited) hwnd=$($ui.MainWindowHandle)"
        if (Test-Path $traceFile) { Write-Host (Get-Content -LiteralPath $traceFile -Raw) }
        throw
    } finally {
        if (!$ui.HasExited) { $ui.Kill(); $ui.WaitForExit() }
        if ($exitHandle -ne [IntPtr]::Zero) { $null = [Spike4NativeUi]::CloseHandle($exitHandle) }
    }
}

try {
    $null = Wait-For 'server kernel ACL and configuration evidence' {
        if ($fixtureHost.HasExited) {
            throw "Host exited $($fixtureHost.ExitCode): $(Get-Content (Join-Path $work 'host-stderr.txt') -Raw)"
        }
        if (Test-Path $logFile) { (Get-Content $logFile -Raw) -match 'HOST_READY sidOnlyAcl=1 remoteClientsFlag=reject maxInstances=1 frameLimit=256' }
    }
    Write-Host (Get-Content $logFile)
    $initial = 'Seed memo'
    Verify ((Read-SyntheticMemo) -ceq $initial) 'independent test client reads the current-user local host before opening Settings'
    $next = $initial
    $cjk = -join @(0x6625,0x98ce,0x65b0,0x503c | ForEach-Object { [char]$_ })
    foreach ($n in 1..6) {
        $last = $next
        $next = if ($n -eq 2) { $cjk } else { 'keyboard' + $n }
        Run-Settings $n $last $next ($n -eq 2)
    }

    foreach ($case in @(
        @{ Name='length over bound'; N=257; B=[byte[]]@() },
        @{ Name='zero-length frame'; N=0; B=[byte[]]@() },
        @{ Name='unknown operation'; N=1; B=[byte[]]@(9) },
        @{ Name='non-strict UTF8'; N=3; B=[byte[]]@(2,0xC0,0xAF) },
        @{ Name='embedded NUL'; N=4; B=[byte[]]@(2,0x41,0x00,0x42) },
        @{ Name='text over 64 units'; N=66; B=[byte[]](@(2) + (@(0x41) * 65)) },
        @{ Name='unexpected body on GET'; N=2; B=[byte[]]@(1,0x41) }
    )) {
        [byte[]]$reply = Send-Raw $case.N $case.B
        Verify ($reply.Length -eq 1 -and $reply[0] -eq 1) "rejects $($case.Name)"
        Verify ((Read-SyntheticMemo) -ceq $next) "rejection of $($case.Name) preserves the last acknowledged value"
    }
    $eof = Open-Client
    try {
        $eof.Write([BitConverter]::GetBytes([uint32]20),0,4)
        $eof.WriteByte(2)
    } finally { $eof.Dispose() }
    $eofTimer = [Diagnostics.Stopwatch]::StartNew()
    Verify ((Read-SyntheticMemo) -ceq $next -and $eofTimer.ElapsedMilliseconds -lt 1000) 'actual truncated EOF detaches promptly without applying'
    Write-Host "TRUNCATED_EOF_RECOVERY_MS=$($eofTimer.ElapsedMilliseconds)"

    $stall = Open-Client
    try {
        $header = [BitConverter]::GetBytes([uint32]20)
        $stall.Write($header,0,4)
        $stall.WriteByte(2)
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $still = Read-SyntheticMemo
        Verify ($still -ceq $next -and $clock.ElapsedMilliseconds -ge 650 -and $clock.ElapsedMilliseconds -lt 4000) 'incomplete but still-connected peer hits bounded timeout without applying'
        Write-Host "OPEN_STALL_TIMEOUT_RECOVERY_MS=$($clock.ElapsedMilliseconds)"
    } finally { $stall.Dispose() }

    $unread = Open-Client
    try {
        $intentionallyUnacknowledged = 'committed without reading reply'
        $raw = [byte[]](@(2) + $utf8.GetBytes($intentionallyUnacknowledged))
        $unread.Write([BitConverter]::GetBytes([uint32]$raw.Length),0,4)
        $unread.Write($raw,0,$raw.Length)
        Start-Sleep -Milliseconds 400
        Verify ((Read-SyntheticMemo) -ceq $intentionallyUnacknowledged) 'host commit may occur even when the client never reads the acknowledgement'
    } finally { $unread.Dispose() }

    $stallName = [Guid]::NewGuid().ToString('N')
    $stallFile = Join-Path $work 'host-held-reply.txt'
    $stallHost = Start-Process -FilePath (Join-Path $work 'Spike4Host.exe') -ArgumentList @($stallName,'--hold-first-get') -WorkingDirectory $work -WindowStyle Hidden -RedirectStandardOutput $stallFile -PassThru
    try {
        $null = Wait-For 'separate native host deliberately holding the GET reply' {
            (Test-Path $stallFile) -and ((Get-Content $stallFile -Raw) -match 'HOST_READY')
        }
        $pendingLaunch = [Diagnostics.Stopwatch]::GetTimestamp()
        $pendingUi = Start-Process -FilePath $settingsExe -ArgumentList @($stallName,$stallHost.Id,$pendingLaunch) -WorkingDirectory $work -RedirectStandardOutput (Join-Path $work 'settings-pending.txt') -PassThru
        $pendingExit = [IntPtr]::Zero
        try {
            $pendingExit = Open-OwnExitHandle $pendingUi
            $pendingHwnd = Wait-For 'real GET arrived and the native UI is still open' {
                $pendingUi.Refresh()
                if (!$pendingUi.HasExited -and $pendingUi.MainWindowHandle -ne [IntPtr]::Zero -and
                    ((Get-Content $stallFile -Raw) -match 'HOST_TEST_RECEIVED_GET_NO_REPLY')) {
                    $pendingUi.MainWindowHandle
                }
            }
            $closeStart = [Diagnostics.Stopwatch]::GetTimestamp()
            Verify ([Spike4NativeUi]::PostMessage($pendingHwnd,0x10,[IntPtr]::Zero,[IntPtr]::Zero)) 'sent normal WM_CLOSE while the actual settings client waits on a host reply'
            Verify (Wait-OwnNormalExit $pendingExit 600) 'closing during the pending read exited normally, without waiting for a host reply'
            $closedAt = [Diagnostics.Stopwatch]::GetTimestamp()
            $exitAfterLaunchMs = 1000.0*($closedAt - $pendingLaunch)/[Diagnostics.Stopwatch]::Frequency
            $closeMs = 1000.0*($closedAt - $closeStart)/[Diagnostics.Stopwatch]::Frequency
            Verify ($exitAfterLaunchMs -lt 1200) 'pending window exit finished before the original transport deadline'
            Write-Host "PENDING_CLOSE_MS=$closeMs from_launch_ms=$exitAfterLaunchMs"
        } finally {
            if (!$pendingUi.HasExited) { $pendingUi.Kill(); $pendingUi.WaitForExit() }
            if ($pendingExit -ne [IntPtr]::Zero) { $null = [Spike4NativeUi]::CloseHandle($pendingExit) }
        }
    } finally {
        if (!$stallHost.HasExited) { $stallHost.Kill(); $stallHost.WaitForExit() }
    }

    $steadyFirst = $timings[0].hostAfter
    $steadyLast = Snapshot-OwnProcess $fixtureHost
    Verify (($timings | Where-Object { $_.hostAfter.handles -gt ($steadyFirst.handles + 2) -or $_.hostAfter.threads -gt ($steadyFirst.threads + 1) } | Measure-Object).Count -eq 0) 'host handles/threads do not accumulate across the six closes'
    Write-Host ("HOST_LAST " + ($steadyLast | ConvertTo-Json -Compress))
    Write-Host ('TEST_DISPLAYS=' + [System.Windows.Forms.Screen]::AllScreens.Count + '; CHINESE_IME=not exercised; GPU=not measured')
    $nativeMs = @($timings | ForEach-Object { $_.nativeUsableMs } | Sort-Object)
    $volatileDelta = $steadyLast.privateBytes - $steadyFirst.privateBytes
    "Native fixture: six UI opens, real EDIT UIA, keyboard Enter/Escape, a Unicode UIA round trip (not IME). First=$($timings[0].nativeUsableMs)ms; range $($nativeMs[0]) to $($nativeMs[-1]) ms; host final private byte delta from first closed sample=$volatileDelta. No disk-cache reset, no display DPI change, no physical GPU claim." >> $env:GITHUB_STEP_SUMMARY
} finally {
    if (!$fixtureHost.HasExited) { $fixtureHost.Kill(); $fixtureHost.WaitForExit() }
}
