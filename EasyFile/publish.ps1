# Builds a single-file EasyFile.exe (runs on the installed .NET 10 Desktop Runtime) into .\publish
# Usage: powershell -ExecutionPolicy Bypass -File .\publish.ps1 [-Configuration Release]
param([string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'publish'
$proj = Join-Path $root 'EasyFile.csproj'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Host 'The .NET SDK was not found. Install it with:' -ForegroundColor Red
    Write-Host '  winget install Microsoft.DotNet.SDK.10'
    exit 1
}
$sdks = & dotnet --list-sdks
if (-not ($sdks | Where-Object { $_ -match '^1[0-9]\.' })) {
    Write-Host 'A .NET 10 (or newer) SDK is required. Install it with:' -ForegroundColor Red
    Write-Host '  winget install Microsoft.DotNet.SDK.10'
    exit 1
}

if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# Uses the shared .NET 10 Desktop Runtime instead of bundling one (install.ps1 checks for it):
# a much smaller exe and less RAM than a compressed self-contained bundle.
& dotnet publish $proj -c $Configuration -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false `
    -o $out
if ($LASTEXITCODE -ne 0) { Write-Host 'Publish failed.' -ForegroundColor Red; exit $LASTEXITCODE }

Copy-Item (Join-Path $root 'uninstall.ps1') $out -Force
$exe = Join-Path $out 'EasyFile.exe'
$mb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "Published $exe ($mb MB)" -ForegroundColor Green
