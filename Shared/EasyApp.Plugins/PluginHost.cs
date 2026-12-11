using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using EasyApp.Common;

namespace EasyApp.Plugins;

/// <summary>A plugin's saved state in plugins.json (shared by EasyStart and EasyFile).</summary>
public sealed class PluginState
{
    /// <summary>Null = never switched: bundled plugins are on, others off.</summary>
    public bool? Enabled { get; set; }
    /// <summary>SHA-256 of the plugin's files when it was turned on. A change turns it off until approved again.</summary>
    public string ApprovedHash { get; set; } = "";
    /// <summary>Why the app turned it off (shown in the plugin manager until it is turned on again).</summary>
    public string OffReason { get; set; } = "";
}

public sealed class PluginStateFile
{
    public Dictionary<string, PluginState> Plugins { get; set; } = new();
}

/// <summary>
/// Finds the plugins, keeps their on/off state, runs them and switches off any that keep failing.
/// Bundled plugins live in "plugins" next to the exe; the user's own in %APPDATA%\EasyStart\plugins.
/// Plugins never run in safe mode or while the app runs as administrator.
/// </summary>
public static class PluginHost
{
    public const int MaxFailures = 3;
    public const int WidgetTimeoutMs = 3000, ActionTimeoutMs = 15000;
    private const int MaxFiles = 2000;
    private const long MaxFolderBytes = 200L * 1024 * 1024;

    private static readonly object Gate = new();
    private static List<PluginInfo> _all = new();
    private static readonly Dictionary<string, int> Failures = new();
    private static readonly Dictionary<string, (string Print, DateTime At)> Fingerprints = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static string DataRoot { get; set; } = AppPaths.Roaming("EasyStart");
    public static string BundledFolder { get; set; } = Path.Combine(AppContext.BaseDirectory, "plugins");
    public static string UserFolder => Path.Combine(DataRoot, "plugins");
    public static string StatePath => Path.Combine(DataRoot, "plugins.json");

    /// <summary>
    /// Whether the "plugins" folder next to the exe counts as bundled (on by default, runs when elevated, no file check).
    /// Only when only administrators can change it: under Program Files, reached without links. A portable or
    /// build copy's folder is user-writable, so its plugins are treated like plugins the user added. Settable for tests.
    /// </summary>
    public static Func<string, bool> TrustBundled { get; set; } = IsProtectedFolder;

