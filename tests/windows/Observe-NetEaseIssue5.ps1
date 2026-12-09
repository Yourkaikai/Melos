# Disposable CI only. Pin the official package and do not sign in, update, or upload anything.
param([string]$MelosPath)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Use an isolated GitHub-hosted Windows VM, not a personal computer.'
}
$base = Join-Path $env:RUNNER_TEMP 'MelosIssue5'
$install = Join-Path $base 'player'
$f = Join-Path $base 'setup.exe'
New-Item -ItemType Directory -Force -Path $base | Out-Null
$hash = '602F7B013B20C88A6A049AB4EB85834238F656B9DD3F6253352B079F8CD76DF8'
$url = 'https://d1.music.126.net/dmusic/NeteaseCloudMusic_Music_official_3.0.0.Beta.06.15.201446.64.exe'
Invoke-WebRequest -Uri $url -OutFile $f -TimeoutSec 75
$sig = Get-AuthenticodeSignature $f
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($f).FileVersion
if ((Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash -ne $hash -or
    $sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'NetEase \(Hangzhou\) Network Co\., Ltd' -or
    $version -ne '3.0.0.201446') { throw 'Official legacy installer identity could not be verified; will not execute.' }
Write-Host "Verified NetEase legacy package $version SHA-256 $hash"
$setup = Start-Process -FilePath $f -ArgumentList ('/S /D=' + $install) -PassThru
if (!$setup.WaitForExit(90000)) { Stop-Process -Id $setup.Id; throw 'Official installer did not finish in 90s.' }
if ($setup.ExitCode -ne 0) { throw "Installer exit $($setup.ExitCode)" }
$candidates = @("$install\cloudmusic.exe", "$env:ProgramFiles\NetEase\CloudMusic\cloudmusic.exe",
    "${env:ProgramFiles(x86)}\NetEase\CloudMusic\cloudmusic.exe", "$env:LOCALAPPDATA\Programs\NetEase\CloudMusic\cloudmusic.exe",
    "$env:LOCALAPPDATA\NetEase\CloudMusic\cloudmusic.exe")
$app = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$app) {
    $app = Get-ChildItem -Path $install -Recurse -File -Filter cloudmusic.exe -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
}
if (!$app) { throw 'Could not find the installed NetEase executable.' }
$v = [Diagnostics.FileVersionInfo]::GetVersionInfo($app)
Write-Host "Installed $($v.ProductVersion) / $($v.FileVersion) under $app"
if (($v.FileVersion -notmatch '^3\.0\.0' -and $v.ProductVersion -notmatch '^3\.0\.0') -or
    (Get-AuthenticodeSignature $app).Status -ne 'Valid') { throw 'Installed binary is not the verified 3.0.0 build.' }
