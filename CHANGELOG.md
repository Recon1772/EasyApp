# Changelog

All notable changes to EasyStart and EasyFile (called NothingStart and NothingFiles before 4.0.0; one version number for both). Newest first.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow
[Semantic Versioning](https://semver.org/). The release workflow copies the section of each version
into its GitHub release, so keep the `## [x.y.z] - date` headings.

## [4.0.5] - 2026-12-11

### Fixed
- **EasyFile: saving Settings no longer undoes F9.** Switching single pane while Settings was open was put back on Save.
- **EasyStart no longer starts in safe mode after normal exits** when another program briefly had its state file open.
- **"Open EasyFile instead of File Explorer" works right after it is switched on** in an EasyFile that had never run before
  EasyStart started. Before, EasyStart noticed only after its own settings were saved or the PC woke up.

## [4.0.4] - 2026-12-10

### Fixed
- **Updating from NothingStart no longer leaves its old logon task behind.** With "Start EasyStart when I sign in"
  ticked in the installer, the old task stayed and EasyStart tried again at every start. With it unticked, the old task
  could switch starting at sign-in back on. A task left by 4.0.3 is removed as well.

## [4.0.3] - 2026-12-10

### Fixed
- **EasyStart and EasyFile no longer disturb each other's Windows key listener** when both run. Each took the other's
  hidden check key, so both listeners restarted every 30 seconds.
- **EasyFile shows its real version** in its settings, log and exported settings instead of 1.0.0.
- **Take ownership reports what really happened.** It could say "Ownership taken" when Windows had refused part of it.

### Security
- **Take ownership stays inside the folder you picked.** Windows' tools follow links and junctions, so a link inside the
  folder could change the owner and permissions of another place. It now stops when it finds a link, or a subfolder it
  can't look into. A locked folder may show two Windows prompts: one to open it, one for what's inside.
- **Take ownership and symbolic links no longer depend on your Command Prompt settings.** Commands that another program
  saved to run at every Command Prompt start (AutoRun) are not run as administrator any more, and unusual characters in
  names are kept as they are.

## [4.0.2] - 2026-12-10

### Changed
- **The grab text key is now Win+Shift+G** instead of Win+Shift+T, which Windows 11's Snipping Tool uses for its own
  text extractor, so EasyStart never got it. The old default in saved settings moves to the new key once; any other
  key you picked stays. Win+Shift+T can still be chosen in Settings > Keyboard shortcuts.

### Fixed
- **The media widget comes back after sleep.** When Windows dropped its media controls, the widget stayed hidden until
  EasyStart was restarted; now it connects again the next time the menu opens.

## [4.0.1] - 2026-12-10

### Fixed
- **Grab text (Win+Shift+T) closes an open menu first**, so the menu is no longer in the picture.
- **Text expansion keeps working after it is switched off and on quickly, and recovers by itself** when Windows
  refuses or silently drops its keyboard hook (the same retry and check as the Win key).

## [4.0.0] - 2026-12-09

### Changed
- **New names: NothingStart is now EasyStart, NothingFiles is EasyFile, and the project is EasyApp.** Install over
  the old version as usual. On the first start, settings, logs, the logon tasks, the "Open in EasyFile" menu entries,
  the links (now `easystart://` and `easyfile://`) and Icon Studio's backup list move to the new names once; what
  moved is written to the log and to `%LOCALAPPDATA%\EasyApp\renamed-from-nothing.txt`. Icons patched before the
  update keep working and can still be restored. Old `.nothingbackup` files still import. See "Updating from
  NothingStart / NothingFiles" in the README.

## [3.1.2] - 2026-12-08

### Fixed
- **Clearer log entries when something goes wrong** in text expansion, the pinned-tile menu (jump lists), saving
  notes and clipboard history on exit, and a few file clean-ups. Before, some of these failures were silent or
  didn't say what failed. Nothing changes in normal use.

## [3.1.1] - 2026-12-08

### Fixed
- **Long text-expansion snippets no longer show up in Windows clipboard history (Win+V) or cloud clipboard sync.**
  The snippet that is pasted for you, and your own clipboard text put back afterwards, are now marked "don't record".

## [3.1.0] - 2026-12-08

### Added
- **Clicking the taskbar Start button opens NothingStart** (any taskbar; click again to close). Right-click on Start
  still opens the Windows Win+X menu. On by default; switch it off in *Settings > General > Start button opens
  NothingStart*. It uses a mouse hook that only checks where left clicks land and stores nothing.

### Fixed
- **NothingFiles: a broken or slow preview handler (some PDF or CAD viewers) can no longer crash or freeze the app.**
  Previews now run in Windows' separate preview host, as in File Explorer. A handler that can't run there shows
  "No preview".
- **NothingFiles: Tab no longer traps the keyboard in the file lists.** Tab in the left list goes to the right list;
  Tab in the right list moves on to the next control (Shift+Tab goes back). "Switch pane" is still in the palette.
- **NothingFiles: Alt+Enter and Ctrl+Shift+F no longer fire while you type** in the filter box, the path box or the editor.
- **NothingFiles: numpad + and − (select / deselect by pattern) only act in a file list**, not when the sidebar or a
  tab header has focus.
- **Settings now say why the Win key opens Windows Start over an admin window** (Windows doesn't pass those keys on).

## [3.0.1] - 2026-12-08

### Security
- **Plugins in the app's own `plugins` folder only count as built-in when the app is installed in Program Files.**
  In a portable copy they are treated like plugins you added: off until you turn them on, and never run as administrator.
- **An approved plugin is checked more strictly.** Python's `__pycache__` files now count as part of the plugin, and
  its files are hashed again every few minutes instead of trusting file sizes and dates.
- **Plugin approvals in `plugins.json` are stored encrypted for your Windows account**, so another program can't
  simply write an approval in. After this update, plugins you added are off once: turn them on again in Settings > Plugins.
- **Plugins get only the basic Windows environment variables**, not every variable (tokens some tools keep there).
- **`nothingstart://` and `nothingfiles://` links only ever act as links.** Switches such as `--exit` or
  `--safe-mode` that come along with a link are ignored. Links are registered again in the new form at start.
- **NothingFiles only hands its command line to a copy running as you** (pipe owner check).
- **Shells, Explorer and Windows DLLs are always taken from the Windows folder**, never from the app's or the browsed
  folder; `git.exe` and PowerShell 7 are only found in PATH folders given in full.
- **New junctions are made directly through Windows, not through a `cmd` command line**, so a `%name%` in a folder
  name can't expand. A symbolic link with `%` in its path is refused when it would need administrator rights.
- **Extracting an archive refuses `name:stream` entries and folders that are links**, and stops with a message when
  the archive unpacks to more than the free space on the drive.
- **Text expansion pauses when it can't tell whether you are typing into a password box**, and no longer puts a
  password manager's private copy back on the clipboard as plain text.
- **The `>` command history is stored encrypted for your Windows account.**
- **Logs no longer hold typed paths or link text** (only their length), "Copy diagnostic info" shows
  `%USERPROFILE%` instead of your user name, and the `NF_DEBUG_KEYS` troubleshooting log skips plain typing.

## [3.0.0] - 2026-12-08

### Changed
- **The installer now installs into `C:\Program Files\NothingStart` and asks for administrator rights once.** Other
  programs can no longer swap the program Icon Studio runs as administrator. Settings, notes and Icon Studio icons stay
  per user and are kept. An older install in `%LOCALAPPDATA%\NothingStart` is moved over: its program files, Start
  menu shortcuts and Installed-apps entry are removed, and the "Open in NothingFiles" menu and links point at the new
  copy. Start at login is set up again for the new folder.

### Security
- **Icon Studio only asks for administrator rights from a copy installed in Program Files.** Portable and `install.ps1`
  copies skip icons that need administrator rights.
- **NothingStart.exe only uses .NET from its normal install location**, never from a `DOTNET_ROOT` setting another
  program could plant.

## [2.24.4] - 2026-12-08

### Security
- **Icon Studio's administrator helper no longer trusts files another program could edit.** It only uses Icon
  Studio's own data folder, writes its result only to a new file with its own name, refuses data or log folders that
  contain junctions or symbolic links, and a restore only writes `desktop.ini` text, deletes the folder's own
  `.win11icon.ico` and only deletes shortcut copies in a Start menu folder.
- **Files taken out of a downloaded archive keep the "downloaded from the internet" mark**, like Explorer, when
  extracting or opening a file straight from the archive, so Office still blocks macros and SmartScreen still checks
  programs. `.chm`, `.iso`, `.img`, `.vhd(x)`, macro Office files (`.docm`, `.xlsm`, `.pptm`), `.xll`, `.wsc`, `.sct`,
  `.search-ms`, `.library-ms`, `.settingcontent-ms` and `.diagcab` now ask before opening, like programs.
- **The Markdown preview no longer runs HTML or script.** Raw HTML is shown as text, images load only when embedded
  (`data:`), and clicking a web link opens it in your browser instead of inside the preview.

## [2.24.3] - 2026-12-08

### Security
- **Opening a folder from a zip or clone can no longer run commands through git.** A crafted `.git/config`
  (`core.fsmonitor`, a `filter` command, an `include` …) used to run when Files showed git status. Files now runs
  `git status` only for repositories whose config holds ordinary settings; for any other it reads `.git/index` itself.
- **A folder name with curly quotes (‘ ’ ‚ ‛) can no longer break out of the terminal bar's "follow folder" command.**
  PowerShell treats those as quotes; they are now escaped like `'` (also for PowerShell plugin paths).

## [2.24.2] - 2026-12-07

### Fixed
- **Share no longer fails with "Access is denied" on some files.** When Windows refuses to read a file where it lies,
  Files shares a temporary copy instead (files up to 500 MB).

## [2.24.1] - 2026-12-07

### Fixed
- **Share now opens the Windows share sheet.** In 2.24.0 the right-click "Share" did nothing (Windows refused its own
  command from our window). Files now asks for the share sheet directly, from the menu and the palette.

## [2.24.0] - 2026-12-07

### Added
- **Ctrl+N opens a new NothingFiles window** in the current folder. It is a separate process with its own tabs; it
  never overwrites the first window's saved tabs. (Needs `NothingFiles.exe`, which is beside NothingStart.exe.)
- **Ctrl + mouse wheel changes the view** (details, list, grid) one step per notch; wheel up = bigger.
  Command "Next view" is in the palette too.
- **Paste shortcut** (right-click in a folder, or the palette) makes a shortcut to the copied files or folders.
- **Share…** (right-click a file, or the palette) opens the Windows share sheet.

### Fixed
- Tab no longer gets stuck in the file list when only one pane is shown; it moves on like any other key.

## [2.23.1] - 2026-12-07

### Added
- **The portable zip includes `uninstall.ps1`.** Run it before deleting a portable folder: it removes that copy's
  logon task, "Open in NothingFiles" context menu, links and Icon Studio icons, so the PC is back as it was.
- **README: Uninstall and Known limits sections**, with a table of every change NothingStart can make to the PC and
  how each one is undone.

### Fixed
- **Uninstalling with "delete settings" now also deletes the logs** in `%LOCALAPPDATA%\Nothing`.
- **`uninstall.ps1` (install.ps1 copies) now undoes everything the installer's uninstaller does:** the NothingFiles
  context menu, logon task and Run value, the `nothingstart://` / `nothingfiles://` links, old "default file manager"
  entries, and NothingFiles' settings and logs. It only closes and removes things that belong to its own copy.

## [2.23.0] - 2026-12-06

### Added
- **Short confirmations in the Start menu.** Pinning, unpinning, copying a path or address, theme and accent
  changes, search on/off switches and clipboard-history actions now show a one-line message at the bottom of the
  menu (click it to dismiss). Errors, such as a busy clipboard, say so.
- **A tooltip on every button.** Buttons that show text get it as their tooltip; icon-only buttons have their own.

### Changed
- **One look across NothingStart, Files and Icon Studio:** one corner-radius scale (8 / 10 / 12 / 16, windows 16 or
  20), one mono font, and the same hover, pressed and disabled states on every button, chip, nav item and switch.
- **Sharper at 125–200 % display scaling:** every window rounds to whole pixels and scales icons in high quality.
- **"Reduce motion" is now called "Reduce animations"** in both apps' Settings and command palettes. Same setting,
  nothing to change.

## [2.22.0] - 2026-12-06

### Added
- **Restores open tabs after a crash.** Files saves its open tabs every few seconds while it runs. If it crashed or
  was ended, the next start brings them back, even with "Restore tabs on restart" turned off.
- **Settings > About > Open log folder and Copy diagnostic info.** "Copy diagnostic info" puts the version, Windows and
  .NET versions, the folders, and the last warnings and errors from the logs on the clipboard, ready for a bug report.

### Changed
- **One log folder:** `%LOCALAPPDATA%\Nothing\logs` holds NothingStart.log, NothingFiles.log and IconStudio.log.
  Each rolls over at 1 MB and keeps 4 older files. Old `log.txt` files in `%APPDATA%` are left where they are; you
  can delete them.
- **Files keeps running after an unexpected error** (with a message), in the same way as NothingStart. It stops only
  when that isn't safe: out of memory, or errors repeating in a loop. A crash is logged as FATAL.

## [2.21.0] - 2026-12-06

### Added
- **Pins from the keyboard.** On Home, Down from the search box goes to the first pin and the arrow keys move
  through the grid (Up from the top row goes back to search). Ctrl+Shift+Left / Ctrl+Shift+Right, or "Move left" /
  "Move right" in a tile's menu, move a pin one place within its group.
- **System shortcut order.** Settings > Start menu > Shortcut column now has up/down buttons to change the order of
  the shortcuts within their group, not only show or hide them. The order is saved and travels with settings export.

### Changed
- **Space always types a space** in the search box. It used to open the preview after you had moved through the
  results with the arrows. The preview now has its own key, Ctrl+Shift+Space (rebindable in Settings > Keyboard).
- **If NothingStart stops responding, the Win key goes to Windows,** so the normal Start menu opens instead of
  nothing. The same holds for NothingStart's other Win shortcuts and NothingFiles' Win+E. (If NothingStart closes
  or crashes, Windows already got its keys back.)

### Fixed
- **Pins that can't be saved are no longer lost silently:** a tray notice says so once, and the log has the details.

## [2.20.0] - 2026-12-06

### Changed
- **Icon Studio: safer patching.**
  - **One change at a time.** Only one icon change runs at once, across the Icon Studio window, the startup check,
    a second NothingStart, the administrator helper and the uninstaller. If another is running you see "Icon Studio is
    busy" and nothing changes. Each change reloads the backup list first, so two windows never overwrite each other's backups.
  - **"Patch all" is all or nothing.** If one item fails, every item already patched in that batch is put back
    exactly as it was before. That includes items that already had an Icon Studio icon. If NothingStart closes
    halfway through a batch, the next start offers to undo it or keep it. Items that need administrator rights are
    listed before a batch starts, so you can skip them or cancel.
  - **Restore defaults fully undoes.** Showing or hiding Desktop icons is now backed up and put back by Restore all and
    by uninstalling. Restore all also refreshes the icon cache. Restore no longer overwrites an icon that Windows or an
    app has changed since; it leaves that icon as it is and says so.
  - **Cleaner icon cache refresh.** "Restart Explorer" now closes Explorer cleanly through Windows' Restart Manager,
    clears the icon cache while Explorer is closed, then starts it again with its folder windows, instead of killing
    every explorer.exe. The light refresh waits for `ie4uinit` and reports the result.
  - **Files in use** (desktop.ini, shortcuts) are tried again for about a second. After that the message names the
    file, and nothing is left half changed.
  - **Icons reset by Windows or app updates** are found at startup and when Icon Studio opens. You can re-apply them,
    forget them, or decide later.

## [2.19.0] - 2026-12-06

### Added
- **"Open NothingFiles instead of File Explorer"**: one switch (Files › Settings › Windows integration, NothingStart
  Settings › File manager, the tray menu or the command palette) that sends Win+E and other apps' "Show in folder"
  (browsers, VS Code, download lists, "explorer /select") to NothingFiles, with the file selected. It works while
  NothingStart or NothingFiles is running and changes nothing in Windows: when NothingFiles is closed, missing or has
  crashed, File Explorer opens as usual. Explorer windows you open yourself, and Files' own "Reveal in Explorer", stay
  in File Explorer. The Explorer window may show for a split second before NothingFiles takes over.

### Changed
- The old "Make NothingFiles the default file manager" option is gone. It pointed Windows straight at NothingFiles.exe,
  so Win+E broke if the exe was missing. On first start, anything it left in the registry is removed (other folder
  menu entries are kept), and if it was on, the new switch is turned on instead. The separate "Win+E opens
  NothingFiles" switch is now part of the new one.

## [2.18.0] - 2026-12-06

### Added
- **Files: show or hide file name extensions.** Right-click empty space › NothingFiles › "Show / hide file name
  extensions", the More menu, the command palette (Ctrl+Shift+P, a shortcut can be set in Settings › Keyboard), or
  Settings › Browsing. Off shows report.pdf as "report"; folders and names like .gitignore stay whole. Rename and the
  tooltip still show the full name. On by default.

## [2.17.1] - 2026-12-06

### Fixed
- **Icons show up at once after scrolling a big folder.** With "real Windows icons" on, scrolling through a folder of
  thousands of programs or shortcuts queued every icon that passed by, and the next folder's icons could take over a
  minute to appear. Leaving a folder now drops the queue, and the rows on screen load first.
- **Less memory for icons:** icons stored inside each file (programs, shortcuts) are kept for the last 500 files
  instead of up to 5,000.

### Changed
- **Folders open up to 6x faster while an accessibility tool runs** (screen readers, voice control, some password
  managers and window tools): 1.8-2.3 s down to about 0.3 s per folder in tests. Screen readers now read each file as
  one item, e.g. "report.pdf, PDF file, 2.1 MB, modified 2026-12-06 10:07", instead of a table of separate cells.
- Folders open a little faster otherwise (about 15 % less work after each folder opens): fewer rows are built off-screen.
- **NothingStart is ready sooner after it starts:** the Win key and tray work after about 0.66 s instead of 1.0 s;
  the menu is pre-drawn right after.
- **Icon Studio no longer loads at every start** just to check patched icons (about 14 MB less memory); it loads only
  if a patched icon's file is missing, or when you open it.

## [2.17.0] - 2026-12-06

### Added
- **Right-click shows the Windows menu** in folders and search results: 7-Zip, VS Code, Git and other add-ons appear
  directly, with Files' items on top (open in new tab / other pane, copy path, copy / move to other pane, bookmark)
  and the rest under "NothingFiles". Windows' Delete, Rename, Cut, Copy and Paste run through Files, so Ctrl+Z still
  works. Settings › Browsing › "Use the Windows right-click menu" brings back the themed menu. The Recycle Bin,
  archives, servers and This PC keep the themed menu. Shift+F10 / the menu key open the same menu.
- **Paste and drop "virtual" files**: files copied from inside a zip in File Explorer, Outlook attachments and other
  programs' items (all of them, with their folders, not only the first one).
- **Dragging files out works like File Explorer**: other programs get Explorer's drag picture and formats.
- **Drives update at once**: USB sticks, cards, discs and mapped network drives (also `net use` and disconnects) show
  up and disappear in the sidebar and This PC straight away. Tabs on a removed drive move to This PC with a note.

### Changed
- **Folders refresh without flicker** when files change on disk (or on Ctrl+R): only the changed rows update, so the
  selection, scroll position and icons stay. A case-only rename shows the new spelling.

## [2.16.0] - 2026-12-06

### Changed
- **Files copies, moves, deletes and renames with Windows' own file engine** (the one File Explorer uses): Windows'
  progress window, Retry / Skip when a file is in use, the administrator prompt for protected folders, long paths,
  and OneDrive online-only files are downloaded as they are copied. The task list still shows progress, and Pause
  and Cancel still work.
- Replace / Skip / Keep both is still asked by Files first (also for single files inside a folder being merged).
  A replaced file goes to the Recycle Bin before the new one is copied, so Ctrl+Z still brings it back; if the new
  one does not arrive, the old one is put back at once.
- Batch rename, remote and archive panes, and folder sync keep their own engine.

### Added
- **Redo (Ctrl+Y)** for rename, move, delete to the Recycle Bin and new folder / new file, after a full undo. A new
  file operation ends what can be redone. The status bar shows the next redo step.
- Clear messages for files in use, access denied, read-only or write-protected drives, paths and names that are too
  long, invalid names, a full disk, and OneDrive / cloud errors (sync app not running, offline, sign-in needed, file
  busy syncing). Unknown errors show Windows' own text and the error code.

## [2.15.1] - 2026-12-06

### Removed
- The unused `runElevated` setting (its switch, "Run elevated at login", was removed in 2.13.0). Config files and
  imported backups or settings files drop it when they load (`schemaVersion` 2).

## [2.15.0] - 2026-12-06

### Added
- **Find a setting:** a search box at the top of the Settings sidebar (both apps; Ctrl+F or Ctrl+E) searches every
  page, Files' settings included. Picking a result opens its page, scrolls to the setting and outlines it for a moment.
- **Reset this page:** puts one page's settings back to their defaults (nothing is saved until Save; Cancel undoes it).
  Profiles, rules, aliases, macros and pins stay. Not offered where a setting changes Windows (Advanced, Files'
  Windows integration).
- **Export / Import settings (.json)** in NothingStart's Privacy & data: preferences only, without pins, profiles,
  macros, aliases or history. Import lists what will change and saves your current settings to the backups folder first.
- A **RESTART** mark on Files settings that only work after Files starts again (restore tabs, start folders).

### Changed
- Every setting has a one-line description; the longer explanation shows when you point at it.
- Long tooltips wrap instead of running off the screen.
- Both apps' config.json files carry a `schemaVersion`. Older files are upgraded step by step when they load and when
  they are imported (backups, Files exports, settings files); a file from a newer version still loads.

## [2.14.0] - 2026-12-06

### Changed
- Settings has a sidebar now: General, Appearance, Start menu, Search, Productivity, File manager, Keyboard shortcuts,
  Icons, Privacy & data, Advanced and About, one page at a time with sub-headers, instead of one long scroll.
- NothingStart's Settings has a **File manager** page with Files' own settings (look, layout, safety, browsing,
  terminal, editor), saved with the same Save button. Files' own Settings window (Ctrl+,) has the same sidebar.
- **Advanced** collects the switches that change how Windows or other programs reach the apps: plugins,
  `nothingstart://` links and Files' Windows integration (default file manager), under a warning.
- Clearing recent files, command history and search history now sit together under Privacy & data. Files' settings
  shown inside NothingStart no longer repeat the network switch, export/import, data folder and log (NothingStart's
  own cover both apps).

### Added
- The grab-text key can be changed in Settings > Keyboard shortcuts (it was config.json only).
- Settings > Icons has an "Open Icon Studio" button.

### Fixed
- Files: "Show tray icon" is greyed out, with the reason, while Win+E or close-to-tray needs the tray (turning it off
  did nothing then).
- Files: the "Allow network features" hint no longer says no feature uses the network (SFTP and FTP locations do).
- "Forget the icons picked one by one" is now a button; the icons are forgotten on Save, and Cancel keeps them.

## [2.13.10] - 2026-12-06

### Fixed
Shortcuts that worked only sometimes (`POLISH_NothingStart.md` section 1, `POLISH_NothingFiles.md` section 2).
- NothingFiles' Win+E no longer stops for good when Windows drops its keyboard hook (it does this without warning when
  the app is briefly busy). It is retried, checked every 30 seconds, reinstalled after sleep and unlock, and a notice
  says so if Windows keeps refusing it.
- After pressing Win in an administrator window, typing a plain "e" no longer opens NothingFiles (and the fallback key's
  letter is no longer eaten in NothingStart). The apps now check that Win is really held.
- NothingStart's Win key could stop working, or open and close the menu at once, after waking the PC. Only one keyboard
  hook ever runs now, and all shortcuts are registered again after sleep and after unlocking the PC.
- A shortcut Windows refuses (taken by another app) now gives one notice saying which and why, also for the snap keys
  and the fallback key, instead of only a line in the log.
- NothingFiles: Del, F2, Enter and Ctrl+C work right after a delete, a folder reload or a closed dialog, without
  clicking the list first. A key whose command can't run is passed on instead of swallowed.

### Changed
- All shortcuts of each app (system-wide keys, Win-key keys and in-app keys) now live in one table, so keys used twice
  are noted in `log.txt`.

## [2.13.9] - 2026-12-06

### Fixed
Settings fixes from the settings audit (`POLISH_Settings.md`, X1 to X4).
- A settings save that fails (for example a read-only `config.json`) is no longer silent. NothingStart's and
  NothingFiles' Settings windows show what went wrong and stay open, so nothing you changed is lost; NothingFiles only
  says "Settings saved" when it really was. Importing NothingFiles settings reports a failed save too.
- Settings are saved in one step: a temporary file is written and flushed to disk, then swapped in, and the previous
  file is kept as `config.json.bak`.
- Saving a Settings window now saves only what you changed in it, on top of the settings as they are at that moment.
  Changes made elsewhere while it was open are kept: in NothingFiles workspaces, saved searches, sync pairs, plugin
  actions and the tray's Win+E toggle; in NothingStart for example a search plugin switched from the palette while
  another one was changed in Settings. If the same setting was changed in both places, the window's value wins and
  this is noted in `log.txt`.
- Two errors that were ignored are now handled: a damaged settings file that can't be copied aside is logged (and the
  message no longer claims it was kept), and "Open log" in NothingFiles' Settings says so when Notepad can't start.

