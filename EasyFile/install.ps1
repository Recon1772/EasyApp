# Installs EasyFile for the current user (no admin rights needed).
#   - copies .\publish\* to %LOCALAPPDATA%\EasyFile
#   - adds a Start menu shortcut
#   - optionally registers a "start at login" task (-StartAtLogin, or answer the prompt)
#   - launches the app
# Usage: powershell -ExecutionPolicy Bypass -File .\install.ps1 [-StartAtLogin] [-NoPrompt]
param([switch]$StartAtLogin, [switch]$NoPrompt)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src = Join-Path $root 'publish'
$dest = Join-Path $env:LOCALAPPDATA 'EasyFile'
$exe = Join-Path $dest 'EasyFile.exe'

if (-not (Test-Path (Join-Path $src 'EasyFile.exe'))) {
    Write-Host 'publish\EasyFile.exe not found - building it first...'
    & (Join-Path $root 'publish.ps1')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

# The exe runs on the shared .NET 10 Desktop Runtime rather than carrying its own copy.
if (-not (Get-ChildItem (Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App') -Directory -Filter '10.*' -ErrorAction SilentlyContinue)) {
    Write-Host 'EasyFile needs the .NET 10 Desktop Runtime (x64). Install it with:' -ForegroundColor Yellow
    Write-Host '  winget install Microsoft.DotNet.DesktopRuntime.10'
    exit 1
}

# Ask a running copy to quit so its files can be replaced.
if (Get-Process EasyFile -ErrorAction SilentlyContinue) {
    if (Test-Path $exe) { Start-Process $exe -ArgumentList '--exit' -Wait -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 800
    Get-Process EasyFile -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force
}

New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $src '*') $dest -Recurse -Force
Copy-Item (Join-Path $root 'uninstall.ps1') $dest -Force
Write-Host "Installed to $dest" -ForegroundColor Green

# Start menu shortcut (per user).
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'EasyFile.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk)
$s.TargetPath = $exe
$s.WorkingDirectory = $dest
$s.Description = 'EasyFile file manager'
$s.Save()

# Entry in Settings > Apps > Installed apps and Control Panel > Programs and Features (per user, no admin).
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\EasyFile'
$exeInfo = (Get-Item $exe).VersionInfo
$uninstallCmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$dest\uninstall.ps1`""
$sizeKb = [int]((Get-ChildItem $dest -File -Recurse | Measure-Object Length -Sum).Sum / 1KB)
New-Item -Path $uninstallKey -Force | Out-Null
$values = @{
    DisplayName          = 'EasyFile'
    DisplayVersion       = "$($exeInfo.FileMajorPart).$($exeInfo.FileMinorPart).$($exeInfo.FileBuildPart)"
    Publisher            = 'EasyStart'
    DisplayIcon          = $exe
    InstallLocation      = $dest
    UninstallString      = $uninstallCmd
    QuietUninstallString = $uninstallCmd
}
foreach ($k in $values.Keys) { New-ItemProperty $uninstallKey -Name $k -Value $values[$k] -PropertyType String -Force | Out-Null }
foreach ($k in 'NoModify', 'NoRepair') { New-ItemProperty $uninstallKey -Name $k -Value 1 -PropertyType DWord -Force | Out-Null }
New-ItemProperty $uninstallKey -Name EstimatedSize -Value $sizeKb -PropertyType DWord -Force | Out-Null

if (-not $StartAtLogin -and -not $NoPrompt) {
    $a = Read-Host 'Start EasyFile in the tray when you sign in? [y/N]'
    $StartAtLogin = $a -match '^(y|yes)$'
}
if ($StartAtLogin) {
    $action = New-ScheduledTaskAction -Execute $exe -Argument '--tray'
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit 0
    Register-ScheduledTask -TaskName 'EasyFile' -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
    Write-Host 'Start-at-login task registered (remove it in Settings or with uninstall.ps1).'
}

Start-Process $exe
