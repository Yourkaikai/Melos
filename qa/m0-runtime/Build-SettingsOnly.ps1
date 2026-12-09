$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_REPOSITORY -cne 'Yourkaikai/Melos' -or $env:GITHUB_REF -cne 'refs/heads/qa/m0-settings-quick-20261209' -or
   $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows'){
   throw 'Narrow independent hosted Windows Settings probe only.'
}
$src=Get-Content -LiteralPath (Join-Path $env:MELOS_QA_EVIDENCE 'candidate-source.json') -Raw | ConvertFrom-Json
if($src.candidateHead -cne '2bee64e9292fae126e0264435edc2d659f71b4d9' -or $src.candidateTree -cne 'c651bf332c6caf27c072a2297b4c29c8fcbf52e6'){
    throw 'Do not use a different product tree for the settings probe.'
}
$pub=Join-Path $env:MELOS_QA_WORK 'settings-only-publish'
$zip=Join-Path $env:MELOS_QA_WORK 'Melos-M0-settings-only-portable.zip'
Push-Location $env:MELOS_QA_SOURCE
try{
    & dotnet restore './src/AFMediaBar.slnx' -r win-x64
    if($LASTEXITCODE){throw 'Exact source restore failed.'}
    & dotnet publish './src/AFMediaBar/AFMediaBar.csproj' -c Release -r win-x64 --self-contained true --no-restore -p:ContinuousIntegrationBuild=true -p:BuildInParallel=false -o $pub
    if($LASTEXITCODE){throw 'Independent Settings-only portable build failed.'}
}finally{Pop-Location}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($pub,$zip,[IO.Compression.CompressionLevel]::Fastest,$false)
$core=(Get-FileHash -LiteralPath (Join-Path $pub 'AFMediaBar.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
if($core -cne '973b9f0216081316c9f65655dac0c51ef2358d2a6afda0b9ae992f74248df5f4'){throw "The independently published core did not byte-match run4/run5: $core"}
$identity=Join-Path $env:MELOS_QA_EVIDENCE 'settings-only-identity.json'
$dir=Join-Path $env:MELOS_QA_EVIDENCE 'settings-only-results'
New-Item -ItemType Directory -Path $dir | Out-Null
[ordered]@{sourceTree=$src.candidateTree;candidateHead=$src.candidateHead;setupSHA256=$null;
    portableSHA256=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant();publishedExeSHA256=$core;
    runId=$env:GITHUB_RUN_ID;scope='Separate portable archive, byte-matched core executable, no Setup or package-wide acceptance here.'} |
    ConvertTo-Json | Set-Content -LiteralPath $identity -Encoding utf8
Get-Content $identity
"MELOS_M0_FROZEN_PORTABLE=$zip","MELOS_M0_FROZEN_MANIFEST=$identity","MELOS_M0_ACCEPT_EVIDENCE=$dir" |
  Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
