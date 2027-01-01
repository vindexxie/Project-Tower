# Dot-source from the checkout to prefer its private SDK when installed.
$TowerRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_HOME = Join-Path $TowerRoot '.local'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$localSdk = Join-Path $TowerRoot '.tools\dotnet'
if (Test-Path -LiteralPath "$localSdk\dotnet.exe") {
    $env:DOTNET_ROOT = $localSdk
    if (($env:PATH -split ';') -notcontains $localSdk) {
        $env:PATH = "$localSdk;$env:PATH"
    }
}
