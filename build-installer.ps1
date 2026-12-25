# Builds StarMaster.exe (csc, no NuGet/MSBuild) + dist\StarMaster-Setup.exe (Inno Setup 6),
# gated on the WholeVersion tests. Single source of truth for the version is the
# MainWindow.Version const in StarMaster.cs - this script reads it, checks the assembly
# attributes agree, and passes it to ISCC via /DMyAppVersion.
#
# Release:  gh release create vN dist\StarMaster-Setup.exe --title "StarMaster vN" --notes "..."
# INSTALLER ONLY - no portable exe is published (v74). The updater only ever updates a copy running
# from the install dir, so a portable build could never update itself - shipping one just stranded people.
# The setup asset MUST keep "Setup" in its filename - the in-app updater matches on it.
#
# Code signing (v96): StarMaster.exe, the setup and the uninstaller are signed with the Certum
# "Open Source Developer Elliot Borst" certificate and timestamped. Its key lives in Certum's cloud,
# so SimplySign Desktop must be running and logged in (phone code) - the build fails otherwise.
# -Unsigned builds without signing (local testing only; never release an unsigned build). Its one-time setup refuses
# to install the sensor service: the service runs with full rights, so an unsigned one is never accepted.
param([switch]$WithEditor, [switch]$Unsigned)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot   # csc/ISCC args below are repo-relative

# ---- signing setup ----
$certSubject = 'CN=Open Source Developer Elliot Borst'
$timestamp = 'http://time.certum.pl'
$signtool = $null; $thumb = $null
if (-not $Unsigned) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName | Select-Object -Last 1 -ExpandProperty FullName
    if (-not $signtool) { throw 'signtool.exe not found (Windows 10/11 SDK) - or pass -Unsigned for a local test build' }
    $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
        Where-Object { $_.Subject -like "$certSubject,*" -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date) } |
        Sort-Object NotAfter | Select-Object -Last 1
    if (-not $cert) { throw "Signing certificate not available - start SimplySign Desktop and log in (or pass -Unsigned for a local test build)" }
    $thumb = $cert.Thumbprint
    # renewal reminder: warn from 4 weeks before expiry (renew at shop.certum.eu, ~EUR29)
    $daysLeft = [int]($cert.NotAfter - (Get-Date)).TotalDays
    if ($daysLeft -le 28) {
        Write-Warning "Code-signing certificate expires in $daysLeft day(s) ($($cert.NotAfter.ToString('yyyy-MM-dd'))) - renew it at https://shop.certum.eu/ (Open Source Code Signing in the cloud)"
    }
}
function Sign-File($path) {
    & $signtool sign /sha1 $thumb /fd sha256 /tr $timestamp /td sha256 /d StarMaster $path
    if ($LASTEXITCODE -ne 0) { throw "signing failed: $path" }
}

