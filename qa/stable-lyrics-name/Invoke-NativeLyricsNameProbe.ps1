param([ValidateSet('paired','narrator')][string]$Mode)
$ErrorActionPreference='Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REF -ne 'refs/heads/qa/lyrics-name-live-proof-20261209'){throw 'Disposable scoped Windows desktop only.'}
$baseline='cf8635c4af7c91af17d9aa0e19b22feea1a1f254'
$after='163049d36d0d06e361837400cc277127d3ee1586'
if((git -C candidate rev-parse HEAD).Trim() -cne $after -or (git -C candidate rev-parse 'HEAD^').Trim() -cne $baseline){throw 'Expected exact child/parent pair.'}
$changed=@(git -C candidate diff --name-only HEAD^ HEAD -- src)
$expected=@('src/AFMediaBar/Resources/HiFiPanelResources.xaml','src/AFMediaBar/Views/Windows/DesktopMusicCardWindow.xaml','src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.xaml')
if(Compare-Object $expected $changed -CaseSensitive){throw 'Unexpected production edit.'}
$fanout=@(git -C candidate grep -n 'StaticResource HiFiLyricsToggle' HEAD -- src/AFMediaBar)
if($fanout.Count -ne 3){throw "Unreviewed production fan-out: $($fanout.Count)."}
Write-Host "Exact production scope: $baseline -> $after, one shared Name and two former tooltip-as-name overrides removed; three existing controls."
$fanout | ForEach-Object {Write-Host $_}
$source=Join-Path $PSScriptRoot 'NativeLyricsStableNameProbe.cs'
$evidence=Join-Path $env:RUNNER_TEMP 'stable-lyrics-name'
$rid=if((& dotnet --info | Select-String 'Architecture:\s+arm64')){'win-arm64'}else{'win-x64'}
if($Mode -eq 'narrator' -and $env:MELOS_NARRATOR_CONTROL_PASS -ne 'true'){throw 'Do not exercise product speech without the actual same-VM positive control.'}
$projects=if($Mode -eq 'paired'){@(@{tree='baseline';sha=$baseline},@{tree='candidate';sha=$after})}else{@(@{tree='candidate';sha=$after})}
foreach($p in $projects){
    $env:MELOS_NAME_PATCH_PRODUCT=(git -C $p.tree rev-parse HEAD).Trim()
    if($LASTEXITCODE -or $env:MELOS_NAME_PATCH_PRODUCT -cne $p.sha){throw 'Wrong exact pair checkout.'}
    $env:MELOS_NAME_PROOF_DIR=Join-Path $evidence $p.tree
    $project='tests/AFMediaBar.Layout.Tests/AFMediaBar.Layout.Tests.csproj'
    $testSource=Join-Path $p.tree 'tests/AFMediaBar.Layout.Tests/NativeLyricsStableNameProbe.cs'
    Copy-Item -LiteralPath $source -Destination $testSource
    Push-Location $p.tree
    try{
        if(git diff --name-only HEAD -- src){throw 'Working tree production edit.'}
        Write-Host "Build original WPF .NET project $env:MELOS_NAME_PATCH_PRODUCT ($rid)."
        dotnet restore $project -r $rid
        if($LASTEXITCODE){throw 'Restore failed.'}
        dotnet build $project -c Release --no-restore -p:ContinuousIntegrationBuild=true -p:BuildInParallel=false
        if($LASTEXITCODE){throw 'Build failed.'}
        $compiled=Get-ChildItem -LiteralPath src/AFMediaBar/bin -Filter AFMediaBar.dll -Recurse -File | Select-Object -First 1
        if($compiled){Write-Host "Exact WPF assembly SHA-256 $((Get-FileHash -LiteralPath $compiled.FullName).Hash)";}
        dotnet test $project -c Release --no-build --no-restore --filter 'FullyQualifiedName~NativeLyricsStableNameProbe' --logger 'console;verbosity=detailed'
        if($LASTEXITCODE){throw 'Native UI or actual Narrator test did not pass. See per-stage witnesses.'}
    }finally{
        Pop-Location
        foreach($f in @('metadata-and-narrator.txt','all-full-window-pixel-hashes.txt')){
            $path=Join-Path $env:MELOS_NAME_PROOF_DIR $f
            if(Test-Path -LiteralPath $path){Get-Content -Encoding utf8 -LiteralPath $path}
        }
    }
}
if($Mode -eq 'paired'){
    $a=@(Get-Content -LiteralPath (Join-Path $evidence 'baseline/all-full-window-pixel-hashes.txt'))
    $b=@(Get-Content -LiteralPath (Join-Path $evidence 'candidate/all-full-window-pixel-hashes.txt'))
    if($a.Count -ne 8 -or $b.Count -ne 8){throw 'Missing one or more paired actual window states.'}
    if(Compare-Object $a $b -CaseSensitive){throw 'A complete native pixel hash, frame size, or effective DPI changed.'}
    Write-Host 'FULL-BUFFER VISUAL PASS: eight exact same-machine WPF windows (four shapes x two states), all premultiplied BGRA bytes identical; no region masked.'
}
