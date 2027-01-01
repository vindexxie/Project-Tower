# Host-only single-player check for a sealed TrialBuild. Never accepts a map path or Lua from a provider.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$GameRoot,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]{8}-[0-9]{6}-[a-f0-9]{8}$')][string]$Build,
    [switch]$CloseAfterTest
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\Dev.ps1"
$game=Join-Path $GameRoot 'garrysmod'
$exe=(Resolve-Path -LiteralPath "$GameRoot\gmod.exe").Path
$dir=Join-Path $TowerRoot "artifacts\$Build"
$lab=Join-Path $TowerRoot 'artifacts\CLI\Tower.Lab.dll'
function Assert-TowerNoGame {
    if(Get-Process -Name gmod,hl2 -ErrorAction SilentlyContinue){throw 'An existing game must be left alone.'}
}
Assert-TowerNoGame
Push-Location $TowerRoot
try {
    $verified=dotnet $lab verify-trial $Build
    if($LASTEXITCODE){throw 'Trial verification failed.'}
    $receipt=$verified|ConvertFrom-Json
} finally {Pop-Location}
if($receipt.build -cne $Build){throw 'Wrong build.'}
function Format-TowerVector($Point) {
    $values=@([int]$Point.X,[int]$Point.Y,[int]$Point.Z)
    if($values.Where({$_ -lt -8192 -or $_ -gt 8192}).Count){throw 'Out of range.'}
    return $values -join ','
}
$id='gm_tower_'+[guid]::NewGuid().ToString('N').Substring(0,12)
$target=Join-Path $game "maps\$id.bsp"
$lua=Join-Path $game "lua\autorun\$id.lua"
$template=Get-Content -LiteralPath "$PSScriptRoot\Playtest-Trial.lua" -Raw
$walk=$receipt.spec.Walk
if ($walk) {
    $template=Get-Content -LiteralPath "$PSScriptRoot\Walk-Trial.lua" -Raw
    $samples=($walk.Samples | ForEach-Object { 'Vector('+(Format-TowerVector $_)+')' }) -join ','
    $corners=($walk.Corners | ForEach-Object { [int]$_ + 1 }) -join ','
    $template=$template.Replace('TOWER_SAMPLES',$samples).Replace('TOWER_CORNERS',$corners)
}
$scriptBytes=[Text.Encoding]::ASCII.GetBytes($template.Replace('TOWER_TRIAL_MAP',$id).Replace('TOWER_FROM',(Format-TowerVector $receipt.spec.Start)).Replace('TOWER_TO',(Format-TowerVector $receipt.spec.End)))
$hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($scriptBytes))
if ($CloseAfterTest) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TrialActivity {
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref Input i);
    [StructLayout(LayoutKind.Sequential)] struct Input {public uint size,time;}
    public static uint Last(){Input i=new(){size=8}; if(!GetLastInputInfo(ref i))throw new Exception();return i.time;}
}
'@
}
Assert-TowerNoGame
[IO.File]::Copy("$dir\trial.bsp",$target,$false)
if((Get-FileHash -LiteralPath $target).Hash -cne $receipt.bsp){throw 'Installed trial changed.'}
$stream=[IO.File]::Open($lua,'CreateNew','Write','None')
try { $stream.Write($scriptBytes) } finally { $stream.Dispose() }
try {
    Assert-TowerNoGame
    if ((Get-FileHash -LiteralPath $lua).Hash -cne $hash) {throw 'Trial script changed.'}
    if ($CloseAfterTest) {$inputStamp=[TrialActivity]::Last()}
    $p=Start-Process -FilePath $exe -WorkingDirectory $GameRoot -ArgumentList "-noaddons -noworkshop -novid -nosound +maxplayers 1 +gamemode sandbox +map $id" -PassThru
    Write-Host "Launched $id in process $($p.Id)"
    $until=[datetime]::UtcNow.AddSeconds(330)
    $reports=@{}
    do {
        Start-Sleep -Seconds 2
        foreach($side in 'server','client'){
            $name=$id+'_'+$side+'.json'
            $file=Join-Path $game "data\$name"
            if(!$reports[$side] -and (Test-Path -LiteralPath $file)){
                [IO.File]::Copy($file,"$dir\$name",$false)
                $data=Get-Content -Raw -LiteralPath "$dir\$name" | ConvertFrom-Json
                if($data.map -cne $id){throw 'Unexpected report.'}
                $reports[$side]=$data
                Write-Host "Received $side report for $id"
            }
        }
    } until ($reports.Count -eq 2 -or [datetime]::UtcNow -ge $until)
    if($reports.Count -ne 2){throw 'Incomplete reports. Inspect game.'}
    if ($walk) {
        foreach ($index in 1..4) {
            $view=$id+"_view$index.jpg"
            $source=Join-Path $game "data\$view"
            if (Test-Path -LiteralPath $source) {
                [IO.File]::Copy($source,"$dir\$view",$false)
            }
        }
    }
    Push-Location $TowerRoot
    try {
        dotnet $lab record-game $Build $id
        if($LASTEXITCODE){throw 'Game checks failed. Inspect the local reports.'}
    } finally {Pop-Location}
    $s=$reports.server
    if (!$s.alive -or !$s.grounded -or $null -eq $s.distance -or $s.distance -gt 8 -or
        ($s.mins -join ',') -ne '-16,-16,0' -or ($s.maxs -join ',') -ne '16,16,72' -or
        !$s.forward -or !$s.reverse -or (!$walk -and $s.supported -ne 9)){throw 'Spawn or route check failed.'}
    if($reports.client.light.Count -ne 5){throw 'Missing light samples.'}
    foreach($rgb in $reports.client.light){
        if($rgb.Count -ne 3 -or ($rgb|Measure-Object -Sum).Sum -le 0){throw 'Missing or dark sample.'}
    }
    Write-Host "Verified $id"
    if ($CloseAfterTest) {
        $launchId=$p.Id
        $owners=@(Get-CimInstance Win32_Process -Filter "Name='gmod.exe'" | Where-Object {
            ($_.ParentProcessId -eq $launchId -or $_.ProcessId -eq $launchId) -and
            $_.CommandLine -match "\+map $id( |$)" -and
            $_.ExecutablePath -in @($exe,"$GameRoot\bin\win64\gmod.exe")
        })
        if($owners.Count -ne 1){Write-Warning 'Uncertain process identity. No close request.';return}
        $owner=Get-Process -Id $owners[0].ProcessId
        if ($owner.HasExited -or !$owner.Responding -or $owner.Path -ne $owners[0].ExecutablePath -or
            $owner.MainWindowTitle -ne "Garry's Mod (64-bit)" -or
            $owner.MainWindowHandle -eq 0 -or [TrialActivity]::Last() -ne $inputStamp){
            Write-Warning 'Desktop input or uncertain game identity. Leaving session open.'
        } elseif (!$owner.CloseMainWindow() -or !$owner.WaitForExit(15000)){
            Write-Warning 'Normal closure not confirmed. No further action.'
        } else {Write-Host 'Test process exited normally.'}
    }
} finally {
    if ((Test-Path -LiteralPath $lua) -and (Get-FileHash -LiteralPath $lua).Hash -ceq $hash) {
        Remove-Item -LiteralPath $lua
    }
}
