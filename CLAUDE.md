# Steam DRM Check

Windows program (C#, .NET 8) that lists Steam, Epic and Amazon games and
classifies them DRM-free / needs launcher / Locked. Unrelated to TrailerSaver.
Double-click (no arguments) = full-screen app (Avalonia 11, `Gui/`), used mainly
on a handheld in Windows' Xbox full-screen experience. Any argument = text mode
(console window). Both share `Checker`, `SteamConnector`, `Online`.

```
dotnet test                                                   # must pass before pushing
SCREENSHOT_DIR=shots dotnet test --filter Screenshots         # look at every screen after UI changes
dotnet publish src/SteamDrmCheck -c Release -r win-x64 -o publish   # works from Linux too
```

- `src/SteamDrmCheck/`: `Sources.cs` (Steam/Epic/Amazon readers), `FileChecker.cs`
  (file heuristics), `Wiki.cs` (PCGamingWiki parsing + verdict rules), `Online.cs`
  (HTTP), `Updater.cs`, `SavedLogin.cs` + `SteamLogin.cs` + `QrConsole.cs` (Steam connection), `Program.cs` (flow + console). Tests in `tests/`, with fake
  folders and crafted PE files; no network in tests.
- **Full-screen app (`Gui/`)**: everything must work with a controller alone
  (no keyboard or mouse in Xbox mode) and by touch. Only `Tile`s are focusable;
  `Shell.MoveFocus` picks the nearest tile in the pressed direction; A/Enter/tap
  activates, B/Esc goes back. No text boxes: typing uses `KeypadScreen`.
  Layout is a 1280×800 stage in a Viewbox. Controller = XInput P/Invoke
  (`GamepadInput`); buttons held at start are ignored. New screens: subclass
  `Screen`, add a `GuiTests` case driving it with `Cmd`s and a screenshot.
- **Checks (`Scan`, `Gui/ScanManager`)**: one per store, any number at once,
  run on the UI thread (file checks on the pool), independent of screens.
  Saved to `%LOCALAPPDATA%\SteamDrmCheck\checks\<store>.json` every 2 s and
  resumed at start; finished = `<store>.done.json` (the store's results).
  `Online` serialises wiki/store requests across checks (rate limits).
  On a check screen B = home (never stops it), Y = pause, Menu = side menu;
  cancelling only from the side menu, confirmation focused on "No".
- **Stores**: Steam, Epic, GOG, Amazon (`Store` enum; add new ones in Sources,
  FileChecker, Wiki.StorePattern, Settings, Options, Ui.StoreBrush). Verdict
  labels are store-neutral ("Needs platform"); the platform is a coloured tag.
- **Backups (`Backup`, `BackupJob`, `Gui/BackupScreens`)**: playable backups only
  (`Backup.CanBackUp`), copied to `<target>\<Platform> Game Backups\<Game>`.
  Read-only on game folders; skips unchanged files; `.part` then rename.
- **Trailers while checking**: `SavedTrailers` reads TrailerSaver's saved trailers
  read-only (`%APPDATA%\com.trailersaver\TrailerSaver\offline_trailers\index.json`,
  keys `steam:<id>` / `epic:` / `amazon:`, skips `.m3u8` and the `flutter.hidden.v1`
  list). Never download or write there. `Gui/Mpv.cs` = libmpv software rendering
  (no GPU context) on a background thread; CI puts the MD5-checked media-kit
  libmpv build (same as TrailerSaver) in `native/libmpv-2.dll.gz` (gitignored),
  embedded as a resource. Local builds without it: no trailers.
  `REQUIRE_MPV=1 dotnet test` fails instead of skipping the player test
  (needs libmpv2 + ffmpeg on Linux).
- Icon: `Assets/app.ico` (exe + window).
- The exe is `WinExe` (no console window); text mode opens one (`WinConsole`).
  The updater restarts the full-screen app with `--gui --no-update`.
- **Read-only**: never write to launcher or game folders.
- **Steam login secrets** (API key, QR refresh/access tokens): never print, log,
  cache or commit them. The only place they're stored is `SavedLogin`
  (`login.bin`, Windows DPAPI CurrentUser), and only after the user says yes.
  Error messages redact them. A saved login is deleted only when Steam refuses
  it (`SteamRefusedException`), never on network errors.
- QR sign-in (`SteamLogin.cs`) uses Steam's IAuthenticationService (form posts,
  `x-eresult` header; checked against the live API Dec 2026). Unofficial for
  third-party apps: the API key option must keep working as the fallback.
- Windows-only APIs (registry) behind `OperatingSystem.IsWindows()`, so the code
  and tests also run on Linux.
- Be gentle with online services: Steam store ~1.6 s between requests, the wiki
  0.7 s, give up on a service after repeated failures. Cache answers (30 days).
- **In-app updates:** every push to `main` runs `.github/workflows/release.yml`:
  test, publish with `BuildNumber = run number`, upload `SteamDrmCheck.exe` then
  `version.json` (build, url, sha256) to the release tagged `latest`. The app
  compares builds and swaps itself (rename running exe → `.old`). Build 0 (local)
  never updates. Pushing to `main` ships to users: test first.
- `SteamDrmCheck.ps1` is only a hand-over for old script copies (they update from
  it on `main`); keep its `$ScriptVersion` line and parameters.
