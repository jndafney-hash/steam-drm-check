# Steam DRM Check

Windows console program (C#, .NET 8) that lists Steam, Epic and Amazon games
and classifies them DRM-free / needs launcher / Locked. Unrelated to TrailerSaver.

```
dotnet test                                                   # must pass before pushing
dotnet publish src/SteamDrmCheck -c Release -r win-x64 -o publish   # works from Linux too
```

- `src/SteamDrmCheck/`: `Sources.cs` (Steam/Epic/Amazon readers), `FileChecker.cs`
  (file heuristics), `Wiki.cs` (PCGamingWiki parsing + verdict rules), `Online.cs`
  (HTTP), `Updater.cs`, `Program.cs` (flow + console). Tests in `tests/`, with fake
  folders and crafted PE files; no network in tests.
- **Read-only**: never write to launcher or game folders.
- **Never print, log, cache or commit the Steam API key.**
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
