# EasyStart

A Start menu companion for Windows 11, styled after the Nothing OS phone look: pure black,
dot-matrix type, monochrome icons and one red accent. It runs **alongside** Windows. It never
patches, replaces or reconfigures the real Start menu, `explorer.exe`, `StartMenuExperienceHost`
or any Start-menu registry key. **Ctrl+Esc always opens the real Start menu.**

C# / WPF on .NET 10. No paid libraries, no telemetry, no network calls.

## Install

```powershell
.\publish.ps1      # builds .\publish\EasyStart.exe (needs the .NET 10 SDK: winget install Microsoft.DotNet.SDK.10)
.\install.ps1      # copies to %LOCALAPPDATA%\EasyStart, adds a logon task, starts it
```

If PowerShell blocks scripts, run them with `powershell -ExecutionPolicy Bypass -File .\install.ps1`.

## Uninstall

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\EasyStart\uninstall.ps1"
```

This stops the app, removes the `EasyStart` scheduled task, `%LOCALAPPDATA%\EasyStart`
(program and icon cache) and `%APPDATA%\EasyStart` (settings, notes, log). Your quick notes
are first copied to `Documents\EasyStart-notes-backup.txt`. Add `-KeepUserData` to keep
the settings folder. Icons changed with Icon Studio are restored first (`EasyStart.exe
--iconstudio-restore-all`); if any can't be, `%LOCALAPPDATA%\EasyStart` is kept so you can
retry, and `-KeepPatchedIcons` keeps them on purpose. Apart from that, nothing in Windows was
changed, so nothing else needs restoring.

## Opening and keys

| Key | Action |
| --- | --- |
| **Win** (tap and release) | Open / close EasyStart |
| **Win+Space** | Fallback hotkey (configurable) |
| **Ctrl+Esc** | The real Windows Start menu, always |
| Any Win+key combo (Win+E, Win+R, Win+Shift+S...) | Passes through to Windows untouched |
| Typing | Searches immediately (the search box has focus on open) |
| Up / Down, PgUp / PgDn | Move through results |
| Enter | Launch the selected (top) result |
| Ctrl+Enter / Ctrl+click | Run the selected app as administrator |
| Esc | Clear the search, leave All apps, then close |

It also closes when you click outside it or it loses focus. Running `EasyStart.exe` again
opens the menu of the running copy. `EasyStart.exe --exit` closes it.

### How the Win key works

A low-level keyboard hook (`WH_KEYBOARD_LL`) watches for a Windows key pressed and released
with nothing else in between. When it sees that, it swallows the key-up and replays it behind
an unassigned "mask" key (VK 0xE8). Windows then thinks Win was used in a combination and does
not open its own Start menu. Win-down is never blocked, so every Win+key shortcut works
normally. The hook runs on its own thread so a busy UI can never lag your keyboard.

Windows reserves Win+Space for switching keyboard layouts, so `RegisterHotKey` is refused for
it. In that case EasyStart catches Win+Space through the same hook (Settings shows which
method is active). Pick another fallback (Ctrl+Alt+Space, Ctrl+Shift+Space, Win+Alt+S) if you
use layout switching.

### Admin windows

Windows does not send keystrokes from an elevated (administrator) window to a hook in a
non-elevated process. So while an admin window such as an elevated Terminal or Task Manager
has focus, the Win key opens the normal Start menu instead. Versions before 2.13.0 could run
EasyStart elevated at login to avoid this; that option was removed because EasyStart is
installed in a folder any program running as you can change, so an elevated copy could be
misused to get admin rights silently. An elevated logon task from an older version is switched
back to normal rights on the next start.

## What's in the menu

- **Top bar:** dot-matrix clock and date, a greeting using your Windows display name, and battery
  and RAM readouts (a red dot appears when the battery is below 20 % and not charging).
- **Search:** installed apps (both Start Menu `Programs` folders plus packaged/Store apps from
  `shell:AppsFolder`), Settings pages, and every system command below.
- **Pinned grid:** 6 columns by default. Right-click for Unpin / Run as administrator / Open
  file location. Drag tiles to reorder. Pins are saved to `%APPDATA%\EasyStart\config.json`.
- **All apps:** A-Z with a letter strip to jump. Right-click an app to pin it.
- **Pinned folders:** Downloads, Documents and Desktop, plus any folder you add with **+**
  (right-click to remove, or to open it in File Explorer). Clicking one opens it in Files.
- **Recent:** the last 8 files from the Windows Recent folder. This stays empty if *Show recently
  opened items* is off in Settings > Personalisation > Start.
- **Notes:** a scratchpad that saves automatically to `%APPDATA%\EasyStart\notes.txt`.
- **Right column:**
  - *System:* Files (the built-in file manager), Settings, Task Manager, Control Panel, Device
    Manager, Disk Management, Services, Event Viewer, Run dialog, Terminal, Terminal (Admin)
  - *Tools:* Icon Studio, Clipboard history (see below), Snipping Tool, Disk Cleanup, Clean temp files, Network
    settings, Reset network (opens the Settings page; no command is run), Show/hide desktop
    icons, Toggle dark/light mode, Focus / Do not disturb
  - *Power* (red on hover): Lock, Sleep, Sign out, Restart, Restart to BIOS/UEFI, Shut down

### Safety

- Sign out, Restart, Restart to BIOS/UEFI and Shut down always ask first. The dialog focuses
  **Cancel**, so a stray Enter does nothing.
- Restart to BIOS/UEFI runs `shutdown /r /fw /t 0`, which needs admin. If EasyStart is not
  elevated, Windows shows a UAC prompt for that one command.
- **Clean temp files** measures `%TEMP%` and shows its size before asking. It deletes only the
  *contents* of that folder, skips files in use, never follows junctions or symlinks, and refuses
  to run if `%TEMP%` looks wrong (drive root, Windows folder, profile root).

## Clipboard history

EasyStart keeps the text you copy anywhere in Windows (copied files are kept as their paths).
Open it with **Tools > Clipboard history**, or just search: matching entries appear in the
results marked *Clip*.

| Key / action | What it does |
| --- | --- |
| Typing | Filters the list |
| Up / Down, PgUp / PgDn | Move through entries |
| Enter or click | Pastes the entry into the window you came from |
| Shift+Enter or Shift+click | Only copies it to the clipboard |
| Right-click | Paste, Copy only, Pin / Unpin, Delete |
| **Clear** | Removes every entry that is not pinned (asks first) |

- Keeps the newest 200 entries; pinned entries are kept on top and are never trimmed or cleared.
- Saved to `%APPDATA%\EasyStart\clipboard.dat`, encrypted with Windows DPAPI so only your
  Windows account on this PC can read it. Nothing is sent anywhere.
- Copies that apps mark as private are never recorded: password managers and other apps that set
  `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory = 0` or
  `Clipboard Viewer Ignore`. Copies over 100,000 characters are skipped.
- Turn it off in **Settings > Clipboard history**. Win+V still opens the Windows panel.

## Icon Studio

Icon Studio (formerly the separate Win11 Icon Studio app) designs Nothing OS / minimal icons and
applies them to folders (`desktop.ini`), drives, desktop icons such as This PC and the Recycle
Bin, file types and app shortcuts (`.lnk`/`.url`). It also exports `.ico`/`.png` files and
whole icon packs. Every change is backed up first and can be undone from **Backups & Cache**.
In Files, right-click a folder, drive, shortcut or file and choose **Change icon…** to open
Icon Studio with it selected.

- Data: `%LOCALAPPDATA%\EasyStart\IconStudio` (backup history and the generated `.ico`
  files that patched items point to). The first time it runs, it takes over the old app's
  backup history. Icons patched before the merge keep using the `.ico` files in
  `%LOCALAPPDATA%\Win11IconStudio`, so leave that folder alone until those patches are reverted.
- Changes that need administrator rights (a protected folder, a Public Desktop shortcut) ask
  first, then run one short-lived elevated helper (`EasyStart.exe --iconstudio-elevated`) for
  just that change. EasyStart itself is never elevated for this.

## Customising

Open **Settings** from the gear icon or the tray icon:

- Theme: Auto (follows the Windows app light/dark setting), Dark or Light
- Accent colour (default `#D71921`)
- Greyscale icons on/off (off shows original colours)
- Blur behind the menu
- Pinned grid columns (4-8)
- Win-key takeover on/off (off = fallback hotkey only)
- Fallback hotkey
- Start at login
- Which shortcuts appear in the right column (hidden ones are still searchable)

