# Draws mod\About\Preview.png and ModIcon.png, with the Edge that comes with Windows.
# The title is the mod's name in About.xml, up to a colon. ./design/render.ps1 -Title "Another name" tries a different one.
param([string]$Title = ([xml](Get-Content "$PSScriptRoot\..\mod\About\About.xml" -Raw -Encoding utf8)).ModMetaData.name.Split(':')[0])
$ErrorActionPreference = 'Stop'
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
$about = (Resolve-Path "$PSScriptRoot\..\mod\About").Path
foreach ($picture in @(@('preview.html', 'Preview.png', '640,360'), @('icon.svg', 'ModIcon.png', '64,64'))) {
    $png = "$about\$($picture[1])"
    Remove-Item $png -ErrorAction SilentlyContinue
    $url = ([Uri]"$PSScriptRoot\$($picture[0])").AbsoluteUri + '#' + [Uri]::EscapeDataString($Title)
    Start-Process $edge -Wait -ArgumentList '--headless=new', '--disable-gpu', '--hide-scrollbars', '--allow-file-access-from-files', '--default-background-color=00000000', "--window-size=$($picture[2])", '--virtual-time-budget=3000', "`"--screenshot=$png`"", "`"$url`""
    if (-not (Test-Path $png)) { throw "Edge did not draw $($picture[1])" }
    if ((Get-Item $png).Length -ge 1MB) { throw "$($picture[1]) is too large for the Workshop" }
}
