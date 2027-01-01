# Build the entire checkout and run the offline regression suite.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Dev.ps1"
Push-Location $TowerRoot
try {
    dotnet restore Tower.slnx --configfile NuGet.Config
    if ($LASTEXITCODE) { throw 'SDK restore failed.' }
    dotnet build Tower.slnx -c Release --no-restore
    if ($LASTEXITCODE) { throw 'Build failed.' }
    dotnet tests/Tower.Checks/bin/Release/net10.0-windows10.0.19041.0/Tower.Checks.dll
    if ($LASTEXITCODE) { throw 'Regression checks failed.' }
} finally {
    Pop-Location
}
