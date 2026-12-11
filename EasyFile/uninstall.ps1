# Removes EasyFile completely for the current user:
#   app files, Start menu shortcut, the "EasyFile" scheduled task and every HKCU entry it can create.
# Usage: powershell -ExecutionPolicy Bypass -File .\uninstall.ps1 [-KeepUserData]
#   -KeepUserData keeps %APPDATA%\EasyFile (settings, bookmarks, editor backups).
# Also removes what is still under the old name (NothingFiles) if EasyFile never started after the rename.
param([switch]$KeepUserData)

$ErrorActionPreference = 'Continue'
$appDir = Join-Path $env:LOCALAPPDATA 'EasyFile'
$dataDir = Join-Path $env:APPDATA 'EasyFile'
$exe = Join-Path $appDir 'EasyFile.exe'

# 1. Stop the app.
if (Get-Process EasyFile -ErrorAction SilentlyContinue) {
    if (Test-Path $exe) { Start-Process $exe -ArgumentList '--exit' -Wait -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 800
    Get-Process EasyFile -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

# 1b. Undo "default file manager" exactly (from its backup), if this copy is the one that set it.
if (Test-Path $exe) { Start-Process $exe -ArgumentList '--restore-explorer','--quiet','--if-mine' -Wait -ErrorAction SilentlyContinue }

# 2. Scheduled task.
foreach ($task in 'EasyFile', 'NothingFiles') {
    if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        Write-Host "Removed scheduled task $task."
    }
}

# 3. HKCU entries (context menu verbs and the per-user Run value, if any).
$keys = @(
    'HKCU:\Software\Classes\Directory\shell\EasyFile',
    'HKCU:\Software\Classes\Directory\Background\shell\EasyFile',
    'HKCU:\Software\Classes\Drive\shell\EasyFile',
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\EasyFile',
    'HKCU:\Software\Classes\Directory\shell\NothingFiles',
    'HKCU:\Software\Classes\Directory\Background\shell\NothingFiles',
    'HKCU:\Software\Classes\Drive\shell\NothingFiles',
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NothingFiles'
)
foreach ($k in $keys) {
    if (Test-Path $k) { Remove-Item $k -Recurse -Force; Write-Host "Removed $k" }
}
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
foreach ($value in 'EasyFile', 'NothingFiles') {
    if ((Get-ItemProperty $run -ErrorAction SilentlyContinue).PSObject.Properties.Name -contains $value) {
        Remove-ItemProperty $run -Name $value; Write-Host "Removed Run entry $value."
    }
}

# 4. Start menu shortcut.
foreach ($name in 'EasyFile.lnk', 'NothingFiles.lnk') {
    $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) $name
    if (Test-Path $lnk) { Remove-Item $lnk -Force }
}
# An install from before the rename.
$oldAppDir = Join-Path $env:LOCALAPPDATA 'NothingFiles'
if (Test-Path $oldAppDir) { Remove-Item $oldAppDir -Recurse -Force; Write-Host "Removed $oldAppDir" }

# 5. Files. If this script lives in the app folder, delete it after we exit.
$here = $PSScriptRoot
if (Test-Path $appDir) {
    if ($here -and ($here.TrimEnd('\') -ieq $appDir.TrimEnd('\'))) {
        Get-ChildItem $appDir | Where-Object { $_.Name -ne 'uninstall.ps1' } | Remove-Item -Recurse -Force
        Start-Process cmd.exe -ArgumentList "/c timeout /t 2 >nul & rmdir /s /q `"$appDir`"" -WindowStyle Hidden
    } else {
        Remove-Item $appDir -Recurse -Force
    }
    Write-Host "Removed $appDir"
}
foreach ($d in $dataDir, (Join-Path $env:APPDATA 'NothingFiles')) {
    if (-not $KeepUserData -and (Test-Path $d)) {
        Remove-Item $d -Recurse -Force
        Write-Host "Removed $d"
    }
}

Write-Host 'EasyFile is uninstalled.' -ForegroundColor Green
