param([Parameter(Mandatory)][string] $Evidence)
$ErrorActionPreference = 'Stop'
$r = @(Import-Csv (Join-Path $Evidence 'samples.csv'))
function Phase([string] $Name) { @($r | Where-Object phase -eq $Name) }
function Seq([object[]] $Data,[string] $Column) {
    @($Data | ForEach-Object { [double]::Parse($_.$Column,[Globalization.CultureInfo]::InvariantCulture) })
}
function Pct([double[]] $Data,[double] $P) {
    $z = @($Data | Sort-Object)
    if ($z.Count -eq 0) { throw 'No metric samples' }
    $z[[Math]::Max(0,[Math]::Ceiling($P * $z.Count) - 1)]
}
function Mib([double] $B) { '{0:F3}' -f ($B / 1MB) }
function Range([double[]] $Data) {
    $m = $Data | Measure-Object -Minimum -Maximum
    '{0}..{1}' -f $m.Minimum,$m.Maximum
}
function Describe([string] $Label,[object[]] $Data) {
    $p = Seq $Data 'private_bytes'
    $w = Seq $Data 'working_set_bytes'
    $st = $p | Measure-Object -Minimum -Maximum
    $t = Seq $Data 'threads'
    $h = Seq $Data 'handles'
    $g = Seq $Data 'gdi'
    $u = Seq $Data 'user'
    "$Label n=$($Data.Count): private MiB min/median/max=$(Mib $st.Minimum)/$(Mib (Pct $p 0.5))/$(Mib $st.Maximum), page-resident median=$(Mib (Pct $w 0.5)); process handles=$(Range $h), threads=$(Range $t), GDI=$(Range $g), USER=$(Range $u)"
}
function Idle([string] $Label,[object[]] $Data) {
    $ms = Seq $Data 'elapsed_ms'
    $cpu = Seq $Data 'cpu_100ns'
    $wall = $ms[-1]-$ms[0]
    if ($wall -le 0) { throw "Invalid $Label timing" }
    $oneCorePc = 100.0*($cpu[-1]-$cpu[0])/($wall*10000.0)
    '{0}: duration={1:F3}s own process CPU={2:F3}% of one core (+ probe overhead, excludes DWM/system)' -f $Label,($wall/1000.0),$oneCorePc
}
function AssertSeries([object[]] $Data,[int] $Start,[int] $End,[string] $Stage) {
    if ($Data.Count -ne ($End-$Start+1)) { throw "Invalid $Stage sample count" }
    if (($Data.cycle -join ',') -ne (($Start..$End) -join ',')) { throw "Invalid $Stage sample order" }
}
$warmOpen = @(Phase 'warm_open'); $warmDone = @(Phase 'warm_closed')
$opens = @(Phase 'cycle_open'); $closes = @(Phase 'cycle_closed')
$oIdle = @(Phase 'idle_visible'); $cIdle = @(Phase 'closed_reuse_device')
$released = @(Phase 'closed_after_device_release')
AssertSeries $warmOpen 1 8 'warm-up open'
AssertSeries $warmDone 1 8 'warm-up close'
AssertSeries $opens 1 100 'measured open'
AssertSeries $closes 1 100 'measured close'
AssertSeries $oIdle 0 12 'static open'
AssertSeries $cIdle 0 24 'closed, retained device'
AssertSeries $released 0 6 'released device'
$closeFirst = @($closes | Select-Object -First 10)
$closeLast = @($closes | Select-Object -Last 10)
$opensMs = Seq $opens 'transition_ms'; $closesMs = Seq $closes 'transition_ms'
$lines = @(
    'All samples are from the single x64 native fixture process (capture and counters included), not Melos, DWM, system GPU or other apps.'
    '100 real DWM open/close observations after eight warm-ups. Times include test instrumentation and wait for visible proof, not display frame times.'
    (Describe 'boot (before device, test guard and sampling already initialized)' @(Phase 'boot_before_graphics'))
    (Describe 'device ready, no layered window' @(Phase 'shared_graphics_ready'))
    (Describe 'all open observations' $opens)
    (Describe 'all closed observations' $closes)
    (Describe 'first 10 closed observations' $closeFirst)
    (Describe 'last 10 closed observations' $closeLast)
    (Describe 'static open (no renderer submits, samples once a second)' $oIdle)
    (Describe 'closed, device retained (natural settling, no trim)' $cIdle)
    (Describe 'explicit DXGI Trim observation' @(Phase 'closed_after_explicit_trim'))
    (Describe 'closed after graphics object release' $released)
    (Describe 'fresh graphics reconstruction' @(Phase 'fresh_device_rebuild'))
    (Describe 'done, graphics released again' @(Phase 'done'))
    (Idle 'open idle' $oIdle)
    (Idle 'closed idle' $cIdle)
    ('observable open WARP VM wall time p50/p95={0:F2}/{1:F2} ms; close p50/p95={2:F2}/{3:F2} ms' -f (Pct $opensMs 0.5),(Pct $opensMs 0.95),(Pct $closesMs 0.5),(Pct $closesMs 0.95))
    ('first→last 10 closed median private delta {0:F3} MiB; actual experiment, not a no-leak proof' -f (((Pct (Seq $closeLast 'private_bytes') 0.5)-(Pct (Seq $closeFirst 'private_bytes') 0.5))/1MB))
    ('natural close: 0s→24s retained-device private delta {0:F3} MiB; explicit trim and release are separate observations' -f (([double]$cIdle[-1].private_bytes-[double]$cIdle[0].private_bytes)/1MB))
)
$lines | Tee-Object -FilePath (Join-Path $Evidence 'summary.txt')
