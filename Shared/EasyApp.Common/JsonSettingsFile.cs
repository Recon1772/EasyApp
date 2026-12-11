using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EasyApp.Common;

/// <summary>
/// Loads and saves one JSON settings file (e.g. config.json). An unreadable file is copied to
/// "&lt;name&gt;.bad.json". Saving writes a ".tmp" file and then swaps it in, so a crash mid-save never
/// leaves a half-written file; the old file is kept as "&lt;name&gt;.bak". <see cref="Load"/> never throws (problems go to
/// <paramref name="onError"/>); <see cref="Save"/> and <see cref="SaveEdits"/> throw <see cref="SettingsSaveException"/> when nothing was saved.
/// With <c>keepLastGood</c>, a file that loads correctly is also copied to "&lt;name&gt;.lastgood.json" (and so is
/// each save, unless this session had to start from defaults), and a damaged, empty or missing file is restored
/// from that copy instead of starting from defaults; <see cref="LoadNotice"/> then says what happened, to tell the user.
/// A file that exists but can't be read (locked, no access) is never saved over: the app runs on defaults and
/// <see cref="Save"/> refuses (throws) until the file can be read again; then it merges this run's changes into the file.
/// With <c>shared</c> (a file two processes save, like Files' config), each save takes a lock file and merges:
/// fields another process saved since this one last read or wrote the file are kept, unless this one changed them too.
/// </summary>
public sealed class JsonSettingsFile<T> where T : class, new()
{
    private readonly JsonSerializerOptions _options;
    private readonly Action<string, Exception> _onError;
    private readonly bool _keepLastGood;
    private readonly bool _shared;
    private readonly Action<JsonObject>? _upgrade;
    private readonly object _gate = new();
    private bool _blocked, _blockedLogged;
    private bool _sessionGood = true;
    private string? _lastDiskText; // what this instance last read from or wrote to the file (merge base)

    public JsonSettingsFile(string path, JsonSerializerOptions options, Action<string, Exception> onError, bool keepLastGood = false, bool shared = false,
        Action<JsonObject>? upgrade = null)
    {
        Path = path;
        _upgrade = upgrade;
        _options = options;
        _onError = onError;
        _keepLastGood = keepLastGood;
        _shared = shared;
    }

    public string Path { get; }

    public string LastGoodPath => System.IO.Path.ChangeExtension(Path, ".lastgood.json");

    private string BadPath => System.IO.Path.ChangeExtension(Path, ".bad.json");

    /// <summary>Set by <see cref="Load"/> when it restored the last good copy, had to start from defaults, or couldn't read the file; null otherwise.</summary>
    public string? LoadNotice { get; private set; }

    /// <summary>True when the last <see cref="Load"/> could not read the existing file: saving is off so it isn't overwritten.</summary>
    public bool SavingBlocked => _blocked;

    /// <summary>
    /// The file's contents. If it is missing or empty: the last good copy, else <paramref name="current"/>.
    /// If it is damaged: the last good copy, else new defaults. If it can't be read: new defaults, and saving is off.
    /// </summary>
    public T Load(T current)
    {
        LoadNotice = null;
        _blocked = _blockedLogged = false;
        _sessionGood = true;
        string name = System.IO.Path.GetFileName(Path);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            if (!File.Exists(Path))
            {
                if (TryLastGood(out var restored))
                {
                    LoadNotice = $"{name} was missing, so the last good copy of your settings was restored.";
                    _onError(LoadNotice, new FileNotFoundException(name));
                    _lastDiskText = SharedSettingsFile.ReadWithRetry(Path);
                    return restored;
                }
                _lastDiskText = JsonSerializer.Serialize(current, _options);
                return current;
            }

            string text = SharedSettingsFile.ReadWithRetry(Path);
            T? loaded;
            try { loaded = Parse(text); }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                string kept = $"the damaged file is kept as {System.IO.Path.GetFileName(BadPath)}";
                try { File.Copy(Path, BadPath, true); }
                catch (Exception copyEx) when (copyEx is IOException or UnauthorizedAccessException)
                {
                    _onError($"Could not keep a copy of the damaged {name} as {BadPath}", copyEx);
                    kept = "a copy of the damaged file could not be kept, see the log";
                }
                if (TryLastGood(out var restored))
                {
                    LoadNotice = $"{name} was damaged, so the last good copy of your settings was restored ({kept}).";
                    _onError(LoadNotice, ex);
                    _lastDiskText = SharedSettingsFile.ReadWithRetry(Path);
                    return restored;
                }
                _onError($"Config was unreadable; starting from defaults ({kept.Replace("the damaged file is kept", "old file kept")})", ex);
                LoadNotice = $"{name} was damaged and there was no good copy to restore, so settings were reset to defaults ({kept}).";
                _sessionGood = false; // never let these defaults become the last good copy
                _lastDiskText = text;
                return new T();
            }

