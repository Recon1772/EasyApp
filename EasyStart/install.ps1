<#
.SYNOPSIS
  Installs EasyStart for the current user (a developer copy). Icon Studio's changes that need
  administrator rights only work in a copy installed by the setup program (Program Files).

.DESCRIPTION
  1. Copies .\publish\EasyStart.exe to %LOCALAPPDATA%\EasyStart
  2. Creates a Task Scheduler logon task named "EasyStart"
  3. Launches it

  Nothing in Windows is modified: no system files, no explorer.exe or
  StartMenuExperienceHost changes, no Start-menu registry keys.

  The logon task always runs with normal rights (the -Elevated option was removed in 2.13.0).
#>
[CmdletBinding()]
param(
    # Internal: used when the script re-launches itself elevated just to register the task.
    [string]$RegisterOnly,
    [string]$ForUser
)

$ErrorActionPreference = 'Stop'
$TaskName = 'EasyStart'
$dest = Join-Path $env:LOCALAPPDATA 'EasyStart'
$exeDest = Join-Path $dest 'EasyStart.exe'

function New-TaskXml([string]$exe, [string]$user) {
    $u = [Security.SecurityElement]::Escape($user)
    $e = [Security.SecurityElement]::Escape($exe)
    # Priority 4 = normal (the Task Scheduler default of 7 is below normal).
    @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Starts EasyStart (Start menu companion) at logon.</Description></RegistrationInfo>
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>$u</UserId><Delay>PT3S</Delay></LogonTrigger></Triggers>
  <Principals><Principal id="Author"><UserId>$u</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>4</Priority>
  </Settings>
  <Actions Context="Author"><Exec><Command>$e</Command></Exec></Actions>
</Task>
"@
}

function Register-NsTask([string]$exe, [string]$user) {
    Register-ScheduledTask -TaskName $TaskName -Xml (New-TaskXml $exe $user) -Force | Out-Null
}

# --- Elevated helper mode: only register the task, then exit. ---------------------------
if ($RegisterOnly) {
    Register-NsTask $RegisterOnly $ForUser
    exit 0
}

$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name

$src = Join-Path $PSScriptRoot 'publish\EasyStart.exe'
if (-not (Test-Path $src)) { throw "Not found: $src. Run .\publish.ps1 first." }

# The exe runs on the shared .NET 10 Desktop Runtime rather than carrying its own copy.
if (-not (Get-ChildItem (Join-Path $env:ProgramFiles 'dotnet\shared\Microsoft.WindowsDesktop.App') -Directory -Filter '10.*' -ErrorAction SilentlyContinue)) {
    Write-Host 'EasyStart needs the .NET 10 Desktop Runtime (x64). Install it with:' -ForegroundColor Yellow
    Write-Host '  winget install Microsoft.DotNet.DesktopRuntime.10'
    exit 1
}

# 1. Stop a running copy (graceful first, so notes are saved).
$running = Get-Process EasyStart -ErrorAction SilentlyContinue
if ($running) {
    Write-Host 'Stopping running EasyStart...'
    $old = ($running | Select-Object -First 1).Path
    if ($old) { Start-Process $old -ArgumentList '--exit' -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2
    Get-Process EasyStart -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

# 2. Copy files.
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item $src $exeDest -Force
foreach ($f in 'Doto-OFL.txt', 'README.md') {
    $p = Join-Path $PSScriptRoot "publish\$f"
    if (Test-Path $p) { Copy-Item $p (Join-Path $dest $f) -Force }
}
# Bundled plugins (replaced as a whole; the user's own plugins are in %APPDATA%\EasyStart\plugins).
$plugins = Join-Path $PSScriptRoot 'publish\plugins'
if (Test-Path $plugins) {
    Remove-Item (Join-Path $dest 'plugins') -Recurse -Force -ErrorAction SilentlyContinue
    Copy-Item $plugins (Join-Path $dest 'plugins') -Recurse -Force
}
Copy-Item (Join-Path $PSScriptRoot 'uninstall.ps1') (Join-Path $dest 'uninstall.ps1') -Force -ErrorAction SilentlyContinue
Write-Host "Copied to $dest"

# Start-menu shortcut that starts EasyStart with widgets and search plugins off (closes a running copy first).
$safeLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'EasyStart (safe mode).lnk'
$sc = (New-Object -ComObject WScript.Shell).CreateShortcut($safeLnk)
$sc.TargetPath = $exeDest
$sc.Arguments = '--safe-mode'
$sc.Description = 'Start EasyStart with widgets and search plugins turned off'
$sc.Save()

# Entry in Settings > Apps > Installed apps and Control Panel > Programs and Features (per user, no admin).
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\EasyStart'
$exeInfo = (Get-Item $exeDest).VersionInfo
$uninstallCmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$dest\uninstall.ps1`""
$sizeKb = [int]((Get-ChildItem $dest -File | Measure-Object Length -Sum).Sum / 1KB)
New-Item -Path $uninstallKey -Force | Out-Null
$values = @{
    DisplayName          = 'EasyStart'
    DisplayVersion       = "$($exeInfo.FileMajorPart).$($exeInfo.FileMinorPart).$($exeInfo.FileBuildPart)"
    Publisher            = 'EasyStart'
    DisplayIcon          = $exeDest
    InstallLocation      = $dest
    UninstallString      = $uninstallCmd
    QuietUninstallString = $uninstallCmd
}
foreach ($k in $values.Keys) { New-ItemProperty $uninstallKey -Name $k -Value $values[$k] -PropertyType String -Force | Out-Null }
foreach ($k in 'NoModify', 'NoRepair') { New-ItemProperty $uninstallKey -Name $k -Value 1 -PropertyType DWord -Force | Out-Null }
New-ItemProperty $uninstallKey -Name EstimatedSize -Value $sizeKb -PropertyType DWord -Force | Out-Null

# 3. Logon task. Try as the current user first; fall back to a one-off elevated helper.
function Invoke-ElevatedRegister {
    $argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -RegisterOnly `"$exeDest`" -ForUser `"$user`""
    Write-Host 'Registering the logon task needs administrator rights (approve the UAC prompt)...'
    $p = Start-Process powershell.exe -ArgumentList $argList -Verb RunAs -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw 'Registering the logon task failed or was cancelled.' }
}

# (Replacing an elevated task made by a version before 2.13.0 needs the helper too.)
try { Register-NsTask $exeDest $user }
catch { Invoke-ElevatedRegister }
Write-Host "Logon task '$TaskName' registered."

# 4. Launch.
Start-Process $exeDest
Write-Host ''
Write-Host 'EasyStart is running. Press the Windows key to open it; Ctrl+Esc still opens the real Start menu.' -ForegroundColor Green
Write-Host "To uninstall: powershell -ExecutionPolicy Bypass -File `"$dest\uninstall.ps1`""
