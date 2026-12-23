# Installing Quiet Console with an agent

Two parts, both required: `QuietConsole/` (fullscreen theme) and `QuietMotion/` (extension). Windows and Playnite 10 only.

## Install

1. Ask the user before closing Playnite. Then close it and wait until it has exited:
   ```powershell
   $p = Get-Process Playnite.FullscreenApp, Playnite.DesktopApp -ErrorAction SilentlyContinue | Select-Object -First 1
   if ($p) { Start-Process $p.Path '--shutdown'; Wait-Process -Id $p.Id -Timeout 30 }
   ```
2. From the root of this repo:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -Activate
   ```
   This compiles the extension with the C# compiler built into Windows, copies both parts into Playnite and selects the theme. The old settings file is kept as `fullscreenConfig.json.before-quiet-console`.
3. Start `Playnite.FullscreenApp.exe`.

If Playnite is not in `%LOCALAPPDATA%\Playnite`, pass `-ProgramDir`. A portable Playnite keeps its data next to the program, so also pass `-DataDir` with the same folder.

## Check

- `playnite.log` in the data folder has no new `Failed to load theme`.
- `extensions.log` has a new `QuietMotion` line with `Row attached`.

## SteamGridDB key

Optional. Never ask the user to paste the key into a chat. Send them to **Menu > Extensions > SteamGridDB key** in fullscreen mode.

## Uninstall

Close Playnite, pick another theme by restoring the `Theme` value in `fullscreenConfig.json`, then delete these from the data folder:
- `Themes\Fullscreen\QuietConsole_1f6b8c0e-52d7-4a39-9e4c-8a70c3d5b216`
- `Extensions\QuietMotion_7d0c3a52-4b1e-4c57-9a63-51f1d2c4e8b7`

## Changing the code

- Playnite checks each theme file on its own: a `StaticResource` must be defined in the same file or in Playnite's default theme.
- The extension must compile as C# 5 (no `?.`, no `$""`).
- To cache a shadow, put `CacheMode` on a parent of the element with the `Effect`. On the same element the blur still runs in every frame.