            _lastDiskText = text;
            if (loaded == null) // empty or "null"
            {
                if (TryLastGood(out var restored))
                {
                    LoadNotice = $"{name} was empty, so the last good copy of your settings was restored.";
                    _onError(LoadNotice, new InvalidDataException(name + " is empty"));
                    _lastDiskText = SharedSettingsFile.ReadWithRetry(Path);
                    return restored;
                }
                return current;
            }
            CopyToLastGood();
            return loaded;
        }
        catch (Exception ex)
        {
            // The file is there but can't be read (locked by another program, no access): use defaults for now,
            // and never save over it or its last good copy, or every setting would be lost.
            _blocked = true;
            _sessionGood = false;
            _lastDiskText = null; // set by the first save: what this run started from
            LoadNotice = $"{name} could not be read ({ex.Message}). Default settings are used for now, and nothing is saved " +
                "until the file can be read again; then the changes you make from now on are added to it. Close any program " +
                "that may be using it (another copy of the app, antivirus, OneDrive), and restart to see all your settings.";
            _onError(LoadNotice, ex);
            return new T();
        }
    }

    /// <summary>Writes <paramref name="value"/> (merged with the file first when shared or recovering). Throws <see cref="SettingsSaveException"/> if nothing was saved.</summary>
    public void Save(T value)
    {
        lock (_gate)
        {
            try
            {
                bool recovering = CheckNotBlocked(() => JsonSerializer.Serialize(value, _options));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                using var fileLock = _shared ? SharedSettingsFile.Lock(Path) : null;
                string json = JsonSerializer.Serialize(value, _options);
                // Recovering: the file holds the real settings and this run started from defaults, so only this run's changes go on top.
                if (_shared || recovering) json = MergeWithDisk(value, json);
                WriteAtomically(json);
                Saved(json, recovering);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                throw Failed(ex);
            }
        }
    }

    /// <summary>
    /// A settings window's save: reads the file again, puts this process's unsaved changes on top (when
    /// <paramref name="keepUnsaved"/>; their base is what this instance last read or wrote), then only the changes the
    /// window made (<paramref name="atOpen"/> → <paramref name="edited"/>, see <see cref="SettingsMerge"/>), runs
    /// <paramref name="prepare"/> (sanitize) and writes the result atomically. Properties whose value didn't change keep
    /// <paramref name="current"/>'s objects. Returns the saved settings and the places also changed elsewhere (the window
    /// won). Throws <see cref="SettingsSaveException"/> if nothing was saved.
    /// </summary>
    public (T Saved, List<string> Conflicts) SaveEdits(JsonObject atOpen, T edited, T current, bool keepUnsaved, Action<T>? prepare = null)
    {
        lock (_gate)
        {
            try
            {
                bool recovering = CheckNotBlocked(() => JsonSerializer.Serialize(current, _options));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                using var fileLock = _shared ? SharedSettingsFile.Lock(Path) : null;
                var mine = JsonSerializer.SerializeToNode(current, _options) as JsonObject ?? new JsonObject();
                var target = ReadDiskObject();
                if (target == null) target = (JsonObject)mine.DeepClone(); // missing or damaged: start from what this process has
                else if (keepUnsaved && _lastDiskText != null && JsonNode.Parse(_lastDiskText) is JsonObject lastDisk)
                    SettingsMerge.Apply(lastDisk, mine, target);
                var conflicts = new List<string>();
                var windowJson = JsonSerializer.SerializeToNode(edited, _options) as JsonObject ?? new JsonObject();
                SettingsMerge.Apply(atOpen, windowJson, target, conflicts.Add);
                var merged = target.Deserialize<T>(_options) ?? throw new JsonException("The merged settings are empty");
                prepare?.Invoke(merged);
                KeepUnchangedObjects(merged, current);
                string json = JsonSerializer.Serialize(merged, _options);
                WriteAtomically(json);
                Saved(json, recovering);
                return (merged, conflicts);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                throw Failed(ex);
            }
        }
    }

    /// <summary>The file as JSON, or null when it is missing or not a JSON object. Throws when it exists but can't be read.</summary>
    private JsonObject? ReadDiskObject()
    {
        if (!File.Exists(Path)) return null;
        string text = SharedSettingsFile.ReadWithRetry(Path);
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (JsonException ex)
        {
            _onError($"{System.IO.Path.GetFileName(Path)} is damaged; saving this window's settings over it", ex);
            return null;
        }
    }

    /// <summary>Keeps the running app's objects (lists, connections) for every property the save didn't change.</summary>
    private void KeepUnchangedObjects(T merged, T current)
    {
        foreach (var p in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || !p.CanWrite || p.GetIndexParameters().Length > 0) continue;
            object? mine = p.GetValue(current), theirs = p.GetValue(merged);
            if (JsonNode.DeepEquals(JsonSerializer.SerializeToNode(mine, p.PropertyType, _options), JsonSerializer.SerializeToNode(theirs, p.PropertyType, _options)))
                p.SetValue(merged, mine);
        }
    }

    /// <summary>Throws while the file couldn't be read at start and still can't; true when it can be read again (recovering).</summary>
    private bool CheckNotBlocked(Func<string> startedFrom)
    {
        if (!_blocked) return false;
        // The first save comes right after Load, so this is what the run started from: later changes are measured against it.
        _lastDiskText ??= startedFrom();
        if (!CanReadAgain())
        {
            if (!_blockedLogged) { _blockedLogged = true; _onError($"Not saving {System.IO.Path.GetFileName(Path)}: it could not be read at start", new IOException("saving blocked")); }
            throw new SettingsSaveException($"{System.IO.Path.GetFileName(Path)} could not be read when the app started, so settings can't be saved " +
                "now (that would overwrite your real settings). Close any program that may be using it, then restart the app. " +
                $"File: {Path}");
        }
        _onError($"{System.IO.Path.GetFileName(Path)} can be read again: saving resumes, with this run's changes added to it", new IOException("saving unblocked"));
        return true;
    }

    private void Saved(string json, bool recovering)
    {
        if (recovering) { _blocked = _blockedLogged = false; _sessionGood = true; }
        _lastDiskText = json;
        // Only a config this session loaded correctly (or started fresh) becomes the last good copy.
        if (_sessionGood && JsonSerializer.Deserialize<T>(json, _options) != null) CopyToLastGood();
    }

    private SettingsSaveException Failed(Exception ex)
    {
        _onError($"Saving {Path} failed", ex);
        string why = ex is UnauthorizedAccessException ? "access was denied (is the file read-only, or owned by another user?)" : ex.Message;
        return new SettingsSaveException($"Your settings could not be saved to {Path}: {why}", ex);
    }

    /// <summary>Writes "&lt;file&gt;.tmp", flushes it to disk, then swaps it in with one File.Replace that keeps the old file as "&lt;file&gt;.bak".</summary>
    private void WriteAtomically(string json)
    {
        string tmp = Path + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(json);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(Path)) File.Replace(tmp, Path, Path + ".bak", ignoreMetadataErrors: true);
            else File.Move(tmp, Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { _onError($"Could not remove {tmp}", cleanup); }
            throw;
        }
    }

    /// <summary>
    /// Another process saved the file since we last read or wrote it: start from its version and put on top only
    /// the fields this process changed since then. The merged values are copied into <paramref name="value"/>.
    /// </summary>
    private string MergeWithDisk(T value, string mine)
    {
        if (!File.Exists(Path)) return mine;
        string disk = SharedSettingsFile.ReadWithRetry(Path); // unreadable → throws → nothing is overwritten
        if (_lastDiskText == null || disk == _lastDiskText) return mine;
        try
        {
            if (JsonNode.Parse(disk) is not JsonObject theirs || JsonNode.Parse(mine) is not JsonObject ours) return mine;
            var before = JsonNode.Parse(_lastDiskText) as JsonObject ?? new JsonObject();
            foreach (var (key, node) in ours.ToList())
                if (!JsonNode.DeepEquals(node, before[key])) theirs[key] = node?.DeepClone();
            var merged = theirs.Deserialize<T>(_options);
            if (merged == null) return mine;
            foreach (var p in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0) p.SetValue(value, p.GetValue(merged));
            return JsonSerializer.Serialize(value, _options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return mine; // their file doesn't fit (damaged or from another version): ours is the good one
        }
    }

    /// <summary>The file that couldn't be read at start is now readable and holds settings (or is gone).</summary>
    private bool CanReadAgain()
    {
        try { return !File.Exists(Path) || JsonSerializer.Deserialize<T>(File.ReadAllText(Path), _options) != null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return false; }
    }

    /// <summary>The settings in <paramref name="text"/>, first upgraded from an older version when an upgrade was given.</summary>
    private T? Parse(string text)
    {
        if (_upgrade == null) return JsonSerializer.Deserialize<T>(text, _options);
        var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
        {
            AllowTrailingCommas = _options.AllowTrailingCommas,
            CommentHandling = _options.ReadCommentHandling,
        });
        if (node is JsonObject o) _upgrade(o);
        return node.Deserialize<T>(_options);
    }

    private void CopyToLastGood()
    {
        if (!_keepLastGood) return;
        try { File.Copy(Path, LastGoodPath, overwrite: true); }
        catch (Exception ex) { _onError("Keeping a copy of the settings failed", ex); }
    }

    private bool TryLastGood(out T value)
    {
        value = null!;
        if (!_keepLastGood || !File.Exists(LastGoodPath)) return false;
        try
        {
            var v = Parse(File.ReadAllText(LastGoodPath));
            if (v == null) return false;
            File.Copy(LastGoodPath, Path, overwrite: true); // put the good copy back in place
            value = v;
            return true;
        }
        catch (Exception ex)
        {
            _onError("The last good copy of the settings is unreadable too", ex);
            return false;
        }
    }
}

/// <summary>Helpers for a settings file that more than one process writes (see <c>JsonSettingsFile</c> with <c>shared</c>).</summary>
public static class SharedSettingsFile
{
    /// <summary>
    /// Holds "&lt;file&gt;.lock" open exclusively while a process reads-merges-writes the file. A lock file rather than
    /// a named mutex, so an elevated and a normal copy of the app can both take it. Waits up to 5 seconds.
    /// </summary>
    public static IDisposable Lock(string path)
    {
        string lockPath = path + ".lock";
        var until = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(50); }
        }
    }

    /// <summary>Writes the whole file under the lock (a ".tmp" file swapped in). Used by EasyStart's settings import for Files.</summary>
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        using (Lock(path))
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
        }
    }

    /// <summary>Reads a file, retrying for about a second while another program has it locked. Throws if it still can't.</summary>
    public static string ReadWithRetry(string path)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { return File.ReadAllText(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && ex is not FileNotFoundException && attempt < 5)
            {
                Thread.Sleep(200);
            }
        }
    }
}
