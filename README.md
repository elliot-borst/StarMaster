# StarMaster

**Star Citizen Companion App for Windows:**

Performance Overlay, Game Settings, Voice Alerts, Telemetry Screens, HOSAS Bindings, Keep-Alive, Auto Accept Contract Shares, Timed Actions, Auto Run Forward, StarStrings updater.

Free and open source. It never injects anything into the game.

<p align="center"><a href="https://github.com/elliot-borst/StarMaster/releases/latest"><img src="docs/images/download.svg" alt="Download StarMaster for Windows" width="320" height="64"></a></p>

<p align="center"><img src="docs/images/second-screen-ship.png" alt="A second screen in a ship: shields, fuel, health, flight assists, PC performance and controls" width="900"></p>

## What it does

### Second screens
Turn an iPad, tablet, phone or spare monitor into a cockpit panel. It's a web page served by StarMaster on your own PC, so there is no app to install on the tablet.

- **Live data:** speed, altitude, fuel, warning lamps, weapons, power, flight assists, the contract you're tracking, your health, and your PC's FPS and temperatures. It switches to an on-foot view when you leave your seat.
- **Controls:** tap to use the landing gear, lights, doors, VTOL, NAV / SCM mode, power, pips, countermeasures and the cockpit MFD pages. Some buttons press a key, so Star Citizen has to be the active window.
- **One screen or three:** use one page with everything on it, an MFD page, or split it over left, centre and right screens.
- **Make it yours:** the Screen Designer moves, resizes, adds and removes panels, and there are eight colour themes. It can also import VerseMFD panel packs (`.vmfd`), which show values only.