## [2.13.8] - 2026-12-06

### Fixed
Icon Studio fixes from the settings audit (`POLISH_Settings.md`, P6 to P9).
- "Revert All Patched" now asks once to restore protected items (for example shortcuts for all users) as administrator,
  instead of skipping them. Afterwards it lists which items were restored and which were not, with the reason for each.
- Restoring a folder icon puts `desktop.ini` back with exactly the attributes it had before (for folders patched from
  this version on; older backups still get Hidden + System).
- Patched icons need their files in `%LOCALAPPDATA%\NothingStart\IconStudio\PatchedIcons`. If some are missing,
  NothingStart now says at startup which items are affected and offers to re-create the files or restore the original
  icons. The Backups & Cache page warns not to delete that folder.
- Errors that Icon Studio used to ignore silently (icon cache refresh, Explorer restart, cleaning up old icon files,
  moving the old backup list, the administrator helper's result file) are now written to
  `%LOCALAPPDATA%\NothingStart\IconStudio\log.txt`, and an Explorer that could not be started again is reported.

## [2.13.7] - 2026-12-06

### Fixed
Icon Studio undo history fixes from the settings audit (`POLISH_Settings.md`, P1 to P5).
- A damaged backup list (`backups.json`) no longer silently starts an empty undo history. The damaged file is kept as
  `backups.corrupt-<date>.json` and the previous copy (`backups.json.bak`) is loaded instead. If that copy is damaged
  too, a message explains it and no icon is changed until you press OK, so the damaged file is never overwritten.
- The backup list is saved in one step, keeping the previous version as `backups.json.bak`, so a crash or power cut
  while saving can't leave it half written.
- Each patch now saves its backup before changing anything. If the patch then fails (for example when you decline the
  administrator prompt), everything it changed is put back and no stale backup is left behind.
- A file-type patch (the extension link and its icon) is applied as one unit: either both or neither.
- An icon's old `.ico` file is only deleted after the new icon is in place, so a failed patch no longer leaves a blank icon.

## [2.13.6] - 2026-12-06

### Fixed
NothingStart fixes from the audit (`POLISH_NothingStart.md`, M1 to M6).
- Notes are saved in one step, so a crash or power cut while saving can't leave them empty or cut short. The previous
  version is kept as `notes.txt.bak`, and a save that fails shows a notice instead of failing silently.
- If the grab text key (Win+Shift+T) is taken by another app or isn't a valid key, or a grab can't start, a notice
  says why.
- A shortcut whose action can't run right now (for example Ctrl+Tab with the window switcher off) no longer eats the key.
- While typing in Notes, menu shortcuts such as Ctrl+Shift+V or Ctrl+Tab go to the text. Esc, the command palette
  (Ctrl+Shift+P) and Settings (Ctrl+,) still work.
- An unexpected error now shows a short notice the first time (a failed file action always does) and NothingStart keeps
  running; it only stops when going on isn't safe (out of memory, or errors repeating in a loop).
- The menu takes the keyboard focus more reliably when another app (such as a full-screen game) is in front, so typing
  goes to the menu and a click outside closes it.

## [2.13.5] - 2026-12-06

### Fixed
Start-key fixes from the NothingStart audit (`POLISH_NothingStart.md`, H1 and H2).
- If Windows refuses NothingStart's keyboard hook, it now tries again (after 0.5, 1, 2, 5 and 10 seconds, then every
  minute). Settings shows the real state of the Win key (on, retrying or failed) instead of always "on", and a tray
  notice appears if it keeps failing.
