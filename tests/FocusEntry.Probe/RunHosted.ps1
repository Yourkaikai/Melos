# Set only the disposable test desktop's volatile animation flag. Never use this script on a personal desktop.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:DISPOSABLE_CI_KIND -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'RunHosted requires a disposable GitHub-hosted Windows runner.'
}
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class FocusTestDesktop {
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", SetLastError=true)]
    private static extern bool Query(uint key, uint zero, out int value, uint flags);
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", SetLastError=true)]
    private static extern bool Change(uint key, uint zero, IntPtr value, uint flags);
    public static bool Read() {
        if (!Query(0x1042, 0, out int n, 0)) throw new Win32Exception();
        return n != 0;
    }
    public static void Set(bool enabled) {
        // No SPIF_UPDATEINIFILE: never persist the test value to the user profile.
        if (!Change(0x1043, 0, enabled ? (IntPtr)1 : IntPtr.Zero, 0)) throw new Win32Exception();
        if (Read() != enabled) throw new InvalidOperationException("OS did not apply test condition");
    }
}
'@
$probe = Resolve-Path './tests/FocusEntry.Probe/bin/Release/net10.0-windows10.0.17763.0/FocusEntry.Probe.dll'
$geometryKeys = [System.Collections.Generic.HashSet[string]]::new()
$issues = [System.Collections.Generic.List[string]]::new()

function Invoke-FocusTrial([string]$Arm, [bool]$Animations) {
    $env:WEBVIEW2_USER_DATA_FOLDER = Join-Path $env:RUNNER_TEMP ('melos-focus-' + [guid]::NewGuid().ToString('N'))
    $lines = @(& dotnet $probe $Arm)
    $code = $LASTEXITCODE
    $lines | ForEach-Object { Write-Host $_ }
    $samples = @($lines | Where-Object { $_ -like 'FOCUS_SAMPLE *' } |
        ForEach-Object { $_.Substring('FOCUS_SAMPLE '.Length) | ConvertFrom-Json })
    $wantCode = if ($Animations) { 0 } else { 3 }
    if ($samples.Count -ne 2 -or $code -ne $wantCode) { $issues.Add("animation=$Animations arm=$Arm samples=$($samples.Count) exit=$code expected=$wantCode") }
    foreach ($s in $samples) {
        if ($s.policyEligible -ne $Animations -or $s.comparable -ne $Animations -or !$s.reuse -or !$s.close) {
            $issues.Add("policy/lifecycle mismatch: animation=$Animations arm=$Arm")
        }
        if (!$Animations -and ($s.actualFlight -or $s.actualDirect)) { $issues.Add('Accessibility policy was bypassed') }
        if ($Animations) {
            $null = $geometryKeys.Add(($s.geometry | ConvertTo-Json -Compress))
            if (($Arm -eq 'direct' -and !$s.actualDirect) -or ($Arm -ne 'direct' -and !$s.actualFlight)) {
                $issues.Add("Expected real $Arm on an animation-enabled desktop")
            }
        }
    }
    "Native Windows animations=$Animations; arm=$Arm; samples=$($samples.Count); exit=$code (expected $wantCode)." >> $env:GITHUB_STEP_SUMMARY
}

$before = [FocusTestDesktop]::Read()
$previousProfile = $env:WEBVIEW2_USER_DATA_FOLDER
try {
    [FocusTestDesktop]::Set($false)
    Invoke-FocusTrial 'flight' $false
    Invoke-FocusTrial 'direct' $false
    [FocusTestDesktop]::Set($true)
    # A/B/B/A, then stock entry with the environment variable absent, each in a new process and profile.
    foreach ($arm in 'flight','direct','direct','flight','off') { Invoke-FocusTrial $arm $true }
    if ($geometryKeys.Count -ne 1) { $issues.Add("Animated conditions produced $($geometryKeys.Count) distinct geometries") }
    if ($issues.Count -gt 0) { throw ("Focus evidence incomplete: " + ($issues -join '; ')) }
} finally {
    $env:WEBVIEW2_USER_DATA_FOLDER = $previousProfile
    [FocusTestDesktop]::Set($before)
    Write-Host "Restored and verified volatile client-area animation setting: $before."
}
