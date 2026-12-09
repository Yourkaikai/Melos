[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Run only on a disposable GitHub-hosted Windows runner.'
}
$proj = $PSScriptRoot
$work = Join-Path $env:RUNNER_TEMP 'melos-v2-native-private'
$evidence = Join-Path $env:RUNNER_TEMP 'melos-v2-native-evidence'
$bundle = Join-Path $work 'bundle'
New-Item -ItemType Directory -Force -Path $work,$evidence | Out-Null
$report = Join-Path $evidence 'report.txt'
function Say([string]$s) {
    Write-Host $s
    $s | Add-Content -LiteralPath $report -Encoding utf8
    $s | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
}
function CheckExit([string]$step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed with native exit code $LASTEXITCODE." }
}
function PeRecord([IO.FileInfo]$f) {
    $data = [IO.File]::ReadAllBytes($f.FullName)
    if ($data.Length -lt 512 -or [BitConverter]::ToUInt16($data,0) -ne 0x5a4d) { throw "$($f.Name) not MZ." }
    $nt = [BitConverter]::ToInt32($data,0x3c)
    if ($nt -lt 64 -or $nt -gt $data.Length - 256 -or [BitConverter]::ToInt32($data,$nt) -ne 0x4550) { throw "$($f.Name) not PE." }
    $machine = [BitConverter]::ToUInt16($data,$nt + 4)
    $opt = $nt + 24
    if ($machine -ne 0x8664 -or [BitConverter]::ToUInt16($data,$opt) -ne 0x20b) { throw "$($f.Name) not AMD64 PE32+." }
    $clr = $opt + 112 + 14 * 8
    $clrRva = [BitConverter]::ToUInt32($data,$clr)
    $clrBytes = [BitConverter]::ToUInt32($data,$clr + 4)
    if ($clrRva -ne 0 -or $clrBytes -ne 0) { throw "$($f.Name) unexpectedly has a managed CLR header." }
    $entryRva = [BitConverter]::ToUInt32($data,$opt + 16)
    if ($entryRva -eq 0) { throw "$($f.Name) has no native PE entry point." }
    $dep = @(& dumpbin.exe /DEPENDENTS $f.FullName)
    CheckExit 'dumpbin /DEPENDENTS'
    $dep | Set-Content -LiteralPath (Join-Path $evidence ("dependencies-" + $f.Name + '.txt')) -Encoding utf8
    $names = @($dep | ForEach-Object { if ($_ -match '^\s+([A-Za-z0-9_.-]+\.dll)\s*$') { $Matches[1] } } | Sort-Object -Unique)
    if ($names.Count -eq 0) { throw "No imports parsed from $($f.Name)." }
    return [pscustomobject]@{
        artifact=$f.Name; bytes=$f.Length; MiB=[Math]::Round($f.Length / 1MB,4);
        machine='0x8664 AMD64'; peKind='PE32+'; nativeEntryRva=('0x{0:X}' -f $entryRva); clrHeaderBytes=$clrBytes;
        sha256=(Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); directDependencies=$names
    }
}