- Every 30 seconds NothingStart checks that Windows hasn't silently removed the hook, and reinstalls it if so.
- Win+E (with NothingFiles as the default file manager) no longer reads a file from disk on each press. A slow disk
  could make Windows remove the hook, so the Win key stopped working until a restart.

## [2.13.4] - 2026-12-05

### Fixed
More NothingFiles fixes from the code audit (`POLISH_NothingFiles.md`).
- "Show more options" on items from several folders (search results) now acts on every selected item. Before, the
  items outside the first one's folder were silently left out.
- Opening a folder in NothingFiles while it is still starting (or two at once) no longer loses the folder. If the
  running copy really can't be reached, a message lists what was not opened.
- Open tabs (`session.json`) and folder views (`folders.json`) are saved all-or-nothing, so a crash or power cut
  while saving no longer loses every tab.
- Errors when opening a file, deleting permanently, undoing, calculating folder sizes or typing a path now name
  the file or step, and a deleted folder no longer breaks the properties panel.
- The Shift+Del confirmation says when some folders could not be read (before, their contents silently counted as 0).
- Smaller fixes: a closed tab no longer reloads its folder in the background; the free space shown for a share
  belongs to the folder you're in; turning the Win+E takeover off and on quickly can't install it twice; shell menu
  extensions are released right away; a cloud file whose sync status can't be read no longer shows "Syncing";
  several silent errors are now logged.

