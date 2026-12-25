# Builds the mod, runs it in a small muted RimWorld window with its own save folder, and checks the result.
# Your normal saves, settings and mod list are not used.
#   ./test.ps1          Rim Slop alone, without the add-on for custom events. Uses a fake Claude with fixed answers
#   ./test.ps1 -Live    plays a few days with the real Claude Code (uses your plan)
#   ./test.ps1 -Custom  only the add-on: writing a custom event, rehearsal in a second hidden copy of the game, and the event itself.
#                       Then loads that colony without the add-on, and once more with it (a few minutes)
#   ./test.ps1 -Bench   measures how long each part of the mod keeps the game waiting, with a fake Claude
#   ./test.ps1 -Long    plays a developed colony for 30 days with the real Claude Code (uses your plan), and writes down how the story went
#                       -Fake (free) -Days 30 -MaxCalls 90 -Difficulty Rough -Backup Cassandra -Seed 1 -Model sonnet -Effort low -Continue (goes on from the last save)
#   ./test.ps1 -Live -Idea "..." -Model opus    the real Claude Code writes one custom event from this idea
param(
    [string]$RimWorldDir = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld',
    [int]$TimeoutSeconds = 420,
    [string[]]$WorkshopMods = @('2009463077', '3730168769'), # Harmony, and Events Expanded: a mod with many events, to check that they are picked up.
    [switch]$Live, [string]$Model = 'sonnet', [string]$Effort = 'low', [int]$Plans = 3, [int]$MaxCalls = 6,
    [switch]$Custom, [string]$Idea = '', [switch]$Bench,
    [switch]$Long, [switch]$Fake, [switch]$Continue, [int]$Days = 30, [int]$Seed = 1, [ValidateSet('Cassandra', 'Phoebe', 'Randy')][string]$Backup = 'Cassandra',
    [ValidateSet('Peaceful', 'Easy', 'Medium', 'Rough', 'Hard', 'Extreme')][string]$Difficulty = 'Rough'
)
$ErrorActionPreference = 'Stop'
if (($Custom -or $Idea) -and -not $PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 3000 }
if ($Long) {
    if (-not $PSBoundParameters.ContainsKey('MaxCalls')) { $MaxCalls = if ($Fake) { 1000 } else { 3 * $Days } }
    if (-not $PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 900 + 300 * $Days }
}

# Only one test may run the game at a time, and never next to the player's own game.
# Taken before anything is prepared, because all tests share the link to the mod and the data folder.
$turn = New-Object System.Threading.Mutex($false, 'Global\RimSlopTest')
try { [void]$turn.WaitOne() } catch [System.Threading.AbandonedMutexException] { }
try { # Whatever goes wrong, the turn is given back at the end. Not indented, because the texts below may not be.

$addOn = [bool]($Custom -or $Idea)
foreach ($pair in @('RimSlop', 'mod'), @('RimSlopCustomEvents', 'custom-events\mod')) { # Always both, because they only fit together from the same checkout.
    $link = Join-Path $RimWorldDir "Mods\$($pair[0])"
    $modFolder = Join-Path $PSScriptRoot $pair[1]
    $old = Get-Item $link -Force -ErrorAction SilentlyContinue
    if ($old -and $old.LinkType -ne 'Junction') { throw "$link is a real folder, not a link made by this script. Move it away first." }
    if (-not $old -or $old.Target -ne $modFolder) {
        # The game loads the checkout that was tested last.
        if ($old) { [IO.Directory]::Delete($link) } # Deletes only the link.
        New-Item -ItemType Directory -Force (Split-Path $link) | Out-Null
        New-Item -ItemType Junction -Path $link -Target $modFolder | Out-Null
    }
}

$data = Join-Path $env:TEMP $(if ($addOn) { 'rimslop-test-custom' } else { 'rimslop-test' })
if ($Long) { # Each in a folder of its own, which no later test touches.
    $data = Join-Path $env:TEMP "rimslop-long\$(Get-Date -Format 'yyyy-MM-dd_HH-mm-ss')"
    if ($Continue) {
        $data = Get-ChildItem "$env:TEMP\rimslop-long" -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Path "$($_.FullName)\state.json" } | Sort-Object Name | Select-Object -Last 1 -ExpandProperty FullName
        if (-not $data) { throw 'There is no long run to continue.' }
    }
    Write-Host "The records go to $data`nThis takes about $([Math]::Ceiling(2 + $Days * $(if ($Fake) { 0.4 } else { 1 }))) minutes. Other tests wait until it is done. $data\progress.txt says how far it is."
}
$fakeFolder = "$data\fake"
New-Item -ItemType Directory -Force "$data\Config", $fakeFolder | Out-Null
Remove-Item $(if ($Long) { "$data\selftest.txt" } elseif ($Live) { "$data\Screenshots\live-*.png" } else { "$data\Screenshots\*.png" }), "$fakeFolder\*", "$data\Config\Mod_*RimSlop*" -ErrorAction SilentlyContinue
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

