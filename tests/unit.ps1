# Builds and runs the unit tests without a release build: no signing, no installer.   .\tests\unit.ps1
$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    # the source list comes from the release build's own test step, so the two can't drift apart
    $build = Get-Content 'build-installer.ps1' -Raw
    $call = [regex]::Match($build, '(?m)^& \$csc (.*/out:dist\\StarMaster\.Tests\.exe .*)$'); $mcp = [regex]::Match($build, '(?m)^\$mcpSrc = (.*)$')
    if (-not ($call.Success -and $mcp.Success)) { throw 'The test build in build-installer.ps1 was not found' }
    $list = [regex]::Matches($mcp.Groups[1].Value, "'([^']+)'") | ForEach-Object { $_.Groups[1].Value }
    $cscArgs = $call.Groups[1].Value.Trim().Replace('$mcpSrc', $list -join ' ') -split '\s+'
    New-Item -ItemType Directory -Force dist | Out-Null
    & (Join-Path $PSScriptRoot 'build-service.ps1')   # the service itself: the tests look at its version info
    & $csc @cscArgs /nowarn:0649
    if ($LASTEXITCODE -ne 0) { throw 'csc failed (unit tests)' }
    & dist\StarMaster.Tests.exe
    exit $LASTEXITCODE
} finally { Pop-Location }
