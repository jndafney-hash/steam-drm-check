# steam-drm-check

A PowerShell script for Windows that lists your Steam games, installed or not,
and works out which ones need Steam to run (DRM) and which are DRM-free.

It only reads files and never changes anything. There's nothing to install,
because PowerShell comes with Windows.

## Run it

1. Download `SteamDrmCheck.ps1`.
2. Open PowerShell in the folder you saved it in and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\SteamDrmCheck.ps1
   ```

3. When it asks, paste your Steam Web API key
   (get one at <https://steamcommunity.com/dev/apikey>), or press Enter to
   check installed games only. You can also pass `-ApiKey <key>` or set the
   `STEAM_API_KEY` environment variable.

To include games you haven't installed, your Steam profile's **Game details**
privacy setting must be **Public**.

Results are shown in the window and saved to `steam_drm_check.csv` on your
Desktop, with the evidence for each verdict.

## Updates

Each time it runs, the script checks this repository for a newer version.
If there is one, it asks `Update now? [Y/n]`, replaces itself (keeping the
previous copy as `SteamDrmCheck.ps1.old`) and starts again with the same
options. It won't install a download that isn't valid PowerShell, and if
GitHub can't be reached it just carries on. `-NoUpdate` or `-Offline` skips
the check.

## How it decides

**Installed games**: it checks the game's folder:

| Found | Verdict |
|---|---|
| An `.exe` wrapped in Steam's DRM (a `.bind` section) | **Locked**: won't run without Steam |
| `steam_api.dll` / `steam_api64.dll` | **Probably needs Steam**: some still run without it |
| Neither | **Probably DRM-free** |

**Any game**: it looks the game up on [PCGamingWiki](https://www.pcgamingwiki.com),
which records whether the Steam version runs without Steam (**DRM-free** /
**Needs Steam**). The wiki's answer replaces the guess from the files, except
for **Locked** games. Games with no files to check and no wiki entry are
**Unknown**.

**StoreDRM** column: extra DRM the Steam store lists, such as Denuvo or a
required publisher account.

The only sure test is running an installed game with Steam fully closed.

## Options

| Option | What it does |
|---|---|
| `-SteamPath 'D:\Steam'` | Use this Steam folder if it isn't found automatically |
| `-SteamId 7656119...` | Check this account (default: the last one logged in) |
| `-ApiKey <key>` | Your Steam Web API key |
| `-InstalledOnly` | Skip games that aren't installed |
| `-Offline` | No internet lookups: installed games, file checks only |
| `-OutFile <path.csv>` | Where to save the list |
| `-NoUpdate` | Don't check GitHub for a newer version |

## Privacy and network

- Your API key is only sent to `api.steampowered.com`. It's never printed or saved.
- The update check downloads the script from `raw.githubusercontent.com`.
- Online lookups go to `api.steampowered.com`, `store.steampowered.com` and
  `www.pcgamingwiki.com`, slowly, to stay within their limits.
- Answers are cached for 30 days in `steam_drm_cache.json` next to the script,
  so later runs are fast. Delete the file to look everything up again.

## Status

Tested on a simulated Steam library with PowerShell 7 on Linux, plus live
Steam store lookups. Not yet tested on Windows PowerShell 5.1 or against
PCGamingWiki itself (it blocked the test server). Please report problems.