    /// <summary>How long a quick size/time check may stand in for hashing the files again.</summary>
    internal static TimeSpan RecheckAfter { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The app's own reason not to run plugins (EasyStart: safe mode), or null.</summary>
    public static Func<string?>? ExtraBlock { get; set; }
    public static Action<string>? Log { get; set; }

    /// <summary>A plugin was switched off after failing (raised on a worker thread): plugin, message for the user.</summary>
    public static event Action<PluginInfo, string>? TurnedOff;
    /// <summary>The list or an on/off state changed (raised on any thread).</summary>
    public static event Action? Changed;

    public static IReadOnlyList<PluginInfo> All { get { lock (Gate) return _all.ToList(); } }

    /// <summary>Whether this app runs as administrator (then no plugin runs). Settable for tests: CI runs elevated.</summary>
    public static bool IsElevated { get; internal set; } = CheckElevated();

    private static bool CheckElevated()
    {
        try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    /// <summary>Why some or all plugins don't run right now (for the plugin manager), or null.</summary>
    public static string? BlockedReason =>
        ExtraBlock?.Invoke() ?? (IsElevated
            ? "The app runs as administrator, so plugins you added don't run (they never get administrator rights). Plugins that come with EasyStart still do."
            : null);

    /// <summary>
    /// Why this plugin can't run now, or null. The app's own reason (safe mode) stops every plugin; running as
    /// administrator stops only plugins the user added. Bundled plugins sit next to the exe and are no more open to
    /// change than the exe itself, which already runs elevated.
    /// </summary>
    public static string? BlockedReasonFor(PluginInfo p) =>
        ExtraBlock?.Invoke() ?? (IsElevated && !p.Bundled ? BlockedReason : null);

    static PluginHost()
    {
        PluginRunner.DataFolder = p => Path.Combine(DataRoot, "plugin-data", p.Id);
    }

    /// <summary>Re-reads every plugin folder and checks enabled plugins' files against what was approved. Safe on any thread.</summary>
    public static void Reload()
    {
        var found = new List<PluginInfo>();
        var ids = new HashSet<string>();
        foreach (var (root, bundled) in new[] { (BundledFolder, TrustBundled(BundledFolder)), (UserFolder, false) })
        {
            string[] dirs;
            try { dirs = Directory.Exists(root) ? Directory.GetDirectories(root) : Array.Empty<string>(); }
            catch (Exception ex) { Log?.Invoke($"Plugins: can't list {root}: {ex.Message}"); continue; }
            foreach (var dir in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var info = PluginManifestLoader.Load(dir, bundled);
                if (!info.IsBroken && !ids.Add(info.Id))
                    info = new PluginInfo { Folder = info.Folder, Bundled = bundled, Problem = $"Another plugin already uses the id \"{info.Id}\"." };
                found.Add(info);
            }
        }
        lock (Gate)
        {
            _all = found;
            Fingerprints.Clear();
        }
        // An enabled plugin whose files changed since it was approved is switched off here, before it can run.
        var state = LoadState();
        foreach (var p in found.Where(p => !p.IsBroken && !p.Bundled && state.Plugins.TryGetValue(p.Id, out var s) && s.Enabled == true))
            CheckFiles(p, state.Plugins[p.Id]);
        Changed?.Invoke();
    }

    public static PluginInfo? Get(string id) { lock (Gate) return _all.FirstOrDefault(p => p.Id == id); }

    public static PluginState StateOf(PluginInfo p) =>
        LoadState().Plugins.TryGetValue(p.Id, out var s) ? s : new PluginState();

    /// <summary>The user's switch (bundled plugins default to on). Broken plugins are never on.</summary>
    public static bool IsSwitchedOn(PluginInfo p) => !p.IsBroken && (StateOf(p).Enabled ?? p.Bundled);

    /// <summary>On and allowed to run now.</summary>
    public static bool IsEnabled(PluginInfo p) => BlockedReasonFor(p) == null && IsSwitchedOn(p);

    /// <summary>Enabled plugins that are made for this app ("start" or "files") and may run now.</summary>
    public static List<PluginInfo> EnabledFor(string app)
    {
        var state = LoadState();
        return All.Where(p => !p.IsBroken && p.ForApp(app) && BlockedReasonFor(p) == null
                              && (state.Plugins.TryGetValue(p.Id, out var s) ? s.Enabled ?? p.Bundled : p.Bundled)).ToList();
    }

    /// <summary>Turns a plugin on (approving its files as they are now) or off. Returns a problem instead of turning on, or null.</summary>
    public static string? SetEnabled(PluginInfo p, bool on)
    {
        if (on && p.IsBroken) return p.Problem;
        if (on && p.Kind == PluginKind.Python && PluginRunner.FindPython() == null)
            return "This plugin is a Python script, and Python was not found. Install it from python.org (with the py launcher), then try again.";
        string hash = "";
        if (on && !p.Bundled && !TryHash(p.Folder, out hash, out string? why)) return why;
        UpdateState(p.Id, s =>
        {
            s.Enabled = on;
            s.OffReason = "";
            if (on) s.ApprovedHash = hash;
        });
        lock (Gate)
        {
            Failures.Remove(p.Id);
            Fingerprints.Remove(p.Id);
        }
        Log?.Invoke($"Plugin {p.Id} {p.Manifest?.Version} turned {(on ? "on" : "off")}");
        Changed?.Invoke();
        return null;
    }

    /// <summary>
    /// Moves a user plugin's folder to the Recycle Bin (never a permanent delete) and forgets its state.
    /// Bundled plugins can't be removed, only turned off. Returns a problem, or null.
    /// </summary>
    public static string? Remove(PluginInfo p)
    {
        if (p.Bundled) return "Plugins that come with the app can only be turned off.";
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(UserFolder)) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(p.Folder).StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "The plugin is not in the plugins folder.";
        var op = new SHFILEOPSTRUCT
        {
            wFunc = 3, // FO_DELETE
            pFrom = Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Folder)) + "\0\0",
            // ALLOWUNDO = Recycle Bin; WANTNUKEWARNING asks instead of deleting for good when the bin can't take it.
            fFlags = 0x40 | 0x10 | 0x400 | 0x4 | 0x4000,
        };
        int rc = SHFileOperation(ref op);
        if (op.fAnyOperationsAborted) return "Cancelled. The plugin was not removed.";
        if (rc != 0) return $"Windows could not move the plugin's folder to the Recycle Bin (code 0x{rc:X}). Is a file in it in use?";
        var state = LoadState();
        if (state.Plugins.Remove(p.Id)) SaveState(state);
        Log?.Invoke($"Plugin {p.Id} removed (folder moved to the Recycle Bin)");
        Reload();
        return null;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    // ---- running -------------------------------------------------------------------------------------

