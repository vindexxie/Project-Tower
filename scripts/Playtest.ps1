# Local developer test only. Launches a separate single-player session.
param([Parameter(Mandatory)][string]$GameRoot,[Parameter(Mandatory)][string]$Build)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\Dev.ps1"
if (Get-Process -Name gmod,hl2 -ErrorAction SilentlyContinue) { throw 'A game is already running.' }
if ($Build -notmatch '^\d{8}-\d{6}-[a-f0-9]{8}$') { throw 'Choose a Tower compilation folder name.' }
$folder=Join-Path $TowerRoot "artifacts\$Build"
$game=Join-Path $GameRoot 'garrysmod'
$id="gm_tower_"+[guid]::NewGuid().ToString('N').Substring(0,10)
$lua=Join-Path $game "lua\autorun\$id.lua"
$map=Join-Path $game "maps\$id.bsp"
$lab=Join-Path $TowerRoot 'src\Tower.Lab\bin\Release\net10.0-windows10.0.19041.0\Tower.Lab.dll'
dotnet $lab verify "$folder\gm_tower_room.vmf" "$folder\gm_tower_room.bsp"
if ($LASTEXITCODE) {throw 'Map check failed.'}
$manifest = @(Get-Content "$folder\checksums.json" -Raw | ConvertFrom-Json)
if ($manifest.Count -ne 2 -or @($manifest.Path | ForEach-Object {Split-Path $_ -Leaf} | Sort-Object -Unique).Count -ne 2) {throw 'Expected a VMF and BSP checksum.'}
foreach ($file in $manifest) {
    $name=Split-Path $file.Path -Leaf
    if ($name -notin @('gm_tower_room.vmf','gm_tower_room.bsp') -or (Get-FileHash "$folder\$name").Hash -ne $file.Hash) {throw 'Build changed.'}
}
if (Get-Process -Name gmod,hl2 -ErrorAction SilentlyContinue) { throw 'A game started during verification.' }
[IO.File]::Copy("$folder\gm_tower_room.bsp",$map,$false)
if ((Get-FileHash -LiteralPath $map).Hash -ne ($manifest | Where-Object Path -like '*.bsp').Hash) {throw 'Installed test map changed.'}
$bytes=[Text.Encoding]::ASCII.GetBytes((Get-Content "$PSScriptRoot\Playtest.lua" -Raw).Replace('TOWER_TEST_MAP',$id))
$stream=[IO.File]::Open($lua,'CreateNew','Write','None')
try { $stream.Write($bytes) } finally { $stream.Dispose() }
try {
    Write-Host "Launching $id"
    if (Get-Process -Name gmod,hl2 -ErrorAction SilentlyContinue) { throw 'A game started before launch.' }
    $proc=Start-Process -FilePath "$GameRoot\gmod.exe" -WorkingDirectory $GameRoot -ArgumentList "-noaddons -noworkshop -novid -nosound +maxplayers 1 +gamemode sandbox +map $id" -PassThru
    $end=[datetime]::UtcNow.AddSeconds(240)
    $found=@{}
    do {
        Start-Sleep -Seconds 2
        foreach ($side in 'client','server'){
            $name=$id+'_'+$side+'.json'
            $path=Join-Path $game "data\$name"
            if (!$found[$side] -and (Test-Path -LiteralPath $path)){
                $data=Get-Content -Raw -LiteralPath $path | ConvertFrom-Json
                if ($data.map -ne $id) {throw 'Unexpected game data.'}
                [IO.File]::Copy($path,(Join-Path $folder $name),$false)
                $found[$side]=$data
                $data | ConvertTo-Json -Depth 5 -Compress
            }
        }
    } until ($found.Count -eq 2 -or [datetime]::UtcNow -ge $end)
    if ($found.Count -ne 2) {throw 'Incomplete playtest reports. Inspect the game.'}
    & "$PSScriptRoot\Check-Playtest.ps1" -Build $Build -Map $id
} finally {
    # Remove only this invocation's unmodified temporary script. Leave the map and running game alone.
    if ((Test-Path -LiteralPath $lua) -and (Get-FileHash -LiteralPath $lua).Hash -eq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))) {
        Remove-Item -LiteralPath $lua
    }
}
