using System.Text.Json;
using EasyStart.Interop;

namespace EasyStart.Services;

public sealed class ClipEntry
{
    public string Text { get; set; } = "";
    public DateTime Copied { get; set; }
    public bool Pinned { get; set; }
    /// <summary>Text-expansion code (e.g. ";addr"), pinned entries only; null when none.</summary>
    public string? Code { get; set; }
}

/// <summary>
/// The clipboard history list (newest first) and its encrypted file. No WPF here, so it can be
/// unit-tested. The file is JSON encrypted with DPAPI, readable only by the same Windows user.
/// </summary>
public sealed class ClipboardStore
{
    public const int MaxEntries = 200;          // unpinned entries kept; pinned ones are extra
    public const int MaxChars = 100_000;        // longer copies are not recorded

    private readonly string _path;
    public List<ClipEntry> Entries { get; private set; } = new();

    public ClipboardStore(string path) => _path = path;

    /// <summary>Adds a copy at the top. A repeat of an existing entry moves it up instead. Returns false if skipped.</summary>
    public bool Add(string? text, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxChars) return false;
        var existing = Entries.FirstOrDefault(e => e.Text == text);
        if (existing != null)
        {
            if (Entries[0] == existing) return false; // already the newest: nothing changes
            Entries.Remove(existing);
            existing.Copied = now;
            Entries.Insert(0, existing);
            return true;
        }
        Entries.Insert(0, new ClipEntry { Text = text, Copied = now });
        Trim();
        return true;
    }

    /// <summary>Unpinning also drops the entry's expansion code.</summary>
    public void SetPinned(ClipEntry e, bool pinned)
    {
        e.Pinned = pinned;
        if (!pinned) e.Code = null;
    }

    /// <summary>Adds a pinned snippet (settings import). An existing copy of the same text is pinned instead. Returns true if anything changed.</summary>
    /// <summary>A code is kept only when no other entry uses it and the entry has none yet.</summary>
    public bool AddPinned(string? text, DateTime copied, string? code = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxChars) return false;
        if (code != null && (TextExpansion.CodeProblem(code) != null || Entries.Any(e => e.Code == code && e.Text != text))) code = null;
        var existing = Entries.FirstOrDefault(e => e.Text == text);
        if (existing != null)
        {
            bool addCode = code != null && existing.Code == null;
            if (existing.Pinned && !addCode) return false;
            existing.Pinned = true;
            if (addCode) existing.Code = code;
            return true;
        }
        Entries.Add(new ClipEntry { Text = text, Copied = copied, Pinned = true, Code = code });
        return true;
    }

    /// <summary>Sets or clears (null or empty) a pinned entry's code. Returns why it can't be set, or null.</summary>
    public string? SetCode(ClipEntry e, string? code)
    {
        code = string.IsNullOrEmpty(code) ? null : code;
        if (code != null)
        {
            if (!e.Pinned) return "Only pinned snippets can have a code";
            if (TextExpansion.CodeProblem(code) is { } bad) return bad;
            if (Entries.Any(o => o != e && o.Code == code)) return "Another snippet already uses this code";
        }
        e.Code = code;
        return null;
    }

    public bool Delete(ClipEntry e) => Entries.Remove(e);

    /// <summary>Removes every entry that is not pinned.</summary>
    public void ClearUnpinned() => Entries.RemoveAll(e => !e.Pinned);

    private void Trim()
    {
        int unpinned = 0;
        Entries.RemoveAll(e => !e.Pinned && ++unpinned > MaxEntries);
    }

    public void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            byte[] json = NativeMethods.Dpapi(File.ReadAllBytes(_path), protect: false);
            Entries = JsonSerializer.Deserialize<List<ClipEntry>>(json) ?? new();
            Entries.RemoveAll(e => string.IsNullOrEmpty(e.Text));
            foreach (var e in Entries.Where(e => !e.Pinned || (e.Code != null && TextExpansion.CodeProblem(e.Code) != null))) e.Code = null;
            Trim();
        }
        catch (Exception ex)
        {
            // Unreadable (e.g. copied from another PC/user): start empty, keep the old file aside.
            Log.Warn($"Clipboard history unreadable, starting empty: {ex.Message}");
            try { File.Move(_path, _path + ".bad", overwrite: true); }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Could not keep the unreadable clipboard history aside as .bad: {moveEx.Message}");
            }
            Entries = new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            byte[] data = NativeMethods.Dpapi(JsonSerializer.SerializeToUtf8Bytes(Entries), protect: true);
            string tmp = _path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) { Log.Error("Saving clipboard history failed", ex); }
    }
}
