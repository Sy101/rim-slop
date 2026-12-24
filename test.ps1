# Builds the mod, runs it in a small muted RimWorld window with its own save folder, and checks the result.
# Your normal saves, settings and mod list are not used.
param([string]$RimWorldDir = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld', [int]$TimeoutSeconds = 420)
$ErrorActionPreference = 'Stop'

if (Get-Process RimWorld -ErrorAction SilentlyContinue) { throw 'RimWorld is already running. Close it first.' }

$link = Join-Path $RimWorldDir 'Mods\RimSlop'
if (-not (Test-Path $link)) {
    New-Item -ItemType Directory -Force (Split-Path $link) | Out-Null
    New-Item -ItemType Junction -Path $link -Target (Join-Path $PSScriptRoot 'mod') | Out-Null
}

$data = Join-Path $env:TEMP 'rimslop-test'
New-Item -ItemType Directory -Force "$data\Config" | Out-Null
Remove-Item "$data\Screenshots\*.png" -ErrorAction SilentlyContinue
@'
<?xml version="1.0" encoding="utf-8"?>
<PrefsData>
  <volumeMaster>0</volumeMaster>
  <screenWidth>1280</screenWidth>
  <screenHeight>720</screenHeight>
  <fullscreen>False</fullscreen>
  <runInBackground>True</runInBackground>
</PrefsData>
'@ | Set-Content "$data\Config\Prefs.xml" -Encoding utf8

function Build($configuration) {
    dotnet build "$PSScriptRoot\src" -c $configuration "-p:RimWorldDir=$RimWorldDir" -nologo -v quiet
    if ($LASTEXITCODE) { throw "$configuration build failed" }
}

Build Debug
$resultFile = "$data\selftest.txt"
Remove-Item $resultFile -ErrorAction SilentlyContinue
try {
    $game = Start-Process "$RimWorldDir\RimWorld.exe" -PassThru -WorkingDirectory $RimWorldDir -ArgumentList `
        '-quicktest', '-rimsloptest', '-mod=Sy101.RimSlop', "`"-savedatafolder=$data`""
    if (-not $game.WaitForExit($TimeoutSeconds * 1000)) { $game.Kill(); Write-Warning 'Timed out.' }
}
finally { Build Release }

$result = if (Test-Path $resultFile) { Get-Content $resultFile -Raw } else { 'FAIL no result, see Player.log' }
$result
if ($result -notlike 'PASS*') { exit 1 }