$os = Get-CimInstance Win32_OperatingSystem
Say "Git ref $env:GITHUB_SHA, image $env:ImageOS/$env:ImageVersion, $($os.Caption) $($os.Version), x64 probe in session $((Get-Process -Id $PID).SessionId)."
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = (& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
if (!$vs) { throw 'Visual Studio C++ desktop x64 toolchain is absent on this runner.' }
& (Join-Path $vs 'Common7\Tools\Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
$cl = (Get-Command cl.exe).Source
$compilerVersion = (Get-Item -LiteralPath $cl).VersionInfo.FileVersion
$sdkVersion = ([string]$env:WindowsSDKVersion).TrimEnd('\')
if (!$sdkVersion) { throw 'VS shell did not select a Windows SDK.' }
$projection = Join-Path $env:WindowsSdkDir "Include\$sdkVersion\cppwinrt"
if (!(Test-Path -LiteralPath (Join-Path $projection 'winrt\Windows.Media.Control.h'))) {
    throw "The selected Windows SDK $sdkVersion is missing the in-box C++/WinRT projection."
}
$dotnet = (& dotnet --version | Select-Object -First 1)
CheckExit 'dotnet --version'
Say "Toolchain: MSVC $compilerVersion, Windows SDK $sdkVersion, .NET SDK $dotnet. Native shim explicit /MT, x64; managed application PublishAot=true."
$native = Join-Path $work 'MelosV2Native.dll'
Push-Location $work
try {
    $clargs = @('/nologo','/O2','/LD','/MT','/EHsc','/std:c++20','/D_WIN32_WINNT=0x0A00','/DWINVER=0x0A00',
        ('/I' + $projection), (Join-Path $proj 'NativeCapsule.cpp'),(Join-Path $proj 'NativeColor.cpp'),'/link','/INCREMENTAL:NO','/OPT:REF','/OPT:ICF','/MACHINE:X64',
        ('/OUT:' + $native),'user32.lib','gdi32.lib','windowsapp.lib','runtimeobject.lib','dwrite.lib')
    & $cl @clargs
    CheckExit 'MSVC native shim'
    $fixtureExe = Join-Path $work 'MelosV2MediaFixture.exe'
    $fxargs = @('/nologo','/O2','/MT','/EHsc','/std:c++20','/D_WIN32_WINNT=0x0A00',
        ('/I'+$projection), (Join-Path $proj 'WinMediaFixture.cpp'),'/link','/INCREMENTAL:NO','/MACHINE:X64',
        ('/OUT:'+$fixtureExe),'windowsapp.lib','runtimeobject.lib')
    & $cl @fxargs
    CheckExit 'build private synthetic MediaPlayer test input'

} finally { Pop-Location }
& dotnet publish (Join-Path $proj 'MelosV2Spike2.csproj') -c Release -r win-x64 --self-contained true -o $bundle
CheckExit 'NativeAOT publish'
Copy-Item -LiteralPath $native -Destination $bundle
$entry = Join-Path $bundle 'MelosV2Spike2.exe'
$shim = Join-Path $bundle 'MelosV2Native.dll'
$inputs = @(Get-Item -LiteralPath $entry,$shim)
$unwanted = @(Get-ChildItem -LiteralPath $bundle -File | Where-Object {
    $_.Name -match '^(coreclr|clrjit|hostfxr|hostpolicy)\.dll$|\.(runtimeconfig|deps)\.json$'
})
if ($unwanted.Count -gt 0) { throw 'Unexpected JIT/runtime sidecars in the output.' }
$pe = @($inputs | ForEach-Object { PeRecord $_ })
if (!(($pe | Where-Object artifact -eq 'MelosV2Native.dll').directDependencies -contains 'dwrite.dll')) {
    throw 'The native DLL lacks the intended DirectWrite import.'
}
$playersOnlyRuntime = (Get-ChildItem -LiteralPath $bundle -File | Where-Object Extension -ne '.pdb')
$pdbTotal = [long]((Get-ChildItem -LiteralPath $bundle -Filter '*.pdb' -File | Measure-Object Length -Sum).Sum)
$total = [long](($playersOnlyRuntime | Measure-Object Length -Sum).Sum)
if (@($playersOnlyRuntime).Count -ne 2 -or $total -ne ($pe | Measure-Object bytes -Sum).Sum) {
    throw 'The private bundle has unexpected non-symbol payload files; do not report a two-file footprint.'
}
$record = [ordered]@{
    os=$os.Caption;osVersion=$os.Version;image=$env:ImageVersion; commit=$env:GITHUB_SHA;
    compiler=$compilerVersion;sdkWindows=$sdkVersion;sdkDotnet=$dotnet;
    exeEntry='Program.Main'; listedNativeExports=@('melos_spike2_abi','melos_spike2_read_media','melos_spike2_capsule','melos_spike2_colr');
    actualPEs=$pe;runtimeBytes=$total;runtimeMiB=[Math]::Round($total/1MB,4);separatePdbBytes=$pdbTotal
}
$record | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $evidence 'footprint.json') -Encoding utf8
foreach($v in $pe) { Say "$($v.artifact): $($v.bytes) bytes; $($v.machine) $($v.peKind), PE entry $($v.nativeEntryRva), CLR directory $($v.clrHeaderBytes) bytes; direct imports $($v.directDependencies -join ', ')." }
Say "Combined probe runtime files $total bytes ($([Math]::Round($total/1MB,4)) MiB); preserved private debug symbols excluded ($pdbTotal bytes)."
$fixtureDeps = Join-Path $work 'fixture-tools'
$fixtures = Join-Path $work 'fixtures'
& python -m pip install --disable-pip-version-check --no-deps --target $fixtureDeps 'fonttools==4.61.1'
CheckExit 'install pinned font fixture generator dependency (not a runtime dependency)'
$wasPythonPath = $env:PYTHONPATH
try {
    $env:PYTHONPATH = $fixtureDeps
    & python (Join-Path $proj 'MakeColorFixtures.py') $fixtures
    CheckExit 'generate original COLRv0 and monochrome fixtures'
} finally { $env:PYTHONPATH = $wasPythonPath }
$fixtureV0 = Join-Path $fixtures 'probe-v0.ttf'
$fixtureMono = Join-Path $fixtures 'probe-mono.ttf'
Say "Private synthetic fixtures: COLRv0 $((Get-Item -LiteralPath $fixtureV0).Length) bytes; monochrome $((Get-Item -LiteralPath $fixtureMono).Length) bytes. Test inputs only, no font install or distribution."
Push-Location $bundle
try {
    & $entry $fixtureV0 $fixtureMono | Tee-Object -FilePath (Join-Path $evidence 'runtime.txt')
    CheckExit 'Installed-toolchain native runtime probe'
    $fixtureTitle = 'MelosV2Spike-' + [guid]::NewGuid().ToString('N')
    $privateOut = Join-Path $work 'media-fixture.out'
    $privateErr = Join-Path $work 'media-fixture.err'
    $fixtureProc = Start-Process -FilePath $fixtureExe -ArgumentList $fixtureTitle -WindowStyle Hidden -PassThru -RedirectStandardOutput $privateOut -RedirectStandardError $privateErr
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(12)
        do {
            $fixtureProc.Refresh()
            if ($fixtureProc.HasExited) { throw "Synthetic MediaPlayer test input quit with $($fixtureProc.ExitCode)." }
            $ready = (Test-Path -LiteralPath $privateOut) -and @(Get-Content -LiteralPath $privateOut).Contains('SYNTHETIC_SESSION_READY')
            if (!$ready) { Start-Sleep -Milliseconds 250 }
        } while (!$ready -and [DateTime]::UtcNow -lt $deadline)
        if (!$ready) { throw 'Synthetic MediaPlayer publisher never became ready.' }
        & $entry $fixtureV0 $fixtureMono $fixtureTitle | Tee-Object -FilePath (Join-Path $evidence 'runtime.txt') -Append
        CheckExit 'native positive GSMTC fixture read'
        Say 'The SDK-synthetic other process was recognized; no real music playback, third-party provider, subscriptions, or control commands were tested.'
    } finally {
        if (!$fixtureProc.HasExited) {
            # Let the controlled publisher disable the temporary media entry, rather than leave one behind.
            if (!$fixtureProc.WaitForExit(26000)) { $fixtureProc.Kill(); [void]$fixtureProc.WaitForExit(6000) }
        }
    }
} finally { Pop-Location }
Say 'Measured mini-probe only, not Melos V2 product size. No production integration, package distribution, end-to-end player test or physical GPU claim. DirectWrite covers synthetic offscreen COLRv0/CPAL, not presentation on physical screens.'
