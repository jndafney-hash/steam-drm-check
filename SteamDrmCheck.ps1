<#
SteamDrmCheck is now a Windows program (SteamDrmCheck.exe), and checks Epic
and Amazon games too. This script only remains so older copies of the script
can update to it: it offers to download the exe next to itself and start it.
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

$ScriptVersion = 3
$release = 'https://github.com/jndafney-hash/steam-drm-check/releases/download/latest'

Write-Host 'Steam DRM Check is now a Windows program (SteamDrmCheck.exe) that also checks Epic and Amazon games.' -ForegroundColor Green
$answer = Read-Host 'Download it next to this script and start it? [Y/n]'
if ($answer -and $answer -notmatch '^(?i)y') {
    Write-Host "Download it yourself from https://github.com/jndafney-hash/steam-drm-check/releases/latest"
    exit 0
}
try {
    $dir = Split-Path -Parent $PSCommandPath
    if (-not $dir) { $dir = (Get-Location).Path }
    $exe = Join-Path $dir 'SteamDrmCheck.exe'
    $info = Invoke-RestMethod -Uri "$release/version.json" -TimeoutSec 20 -UseBasicParsing
    Invoke-WebRequest -Uri "$release/SteamDrmCheck.exe" -OutFile $exe -UseBasicParsing -TimeoutSec 300
    $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    if ($hash -ne $info.sha256) {
        Remove-Item -LiteralPath $exe -Force
        throw 'the download did not match its checksum'
    }
    Write-Host "Saved $exe. Starting it..." -ForegroundColor Green
    $exeArgs = @()
    if ($SteamPath) { $exeArgs += @('--steam-path', $SteamPath) }
    if ($SteamId) { $exeArgs += @('--steam-id', $SteamId) }
    if ($ApiKey) { $exeArgs += @('--api-key', $ApiKey) }
    if ($OutFile) { $exeArgs += @('--out', $OutFile) }
    if ($InstalledOnly) { $exeArgs += '--installed-only' }
    if ($Offline) { $exeArgs += '--offline' }
    & $exe @exeArgs
    exit $LASTEXITCODE
} catch {
    Write-Host "Couldn't download it ($($_.Exception.Message))." -ForegroundColor Yellow
    Write-Host "Download it from https://github.com/jndafney-hash/steam-drm-check/releases/latest"
    exit 1
}
