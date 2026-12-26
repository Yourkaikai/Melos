[CmdletBinding()]
param([Parameter(Mandatory)][string]$PublishDir)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\src\AFMediaBar\Assets\Focus'
$payload = Join-Path $PublishDir 'Assets\Focus'
# Required even if accidentally deleted from the source tree. Other files follow the project's recursive copy rule.
foreach ($name in @('focus.html', 'interface-text.js', 'viewer.js', 'stage.css', 'sea\water.mp4', 'sea\water-4k.mp4', 'atmosphere\mist-loop.mp4')) {
    if (-not (Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) {
        throw "Missing required offline scene source: $name"
    }
}
$prefix = (Get-Item -LiteralPath $source).FullName + [IO.Path]::DirectorySeparatorChar
foreach ($file in Get-ChildItem -LiteralPath $source -File -Recurse) {
    $name = $file.FullName.Substring($prefix.Length)
    $path = Join-Path $payload $name
    $published = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
    if ($null -eq $published -or $published.PSIsContainer -or
        $file.Length -eq 0 -or $published.Length -ne $file.Length) {
        throw "Offline scene file missing, empty or wrong length: $name"
    }

    # Compare in blocks so the two 4K video copies never need to fit in memory together.
    $expected = $actual = $null
    try {
        $expected = [IO.BinaryReader]::new($file.OpenRead())
        $actual = [IO.BinaryReader]::new($published.OpenRead())
        do {
            $chunk = $expected.ReadBytes(64KB)
            if (-not [Linq.Enumerable]::SequenceEqual($chunk, $actual.ReadBytes(64KB))) {
                throw "Offline scene content differs from source: $name"
            }
        } while ($chunk.Length -eq 64KB)
    } finally {
        if ($actual) { $actual.Dispose() }
        if ($expected) { $expected.Dispose() }
    }
}

$payloadPrefix = (Get-Item -LiteralPath $payload).FullName + [IO.Path]::DirectorySeparatorChar
foreach ($file in Get-ChildItem -LiteralPath $payload -Recurse -File -Force) {
    $name = $file.FullName.Substring($payloadPrefix.Length)
    if (-not (Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) {
        throw "Unexpected offline scene file: $name"
    }
}
