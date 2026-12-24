# Release step: give unreleased entries of changelog.json this build's number and
# date, rewrite CHANGELOG.md from it, and write this build's notes to notes.md.
# Also fills in "build" for new test cases in .calm/testrun.json (Calm Tasks).
# Usage: pwsh .github/scripts/changelog.ps1 -Build 11 [-Date 2026-12-24]
param([Parameter(Mandatory)][int]$Build, [string]$Date = (Get-Date).ToUniversalTime().ToString("yyyy-MM-dd"))
$ErrorActionPreference = "Stop"

$log = Get-Content changelog.json -Raw | ConvertFrom-Json
foreach ($r in $log.releases) {
  if ($null -eq $r.build) { $r.build = $Build; $r.date = $Date }
}
$log.releases = @($log.releases | Sort-Object -Property build -Descending)
$log.latest = [int]($log.releases | Measure-Object -Property build -Maximum).Maximum
$log | ConvertTo-Json -Depth 6 | Set-Content changelog.json -Encoding utf8NoBOM

function Section($r) {
  $lines = @("## Build $($r.build): $($r.title)", "", "_$($r.date)_", "")
  foreach ($c in $r.changes) { $lines += "- $c" }
  $lines += ""
  return $lines
}

$md = @("# Steam DRM Check: what's new", "",
  "Newest first. The same list for apps: [changelog.json](https://raw.githubusercontent.com/jndafney-hash/steam-drm-check/main/changelog.json).", "")
foreach ($r in $log.releases) { $md += Section $r }
$md -join "`n" | Set-Content CHANGELOG.md -Encoding utf8NoBOM

$these = @($log.releases | Where-Object { $_.build -eq $Build })
$notes = @("Download **SteamDrmCheck.exe** and run it; after that it updates itself.", "")
if ($these.Count -eq 0) { $notes += "No changes to the app in build $Build." }
else { foreach ($r in $these) { $notes += Section $r } }
$notes += "All changes: [CHANGELOG.md](https://github.com/jndafney-hash/steam-drm-check/blob/main/CHANGELOG.md)"
$notes -join "`n" | Set-Content notes.md -Encoding utf8NoBOM

if (Test-Path .calm/testrun.json) {
  $run = Get-Content .calm/testrun.json -Raw | ConvertFrom-Json
  foreach ($c in $run.cases) { if ($null -eq $c.build) { $c.build = $Build } }
  $run | ConvertTo-Json -Depth 6 | Set-Content .calm/testrun.json -Encoding utf8NoBOM
}