# Prevent cloud sign-in, online content and automatic updates during the legacy-app smoke.
# Scope outbound rules to player executables; the ephemeral test host and Melos stay connected.
Get-ChildItem -LiteralPath (Split-Path $app) -Recurse -File -Filter '*.exe' | ForEach-Object {
    New-NetFirewallRule -DisplayName ('Melos QA offline: ' + $_.Name) -Direction Outbound -Program $_.FullName -Action Block | Out-Null
}
Get-Process -Name cloudmusic -ErrorAction SilentlyContinue | Stop-Process
Add-Type @'
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class Issue5 {
  public static void MakeWav(string path, double hz) {
    const int n = 16000 * 40, rate = 16000;
    using (var w = new BinaryWriter(File.Create(path))) {
      foreach (char c in "RIFF") w.Write((byte)c); w.Write(36+2*n);
      foreach (char c in "WAVEfmt ") w.Write((byte)c);
      w.Write(16); w.Write((ushort)1); w.Write((ushort)1);
      w.Write(rate); w.Write(rate*2); w.Write((ushort)2); w.Write((ushort)16);
      foreach (char c in "data") w.Write((byte)c); w.Write(2*n);
      for (int i=0;i<n;i++) w.Write((short)(1300*Math.Sin(2*Math.PI*i*hz/rate)));
    }
  }
  public delegate bool Visit(nint hwnd,nint ignored);
  [DllImport("user32.dll")] private static extern bool EnumWindows(Visit visit,nint ignored);
  [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h,out int pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(nint h,StringBuilder s,int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint h,StringBuilder s,int n);
  [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
  [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h, out Rect rect);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint h);
  [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] private static extern void mouse_event(uint flags,int dx,int dy,uint extra,nuint data);
  public static void Click(int x,int y) {
    if (!SetCursorPos(x,y)) throw new InvalidOperationException("Cannot place pointer on test desktop");
    mouse_event(2,0,0,0,0); mouse_event(4,0,0,0,0);
  }
  public sealed class Window { public nint Handle; public string Class; public string Title; public bool Visible; }
  public static Window[] Windows(int[] pids) {
    var list = new List<Window>();
    EnumWindows(delegate(nint h, nint x) {
      int pid; GetWindowThreadProcessId(h,out pid);
      if (!pids.Contains(pid)) return true;
      var cl=new StringBuilder(300); var t=new StringBuilder(600);
      GetClassName(h,cl,cl.Capacity); GetWindowText(h,t,t.Capacity);
      list.Add(new Window { Handle=h, Class=cl.ToString(), Title=t.ToString(), Visible=IsWindowVisible(h) });
      return true;
    },0);
    return list.ToArray();
  }
}
'@
$music = [Environment]::GetFolderPath('MyMusic')
if (!$music) { $music = Join-Path $env:USERPROFILE 'Music' }
New-Item -ItemType Directory -Force -Path $music | Out-Null
$tone = Join-Path $music 'Melos Issue Five Tone A.wav'
[Issue5]::MakeWav($tone, 440)
[Issue5]::MakeWav((Join-Path $music 'Melos Issue Five Tone B.wav'), 523.25)
$audio = Get-Service Audiosrv
if ($audio.Status -ne 'Running') { Start-Service Audiosrv }
Write-Host "Audio service: $((Get-Service Audiosrv).Status)"
$player = Start-Process -FilePath $app -ArgumentList ('--force-renderer-accessibility "' + $tone + '"') -PassThru
$deadline = [DateTime]::UtcNow.AddSeconds(35)
do {
    Start-Sleep -Seconds 2
    $pids = @(Get-Process cloudmusic -ErrorAction SilentlyContinue | ForEach-Object Id)
    $windows = if ($pids.Count) { @([Issue5]::Windows([int[]]$pids)) } else { @() }
    $main = $windows | Where-Object { $_.Visible -and $_.Class -eq 'OrpheusBrowserHost' } | Select-Object -First 1
} until ($main -or [DateTime]::UtcNow -ge $deadline)
Start-Sleep -Seconds 12
$windows = [Issue5]::Windows([int[]]@(Get-Process cloudmusic -ErrorAction SilentlyContinue | ForEach-Object Id))
$windows | Select-Object -First 35 Class,Title,Visible | Format-Table -AutoSize
$main = $windows | Where-Object { $_.Visible -and $_.Class -eq 'OrpheusBrowserHost' -and $_.Title } | Select-Object -First 1
if (!$main) { throw 'No visible main window; local playback has not been verified.' }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::FromHandle($main.Handle)
for ($i = 0; $i -lt 2; $i++) {
    $items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    Write-Host ('Available UI elements: ' + $items.Count)
    $items | ForEach-Object {
        try {
            if ($_.Current.Name -and !$_.Current.IsOffscreen) {
                [pscustomobject]@{ Kind=$_.Current.ControlType.ProgrammaticName; Name=$_.Current.Name; Action=$_.Current.AutomationId }
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] {}
    } | Select-Object -First 100 | Format-Table -Wrap
    if ($i -eq 0) {
        $local = $items | Where-Object { $_.Current.Name -match '^本地(与下载|音乐)$' -and !$_.Current.IsOffscreen } | Select-Object -First 1
        if ($local) {
            $pattern = $null
            if ($local.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
                $pattern.Invoke()
            } elseif ($local.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
                $pattern.Select()
            } else {
                Write-Host 'Local entry present but not invokable by UI Automation.'
            }
        }
        Start-Sleep -Seconds 2
    }
}
$windows = [Issue5]::Windows([int[]]@(Get-Process cloudmusic -ErrorAction SilentlyContinue | ForEach-Object Id))
$windows | Select-Object -First 20 Class,Title,Visible | Format-Table -AutoSize
# Use positions that were directly observed on the fixed-size fresh runner view.
# Do not sign in, and abort geometry-based clicking if the expected view isn't present.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
function Windows {
    [Issue5]::Windows([int[]]@(Get-Process cloudmusic -ErrorAction SilentlyContinue | ForEach-Object Id))
}
function Bounds {
    $rect = [Issue5+Rect]::new()
    if (-not [Issue5]::GetWindowRect($main.Handle, [ref]$rect)) { throw 'No NetEase window rect.' }
    [Drawing.Rectangle]::Intersect([System.Windows.Forms.SystemInformation]::VirtualScreen,
        [Drawing.Rectangle]::FromLTRB($rect.Left,$rect.Top,$rect.Right,$rect.Bottom))
}
function Save-ClientScreenshot([string]$stage, $region = $null) {
    $r = if ($region) { $region } else { Bounds }
    $image = [Drawing.Bitmap]::new($r.Width, $r.Height)
    $g = [Drawing.Graphics]::FromImage($image)
    try {
        $g.CopyFromScreen($r.Location, [Drawing.Point]::Empty, $r.Size)
        $file = Join-Path $base "$stage.jpg"
        $image.Save($file, [Drawing.Imaging.ImageFormat]::Jpeg)
        $encoded = [Convert]::ToBase64String([IO.File]::ReadAllBytes($file))
        for ($part = 0; $part -lt $encoded.Length; $part += 4800) {
            Write-Host ("SNAPSHOT_${stage}:" + $encoded.Substring($part,[Math]::Min(4800,$encoded.Length-$part)))
        }
    } finally {
        $g.Dispose()
        $image.Dispose()
    }
}
$r = Bounds
Write-Host "Main window lab bounds: $r"
$dialog = (Windows) | Where-Object { $_.Visible -and $_.Class -eq 'OrpheusBrowserHost' -and !$_.Title } | Select-Object -First 1
if ($r.Width -lt 977 -or $r.Width -gt 991 -or $r.Height -lt 675 -or $r.Height -gt 690) {
    Write-Warning 'Unexpected dimensions, so no coordinate interaction was performed.'
    Save-ClientScreenshot 'UNEXPECTED'
} else {
    if ($dialog) {
        [Issue5]::SetForegroundWindow($dialog.Handle) | Out-Null
        Start-Sleep -Milliseconds 300
        [Issue5]::Click($r.Left+649,$r.Top+109) # Close the QR sign-in modal; never scan or sign in.
        Start-Sleep -Milliseconds 1100
    }
    if ((Windows) | Where-Object { $_.Visible -and $_.Class -eq 'OrpheusBrowserHost' -and !$_.Title }) {
        Write-Warning 'Sign-in modal did not close.'
        Save-ClientScreenshot 'MODAL'
    } else {
        [Issue5]::SetForegroundWindow($main.Handle) | Out-Null
        [Issue5]::Click($r.Left+91,$r.Top+328) # 本地音乐 / Local Music.
        Start-Sleep -Seconds 4
        [Issue5]::Click($r.Left+300,$r.Top+176) # 播放全部 / Play all; the fresh folder contains only generated WAVs.
        Start-Sleep -Seconds 3
        $samples = @()
        for ($sample = 0; $sample -lt 3; $sample++) {
            $titles = @((Windows) | Where-Object { $_.Class -eq 'OrpheusBrowserHost' } | ForEach-Object Title)
            $samples += $titles
            Write-Host ("Playback window titles sample ${sample}: " + ($titles -join ' | '))
            Start-Sleep -Seconds 1
        }
        Save-ClientScreenshot 'PLAYBACK'
        # Use the stock Windows WinRT catalog, not a hard-coded fake SMTC response.
        $probePath = Join-Path $base 'ObserveSmtc.ps1'
        @'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$type = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType=WindowsRuntime]
$convert = [System.WindowsRuntimeSystemExtensions].GetMethods() |
    Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetGenericArguments().Count -eq 1 -and $_.GetParameters().Count -eq 1 } |
    Where-Object { $_.GetParameters()[0].ParameterType.ToString().StartsWith('Windows.Foundation.IAsyncOperation') } |
    Select-Object -First 1
$task = $convert.MakeGenericMethod($type).Invoke($null, @($type::RequestAsync()))
if (!$task.Wait(6000)) { throw 'SMTC manager timeout' }
$live = @($task.Result.GetSessions() | Where-Object { $_.SourceAppUserModelId -match 'cloudmusic|netease' })
Write-Host "NetEase SMTC sessions: $($live.Count)"
foreach ($session in $live) {
    $propsType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties, Windows.Media.Control, ContentType=WindowsRuntime]
    $t = $convert.MakeGenericMethod($propsType).Invoke($null,@($session.TryGetMediaPropertiesAsync()))
    if ($t.Wait(4000)) { Write-Host ("Native title: " + $t.Result.Title + " | artist: " + $t.Result.Artist) }
}
'@ | Set-Content -LiteralPath $probePath -Encoding utf8BOM
        & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File $probePath
        if ($LASTEXITCODE -ne 0) { Write-Warning 'The Windows SMTC catalog diagnostic did not run to completion.' }
        if ($MelosPath) {
            # Normal process entry point, fresh runner settings, actual old player still open.
            $melos = Start-Process -FilePath $MelosPath -WorkingDirectory (Split-Path $MelosPath) -PassThru
            Start-Sleep -Seconds 10
            Write-Host "Melos process after launch: alive=$(!$melos.HasExited)"
            $folder = Join-Path $env:LOCALAPPDATA 'AFMediaBar\logs'
            $log = Join-Path $folder 'app.log'
            if (Test-Path -LiteralPath $log) {
                Get-Content -LiteralPath $log | Where-Object { $_ -match '(session start|NetEase|SMTC|source|异常|exception)' } |
                    Select-Object -Last 18
            }
            $screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
            Save-ClientScreenshot 'TASKBAR' ([Drawing.Rectangle]::new($screen.Left,$screen.Bottom-92,$screen.Width,92))
        }
        [Issue5]::SetForegroundWindow($main.Handle) | Out-Null
        [Issue5]::Click($r.Left+890,$r.Top+46) # Gear → Settings, from the screenshot.
        Start-Sleep -Seconds 2
        [Issue5]::Click($r.Left+372,$r.Top+159) # 系统 / System, anchored to the observed settings navigation.
        Start-Sleep -Seconds 2
        Save-ClientScreenshot 'SYSTEMSETTING'
    }
}
$windows = Windows
$windows | Where-Object { $_.Visible -and $_.Class -eq 'OrpheusBrowserHost' } | Format-Table Class,Title,Visible
Get-PnpDevice -Status OK -Class AudioEndpoint -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FriendlyName
if (-not ($windows.Title -match 'Melos Issue Five Tone')) {
    Write-Warning 'Client launch verified; starting the synthetic track and its SMTC behavior are not yet verified.'
}