# ---- version (single source of truth: StarMaster.cs) ----
$src = Get-Content (Join-Path $PSScriptRoot 'StarMaster.cs') -Raw
$version = [regex]::Match($src, 'public const string Version = "(\d+)"').Groups[1].Value
if (-not $version) { throw 'Could not read MainWindow.Version from StarMaster.cs' }
foreach ($attr in 'AssemblyFileVersion', 'AssemblyVersion') {
    if ($src -notmatch [regex]::Escape("$attr(`"$version.0.0.0`")")) {
        throw "[assembly: $attr] does not match Version $version - bump it in StarMaster.cs"
    }
}
Write-Host "Building StarMaster v$version..."

# ---- close the repo copy so csc can overwrite it (leave any installed copy running) ----
Get-Process StarMaster -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -like "$PSScriptRoot\*" } |
    ForEach-Object { $_.Kill(); $_.WaitForExit() }

# ---- compile (code-only WPF on the framework csc; no PDBs are emitted) ----
$fw = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$csc = "$fw\csc.exe"
& $csc /nologo /target:winexe /win32icon:StarMaster.ico /win32manifest:app.manifest /out:StarMaster.exe `
    /reference:"$fw\WPF\PresentationFramework.dll" /reference:"$fw\WPF\PresentationCore.dll" /reference:"$fw\WPF\WindowsBase.dll" `
    /reference:"$fw\System.Xaml.dll" /reference:System.Core.dll /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
    /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:lib\LibreHardwareMonitorLib.dll `
    StarMaster.cs BackupForm.cs WholeVersion.cs CVars.cs LocOverrides.cs Elevate.cs ServiceInfo.cs SensorLink.cs ServiceSetup.cs Sensors.cs GameSettings.cs GameSettingsUi.cs LiveTelemetry.cs BindsServer.cs BindBackups.cs BindsCheck.cs BindsGame.cs BindsTools.cs BindsEdit.cs BindsChange.cs BindLog.cs ClaudeLink.cs JsonCheck.cs VoiceAlerts.cs VoiceAudio.cs VoiceAlertsUi.cs /resource:web\second-screen.html,StarMaster.SecondScreen.html /resource:web\editor.html,StarMaster.Editor.html /resource:web\sticks\vkb-gladiator-nxt-evo-space-combat-edition-premium-left.svg,StarMaster.StickLeft.svg /resource:web\sticks\vkb-gladiator-nxt-evo-space-combat-edition-premium-right.svg,StarMaster.StickRight.svg
if ($LASTEXITCODE -ne 0) { throw 'csc failed' }
if (-not $Unsigned) { Sign-File (Join-Path $PSScriptRoot 'StarMaster.exe') }   # before ISCC embeds it

# ---- the sensor service (v229) ----
& (Join-Path $PSScriptRoot 'tests\build-service.ps1')
if (-not $Unsigned) { Sign-File (Join-Path $PSScriptRoot 'dist\StarMasterService.exe') }

# ---- the MCP server Claude starts (v201) + its Claude extension, a zip whose manifest runs the installed copy ----
New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot 'dist') | Out-Null
$mcpSrc = 'McpServer.cs', 'BindsTools.cs', 'BindsGame.cs', 'BindsCheck.cs', 'BindsServer.cs', 'BindBackups.cs', 'BindsEdit.cs', 'BindsChange.cs', 'BindLog.cs', 'JsonCheck.cs'
Set-Content dist\McpVersion.cs "[assembly: System.Reflection.AssemblyVersion(`"$version.0.0.0`")] [assembly: System.Reflection.AssemblyFileVersion(`"$version.0.0.0`")]"
& $csc /nologo /target:exe /nowarn:0649 /win32icon:StarMaster.ico /out:dist\StarMasterMcp.exe /reference:System.Web.Extensions.dll /reference:System.Xml.dll McpProgram.cs dist\McpVersion.cs $mcpSrc
if ($LASTEXITCODE -ne 0) { throw 'csc failed (StarMasterMcp)' }
if (-not $Unsigned) { Sign-File (Join-Path $PSScriptRoot 'dist\StarMasterMcp.exe') }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$mcpb = Join-Path $PSScriptRoot 'dist\StarMaster.mcpb'
Remove-Item $mcpb -Force -ErrorAction SilentlyContinue
$zip = [IO.Compression.ZipFile]::Open($mcpb, 'Create')
try {
    $w = New-Object IO.StreamWriter($zip.CreateEntry('manifest.json').Open())
    $w.Write((Get-Content (Join-Path $PSScriptRoot 'mcp-manifest.json') -Raw).Replace('"0.0.0"', "`"$version.0.0`"")); $w.Dispose()
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $PSScriptRoot 'dist\StarMasterMcp.exe'), 'server/StarMasterMcp.exe') | Out-Null
    # the logo Claude shows: the 256 px picture inside StarMaster.ico (its first entry, already a PNG)
    $ico = [IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'StarMaster.ico')); $len = [BitConverter]::ToInt32($ico, 14); $at = [BitConverter]::ToInt32($ico, 18)
    if ($ico[6] -ne 0 -or $ico[$at] -ne 0x89) { throw 'StarMaster.ico does not start with a 256 px PNG' }
    $w = $zip.CreateEntry('icon.png').Open(); $w.Write($ico, $at, $len); $w.Dispose()
} finally { $zip.Dispose() }

# ---- tests (dependency-free runner; a failure stops the release build) ----
& $csc /nologo /target:exe /out:dist\StarMaster.Tests.exe /reference:System.Xml.dll /reference:System.Web.Extensions.dll $mcpSrc TestsMcp.cs TestsEdit.cs ClaudeLink.cs WholeVersion.cs CVars.cs LocOverrides.cs Elevate.cs ServiceInfo.cs SensorLink.cs ServiceSetup.cs GameSettings.cs LiveTelemetry.cs VoiceAlerts.cs VoiceAudio.cs BackupForm.cs TestsVoice.cs TestsFiles.cs TestsService.cs TestsSetup.cs TestsSecurity.cs TestsServer.cs Tests.cs
if ($LASTEXITCODE -ne 0) { throw 'test build failed' }
& (Join-Path $PSScriptRoot 'dist\StarMaster.Tests.exe')
if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'tests\app.ps1')
if ($LASTEXITCODE -ne 0) { throw 'app tests failed' }

# ---- the binding editor page (v201): bundle StarBinding\web into the installer ----------
# Friends without a StarBinding checkout get the /binds/ page from {app}\web-bundle (BindsServer
# falls back to it when Documents\StarMaster\Bindings has no web\). Synced from the checkout
# beside this repo, ONLY with -WithEditor: the page is mostly Veantur's work and has no licence, so the
# owner decided (2026-12-23) that public releases leave it out until there is one. Without it, a build has no
# page - the app then serves an explanatory page at /binds/ instead of a bare 404.
$bundleWeb = $false
$sbWeb = 'C:\GitHub\StarBinding\web'
if (-not $WithEditor) {
    Write-Host 'building without the binding editor page (not licensed for release; -WithEditor adds it)'
} elseif (Test-Path $sbWeb) {
    $bundleDst = Join-Path $PSScriptRoot 'web-bundle'
    if (Test-Path $bundleDst) { Remove-Item $bundleDst -Recurse -Force }
    Copy-Item $sbWeb $bundleDst -Recurse
    $bundleWeb = $true
    Write-Host 'bundled the binding editor page (web-bundle\)'
} else {
    Write-Warning 'C:\GitHub\StarBinding\web not found - building WITHOUT the /binds/ page'
}

# ---- installer ----
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found - install from https://jrsoftware.org/isdl.php' }
$isccArgs = @('/Q', "/DMyAppVersion=$version")
if ($bundleWeb) { $isccArgs += '/DBundleWeb' }
if (-not $Unsigned) {
    # Inno signs the setup AND the uninstaller with this command ($q = quote, $f = the file, quoted)
    $isccArgs += '/DSign'
    $isccArgs += ('/Ssm=$q' + $signtool + '$q sign /sha1 ' + $thumb + ' /fd sha256 /tr ' + $timestamp + ' /td sha256 /d StarMaster $f')
}
& $iscc @isccArgs (Join-Path $PSScriptRoot 'installer.iss')
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }
if (-not $Unsigned) {
    & $signtool verify /pa (Join-Path $PSScriptRoot 'dist\StarMaster-Setup.exe') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'setup signature did not verify' }
    # and the check every installed copy runs on an update must accept it, or nobody would ever get this release
    & (Join-Path $PSScriptRoot 'tests\signature.ps1') -Checker (Join-Path $PSScriptRoot 'StarMaster.exe') -Files (Join-Path $PSScriptRoot 'StarMaster.exe'), (Join-Path $PSScriptRoot 'dist\StarMasterMcp.exe'), (Join-Path $PSScriptRoot 'dist\StarMasterService.exe'), (Join-Path $PSScriptRoot 'dist\StarMaster-Setup.exe') -Service (Join-Path $PSScriptRoot 'dist\StarMasterService.exe')
}

# NOT copied to dist for release - the installer already embeds it (v74, installer-only).
# It stays in the repo root for quick local iteration.
Remove-Item (Join-Path $PSScriptRoot 'dist\StarMaster.exe') -Force -ErrorAction SilentlyContinue   # sweep a portable left by an older build

Write-Host "Done: dist\StarMaster-Setup.exe (v$version)"
if ($Unsigned) { Write-Host 'UNSIGNED test build: its Set up will refuse to install the sensor service (CPU temperature, FPS), as it should. Never release it.' }
Write-Host "Release: gh release create v$version dist\StarMaster-Setup.exe --title `"StarMaster v$version`" --notes `"...`""
