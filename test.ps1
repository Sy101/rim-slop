# Builds the mod, runs it in a small muted RimWorld window with its own save folder, and checks the result.
# Your normal saves, settings and mod list are not used.
# Several can run at once, also from different checkouts: just start them. Results are in %TEMP%\unwritten-test\<checkout>\<test, custom, live or bench>.
#   ./test.ps1          Unwritten alone, without the add-on for custom events. Uses a fake Claude with fixed answers
#   ./test.ps1 -Live    plays a few days with the real Claude Code (uses your plan)
#   ./test.ps1 -Custom  only the add-on: writing a custom event, rehearsal in a second hidden copy of the game, and the event itself.
#                       Then loads that colony without the add-on, and once more with it (a few minutes)
#   ./test.ps1 -Bench   measures how long each part of the mod keeps the game waiting, with a fake Claude
#   ./test.ps1 -Mods -WorkshopMods 2009463077,<id>,...   tries every event, item and storyteller of these mods. Harmony first, then in load order. Details in mods.txt and report.txt
#   ./test.ps1 -Long    plays a developed colony for 30 days with the real Claude Code (uses your plan), and writes down how the story went
#                       -Fake (free) -Days 30 -MaxCalls 90 -Difficulty Rough -Backup Cassandra -Seed 1 -Model sonnet -Effort low -Continue (goes on from the last save)
#   ./test.ps1 -Live -Idea "..." -Model opus    the real Claude Code writes one custom event from this idea
param(
    [string]$RimWorldDir = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld',
    [int]$TimeoutSeconds = 420,
    [string]$WorkshopDir = "$RimWorldDir\..\..\workshop\content\294100", # Another folder for mods that aren't subscribed to.
    [string[]]$WorkshopMods = @('2009463077', '3730168769'), # Harmony, and Events Expanded: a mod with many events, to check that they are picked up.
    [switch]$Live, [string]$Model = 'sonnet', [string]$Effort = 'low', [int]$Plans = 3, [int]$MaxCalls = 6,
    [switch]$Custom, [string]$Idea = '', [switch]$Bench, [switch]$Mods, [string]$Name = 'mods', # Mod tests with different names can run at once.
    [switch]$Long, [switch]$Fake, [switch]$Continue, [int]$Days = 30, [int]$Seed = 1, [ValidateSet('Cassandra', 'Phoebe', 'Randy')][string]$Backup = 'Cassandra',
    [ValidateSet('Peaceful', 'Easy', 'Medium', 'Rough', 'Hard', 'Extreme')][string]$Difficulty = 'Rough',
    [string]$Language = 'English' # As its folder is called, for example 'German (Deutsch)'. Only for -Live and -Long: the other tests look for English words.
)
$ErrorActionPreference = 'Stop'
$addOn = [bool]($Custom -or $Idea)
if ($addOn -and -not $PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 3000 }
if ($Long) {
    if (-not $PSBoundParameters.ContainsKey('MaxCalls')) { $MaxCalls = if ($Fake) { 1000 } else { 3 * $Days } }
    if (-not $PSBoundParameters.ContainsKey('TimeoutSeconds')) { $TimeoutSeconds = 900 + 300 * $Days }
}

function New-Lock($name) { New-Object System.Threading.Mutex($false, "Global\UnwrittenTest$name") }
function Wait-Lock($lock) { try { [void]$lock.WaitOne() } catch [System.Threading.AbandonedMutexException] { } }

$env:TEMP = [IO.Path]::GetFullPath($env:TEMP) # Without short names like JOHNSM~1: the game doesn't find its own textures and sounds in such a folder.
$checkout = Split-Path $PSScriptRoot -Leaf
$data = Join-Path $env:TEMP "unwritten-test\$checkout\$(if ($addOn) { 'custom' } elseif ($Bench) { 'bench' } elseif ($Live) { 'live' } elseif ($Mods) { $Name } else { 'test' })"
if ($Long) { # Each in a folder of its own, which no later test touches.
    $data = Join-Path $env:TEMP "unwritten-long\$(Get-Date -Format 'yyyy-MM-dd_HH-mm-ss')"
    if ($Continue) {
        $data = Get-ChildItem "$env:TEMP\unwritten-long" -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Path "$($_.FullName)\state.json" } | Sort-Object Name | Select-Object -Last 1 -ExpandProperty FullName
        if (-not $data) { throw 'There is no long run to continue.' }
    }
    Write-Host "The records go to $data`nThis takes about $([Math]::Ceiling(2 + $Days * $(if ($Fake) { 0.4 } else { 1 }))) minutes. $data\progress.txt says how far it is."
}

