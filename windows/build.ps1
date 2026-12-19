$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$winDir = $PSScriptRoot
$distDir = Join-Path $root "dist\windows"

Write-Host "==> Running Windows automated tests..." -ForegroundColor Cyan
dotnet run --project (Join-Path $winDir "URHomeProxy.Tests\URHomeProxy.Tests.csproj") -c Release
if ($LASTEXITCODE -ne 0) { throw "Tests failed!" }

Write-Host "==> Publishing Windows x64 executable..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
dotnet publish (Join-Path $winDir "URHomeProxy\URHomeProxy.csproj") `
    -c Release `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $distDir
if ($LASTEXITCODE -ne 0) { throw "Publish failed!" }

Write-Host "==> Build complete! Output: $distDir\URHomeProxy.exe" -ForegroundColor Green
