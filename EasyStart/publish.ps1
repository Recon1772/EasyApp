<#
.SYNOPSIS
  Builds EasyStart as a single-file exe that runs on the installed .NET 10 Desktop Runtime:
  .\publish\EasyStart.exe
#>
[CmdletBinding()]
param([string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'EasyStart.csproj'
$out  = Join-Path $root 'publish'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue) -or -not (dotnet --list-sdks | Select-String '^1[0-9]\.')) {
    Write-Host 'The .NET 10 (or newer) SDK is required. Install it with:' -ForegroundColor Yellow
    Write-Host '  winget install Microsoft.DotNet.SDK.10'
    exit 1
}

# Refuse to overwrite a running copy.
$running = Get-Process EasyStart -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$out*" }
if ($running) { Write-Host 'Close the EasyStart running from .\publish first (tray > Exit).' -ForegroundColor Yellow; exit 1 }

if (Test-Path $out) { Remove-Item $out -Recurse -Force }

# Uses the shared .NET 10 Desktop Runtime instead of bundling one (install.ps1 checks for it).
# Measured 2026-12-02 against the old self-contained compressed exe: 5.4 MB instead of 72.9 MB,
# about half the private memory (compressed bundles are unpacked into RAM) and faster startup.
# Trimming crashes WPF, and ReadyToRun made this build fail to start, so neither is used.
dotnet publish $proj -c $Configuration -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -p:DebugType=none `
    -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

# Bundled plugins go in .\publish\plugins\<id> (single-file exe + plugin.json each).
$colour = Join-Path $out 'plugins\colour'
dotnet publish (Join-Path $root '..\plugins\colour\ColourPlugin.csproj') -c $Configuration -r win-x64 --self-contained false `
    -p:PublishSingleFile=true `
    -p:DebugType=none `
    -o $colour
if ($LASTEXITCODE -ne 0) { throw "colour plugin publish failed ($LASTEXITCODE)" }

Copy-Item (Join-Path $root 'README.md') $out -ErrorAction SilentlyContinue
$exe = Get-Item (Join-Path $out 'EasyStart.exe')
Write-Host ("Published {0} ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB)) -ForegroundColor Green