# The same test of the same checkout waits, because it would write to the same folder.
$turn = New-Lock "-$($data.Replace('\', '/').ToLower())"
$build = New-Lock "-build-$checkout"
$linking = New-Lock '' # Older checkouts hold this one during their whole test, because their game loads the mod through the link.
$slots = 1..3 | ForEach-Object { New-Lock "-slot$_" } # shortcut: 3 games at once, each takes 2 to 5 GB of memory. Raise it on a bigger computer.
$gameFolder = Join-Path $env:TEMP "unwritten-game\$checkout-$(Split-Path $data -Leaf)"
Wait-Lock $turn
try { # Whatever goes wrong, the locks are given back at the end. Not indented, because the texts below may not be.

$fakeFolder = "$data\fake"
New-Item -ItemType Directory -Force "$data\Config", $fakeFolder | Out-Null
Remove-Item $(if ($Long) { "$data\selftest.txt" } elseif ($Live) { "$data\Screenshots\live-*.png" } else { "$data\Screenshots\*.png" }), "$fakeFolder\*", "$data\Config\Mod_*Unwritten*" -ErrorAction SilentlyContinue
@'
<?xml version="1.0" encoding="utf-8"?>
<PrefsData>
  <volumeMaster>0</volumeMaster>
  <screenWidth>1280</screenWidth>
  <screenHeight>720</screenHeight>
  <fullscreen>False</fullscreen>
  <runInBackground>True</runInBackground>
  <langFolderName>LANGUAGE</langFolderName>
</PrefsData>
'@.Replace('LANGUAGE', $Language) | Set-Content "$data\Config\Prefs.xml" -Encoding utf8

$expansions = 'royalty', 'ideology', 'biotech', 'anomaly', 'odyssey' | Where-Object { Test-Path "$RimWorldDir\Data\$_" } | ForEach-Object { "ludeon.rimworld.$_" }
$workshop = foreach ($id in $WorkshopMods) {
    $folder = [IO.Path]::GetFullPath("$WorkshopDir\$id")
    if (-not (Test-Path "$folder\About\About.xml")) { throw "Workshop mod $id is not on this computer." }
    [pscustomobject]@{ Folder = $folder; Link = "$gameFolder\Mods\$id"; Name = ([xml](Get-Content "$folder\About\About.xml" -Raw -Encoding utf8)).ModMetaData.packageId.ToLower() }
}
$modList = @($workshop[0].Name, 'ludeon.rimworld') + $expansions + @($workshop | Select-Object -Skip 1 | ForEach-Object Name) + 'sy101.unwritten'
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

function Remove-GameFolder {
    if (-not (Test-Path $gameFolder)) { return }
    # A game that outlived its test, for example because the terminal was closed.
    Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith("$gameFolder\", 'OrdinalIgnoreCase') } | Stop-Process -Force -ErrorAction SilentlyContinue
    # The links first and one by one, so that nothing behind them is ever deleted.
    Get-ChildItem $gameFolder, "$gameFolder\Mods" -Directory -Force -ErrorAction SilentlyContinue | Where-Object LinkType | ForEach-Object { [IO.Directory]::Delete($_.FullName) }
    for ($try = 1; ; $try++) {
        try { [IO.Directory]::Delete($gameFolder, $true); break }
        catch { if ($try -eq 20) { throw }; Start-Sleep 1 } # Windows lets go of the files a while after a game has ended.
    }
}

# The game looks for its mods next to its own program. So each test gets a game folder of its own, made of links, with only the mods it needs.
function New-GameFolder {
    Remove-GameFolder
    New-Item -ItemType Directory -Force "$gameFolder\Mods" | Out-Null
    foreach ($file in Get-ChildItem $RimWorldDir -File) {
        try { New-Item -ItemType HardLink -Path "$gameFolder\$($file.Name)" -Target $file.FullName | Out-Null }
        catch { Copy-Item $file.FullName $gameFolder } # The game is on another drive.
    }
    foreach ($folder in Get-ChildItem $RimWorldDir -Directory | Where-Object Name -ne 'Mods') { New-Item -ItemType Junction -Path "$gameFolder\$($folder.Name)" -Target $folder.FullName | Out-Null }
    foreach ($mod in $workshop) { New-Item -ItemType Junction -Path $mod.Link -Target $mod.Folder | Out-Null }
    # Copies, so that the next build can start while this test still runs.
    Copy-Item "$PSScriptRoot\mod" "$gameFolder\Mods\Unwritten" -Recurse
    if ($addOn) { Copy-Item "$PSScriptRoot\custom-events\mod" "$gameFolder\Mods\UnwrittenCustomEvents" -Recurse }
    Copy-Item "$PSScriptRoot\tests\bin\Debug\net10.0" "$gameFolder\FakeClaude" -Recurse
}

# The player's own game loads the checkout that was tested last. Skipped when an older checkout is testing, or when the player has a copy of the mod there.
$free = try { $linking.WaitOne(3000) } catch [System.Threading.AbandonedMutexException] { $true }
if ($free) {
    try {
        foreach ($pair in @('Unwritten', 'mod'), @('UnwrittenCustomEvents', 'custom-events\mod')) { # Always both, because they only fit together from the same checkout.
            $link = Join-Path $RimWorldDir "Mods\$($pair[0])"
            $modFolder = Join-Path $PSScriptRoot $pair[1]
            $old = Get-Item $link -Force -ErrorAction SilentlyContinue
            if (-not $old -or ($old.LinkType -eq 'Junction' -and $old.Target -ne $modFolder)) {
                if ($old) { [IO.Directory]::Delete($link) } # Deletes only the link.
                New-Item -ItemType Directory -Force (Split-Path $link) | Out-Null
                New-Item -ItemType Junction -Path $link -Target $modFolder | Out-Null
            }
        }
    }
    finally { $linking.ReleaseMutex() }
}

Wait-Lock $build
try {
    Build custom-events\compiler Release
    Build tests Debug
    try {
        if ($addOn) { Build custom-events\src Debug } # Builds Unwritten too.
        else { Build src Debug $Bench } # Measured as players run it.
        New-GameFolder
    }
    finally { Build custom-events\src Release } # For the player's own game, and always both.
}
finally { $build.ReleaseMutex() }

$env:UNWRITTEN_FAKE = $fakeFolder
$env:UNWRITTEN_PROGRAM = "$gameFolder\FakeClaude\FakeClaude.exe"
$env:UNWRITTEN_LIVE_MODEL = $Model
$env:UNWRITTEN_LIVE_EFFORT = $Effort
$env:UNWRITTEN_LIVE_PLANS = $Plans
$env:UNWRITTEN_LIVE_CALLS = $MaxCalls
$env:UNWRITTEN_LIVE_IDEA = $Idea
$env:UNWRITTEN_LONG = @{ days = $Days; seed = $Seed; backup = $Backup; difficulty = $Difficulty; model = $Model; effort = $Effort; maxCalls = $MaxCalls; fake = [bool]$Fake; continue = [bool]$Continue } | ConvertTo-Json -Compress
# Started from inside a Claude Code session, the game would pass these on to the player's Claude Code.
Get-ChildItem env: | Where-Object Name -Match '^CLAUDE' | ForEach-Object { Remove-Item "env:$($_.Name)" }

$resultFile = "$data\selftest.txt"

# Runs the game once and returns what the test inside it wrote down.
function Play($active, $arguments, $saved = '') {
    Set-Mods $active
    Remove-Item $resultFile, "$fakeFolder\*" -ErrorAction SilentlyContinue
    $env:UNWRITTEN_SAVED = $saved
    $clock = [Diagnostics.Stopwatch]::StartNew()
    # All games write to the same log file, so this one writes to its output instead.
    $game = Start-Process "$gameFolder\RimWorld.exe" -PassThru -WorkingDirectory $gameFolder -RedirectStandardOutput "$data\Player.log" -RedirectStandardError "$data\Player-errors.log" -ArgumentList '-quicktest', '-NoFileLog', $arguments, "`"-savedatafolder=$data`""
    if (-not $game.WaitForExit($TimeoutSeconds * 1000)) { $game.Kill(); $game.WaitForExit(); Write-Warning 'Timed out.' }
    Write-Host "The game ran for $([int]$clock.Elapsed.TotalSeconds) seconds. Everything it wrote is in $data"
    if (Test-Path $resultFile) { Get-Content $resultFile -Raw -Encoding utf8 } else { "FAIL no result, see $data\Player.log" }
}

$mine = @()
try {
    if ($Bench) { foreach ($slot in @($linking) + $slots) { Wait-Lock $slot; $mine += $slot } } # Measures time, so nothing else may run.
    else {
        try { $free = [System.Threading.WaitHandle]::WaitAny($slots) } catch [System.Threading.AbandonedMutexException] { $free = $_.Exception.GetBaseException().MutexIndex }
        $mine += $slots[$free]
    }
    # Never next to the player's own game.
    while (Get-CimInstance Win32_Process -Filter "Name='RimWorld.exe'" | Where-Object CommandLine -NotMatch '-unwritten') { Start-Sleep 5 }
    $withAddOn = $modList + 'sy101.unwritten.customevents'
    $results = @(Play $(if ($addOn) { $withAddOn } else { $modList }) $(if ($Long) { '-unwrittenlong' } elseif ($Bench) { '-unwrittenbench' } elseif ($Live) { '-unwrittenlive' } elseif ($Custom) { '-unwrittentest -unwrittencustom' } elseif ($Mods) { '-unwrittentest -unwrittenmods' } else { '-unwrittentest' }))
    if ($Custom -and -not $Live -and $results[0] -like 'PASS*') {
        $results += Play $modList '-unwrittentest' 'unwritten-with' # The add-on is gone.
        $results += Play $withAddOn '-unwrittentest -unwrittencustom' 'unwritten-without' # And back again.
    }
}
finally { foreach ($slot in $mine) { $slot.ReleaseMutex() } }
}
finally {
    try { Remove-GameFolder } catch { Write-Warning "$gameFolder is still in use. The next test cleans it up." }
    $turn.ReleaseMutex()
}

$results
if ($results -notlike 'PASS*') { exit 1 }
