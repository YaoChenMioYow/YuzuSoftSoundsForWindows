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

Write-Output ("Tag: " + $arc.Tag + "  entries: " + $arc.Dir.Count)
$arc.Dir | Group-Object Type | Sort-Object Count -Descending | ForEach-Object { "{0}`t{1}" -f $_.Name, $_.Count }
Write-Output "--- first 20 entries ---"
$arc.Dir | Select-Object -First 20 | ForEach-Object { "{0}`t{1}`t{2}" -f $_.Name, $_.Type, $_.Size }
$arc.Dispose()
