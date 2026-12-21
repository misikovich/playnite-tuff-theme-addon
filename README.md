# Quiet Console for Playnite

A calm, cinematic fullscreen theme for [Playnite](https://playnite.link), with smooth motion everywhere and artwork that fetches itself.

![Demo](docs/demo.webp)

- **Fluid motion:** gliding game row, crossfading backgrounds, sliding menus and tabs.
- **Automatic artwork:** backgrounds, logos and covers from Steam, or from SteamGridDB with a free key. Animated backgrounds too.
- **Black and white menus** that stay out of the way of your games.
- **Always a background:** games without one get their cover, blurred.

| | |
|---|---|
| ![Home](docs/home.jpg) | ![Game page](docs/game-page.jpg) |
| ![Game menu](docs/game-menu.jpg) | ![Main menu](docs/main-menu.jpg) |
| ![Filters](docs/filters.jpg) | ![SteamGridDB key](docs/settings.png) |

## Install

You need **both** files from the [latest release](https://github.com/misikovich/playnite-tuff-theme-addon/releases/latest):

1. Open the `.pext` file (Quiet Motion: animations and artwork). Playnite installs it.
2. Open the `.pthm` file (Quiet Console: the theme).
3. In fullscreen mode, choose **Menu > Settings > Visuals > Theme > Quiet Console** and restart Playnite.

Using a coding agent? Point it at this repo. [AGENTS.md](AGENTS.md) tells it how to install everything.

## SteamGridDB key (optional)

In desktop mode, open **Menu > Extensions > Quiet Motion > Settings**, press **Get a key**, copy the key and press **Paste**. It is saved on your PC, unencrypted, and only sent to SteamGridDB.

In fullscreen mode, the same steps are under **Menu > Extensions > Quiet Motion**. Playnite hides that entry by default: turn it on in **Menu > Settings > Menus**.

## Good to know

- Made for Playnite 10 on Windows, tested on 10.67 at 2560x1600.
- The extension fills in missing covers and backgrounds in your library.
- To find artwork, it sends game titles and Steam IDs to Steam and SteamGridDB.

## Build

`install.ps1` builds and installs from source, `package.ps1` makes the two release files. No SDK needed.

## Credits

By [misikovich](https://github.com/misikovich) and Claude, under the [MIT license](LICENSE). Parts of the theme are based on Playnite's default theme ([license](LICENSE-Playnite.md)). Game artwork in the screenshots belongs to its owners.
