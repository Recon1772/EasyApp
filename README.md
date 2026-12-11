# EasyStart

A Nothing OS styled Start menu companion for Windows, with **EasyFile**, a keyboard-friendly two-pane
file manager, built in. It opens with the Windows key and never modifies the Windows Start menu, Explorer or
any system file, so uninstalling leaves Windows exactly as it was. Everything it does change, keyboard hooks
included, is listed in [What it changes on your PC](#what-it-changes-on-your-pc).

<!-- Screenshot / GIF: the Start menu opening with the Windows key -->

## Features

**Start menu**
- Pinned grid with named pages, pinned folders and web addresses, jump lists for pinned apps
- Search with grouped results: apps, open windows, Windows Settings pages, files from the Windows Search index
  (and Everything, if it's running), a calculator and unit conversion, date maths, colours, emoji and symbols (`:`),
  browser bookmarks (`*`, opt-in), web search and a `>` command runner
- Search learns what you open most, takes aliases ("ps" for PowerShell), has actions per result (open location,
  copy path, run as administrator, open with) and a quick preview: arrow to a file and press Space
- Widgets: calendar and agenda, media controls, system use, a focus timer (work and break rounds) and weather (opt-in).
  They run only while the menu is open; a running focus timer only sets one alarm for the end of its phase
- Workspaces: open a saved set of apps, folders (as Files tabs), files and web addresses in one go, with their
  windows back where you left them, plus optional focus mode and volume. Launch from a pin, search (`%`) or the palette
- Snap layouts (60/40, three columns, your own): Win+Ctrl+Alt+1…9 put the focused window into a zone
- Quick toggles: Wi-Fi, Bluetooth, dark mode, volume and brightness, plus a per-app volume mixer and output
  device switching
- Grab text from the screen (Win+Shift+G) with Windows' offline OCR, edit it, copy it
- Type `kill` or `end` and an app name to end or restart a running app (always asks first; critical Windows
  processes are never listed)
- Clipboard history (encrypted with Windows DPAPI), quick notes and recent files
- Text expansion (opt-in): give a pinned clipboard snippet a code such as `;addr`, and typing it in any app replaces it
  with the snippet ({date}, {time}, {clipboard} are filled in). Pauses in password boxes and in apps you exclude
- Macros: chain palette actions into one ("focus on, open the Thesis workspace, start the timer"), built in Settings
- Icon Studio: change app, folder, drive and file-type icons and put them back later
- Command palette (Ctrl+Shift+P) with custom shortcuts, themes and accent colours, settings backup and import
- Make it yours: a layout editor (move, size and hide sections, compact mode), profiles (Study, Work, Personal…)
  with their own pins, widgets, layout and theme, switched by hand or by time of day, Icon Studio icon packs on
  pinned items, an accent taken from your wallpaper, and a dot-matrix clock

<!-- Screenshot / GIF: search, widgets and the command palette -->

**EasyFile**
- Two panes with tabs, workspaces and session restore
- Quick filter (`type:video size:>1GB modified:thisweek`), search in subfolders, saved searches
- Copy, move, delete and rename with Windows' own file engine (its progress window, Retry/Skip for files in use,
  admin prompt), pause, undo (Ctrl+Z) and redo (Ctrl+Y). Deletes go to the Recycle Bin
- Compare and sync folders (mirror or two-way) with a preview and a dry run by default
- Archives, batch rename, checksums, a duplicate finder, a disk usage treemap and image resize/convert
- A built-in terminal (PowerShell, PowerShell 7, cmd, WSL)
- SFTP and FTP/FTPS servers, network shares and OneDrive status

<!-- Screenshot / GIF: two panes, quick filter and folder sync -->

**Everywhere**
- Light, dark and high contrast themes. Follows Windows text size and reduce-motion settings
- Works with the keyboard alone and with Narrator or NVDA
- No telemetry. Nothing goes online unless you turn on *Allow network features* (off by default)
- Safe mode and automatic restore of damaged settings

## What it changes on your PC

You should be wary of any app that hooks the keyboard, so here is everything EasyStart and EasyFile do
outside their own folders, where the code is, and how to turn each part off. How to undo all of it is under
[Uninstall](#uninstall).

**Keyboard hooks.** Two low-level keyboard hooks (`WH_KEYBOARD_LL`), both living only inside the running app:

- **Windows key** (on by default; *Settings > General > Windows key opens EasyStart*). The hook
  ([`KeyboardHook.cs`](Shared/EasyApp.Theme/KeyboardHook.cs)) acts on a lone Win press and on Win+E / Win+Space when
  those are switched on. Every other key passes through unchanged. It does not record, save or log keys. To keep
  Windows' own Start menu shut, it slips an unassigned key code (0xE8) between Win down and Win up; no Windows
  setting is changed. Ctrl+Esc always opens the real Start menu.
- **Text expansion** (off by default; *Settings > Productivity > Text expansion*). Its hook
  ([`TextExpansionService.cs`](EasyStart/Services/TextExpansionService.cs)) is installed only while the switch is
  on. It keeps the last 32 typed characters in memory to spot a snippet code, never saves or logs them, clears them on
  every focus change, and pauses in password boxes and apps you exclude.
- Windows never passes keys aimed at an administrator window to either hook.
- **Off:** switch the setting off, or close the app. A hook can't outlive its process, so nothing is left behind.

**Mouse hook.** *Start button opens EasyStart* (on by default; *Settings > General*) uses one low-level mouse hook
(`WH_MOUSE_LL`, [`StartButtonHook.cs`](EasyStart/Services/StartButtonHook.cs)). It only checks whether a left
click lands on the taskbar's Start button; that click (and its release) opens EasyStart instead. Every other click,
right-click on Start included, passes through unchanged. Nothing is recorded, saved or logged. The button's place is
read from the taskbar with UI Automation. Switch it off or close the app and the hook is gone.

**Global shortcuts.** The fallback key (Win+Space), text grab (Win+Shift+G) and snap layouts (Win+Ctrl+Alt+1…9)
use Windows' ordinary `RegisterHotKey`. Set any of them to *Off* in Settings; they end when the app closes.

**Win+E and "Show in folder"** (off by default; the EasyFile setting *Open EasyFile instead of File
Explorer*). While the app runs, Win+E goes through the hook above, and a watcher
([`ExplorerTakeover.cs`](Shared/EasyApp.Theme/ExplorerTakeover.cs)) notices a new File Explorer window that another
app opened to show a file, opens that file in EasyFile and closes that one window. Explorer windows you open
yourself are left alone. Windows' default file manager isn't changed; close the app and Explorer works as before.

**Registry.** Only your own `HKEY_CURRENT_USER`, only when you switch the feature on:

| What | Where (`HKCU\…`) | Turned on by |
| --- | --- | --- |
| "Open in EasyFile" context menu | `Software\Classes\Directory\shell\EasyFile`, `…\Directory\Background\shell\EasyFile`, `…\Drive\shell\EasyFile` | EasyFile's Windows integration settings |
| `easystart://` / `easyfile://` links | `Software\Classes\easystart`, `Software\Classes\easyfile` | *Settings > Plugins* |
| File-type, drive and desktop icons | `Software\Classes\<type>\DefaultIcon`, `…\Applications\Explorer.exe\Drives\<letter>\DefaultIcon`, `Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID\…`, `…\HideDesktopIcons` | Icon Studio |
| Dark mode quick toggle | `Software\Microsoft\Windows\CurrentVersion\Themes\Personalize` | The toggle (Windows' own setting) |

The installer also writes the usual *Installed apps* entry. Older versions could add a `EasyFile` value under
`…\CurrentVersion\Run` and "default file manager" entries; current versions only remove those.

**Icons (Icon Studio, only when you use it).** Changing a folder icon writes a `desktop.ini` (and, if you choose, a
hidden `.win11icon.ico`) in that folder; a shortcut icon is changed in the `.lnk` itself. Every change is backed up
first in `%LOCALAPPDATA%\EasyStart\IconStudio`, and it refreshes the icon cache with Windows' `ie4uinit.exe`.
Explorer is restarted only when you press that button. Protected items (in Program Files, for example) ask for
administrator rights each time. Put any icon back from Icon Studio's list, or uninstall to put all of them back.

**Start at login.** A Task Scheduler logon task named `EasyStart` (and `EasyFile` for the standalone file
manager), only if you tick it in the installer or in Settings.

**Never:** Windows' Start menu or taskbar settings, system files, drivers or services, other users' settings,
anything in `HKEY_LOCAL_MACHINE` beyond the installer's own entry, or the network unless you turn on *Allow network
features*.

To check for yourself what's there:

```powershell
schtasks /query /tn EasyStart
```

```powershell
reg query HKCU\Software\Classes\Directory\shell\EasyFile
```

## Install

You need Windows 10 (2004) or 11, x64, and the .NET 10 Desktop Runtime:

```powershell
winget install Microsoft.DotNet.DesktopRuntime.10
```

**Installer (recommended).** Download `EasyStart-x.y.z-setup.exe` from
[Releases](../../releases) and run it. It asks for administrator rights once and
installs into `C:\Program Files\EasyStart`, where other programs can't change it (Icon Studio runs that exe as
administrator for protected icons). Settings stay per user. It adds Start menu shortcuts and, if you tick it, starts
EasyStart when you sign in. An older install in `%LOCALAPPDATA%\NothingStart` (before 3.0) is moved over; your
settings and Icon Studio icons stay. Uninstall from *Settings > Apps > Installed apps*. The uninstaller puts back any icons changed with
Icon Studio and asks whether to delete your settings too.

**Portable.** Download `EasyStart-x.y.z-portable.zip`, unzip it anywhere (a USB stick works) and run
`EasyStart.exe` or `EasyFile.exe`. While `portable.txt` is next to the exes, settings, notes, clipboard
history, logs and the icon cache stay in the `Data` folder beside them. Start at login, the EasyFile context-menu
entry, links and Icon Studio still change this PC (see [Uninstall](#uninstall)). Portable and `install.ps1` copies
can't change icons that need administrator rights; use the installer for those.

**winget** (once the package is published): `winget install Recon1772.EasyStart`

**From the repository.** `EasyStart\install.ps1` and `EasyFile\install.ps1` install the published exes with a
logon task. Their `uninstall.ps1` scripts remove them again.

Settings live in `%APPDATA%\EasyStart` and `%APPDATA%\EasyFile`, logs in `%LOCALAPPDATA%\EasyApp\logs`
(or all in `Data\` in portable mode). Troubleshooting switch: with the environment variable `NF_DEBUG_KEYS=1`,
EasyFile logs every shortcut key pressed in its windows (plain typing in text boxes shows only as "(typing)");
turn it off again when done.

### Updating from NothingStart / NothingFiles

Version 4.0.0 renamed the apps: NothingStart is now **EasyStart**, NothingFiles is **EasyFile**, and the project is
**EasyApp**. Install 4.0.0 over the old version (the installer upgrades it in place and removes the old exes and
shortcuts). The first time EasyStart or EasyFile starts, it moves everything to the new names once and writes what it
did to its log and to `%LOCALAPPDATA%\EasyApp\renamed-from-nothing.txt`:

| Before | After |
| --- | --- |
| `%APPDATA%\NothingStart`, `%APPDATA%\NothingFiles` | `%APPDATA%\EasyStart`, `%APPDATA%\EasyFile` |
| `%LOCALAPPDATA%\Nothing\logs\NothingStart.log` … | `%LOCALAPPDATA%\EasyApp\logs\EasyStart.log` … |
| Logon tasks `NothingStart`, `NothingFiles` | `EasyStart`, `EasyFile` |
| `HKCU\Software\Classes\…\shell\NothingFiles`, `nothingstart://`, `nothingfiles://` | `…\shell\EasyFile`, `easystart://`, `easyfile://` |
| Icon Studio's list in `%LOCALAPPDATA%\NothingStart\IconStudio` | `%LOCALAPPDATA%\EasyStart\IconStudio` |
| File-type ProgIDs `Win11IconStudio.<ext>` | `IconStudio.<ext>` |
| Saved SFTP/FTP passwords `NothingFiles/remote/…` | `EasyFile/remote/…` (moved the first time each is used) |

Icons patched before the update keep using their `.ico` files in `%LOCALAPPDATA%\NothingStart\IconStudio\PatchedIcons`,
so leave that folder alone; restoring them in Icon Studio, or uninstalling, removes it. If a step can't be done (a file
in use, a logon task that was set to run as administrator), it is logged and tried again at the next start. Settings
backups (`.nothingbackup`) from older versions still import.

A copy installed with the old `install.ps1` lives in `%LOCALAPPDATA%\NothingStart`, and the new one goes to
`%LOCALAPPDATA%\EasyStart`. While the old exes are still there, entries that start them count as another copy and
are left alone. So after installing 4.0.0, close the old app, delete `NothingStart.exe` and `NothingFiles.exe` (only
those) from `%LOCALAPPDATA%\NothingStart`, then start EasyStart.

## Uninstall

EasyStart never touches the Windows Start menu, Explorer or system files. Win+E and "Show in folder" are taken
over only while EasyStart or EasyFile is running; close them and Windows behaves as before. These are the
only changes it can make to the PC, and every way of uninstalling undoes them:

| Change | Made by | Undone |
| --- | --- | --- |
| Logon task `EasyStart` (and `EasyFile`) | Installer option, Settings > Start at login | Task deleted |
| "Open in EasyFile" context menu, Run value | Files Settings > Windows integration | Entries deleted |
| `easystart://` and `easyfile://` links | Settings > Plugins | Entries deleted |
| App, folder, drive and file-type icons | Icon Studio | Originals put back |
| "Default file manager" entries (versions before 2.19.0) | Old Files setting | Put back from their backup |

Entries that point at a different copy (for example a separate EasyFile install) are left alone.

- **Installer:** *Settings > Apps > Installed apps > EasyStart > Uninstall*. It closes both apps, undoes the
  changes above, removes the program files and Start menu shortcuts, and asks whether to delete your settings, notes,
  clipboard history and logs too (your notes are copied to `Documents\EasyStart-notes-backup.txt` first).
  A silent uninstall (`/VERYSILENT`, winget) always keeps them.
- **Portable:** run `uninstall.ps1` from the portable folder, then delete the folder:

  ```powershell
  powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
  ```

  If an installed EasyStart is also on the PC, Icon Studio icons are left to it.
- **install.ps1 copies:** run `%LOCALAPPDATA%\EasyStart\uninstall.ps1` (also what *Installed apps* runs). Add
  `-KeepUserData` to keep settings and logs.

If Icon Studio can't put an icon back (a file in use, for example), its backups stay in
`%LOCALAPPDATA%\EasyStart\IconStudio`: reinstall, restore them in Icon Studio, then uninstall again.

Changes you make to Windows' own settings through EasyStart (dark mode, Wi-Fi, Bluetooth, volume, brightness
toggles) are ordinary Windows settings and stay as you left them.

### Check that nothing is left

After uninstalling, these should find nothing. If something is still there (for example after deleting the app
folder by hand instead of uninstalling), the second block removes it. Run both in PowerShell as your normal user,
not as administrator.

```powershell
schtasks /query /tn EasyStart; schtasks /query /tn EasyFile
Get-Item HKCU:\Software\Classes\Directory\shell\EasyFile, HKCU:\Software\Classes\Directory\Background\shell\EasyFile, HKCU:\Software\Classes\Drive\shell\EasyFile, HKCU:\Software\Classes\easystart, HKCU:\Software\Classes\easyfile -ErrorAction SilentlyContinue
Get-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run -Name EasyFile -ErrorAction SilentlyContinue
Get-Item "$env:APPDATA\EasyStart", "$env:APPDATA\EasyFile", "$env:LOCALAPPDATA\EasyStart", "$env:LOCALAPPDATA\Nothing" -ErrorAction SilentlyContinue
```

```powershell
schtasks /delete /tn EasyStart /f; schtasks /delete /tn EasyFile /f
Remove-Item HKCU:\Software\Classes\Directory\shell\EasyFile, HKCU:\Software\Classes\Directory\Background\shell\EasyFile, HKCU:\Software\Classes\Drive\shell\EasyFile, HKCU:\Software\Classes\easystart, HKCU:\Software\Classes\easyfile -Recurse -ErrorAction SilentlyContinue
Remove-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run -Name EasyFile -ErrorAction SilentlyContinue
```

Delete the data folders above only once Icon Studio's icons are back: `%LOCALAPPDATA%\EasyStart\IconStudio` holds
the backup of every icon it changed. Without it, a changed icon can only be fixed by hand (file-type and drive icons
under `HKCU\Software\Classes\…\DefaultIcon`, folder icons in that folder's `desktop.ini`). If icons were changed and
the uninstaller couldn't put them back, reinstall, restore them in Icon Studio, then uninstall again.

## Known limits

- **Windows 10 (2004) or 11, x64 only**, and the .NET 10 Desktop Runtime must be installed separately.
- **Not code-signed yet**, so SmartScreen warns the first time you run the installer or an exe
  (*More info > Run anyway*).
- **The Windows key:** EasyStart opens on a real Win key press. Keys sent by other programs (AutoHotkey, remote
  tools) are ignored on purpose. While EasyStart is frozen for about 5 seconds, the Win key goes back to Windows.
- **Admin windows:** while an administrator window is in front, Windows keeps the Win key and opens its own Start
  menu (it doesn't pass those keys to non-admin apps). Clicking the Start button or the fallback key still works.
- **Only one EasyStart can run** at a time; a second start just opens the running one.
- **Portable mode still changes the PC** for start at login, the context menu, links and Icon Studio (see above).
- **Win+E and "Show in folder"** go to EasyFile only while it (or EasyStart) is running.
- **Network features are off by default:** weather, update checks and SFTP/FTP servers need
  *Allow network features*.
- **winget:** the package is not published yet.

## Build

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (`winget install Microsoft.DotNet.SDK.10`).

```powershell
dotnet build EasyApp.sln -c Release
```

```powershell
dotnet test EasyApp.sln -c Release
```

Single-file exes: `EasyStart\publish.ps1` and `EasyFile\publish.ps1` (output in each app's `publish\`).

All release files (installer, portable zip, `SHA256SUMS.txt`, winget manifests) go to `artifacts\`. This also needs
Inno Setup 6 (`winget install JRSoftware.InnoSetup`):

```powershell
.\packaging\build-release.ps1
```

### Releases

1. Bump `<Version>` in `EasyStart\EasyStart.csproj` and `EasyFile\EasyFile.csproj` and add a
   `## [x.y.z] - date` section to [CHANGELOG.md](CHANGELOG.md).
2. Commit, push `main`, then push a tag: `git tag vx.y.z` and `git push origin vx.y.z`.
3. The [Release workflow](.github/workflows/release.yml) builds, tests, packages and creates the GitHub release with
   that changelog section and the SHA-256 hashes. [CI](.github/workflows/ci.yml) builds and tests every push and pull
   request.

### winget

The release workflow keeps the filled-in manifests as the `winget-manifests-vx.y.z` workflow artifact (also in
`artifacts\winget\` after a local build). Templates are in `packaging\winget\`. To submit:

1. The repository (or at least its releases) must be public, because winget downloads the installer from the
   release URL.
2. Check them with `winget validate --manifest <folder>` and `winget install --manifest <folder>`.
3. Open a pull request to [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) adding the three files under
   `manifests/r/Recon1772/EasyApp/x.y.z/` (or use `wingetcreate submit`).

### Code signing

Releases are not signed yet, so SmartScreen warns on the first run. Everything is ready for a certificate:

- `packaging\build-release.ps1` signs both exes, the installer and its uninstaller when the environment variable
  `EASYAPP_SIGN_COMMAND` holds a command line that signs the file path added to its end. In CI it comes from the
  repository secret of the same name (step "Build release files" in `release.yml`).
- The chosen route is the **SignPath Foundation** (free for open source, see [CODE_SIGNING.md](CODE_SIGNING.md)). It signs
  uploaded build files instead of running a command, so it needs its own workflow steps once the project is accepted.
- Other options: **Azure Artifact Signing**, formerly Trusted Signing (about US$10 a month; individual developers only in
  the US and Canada; works with `signtool` plus its dlib and needs an `azure/login` step in the workflow), or an **OV/EV code signing
  certificate** from a CA (a few hundred US$ a year; EV keys live on a hardware token or cloud HSM).
- Example: `signtool sign /fd sha256 /tr http://timestamp.acs.microsoft.com /td sha256 /dlib <Azure.CodeSigning.Dlib.dll> /dmdf <metadata.json>`

## Repository layout

```
EasyStart/              Start-menu companion (WPF exe). Its "Files" shortcut and folder
                           tiles open the file manager inside EasyStart's own process.
EasyStart/Features/IconStudio/
                           Icon Studio (formerly Win11IconStudio), a library EasyStart
                           loads only when it is opened.
EasyFile/              Thin launcher for the standalone EasyFile.exe (single instance,
                           command-line folders, tray icon, optional Win+E).
Shared/EasyFile.Core/  The whole file manager: windows, views, view models and logic.
                           Entry point: EasyFile.FilesHost.
Shared/EasyApp.Theme/       Shared palette, Doto font, base styles and themed tray icon.
Shared/EasyApp.Common/      Shared plumbing, no WPF: FileLog (rolling logs), JsonSettingsFile<T>
                           (config.json load/save), AppPaths (data folders, portable mode),
                           Command + CommandRegistry<T> (action registry, shortcut conflicts,
                           palette order), RecentCommands, Fuzzy.
tests/EasyApp.Tests/       xUnit tests for the file manager, EasyStart and shared code.
packaging/                 Inno Setup script, build-release.ps1, portable.txt, winget templates.
.github/                   CI and release workflows, issue templates.
EasyApp.sln                Builds everything.
```

The exes use the shared .NET 10 Desktop Runtime. Each app folder has its own README, install.ps1 and uninstall.ps1.

### How the parts fit

- **Files** runs in its own window. EasyStart opens it inside its own process with
  `FilesHost.Open` (loaded on first use, memory given back when it closes). `EasyFile.exe` runs
  the same code on its own with `FilesHost.StartStandalone`.
- **Icon Studio** is an EasyStart tool with its own window: Tools > Icon Studio, or right-click >
  "Change icon…" in Files when Files runs inside EasyStart. The standalone EasyFile.exe
  doesn't include it.
- **Settings** stay in separate files: `%APPDATA%\EasyStart\config.json`,
  `%APPDATA%\EasyFile\config.json` and `%LOCALAPPDATA%\EasyStart\IconStudio\backups.json`.
  Only the code that loads and saves them is shared. `AppPaths` picks the folders (portable mode: `Data\`).
- **Shared code:** colours and styles go in EasyApp.Theme. Small non-UI helpers that every app can use
  go in EasyApp.Common. Keep EasyApp.Common tiny, because it loads at EasyStart's startup; it must
  never reference EasyFile.Core or Icon Studio, which have to stay lazy-loaded.

## Code signing policy

Releases are not signed yet; the project is preparing to apply to the SignPath Foundation. Who may change, review and
sign releases is in the [code signing policy](CODE_SIGNING.md), and what can go online is in the
[privacy policy](PRIVACY.md).

## Security and licence

Please report security problems privately, as described in [SECURITY.md](SECURITY.md). EasyStart and EasyFile
are released under the [MIT licence](LICENSE); the Doto font is under the SIL Open Font License
([OFL.txt](Shared/EasyApp.Theme/Fonts/OFL.txt)). Other components:
[Third-party licences](EasyFile/README.md#third-party-licences).
