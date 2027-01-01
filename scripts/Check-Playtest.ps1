# Recheck recorded starter reports without launching or interacting with a game.
param(
    [Parameter(Mandatory)][ValidatePattern('^\d{8}-\d{6}-[a-f0-9]{8}$')][string]$Build,
    [Parameter(Mandatory)][ValidatePattern('^gm_tower_[a-f0-9]{10}$')][string]$Map
)
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot "..\artifacts\$Build"
function Read-TowerReport([string]$Side) {
    $file=Join-Path $folder ($Map+'_'+$Side+'.json')
    if ((Get-Item -LiteralPath $file).Length -gt 65536) {throw 'Oversized playtest report.'}
    $data=Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if ($data.map -cne $Map) {throw 'Wrong test map.'}
    return $data
}
$server=Read-TowerReport server
$client=Read-TowerReport client
$route=$server.route
if (($route.mins -join ',') -ne '-16,-16,0' -or ($route.maxs -join ',') -ne '16,16,72' -or
    $route.clear -ne 3 -or $route.supported -ne 4 -or $route.wall -ne $true -or $route.obstruction) {
    throw 'Standing hull route, floor support or blocking wall check failed.'
}
if (!$server.alive -or !$server.grounded -or !$server.pulse -or !$server.crate -or
    $server.moved -lt 1 -or $server.crateMoved -lt 1 -or $client.light.Count -ne 4) {
    throw 'Playtest motion or light checks failed.'
}
foreach ($rgb in $client.light) {
    if ($rgb.Count -ne 3 -or ($rgb | Measure-Object -Sum).Sum -le 0) {throw 'Invalid or zero light sample.'}
}
Write-Output "Verified recorded starter reports for $Map."
