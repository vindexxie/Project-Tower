# Run the locally installed stock GMod tools only on a fresh copy of the demo.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$GameRoot,
    [string]$SavedFixture,
    [ValidatePattern('^[a-f0-9]{12}$')][string]$StudioRun
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Dev.ps1"
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path
$game = Join-Path $GameRoot 'garrysmod'
$bin = Join-Path $GameRoot 'bin'
$lab = Join-Path $TowerRoot 'src\Tower.Lab\bin\Release\net10.0-windows10.0.19041.0\Tower.Lab.dll'
foreach ($required in 'garrysmod\gameinfo.txt','bin\vpk.exe','bin\vbsp.exe','bin\vvis.exe','bin\vrad.exe') {
    if (!(Test-Path -LiteralPath (Join-Path $GameRoot $required) -PathType Leaf)) { throw "Missing $required." }
}
$verify=@('verify')
if ($StudioRun) {
    if($SavedFixture){throw 'Select one build source.'}
    $dir=Join-Path $TowerRoot "artifacts\live\$StudioRun"
    $manifest=Join-Path $dir 'state.json'
    $record=Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    if($record.Id -ne $StudioRun -or $record.Action -notin 'Saved','Generated'){ throw 'Choose a complete saved or generated build.' }
    $SavedFixture=if ($record.Action -eq 'Saved'){Join-Path $dir 'hammer.vmf'}else{Join-Path $dir ("safe-{0}.vmf" -f [int]$record.Stage)}
    $verify=@('verify-plan',$manifest)
}
if ($SavedFixture) { $SavedFixture = (Resolve-Path -LiteralPath $SavedFixture).Path }
& "$PSScriptRoot\Check.ps1"
$run = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8)
$output = New-Item -ItemType Directory -Path (Join-Path $TowerRoot "artifacts\$run")
$map = Join-Path $output.FullName 'gm_tower_room'
Write-Host "Run directory $output"

function Test-TowerArchive([string]$archive, [string[]]$assets) {
    $items = & "$bin\vpk.exe" l (Join-Path $GameRoot $archive)
    if ($LASTEXITCODE) { throw "Could not list $archive" }
    foreach ($item in $assets) {
        if ($items -notcontains $item) { throw "Missing $item in $archive" }
    }
    Write-Host "Verified $($assets.Count) paths in $archive"
}

Push-Location $output.FullName
try {
    $materials = @('concrete/concretefloor001a','concrete/concretewall001a','tile/tilefloor003a',
                   'lights/fluorescentwhite001a','metal/metalwall001a','props/woodcrate001a')
    if ($StudioRun -and $record.Plan.Design) {
        if ($record.Plan.Design.Spaces | Where-Object Relief -gt 0) { $materials += 'nature/grassfloor002a' }
        if ($record.Plan.Design.Spaces | Where-Object Sky -eq $true) { $materials += 'tools/toolsskybox' }
    }
    $models = 'mdl','phy','vvd','dx90.vtx' | ForEach-Object { "models/props_junk/wood_crate001a.$_" }
    $vmt = $materials | ForEach-Object { "materials/$_.vmt" }
    $vtf = $materials | ForEach-Object { "materials/$_.vtf" }
    Test-TowerArchive 'sourceengine\hl2_misc_dir.vpk' ($vmt + $models)
    Test-TowerArchive 'sourceengine\hl2_textures_dir.vpk' $vtf

    if ($SavedFixture) {
        # Only copy a Tower test map into an empty build folder. Never compile beside the input.
        [IO.File]::Copy($SavedFixture, "$map.vmf", $false)
    } else {
        dotnet $lab generate $output.FullName
        if ($LASTEXITCODE) { throw 'Room generation failed.' }
    }
    dotnet $lab @verify "$map.vmf"
    if ($LASTEXITCODE) { throw 'The map does not match the demo fixture.' }

    foreach ($stage in 'vbsp','vvis','vrad') {
        $options = @('-game', $game, "$map.vmf")
        if ($stage -eq 'vrad') { $options = @('-both') + $options }
        $log = & "$bin\$stage.exe" @options 2>&1
        $code = $LASTEXITCODE
        $log | Set-Content -LiteralPath "$stage.log" -Encoding utf8
        $problems = $log | Select-String -Pattern '(?i)\bleaked\b|\berror\b|\bwarning\b|failed|could not|can.t load|unknown light|invalid solid|material .*not found'
        if ($code -ne 0 -or $problems -or (Test-Path -LiteralPath "$map.lin")) {
            throw "$stage failed inspection (exit $code). See $output\$stage.log. $problems"
        }
        if ($stage -eq 'vbsp' -and !(Test-Path -LiteralPath "$map.prt")) { throw 'No portal file.' }
        Write-Host "$stage passed"
    }
    dotnet $lab @verify "$map.vmf" "$map.bsp" | Tee-Object -FilePath 'inspection.log'
    if ($LASTEXITCODE) { throw 'BSP verification failed.' }
    Get-FileHash -LiteralPath "$map.vmf","$map.bsp" | Select-Object Algorithm,Hash,Path |
        ConvertTo-Json | Set-Content -LiteralPath 'checksums.json' -Encoding utf8
    Write-Host "Built $map.bsp"
} finally {
    Pop-Location
}
