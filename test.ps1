# Builds the mod, runs it in a small muted RimWorld window with its own save folder, and checks the result.
# Your normal saves, settings and mod list are not used.
#   ./test.ps1                     scripted test with a fake AI, costs nothing
#   ./test.ps1 -LiveDays 2         plays two days with the real Claude Code, on your own plan; -Late starts at day 20
param(
    [string]$RimWorldDir = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld',
    [int]$TimeoutSeconds = 600, [double]$LiveDays = 0, [string]$Model = 'sonnet', [int]$MaxCalls = 8, [switch]$Late)
$ErrorActionPreference = 'Stop'

$link = Join-Path $RimWorldDir 'Mods\RimSlopC'
if (-not (Test-Path $link)) {
    New-Item -ItemType Directory -Force (Split-Path $link) | Out-Null
    New-Item -ItemType Junction -Path $link -Target (Join-Path $PSScriptRoot 'mod') | Out-Null
}

$data = Join-Path $env:TEMP 'rimslop-test-C'
New-Item -ItemType Directory -Force "$data\Config" | Out-Null
Remove-Item "$data\Screenshots\*.png", "$data\selftest.txt", "$data\progress.txt", "$data\Config\Mod_*.xml" -ErrorAction SilentlyContinue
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

# The game only finds Harmony when Steam lists it as subscribed, so the test borrows its files, see below. All expansions are on.
$expansions = 'Royalty', 'Ideology', 'Biotech', 'Anomaly', 'Odyssey' | Where-Object { Test-Path "$RimWorldDir\Data\$_" } | ForEach-Object { "ludeon.rimworld.$($_.ToLower())" }
$mods = @('ludeon.rimworld') + $expansions + 'sy101.rimslopc'
$version = (Get-Content "$RimWorldDir\Version.txt" -TotalCount 1)
@"
<?xml version="1.0" encoding="utf-8"?>
<ModsConfigData>
  <version>$version</version>
  <activeMods>$(($mods | ForEach-Object { "<li>$_</li>" }) -join '')</activeMods>
  <knownExpansions>$(($expansions | ForEach-Object { "<li>$_</li>" }) -join '')</knownExpansions>
</ModsConfigData>
"@ | Set-Content "$data\Config\ModsConfig.xml" -Encoding utf8

function Build($project, $configuration) {
    dotnet build $project -c $configuration "-p:RimWorldDir=$RimWorldDir" -nologo -v quiet
    if ($LASTEXITCODE) { throw "$project $configuration build failed" }
}
Build "$PSScriptRoot\tests\FakeClaude" Release
$fake = "$PSScriptRoot\tests\FakeClaude\bin\Release\net10.0\FakeClaude.exe"

$harmony = "$RimWorldDir\..\..\workshop\content\294100\2009463077\1.7\Assemblies"

# Several checkouts may be tested on one PC, but only one game may run at a time.
$mutex = New-Object System.Threading.Mutex($false, 'Global\RimSlopTest')
$mine = $false
$game = $null
try {
    'Waiting for our turn to run the game...'
    try { $mine = $mutex.WaitOne() } catch [System.Threading.AbandonedMutexException] { $mine = $true }
    while (Get-Process RimWorld -ErrorAction SilentlyContinue) { Start-Sleep 5 } # someone is playing: leave their game alone
    Build "$PSScriptRoot\src" Debug
    Copy-Item "$harmony\*.dll" "$PSScriptRoot\mod\Assemblies"
    $arguments = @('-quicktest', '-rimsloptest', "`"-savedatafolder=$data`"", "`"-rimslopfake=$fake`"")
    if ($LiveDays) { $arguments += "-rimsloplive=$LiveDays", "-rimslopmodel=$Model", "-rimslopcalls=$MaxCalls" }
    if ($Late) { $arguments += '-rimsloplate' }
    $game = Start-Process "$RimWorldDir\RimWorld.exe" -PassThru -WorkingDirectory $RimWorldDir -ArgumentList $arguments
    $loaded = $game.WaitForExit(120000) -or (Test-Path "$data\progress.txt") # no progress by now means the mod did not load
    if (-not $loaded -or -not $game.WaitForExit($TimeoutSeconds * 1000)) { $game.Kill(); $game.WaitForExit(); Write-Warning 'Timed out.' }
    $log = "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs\Player.log"
    if (Test-Path $log) { Copy-Item $log "$data\Player.log" }
}
finally {
    if ($game -and -not $game.HasExited) { $game.Kill() } # ours, never anyone else's
    Get-ChildItem $harmony -Filter *.dll | ForEach-Object { Remove-Item "$PSScriptRoot\mod\Assemblies\$($_.Name)" -ErrorAction SilentlyContinue }
    if ($mine) { $mutex.ReleaseMutex() }
    Build "$PSScriptRoot\src" Release
}

$result = if (Test-Path "$data\selftest.txt") { Get-Content "$data\selftest.txt" -Raw -Encoding utf8 } else { "FAIL no result, see $data\Player.log and progress.txt" }
$result
if ($result -notlike 'PASS*') { exit 1 }
