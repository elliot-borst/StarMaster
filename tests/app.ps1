# Builds and runs the tests for the app itself (TestsApp.cs): the window and every screen, without showing them.
#   .\tests\app.ps1          -Pdb adds the .pdb that the coverage tool needs, -BuildOnly doesn't run them
param([switch]$Pdb, [switch]$BuildOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
Push-Location $root
try {
    # the app's sources, references and resources come from its own csc call in the release build, so the two can't drift apart
    $m = [regex]::Match((Get-Content 'build-installer.ps1' -Raw), '(?m)^& \$csc [^\r\n]*/target:winexe(?:[^\r\n]*`\r?\n)*[^\r\n]*')
    if (-not $m.Success) { throw 'The app build in build-installer.ps1 was not found' }
    $call = $m.Value.Replace('$fw', $fw).Replace('"', '')
    $csc = @('/nologo', '/target:exe', '/main:StarMaster.AppTests', '/nowarn:0649', '/out:dist\StarMaster.AppTests.exe')
    if ($Pdb) { $csc += '/debug:full' }
    $csc += @([regex]::Matches($call, '/re(?:ference|source):\S+|(?<=\s)\w+\.cs(?=\s|$)') | ForEach-Object { $_.Value })
    New-Item -ItemType Directory -Force dist | Out-Null
    & "$fw\csc.exe" @csc /reference:lib\LibreHardwareMonitorLib.dll Sensors.cs TestsApp.cs
    if ($LASTEXITCODE -ne 0) { throw 'csc failed (app tests)' }
    if ($BuildOnly) { exit 0 }
    & dist\StarMaster.AppTests.exe
    exit $LASTEXITCODE
} finally { Pop-Location }
