# Runs the updater's own signature check (Signing.VerifyOwnerSigned, from the given StarMaster.exe) on signed files.
#   powershell -File tests\signature.ps1 -Checker StarMaster.exe -Files dist\StarMaster-Setup.exe
param([Parameter(Mandatory)][string]$Checker, [Parameter(Mandatory)][string[]]$Files)
$ErrorActionPreference = 'Stop'
# from bytes, so the exe isn't locked afterwards
$check = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path $Checker))).GetType('StarMaster.Signing', $true).GetMethod('VerifyOwnerSigned')
foreach ($f in $Files) {
    $a = [object[]]@([string](Resolve-Path $f), $null, $null)
    if (-not $check.Invoke($null, $a)) { throw "The updater would refuse $f : $($a[1])" }
    Write-Host "the updater accepts $(Split-Path $f -Leaf)"
}
