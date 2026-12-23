# steam-drm-check

Single PowerShell script (`SteamDrmCheck.ps1`) that classifies Steam games
as Locked / needs Steam / DRM-free. Unrelated to TrailerSaver.

- **Must run on Windows PowerShell 5.1** (built into Windows): no `??`,
  ternaries or other PS 7-only syntax; keep the file plain ASCII.
- **Read-only**: never write to Steam's folders or game files.
- **Never print, log, cache or commit the Steam API key.**
- **In-app updates:** the script updates itself from
  `raw.githubusercontent.com/.../main/SteamDrmCheck.ps1`. Every change pushed
  to `main` must bump `$ScriptVersion` (integer), or users won't get it.
  Keep the `-NoUpdate` parameter: the updater restarts the new version with it.
- Pushing to `main` ships to users, so test before pushing (e.g. PowerShell 7
  on Linux against a fake Steam folder, with the paths' `\` swapped to `/`).
