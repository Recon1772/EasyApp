# EasyFile

A dual-pane file manager for Windows 11, inspired by MT Manager and styled like Nothing OS. It uses the same palette, Doto dot-matrix font and `config.json` conventions as EasyStart.

C# / WPF on .NET 10, single-file exe that runs on the .NET 10 Desktop Runtime (`winget install Microsoft.DotNet.DesktopRuntime.10`; install.ps1 checks for it), installs per user (no admin rights, nothing under HKLM).

## Install

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

This builds `publish\EasyFile.exe` if it isn't there yet, copies it to `%LOCALAPPDATA%\EasyFile`, adds a Start menu shortcut, asks whether to start in the tray at sign-in (a Task Scheduler task called `EasyFile`), and then launches the app. To skip the prompt, pass `-StartAtLogin` or `-NoPrompt`.

To build without installing, run `.\publish.ps1` (it needs the .NET 10 SDK: `winget install Microsoft.DotNet.SDK.10`). To run the unit tests, run `dotnet test ..\tests\EasyApp.Tests`. This folder is only the launcher; the file manager itself lives in `..\Shared\EasyFile.Core`, which EasyStart also opens from its "Files" shortcut.

## Features

**Browsing**
- Two panes, each with its own tabs. Every pane has a breadcrumb bar you can type in: it accepts `%ENV%`, `shell:` folders, `~`, `file://` URLs, and `/c/…` or `/mnt/c/…` paths.
- Details, list and grid views (the grid is virtualised). Sort order, view and column widths are remembered per folder.
- Natural sort order, type-to-select, coloured category dots, and a choice of glyph icons or real shell icons.
- A sidebar with drives (including free space), bookmarks, recent folders, network locations, and the Recycle Bin. The Recycle Bin shows restorable items.
- Git branch and per-file status badges. These use `git.exe` when it's installed; otherwise the app reads `.git/index` itself.
- A preview panel for text, code, images, Markdown and media, plus Office and PDF files through installed shell preview handlers. A properties panel shows shell metadata.
- The "Windows shell menu (more options)" command shows the real Explorer context menu.
- A terminal pane (Ctrl+`) runs PowerShell, cmd or WSL in a real console (colours, full-screen programs, Ctrl+C), and can follow the folder you open (Ctrl+Shift+F). You can also open Windows Terminal in the folder.

**Safe file operations**
- Copy, move, delete, archive, extract and sync all run in the background with progress, speed and an ETA, and you can pause or cancel them. Two jobs run at a time and the UI never blocks.
- **Delete goes to the Recycle Bin.** Shift+Del deletes permanently, but first asks for confirmation and states the item count and total size.
- **Ctrl+Z undoes** rename, batch rename, move, copy, new folder/file and Recycle Bin delete for the current session. Undoing a delete restores the item from the bin.
- **Overwrite conflicts always prompt** with Replace / Skip / Keep both / Compare / Apply to all. Files you choose to replace go to the Recycle Bin rather than being destroyed.
- Copies are written to a `.nfpart` file and renamed only when complete. You can optionally verify each copy by hash. Long paths are supported, and symlinks and junctions are never followed.
- **Executables and scripts never run on their own.** Opening a `.exe`, `.bat`, `.cmd`, `.ps1`, `.vbs` and similar asks first and shows the full path. This applies to double-click, Enter and the shell menu's Open/Run as administrator.

**Editor and hex**
- Text editor (AvalonEdit):
  - Syntax highlighting, including YAML, Batch and INI.
  - Folding.
  - Find and replace, with regex support.
  - Go to line.
  - Encoding and line-ending detection and conversion.
  - JSON/XML formatting.
  - Markdown preview.
- **Before saving over a file, the editor copies the old version to `%APPDATA%\EasyFile\backups`.** It keeps the last 20 backups per file.
- Hex viewer/editor (F3):
  - Paged, so it handles very large files.
  - Overwrite editing with undo.
  - Search for hex or text in either direction.
  - Go to offset.

**Archives, search, compare**
- You can browse zip, 7z, rar, tar, tar.gz/bz2/xz, gz and similar as if they were folders.
- Extract the whole archive or selected items, including password-protected zip and 7z. Extraction is protected against zip-slip.
- Test archive integrity.
- Create zip, 7z or tar.gz archives with a chosen compression level, and add files to an existing `.zip`.
- Search by name (wildcard or regex), contents, size and date. Results stream into a tab, and content hits show the matching line.
- Compare files side by side (DiffPlex), using line or character diffs.
- Compare and sync folders:
  - Compare by date and size, or by content hash.
  - Sync left to right, right to left, or both ways, with optional mirroring.
  - Shows a preview of every action before it runs.
  - Anything deleted or overwritten goes to the Recycle Bin.

**Tools**
- Batch rename:
  - Templates: `{name}` `{ext}` `{n}` `{n:000}` `{date:yyyy-MM-dd}` `{cdate}` `{today}` `{parent}`.
  - Find/replace, with regex support.
  - Case changes.
  - Live preview with validation.
  - Swapped names are handled safely.
- Checksums: MD5, SHA-1, SHA-256 and SHA-512 in one pass. Paste a hash to verify it.
- Folder size analyser with a treemap.
- Duplicate finder: compares size, then a partial hash, then the full SHA-256. Duplicates you remove go to the Recycle Bin.
- Image resize and convert (PNG, JPEG, BMP, TIFF, GIF).
- Merge text files.
- Split and join files (`.001` parts).
- Unblock downloaded files.
- Take ownership (asks for admin rights via UAC, and only when you run it). It stops at folders with links or junctions inside, because Windows would change the places they point to as well.
- Command palette (Ctrl+Shift+P), quick jump (Ctrl+G) and an editable shortcuts list (F1).

**Windows integration (all optional, off by default, all HKCU or per-user)**
- "Open in EasyFile" on folders, folder backgrounds and drives. It lives under `HKCU\Software\Classes`.
- Start in the tray at sign-in, using a Task Scheduler task.
- A tray icon, and an option to close to the tray.
- Win+E takeover: a per-user keyboard hook that runs only while EasyFile is running. It is **off by default**.
- The app never registers itself as the default folder handler and never touches Explorer.

## Keyboard shortcuts

| Key | Action | | Key | Action |
|---|---|---|---|---|
| Enter / Shift+Enter | Open / open with default app | | Tab / Shift+Tab | Left list → right list → next control / back (Ctrl+F6: next area) |
| F2 | Rename (batch rename if several are selected) | | Ctrl+T / Ctrl+W | New tab / close tab |
| F3 | Hex editor | | Ctrl+Shift+T | Reopen closed tab |
| F4 | Text editor | | Ctrl+Tab | Next tab |
| F5 / F6 | Copy / move to other pane | | Ctrl+U | Swap panes |
| F7 | New folder | | Ctrl+L | Edit path |
| Del / Shift+Del | Recycle / delete permanently | | Alt+Left / Alt+Right / Backspace | Back / forward / up |
| Ctrl+Z | Undo last file operation | | Ctrl+G | Quick jump |
| Ctrl+C / X / V | Copy / cut / paste | | Ctrl+F | Search |
| Ctrl+Shift+C | Copy full path | | Ctrl+D | Bookmark folder |
| Ctrl+A / Ctrl+I | Select all / invert selection | | Ctrl+1 / 2 / 3 | Details / list / grid view |
| Num + / Num − | Select / deselect by pattern | | Ctrl+H | Show hidden files |
| Alt+F5 | Create archive | | Ctrl+B | Sidebar |
| Ctrl+Alt+H | Checksums | | F9 | Single / dual pane |
| Ctrl+Shift+S | Calculate folder sizes | | Ctrl+P | Preview panel |
| Shift+F10 | Context menu | | Alt+Enter | Properties panel |
| Ctrl+Shift+F10 | Windows shell menu | | Ctrl+` | Terminal pane |
| Ctrl+Shift+P | Command palette | | Ctrl+Shift+L | Light / dark theme |
| F1 | All shortcuts (editable) | | Ctrl+, | Settings |

## Customisation

Settings live in `%APPDATA%\EasyFile\config.json` and use the same keys as EasyStart: `theme` (`auto`/`dark`/`light`), `accent`, `iconStyle` (`glyph`/`real`), `fontSize` and `density`. Most options are also in Settings (Ctrl+,), which can import and export the file.

- `keyBindings` maps a command id to a gesture. Separate alternatives with `|`. The command ids are listed in the palette and in F1, where you can also rebind keys directly.
  ```json
  "keyBindings": { "file.copyToOther": "F5|Ctrl+Shift+5", "app.palette": "Ctrl+K" }
  ```
- `editor` holds the font, size, tab width, whether tabs become spaces, word wrap, whitespace display and line numbers.
- Behaviour options: `showHidden`, `confirmRecycle`, `verifyAfterCopy`, `archivesAsFolders`, `gitStatus`, `terminalShell` (`powershell`/`pwsh`/`cmd`/`wsl`), `terminalFollow` and `defaultView`.
- Other files in the same folder:
  - `folders.json` holds the view settings for each folder.
  - `session.json` holds your open tabs.
  - `log.txt` is the error log.
  - `backups\` holds the editor backups.

## Known limitations

- **WebP:** converting to WebP isn't available, because Windows has no WIC encoder for it. Reading WebP works if the system codec is installed.
- **7z:**
  - Creating `.7z` files relies on Windows' built-in `tar.exe` (libarchive), and its progress bar only shows activity, not percent done.
  - 7z files are created without a password.
- **Recycle Bin:** Windows won't put these in the bin:
  - Paths of 260 characters or more.
  - Items on network or removable drives.

  For those, Del explains why and does nothing; use Shift+Del (with its confirmation) if you really want them gone. Undoing a delete only works for items that went to the bin.
- **Archives:** you can't delete or edit files inside an archive, and adding files works for `.zip` only.
- **Git:** without `git.exe` installed, git status is an approximation. It reads the index and compares sizes and timestamps, then hashes files whose timestamps differ, and it applies `.gitignore` rules in a simplified form.
- **Context menu:** on Windows 11, the "Open in EasyFile" entry sits under "Show more options", because the new top-level menu needs a packaged (MSIX) app.
- **Preview handlers:** Office and PDF previews use whichever handlers are installed (Office, a PDF reader or Edge). They run in-process, so a faulty third-party handler can crash the app; the error is logged.
- **Markdown preview:** it uses the legacy WebBrowser control, so it has basic styling only.
- **Undo:** the undo history lasts only for the current session, and it can't undo permanent deletes or overwrites done by external programs.

## Uninstall

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\EasyFile\uninstall.ps1"
```

This stops the app and removes:
- the `EasyFile` scheduled task
- every HKCU key it may have created (`Software\Classes\Directory\shell\EasyFile`, `Directory\Background\shell\EasyFile` and `Drive\shell\EasyFile`)
- the Start menu shortcut
- `%LOCALAPPDATA%\EasyFile`
- `%APPDATA%\EasyFile`, unless you pass `-KeepUserData`

## Third-party licences

| Component | Licence |
|---|---|
| [.NET 10 / WPF](https://github.com/dotnet/wpf) | MIT |
| [AvalonEdit](https://github.com/icsharpcode/AvalonEdit) 6.3 | MIT |
| [SharpCompress](https://github.com/adamhathcock/sharpcompress) 0.50 | MIT |
| [DiffPlex](https://github.com/mmanela/diffplex) 1.9 | Apache-2.0 |
| [Markdig](https://github.com/xoofx/markdig) 1.6 | BSD-2-Clause |
| [FluentFTP](https://github.com/robinrodricks/FluentFTP) 55.1 | MIT |
| [SSH.NET](https://github.com/sshnet/SSH.NET) 2026.0 | MIT |
| [Bouncy Castle](https://github.com/bcgit/bc-csharp) 2.7 (used by SSH.NET) | MIT |
| [EasyWindowsTerminalControl](https://github.com/MitchCapper/EasyWindowsTerminalControl) 1.0.38 | MIT |
| [Windows Terminal](https://github.com/microsoft/terminal) control and ConPTY (Microsoft.Terminal.Control, conpty.dll; Microsoft-signed) | MIT |
| [Doto](https://github.com/oliverlalan/Doto) font | SIL Open Font License 1.1 (`Doto-OFL.txt` ships next to the exe) |

The unit tests use xUnit (Apache-2.0).
