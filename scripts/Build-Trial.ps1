# Compile a disposable copy. No writes in the game installation or source draft.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$GameRoot,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{32}$')][string]$Session,
    [Parameter(Mandatory)][ValidateRange(1,1000)][int]$Revision,
    [ValidateCount(3,3)][int[]]$From,
    [ValidateCount(3,3)][int[]]$To,
    [switch]$Standalone
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\Dev.ps1"
$root=(Resolve-Path -LiteralPath $GameRoot).Path
$lab=Join-Path $TowerRoot 'src\Tower.Lab\bin\Release\net10.0-windows10.0.19041.0\Tower.Lab.dll'
if (($null -eq $From) -ne ($null -eq $To) -or (!$Standalone -and $null -eq $From)) {
    throw 'Pass both endpoints, or use -Standalone for automatic routing.'
}
$mode=if($Standalone){'standalone'}else{'enclosed'}
Push-Location $TowerRoot
try {
    dotnet $lab compile-trial $root $Session $Revision $mode @From @To
    if ($LASTEXITCODE) {throw 'Trial compilation failed.'}
} finally {Pop-Location}