    public static async Task<List<PluginItem>?> SearchAsync(PluginInfo p, string query, bool prefixed, CancellationToken ct)
    {
        var req = new PluginRequest { Type = "search", App = PluginApps.Start, Query = query, Prefixed = prefixed };
        string? output = await RunAsync(p, req, p.SearchTimeoutMs, ct);
        return output == null ? null : Parse(p, () => PluginProtocol.ParseSearch(output, p, Log));
    }

    public static async Task<PluginWidgetData?> WidgetAsync(PluginInfo p, CancellationToken ct)
    {
        var req = new PluginRequest { Type = "widget", App = PluginApps.Start };
        string? output = await RunAsync(p, req, WidgetTimeoutMs, ct);
        return output == null ? null : Parse(p, () => PluginProtocol.ParseWidget(output, p));
    }

    public static async Task<PluginActionReply?> ActionAsync(PluginInfo p, string app, string actionId, IReadOnlyList<string>? paths, CancellationToken ct)
    {
        var req = new PluginRequest { Type = "action", App = app, Action = actionId, Paths = paths };
        string? output = await RunAsync(p, req, ActionTimeoutMs, ct);
        return output == null ? null : Parse(p, () => PluginProtocol.ParseAction(output));
    }

    private static T? Parse<T>(PluginInfo p, Func<T> parse) where T : class
    {
        try { return parse(); }
        catch (PluginReplyException ex)
        {
            Record(p, new RunResult(RunOutcome.BadReply, "", ex.Message));
            return null;
        }
    }

    /// <summary>Runs the plugin if it may run; returns its output, or null (blocked, cancelled or failed; failures are counted).</summary>
    private static async Task<string?> RunAsync(PluginInfo p, PluginRequest req, int timeoutMs, CancellationToken ct)
    {
        if (!IsEnabled(p)) return null;
        if (!p.Bundled && !FilesUnchanged(p)) return null;
        var result = await PluginRunner.RunAsync(p, req.ToJson(), timeoutMs, ct).ConfigureAwait(false);
        Record(p, result);
        return result.Outcome == RunOutcome.Ok ? result.Output : null;
    }

    /// <summary>Counts failures in a row; at <see cref="MaxFailures"/> the plugin is switched off with a message.</summary>
    internal static void Record(PluginInfo p, RunResult r)
    {
        if (r.Outcome == RunOutcome.Ok) { lock (Gate) Failures.Remove(p.Id); return; }
        if (!r.IsFailure) return;
        int count;
        lock (Gate) Failures[p.Id] = count = Failures.GetValueOrDefault(p.Id) + 1;
        Log?.Invoke($"Plugin {p.Id} failed ({count} of {MaxFailures}): {r.Outcome}: {r.Detail}");
        if (count < MaxFailures) return;
        string what = r.Outcome switch
        {
            RunOutcome.TimedOut => "it didn't answer in time",
            RunOutcome.BadReply => "it sent replies that couldn't be read",
            _ => "it crashed",
        };
        TurnOff(p, $"{p.Name} was turned off because {what} {MaxFailures} times in a row ({r.Detail}). Turn it on again in Settings > Plugins.");
    }

