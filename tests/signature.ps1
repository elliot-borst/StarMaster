# Runs the updater's own signature check (Signing.VerifyOwnerSigned, from the given StarMaster.exe) on signed files, and the
# one-time setup's check (ServiceSetup.GenuineService) on the sensor service.
#   powershell -File tests\signature.ps1 -Checker StarMaster.exe -Files dist\StarMaster-Setup.exe
param([Parameter(Mandatory)][string]$Checker, [Parameter(Mandatory)][string[]]$Files, [string]$Service)
$ErrorActionPreference = 'Stop'
# from bytes, so the exe isn't locked afterwards
$app = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $Checker)))
$check = $app.GetType('StarMaster.Signing', $true).GetMethod('VerifyOwnerSigned')
foreach ($f in $Files) {
    $a = [object[]]@([string](Resolve-Path $f), $null, $null)
    if (-not $check.Invoke($null, $a)) { throw "The updater would refuse $f : $($a[1])" }
    Write-Host "the updater accepts $(Split-Path $f -Leaf)"
}
if ($Service) {
    $a = [object[]]@([string](Resolve-Path $Service), $app.GetName().Version.Major)
    if (-not $app.GetType('StarMaster.ServiceSetup', $true).GetMethod('GenuineService').Invoke($null, $a)) { throw "The one-time setup would refuse $Service" }
    Write-Host "the setup accepts $(Split-Path $Service -Leaf)"
}
