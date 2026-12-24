# Steam DRM Check: what's new

Newest first. The same list for apps: [changelog.json](https://raw.githubusercontent.com/jndafney-hash/steam-drm-check/main/changelog.json).

## Build 11: Public change list

_2026-12-24_

- The change list is now public: changelog.json (for apps) and CHANGELOG.md in the repository, and on each GitHub release.

## Build 10: Official logo

_2026-12-23_

- The open padlock with a D-pad is the official logo: app icon, home screen and GitHub page.

## Build 9: Playable backups, GOG, platform tags

_2026-12-23_

- Back up games: pick games one by one or all at once, filter by platform, choose a USB drive, another drive or a cloud folder (OneDrive, Google Drive, Dropbox, iCloud).
- Backups are organised by platform, e.g. "Steam Game Backups\Terraria", each with an "About this backup" note. Backing up again only copies what changed.
- GOG games can be checked too.
- Verdicts say "Needs platform" (or Probably / Maybe), with a coloured platform tag: Steam blue, Epic red, GOG purple, Amazon orange.
- Results can be filtered by platform (X).

## Build 8: No app changes

_2026-12-23_

- Project notes only; the app is the same as build 7.

## Build 7: Checks per store, pause, resume after restart

_2026-12-23_

- Each store is its own check with its own trailers; several checks can run at the same time.
- B goes back home while a check keeps running; Y pauses and resumes.
- Cancelling a check is only in the side menu (Menu button), and asks first.
- Checks are saved as they go and carry on after the app is closed.
- New icon. The trailers setting is now remembered.

## Build 5: Trailers while checking

_2026-12-23_

- Plays the trailers TrailerSaver already saved behind the progress bar (nothing is downloaded).
- First app icon.

## Build 4: Fix: full screen after updating

_2026-12-23_

- After an update the app reopens full screen instead of in a text window.

## Build 3: Full-screen app for controller and touch

_2026-12-23_

- Double-clicking opens a full-screen app that works with a controller, touch, mouse and keyboard (made for Xbox mode on handhelds).
- Results on screen with filters and details per game; settings; in-app updates.

## Build 2: Steam sign-in by QR code

_2026-12-23_

- Connect to Steam by scanning a QR code with the Steam app, or with an API key.
- The sign-in or key can be remembered, encrypted for your Windows account.

## Build 1: First Windows app

_2026-12-23_

- Checks Steam, Epic and Amazon games: which ones are DRM-free, need their launcher, or are locked.
- Saves the list as a spreadsheet (CSV). Updates itself from GitHub.

