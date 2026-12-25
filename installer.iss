; StarMaster - Inno Setup installer script.
; Produces dist\StarMaster-Setup.exe. Built by build-installer.ps1, which reads the
; whole-number version from MainWindow.Version in StarMaster.cs and passes it via
; /DMyAppVersion (a manual IDE compile falls back to "0" - build via the script).
;
; Zero-question wizard: no dir/group/ready/finished pages. NB an INTERACTIVE run still
; shows at least one confirmation page no matter what - only the silent flags
; (/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /FORCECLOSEAPPLICATIONS, used by the
; in-app auto-updater) remove all UI.

#ifndef MyAppVersion
  #define MyAppVersion "0"
#endif
#define MyAppName "StarMaster"
#define MyAppExe "StarMaster.exe"
#define MyAppPublisher "Elliot Borst"

[Setup]
AppId={{8F3A1C2B-5D6E-4A7F-9B0C-1D2E3F4A5B6C}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/elliot-borst/StarMaster
DefaultDirName={localappdata}\StarMaster
DefaultGroupName=StarMaster
; Zero-question install. No desktop-shortcut or startup [Tasks] either - silent installs
; never show task pages, so start-with-Windows is managed in-app (HKCU Run key toggle).
DisableProgramGroupPage=yes
DisableDirPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
PrivilegesRequired=lowest
OutputDir=dist
OutputBaseFilename=StarMaster-Setup
Compression=lzma
SolidCompression=yes
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
WizardStyle=modern
; v169 (#76): the release number + product name go into the setup's version info, which the signature covers; the
; in-app updater refuses an installer whose version isn't the release tag's and newer than the running copy.
VersionInfoVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoProductTextVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Setup
#ifdef Sign
; v96: build-installer.ps1 defines Sign and passes the 'sm' sign tool (/Ssm=...) - signs setup + uninstaller
SignTool=sm
SignedUninstaller=yes
#endif
SetupIconFile=StarMaster.ico
; The in-app updater runs this installer silently while StarMaster is open; force-close
; the running copy so files can be replaced (no forced reboot).
CloseApplications=force
; not StarMasterMcp.exe: closing it would cut Claude off mid-chat (MoveMcpAside moves it aside instead)
CloseApplicationsFilter=StarMaster.exe,*.dll
RestartApplications=no

[Files]
Source: "StarMaster.exe"; DestDir: "{app}"; Flags: ignoreversion
; v201: the MCP server Claude starts, and the extension file that connects the Claude desktop app to it
Source: "dist\StarMasterMcp.exe"; DestDir: "{app}"; Flags: ignoreversion; BeforeInstall: MoveMcpAside
Source: "dist\StarMaster.mcpb"; DestDir: "{app}"; Flags: ignoreversion
; the sensor service (v229): never runs from here. StarMaster's one-time setup copies it and lib\ to an administrators-only
; folder, checks the copies and installs them (ServiceSetup.cs)
Source: "dist\StarMasterService.exe"; DestDir: "{app}"; Flags: ignoreversion
; LibreHardwareMonitorLib (CPU temperature, v93) + its System.* dependencies, for the sensor service
Source: "lib\*.dll"; DestDir: "{app}\lib"; Flags: ignoreversion
Source: "lib\THIRD-PARTY.txt"; DestDir: "{app}\lib"; Flags: ignoreversion
; Voice Alerts (v146): SC Betty's sounds (CC BY 4.0) + ship / weapon tables + credits
Source: "voice\*"; DestDir: "{app}\voice"; Flags: ignoreversion recursesubdirs
; The binding editor page (v201): StarBinding\web, synced into web-bundle\ by
; build-installer.ps1. Only bundled when that script found a StarBinding checkout;
; BindsServer falls back to it when Documents\StarMaster\Bindings has no web\, and
; without it the app serves an explanatory page at /binds/ instead of a bare 404.
#ifdef BundleWeb
Source: "web-bundle\*"; DestDir: "{app}\web-bundle"; Flags: ignoreversion recursesubdirs
#endif
; config.txt is intentionally NOT bundled - the app creates it on first run,
; so your settings survive a reinstall/upgrade.

[InstallDelete]
Type: files; Name: "{app}\StarMasterMcp.old*.exe"

[UninstallDelete]
; the binding editor window's own browser profile (Elevate.OpenApp)
Type: filesandordirs; Name: "{app}\browser"
Type: files; Name: "{app}\StarMasterMcp.old*.exe"
Type: filesandordirs; Name: "{app}\updates"

[Icons]
Name: "{group}\StarMaster"; Filename: "{app}\{#MyAppExe}"
Name: "{group}\Uninstall StarMaster"; Filename: "{uninstallexe}"

[Run]
; Always relaunch, ALSO on silent auto-updates - a plain nowait entry, NOT
; postinstall/skipifsilent (those never fire on /VERYSILENT installs, so the app
; would not come back after an update). --minimized keeps updates invisible in the
; tray; the app shows its window anyway on a true first run (no config.txt yet).
Filename: "{app}\{#MyAppExe}"; Parameters: "--minimized"; Flags: nowait

[Code]
// v113: an auto-update passes /SMPID=<StarMaster's process id>. Wait (up to 30 s) for that process to finish exiting
// before any file is copied - otherwise the still-closing app keeps StarMaster.exe locked, the silent install skips it
// and relaunches the OLD version (seen live 2026-12-08: v111 -> v112 left v111 in place).
function OpenProcess(Access: Cardinal; Inherit: Boolean; Pid: Cardinal): THandle; external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Ms: Cardinal): Cardinal; external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean; external 'CloseHandle@kernel32.dll stdcall';
// v201: Claude keeps StarMasterMcp.exe running. Windows won't overwrite a running program but does let it be renamed, so
// move it aside right before the new one is copied: Claude carries on with the old copy until it restarts, and a later
// update deletes that one.
procedure MoveMcpAside;
var Mcp: String;
begin
  Mcp := ExpandConstant('{app}\StarMasterMcp');
  if FileExists(Mcp + '.exe') then
    RenameFile(Mcp + '.exe', Mcp + '.old' + GetDateTimeString('yyyymmddhhnnss', #0, #0) + '.exe');
end;
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Pid: Integer; H: THandle;
begin
  Result := '';
  Pid := StrToIntDef(ExpandConstant('{param:SMPID|0}'), 0);
  if Pid > 0 then begin
    H := OpenProcess($00100000, False, Pid);   // SYNCHRONIZE
    if H <> 0 then begin
      WaitForSingleObject(H, 30000);
      CloseHandle(H);
    end;
  end;
end;
// v229: the sensor service, its firewall rule and web address, and the admin task of v228 and older are machine-wide, so
// removing them needs one Windows prompt. The service removes itself: the copy that runs is the one in Program Files, which
// only administrators can change, never the one in {app}. Declined, or anything fails: the uninstall just goes on.
function OldTaskExists: Boolean;
var Code: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\schtasks.exe'), '/query /tn "StarMaster (admin)"', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Service: String; Code: Integer;
begin
  if (CurUninstallStep <> usUninstall) or not IsWin64 then Exit;
  Service := ExpandConstant('{commonpf64}\StarMaster\service\StarMasterService.exe');
  if FileExists(Service) and (RegKeyExists(HKLM64, 'SYSTEM\CurrentControlSet\Services\StarMasterSensors') or OldTaskExists) then
    ShellExec('runas', Service, '--remove', '', SW_HIDE, ewWaitUntilTerminated, Code)
  else if OldTaskExists then
    ShellExec('runas', ExpandConstant('{sys}\schtasks.exe'), '/delete /tn "StarMaster (admin)" /f', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;
