$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or $env:GITHUB_REPOSITORY -ne 'Yourkaikai/Melos'){throw 'Only the isolated Windows QA job can run this preflight.'}
function Parse-ExpectedPowerShell([string]$file){
 if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw ('Input not found: '+$file)}
 $tokens=$null;$errors=$null
 [void][Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $file).Path,[ref]$tokens,[ref]$errors)
 if($errors.Count){throw ('Syntax errors in '+$file+': '+(($errors|ForEach-Object Message)-join '; '))}
}
$known=@('qa/m0-frozen/assemble.ps1','qa/m0-frozen/freeze.ps1','qa/m0-frozen/lifecycle.ps1',
 'qa/m0-frozen/await-runtime-review.ps1','qa/m0-vm/build.ps1','qa/m0-frozen/uia-settings.ps1','qa/m0-frozen/read-shortcut-unicode.ps1')
foreach($file in $known){Parse-ExpectedPowerShell $file}
if(!(Test-Path -LiteralPath 'qa/m0-vm/candidate-lock.json' -PathType Leaf)){throw 'Historical M0 lock missing.'}
$l=Get-Content -LiteralPath 'qa/m0-vm/candidate-lock.json' -Raw | ConvertFrom-Json
if(!$l.approved -or $l.updaterBase -cne '1788862b6b6e6e7614211c7ff0f189d24431843c' -or $l.overlays.Count -ne 2){throw 'Historical lock content differs.'}
if(!(Test-Path -LiteralPath 'qa/m0-frozen/runtime-review-lock.json' -PathType Leaf)){throw 'Independent runtime lock missing.'}
$u=Get-Content -LiteralPath 'qa/m0-frozen/runtime-review-lock.json' -Raw | ConvertFrom-Json
if($u.exact -cnotmatch '^[0-9a-f]{40}$' -or $u.entry -cne 'qa/m0-runtime/Run-ExactPackage.ps1'){throw 'Runtime harness is not pinned.'}
foreach($dep in 'git','pwsh','dotnet','node','python'){ if(!(Get-Command $dep -ErrorAction SilentlyContinue)){throw ('Missing host dependency: '+$dep)} }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$reader=New-Object -ComObject WScript.Shell
if(!$reader){throw 'Cannot use native shortcut inspector'}
$chromeLocations=@($env:ProgramFiles,[Environment]::GetEnvironmentVariable('ProgramFiles(x86)'))|Where-Object {$_}|ForEach-Object {Join-Path $_ 'Google\Chrome\Application\chrome.exe'}
$browser=@($chromeLocations|Where-Object { Test-Path -LiteralPath $_ -PathType Leaf })|Select-Object -First 1
if(!$browser){throw 'No stock Chrome available for the local media fixture'}
$sha=$u.exact
& git fetch --quiet --no-tags --depth=1 'https://github.com/Yourkaikai/Melos.git' $sha
if($LASTEXITCODE -ne 0 -or (& git rev-parse FETCH_HEAD).Trim() -cne $sha){throw 'Approved QA harness ref unavailable.'}
$expected=@('qa/m0-runtime/NativeUx.ps1','qa/m0-runtime/Run-ExactPackage.ps1','qa/m0-runtime/chrome-fixture.html',
 'qa/m0-runtime/chrome-local.mjs','qa/m0-runtime/fixture.py')
$listing=@(& git ls-tree -r --name-only $sha -- qa/m0-runtime)
if((Compare-Object -ReferenceObject $expected -DifferenceObject $listing -CaseSensitive)){throw 'Reviewed file inventory differs.'}
$zip=Join-Path $env:RUNNER_TEMP 'm0-preflight-tooling-only.zip'
$dir=Join-Path $env:RUNNER_TEMP 'm0-preflight-reviewed-text'
& git archive -o $zip --format zip $sha -- qa/m0-runtime
if($LASTEXITCODE -ne 0){throw 'Could not read reviewed QA scripts.'}
Expand-Archive -LiteralPath $zip -DestinationPath $dir
Get-ChildItem -LiteralPath $dir -Recurse -Filter '*.ps1' -File | ForEach-Object {Parse-ExpectedPowerShell $_.FullName}
& node --check (Join-Path $dir 'qa/m0-runtime/chrome-local.mjs')
if($LASTEXITCODE){throw 'Local media probe failed syntax preflight'}
$py=Join-Path $dir 'qa/m0-runtime/fixture.py'
& python -c 'import ast, pathlib, sys; ast.parse(pathlib.Path(sys.argv[1]).read_text(encoding="utf-8"))' $py
if($LASTEXITCODE){throw 'Local fixture failed Python AST preflight'}
Write-Host 'PRECHECK_PASSED: declared QA files, manifest inputs, script parsers and stock host dependencies. No candidate compiled or launched.'
