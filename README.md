# StarMaster

A personal **Star Citizen helper app** for Windows — dependency-free (needs only the .NET Framework that already ships with Windows). Dark "HUD" interface with a built-in update checker.

**Tools:**
- **Keep-Alive** — anti-idle: sends a harmless, configurable keystroke (default *Wipe Visor* = **Left Alt + X**) on a timer, **only while Star Citizen is the active window**, so you don't get idle-logged-out.
- **Backup / Restore** — copies the config a patch or channel-switch wipes (`user\` settings + key bindings, the StarStrings `data\Localization`, and `user.cfg`) between channels (LIVE / HOTFIX) or from a saved snapshot. Overwrites only (never deletes), touches only those 3 paths, asks first, and warns if Star Citizen has files locked.
- **StarStrings** — keeps [MrKraken's StarStrings](https://github.com/MrKraken/StarStrings) community localization mod current: shows your installed build vs. the latest available, and installs/updates it in one click (downloads the release and copies it into your Star Citizen folder, safely merging `user.cfg`). **Name overrides** let you layer your own renames on top (e.g. shorter ship names that don't wrap in the ASOP fleet manager): *+ Add override* → pick a group (Ships) → search the full list → rename. Each override shows its original name, and they're re-applied automatically after every StarStrings update.
- **Overlay** — an over-the-game overlay (a topmost window, no game injection) with FPS, CPU / GPU load, temperatures, RAM / VRAM and watts. Everything is built in: CPU temperature comes from [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) and FPS from [Intel PresentMon](https://github.com/GameTechDev/PresentMon) — no HWiNFO or other tools to install. Both need admin rights, so the card offers a **one-time setup** (one Windows prompt) that installs the signed [PawnIO](https://pawnio.eu) sensor driver and lets StarMaster start with admin rights from then on without asking again.
- **Voice Alerts** — spoken cockpit callouts (bingo fuel, missile lock, pull up, overspeed, gear, shields, systems on / off, weapon INOP and more - 38 in all) driven by Star Citizen's own local telemetry (Voice Alerts; needs Game telemetry on). A C# port of [SC Betty](https://github.com/TurboSock/sc-betty) by TurboSock, with its voice. Per-callout volume, mute and a test button.
- **StarMaster MCP** — an MCP server that lets Claude read and change your binds. Connect your own Claude to StarMaster (Bindings) and ask in plain English: "what does button 3 do?", "do any of my binds clash?", "which buttons are free?". It can change them too: "put landing gear on the pinky button". It shows you what will change and asks first, backs up the old binds, and needs the game closed. Every change is logged, so "what did this button used to do?" works as well.
- **Shader Cache + VFX tweaks** — one-click shader-cache clear (fixes graphical glitches; the game rebuilds it on next launch), plus the VFX texture-streaming `user.cfg` settings (`r_texturesStreamingVFXDesiredMips`, `e_ParticleTexturePreLoading`) set per channel from the app — existing `user.cfg` lines are updated in place and everything else is kept.

## Download & install
Grab **`StarMaster-Setup.exe`** from the **[Releases page](https://github.com/elliot-borst/StarMaster/releases/latest)**. It installs per-user (no admin prompt), adds a Start-menu shortcut and an uninstaller, and asks nothing.

> Windows SmartScreen may warn about an "unknown publisher" (the app isn't code-signed yet) — click **More info → Run anyway**. On first launch the app creates its own `config.txt` and switches on Start with Windows, Start minimised and Game telemetry (change them in **Settings**, top right).

**There is no portable build.** StarMaster keeps itself up to date by silently installing the new release over itself, which it can only do for an installed copy — a portable .exe could never update itself, so publishing one only stranded people on old versions.

**Updates are fully hands-off.** StarMaster checks on launch and once an hour while running; when a newer release exists it downloads and installs it silently and restarts itself. There's no prompt and nothing to click — the *Check for updates* button in the header is only a manual override and status readout.

## Build from source
Only needs the C# compiler that ships with Windows — no Node / NuGet / internet:
```
& "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /target:winexe /win32icon:StarMaster.ico /win32manifest:app.manifest /out:StarMaster.exe /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationFramework.dll" /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll" /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll" /reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Xaml.dll" /reference:System.Core.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:lib\LibreHardwareMonitorLib.dll StarMaster.cs BackupForm.cs WholeVersion.cs CVars.cs LocOverrides.cs Elevate.cs Sensors.cs
```
`lib\` holds the vendored LibreHardwareMonitorLib + its four System.* dependencies (the app loads them from `lib\` next to the exe). `.\build-installer.ps1` does the compile, tests and installer in one go.
The installer is built by compiling `installer.iss` with [Inno Setup](https://jrsoftware.org/isdl.php). See `CLAUDE.md` for full details.

## Files
| File | Purpose |
|------|---------|
| `StarMaster.cs`, `BackupForm.cs`, `WholeVersion.cs`, `CVars.cs`, `LocOverrides.cs`, `Elevate.cs`, `Sensors.cs` | App source (code-only WPF) |
| `McpProgram.cs`, `McpServer.cs`, `BindsTools.cs`, `BindsGame.cs`, `BindsChange.cs`, `BindLog.cs`, `ClaudeLink.cs`, `mcp-manifest.json` | The program Claude talks to (`StarMasterMcp.exe`, an MCP server), the change log and its Claude desktop extension |
| `lib\` | Vendored LibreHardwareMonitorLib 0.9.6 + dependencies (see `lib\THIRD-PARTY.txt`) |
| `app.manifest` | DPI-awareness manifest (embedded at build for crisp high-DPI rendering) |
| `StarMaster.ps1`, `StarMaster-Startup.vbs` | Older PowerShell version + hidden launcher |
| `Make-Icon.ps1` | Regenerates `StarMaster.ico` (GDI+, offline) |
| `installer.iss` | Inno Setup script → `StarMaster-Setup.exe` |
| `docs\bindings.md`, `docs\bindings-history.md` | Star Citizen stick and key binding rules, troubleshooting and history |
| `CLAUDE.md` | Project context / handoff doc |
| `LICENSE` | GPL-3.0 licence |

Runtime config (`config.txt`) stays out of git. Backups are saved to `Documents\StarMaster\Backups\`; binds and game settings go in its `Bindings` folder, or wherever you choose on the Bindings tab.

## License
Licence: [GPL-3.0](LICENSE) © Elliot Borst. (Versions released before 2026-11-26 were MIT.)

StarMaster ships [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0, unmodified) and its MIT-licensed System.* dependencies in `lib\` — see [`lib\THIRD-PARTY.txt`](lib/THIRD-PARTY.txt).

**VerseMFD panel packs:** the Screen Designer's Add panel can import VerseMFD `.vmfd` panel packs (or a single `panel.json`). StarMaster draws them with its own renderer and keeps them for every screen; they show values only (their buttons don't press keys, and icons / pictures are left out). Other integrations are downloaded at runtime, on request, and remain the property of their authors under their own licences: [Intel PresentMon](https://github.com/GameTechDev/PresentMon) (frame rate) and [MrKraken's StarStrings](https://github.com/MrKraken/StarStrings) (localization), plus the [PawnIO](https://pawnio.eu) sensor driver (GPL-2.0), which only the one-time sensor setup installs.

The second screens' colour themes (all but Orchid) use the colour sets of [VerseMFD](https://gitlab.com/verseguide/VerseMFD)'s themes by VerseGuide (MIT); see [`lib\THIRD-PARTY.txt`](lib/THIRD-PARTY.txt).

**VerseMFD panel packs:** the Screen Designer's Add panel can import VerseMFD `.vmfd` panel packs (or a single `panel.json`). StarMaster draws them with its own renderer and keeps them for every screen; they show values only (their buttons don't press keys, and icons / pictures are left out).

**Voice Alerts** are a C# port of [SC Betty](https://github.com/TurboSock/sc-betty) by TurboSock (code MIT). The voice clips in `voice\` are SC Betty's sounds, credit **"TurboSock / SC Betty"**, licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/); see [`voice\CREDITS.txt`](voice/CREDITS.txt).
