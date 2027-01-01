param(
    [Parameter(Mandatory=$true)][string]$Archive,
    [string]$GarbroDir = (Join-Path $PSScriptRoot '..\tools\GARbro')
)
$ErrorActionPreference = 'Stop'
$GarbroDir = (Resolve-Path $GarbroDir).Path

Add-Type -Path (Join-Path $GarbroDir 'GameRes.dll')
Add-Type -Path (Join-Path $GarbroDir 'ArcFormats.dll')
Add-Type -Path (Join-Path $GarbroDir 'ArcLegacy.dll')
Add-Type -Path (Join-Path $GarbroDir 'ArcExtra.dll')

$cat = [GameRes.FormatCatalog]::Instance
$formatsDat = Join-Path $cat.DataDirectory 'Formats.dat'
if (Test-Path $formatsDat) {
    $fs = [IO.File]::OpenRead($formatsDat)
    try { $cat.DeserializeScheme($fs) } finally { $fs.Close() }
}

$arc = [GameRes.ArcFile]::TryOpen($Archive)
if ($null -eq $arc) {
    Write-Output ("OPEN FAILED: " + $cat.LastError)
    exit 1
}

Write-Output ("=== " + (Split-Path $Archive -Leaf) + " Tag=" + $arc.Tag + " entries=" + $arc.Dir.Count)
$tags = @{}
foreach ($e in $arc.Dir) {
    $n = $e.Name
    $key = '<none>'
    if ($n -match '(?i)(\.ogg\.sli)$') { $key = '.ogg.sli' }
    elseif ($n -match '(\.[^.\/\\]+)$') { $key = $Matches[1].ToLowerInvariant() }
    if (-not $tags.ContainsKey($key)) { $tags[$key] = @{ Count = 0; Samples = @() } }
    $tags[$key].Count++
    if ($tags[$key].Samples.Count -lt 3) { $tags[$key].Samples += $n }
}
foreach ($k in ($tags.Keys | Sort-Object { -$tags[$_].Count })) {
    Write-Output ("  {0,-10} {1,6}  e.g. {2}" -f $k, $tags[$k].Count, ($tags[$k].Samples -join ', '))
}
$arc.Dispose()
