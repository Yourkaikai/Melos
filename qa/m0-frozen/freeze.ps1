$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REF -ne 'refs/heads/qa/melos-m0-package-acceptance-20261209') { throw 'Not the first-party, disposable private M0 package lane.' }
$work=$env:MELOS_QA_WORK
$ev=$env:MELOS_QA_EVIDENCE
$src=Get-Content (Join-Path $ev 'candidate-source.json') -Raw | ConvertFrom-Json
$p=Get-Content (Join-Path $ev 'package-provenance.json') -Raw | ConvertFrom-Json
if($src.candidateHead -cne '2bee64e9292fae126e0264435edc2d659f71b4d9' -or $src.candidateTree -cne 'c651bf332c6caf27c072a2297b4c29c8fcbf52e6' -or $p.sourceTree -cne $src.candidateTree){throw 'M0 assembly changed'}
$setup=Join-Path (Join-Path $work 'package-private') ([IO.Path]::GetFileName($p.setupName))
$zip=Join-Path $work 'Melos-M0-c651bf3-win-x64-qa.zip'
$publish=Join-Path $work 'publish-private'
if((Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant() -cne $p.setupSHA256){throw 'Unexpected setup bytes'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($publish,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
$archive=[IO.Compression.ZipFile]::OpenRead($zip)
try{
 $entry=$archive.GetEntry('AFMediaBar.exe')
 if(!$entry){throw 'Portable archive lacks the published executable.'}
 $stream=$entry.Open()
 try{$entrySha=(Get-FileHash -InputStream $stream -Algorithm SHA256).Hash.ToLowerInvariant()}finally{$stream.Dispose()}
 if($entrySha -cne $p.publishedExeSHA256){throw 'Portable is not the same publish as setup.'}
 $entryCount=$archive.Entries.Count
}finally{$archive.Dispose()}
$f=Join-Path $ev 'm0-frozen-identity.json'
[ordered]@{
 sourceTree=$src.candidateTree;candidateHead=$src.candidateHead;sourceRecipeQAHead=$env:GITHUB_SHA;
 singleConsumerRun=[int64]$env:GITHUB_RUN_ID;runAttempt=[int]$env:GITHUB_RUN_ATTEMPT;
 setupName=(Split-Path $setup -Leaf);setupSHA256=$p.setupSHA256;setupBytes=(Get-Item $setup).Length;setupAuthenticode=$p.setupAuthenticode;
 portableName=(Split-Path $zip -Leaf);portableSHA256=(Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant();
 portableBytes=(Get-Item $zip).Length;portableEntries=$entryCount;publishedExeSHA256=$entrySha;productVersion=$p.publishedProductVersion;
 scope='unreleased. Bytes never uploaded; this same isolated run uses both forms of a single publish output.'
} | ConvertTo-Json | Set-Content -LiteralPath $f -Encoding utf8
$ux=Join-Path $ev 'runtime-allowed'
New-Item -Path $ux -ItemType Directory -Force | Out-Null
"MELOS_M0_FROZEN_INSTALLER=$setup","MELOS_M0_FROZEN_PORTABLE=$zip","MELOS_M0_FROZEN_MANIFEST=$f","MELOS_M0_ACCEPT_EVIDENCE=$ux" |
 Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
"## Frozen package identity (no binary shared)" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
Get-Content $f | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
Get-Content $f