    /// <param name="withdrawApproval">The files changed: turning it on again asks again.</param>
    private static void TurnOff(PluginInfo p, string message, bool withdrawApproval = false)
    {
        UpdateState(p.Id, s =>
        {
            s.Enabled = false;
            s.OffReason = message;
            if (withdrawApproval) s.ApprovedHash = "";
        });
        lock (Gate) Failures.Remove(p.Id);
        Log?.Invoke($"Plugin {p.Id} turned off: {message}");
        TurnedOff?.Invoke(p, message);
        Changed?.Invoke();
    }

    // ---- file checks ---------------------------------------------------------------------------------

    /// <summary>
    /// Cheap check before every run: sizes and times of the plugin's files. When they differ from the last check,
    /// or the last full check is older than <see cref="RecheckAfter"/> (sizes and times can be faked), the files are
    /// hashed again and compared with the approved hash; a difference switches the plugin off.
    /// </summary>
    private static bool FilesUnchanged(PluginInfo p)
    {
        string? fp = Fingerprint(p.Folder);
        lock (Gate)
            if (fp != null && Fingerprints.TryGetValue(p.Id, out var known) && known.Print == fp
                && DateTime.UtcNow - known.At < RecheckAfter) return true;
        return CheckFiles(p, StateOf(p));
    }

    private static bool CheckFiles(PluginInfo p, PluginState s)
    {
        string? fp = Fingerprint(p.Folder);
        if (TryHash(p.Folder, out string hash, out _) && hash == s.ApprovedHash)
        {
            if (fp != null) lock (Gate) Fingerprints[p.Id] = (fp, DateTime.UtcNow);
            return true;
        }
        TurnOff(p, $"{p.Name} was turned off because its files changed since you turned it on. Check where the change came from, then turn it on again in Settings > Plugins.", withdrawApproval: true);
        return false;
    }

    // Every file counts, __pycache__ included: Python loads a matching .pyc from there instead of the script.
    private static IEnumerable<string> PluginFiles(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories);

    /// <summary>Under Program Files (or x86), with no link anywhere on the way.</summary>
    internal static bool IsProtectedFolder(string folder)
    {
        string full = Path.GetFullPath(folder);
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string root = Environment.GetFolderPath(special);
            if (root.Length == 0 || !full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
            for (var d = new DirectoryInfo(full); d != null; d = d.Parent)
                if (d.Exists && d.LinkTarget != null) return false;
            return true;
        }
        return false;
    }

