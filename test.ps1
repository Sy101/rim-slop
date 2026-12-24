# Tests the mod in the real game, in a small muted window with its own save folder.
# Your normal saves, settings and mod list are not used. Default: a fake AI with fixed answers.
# -Real: asks your own Claude Code for a few plans instead (uses a little of your plan).
param(
    [string]$RimWorldDir = 'C:\Program Files (x86)\Steam\steamapps\common\RimWorld',
    [int]$TimeoutSeconds = 420,
    [switch]$Real,
    [string]$Model = 'sonnet'
)
$ErrorActionPreference = 'Stop'

$link = Join-Path $RimWorldDir 'Mods\RimSlopB'
if (-not (Test-Path $link)) {
    New-Item -ItemType Directory -Force (Split-Path $link) | Out-Null
    New-Item -ItemType Junction -Path $link -Target (Join-Path $PSScriptRoot 'mod') | Out-Null
}

$data = Join-Path $env:TEMP 'rimslop-test-B'
New-Item -ItemType Directory -Force "$data\Config", "$data\fake" | Out-Null
Remove-Item "$data\Screenshots\*.png", "$data\fake\answers\*", "$data\fake\requests\*", "$data\Config\Mod_RimSlopB*", "$data\selftest.txt" -ErrorAction SilentlyContinue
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
# A mod list of our own. Harmony is not in it: the test brings a copy, so it works without a Steam subscription.
@'
<?xml version="1.0" encoding="utf-8"?>
<ModsConfigData>
  <activeMods>
    <li>ludeon.rimworld</li>
    <li>ludeon.rimworld.royalty</li>
    <li>ludeon.rimworld.ideology</li>
    <li>ludeon.rimworld.biotech</li>
    <li>ludeon.rimworld.odyssey</li>
    <li>sy101.rimslopb</li>
  </activeMods>
  <knownExpansions>
    <li>ludeon.rimworld.royalty</li>
    <li>ludeon.rimworld.ideology</li>
    <li>ludeon.rimworld.biotech</li>
    <li>ludeon.rimworld.odyssey</li>
  </knownExpansions>
</ModsConfigData>
'@ | Set-Content "$data\Config\ModsConfig.xml" -Encoding utf8

$harmony = "$data\harmony"
$workshop = Join-Path $RimWorldDir '..\..\workshop\content\294100\2009463077\1.7\Assemblies'
if (Test-Path "$workshop\0Harmony.dll") {
    New-Item -ItemType Directory -Force $harmony | Out-Null
    Copy-Item "$workshop\*.dll" $harmony -Force
}
$borrowed = '0Harmony.dll', 'HarmonyMod.dll', 'HarmonyMod.RuntimeIL.dll'

function Build($project, $configuration, $extra) {
    dotnet build "$PSScriptRoot\$project" -c $configuration -nologo -v quiet "-p:HarmonyDir=$harmony" $extra
    if ($LASTEXITCODE) { throw "$project $configuration build failed" }
}
Build 'src' 'Debug' "-p:RimWorldDir=$RimWorldDir"
if (-not $Real) { Build 'tests\FakeClaude' 'Release' "-p:OutputPath=$data\fake\" }

# If this script runs inside Claude Code, the game must not inherit that session.
Get-ChildItem env: | Where-Object Name -like 'CLAUDE*' | ForEach-Object { Remove-Item "env:$($_.Name)" }

# One game at a time: other test runs hold the same mutex.
$mutex = New-Object Threading.Mutex $false, 'Global\RimSlopTest'
try {
    try { while (-not $mutex.WaitOne(1000)) { } } catch [Threading.AbandonedMutexException] { }
    while (Get-Process RimWorld -ErrorAction SilentlyContinue) { Start-Sleep 5 } # the player's own game: wait, never close it
    $mode = if ($Real) { "-rimslopreal=$Model" } else { "-rimslopfake=$data\fake\claude.exe" }
    $borrowed | ForEach-Object { Copy-Item "$harmony\$_" "$PSScriptRoot\mod\Assemblies" }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $game = Start-Process "$RimWorldDir\RimWorld.exe" -PassThru -WorkingDirectory $RimWorldDir -ArgumentList `
        '-quicktest', "`"$mode`"", "`"-savedatafolder=$data`""
    if (-not $game.WaitForExit($TimeoutSeconds * 1000)) { $game.Kill(); Write-Warning 'Timed out.' }
    # The game always logs to the same place, so keep a copy before the next run overwrites it.
    Copy-Item "$env:USERPROFILE\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs\Player.log" "$data\Player.log" -ErrorAction SilentlyContinue
    "Game ran for $([int]$clock.Elapsed.TotalSeconds) s"
}
finally {
    $borrowed | ForEach-Object { Remove-Item "$PSScriptRoot\mod\Assemblies\$_" -ErrorAction SilentlyContinue }
    $mutex.ReleaseMutex()
    Build 'src' 'Release' "-p:RimWorldDir=$RimWorldDir"
}

$result = if (Test-Path "$data\selftest.txt") { Get-Content "$data\selftest.txt" -Raw } else { 'FAIL no result, see Player.log' }
$result
if ($result -notmatch '(?m)^PASS') { exit 1 }
