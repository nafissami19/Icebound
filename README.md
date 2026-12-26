# Icebound

A live snow wallpaper for Windows. Ice freezes under your desktop icons, follows them when you move them, and melts where they used to be.

**[Download the latest version](https://github.com/nafissami19/Icebound/releases/latest)**

![White snow with ice under each folder. The ice in the middle is melting because its folder was just moved.](docs/move.jpg)

| Night, with text made of ice | White, with text carved in the snow |
| --- | --- |
| ![Night look with northern lights](docs/night.jpg) | ![White look](docs/white.jpg) |

## What it does

- **Ice under your icons.** Under every icon, or only under folders. You choose the size, cracks, frost, colour, and how fast it freezes and melts.
- **Snowfall.** Amount, flake size, speed, wind, and a blizzard mode.
- **Your own text.** Carved in the snow, made of ice, or plain. Any installed font, with an optional clock, date and countdown.
- **Looks.** White, Glacier, Dusk, Night with northern lights, or Auto, which follows the time of day.
- **Mouse trail.** Your mouse draws in the snow, and the snow slowly fills it in.
- **Light on RAM.** The wallpaper is one small process that settles at about 6 MB of RAM on the PC it was made on. A browser view opens only while the settings window is open.
- **Rests when it can.** It stops drawing when windows cover the desktop or the PC is locked.

![The settings window](docs/settings.png)

## Install

1. Download `IceboundSetup.exe` from the [latest release](https://github.com/nafissami19/Icebound/releases/latest).
2. Double-click it and choose **Install**. It installs just for you and needs no administrator password.
3. Click the snowflake icon near the clock to change the settings. Right-click it for Pause and Exit.

The app is not code-signed, so Windows may say "Windows protected your PC". Choose **More info**, then **Run anyway**.

To remove it, open Windows Settings > Apps > Installed apps > Icebound > Uninstall. Your Windows wallpaper is never changed and comes back when Icebound closes.

**Needs:** 64-bit Windows and the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/), which Windows 11 already includes. WebView2 is used only for the settings window.

## Privacy

Icebound runs on your PC only. Its pages are local files, and it cannot open websites. It reads where your desktop icons are and whether each one is a folder, but not their names or contents. Settings are kept in `%LOCALAPPDATA%\Icebound`.

## Build it yourself

You need only Windows. The build uses the C# compiler that comes with it.

```
powershell -ExecutionPolicy Bypass -File build.ps1
dist\IceboundSetup.exe
```

| File | What it does |
| --- | --- |
| `host\shaders.hlsl` | How the snow, ice and flakes look on the desktop |
| `host\Renderer.cs` | Settings, looks, freezing, melting, text, mouse trail |
| `host\Gpu.cs` | The small part of Direct3D 11 that the wallpaper uses |
| `web\settings.*` | The settings window |
| `web\defaults.js`, `engine.js`, `shaders.js` | The preview in the settings window |
| `host\Program.cs`, `Native.cs`, `DesktopIcons.cs` | The Windows part: icon positions, tray icon, placing the window behind the icons |
| `host\Setup.cs` | The installer and uninstaller |
| `lib\` | Microsoft's WebView2 files, under [their own license](lib/WebView2-LICENSE.txt) |

The preview has its own copy of the drawing code, so change `shaders.hlsl` and `shaders.js` together, and `Renderer.cs` and `engine.js` together. If Direct3D does not work on a PC, the app uses the preview's code for the wallpaper too. `Icebound.exe --browser` forces that.

**New release:** raise the version in `host\Program.cs` and `host\Setup.cs`, update `docs\release-notes.md`, then push a tag such as `v1.2.0`. GitHub builds the installer and publishes it.

**Tests** are in `tools\`. `node tools\shots.mjs` saves a picture of every look in the preview to `build\shots`. `apptest.mjs` and `setuptest.ps1` drive the real app and installer, and they change or delete your saved settings, so back those up first. `usage.ps1` shows how much RAM, processor and graphics Icebound is using.

## Limits

- Uses the main monitor only.
- Tested on one Windows 11 PC at 100% display scaling.
