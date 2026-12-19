$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$winDir = $PSScriptRoot
$distDir = Join-Path $root "dist\windows"

Write-Host "==> Running Windows automated tests..." -ForegroundColor Cyan
dotnet run --project (Join-Path $winDir "URHomeProxy.Tests\URHomeProxy.Tests.csproj") -c Release
if ($LASTEXITCODE -ne 0) { throw "Tests failed!" }

Write-Host "==> Publishing self-contained single-file Windows x64 executable..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
Get-ChildItem -Path $distDir -Exclude "启动说明.txt" | Remove-Item -Force -Recurse -ErrorAction SilentlyContinue

dotnet publish (Join-Path $winDir "URHomeProxy\URHomeProxy.csproj") `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $distDir
if ($LASTEXITCODE -ne 0) { throw "Publish failed!" }

Get-ChildItem -Path $distDir -Filter "*.pdb" | Remove-Item -Force -ErrorAction SilentlyContinue
Write-Host "==> Build complete! Standalone single-file output: $distDir\URHomeProxy.exe" -ForegroundColor Green