## [2.13.3] - 2026-12-05

### Fixed
NothingFiles fixes from the code audit (`POLISH_NothingFiles.md`).
- Choosing Open or Run as administrator from "Show more options" with several programs or scripts selected now asks
  first and lists every full path. Before, the confirmation only appeared for a single file.
- Plugging in a USB stick, card reader or optical drive no longer freezes the window: the drive list in the
  sidebar is now read in the background.
- The text editor no longer hides a failed reload when a file changes on disk. It shows a message, tries again
  next time the editor is activated, and Save still warns before overwriting the newer file.

## [2.13.2] - 2026-12-05

### Changed
A speed round for the Start menu (measurements in `PERFORMANCE.md`).
- The menu opens faster with widgets on: the dot-matrix clock no longer rebuilds all its dots on every open
  (first frame about 50 ms → 27 ms with every widget on).
- The first open after NothingStart starts is as fast as later ones (about 210 ms → 50 ms): once the app list has
  loaded, the menu opens and closes once out of sight, without taking focus. It uses about 33 MB more memory before
  your first open (the same memory the first open used to take).
- The dot-grid ripple when the menu opens uses about 60 MB less memory. Its edge is now crisp instead of a soft fade.

## [2.13.1] - 2026-12-05

### Security
Importing settings (a NothingStart backup, or a file in NothingFiles' Settings > Import) is safer. Everything skipped
is listed in the import preview; what you already have on this PC is always kept.
- Pins, workspace items and search aliases from the file are skipped when they point at something other than an
  installed app or a file on this PC (outside Downloads and Temp), or at a link that isn't a web address.
- Text expansion stays on or off as it is on this PC, and the "Never expand in" list is kept. The preview lists
  every expansion code the file adds, with the text it types (and a note when it pastes your clipboard).
- A Files connection from the file never arrives with a trusted server key, so you are asked to check the server on
  the first connect. A connection that changed server gets a new identity, so a password saved for your own
  connection is never sent to it.
- Network paths (`\\server\share`) from the file are skipped: start folders, bookmarks, network locations, sync
  pairs, saved searches, Files workspaces, key files, pinned folders, folder pins and workspace items. Opening one
  makes Windows send your sign-in details to that server.

## [2.13.0] - 2026-12-05

### Security
- `nothingstart://search/...` links can no longer open the menu with a search that runs something on one Enter: a
  search starting with the command runner's prefix (`>`), the workspaces prefix (`%`), or "kill"/"end" is refused
  with a message. Ordinary search links still work, and the command line is unchanged.
- Importing a settings backup no longer adds jump-list pins (they can start a program with arguments). Pins you
  already have on this PC are kept; the import preview says how many from the file were skipped, so you can pin them
  again by hand.

### Removed
- "Run elevated at login" (Settings > Startup) and `install.ps1 -Elevated`. NothingStart is installed in a folder any
  program running as you can change, so an elevated copy could be misused to get administrator rights without a
  prompt. If your logon task still runs elevated, NothingStart switches it back to normal rights on its next start
  (when it was started elevated) or asks once (one administrator prompt). The Win key again opens the Windows Start
  menu while an administrator window has focus.

## [2.12.6] - 2026-12-05

### Fixed
- Saving Settings no longer undoes a quick toggle or palette change made while the Settings window was open. Only
  the settings you changed in the window are written; everything else keeps its newest value.
- Safe mode no longer saves settings from palette commands (theme, accent presets, reduce motion, widgets row) or
  other automatic saves. The Settings window's Save button and settings import still save, so a setting that
  causes problems can be turned off from safe mode.
- If the settings file was locked when the app started, saving now resumes as soon as the file can be read again:
  your saved settings are kept and the changes made since are added to them. Before, nothing was saved until a restart.
- NothingFiles: Send to on search results now sends every selected item, also when they are in different folders.
  Before, only the items from the first item's folder were sent.

## [2.12.5] - 2026-12-05

### Fixed
- Deleting a folder on an SFTP or FTP server no longer empties a Windows junction inside it when the server reports
  the junction as an ordinary folder. NothingFiles now asks the server to remove each folder as it is first, which
  removes a junction (or an empty folder) without touching what it points to, and only opens a folder the server
  refuses to remove.
- Uploading to an FTP server with Replace no longer deletes the old file before the new one is in place. The old
  file is kept under a temporary name until the new one has its real name, and is put back if that fails.

## [2.12.4] - 2026-12-05

### Fixed
- Undoing a move of a folder between drives (Ctrl+Z) now runs as a task you can cancel. If it stops part-way
  (cancelled or a file in use), NothingFiles says how many files were moved and where the rest are, and offers to
  move them back.
- Saving in the text editor and the hex editor is now all-or-nothing: the new version is written in full first and
  only then swapped in, so a failed save (disk full, file in use) leaves the old file untouched. The hex editor no
  longer writes changes into the file in place.
- A cancelled or failed file split removes the part it was writing, and parts already made can be removed with
  Ctrl+Z (a failed split now reports how many parts were made).
- A failed image convert no longer leaves a `.nfpart` file behind, and convert and the editor no longer use a fixed
  temporary name that could hit an existing file.

## [2.12.3] - 2026-12-05

### Fixed
- A batch rename that was interrupted (NothingFiles closed or killed in the middle, or a failed undo of a half-done
  batch) no longer leaves files with random `~nf-….tmp` names. Before renaming, NothingFiles writes down the old and
  new names; if a batch didn't finish, it offers on the next start to finish the rename or put the old names back.
- The duplicate finder checks the files again just before deleting: a group is only touched if a copy you keep is
  still there and still identical, and a marked file that changed since the scan is left alone.
- The duplicate finder no longer lists one file as its own duplicate when two search folders are the same place under
  different paths (a mapped or subst drive, a junction, a network path).
- If the Recycle Bin fails part-way through a large delete, the items it did move can now be restored with Ctrl+Z.

## [2.12.2] - 2026-12-05

### Fixed
- Downloading from a server over a file on this PC now sends the old file to the Recycle Bin only once the download is
  complete, and the download can be undone (Ctrl+Z brings the old files back). On a drive without a Recycle Bin an
  existing file is kept and not replaced.
- When names on the server differ only in letter case (Readme.txt and README.txt), NothingFiles now asks before
  downloading (keep both, skip the extra ones, or cancel) instead of letting one overwrite the other.
- Replacing a file on an SFTP server that can't swap files in one step no longer deletes the old file first: it is
  renamed to a backup name, the new file is put in place, and only then is the backup removed. If a step fails, the
  original is put back.
- Deleting a folder on an FTP server no longer empties folders the server can't confirm aren't links: you are asked
  first, and can keep their contents. Removing a folder on FTP now only ever removes an empty folder.
- Renaming on a server now re-reads the folder first and refuses a name that is already taken, because many FTP
  servers would silently replace that item.

## [2.12.1] - 2026-12-05

### Fixed
- Sync in NothingFiles now copies first and deletes last, and copies each file under a temporary name. The old version
  of an updated file goes to the Recycle Bin only once the new copy is complete, so a failed or cancelled sync never
  leaves a file with neither version. The whole sync can be undone in one step (Ctrl+Z).
- Before the sync preview, a strong warning with the numbers appears when one folder is empty, when the plan would
  delete more than half of the files on one side, or when a saved pair's drive is not the one used at its last sync
  (for example a different USB drive on the same letter).
- Sync refuses two folders where one is inside the other, or that are the same folder reached through another path
  (network path, mapped or subst drive, or link).

## [2.12.0] - 2026-12-05

### Changed
- NothingFiles' Settings > Export now writes a settings file with a format name and version. Files exported by
  older versions still import, in NothingFiles and in NothingStart's settings import.

### Fixed
- Settings are no longer lost when `config.json` is briefly locked at start (by the other copy of Files, antivirus or
  OneDrive). Both apps now retry, and if the file still can't be read they run on default settings without saving over
  it or its last good copy, and say so. The last good copy is only ever made from settings that loaded correctly.
- NothingFiles' Import only accepts NothingFiles settings files. It lists what will change, asks first, and saves your
  current settings to `settings-backups` before importing. Any other file is refused and nothing changes.
- Files inside NothingStart and the standalone NothingFiles.exe no longer overwrite each other's settings: each save
  keeps the changes the other one made. A settings import from NothingStart can no longer be undone by a running Files.
- NothingStart's settings import refuses to start when it can't read NothingFiles' settings for the safety copy, so
  that copy always includes them.

## [2.11.3] - 2026-12-05

### Fixed
- Replacing a file in NothingFiles can no longer lose it. The new copy is written under a short temporary name
  first, and the old file goes to the Recycle Bin (or, on drives without one, is deleted) only after the copy is
  complete. A failed or cancelled copy now leaves the old file exactly where it was, very long file names (250
  characters) replace correctly, and Undo brings the replaced file back.
- Copying or moving a file onto itself through another path (a network path, mapped or `subst` drive, or a junction)
  is now recognised and skipped with a clear message, instead of deleting the file.
- A file that happens to have the temporary copy name (`name.nfpart`) is no longer deleted by a copy.

## [2.11.2] - 2026-12-05

### Fixed
- Win+E now opens NothingFiles while it is the default file manager. Recent Windows 11 builds ignore the per-user
  Win+E setting, so NothingStart (which already watches the Win key) now catches Win+E itself while that setting is on.

## [2.11.1] - 2026-12-05

### Fixed
- "Make NothingFiles the default file manager" now also shows in Settings (and the command palette) when Files is
  opened from NothingStart. It points Windows at the NothingFiles.exe installed next to NothingStart.

## [2.11.0] - 2026-12-05

NothingFiles can now take over from File Explorer as your file manager. File Explorer keeps running as the
taskbar, tray and desktop; nothing in Windows itself is replaced.

### Added
- **Default file manager** (NothingFiles Settings > Windows integration, off by default; also in the command
  palette): Win+E, double-clicking folders and drives, folder shortcuts and links, and "Show in folder" from other
  apps open NothingFiles ("Show in folder" opens the folder; Windows doesn't pass on which file to select). Only per-user settings change, no administrator rights needed. Control Panel, Recycle
  Bin, This PC on the desktop, Libraries and other special places keep opening in File Explorer.
- **Easy undo:** turning it off, uninstalling, or running `NothingFiles.exe --restore-explorer` puts back exactly
  what was there before. If NothingFiles fails to start three times in a row while it is the default, File
  Explorer is restored automatically and you get a message.
- **Send to** in the right-click menu (zip, desktop shortcut, mail, your Send To shortcuts).
- **New** in the right-click menu now also lists the file types Windows offers (Word document, Excel worksheet…).
- Sidebar: the folders you pinned to Quick Access in File Explorer, and a **Libraries** section.

### Changed
- The right-click entry for the full Windows menu is now called **Show more options**.

## [2.10.1] - 2026-12-05

### Changed
- Plugins that come with NothingStart (such as the colour search) now also run while NothingStart runs as
  administrator ("Run elevated at login"). Plugins you added yourself still don't run then, so they never get
  administrator rights; Settings > Plugins says so.

## [2.10.0] - 2026-12-05

Plugins: NothingStart and NothingFiles can now use plugins from outside, written as programs or as PowerShell
or Python scripts. See [PLUGINS.md](PLUGINS.md) to write one.

### Added
- **Plugins** (Settings > Plugins): a plugin can add search results, command-palette actions (which can get a
  shortcut) and widgets to NothingStart, and palette actions to Files that work on the selected files. The plugin
  list shows who made each plugin, what it adds and why it is off; turn plugins on or off, remove them (to the
  Recycle Bin), open the plugins folder and reload it.
- **Plugins can't freeze or crash the apps:** each runs as its own program for each request, with a time limit
  (1.5 s for search, 15 s for actions). One that crashes or doesn't answer in time 3 times in a row is turned off,
  with a message saying why. Plugins don't run in safe mode or while NothingStart runs as administrator.
- **Safety:** plugins you add start off, and turning one on shows a warning first (a stronger one for scripts).
  If a plugin's files change after you turned it on, it is turned off and asks again. A plugin can only copy,
  paste or open a web address or a file on this PC, or run its own actions.
- **Script plugins:** a PowerShell (.ps1) or Python (.py) script can be a plugin. It gets the search as JSON and
  answers with JSON.
- **Command line:** `NothingStart.exe action theme.dark`, `NothingStart.exe workspace "Thesis"`,
  `NothingStart.exe search "notes"`, `NothingFiles.exe open "C:\folder"`. They also work while the app is running.
- **Links** (off by default, Settings > Plugins): `nothingstart://action/…`, `nothingstart://workspace/…`,
  `nothingstart://search/…` and `nothingfiles://open?path=…` from other apps, shortcuts or web pages.
  NothingStart asks before a link runs an action or opens a workspace, and Files only opens folders on this PC.
  Actions that clear or reset something without asking can't be run this way, and actions that delete anything
  keep their normal confirmation.

### Changed
- The colour tool (type `#ff8800`, `rgb(…)` or `hsl(…)`) is now a plugin that comes with NothingStart, and the
  example in PLUGINS.md. It works as before; its results now appear under PLUGINS, a moment after you stop typing.
- Search sources that take a moment now run side by side, so a slow one no longer holds back the others.

## [2.9.0] - 2026-12-05

Make it yours: a layout editor, profiles, Icon Studio icon packs, an accent from your wallpaper and a dot-matrix clock.

### Added
- **Layout editor** (Settings > Layout): move the search box, pinned apps, pinned folders, widgets row, Recent and
  notes, quick toggles and system shortcuts up or down, make each one small, medium or large, or hide it. Quick
  toggles and system shortcuts can also sit in the wide left part. A hidden search box still takes what you type and
  appears as soon as you start. "Reset to default layout" is in Settings and the command palette.
- **Compact mode** for small screens: 4 columns, small tiles, no widgets row or Recent and notes. Switch it on in
  Settings > Layout or the palette; it also turns on by itself on a screen too small for the full menu.
- **Profiles** such as Study, Work and Personal, each with its own pins, groups, pinned folders, widgets, layout,
  theme, accent and icon pack. Switch with the profile button at the top of the menu, from the command palette, or
  automatically by time of day (Settings > Profiles, off by default; a profile you pick by hand stays until the next
  rule starts). A new profile starts as a copy of the current one. Your current setup becomes the first profile,
  "Personal", with nothing changed.
- **Icon packs from Icon Studio:** pick a pack exported with Icon Studio's "Export full icon pack" (Settings >
  Icon pack) and pinned apps, folders and groups get the icon that fits them. Pick one icon per item with
  right-click > "Icon from pack…", or keep an item's original icon. Anything the pack has no icon for keeps its own.
- **Accent from wallpaper** (Settings > Accent): the accent becomes the main colour of your wallpaper, made darker
  or lighter so text on it and in it stays readable in both the light and dark theme. It follows a new wallpaper or
  slideshow; a grey wallpaper keeps the colour you picked.
- **Dot-matrix clock** widget (off by default, Settings > Widgets).
- **Glyph-style animations:** the dot grid lights up from the Start corner when the menu opens, and pinned tiles
  light a small accent dot and lift a little on hover. Off with Reduce motion or Windows "Animation effects" off.
- Settings export includes profiles, layout, icon pack choices and the new settings.

## [2.8.0] - 2026-12-05

System tools: screen text grab, per-app volume mixer and process search.

### Added
- **Grab text from screen:** press Win+Shift+T (or use "Grab text from screen" in the command palette), drag around
  any text on screen, and Windows' own offline OCR reads it. Check or edit the text, then press Enter or Copy. It
  goes to the clipboard like any other copy, so it also lands in clipboard history. Uses the OCR languages installed
  in Windows; with several installed, pick one in the box. The key can be changed or turned off with
  `textGrabHotkey` in config.json (`"Off"`).
- **Volume mixer:** the arrow next to the quick volume slider shows every app that is playing sound, each with its
  own slider and mute button, and the output devices (speakers, headphones, …) to switch between. Also in the
  palette: "Volume mixer" and "Switch audio output to the next device". Windows has no public way to change the
  output device, so switching uses the same unofficial Windows interface other volume tools use; if a future
  Windows changes it, switching stops working and the rest of the mixer carries on.
- **End or restart apps from search:** type `kill` or `end` and an app name ("kill chrome") to see matching running
  apps with their memory use. Ending always asks first. Apps with a window can also be restarted: they are asked to
  close (nothing is forced), then started again. Critical Windows processes are never listed. Palette: "End or
  restart a running app…"; it can be switched off in Settings > Search.

## [2.7.0] - 2026-12-04

Productivity tools: text expansion, macros and a focus timer.

### Added
- **Text expansion** (off until you turn it on): right-click a pinned clipboard snippet > Set expansion code
  (for example `;addr` or `;sig`). Typing that code in any app replaces it with the snippet. Snippets can include
  `{date}`, `{time}`, `{date:yyyy-MM-dd}`-style formats and `{clipboard}`. Turn it on or off with the new "Expand"
  quick toggle, the command palette or Settings (under "Clipboard history").
  - Privacy: it watches typing only while it is on, keeps just the last 32 characters in memory to spot a code, and
    never saves or logs what you type. It pauses in password boxes, in apps you list (KeePass, KeePassXC,
    1Password and Bitwarden by default) and in apps running as administrator.
  - Some antivirus tools flag any app that watches the keyboard. NothingStart's keyboard watcher for text expansion
    is only present while the feature is on.
- **Macros:** chain command palette actions into one named action, with an optional wait after each step, in
  Settings > Macros. Each macro appears in the palette as "Macro: name" and can get a shortcut. Macros can only use
  actions from the palette.
- **Open workspace: name** in the command palette for each workspace (so a macro can open one).
- **Focus timer widget:** work and break rounds (25 and 5 minutes by default, changeable in Settings > Widgets),
  start/pause, skip and reset, and a round counter. A quiet notification shows when a phase ends. Optionally turns
  Windows focus mode on during work and off during breaks (where Windows allows it). Also in the palette.
- Expansion codes travel with pinned snippets in a settings backup; macros and timer settings travel with the settings.

## [2.6.0] - 2026-12-04

Workspaces and window layouts.

### Added
- **Workspaces:** a named set of apps, folders (they open as tabs in one Files window), files and web addresses,
  with optional focus mode (where Windows allows it) and a volume. Launch one from a pin, from search (prefix `%`)
  or from the command palette. Apps that are already open are reused, not opened a second time.
- **Save current windows as workspace** (palette): makes a workspace from the apps that are open now and the
  folders open in Files, with their window spots, and opens it for editing. Edit workspaces from the palette or a
  pin's menu.
- **Window spots:** a workspace remembers where each window goes (monitor, position, size, maximised) and puts it
  back on launch, also for apps that take a while to open (up to 30 seconds). If that monitor isn't connected, the
  window goes to the main screen. "Remember where the windows are now" in the editor updates them.
- **Snap layouts:** design layouts from column widths and rows (60/40, three columns, 2×2, …) with a live preview
  ("Edit snap layouts" in the palette). Win+Ctrl+Alt+1…9 put the focused window into that zone of the chosen layout;
  the palette has "Snap window to zone 1…9" too.
- Workspaces, layouts and the snap keys setting are included in the settings export.

## [2.5.0] - 2026-12-04

More search sources and small tools. Each one can be switched off in Settings > Search, where its prefix is shown.

### Added
- **Everything:** if Everything (voidtools) is installed and running, file names come from it instantly. If it
  isn't, the Windows Search index is used as before. Choose Windows index, Everything or both in Settings > Search.
- **Browser bookmarks** (off until you turn it on, prefix `*`): bookmarks from Chrome, Edge and Firefox, read from
  their files on this PC. Browsing history is never read. A bookmark opens in the browser (and profile) it came
  from. Firefox bookmarks come from Firefox's own daily backup, so one added today may show up tomorrow.
- **Emoji and symbols** (prefix `:`): find emoji, arrows, maths signs, Greek and Hebrew letters, currency and more
  by name, e.g. `:right arrow`, `:alpha`, `:not equal`. Enter pastes into the app you came from, Shift+Enter copies.
- **Colours:** type `#ff0000`, `rgb(255 0 0)` or `hsl(0 100% 50%)` to see a swatch and the colour in HEX, RGB and
  HSL. Enter copies the format you pick.
- **Date maths:** `today + 45 days`, `3 weeks from tomorrow`, `days until 31 March`, `days since 1 May`,
  `1 Jan 2027 - today`. Enter copies the answer.

## [2.4.0] - 2026-12-04

Smarter search.

### Added
- **Learned ranking:** results you open often and recently move up, and a good match you pick a lot becomes the
  top result. An exact name match still wins. The history stays on this PC (in settings, so it's part of settings
  backups); *Reset search history* is in Settings > Search and the command palette.
- **Aliases:** give any app, file, folder, settings page or tile a short name ("ps", "thesis"). Typing it puts that
  result first. Set one from a result's right-click menu; edit or remove them in Settings > Search.
- **Result actions:** open, open file location (in NothingFiles), copy path, run as administrator (with the normal
  UAC prompt) and open with. Reach them with right-click, the Menu key, Right arrow at the end of the query, or Tab
  after moving through the results with the arrow keys. Shortcuts: Ctrl+Enter opens the file location,
  Ctrl+Shift+Enter runs as administrator, Ctrl+Shift+C copies the path.
- **Quick preview:** arrow to a file or folder result and press Space. Pictures, text, PDFs, and Office and other
  files that have a Windows preview handler. It follows the selection; Esc closes it. Previews load in the
  background, and online-only cloud files are never downloaded for one.

### Changed
- Ctrl+Enter (and Ctrl+click) on a result now opens its file location; run as administrator moved to
  Ctrl+Shift+Enter (and Ctrl+Shift+click).
- "Open file location" opens NothingFiles instead of File Explorer.

## [2.3.0] - 2026-12-04

Ready for proper releases: an installer, a portable version and automatic builds.

### Added
- **Installer** (`NothingStart-2.3.0-setup.exe`): installs both apps for your account only (no admin) and adds
  Start menu shortcuts. "Start NothingStart when I sign in" is optional. It closes a running copy first and
  upgrades an install made with `install.ps1`.
- **Clean uninstall** from Settings > Apps: puts back icons changed with Icon Studio, then removes the apps, shortcuts,
  logon tasks and the "Open in NothingFiles" context-menu entries. It asks whether to delete your settings too
  (No keeps them, and quick notes are copied to Documents first).
- **Portable version** (`NothingStart-2.3.0-portable.zip`): unzip and run. While `portable.txt` is next to the exes,
  settings, notes, clipboard history, logs and the icon cache stay in a `Data` folder beside them.
- `install.ps1` and the NothingFiles `install.ps1` now add NothingStart / NothingFiles to Installed apps
  (name, version, icon, size, Uninstall).
- A winget manifest, ready to submit once the repository is public.

### Changed
- Releases are built, tested and published by GitHub Actions from a version tag. Every push and pull request is
  built and tested.
- More tests: loading old config files from both apps, settings import edge cases, the quick-filter parser,
  sync planning in every mode, and version comparison.

## [2.2.1] - 2026-12-04

### Fixed
- Screen readers: every field in the NothingFiles windows now has a name (SFTP/FTP server form, password prompt,
  Search, Batch rename, Compare, Hex, the editor's find bar, hash, duplicates and image tools).
- Each Start menu widget card is read as one named group.

## [2.2.0] - 2026-12-04

### Added
- Screen readers (Narrator, NVDA): names and roles everywhere. The Start menu says how many results there are and
  reads the selected result. Files reads toasts, tabs and palette rows.
- High contrast themes are followed in both apps.
- Both apps follow Windows *Text size*. At high scaling the Start menu shrinks to fit its screen.
- *Open the menu on* setting (mouse, active or main monitor). Files, Settings and Icon Studio reopen on the monitor
  they were closed on.
- *Reduce motion* switch, also on automatically when Windows *Animation effects* is off.

## [2.1.0] - 2026-12-04

### Added
- Keyboard-only use: an accent focus outline, a full Tab order in the Start menu, Enter/Space/Menu key on tiles and
  results, arrow keys on sliders.
- Files: Tab switches panes, Ctrl+F6 cycles header → sidebar → panes → tool strip, Enter and the Menu key work on the
  sidebar, tabs and disk-usage blocks.

## [2.0.1] - 2026-12-04

### Fixed
- Files: pausing a job while it said "Scanning…" could be lost, leaving it stuck. The pause now holds until Resume.

## [2.0.0] - 2026-12-04

A speed and crash-safety round. The config format is unchanged.

### Changed
- The Start menu draws first and fills in toggles, widgets and recent files right after (first open 56–63 ms →
  5–9 ms). Typing in search never waits for the results list.
- Files lists restored background tabs only when you first open them.
- Timing lines in `log.txt` for slow opens, searches and folder loads.

### Added
- Safe mode: after two unclean exits in a row, or from the *NothingStart (safe mode)* shortcut, widgets and search
  plugins are off for that run.
- Both apps keep `config.lastgood.json` and restore it when `config.json` is damaged, empty or missing.

### Fixed
- One failing widget can no longer stop the Start menu from opening.

## [1.11.0] - 2026-12-04

### Added
- Opt-in update check (needs *Allow network features* and *Check for updates*, both off by default): a dot next to
  Settings when a newer GitHub release exists. Nothing is downloaded automatically.

## [1.10.0] - 2026-12-04

### Added
- Files: SFTP and FTP/FTPS servers in the sidebar. Passwords go to Windows Credential Manager, host keys are
  checked, transfers use `.nfpart` files. Needs *Allow network features*.
- Files: a NETWORK section with mapped drives and saved shares. Offline shares no longer freeze the window.
- Files: OneDrive / cloud file status, *Always keep on this device* and *Free up space*.

## [1.9.1] - 2026-12-04

### Changed
- Two-way sync carries deletions over, using what was in sync after the last real sync. Changed copies become
  unticked conflicts.

### Fixed
- Duplicates, disk usage and multi-file checksum layout fixes.

## [1.9.0] - 2026-12-04

### Added
- Files: disk usage treemap tab, checksums for several files, duplicate finder with Stop, image resize/convert
  destination choice, "Undo last rename".
- Files: folder sync modes (mirror either way, two-way). Dry run is on by default, every run writes a log, and folder
  pairs can be saved.

## [1.8.0] - 2026-12-04

### Changed
- Files: the terminal pane is a real Windows console (colours, vim, PSReadLine, Ctrl+C) for PowerShell, PowerShell 7,
  cmd and WSL, with Windows Terminal style copy and paste.

## [1.7.1] - 2026-12-03

### Fixed
- Files: "NO MATCHES" when the quick filter hides everything. New copies show up even when a filter would hide them.

## [1.7.0] - 2026-12-03

### Added
- Files: drag tabs between panes, tab menu, workspaces, a quick filter (`type:`, `ext:`, `size:`, `modified:`),
  search in subfolders, saved searches and a terminal pane.

### Fixed
- Select all, Invert and Select same type only pick visible rows.

## [1.6.0] - 2026-12-03

### Added
- Widgets row: calendar and agenda, media controls, weather (opt-in, Open-Meteo) and system use. Widgets run only
  while the menu is open.

## [1.5.0] - 2026-12-03

### Added
- Pin groups (pages), pinned folders and web addresses, jump lists, quick toggles (Wi-Fi, Bluetooth, dark mode,
  volume, brightness).

## [1.4.0] - 2026-12-03

### Added
- Search plugins: calculator and unit conversion, Windows Settings pages, web search, a `>` command runner, files
  from the Windows Search index, a window switcher. Grouped results and per-source prefixes.

## [1.3.0] - 2026-12-03

### Added
- Command palette (Ctrl+Shift+P) and custom shortcuts in NothingStart. Themes with accent colours shared with Files.
- Settings backup and import (`.nothingbackup`).
- *Allow network features* switch, off by default.

## [1.2.1] - 2026-12-03

### Changed
- Shared code moved into `Shared/NothingCommon`. Tests moved to `tests/Nothing.Tests`. No visible changes.

## [1.2.0] - 2026-12-03

### Added
- Clipboard history, encrypted with Windows DPAPI. Pinned entries, search, and password managers' private copies are
  skipped.

## [1.1.0] - 2026-12-02

### Added
- NothingFiles and Icon Studio are built into NothingStart and load only when opened.

### Changed
- Moved to .NET 10 and the shared .NET Desktop Runtime. The exe went from 72.9 MB to 5.3 MB and idle memory
  roughly halved. Native tray icon (no WinForms).

## [1.0.0] - 2026-12-01

### Added
- First release of NothingStart: a Nothing OS styled Start menu companion with a pinned grid, search, notes and a
  Task Scheduler logon task.

[3.1.2]: https://github.com/Recon1772/NothingStart/compare/v3.1.1...v3.1.2
[3.1.1]: https://github.com/Recon1772/NothingStart/compare/v3.1.0...v3.1.1
[3.1.0]: https://github.com/Recon1772/NothingStart/compare/v3.0.1...v3.1.0
[3.0.1]: https://github.com/Recon1772/NothingStart/compare/v3.0.0...v3.0.1
[3.0.0]: https://github.com/Recon1772/NothingStart/compare/v2.24.4...v3.0.0
[2.24.4]: https://github.com/Recon1772/NothingStart/compare/v2.24.3...v2.24.4
[2.24.3]: https://github.com/Recon1772/NothingStart/compare/v2.24.2...v2.24.3
[2.24.2]: https://github.com/Recon1772/NothingStart/compare/v2.24.1...v2.24.2
[2.24.1]: https://github.com/Recon1772/NothingStart/compare/v2.24.0...v2.24.1
[2.24.0]: https://github.com/Recon1772/NothingStart/compare/v2.23.1...v2.24.0
[2.23.1]: https://github.com/Recon1772/NothingStart/compare/v2.23.0...v2.23.1
[2.23.0]: https://github.com/Recon1772/NothingStart/compare/v2.22.0...v2.23.0
[2.22.0]: https://github.com/Recon1772/NothingStart/compare/v2.21.0...v2.22.0
[2.21.0]: https://github.com/Recon1772/NothingStart/compare/v2.20.0...v2.21.0
[2.20.0]: https://github.com/Recon1772/NothingStart/compare/v2.19.0...v2.20.0
[2.19.0]: https://github.com/Recon1772/NothingStart/compare/v2.18.0...v2.19.0
[2.18.0]: https://github.com/Recon1772/NothingStart/compare/v2.17.1...v2.18.0
[2.17.1]: https://github.com/Recon1772/NothingStart/compare/v2.17.0...v2.17.1
[2.17.0]: https://github.com/Recon1772/NothingStart/compare/v2.16.0...v2.17.0
[2.16.0]: https://github.com/Recon1772/NothingStart/compare/v2.15.1...v2.16.0
[2.15.1]: https://github.com/Recon1772/NothingStart/compare/v2.15.0...v2.15.1
[2.15.0]: https://github.com/Recon1772/NothingStart/compare/v2.14.0...v2.15.0
[2.14.0]: https://github.com/Recon1772/NothingStart/compare/v2.13.10...v2.14.0
[2.13.10]: https://github.com/Recon1772/NothingStart/compare/v2.13.9...v2.13.10
[2.13.9]: https://github.com/Recon1772/NothingStart/compare/v2.13.8...v2.13.9
[2.13.8]: https://github.com/Recon1772/NothingStart/compare/v2.13.7...v2.13.8
[2.13.7]: https://github.com/Recon1772/NothingStart/compare/v2.13.6...v2.13.7
[2.13.6]: https://github.com/Recon1772/NothingStart/compare/v2.13.5...v2.13.6
[2.13.5]: https://github.com/Recon1772/NothingStart/compare/v2.13.4...v2.13.5
[2.13.4]: https://github.com/Recon1772/NothingStart/compare/v2.13.3...v2.13.4
[2.13.3]: https://github.com/Recon1772/NothingStart/compare/v2.13.2...v2.13.3
[2.13.2]: https://github.com/Recon1772/NothingStart/compare/v2.13.1...v2.13.2
[2.13.1]: https://github.com/Recon1772/NothingStart/compare/v2.13.0...v2.13.1
[2.13.0]: https://github.com/Recon1772/NothingStart/compare/v2.12.6...v2.13.0
[2.12.6]: https://github.com/Recon1772/NothingStart/compare/v2.12.5...v2.12.6
[2.12.5]: https://github.com/Recon1772/NothingStart/compare/v2.12.4...v2.12.5
[2.12.4]: https://github.com/Recon1772/NothingStart/compare/v2.12.3...v2.12.4
[2.12.3]: https://github.com/Recon1772/NothingStart/compare/v2.12.2...v2.12.3
[2.12.2]: https://github.com/Recon1772/NothingStart/compare/v2.12.1...v2.12.2
[2.12.1]: https://github.com/Recon1772/NothingStart/compare/v2.12.0...v2.12.1
[2.12.0]: https://github.com/Recon1772/NothingStart/compare/v2.11.3...v2.12.0
[2.11.3]: https://github.com/Recon1772/NothingStart/compare/v2.11.2...v2.11.3
[2.11.2]: https://github.com/Recon1772/NothingStart/compare/v2.11.1...v2.11.2
[2.11.1]: https://github.com/Recon1772/NothingStart/compare/v2.11.0...v2.11.1
[2.11.0]: https://github.com/Recon1772/NothingStart/compare/v2.10.1...v2.11.0
[2.10.1]: https://github.com/Recon1772/NothingStart/compare/v2.10.0...v2.10.1
[2.10.0]: https://github.com/Recon1772/NothingStart/compare/v2.9.0...v2.10.0
[2.9.0]: https://github.com/Recon1772/NothingStart/compare/v2.8.0...v2.9.0
[2.8.0]: https://github.com/Recon1772/NothingStart/compare/v2.7.0...v2.8.0
[2.7.0]: https://github.com/Recon1772/NothingStart/compare/v2.6.0...v2.7.0
[2.6.0]: https://github.com/Recon1772/NothingStart/compare/v2.5.0...v2.6.0
[2.5.0]: https://github.com/Recon1772/NothingStart/compare/v2.4.0...v2.5.0
[2.4.0]: https://github.com/Recon1772/NothingStart/compare/v2.3.0...v2.4.0
[2.3.0]: https://github.com/Recon1772/NothingStart/compare/v2.2.1...v2.3.0
[2.2.1]: https://github.com/Recon1772/NothingStart/compare/v2.2.0...v2.2.1
[2.2.0]: https://github.com/Recon1772/NothingStart/compare/v2.1.0...v2.2.0
[2.1.0]: https://github.com/Recon1772/NothingStart/compare/v2.0.1...v2.1.0
[2.0.1]: https://github.com/Recon1772/NothingStart/compare/v2.0.0...v2.0.1
[2.0.0]: https://github.com/Recon1772/NothingStart/compare/v1.11.0...v2.0.0
[1.11.0]: https://github.com/Recon1772/NothingStart/compare/v1.10.0...v1.11.0
[1.10.0]: https://github.com/Recon1772/NothingStart/compare/v1.9.1...v1.10.0
[1.9.1]: https://github.com/Recon1772/NothingStart/compare/v1.9.0...v1.9.1
[1.9.0]: https://github.com/Recon1772/NothingStart/compare/v1.8.0...v1.9.0
[1.8.0]: https://github.com/Recon1772/NothingStart/compare/v1.7.1...v1.8.0
[1.7.1]: https://github.com/Recon1772/NothingStart/compare/v1.7.0...v1.7.1
[1.7.0]: https://github.com/Recon1772/NothingStart/compare/v1.6.0...v1.7.0
[1.6.0]: https://github.com/Recon1772/NothingStart/compare/v1.5.0...v1.6.0
[1.5.0]: https://github.com/Recon1772/NothingStart/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/Recon1772/NothingStart/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/Recon1772/NothingStart/compare/v1.2.1...v1.3.0
[1.2.1]: https://github.com/Recon1772/NothingStart/compare/v1.2.0...v1.2.1
[1.2.0]: https://github.com/Recon1772/NothingStart/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/Recon1772/NothingStart/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/Recon1772/NothingStart/releases/tag/v1.0.0
