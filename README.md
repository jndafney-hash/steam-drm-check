# Steam DRM Check

A Windows program that lists your **Steam, Epic and Amazon** games and works
out which ones need their launcher to run (DRM) and which are DRM-free, so you
know which games you can back up and keep playing without the store.

It only reads files and never changes anything. It updates itself.

## Download and run

1. Download **[SteamDrmCheck.exe](https://github.com/jndafney-hash/steam-drm-check/releases/download/latest/SteamDrmCheck.exe)**
   (from the [latest release](https://github.com/jndafney-hash/steam-drm-check/releases/latest)).
   Nothing else to install.
2. Double-click it. The first time, Windows may say "Windows protected your PC"
   because the program isn't signed: click **More info → Run anyway**.
3. When it asks, paste your [Steam Web API key](https://steamcommunity.com/dev/apikey)
   to include Steam games you haven't installed, or press Enter to skip.

Results are shown in the window and saved to `drm_check.csv` on your Desktop
(opens in Excel), with the evidence for each verdict.

To include Steam games you haven't installed, your Steam profile's
**Game details** privacy setting must be **Public**.

## Updates

Each time it starts, the program checks this repository's latest release. If
there's a newer version it asks `Update now? [Y/n]`, downloads it, checks it
against its SHA-256 checksum, replaces itself and starts the new version.
If GitHub can't be reached it just carries on. `--no-update` skips the check.
If the program sits in a folder you can't write to (like Program Files), move
it to e.g. your Documents so it can update.

## What it checks

| Store | Which games | Where it looks |
|---|---|---|
| Steam | Installed + owned (with API key) | Steam's library folders and app manifests |
| Epic | Installed | The Epic launcher's install manifests |
| Amazon | Installed | Windows' list of installed programs, and Amazon Games library folders (`fuel.json`) |

Epic and Amazon don't offer a public way to list games you own but haven't
installed, so only installed ones are checked.

## How it decides

**From the game's files** (installed games):

| Found | Verdict |
|---|---|
| An `.exe` wrapped in Steam's DRM (a `.bind` section) | **Locked**: won't run without Steam |
| Steam: `steam_api.dll` / `steam_api64.dll` | **Probably needs Steam** (some still run without it) |
| Amazon: `FuelSDK*.dll` (Amazon's ownership check) | **Probably needs Amazon** |
| Epic: `EOSSDK-Win64-Shipping.dll` (Epic Online Services) | **Maybe needs Epic**: some games use it to check ownership, many only for online features |
| None of these | **Probably DRM-free** |

**From [PCGamingWiki](https://www.pcgamingwiki.com)** (any game): people
record whether each store's copy runs without its launcher. Its answer
(**DRM-free** / **Needs Steam/Epic/Amazon**) replaces the guess from the files,
except for **Locked**. Steam games are found by app ID, Epic and Amazon games
by title.

**From the Steam store**: third-party DRM it lists (e.g. Denuvo) means the game
**Needs Steam**. Required publisher accounts (e.g. Rockstar) are shown but
don't change the verdict.

Games with no files to check and no wiki entry are **Unknown**.
The only sure test is closing the launcher and starting the game's `.exe` yourself.

## Options

Run it from a command prompt to use these:

| Option | What it does |
|---|---|
| `--api-key <key>` | Steam Web API key (or set `STEAM_API_KEY`) |
| `--steam-id <id>` | SteamID64 to check (default: the last account logged in) |
| `--steam-path <folder>` | Steam folder, if it isn't found automatically |
| `--epic-manifests <folder>` | Epic launcher's Manifests folder, if not the default |
| `--amazon-library <folder>` | An Amazon Games library folder (repeatable) |
| `--stores steam,epic,amazon` | Only check these stores |
| `--installed-only` | Skip Steam games that aren't installed |
| `--offline` | No internet: file checks on installed games only |
| `--out <file.csv>` | Where to save the list |
| `--no-update` | Don't check for a newer version |
| `--no-pause` | Don't wait for Enter at the end |

## Privacy and network

- Your API key is only sent to `api.steampowered.com`. It's never printed or saved.
- It connects to `api.steampowered.com`, `store.steampowered.com`,
  `www.pcgamingwiki.com` and `github.com` (updates), slowly, to stay within their limits.
- Online answers are cached for 30 days in
  `%LOCALAPPDATA%\SteamDrmCheck\cache.json`, so later runs are fast.
  Delete it to look everything up again.

## Building

```
dotnet test
dotnet publish src/SteamDrmCheck -c Release -r win-x64 -o publish
```

Pushing to `main` builds and publishes the release automatically
(`.github/workflows/release.yml`).

## Status

Unit-tested, and run against simulated Steam, Epic and Amazon libraries.
Not yet confirmed on a real Windows PC, and the PCGamingWiki lookups and
Amazon/Epic detection details (store names on the wiki, `FuelSDK`, registry
entries) haven't been checked against real data yet. Please report problems.
