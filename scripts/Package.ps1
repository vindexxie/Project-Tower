# Local, checkout-relative developer package. No installers or publication.
$ErrorActionPreference='Stop'
. "$PSScriptRoot\Dev.ps1"
Push-Location $TowerRoot
try {
    & "$PSScriptRoot\Check.ps1"
    foreach($project in 'Tower.Desktop','Tower.Lab') {
        $out=if($project -eq 'Tower.Desktop'){'artifacts/Borealis11'}else{'artifacts/CLI'}
        dotnet publish "src/$project" -c Release --no-restore -o $out
        if ($LASTEXITCODE) {throw "Failed to package $project. Close the corresponding Tower app before rebuilding."}
    }
    Join-Path $PSHOME 'pwsh.exe' | Set-Content -LiteralPath 'artifacts/Borealis11/pwsh.txt' -Encoding utf8
    $config=@{mcpServers=@{tower=@{command=(Join-Path $TowerRoot 'artifacts\CLI\Tower.Lab.exe');args=@('mcp');cwd=$TowerRoot}}}
    $config | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath 'artifacts/tower-mcp.json' -Encoding utf8
} finally { Pop-Location }
