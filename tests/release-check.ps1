# Installs a signed setup silently and checks it as an installed copy checks an update: the owner's signature on the setup and
# on every program in it, and the release number in the setup. For a clean machine (.github\workflows\release-check.yml),
# because it installs StarMaster for the current user.
#   .\tests\release-check.ps1 -Setup dist\StarMaster-Setup.exe -Tag v247
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Tag)
$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path $Setup).Path
$app = Join-Path $env:LOCALAPPDATA 'StarMaster'
if (Test-Path $app) { throw "$app is already there: run this on a clean machine" }

$p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru
if (-not $p.WaitForExit(180000)) { throw 'the setup did not finish in 3 minutes' }
if ($p.ExitCode -ne 0) { throw "the setup exited with $($p.ExitCode)" }
Get-Process StarMaster -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" } | ForEach-Object { $_.Kill(); $_.WaitForExit() }

$programs = 'StarMaster.exe', 'StarMasterMcp.exe', 'StarMasterService.exe', 'unins000.exe' | ForEach-Object { Join-Path $app $_ }
& (Join-Path $PSScriptRoot 'signature.ps1') -Checker $programs[0] -Files (@($Setup) + $programs) -Service $programs[2]

# the release number: the updater's own check, for a copy one release behind
$exe = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($programs[0]))
$n = [int]$Tag.TrimStart('v')
if ($exe.GetName().Version.Major -ne $n) { throw "StarMaster.exe is version $($exe.GetName().Version.Major), not $n" }
$a = [object[]]@($Setup, [int[]]@($n), [int[]]@($n - 1), $null, $null)
if (-not $exe.GetType('StarMaster.Signing', $true).GetMethod('VerifyInstallerVersion').Invoke($null, $a)) { throw "The updater would refuse the setup: $($a[3])" }

# the copy of the MCP server inside the Claude extension is the signed one
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $app 'StarMaster.mcpb'))
try {
    $s = $zip.GetEntry('server/StarMasterMcp.exe').Open()
    try { $inZip = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($s)).Replace('-', '') } finally { $s.Dispose() }
} finally { $zip.Dispose() }
if ($inZip -ne (Get-FileHash $programs[1]).Hash) { throw 'StarMaster.mcpb holds another StarMasterMcp.exe than the installed one' }
Write-Host "StarMaster $Tag installs, and every installed copy would accept it"