    private static string? Fingerprint(string folder)
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var f in PluginFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxFiles + 1))
            {
                var fi = new FileInfo(f);
                sb.Append(f).Append('|').Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
            }
            return sb.ToString();
        }
        catch { return null; }
    }

    /// <summary>SHA-256 over every file's relative path and contents, in name order.</summary>
    internal static bool TryHash(string folder, out string hash, out string? problem)
    {
        hash = "";
        problem = null;
        try
        {
            var files = PluginFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count > MaxFiles) { problem = $"The plugin folder has more than {MaxFiles} files."; return false; }
            long total = 0;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var f in files)
            {
                total += new FileInfo(f).Length;
                if (total > MaxFolderBytes) { problem = "The plugin folder is larger than 200 MB."; return false; }
                sha.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(folder, f).ToLowerInvariant() + "\n"));
                sha.AppendData(File.ReadAllBytes(f));
            }
            hash = Convert.ToHexString(sha.GetHashAndReset());
            return true;
        }
        catch (Exception ex)
        {
            problem = "The plugin's files can't be read: " + ex.Message;
            return false;
        }
    }

    // ---- plugins.json --------------------------------------------------------------------------------

    // The file is read again only when its time changes (it is asked on every search).
    private static PluginStateFile? _cached;
    private static DateTime _cachedTime;

    private static PluginStateFile LoadState()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(StatePath)) return new();
                var time = File.GetLastWriteTimeUtc(StatePath);
                if (_cached != null && time == _cachedTime) return Clone(_cached);
                var s = ReadStateFile(File.ReadAllText(StatePath), out bool wasPlain);
                if (wasPlain)
                {
                    SaveState(s); // from now on only the protected form is read
                    return Clone(s);
                }
                _cached = s;
                _cachedTime = time;
                return Clone(s);
            }
            catch (Exception ex)
            {
                // Unreadable state: every user plugin counts as off (safe), bundled ones as on.
                Log?.Invoke($"Plugins: {StatePath} unreadable: {ex.Message}");
                return new();
            }
        }
    }

    private const string StatePurpose = "plugins.json";

    /// <summary>
    /// plugins.json holds {"protected": base64 DPAPI blob}, so another program can't write an approval in as plain
    /// text. An older plain file is read once without its approvals: plugins the user added are off until turned on again.
    /// </summary>
    internal static PluginStateFile ReadStateFile(string text, out bool wasPlain)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true });
        wasPlain = !(doc.RootElement.ValueKind == JsonValueKind.Object
                     && doc.RootElement.TryGetProperty("protected", out var blob) && blob.ValueKind == JsonValueKind.String);
        PluginStateFile s;
        if (!wasPlain)
        {
            byte[] json = Dpapi.Unprotect(Convert.FromBase64String(doc.RootElement.GetProperty("protected").GetString()!), StatePurpose);
            s = JsonSerializer.Deserialize<PluginStateFile>(json, Json) ?? new();
        }
        else s = JsonSerializer.Deserialize<PluginStateFile>(text, Json) ?? new();
        s.Plugins ??= new();
        foreach (var key in s.Plugins.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) s.Plugins.Remove(key);
        if (wasPlain)
        {
            foreach (var st in s.Plugins.Values)
            {
                if (st.Enabled == true) st.Enabled = null; // back to the default: bundled on, added plugins off
                st.ApprovedHash = "";
            }
            Log?.Invoke("Plugins: plugins.json was plain text; approvals dropped, plugins you added need turning on again");
        }
        return s;
    }

    internal static string WriteStateFile(PluginStateFile s) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["protected"] = Convert.ToBase64String(Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(s, Json), StatePurpose)),
        });

    private static PluginStateFile Clone(PluginStateFile s) => new()
    {
        Plugins = s.Plugins.ToDictionary(kv => kv.Key, kv => new PluginState { Enabled = kv.Value.Enabled, ApprovedHash = kv.Value.ApprovedHash, OffReason = kv.Value.OffReason }),
    };

    private static void SaveState(PluginStateFile s)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(DataRoot);
                string tmp = StatePath + ".tmp";
                File.WriteAllText(tmp, WriteStateFile(s));
                File.Move(tmp, StatePath, overwrite: true);
                _cached = null;
            }
            catch (Exception ex) { Log?.Invoke($"Plugins: can't save {StatePath}: {ex.Message}"); }
        }
    }

    /// <summary>Read, change and write in one go (the other app may have changed the file meanwhile).</summary>
    private static void UpdateState(string id, Action<PluginState> change)
    {
        lock (Gate)
        {
            var state = LoadState();
            if (!state.Plugins.TryGetValue(id, out var s)) state.Plugins[id] = s = new PluginState();
            change(s);
            SaveState(state);
        }
    }

    /// <summary>For tests: forget the in-memory counters.</summary>
    internal static void ResetForTests()
    {
        lock (Gate) { Failures.Clear(); Fingerprints.Clear(); _all = new(); _cached = null; }
    }
}
