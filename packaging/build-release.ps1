<#
.SYNOPSIS
  Builds the release files into .\artifacts (repo root): installer, portable zip, SHA256SUMS.txt
  and filled-in winget manifests. Used by .github/workflows/release.yml and runnable locally.

.DESCRIPTION
  1. Publishes both single-file exes (EasyStart\publish.ps1, EasyFile\publish.ps1).
  2. Signs them if EASYAPP_SIGN_COMMAND is set (see "Code signing" in README.md).
  3. EasyStart-<v>-portable.zip: both exes + portable.txt + uninstall.ps1.
  4. EasyStart-<v>-setup.exe: Inno Setup 6 (packaging\EasyStart.iss), signed the same way.
  5. SHA256SUMS.txt and artifacts\winget\*.yaml from packaging\winget\*.yaml.

  Needs the .NET 10 SDK and Inno Setup 6 (winget install JRSoftware.InnoSetup).

.PARAMETER Version
  Defaults to <Version> in EasyStart\EasyStart.csproj.
#>
[CmdletBinding()]
param([string]$Version)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$out = Join-Path $repo 'artifacts'

if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $repo 'EasyStart\EasyStart.csproj') -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw "Not a version: '$Version'" }

# Optional code signing: a command line that signs the file path appended to it, for example
#   signtool sign /fd sha256 /tr http://timestamp.acs.microsoft.com /td sha256 /dlib <Azure.CodeSigning.Dlib.dll> /dmdf <metadata.json>
$sign = $env:EASYAPP_SIGN_COMMAND
function Invoke-Sign([string]$file) {
    if (-not $sign) { return }
    Write-Host "Signing $file"
    & cmd.exe /c "$sign `"$file`""
    if ($LASTEXITCODE -ne 0) { throw "Signing failed for $file ($LASTEXITCODE)" }
}

function Find-Iscc {
    $candidates = @($env:ISCC,
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'))
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    throw 'Inno Setup 6 not found. Install it with: winget install JRSoftware.InnoSetup'
}
$iscc = Find-Iscc

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$stage = Join-Path $out 'stage'
New-Item -ItemType Directory -Force $stage | Out-Null

# 1-2. Exes
foreach ($app in 'EasyStart', 'EasyFile') {
    & (Join-Path $repo "$app\publish.ps1")
    if ($LASTEXITCODE) { throw "$app publish failed" }
    Copy-Item (Join-Path $repo "$app\publish\$app.exe") $stage
    Invoke-Sign (Join-Path $stage "$app.exe")
}
# Bundled plugins (published by EasyStart\publish.ps1).
Copy-Item (Join-Path $repo 'EasyStart\publish\plugins') (Join-Path $stage 'plugins') -Recurse
Get-ChildItem (Join-Path $stage 'plugins') -Recurse -Filter *.exe | ForEach-Object { Invoke-Sign $_.FullName }

# 3. Portable zip
$portable = Join-Path $out 'portable'
New-Item -ItemType Directory -Force $portable | Out-Null
Copy-Item (Join-Path $stage '*.exe') $portable
Copy-Item (Join-Path $stage 'plugins') (Join-Path $portable 'plugins') -Recurse
Copy-Item (Join-Path $PSScriptRoot 'portable.txt') $portable
# Undoes this copy's changes to the PC (logon task, context menu, links, Icon Studio icons); see README "Uninstall".
Copy-Item (Join-Path $repo 'EasyStart\uninstall.ps1') $portable
$zip = Join-Path $out "EasyStart-$Version-portable.zip"
Compress-Archive -Path (Join-Path $portable '*') -DestinationPath $zip

# 4. Installer
$isccArgs = @("/DAppVersion=$Version", "/DSourceDir=$stage", "/O$out", '/Q')
if ($sign) { $isccArgs += @('/DSign', "/Seasyappsign=$sign `$f") }
& $iscc @isccArgs (Join-Path $PSScriptRoot 'EasyStart.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
$setup = Join-Path $out "EasyStart-$Version-setup.exe"

# 5. Hashes and winget manifests
$files = @($setup, $zip)
$hashes = $files | ForEach-Object { [pscustomobject]@{ Name = Split-Path $_ -Leaf; Hash = (Get-FileHash $_ -Algorithm SHA256).Hash } }
($hashes | ForEach-Object { "$($_.Hash)  $($_.Name)" }) -join "`n" | Set-Content (Join-Path $out 'SHA256SUMS.txt') -Encoding ascii

$winget = Join-Path $out 'winget'
New-Item -ItemType Directory -Force $winget | Out-Null
$setupHash = $hashes[0].Hash
foreach ($t in Get-ChildItem (Join-Path $PSScriptRoot 'winget') -Filter *.yaml) {
    $text = [IO.File]::ReadAllText($t.FullName).Replace('{{VERSION}}', $Version).Replace('{{SHA256}}', $setupHash)
    [IO.File]::WriteAllText((Join-Path $winget $t.Name), $text, (New-Object Text.UTF8Encoding $false))
}

Remove-Item $portable -Recurse -Force
Write-Host ''
Write-Host "Release files for v$Version in $out" -ForegroundColor Green
$hashes | Format-Table -AutoSize | Out-String | Write-Host