To set it up, switch on **Second screen** on the **Telemetry** tab, then open one of the addresses it shows on your tablet. It works on networks you allow and over [Tailscale](https://tailscale.com). There is no password, so only allow a network you trust.

<p align="center"><img src="docs/images/second-screen-on-foot.png" alt="The on-foot view: thirst, hunger, health, oxygen, heart rate, temperature, environment and performance" width="900"></p>

### Bindings
- **Binding editor:** see your sticks and what every button does, press a button to find it, spot clashes and save straight to the game. The VKB Gladiator NXT EVO and the Virpil Constellation ALPHA Prime have full drawings, and other sticks show as a list.
- **Backups and a change log:** the old binds are backed up before every save, and every change is logged.
- **StarMaster MCP:** connect your own Claude and ask in plain English, such as "do any of my binds clash?" or "put landing gear on the pinky button". It shows you what will change and asks first.
- **Handy keys:** a key for the visor HUD, a key for the stats overlay, and the option to hide the chat or visor HUD when you spawn in.

Star Citizen has to be closed to save binds into the game.

<p align="center"><img src="docs/images/binding-editor.png" alt="The binding editor, showing what every button on a VKB Gladiator does" width="900"></p>

<p align="center"><img src="docs/images/bindings.png" alt="The Bindings tab: handy keys, the binding editor, backups and the Claude connection" width="900"></p>

### Overlay
FPS, CPU and GPU load, temperatures, memory and watts, shown on top of the game. Press **Right Arrow** to show or hide it (you can change the key). Graphics card stats need an NVIDIA card.

CPU temperature and FPS need a **one-time setup** (one Windows prompt). It installs the signed [PawnIO](https://pawnio.eu) sensor driver and a small Windows service that only reads those numbers. StarMaster itself runs with your normal rights.

### Voice Alerts
38 spoken cockpit callouts, such as low fuel, missile lock, pull up and landing gear. Choose from eight voices (American, British and Australian men and women, and two robots), with or without a radio effect. Each callout has its own on / off switch, volume and test button.

<p align="center"><img src="docs/images/voice-alerts.png" alt="The Voice Alerts tab with every callout, its volume and its switch" width="900"></p>

### Graphics
Change Star Citizen's graphics settings before you launch it, including upscaling, quality levels and Vulkan / Direct3D 11. Your old settings are backed up first.

<p align="center"><img src="docs/images/graphics.png" alt="The Graphics tab with the quality settings" width="900"></p>

### Dashboard
- **Macros:** timed keys and auto run. A timed key is pressed every so often, so you don't get logged out for being idle (default *Wipe Visor*, **Left Alt + X**). With **Auto run** on, tap **W** three times and StarMaster holds it for you; tap it three times again to stop. One safety switch covers both: they work only while Star Citizen is in front, or in every window if you switch it off.
- **Backup / Restore:** copies your settings, key bindings, StarStrings files and `user.cfg` between versions of the game (such as LIVE and HOTFIX) or from a saved backup. It overwrites files but never deletes them, and asks first.
- **StarStrings:** installs and updates [MrKraken's StarStrings](https://github.com/MrKraken/StarStrings) in one click. You can also rename ships (handy for long names in the fleet manager), and your names are put back after every update.
- **Shader Cache:** clears the shader cache, which can fix graphical glitches (the game rebuilds it), and sets two VFX texture settings in `user.cfg`.
- **Windows page file:** shows its size and lets you change it.

<p align="center"><img src="docs/images/dashboard.png" alt="The Dashboard: macros, backups, StarStrings, shader cache and page file" width="900"></p>

## Download and install
Download **`StarMaster-Setup.exe`** from the **[Releases page](https://github.com/elliot-borst/StarMaster/releases/latest)** and run it. It installs for your Windows account only, with no admin prompt. You don't need to install anything else first.

> StarMaster is code-signed by **Open Source Developer Elliot Borst**. Windows SmartScreen may still warn you while a release is new. Check that the publisher is that name, then click **More info → Run anyway**.

The first launch switches on **Start with Windows**, **Start minimised** and **Game telemetry**. You can change them in **Settings**, top right.

**Game telemetry** is Star Citizen's own data feed, and second screens and Voice Alerts need it. It can only be switched while the game is closed. Afterwards, fully quit the RSI Launcher (from the tray too) and start it again.

**Updates install by themselves.** StarMaster checks when it starts and every 15 minutes, then installs the new version and restarts. It only accepts an installer signed by the same publisher. There is no portable version, because only an installed copy can update itself.

## Build from source
You need Windows and [Inno Setup 6](https://jrsoftware.org/isdl.php). The C# compiler comes with Windows, so there's no Visual Studio, NuGet or Node.

```
.\build-installer.ps1 -Unsigned
```

This compiles the app, runs the tests and builds the installer into `dist\`. An unsigned build can't install the sensor service, so it has no CPU temperature or FPS.

| Where | What |
|---|---|
| `StarMaster.cs`, `GameSettingsUi.cs`, `VoiceAlertsUi.cs` | The app and its screens |
| `LiveTelemetry.cs`, `web\second-screen.html` | Game telemetry and the second screens |
| `BindsEdit.cs`, `web\editor.html`, `web\sticks\` | The binding editor and stick drawings |
| `McpProgram.cs`, `McpServer.cs`, `BindsTools.cs`, `BindsChange.cs` | The StarMaster MCP (`StarMasterMcp.exe`) |
| `StarMasterService.cs`, `SensorServer.cs`, `Sensors.cs` | The sensor service |
| `VoiceAlerts.cs`, `VoiceAudio.cs`, `voice\` | Voice Alerts and its sounds |
| `lib\` | LibreHardwareMonitorLib and its dependencies |
| `Tests*.cs`, `tests\` | The tests |
| `CLAUDE.md`, `docs\bindings.md` | Full project notes and the binding rules |

Found a security problem? Please report it privately, see [SECURITY.md](SECURITY.md).

## Licence
Licence: [GPL-3.0](LICENSE) © Elliot Borst. (Versions released before 2026-11-26 were MIT.)

StarMaster includes or downloads work by other people, under their own licences:

- **[LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** (MPL-2.0, unmodified) and its MIT-licensed System.* dependencies, included in `lib\`. See [`lib\THIRD-PARTY.txt`](lib/THIRD-PARTY.txt).
- Icons on the second screens from [Tabler Icons](https://github.com/tabler/tabler-icons) (MIT), [Phosphor Icons](https://github.com/phosphor-icons/core) (MIT) and [Material Symbols](https://github.com/google/material-design-icons) (Apache 2.0). Licence texts in [`lib\THIRD-PARTY.txt`](lib/THIRD-PARTY.txt).
- **[Intel PresentMon](https://github.com/GameTechDev/PresentMon)** (MIT, for FPS) and the **[PawnIO](https://pawnio.eu)** driver (GPL-2.0), downloaded by the one-time setup.
- **[StarStrings](https://github.com/MrKraken/StarStrings)** by MrKraken, downloaded when you install it.

StarMaster is a fan project and is not affiliated with Cloud Imperium Games.
