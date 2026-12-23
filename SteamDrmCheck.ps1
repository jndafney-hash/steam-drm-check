<#
SteamDrmCheck.ps1 - lists your Steam games (installed and not installed) and
works out which ones need Steam to run (DRM) and which are DRM-free.

Read-only: it reads Steam's library files and the games' .exe headers and
changes nothing. Online it asks:
  - api.steampowered.com    your owned-games list (needs your Steam Web API key)
  - store.steampowered.com  third-party DRM notices (Denuvo, publisher accounts)
  - www.pcgamingwiki.com    whether the Steam version is DRM-free (community tested)
Your API key is only sent to api.steampowered.com and is never printed or saved.
Answers are cached next to this script (steam_drm_cache.json, 30 days) so
running it again is fast.

Run (in PowerShell, from the folder you saved this in):
    powershell -ExecutionPolicy Bypass -File .\SteamDrmCheck.ps1
It asks for your API key (get one at https://steamcommunity.com/dev/apikey).
You can also pass -ApiKey <key> or set the STEAM_API_KEY environment variable.
Without a key it checks installed games only.

Options:
    -SteamPath 'D:\Steam'   if Steam isn't found automatically
    -SteamId 7656119...     if the wrong account is picked (default: last logged in)
    -InstalledOnly          skip games that aren't installed
    -Offline                no internet lookups (installed games, file checks only)
    -OutFile <path.csv>     where to save the list (default: Desktop)
    -NoUpdate               don't check GitHub for a newer version of this script

Updates: each run checks GitHub for a newer version of this script and offers
to install it (it replaces this file and starts again). Skipped with -Offline
or -NoUpdate.

Verdicts:
  Installed games (from the files, plus PCGamingWiki when it knows):
    Locked                an .exe is wrapped in Steam's DRM. Won't run without Steam.
    Probably needs Steam  uses steam_api(64).dll. Some of these still run without Steam.
    Probably DRM-free     neither found.
  Any game, from PCGamingWiki:
    DRM-free              the wiki says the Steam version runs without Steam.
    Needs Steam           the wiki lists Steam (or other) DRM for the Steam version.
  Unknown                 nothing to go on (not installed and not on the wiki).
"StoreDRM" adds third-party DRM the Steam store lists (e.g. Denuvo), which
needs online activation even if Steam itself isn't needed.
The only sure test is running an installed game with Steam fully closed.
#>
param(
    [string]$SteamPath,
    [string]$SteamId,
    [string]$ApiKey,
    [string]$OutFile,
    [switch]$InstalledOnly,
    [switch]$Offline,
    [switch]$NoUpdate
)

$ErrorActionPreference = 'Continue'
# Bump on every change pushed to GitHub, or nobody gets the update.
$ScriptVersion = 2
$UpdateUrl = 'https://raw.githubusercontent.com/jndafney-hash/steam-drm-check/main/SteamDrmCheck.ps1'
$userAgent = "SteamDrmCheck/$ScriptVersion (personal library check)"

# ---------- self-update ----------
# Downloads the latest script from GitHub. If its $ScriptVersion is higher and
# it parses as valid PowerShell, asks, replaces this file and runs it again
# with the same options. Any failure just carries on with this version.
function Update-Self {
    if (-not $PSCommandPath) { return }
    $tmp = "$PSCommandPath.download"
    try {
        Invoke-WebRequest -Uri "$UpdateUrl`?t=$([DateTime]::UtcNow.Ticks)" -OutFile $tmp -UseBasicParsing -TimeoutSec 10 -UserAgent $userAgent -ErrorAction Stop
        $text = [System.IO.File]::ReadAllText($tmp)
        $m = [regex]::Match($text, '(?m)^\$ScriptVersion\s*=\s*(\d+)')
        if (-not $m.Success) { throw 'no version number in the downloaded script' }
        $latest = [int]$m.Groups[1].Value
        if ($latest -le $ScriptVersion) {
            Write-Host "Version $ScriptVersion (up to date)"
            return
        }
        $errors = $null
        $null = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$null, [ref]$errors)
        if ($errors -and $errors.Count -gt 0) { throw "version $latest on GitHub has errors, not installing it" }

        $answer = Read-Host "Version $latest is available (you have $ScriptVersion). Update now? [Y/n]"
        if ($answer -and $answer -notmatch '^(?i)y') { Write-Host 'Skipping the update.'; return }

        Copy-Item -LiteralPath $PSCommandPath -Destination "$PSCommandPath.old" -Force
        Move-Item -LiteralPath $tmp -Destination $PSCommandPath -Force
        Write-Host "Updated to version $latest. Starting it..." -ForegroundColor Green
        return $true
    } catch {
        Write-Host "Couldn't check for updates ($($_.Exception.Message)). Carrying on with version $ScriptVersion." -ForegroundColor Yellow
    } finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
    }
}