The tray icon menu has **Open**, **Settings**, **Pause hotkey** (temporarily turns off both the
Win key and the fallback hotkey) and **Exit**.

All settings are in `%APPDATA%\EasyStart\config.json`. Errors are logged to
`%APPDATA%\EasyStart\log.txt`. A missing shortcut or icon is logged and skipped, never fatal.

## Known limitations

- **Focus mode:** Windows 11 has no supported public API to turn on Do Not Disturb, so the Focus
  button opens **Settings > System > Notifications**, where DND is one click.
- **Admin windows:** see above. Without elevation, the Win key reaches the stock Start menu while
  an elevated window is focused. Clicking the taskbar Start button still opens EasyStart.
- **Win+Space** is normally the keyboard-layout switcher. With the default fallback, EasyStart
  takes it over while the hook is running.
- **Sleep** uses `SetSuspendState`. On Modern Standby devices Windows may only turn the screen off.
- **Blur** uses the long-standing but undocumented `SetWindowCompositionAttribute` API. Under
  96 % black it is subtle. Turn it off in Settings if it looks wrong on your system.
- Packaged (Store) apps cannot be started "as administrator" and have no file location.
- Win+mouse-click combinations are not detected as combos, so releasing Win afterwards opens
  EasyStart.
- The exe needs the .NET 10 Desktop Runtime (x64): `winget install Microsoft.DotNet.DesktopRuntime.10`.
  install.ps1 checks for it. Using the shared runtime keeps the exe at about 5 MB and roughly
  halves memory use compared with a self-contained build.

## Building from source

```powershell
cd EasyStart
dotnet build
```

Structure (this folder; shared code lives in ..\Shared):

```
EasyStart/
  App.xaml(.cs)          startup, single instance, tray, global error logging
  Views/                 MainWindow (the menu), SettingsWindow, ConfirmDialog
  ViewModels/            MainViewModel, SettingsViewModel, item models
  Services/              AppIndexService, HotkeyService (keyboard hook), PowerService,
                         ThemeService, ConfigService, IconService (cached shell icons),
                         StartupService (Task Scheduler), TempCleanService, ...
  Interop/NativeMethods  all Win32 P/Invoke
  Assets/Fonts/Doto.ttf  Doto by Google Fonts, SIL Open Font License (Doto-OFL.txt)
tools/make-icon.ps1      regenerates the app icon
```

## Licences

EasyStart and EasyFile: MIT License (see `LICENSE` in the repository root).

Doto font: SIL Open Font License 1.1 (see `Doto-OFL.txt`). Nothing's proprietary Ndot font is
not used. "Nothing" and "Nothing OS" are trademarks of Nothing Technology Ltd. This project is
an unofficial fan-made theme and is not affiliated with them.