$expansions = 'royalty', 'ideology', 'biotech', 'anomaly', 'odyssey' | Where-Object { Test-Path "$RimWorldDir\Data\$_" } | ForEach-Object { "ludeon.rimworld.$_" }
$workshop = foreach ($id in $WorkshopMods) {
    $folder = [IO.Path]::GetFullPath("$RimWorldDir\..\..\workshop\content\294100\$id")
    if (-not (Test-Path "$folder\About\About.xml")) { throw "Workshop mod $id is not on this computer." }
    [pscustomobject]@{ Folder = $folder; Link = "$RimWorldDir\Mods\RimSlop-test-$id"; Name = ([xml](Get-Content "$folder\About\About.xml" -Raw -Encoding utf8)).ModMetaData.packageId.ToLower() }
}
$mods = @($workshop[0].Name, 'ludeon.rimworld') + $expansions + @($workshop | Select-Object -Skip 1 | ForEach-Object Name) + 'sy101.rimslop'
$version = (Get-Content "$RimWorldDir\Version.txt" -Raw).Trim()
function Set-Mods($active) {
@"
<?xml version="1.0" encoding="utf-8"?>
<ModsConfigData>
  <version>$version</version>
  <activeMods>$(($active | ForEach-Object { "<li>$_</li>" }) -join '')</activeMods>
  <knownExpansions>$(($expansions | ForEach-Object { "<li>$_</li>" }) -join '')</knownExpansions>
</ModsConfigData>
"@ | Set-Content "$data\Config\ModsConfig.xml" -Encoding utf8
}

function Build($project, $configuration, $optimize = $configuration -eq 'Release') {
    # From scratch: the build doesn't notice when only Optimize changes, and would test or measure the wrong one.
    dotnet build "$PSScriptRoot\$project" -c $configuration "-p:RimWorldDir=$RimWorldDir" "-p:Optimize=$optimize" --no-incremental -nologo -v quiet
    if ($LASTEXITCODE) { throw "$project $configuration build failed" }
}

if ($addOn) { Build custom-events\compiler Release; Build custom-events\src Debug } # Builds Rim Slop too.
else { Build src Debug $Bench } # Measured as players run it.
Build tests Debug
$env:RIMSLOP_FAKE = $fakeFolder
$env:RIMSLOP_PROGRAM = "$PSScriptRoot\tests\bin\Debug\net10.0\FakeClaude.exe"
$env:RIMSLOP_LIVE_MODEL = $Model
$env:RIMSLOP_LIVE_EFFORT = $Effort
$env:RIMSLOP_LIVE_PLANS = $Plans
$env:RIMSLOP_LIVE_CALLS = $MaxCalls
$env:RIMSLOP_LIVE_IDEA = $Idea
$env:RIMSLOP_LONG = @{ days = $Days; seed = $Seed; backup = $Backup; difficulty = $Difficulty; model = $Model; effort = $Effort; maxCalls = $MaxCalls; fake = [bool]$Fake; continue = [bool]$Continue } | ConvertTo-Json -Compress
# Started from inside a Claude Code session, the game would pass these on to the player's Claude Code.
Get-ChildItem env: | Where-Object Name -Match '^CLAUDE' | ForEach-Object { Remove-Item "env:$($_.Name)" }

# The test needs these mods even when Steam doesn't list them, so it links them into the Mods folder while it runs.
function Remove-TestLinks {
    foreach ($mod in $workshop) { if (Test-Path $mod.Link) { [IO.Directory]::Delete($mod.Link) } } # Deletes only the link: this call refuses a real folder with files in it.
}

$resultFile = "$data\selftest.txt"

# Runs the game once and returns what the test inside it wrote down.
function Play($active, $arguments, $saved = '') {
    Set-Mods $active
    Remove-Item $resultFile, "$fakeFolder\*" -ErrorAction SilentlyContinue
    $env:RIMSLOP_SAVED = $saved
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $game = Start-Process "$RimWorldDir\RimWorld.exe" -PassThru -WorkingDirectory $RimWorldDir -ArgumentList '-quicktest', $arguments, "`"-savedatafolder=$data`""
    if (-not $game.WaitForExit($TimeoutSeconds * 1000)) { $game.Kill(); $game.WaitForExit(); Write-Warning 'Timed out.' }
    Write-Host "The game ran for $([int]$clock.Elapsed.TotalSeconds) seconds."
    Copy-Item "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs\Player.log" "$data\Player.log" -ErrorAction SilentlyContinue
    if (Test-Path $resultFile) { Get-Content $resultFile -Raw -Encoding utf8 } else { "FAIL no result, see $data\Player.log" }
}

try {
    while (Get-Process RimWorld -ErrorAction SilentlyContinue) { Start-Sleep 5 }
    Remove-TestLinks
    foreach ($mod in $workshop) { New-Item -ItemType Junction -Path $mod.Link -Target $mod.Folder | Out-Null }
    $withAddOn = $mods + 'sy101.rimslop.customevents'
    $results = @(Play $(if ($addOn) { $withAddOn } else { $mods }) $(if ($Long) { '-rimsloplong' } elseif ($Bench) { '-rimslopbench' } elseif ($Live) { '-rimsloplive' } elseif ($Custom) { '-rimsloptest -rimslopcustom' } else { '-rimsloptest' }))
    if ($Custom -and -not $Live -and $results[0] -like 'PASS*') {
        $results += Play $mods '-rimsloptest' 'rimslop-with' # The add-on is gone.
        $results += Play $withAddOn '-rimsloptest -rimslopcustom' 'rimslop-without' # And back again.
    }
}
finally {
    Remove-TestLinks
    Build custom-events\compiler Release # Always all of it: the game loads both mods from here from now on.
    Build custom-events\src Release
}
}
finally { $turn.ReleaseMutex() }

$results
if ($results -notlike 'PASS*') { exit 1 }