if (-not $NoUpdate -and -not $Offline) {
    if (Update-Self) {
        $PSBoundParameters['NoUpdate'] = $true
        & $PSCommandPath @PSBoundParameters
        exit $LASTEXITCODE
    }
}

# ---------- find Steam ----------
function Find-SteamPath {
    foreach ($key in @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam')) {
        try {
            $props = Get-ItemProperty -Path $key -ErrorAction Stop
            foreach ($name in @('SteamPath', 'InstallPath')) {
                $p = $props.$name
                if ($p -and (Test-Path -LiteralPath $p)) { return ($p -replace '/', '\') }
            }
        } catch { }
    }
    $default = 'C:\Program Files (x86)\Steam'
    if (Test-Path -LiteralPath $default) { return $default }
    return $null
}

if (-not $SteamPath) { $SteamPath = Find-SteamPath }
if (-not $SteamPath -or -not (Test-Path -LiteralPath $SteamPath)) {
    Write-Host "Couldn't find Steam. Run again with -SteamPath 'D:\Path\To\Steam'." -ForegroundColor Red
    exit 1
}
Write-Host "Steam: $SteamPath"

# ---------- library folders ----------
$libraries = New-Object System.Collections.Generic.List[string]
$libraries.Add($SteamPath)
$vdf = Join-Path $SteamPath 'steamapps\libraryfolders.vdf'
if (Test-Path -LiteralPath $vdf) {
    $text = Get-Content -LiteralPath $vdf -Raw
    # new format: "path" "D:\\SteamLibrary"; old format: "1" "D:\\SteamLibrary"
    $found = [regex]::Matches($text, '(?m)^\s*"(?:path|\d+)"\s+"([^"]*[\\/][^"]*)"')
    foreach ($m in $found) {
        $p = $m.Groups[1].Value -replace '\\\\', '\'
        if ((Test-Path -LiteralPath $p) -and -not ($libraries -contains $p)) { $libraries.Add($p) }
    }
}
Write-Host ("Libraries: " + ($libraries -join ', '))

# ---------- helpers ----------
function Get-AcfValue([string]$text, [string]$key) {
    $m = [regex]::Match($text, '"' + $key + '"\s+"((?:[^"\\]|\\.)*)"', 'IgnoreCase')
    if ($m.Success) { return ($m.Groups[1].Value -replace '\\(.)', '$1') }
    return $null
}

# Returns the PE section names of an .exe, or $null if it isn't a PE file.
function Get-PeSections([string]$path) {
    $fs = $null
    try {
        $fs = [System.IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
        $br = New-Object System.IO.BinaryReader($fs)
        if ($fs.Length -lt 64) { return $null }
        if ($br.ReadUInt16() -ne 0x5A4D) { return $null }          # "MZ"
        $fs.Position = 0x3C
        $peOffset = $br.ReadInt32()
        if ($peOffset -le 0 -or $peOffset -gt $fs.Length - 24) { return $null }
        $fs.Position = $peOffset
        if ($br.ReadUInt32() -ne 0x00004550) { return $null }      # "PE\0\0"
        $null = $br.ReadUInt16()                                   # Machine
        $count = $br.ReadUInt16()
        $fs.Position = $peOffset + 20
        $optSize = $br.ReadUInt16()
        $fs.Position = $peOffset + 24 + $optSize
        $names = @()
        for ($i = 0; $i -lt $count -and $i -lt 96; $i++) {
            $raw = $br.ReadBytes(40)
            if ($raw.Length -lt 40) { break }
            $names += ([System.Text.Encoding]::ASCII.GetString($raw, 0, 8)).TrimEnd([char]0)
        }
        return $names
    } catch {
        return $null
    } finally {
        if ($fs) { $fs.Dispose() }
    }
}

function Remove-Html([string]$s) {
    if (-not $s) { return '' }
    return (($s -replace '<[^>]+>', ' ') -replace '\s+', ' ').Trim()
}

# Installers, redistributables, crash reporters, anti-cheat: not the game.
$skipExe = '(?i)(_CommonRedist|[\\/]redist|redistributable|directx|vcredist|vc_redist|dxsetup|dotnet|physx|unins\d*\.exe|crash|EasyAntiCheat|BEService|BattlEye|setup|installer|prereq|UE4PrereqSetup)'
# Steam tools that show up as "apps" but aren't games.
$skipApp = '(?i)^(Steamworks Common Redistributables|Proton|Steam Linux Runtime|Steam Audio|SteamVR|Steam Controller Configs)'

# ---------- cache ----------
$scriptDir = $PSScriptRoot
if (-not $scriptDir) { $scriptDir = (Get-Location).Path }
$cacheFile = Join-Path $scriptDir 'steam_drm_cache.json'
$cache = @{}
$cacheDays = 30
if (Test-Path -LiteralPath $cacheFile) {
    try {
        $loaded = Get-Content -LiteralPath $cacheFile -Raw | ConvertFrom-Json
        foreach ($p in $loaded.PSObject.Properties) { $cache[$p.Name] = $p.Value }
    } catch { Write-Host "Cache unreadable, starting fresh." -ForegroundColor Yellow }
}
function Get-Cached([string]$key) {
    $e = $cache[$key]
    if ($e -and $e.time) {
        try {
            if (((Get-Date) - [datetime]::Parse($e.time)).TotalDays -lt $cacheDays) { return $e }
        } catch { }
    }
    return $null
}
function Set-Cached([string]$key, $value) {
    $cache[$key] = [pscustomobject]@{ value = $value; time = (Get-Date).ToString('o') }
}
function Save-Cache {
    try { $cache | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $cacheFile -Encoding UTF8 } catch { }
}

# ---------- online lookups ----------
$script:wikiFailures = 0
$script:storeFailures = 0

# Steam store: third-party DRM and required publisher accounts.
function Get-StoreDrm([string]$appId) {
    $c = Get-Cached "store:$appId"
    if ($c) { return $c.value }
    if ($script:storeFailures -ge 5) { return '(store lookup skipped)' }
    try {
        $resp = Invoke-RestMethod -Uri "https://store.steampowered.com/api/appdetails?appids=$appId" -TimeoutSec 15 -UserAgent $userAgent
        $data = $resp.$appId.data
        $notes = @()
        if ($data.drm_notice) { $notes += Remove-Html $data.drm_notice }
        if ($data.ext_user_account_notice) { $notes += 'Account: ' + (Remove-Html $data.ext_user_account_notice) }
        $value = $notes -join ' | '
        Set-Cached "store:$appId" $value
        $script:storeFailures = 0
        Start-Sleep -Milliseconds 1600   # Steam store allows ~200 requests / 5 min
        return $value
    } catch {
        $script:storeFailures++
        if ($script:storeFailures -eq 5) { Write-Host "Steam store keeps failing; skipping the rest of the store lookups." -ForegroundColor Yellow }
        Start-Sleep -Seconds 5
        return '(store lookup failed)'
    }
}

# PCGamingWiki: finds the game's page by Steam app ID, then reads the DRM
# column of its Steam row in the Availability table:
#   {{Availability/row| Steam | <appid> | <DRM> | <notes> | ... }}
# Returns @{ drm = 'DRM-free' | 'Steam' | ...; note = ...; page = ... } or $null.
function Get-WikiDrm([string]$appId) {
    $c = Get-Cached "wiki:$appId"
    if ($c) { return $c.value }
    if ($script:wikiFailures -ge 3) { return $null }
    $api = 'https://www.pcgamingwiki.com/w/api.php'
    try {
        $where = [uri]::EscapeDataString("Infobox_game.Steam_AppID HOLDS `"$appId`"")
        $q = Invoke-RestMethod -Uri "$api`?action=cargoquery&tables=Infobox_game&fields=Infobox_game._pageName=Page&where=$where&format=json" -TimeoutSec 20 -UserAgent $userAgent
        Start-Sleep -Milliseconds 700
        $value = [pscustomobject]@{ drm = ''; note = ''; page = '' }
        if ($q.cargoquery -and $q.cargoquery.Count -gt 0) {
            $page = $q.cargoquery[0].title.Page
            $value.page = $page
            $w = Invoke-RestMethod -Uri "$api`?action=parse&prop=wikitext&format=json&page=$([uri]::EscapeDataString($page))" -TimeoutSec 20 -UserAgent $userAgent
            Start-Sleep -Milliseconds 700
            $wikitext = $w.parse.wikitext.'*'
            $m = [regex]::Match($wikitext, '(?im)\{\{\s*Availability/row\s*\|\s*Steam\s*\|([^|}]*)\|([^|}]*)\|?([^|}]*)')
            if ($m.Success) {
                $value.drm = $m.Groups[2].Value.Trim()
                $value.note = (Remove-Html $m.Groups[3].Value) -replace '\{\{[^}]*\}\}', ''
            }
        }
        Set-Cached "wiki:$appId" $value
        $script:wikiFailures = 0
        return $value
    } catch {
        $script:wikiFailures++
        if ($script:wikiFailures -eq 3) {
            Write-Host "PCGamingWiki keeps failing (blocked or down); skipping the rest of the wiki lookups." -ForegroundColor Yellow
        }
        return $null
    }
}

# ---------- owned games (Steam Web API) ----------
$owned = @{}   # appid -> name
if (-not $InstalledOnly -and -not $Offline) {
    if (-not $SteamId) {
        $users = Join-Path $SteamPath 'config\loginusers.vdf'
        if (Test-Path -LiteralPath $users) {
            $ut = Get-Content -LiteralPath $users -Raw
            $blocks = [regex]::Matches($ut, '"(7656\d{13})"\s*\{([^}]*)\}')
            foreach ($b in $blocks) {
                if (-not $SteamId) { $SteamId = $b.Groups[1].Value }
                if ($b.Groups[2].Value -match '"MostRecent"\s+"1"') { $SteamId = $b.Groups[1].Value; break }
            }
        }
    }
    if (-not $ApiKey) { $ApiKey = $env:STEAM_API_KEY }
    if (-not $ApiKey -and $SteamId) {
        Write-Host "To include games you haven't installed, paste your Steam Web API key"
        Write-Host "(from https://steamcommunity.com/dev/apikey), or press Enter to skip:"
        $secure = Read-Host -AsSecureString
        $ApiKey = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto(
            [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
    }
    if (-not $SteamId) {
        Write-Host "Couldn't find your SteamID (pass -SteamId). Checking installed games only." -ForegroundColor Yellow
    } elseif (-not $ApiKey) {
        Write-Host "No API key. Checking installed games only." -ForegroundColor Yellow
    } else {
        try {
            $url = "https://api.steampowered.com/IPlayerService/GetOwnedGames/v1/?key=$ApiKey&steamid=$SteamId&include_appinfo=1&include_played_free_games=1&format=json"
            $resp = Invoke-RestMethod -Uri $url -TimeoutSec 30 -UserAgent $userAgent
            foreach ($g in $resp.response.games) { $owned["$($g.appid)"] = $g.name }
            if ($owned.Count -eq 0) {
                Write-Host "Steam returned no games. Is 'Game details' set to Public in your profile's privacy settings?" -ForegroundColor Yellow
            } else {
                Write-Host "Account $SteamId owns $($owned.Count) games."
            }
        } catch {
            $msg = $_.Exception.Message -replace [regex]::Escape($ApiKey), '<key>'
            Write-Host "Couldn't get your owned games ($msg). Checking installed games only." -ForegroundColor Yellow
        }
    }
    $ApiKey = $null
}

# ---------- installed games ----------
$installed = @{}   # appid -> @{ name; folder }
foreach ($lib in $libraries) {
    Get-ChildItem -LiteralPath (Join-Path $lib 'steamapps') -Filter 'appmanifest_*.acf' -File -ErrorAction SilentlyContinue | ForEach-Object {
        $acf = Get-Content -LiteralPath $_.FullName -Raw
        $appId = Get-AcfValue $acf 'appid'
        if (-not $appId) { return }
        $dir = Get-AcfValue $acf 'installdir'
        $folder = ''
        if ($dir) { $folder = Join-Path $lib ('steamapps\common\' + $dir) }
        $installed[$appId] = [pscustomobject]@{ Name = (Get-AcfValue $acf 'name'); Folder = $folder }
    }
}

$allIds = @($installed.Keys) + @($owned.Keys) | Sort-Object -Unique
$total = $allIds.Count
Write-Host "Checking $total games ($($installed.Count) installed)..."
if (-not $Offline) { Write-Host "First run looks each game up online (a few seconds per game); later runs use the cache." }

# ---------- check each game ----------
$results = New-Object System.Collections.Generic.List[object]
$n = 0
foreach ($appId in $allIds) {
    $n++
    $inst = $installed[$appId]
    $name = $null
    if ($inst) { $name = $inst.Name }
    if (-not $name) { $name = $owned[$appId] }
    if (-not $name) { $name = "App $appId" }
    if ($name -match $skipApp -or $appId -eq '228980') { continue }
    Write-Progress -Activity 'Checking games' -Status "$n / $total  $name" -PercentComplete ([int](100 * $n / [math]::Max($total, 1)))

    $verdict = 'Unknown'
    $evidence = ''
    $folder = ''
    $isInstalled = $false

    # 1. Files on disk
    if ($inst) {
        $folder = $inst.Folder
        if (-not $folder -or -not (Test-Path -LiteralPath $folder)) {
            $evidence = 'game folder not found (not fully installed?)'
        } else {
            $isInstalled = $true
            $exes = @(Get-ChildItem -LiteralPath $folder -Filter '*.exe' -File -Recurse -Depth 4 -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName.Substring($folder.Length) -notmatch $skipExe })
            $bound = @()
            foreach ($exe in $exes) {
                $sections = Get-PeSections $exe.FullName
                if ($sections -and ($sections -contains '.bind')) { $bound += $exe.FullName.Substring($folder.Length + 1) }
            }
            $apiDlls = @(Get-ChildItem -LiteralPath $folder -Include 'steam_api.dll', 'steam_api64.dll' -File -Recurse -Depth 4 -ErrorAction SilentlyContinue)
            if ($bound.Count -gt 0) {
                $verdict = 'Locked'
                $evidence = 'Steam DRM wrapper in: ' + ($bound -join '; ')
            } elseif ($apiDlls.Count -gt 0) {
                $verdict = 'Probably needs Steam'
                $evidence = 'uses ' + (($apiDlls | ForEach-Object { $_.Name } | Sort-Object -Unique) -join ', ')
            } elseif ($exes.Count -gt 0) {
                $verdict = 'Probably DRM-free'
                $evidence = 'no Steam DRM or steam_api found'
            } else {
                $evidence = 'no game .exe found'
            }
        }
    } else {
        $evidence = 'not installed'
    }

    # 2. Online: PCGamingWiki + Steam store
    $wikiDrm = ''
    $storeDrm = ''
    if (-not $Offline) {
        $wiki = Get-WikiDrm $appId
        if ($wiki -and $wiki.drm) {
            $wikiDrm = $wiki.drm
            if ($wiki.note) { $wikiDrm += " ($($wiki.note))" }
            if ($verdict -ne 'Locked') {
                # The wiki is tested by people; trust it over the file guess.
                if ($wiki.drm -match '(?i)drm[- ]?free') { $verdict = 'DRM-free' }
                elseif ($wiki.drm -notmatch '(?i)^\s*(unknown|\?)?\s*$') { $verdict = 'Needs Steam' }
            }
        } elseif ($wiki -and $wiki.page) {
            $wikiDrm = '(on wiki, no Steam DRM info)'
        }
        $storeDrm = Get-StoreDrm $appId
        if ($n % 20 -eq 0) { Save-Cache }
    }

    $results.Add([pscustomobject]@{
        Game      = $name
        AppId     = $appId
        Installed = $(if ($isInstalled) { 'Yes' } else { 'No' })
        Verdict   = $verdict
        WikiDRM   = $wikiDrm
        StoreDRM  = $storeDrm
        Evidence  = $evidence
        Folder    = $folder
    })
}
Write-Progress -Activity 'Checking games' -Completed
if (-not $Offline) { Save-Cache }

# ---------- output ----------
$order = @{ 'DRM-free' = 0; 'Probably DRM-free' = 1; 'Probably needs Steam' = 2; 'Needs Steam' = 3; 'Locked' = 4; 'Unknown' = 5 }
$sorted = $results | Sort-Object @{ Expression = { $order[$_.Verdict] } }, Game

$columns = @('Verdict', 'Installed', 'Game', 'AppId')
if (-not $Offline) { $columns += @('WikiDRM', 'StoreDRM') }
$sorted | Format-Table -Property $columns -AutoSize | Out-String -Width 240 | Write-Host

$results | Group-Object Verdict | Sort-Object { $order[$_.Name] } | ForEach-Object {
    Write-Host ("{0,-22} {1}" -f $_.Name, $_.Count)
}

if (-not $OutFile) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    if (-not $desktop -or -not (Test-Path -LiteralPath $desktop)) { $desktop = (Get-Location).Path }
    $OutFile = Join-Path $desktop 'steam_drm_check.csv'
}
$sorted | Export-Csv -LiteralPath $OutFile -NoTypeInformation -Encoding UTF8
Write-Host "`nSaved full list (with evidence and folders) to: $OutFile"
Write-Host "Reminder: 'Probably' verdicts are guesses from the files. Quit Steam and run the .exe to be sure."
