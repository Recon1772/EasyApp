<#
.SYNOPSIS
  Removes EasyStart (and the EasyFile inside it) and undoes everything it changed on this PC.

.DESCRIPTION
  EasyStart never modifies the Windows Start menu, explorer.exe,
  StartMenuExperienceHost or any Start-menu registry key; Win+E is taken over only
  while it runs. What it can leave behind, and this script removes:
    - the "EasyStart" logon task (and EasyFile's own "EasyFile" task)
    - the "Open in EasyFile" context-menu entries and EasyFile's Run value
    - the easystart:// and easyfile:// links (Settings > Plugins)
    - "default file manager" entries left by versions before 2.19.0 (put back from their backup)
    - icons changed with Icon Studio (restored first)
  Entries that point at another copy (for example a separate EasyFile install) are left alone.

  Installed copy (%LOCALAPPDATA%\EasyStart): also removes the program files and,
  unless -KeepUserData is given, the settings (%APPDATA%\EasyStart, %APPDATA%\EasyFile)
  and logs (%LOCALAPPDATA%\EasyApp). Your notes are first copied to
  Documents\EasyStart-notes-backup.txt.

  Anything still under the names from before the rename (NothingStart, NothingFiles,
  %LOCALAPPDATA%\Nothing) is removed the same way, in case the apps never started after the update.

  Portable copy (this script next to portable.txt): undoes the changes above for this
  folder's exes and leaves the folder itself; delete it afterwards.

  If some Icon Studio icons cannot be restored, %LOCALAPPDATA%\EasyStart is kept
  (the patched icons still use it) so you can retry; -KeepPatchedIcons skips the
  restore on purpose and also keeps it.

  Run: powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
#>
[CmdletBinding()]
param([switch]$KeepUserData, [switch]$KeepPatchedIcons)

$ErrorActionPreference = 'Stop'
$TaskName = 'EasyStart'
$portable = $PSScriptRoot -and (Test-Path (Join-Path $PSScriptRoot 'portable.txt'))
$appDir   = if ($portable) { $PSScriptRoot } else { Join-Path $env:LOCALAPPDATA 'EasyStart' }
$dataDir  = Join-Path $env:APPDATA 'EasyStart'
$exePath  = Join-Path $appDir 'EasyStart.exe'
$filesExe = Join-Path $appDir 'EasyFile.exe'
$iconDir  = Join-Path $env:LOCALAPPDATA 'EasyStart\IconStudio'  # per PC, also in portable mode
# Before the rename: install.ps1 copies lived here, and Icon Studio's older patched icons still do.
$oldAppDir   = Join-Path $env:LOCALAPPDATA 'NothingStart'
$previousDir = Join-Path $oldAppDir 'IconStudio'

# True when $text (a command line, a task action) points into this copy's folder (or, installed, its old folder).
$ourPrefixes = @($appDir.TrimEnd('\').ToLowerInvariant() + '\')
if (-not $portable) { $ourPrefixes += $oldAppDir.ToLowerInvariant() + '\' }
function Test-Ours([string]$text) {
    if (-not $text) { return $false }
    foreach ($p in $ourPrefixes) { if ($text.ToLowerInvariant().Contains($p)) { return $true } }
    return $false
}

function Remove-TaskIfOurs([string]$name, [bool]$always) {
    $task = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
    if (-not $task) { return }
    if (-not $always -and -not (Test-Ours (($task.Actions | ForEach-Object { $_.Execute }) -join ' '))) { return }
    try {
        Unregister-ScheduledTask -TaskName $name -Confirm:$false
    } catch {
        # A task made elevated (versions before 2.13.0) needs admin to delete.
        Write-Host "Removing the logon task '$name' needs administrator rights (approve the UAC prompt)..."
        $p = Start-Process schtasks.exe -ArgumentList "/delete /tn `"$name`" /f" -Verb RunAs -Wait -PassThru -WindowStyle Hidden
        if ($p.ExitCode -ne 0) { Write-Warning "Could not remove task '$name'. Delete it in Task Scheduler."; return }
    }
    Write-Host "Removed logon task '$name'."
}

function Remove-KeyIfOurs([string]$key, [string]$commandKey) {
    $cmd = (Get-ItemProperty -LiteralPath $commandKey -ErrorAction SilentlyContinue).'(default)'
    if (Test-Ours $cmd) { Remove-Item -LiteralPath $key -Recurse -Force; Write-Host "Removed $key" }
}

# 1. Stop this copy's apps (graceful first so the keyboard hook is removed cleanly and notes are saved).
foreach ($name in 'EasyStart', 'EasyFile', 'NothingStart', 'NothingFiles') {
    $procs = @(Get-Process $name -ErrorAction SilentlyContinue | Where-Object { Test-Ours $_.Path })
    if ($procs.Count -eq 0) { continue }
    Write-Host "Stopping $name..."
    Start-Process $procs[0].Path -ArgumentList '--exit' -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Get-Process $name -ErrorAction SilentlyContinue | Where-Object { Test-Ours $_.Path } | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

# 2. Logon tasks. The installed copy owns "EasyStart" whatever it points at; a portable copy only its own.
Remove-TaskIfOurs $TaskName (-not $portable)
Remove-TaskIfOurs 'EasyFile' $false
Remove-TaskIfOurs 'NothingStart' $false   # names from before the rename
Remove-TaskIfOurs 'NothingFiles' $false

# 3. "Default file manager" from versions before 2.19.0: put back exactly from its backup, if this copy set it.
if (Test-Path $filesExe) {
    Start-Process $filesExe -ArgumentList '--restore-explorer', '--quiet', '--if-mine' -Wait -WindowStyle Hidden
}

# 4. Context menu, Run value and links (Settings > Windows integration / Plugins), only if they start this copy.
$classes = 'HKCU:\Software\Classes'
foreach ($files in 'EasyFile', 'NothingFiles') {
    foreach ($k in "Directory\shell\$files", "Directory\Background\shell\$files", "Drive\shell\$files") {
        Remove-KeyIfOurs "$classes\$k" "$classes\$k\command"
    }
}
foreach ($scheme in 'easystart', 'easyfile', 'nothingstart', 'nothingfiles') {
    Remove-KeyIfOurs "$classes\$scheme" "$classes\$scheme\shell\open\command"
}
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
foreach ($value in 'EasyFile', 'NothingFiles') {
    if (Test-Ours (Get-ItemProperty $run -ErrorAction SilentlyContinue).$value) {
        Remove-ItemProperty $run -Name $value; Write-Host "Removed the $value Run entry."
    }
}

# 5. Icon Studio: restore patched icons first, because the patches point at .ico files in $iconDir
#    (and, for icons patched before the rename or the merge, in $previousDir or the old Win11IconStudio folder;
#    --iconstudio-restore-all first moves a list left in $previousDir, so those are restored too).
$legacyDir = Join-Path $env:LOCALAPPDATA 'Win11IconStudio'
function Test-Patches($dir) {
    $f = Join-Path $dir 'backups.json'
    (Test-Path $f) -and ((Get-Content $f -Raw -ErrorAction SilentlyContinue) -match '"Id"')
}
$keepIcons = $false
# Icon Studio's backups are shared by every copy on this PC; an installed copy keeps using them.
$installedToo = $portable -and (Test-Path (Join-Path $env:LOCALAPPDATA 'EasyStart\EasyStart.exe'))
if ((Test-Patches $iconDir) -or (Test-Patches $previousDir) -or (Test-Patches $legacyDir)) {
    if ($installedToo) {
        $keepIcons = $true
        Write-Host 'Icon Studio icons were left alone: the installed EasyStart still manages them.'
    } elseif ($KeepPatchedIcons) {
        $keepIcons = $true
        Write-Host 'Keeping patched icons (-KeepPatchedIcons).'
    } elseif (-not (Test-Path $exePath)) {
        $keepIcons = $true
        Write-Warning "Patched icons exist, but $exePath is missing, so they were not restored."
    } else {
        Write-Host 'Restoring icons changed with Icon Studio...'
        $p = Start-Process $exePath -ArgumentList '--iconstudio-restore-all' -Wait -PassThru -WindowStyle Hidden
        if ($p.ExitCode -eq 0) { Write-Host 'All patched icons were restored.' }
        else {
            $keepIcons = $true
            Write-Warning "Some icons could not be restored (exit code $($p.ExitCode)). Their backups are kept in $iconDir; open Icon Studio to retry."
        }
    }
}
# The old Win11IconStudio and NothingStart folders only held icons for patches that are now restored.
if (-not $keepIcons -and -not $installedToo) {
    if ((Test-Path (Join-Path $legacyDir 'backups.json.migrated-to-NothingStart')) -or (Test-Path (Join-Path $legacyDir 'backups.json.migrated-to-EasyStart'))) {
        Remove-Item $legacyDir -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "Removed $legacyDir"
    }
    if (Test-Path $previousDir) { Remove-Item $previousDir -Recurse -Force -ErrorAction SilentlyContinue; Write-Host "Removed $previousDir" }
}

if ($portable) {
    if (-not $keepIcons -and -not $installedToo -and (Test-Path $iconDir)) { Remove-Item $iconDir -Recurse -Force -ErrorAction SilentlyContinue }
    Write-Host ''
    Write-Host "This PC is back as it was. Delete $appDir to remove the portable copy and its Data folder." -ForegroundColor Green
    return
}

Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'EasyStart (safe mode).lnk') -Force -ErrorAction SilentlyContinue

# 6. Remove program files and icon cache (everything stays if patched icons still depend on it).
if ($keepIcons) {
    Remove-Item (Join-Path $appDir 'IconCache') -Recurse -Force -ErrorAction SilentlyContinue
    Write-Warning "Kept $appDir because patched icons still use it. Run this script again after restoring them."
} elseif (Test-Path $appDir) {
    # This script may itself live in $appDir; PowerShell has already loaded it, so deleting is fine.
    Remove-Item $appDir -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path $exePath) { Write-Warning "Some files in $appDir could not be removed." }
    else { Write-Host "Removed $appDir" }
}

# Installed-apps entry (kept with $appDir above, so uninstall can be run again from Settings).
if (-not $keepIcons) {
    Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\EasyStart' -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NothingStart' -Recurse -Force -ErrorAction SilentlyContinue
    # An install.ps1 copy from before the rename (its Icon Studio folder was handled above).
    if (Test-Path $oldAppDir) { Remove-Item $oldAppDir -Recurse -Force -ErrorAction SilentlyContinue; Write-Host "Removed $oldAppDir" }
}

# 7. Settings, notes and logs of both apps.
if (-not $KeepUserData) {
    $notes = Join-Path $dataDir 'notes.txt'
    if ((Test-Path $notes) -and (Get-Item $notes).Length -gt 0) {
        $backup = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'EasyStart-notes-backup.txt'
        Copy-Item $notes $backup -Force
        Write-Host "Your quick notes were saved to $backup"
    }
    foreach ($d in $dataDir, (Join-Path $env:APPDATA 'EasyFile'), (Join-Path $env:LOCALAPPDATA 'EasyApp'),
                   (Join-Path $env:APPDATA 'NothingStart'), (Join-Path $env:APPDATA 'NothingFiles'), (Join-Path $env:LOCALAPPDATA 'Nothing')) {
        if (Test-Path $d) { Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue; Write-Host "Removed $d" }
    }
}

Write-Host ''
Write-Host 'EasyStart is uninstalled. The Windows Start menu was never modified, so it is exactly as it was.' -ForegroundColor Green
