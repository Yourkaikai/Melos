param(
    [Parameter(Mandatory)] [string]$Stock,
    [Parameter(Mandatory)] [string]$Candidate,
    [Parameter(Mandatory)] [string]$Results,
    [switch]$ControlOnly
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$stock = (Resolve-Path -LiteralPath $Stock).Path
$candidate = (Resolve-Path -LiteralPath $Candidate).Path
if ($stock -eq $candidate) { throw 'Use two separate checkouts' }
$stockHead = & git -C $stock rev-parse HEAD
if ($LASTEXITCODE -or $stockHead -cne '1c2a1b4689dc63c4f9fde5924b20c535921fc425') {
    throw 'Stock checkout must be the exact reviewed control'
}
$candidateHead = & git -C $candidate rev-parse HEAD
if ($LASTEXITCODE) { throw 'Cannot resolve candidate SHA' }
Write-Host "ART_REF control=$stockHead candidate=$candidateHead"

New-Item -ItemType Directory -Path $Results -Force | Out-Null
$root = (Resolve-Path -LiteralPath $Results).Path
$fixtureRoot = Join-Path $root 'fixtures'
$stockQa = Join-Path $stock 'qa/artwork-stream-lifetime'
$candidateQa = Join-Path $candidate 'qa/artwork-stream-lifetime'
if (Test-Path -LiteralPath $stockQa) { throw 'Use a clean disposable stock checkout (QA copy already exists)' }
New-Item -ItemType Directory -Path $stockQa -Force | Out-Null
foreach ($name in 'ArtworkStreamProbe.csproj', 'Program.cs') {
    Copy-Item -LiteralPath (Join-Path $candidateQa $name) -Destination $stockQa
}

function Build-Probe {
    param([string]$Qa, [string]$Destination)
    & dotnet build (Join-Path $Qa 'ArtworkStreamProbe.csproj') --configuration Release -o $Destination | ForEach-Object { Write-Host $_ }
    if ($LASTEXITCODE) { throw "WPF build failed for $Qa (exit $LASTEXITCODE)" }
    return (Join-Path $Destination 'AFMediaBar.Layout.Tests.dll')
}

function Invoke-Probe {
    param([string]$Binary, [string[]]$Arguments, [string]$Log)
    $run = [System.Collections.Generic.List[string]]::new()
    & dotnet $Binary @Arguments 2>&1 | ForEach-Object {
        $line = $_.ToString()
        $run.Add($line)
        Write-Host $line
    }
    $probeExit = $LASTEXITCODE
    $run | Set-Content -LiteralPath (Join-Path $root $Log) -Encoding utf8
    if ($probeExit) { throw "WPF probe failed in $Log (exit $probeExit)" }
    return $run.ToArray()
}

$baseline = Build-Probe -Qa $stockQa -Destination (Join-Path $root 'stock-bin')
$null = Invoke-Probe -Binary $baseline -Arguments @('make', $fixtureRoot) -Log 'fixtures.log'
$baselineReach = @(Invoke-Probe -Binary $baseline -Arguments @('reach', $fixtureRoot, 'baseline') -Log 'stock-reach.log')

if ($ControlOnly) {
    Write-Host 'ART_CONTROL_ONLY: confirmed positive stock retention and eviction negative control; no candidate was built.'
    exit 0
}

$modified = Build-Probe -Qa $candidateQa -Destination (Join-Path $root 'candidate-bin')
$newReach = @(Invoke-Probe -Binary $modified -Arguments @('reach', $fixtureRoot, 'candidate') -Log 'candidate-reach.log')
$a = @($baselineReach | Where-Object { $_.StartsWith('ART_PIXELS ') })
$b = @($newReach | Where-Object { $_.StartsWith('ART_PIXELS ') })
if ($a.Count -ne 17 -or $b.Count -ne $a.Count) { throw 'Expected 17 validated pixel witnesses per variant' }
for ($i = 0; $i -lt $a.Count; $i++) {
    if ($a[$i] -cne $b[$i]) { throw "WPF visual equality failed: $($a[$i]) <> $($b[$i])" }
}
Write-Host 'ART_PIXEL_PARITY: 17 complete WPF signatures match (dimensions, DPI, native format, native and BGRA pixels, square crop).'

function Run-Performance {
    param([string]$Binary, [string]$Variant, [string]$Mode)
    $lines = @(Invoke-Probe -Binary $Binary -Arguments @('perf', $fixtureRoot, $Variant, $Mode) -Log "$Variant-$Mode.log")
    $samples = @($lines | Where-Object { $_.StartsWith('ART_SAMPLE ') } | ForEach-Object {
        $_.Substring('ART_SAMPLE '.Length) | ConvertFrom-Json
    })
    if ($samples.Count -ne 6 -or ($samples.AtSeconds -join ',') -ne '-1,0,1,10,60,61') { throw 'Incomplete memory timeline' }
    return $samples
}

# Same runner, fresh process each time. Alternate which build runs first between the two workload patterns.
$stockQuiet = @(Run-Performance -Binary $baseline -Variant 'baseline' -Mode 'quiet')
$candidateQuiet = @(Run-Performance -Binary $modified -Variant 'candidate' -Mode 'quiet')
$candidateRotate = @(Run-Performance -Binary $modified -Variant 'candidate' -Mode 'rotate')
$stockRotate = @(Run-Performance -Binary $baseline -Variant 'baseline' -Mode 'rotate')

function Compare-Samples {
    param([object[]]$StockSamples, [object[]]$CandidateSamples)
    for ($i = 0; $i -lt $StockSamples.Count; $i++) {
        $x = $StockSamples[$i]
        $y = $CandidateSamples[$i]
        if ($x.AtSeconds -ne $y.AtSeconds -or $x.Mode -ne $y.Mode -or
            $x.CacheCount -ne $y.CacheCount -or $x.RepeatReads -ne $y.RepeatReads -or $x.RepeatBytes -ne $y.RepeatBytes) {
            throw 'Not a matched performance trace'
        }
        'ART_PAIR ' + ([ordered]@{
            Mode = $x.Mode; AtSeconds = $x.AtSeconds;
            StockPrivate = $x.PrivateBytes; CandidatePrivate = $y.PrivateBytes;
            RawPrivateBytesSaved = $x.PrivateBytes - $y.PrivateBytes;
            StockDeltaFromWarm = $x.PrivateBytes - $StockSamples[0].PrivateBytes;
            CandidateDeltaFromWarm = $y.PrivateBytes - $CandidateSamples[0].PrivateBytes;
            MatchedDeltaBytesSaved = ($x.PrivateBytes - $StockSamples[0].PrivateBytes) - ($y.PrivateBytes - $CandidateSamples[0].PrivateBytes);
            StockManagedEstimate = $x.ManagedEstimateBytes; CandidateManagedEstimate = $y.ManagedEstimateBytes;
            StockRetainedOriginalsBytes = $x.OriginalBytes; CandidateRetainedOriginalsBytes = $y.OriginalBytes;
            StockGen2 = $x.Gen2; CandidateGen2 = $y.Gen2
        } | ConvertTo-Json -Compress)
    }
}
$summary = @((Compare-Samples -StockSamples $stockQuiet -CandidateSamples $candidateQuiet);
    (Compare-Samples -StockSamples $stockRotate -CandidateSamples $candidateRotate))
$summary | Tee-Object -FilePath (Join-Path $root 'paired-private-bytes.log')
