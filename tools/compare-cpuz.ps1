# Compares TuneForge's hardware values with a report saved by CPU-Z, value by value. Reads both, changes nothing.
#   1. In CPU-Z: Tools > Save Report (.TXT)  (or, as administrator: cpuz.exe -txt=report)
#   2. .\tools\compare-cpuz.ps1 -Report C:\path\report.txt
# Written for one Intel laptop with an NVIDIA card; lines that a PC lacks are skipped.
param([Parameter(Mandatory)][string]$Report, [string]$BinDir)
if (-not $BinDir) { $BinDir = Join-Path $PSScriptRoot '..\build\bin' }
$z = [IO.File]::ReadAllText((Resolve-Path $Report), [Text.Encoding]::Default) -replace "`r", ''
$t = ((& (Join-Path $BinDir 'tfcli.exe') hardware) -join "`n")
function Find-Value($text, $pattern) { $m = [regex]::Match($text, "(?m)$pattern"); if ($m.Success) { $m.Groups[1].Value.Trim() } }
function Find-Number($s) { $m = [regex]::Match("$s".Replace(',', ''), '-?\d+(\.\d+)?'); if ($m.Success) { [double]::Parse($m.Value, [Globalization.CultureInfo]::InvariantCulture) } }
function Get-Plain($s) { ("$s" -replace '\((R|TM)\)|,|\.$|64-byte line|-way|KBytes|MBytes|GBytes', '' -replace '[^A-Za-z0-9.+]', '').ToLowerInvariant() }

# what, CPU-Z's line, TuneForge's line, how: text | number (with a tolerance) | has (one contains the other)
$rows = @(
    @('Processor', '^\tSpecification\t+(.+)$', '^    Specification: +(.+)$', 'text'),
    @('Code name', '^\tCodename\t+(.+)$', '^    Code name: +(.+)$', 'has'),
    @('Cores', '^\tNumber of cores\t+(\d+)', '^    Cores: +(\d+)', 'number', 0),
    @('Threads', '^\tNumber of threads\t+(\d+)', '^    Threads: +(\d+)', 'number', 0),
    @('Microcode', '^\tMicrocode Revision\t+(\S+)', '^    Microcode: +(\S+)', 'text'),
    @('Base power, W', '^\tTDP Limit\t+(\S+)', '^    Base power: +(\S+)', 'number', 0.5),
    @('Highest multiplier', '^\tMax turbo ratio\t+(\d+)', '^    Highest multiplier: +\S (\S+)', 'number', 0),
    @('E-core highest multiplier', '^\tRatio 1 E-Core\t+(\d+)', '^    E-core highest clock: +(\S+)', 'ghz'),
    @('L1 data cache', '^\tL1 Data cache\t+(.+)$', '^    L1 data: +(.+)$', 'text'),
    @('L1 instruction cache', '^\tL1 Instruction cache\t+(.+)$', '^    L1 instruction: +(.+)$', 'text'),
    @('L2 cache', '^\tL2 cache\t+(.+)$', '^    L2: +(.+)$', 'text'),
    @('L3 cache', '^\tL3 cache\t+(.+)$', '^    L3: +(.+)$', 'text'),
    @('Memory type', '^Memory Type\t+(.+)$', '^    Type: +(.+)$', 'text'),
    @('Memory size, GB', '^Memory Size\t+(\d+)', '^    Installed: +(\d+)', 'number', 0),
    @('Memory clock, MHz', '^Memory Frequency\t+(\S+)', '^    Running at: .*\(([\d,.]+) MHz', 'number', 8),
    @('Module part number', '^\tPart number\t+(.+)$', '^    Part number: +(.+)$', 'text'),
    @('Module voltage, V', '^\tNominal Voltage\t+(\S+)', '^    Voltage: +(\S+)', 'number', 0.01),
    @('Motherboard', '^\tmodel\t+(MS-\S+|.+)$', '(?s)^  Motherboard\n.*?    Model: +([^\n]+)', 'text'),
    @('BIOS version', '^DMI BIOS\t*\n\tvendor.*\n\tversion\t+(.+)$', '^    BIOS version: +(.+)$', 'text'),
    @('Graphics card', '^\tName\t+(NVIDIA .+)$', '^GRAPHICS: (NVIDIA .+)$', 'text'),
    @('Graphics chip', '^Display adapter 0(?s:.*?)\n\tCodename\t+([^\n]+)', '^    Chip: +(.+)$', 'text'),
    @('Graphics cores', '^\tCores\t+(\d+)', '^    CUDA cores: +(\S+)', 'number', 0),
    @('ROPs', '^\tROP Units\t+(\d+)', '^    ROPs: +(\d+)', 'number', 0),
    @('Graphics base clock, MHz', 'Level\tBase\n\t\tCore clock\t+(\S+)', '^  Chip(?s:.*?)    Base clock: +(\S+)', 'number', 1),
    @('Graphics boost clock, MHz', 'Level\tBoost\n\t\tCore clock\t+(\S+)', '^    Boost clock: +(\S+)', 'number', 1),
    @('Graphics memory type', '^\tMemory type\t+(GDDR\w+)', '^    Memory type: +(.+)$', 'text'),
    @('Graphics memory bus, bits', '^\tMemory bus width\t+(\d+)', '^    Memory bus: +(\d+)', 'number', 0),
    @('Graphics slows down at, C', 'Thermal Limit.*?([\d.]+) \S+ \(slowdown\)', '^    Slows down at: +(\d+)', 'number', 0),
    @('Default power limit, W', '^\tPower Limit\t+(\S+)', '^    Power limit: +(?:.*now, )?(\d+)', 'number', 0.5),
    @('First drive', '(?s)^Drive\t0.*?\tName\t+([^\n]+)', '^DRIVE: (.+)$', 'text'),
    @('First drive firmware', '^\tRevision\t+(SN\S+|.+)$', '^    Firmware: +(.+)$', 'text'),
    @('Screen model', '(?s)^Monitor 0.*?\tID\t+([^\n]+)', '^    Panel model: +(.+)$', 'text'),
    @('Screen size, inches', '^\tSize\t+([\d.]+) inches', '^    Size: +([\d.]+) inches', 'number', 0.1))
$same = 0; $diff = 0
$out = foreach ($r in $rows) {
    $a = Find-Value $z $r[1]; $b = Find-Value $t $r[2]
    if (-not $a -and -not $b) { continue }
    $ok = switch ($r[3]) {
        'number' { $x = Find-Number $a; $y = Find-Number $b; $null -ne $x -and $null -ne $y -and [Math]::Abs($x - $y) -le $r[4] }
        'ghz' { $x = Find-Number $a; $y = Find-Number $b; $null -ne $x -and $null -ne $y -and [Math]::Abs($x - $y * 10) -lt 0.5 }
        'has' { $x = Get-Plain $a; $y = Get-Plain $b; $x -and $y -and ($x.Contains($y) -or $y.Contains($x)) }
        default { (Get-Plain $a) -and (Get-Plain $a) -eq (Get-Plain $b) }
    }
    if ($ok) { $same++ } else { $diff++ }
    [pscustomobject]@{ Value = $r[0]; 'CPU-Z' = $a; TuneForge = $b; Result = $(if ($ok) { 'same' } elseif (-not $a) { 'only TuneForge' } elseif (-not $b) { 'only CPU-Z' } else { 'DIFFERENT' }) }
}
$out | Format-Table -AutoSize | Out-String -Width 220
"$same the same, $diff not."
