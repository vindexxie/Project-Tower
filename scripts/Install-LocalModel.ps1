# Optional project-local inference tools for x64 Windows. Nothing is added to PATH.
$ErrorActionPreference='Stop'
$dest = Join-Path (Split-Path -Parent $PSScriptRoot) '.tools\inference'
New-Item -ItemType Directory -Path $dest -Force | Out-Null
function Get-TowerDependency([string]$Url,[string]$File,[string]$Hash) {
    $path = Join-Path $dest $File
    if (!(Test-Path -LiteralPath $path)) {
        $temp = Join-Path $dest ([guid]::NewGuid().ToString() + '.part')
        Invoke-WebRequest -Uri $Url -OutFile $temp
        if ((Get-FileHash -LiteralPath $temp).Hash -ne $Hash) {throw "Checksum mismatch for $File"}
        [IO.File]::Move($temp,$path)
    }
    if ((Get-FileHash -LiteralPath $path).Hash -ne $Hash) {throw "Changed $File"}
    Write-Host "Verified $File"
}
Get-TowerDependency 'https://github.com/ggml-org/llama.cpp/releases/download/b13843/llama-b13843-bin-win-cpu-x64.zip' 'llama.zip' '28866daeadd8508dff816b058c3fbe5767b2851a679dd26b546adf6886b44d43'
if (!(Test-Path -LiteralPath "$dest\cpu")) { Expand-Archive -LiteralPath "$dest\llama.zip" -DestinationPath "$dest\cpu" }
Get-TowerDependency 'https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf' 'qwen.gguf' '74a4da8c9fdbcd15bd1f6d01d621410d31c6fc00986f5eb687824e7b93d7a9db'
