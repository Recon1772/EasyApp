# Writing plugins for EasyStart and EasyFile

A plugin adds **search results**, **actions** (palette commands, with their own shortcuts) or a
**widget** to EasyStart, and actions to EasyFile. It can be a program (`.exe`), a PowerShell
script (`.ps1`) or a Python script (`.py`).

Plugins never run inside the apps. Each time an app needs something from a plugin, it starts the plugin
as its own process, writes one JSON request to its standard input, reads one JSON reply from its standard
output, and waits for it to exit. A plugin that crashes, hangs or answers nonsense can't freeze or crash
the app: it is killed at its time limit, and after 3 failures in a row it is turned off with a message.

> **A plugin runs with your rights.** The app limits how long it may run and what it may ask the app to
> do, but not what it does while it runs: it can read, change and send your files like any program you
> start yourself. Only install plugins you trust, and read a script before you turn it on.

Contents: [Install](#install-and-turn-on) · [plugin.json](#pluginjson) · [Requests and replies](#requests-and-replies) ·
[Limits and safety](#limits-and-safety) · [Example: the colour plugin](#example-the-colour-plugin) ·
[Script examples](#script-examples) · [Command line and links](#command-line-and-links) · [Testing](#testing-a-plugin)

## Install and turn on

1. Put the plugin's folder in `%APPDATA%\EasyStart\plugins\` (portable copy: `Data\EasyStart\plugins\`
   next to the exe). Settings > Plugins > **Open plugins folder** opens it.
2. Settings > Plugins > **Reload**. The plugin is listed with what it adds. A plugin whose `plugin.json` is
   wrong is listed with the reason and can't be turned on.
3. **Turn on**. The first time, EasyStart shows a warning (a stronger one for scripts) and remembers a
   SHA-256 of every file in the folder. If any file changes later, the plugin is turned off before it runs
   again, and turning it on asks again.

Plugins that come with EasyStart (the `plugins` folder next to `EasyStart.exe`, such as Colours) are
on by default and can only be turned off, not removed. **Remove** moves a plugin's folder to the Recycle Bin.

Plugins don't run in safe mode. While EasyStart runs as administrator, plugins you added don't run
(so they never get administrator rights); plugins that come with EasyStart still do. The on/off state is in `%APPDATA%\EasyStart\plugins.json`, shared by both apps;
it is not part of settings backups (plugins are programs on this PC, so approvals stay on this PC).

Where things show:

| Plugin part | EasyStart | EasyFile |
| --- | --- | --- |
| `search` | Search box, group **PLUGINS**; switch and prefix also in Settings > Search | – |
| `actions` with `"app": "start"` | Command palette (Ctrl+Shift+P), category Plugins; can get a shortcut in Settings > Keyboard | – |
| `actions` with `"app": "files"` | – | Palette, category Plugins; gets the selected paths. "Plugins: hide … actions in Files" hides them in Files only |
| `widget` | A card after the built-in widgets (while the widgets row is on) | – |

## plugin.json

```jsonc
{
  "id": "colour",                 // required: 2–40 of a-z 0-9 -, unique; saved in settings, never change it
  "name": "Colours",              // required, up to 60 characters
  "version": "1.0.0",             // required, up to 30 characters
  "author": "EasyStart",       // required, up to 60 characters
  "description": "Type a colour…",// optional, up to 300 characters
  "apiVersion": 1,                // required: must be 1
  "run": {
    "type": "exe",                // exe | powershell | python
    "entry": "colour.exe"         // a file inside the plugin's folder (.exe / .ps1 / .py to match the type)
  },
  "apps": ["start"],              // optional: "start" and/or "files" (default ["start"])
  "provides": {                   // at least one of search, actions, widget
    "search": {
      "prefix": "#",              // optional: 1–3 symbols, no letters, digits or spaces
      "withoutPrefix": true,      // also asked on plain searches
      "match": "^\\s*#",          // optional regex: plain searches that don't match never start the plugin
      "timeoutMs": 1500           // optional: 100–3000, default 1500
    },
    "actions": [
      { "id": "pick", "title": "Pick a colour from the screen", "app": "start" }
                                  // id: 1–40 of a-z 0-9 . -   app: start (default) or files (must be in apps)
    ],
    "widget": { "title": "Colour of the day" }   // needs "start" in apps
  }
}
```

Comments and trailing commas are allowed. The file may be up to 64 KB.

A search part needs a `prefix`, `withoutPrefix: true`, or both. Use `match` whenever you set
`withoutPrefix`: without it your plugin starts on every plain search the user pauses on. Built-in
prefixes are `>` `=` `?` `*` `/` `:` `@` `%`; pick another one (the longest matching prefix wins).

## Requests and replies

Read **all of standard input** (one JSON object, UTF-8), write **one JSON object** to standard output
(UTF-8), exit with code 0. Anything written to standard error goes to the app's log (first 4 KB).

Environment variables: `NOTHING_PLUGIN_API` (`1`), `NOTHING_PLUGIN_ID`, and `NOTHING_PLUGIN_DATA`: a folder
of your own for settings or caches (`%APPDATA%\EasyStart\plugin-data\<id>`; create it if you need it).
Don't write into the plugin's own folder: a changed file turns the plugin off.

### search

```json
{ "api": 1, "type": "search", "app": "start", "query": "#f80", "prefixed": false }
```

`query` is what was typed, without your prefix. `prefixed` is true when the user typed your prefix.

```json
{ "results": [
  { "title": "#FF8800", "subtitle": "HEX · ENTER COPIES", "swatch": "#FF8800", "score": 950, "copy": "#FF8800" }
] }
```

| Field | |
| --- | --- |
| `title` | Required, up to 200 characters. |
| `subtitle` | Optional, shown at the right of the result (default: the plugin's name). |
| `glyph` | Optional Segoe Fluent Icons character, e.g. `"\uE8A7"` (default: a puzzle piece). |
| `swatch` | Optional colour square instead of the glyph: `#RGB`, `#RRGGBB` or `#RRGGBBAA`. |
| `score` | Optional 0–999, higher first (default: the order you gave). 1000 and up is reserved for exact name matches. |
| **one of** `copy` | Enter copies this text and closes the menu. |
| `paste` | Enter pastes this text into the app the user came from (Shift+Enter copies). |
| `open` | Enter opens an `http`/`https` address, a folder (in Files) or a file (with its app). Only full local paths (`C:\…`) and web addresses; no other schemes, no network paths, no arguments. |
| `action` | Enter runs one of your own `start` actions (by its `id`). |

Up to 50 results are read. A result that breaks these rules is skipped (and logged); a reply that isn't a
JSON object counts as a failure. An empty reply is `{ "results": [] }` (or `{}`).

### action

```json
{ "api": 1, "type": "action", "app": "files", "action": "hash",
  "paths": ["C:\\Users\\me\\Downloads\\setup.exe"] }
```

`paths` (Files only) are the selected items, or the focused one; only local paths are passed.

```json
{ "message": "SHA-256 copied", "copy": "3A7B…" }
```

All fields are optional: `message` (up to 500 characters) is shown as a notification (EasyStart) or a
toast (Files); then at most one of `copy` or `open` (same rules as above; `paste` becomes `copy`).

### widget

```json
{ "api": 1, "type": "widget", "app": "start" }
```

```json
{ "title": "Inbox", "value": "12", "lines": ["3 flagged", "Last: 09:41"] }
```

`title` (up to 40, default the manifest's widget title), `value` (big text, up to 24) and up to 4 `lines`
(up to 80 characters each). The widget is asked once each time the menu opens, never polled; the card
stays hidden until the reply arrives, and when the plugin fails.

## Limits and safety

| | |
| --- | --- |
| Time limits | search: `timeoutMs` (default 1.5 s, at most 3 s) · widget: 3 s · action: 15 s |
| Reply size | 1 MB (more is a failure); 50 results; text fields are shortened |
| Memory | 1 GB for the plugin and everything it starts |
| Failures | a time-out, a crash (exit code other than 0), no reply, or a reply that isn't a JSON object. 3 in a row turn the plugin off with a message; a success resets the count. A search cancelled because the user kept typing is not a failure. |
| Process | no window; starts in the plugin's folder; in a Windows Job object, so it and anything it starts are ended at the time limit and when the app exits; no crash dialog |
| What a reply can do | copy, paste, open (web address or local path), or run one of the plugin's own actions. A reply can never make the app run a command line. |
| Not run | in safe mode, while turned off, after its files changed, or (plugins you added) while the app runs as administrator |
| Network | "Allow network features" only covers the apps' own features. A plugin is a separate program and can use the network whatever that switch says. |

Searches with your prefix ask only your plugin. Plain searches ask every enabled plugin that has
`withoutPrefix` (and whose `match` fits) at the same time, after a short pause in typing; each plugin's
results appear as soon as all have answered or timed out.

## Example: the colour plugin

The colour tool that used to be built into EasyStart is now an outside plugin, in
[`plugins/colour`](plugins/colour): a small .NET console program that doesn't use any of the apps' code.

`plugins/colour/plugin.json`:

```json
{
  "id": "colour",
  "name": "Colours",
  "version": "1.0.0",
  "author": "EasyStart",
  "description": "Type a colour like #ff0000, rgb(255 0 0) or hsl(0 100% 50%) to see it in HEX, RGB and HSL. Enter copies.",
  "apiVersion": 1,
  "run": { "type": "exe", "entry": "colour.exe" },
  "apps": [ "start" ],
  "provides": {
    "search": {
      "withoutPrefix": true,
      "match": "^\\s*(#[0-9a-fA-F]{3,8}|rgba?\\(|hsla?\\()",
      "timeoutMs": 1500
    }
  }
}
```

`plugins/colour/Program.cs` (the parser is in `ColourParser.cs`):

```csharp
Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
var request = JsonNode.Parse(Console.In.ReadToEnd().TrimStart('\uFEFF'));
var results = new JsonArray();

if (request?["type"]?.GetValue<string>() == "search")
{
    string text = (request["query"]?.GetValue<string>() ?? "").Trim();
    if (text.Length >= 4 && ColourParser.TryParse(text, out var c))
    {
        string swatch = ColourParser.Hex(c);
        var formats = new[] { ("HEX", ColourParser.Hex(c)), ("RGB", ColourParser.Rgb(c)), ("HSL", ColourParser.Hsl(c)) };
        for (int i = 0; i < formats.Length; i++)
        {
            var (label, value) = formats[i];
            results.Add(new JsonObject
            {
                ["title"] = value, ["subtitle"] = label + " · ENTER COPIES",
                ["swatch"] = swatch, ["score"] = 950 - i, ["copy"] = value,
            });
        }
    }
}
Console.Out.Write(new JsonObject { ["results"] = results }.ToJsonString());
```

Build it with `dotnet publish plugins\colour\ColourPlugin.csproj -c Release -r win-x64 --self-contained false
-p:PublishSingleFile=true -o <folder>` and copy `plugin.json` next to `colour.exe`. EasyStart's build
does this into `plugins\colour` next to `EasyStart.exe`.

Try it without EasyStart:

```powershell
'{"api":1,"type":"search","app":"start","query":"#f80","prefixed":false}' | .\colour.exe
```

## Script examples

### PowerShell: a Files action that copies a file's SHA-256

`%APPDATA%\EasyStart\plugins\hash\plugin.json`:

```json
{
  "id": "hash", "name": "File hash", "version": "1.0.0", "author": "You", "apiVersion": 1,
  "run": { "type": "powershell", "entry": "hash.ps1" },
  "apps": [ "files" ],
  "provides": { "actions": [ { "id": "sha256", "title": "Copy SHA-256 of the selected file", "app": "files" } ] }
}
```

`hash.ps1`:

```powershell
$req = [Console]::In.ReadToEnd() | ConvertFrom-Json
$file = $req.paths | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (-not $file) { @{ message = 'Select a file first.' } | ConvertTo-Json -Compress; exit 0 }
$hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
@{ message = "SHA-256 of $(Split-Path $file -Leaf) copied"; copy = $hash } | ConvertTo-Json -Compress
```

EasyStart runs Windows PowerShell 5.1 with `-NoProfile -NonInteractive -ExecutionPolicy Bypass`
(for that process only) and switches standard input and output to UTF-8 before your script starts, so
read with `[Console]::In.ReadToEnd()` and write with plain output or `[Console]::Out.Write`. Keep
`ConvertTo-Json -Depth` high enough for nested results (the default is 2). Windows PowerShell takes a
few hundred milliseconds to start, so a PowerShell search plugin should use a prefix and a `timeoutMs`
near 3000; the first start after a reboot can take longer and then counts as one failure.

### Python: a prefixed search

`%APPDATA%\EasyStart\plugins\units\plugin.json`:

```json
{
  "id": "units", "name": "Units", "version": "1.0.0", "author": "You", "apiVersion": 1,
  "run": { "type": "python", "entry": "units.py" },
  "provides": { "search": { "prefix": "~", "timeoutMs": 2000 } }
}
```

`units.py`:

```python
import json, sys

req = json.load(sys.stdin)
results = []
try:
    km = float(req.get("query", "").replace(",", "."))
    miles = f"{km * 0.621371:.3f} mi"
    results.append({"title": miles, "subtitle": f"{km} KM", "copy": miles})
except ValueError:
    pass
print(json.dumps({"results": results}))
```

Python needs the [python.org](https://www.python.org) installer's `py` launcher (or `python.exe` on PATH;
the Microsoft Store placeholder is ignored). Scripts run with `-E -s -B -X utf8`: no `PYTHON*` variables,
no user site-packages, no `.pyc` files, UTF-8 input and output. Modules next to your script can be imported.

## Command line and links

EasyStart:

```powershell
EasyStart.exe action theme.dark
EasyStart.exe workspace "Thesis"
EasyStart.exe search "quarterly report"
```

EasyFile:

```powershell
EasyFile.exe open "C:\Users\me\Documents"
```

If the app is already running, the request goes to the running copy. With Settings > Plugins >
**Open easystart:// and easyfile:// links** on, the same works as links:

| Link | Does |
| --- | --- |
| `easystart://action/theme.dark` | Runs a registered action (asks first) |
| `easystart://workspace/Thesis%20draft` | Opens a saved workspace by name (asks first) |
| `easystart://search/quarterly%20report` | Opens the menu with this search (not one starting with the command runner's `>` or the workspaces' `%` prefix, or with `kill`/`end`) |
| `easyfile://open?path=C%3A%5CUsers%5Cme` | Opens a folder in Files (a file: selects it in its folder) |

Rules:

- Only **registered actions** (everything in the command palette) and **saved workspaces**. An action
  runs with the menu open, as from the palette.
- Actions that clear or reset data without asking (for example "Search: clear command history", "Reset to
  default layout") are refused from outside, and so are macros that use them. Actions that delete
  anything (clean temp files, clear clipboard history, clear recent files) and the power tiles keep their
  normal confirmation.
- Links can come from web pages, so a link **always asks** before it runs an action or opens a
  workspace. The command line doesn't ask (it is you, or a program you run).
- `easyfile://` only opens paths on this PC's drives (`C:\…`), never network shares, and only shows
  them: nothing is started or deleted.

Action ids: the built-in ones are listed below; a plugin's are `plugin.<plugin id>.<action id>`. Some
common ids:

| Id | Action |
| --- | --- |
| `app.palette`, `app.settings` | Command palette, Settings |
| `theme.auto`, `theme.dark`, `theme.light` | Theme |
| `view.clipboard` | Clipboard history |
| `files.open` | Open Files |
| `textGrab.start` | Grab text from screen |
| `workspace.launch`, `workspace.open.<id>` | Workspace search; one workspace (id from config.json) |
| `macro.<id>` | A macro (id from config.json `macros`) |
| `shortcut.<id>` | A tile in the shortcut column, e.g. `shortcut.lock` |
| `timer.startPause` | Focus timer start / pause |
| `plugins.manage` | Settings > Plugins |

The full list is the command registry: `Reg("<id>", …)` calls in `EasyStart/Views/MainWindow*.cs`.

## Testing a plugin

- Run it by hand: pipe a request into it, as in the colour example, and check the reply is one JSON object
  and the exit code is 0 (`$LASTEXITCODE`). Windows PowerShell 5.1 puts a byte-order mark (BOM) in front
  of text it pipes into a program, which Python's `json.load` refuses; EasyStart never sends one. To
  test a Python plugin by hand, use `cmd /c "type request.json | py -3 -X utf8 main.py"` with the request
  saved as UTF-8 without BOM, or strip it in the script (`sys.stdin.read().lstrip('﻿')`).
- Then Settings > Plugins > Reload, turn it on and use it. Failures and skipped results are in the log
  (Settings > Files > Open log): lines start with `Plugin <id>`.
- A plugin turned off after failures shows the reason in Settings > Plugins; fix it and turn it on again.
- After editing a turned-on plugin's files, it is turned off on its next use (or Reload) and asks again.
