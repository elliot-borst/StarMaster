# Compiles the sensor service to dist\StarMasterService.exe, with the app's version in it: the one-time setup only accepts the
# service of its own version. Used by build-installer.ps1 (which signs it) and unit.ps1.
$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $version = [regex]::Match((Get-Content 'StarMaster.cs' -Raw), 'public const string Version = "(\d+)"').Groups[1].Value
    if (-not $version) { throw 'Could not read MainWindow.Version from StarMaster.cs' }
    New-Item -ItemType Directory -Force dist | Out-Null
    Set-Content dist\ServiceVersion.cs "using System.Reflection; [assembly: AssemblyVersion(`"$version.0.0.0`")] [assembly: AssemblyFileVersion(`"$version.0.0.0`")]"
    & $csc /nologo /target:exe /nowarn:0649 /win32icon:StarMaster.ico /out:dist\StarMasterService.exe /reference:System.ServiceProcess.dll /reference:lib\LibreHardwareMonitorLib.dll `
        StarMasterService.cs ServiceInfo.cs SensorServer.cs Sensors.cs SensorLink.cs ServiceSetup.cs Elevate.cs WholeVersion.cs dist\ServiceVersion.cs
    if ($LASTEXITCODE -ne 0) { throw 'csc failed (StarMasterService)' }
} finally { Pop-Location }
