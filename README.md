<p align="center"><img src="logo.png" width="160" alt="Steam DRM Check logo: an open padlock with a D-pad"></p>

# Steam DRM Check

A Windows program that lists your **Steam, Epic, GOG and Amazon** games and works
out which ones need their launcher to run (DRM) and which are DRM-free, so you
know which games you can back up and keep playing without the store.

It only reads files and never changes anything. It updates itself.

What's new in each version: [CHANGELOG.md](CHANGELOG.md)
(for apps: [changelog.json](https://raw.githubusercontent.com/jndafney-hash/steam-drm-check/main/changelog.json)).

## Download and run

1. Download **[SteamDrmCheck.exe](https://github.com/jndafney-hash/steam-drm-check/releases/download/latest/SteamDrmCheck.exe)**
   (from the [latest release](https://github.com/jndafney-hash/steam-drm-check/releases/latest)).
   Nothing else to install.
2. Start it (double-click, or add it to Winhanced / your launcher). The first
   time, Windows may say "Windows protected your PC" because the program isn't
   signed: choose **More info → Run anyway**.
3. Choose **Check my games**, then **Steam**, **Epic**, **GOG**, **Amazon** or **All of
   them at once**. To include Steam games you haven't installed, choose
   **Connect to Steam** first (see below).

Each store is its own check, and several can run at the same time:
- **B** goes back to the home screen and the check **keeps running**; the home
  screen shows every running check. Select one to watch it again.
- **Pause / Resume**: Y, or the Pause tile. Nothing is lost.
- Checks are **saved as they go**. Quit the app (or the PC sleeps) and the
  check carries on from where it was the next time you open it.
- **Cancel** is only in the check's side menu (the controller's Menu ☰
  button, or the Menu tile), and asks first.

It opens full screen and works with a **controller, touch or mouse/keyboard**,
including in Windows' full-screen Xbox experience:

| Controller | Touch / mouse | Keyboard | Does |
|---|---|---|---|
| D-pad / left stick | | Arrow keys | Move between tiles |
| A | Tap / click | Enter | Select |
| B | | Esc | Back (on a check or results: home; the check keeps running) |
| Y | Pause tile | | On a check: pause / resume |
| Menu ☰ | Menu tile | F10 / Menu key | On a check: side menu (pause, home, cancel) |
| LB / RB | Tap a filter | Page Up / Down | Switch results filter |
| X / Y | Delete / Paste tiles | Backspace | Keypad: delete / paste |
| Y | Check again | | Results: check again |

While it checks, it plays the game trailers **TrailerSaver** has already saved
on this PC behind the progress bar (muted): a Steam check shows Steam trailers,
an Epic check Epic trailers, and so on (the game being checked gets its own
trailer when TrailerSaver saved one). It only reads
TrailerSaver's `offline_trailers` folder: nothing is downloaded, and games on
TrailerSaver's "Don't play" list are skipped. Turn it off in Settings →
**Trailers while checking**.

Results are listed on screen (tap or press A on a game for the details) and
also saved to `drm_check.csv` on your Desktop.

## Connecting to Steam

Only needed for Steam games you own but haven't installed. Pick one:

| | How | Security |
|---|---|---|
| **1. QR code** (easiest) | Scan the code on screen with the Steam app (Steam Guard shield → Scan a QR code). No typing. | Signs this program in to your Steam account. It only reads your games list, but a stolen copy of the sign-in could be used to get into your account. Lasts several months. |
| **2. API key** | Enter a [Steam Web API key](https://steamcommunity.com/dev/apikey) (any domain name works, e.g. `localhost`) on the on-screen keypad, or use Paste | Can only read Steam data; can't sign in to your account or buy anything. |

Either way it asks whether to **remember** it on this PC. If you say yes, it's
saved in `%LOCALAPPDATA%\SteamDrmCheck\login.bin`, encrypted with Windows'
own protection so only your Windows account on this PC can read it, and you
won't be asked again. It's never shown or sent anywhere but Steam.

- **Remove it:** Settings → **Forget saved Steam login** (or `SteamDrmCheck.exe --forget`). A QR sign-in also appears
  among the authorized devices in your Steam account settings; removing it
  there ends it too. An API key can be revoked on the API key page.
- If a saved login stops working (expired or revoked), it's deleted and you're
  asked again.
- Your Steam profile's **Game details** privacy setting must be **Public** for
  the API key option.

QR sign-in uses the same sign-in as the Steam website. Valve doesn't officially
offer it to other programs, so it could stop working; the API key is the backup.

## Updates

Each time it starts, the program checks this repository's latest release. If
there's a newer version, an **Update to version N** tile appears at the top of
the home screen: it downloads the new version, checks it against its SHA-256
checksum, replaces itself and restarts. Settings → **Check for updates** checks
on demand. If GitHub can't be reached it just carries on.
If the program sits in a folder you can't write to (like Program Files), move
it to e.g. your Documents so it can update.

## What it checks

| Store | Which games | Where it looks |
|---|---|---|
| Steam | Installed + owned (with API key) | Steam's library folders and app manifests |
| Epic | Installed | The Epic launcher's install manifests |
| GOG | Installed | GOG's registry entries (Galaxy and offline installers) and `goggame-*.info` files in GOG game folders |
| Amazon | Installed | Windows' list of installed programs, and Amazon Games library folders (`fuel.json`) |

Epic, GOG and Amazon don't offer a public way to list games you own but haven't
installed, so only installed ones are checked.

## How it decides

**From the game's files** (installed games):

| Found | Verdict |
|---|---|
| An `.exe` wrapped in Steam's DRM (a `.bind` section) | **Locked**: won't run without Steam |
| Steam: `steam_api.dll` / `steam_api64.dll` | **Probably needs platform** (some still run without it) |
| Amazon: `FuelSDK*.dll` (Amazon's ownership check) | **Probably needs platform** |
| Epic: `EOSSDK-Win64-Shipping.dll` (Epic Online Services) | **Maybe needs platform**: some games use it to check ownership, many only for online features |
| GOG: `Galaxy.dll` / `Galaxy64.dll` (GOG Galaxy SDK) | **Maybe needs platform**: almost always only achievements or online play |
| None of these | **Probably DRM-free** |

**From [PCGamingWiki](https://www.pcgamingwiki.com)** (any game): people
record whether each store's copy runs without its launcher. Its answer
(**DRM-free** / **Needs platform**) replaces the guess from the files,
except for **Locked**. Steam games are found by app ID, Epic, GOG and Amazon games
by title.

**From the Steam store**: third-party DRM it lists (e.g. Denuvo) means the game
**Needs platform**. Required publisher accounts (e.g. Rockstar) are shown but
don't change the verdict.

Games with no files to check and no wiki entry are **Unknown**.
The only sure test is closing the launcher and starting the game's `.exe` yourself.

## Verdicts and platform tags

Every game gets one verdict (DRM-free, Probably DRM-free, Maybe needs platform,
Probably needs platform, Needs platform, Locked, Unknown) and a coloured tag for
where it comes from: **Steam** blue, **Epic** red, **GOG** purple, **Amazon**
orange. On the results screen, X (or the Platform tile) shows one platform only.

## Playable backups

**Back up games** (home or results screen) lists the installed games that can
run without their platform (DRM-free, Probably DRM-free, Maybe needs platform):
- Pick games with A, or **Pick all shown** (Y); LB/RB show one platform only.
- **Where** (X): a USB or second drive, a cloud folder (OneDrive, Google Drive,
  Dropbox, iCloud), or any folder by mouse/touch. Remembered for next time.
- **Back up** (Menu ☰ or the tile). B goes home and copying keeps going.

Each platform gets its own folder on the drive:

```
E:\Steam Game Backups\Terraria\
E:\GOG Game Backups\The Witcher\
E:\Epic Game Backups\...
```

Every game folder gets an `About this backup.txt` (which .exe to start, the
check result). Steam backups also keep the game's `.acf` file in
`_Steam restore` so Steam can take the game back without downloading it.
Backing up again only copies files that changed; an interrupted backup picks up
where it stopped. Test each backup once: close the platform and start the game
from the backup folder.

## Settings

Steam / Epic / GOG / Amazon on or off, **Installed games only**, **Offline** (file
checks only, no internet), **Trailers while checking**, **Forget saved Steam login**, **Check for updates**.
Kept in `%LOCALAPPDATA%\SteamDrmCheck\settings.json`.

## Text mode (command prompt)

Run it with any option to get text output in a console window instead:

| Option | What it does |
|---|---|
| `--login qr` / `--login key` | Skip the menu and connect this way |
| `--api-key <key>` | Steam Web API key (or set `STEAM_API_KEY`); not saved |
| `--forget` | Remove the saved Steam login and exit |
| `--steam-id <id>` | SteamID64 to check (default: the last account logged in) |
| `--steam-path <folder>` | Steam folder, if it isn't found automatically |
| `--epic-manifests <folder>` | Epic launcher's Manifests folder, if not the default |
| `--gog-library <folder>` | A folder of GOG games (repeatable) |
| `--amazon-library <folder>` | An Amazon Games library folder (repeatable) |
| `--stores steam,epic,amazon` | Only check these stores |
| `--installed-only` | Skip Steam games that aren't installed |
| `--offline` | No internet: file checks on installed games only |
| `--out <file.csv>` | Where to save the list |
| `--no-update` | Don't check for a newer version |
| `--no-pause` | Don't wait for Enter at the end |
| `--gui` | Open the full-screen app anyway |

## Credits

Trailers are played with [libmpv](https://mpv.io) (LGPL/GPL), the same Windows
build TrailerSaver uses ([media-kit/libmpv-win32-video-build](https://github.com/media-kit/libmpv-win32-video-build)).
It is packed inside the exe and unpacked once to `%LOCALAPPDATA%\SteamDrmCheck\libmpv`.

## Privacy and network

- Your API key or Steam sign-in is only sent to `api.steampowered.com`. It's
  never printed, and only saved (encrypted) if you choose to remember it.
- It connects to `api.steampowered.com`, `store.steampowered.com`,
  `www.pcgamingwiki.com` and `github.com` (updates), slowly, to stay within their limits.
- Online answers are cached for 30 days in
  `%LOCALAPPDATA%\SteamDrmCheck\cache.json`, so later runs are fast.
  Delete it to look everything up again.

## Building

```
dotnet test
dotnet publish src/SteamDrmCheck -c Release -r win-x64 -o publish
SCREENSHOT_DIR=shots dotnet test --filter Screenshots   # PNG of every screen
```

Pushing to `main` builds and publishes the release automatically
(`.github/workflows/release.yml`).

## Status

Unit- and UI-tested (screens driven by simulated controller input, rendered
headless), and run against simulated Steam, Epic, GOG and Amazon libraries.
Controller input (XInput), touch and the self-update swap haven't been tried
on a real Windows handheld yet, and the PCGamingWiki lookups and
Amazon/Epic detection details (store names on the wiki, `FuelSDK`, registry
entries) haven't been checked against real data yet. Please report problems.
