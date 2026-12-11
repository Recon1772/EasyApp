using EasyFile.Core.IO;

namespace EasyApp.Tests;

/// <summary>A throwaway folder under %TEMP% that is removed after each test.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nf-tests", Guid.NewGuid().ToString("N")[..10]);

    public TempDir() { Directory.CreateDirectory(Path); }

    public string File(string rel, string content = "x")
    {
        string p = System.IO.Path.Combine(Path, rel);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content);
        return p;
    }

    public string Dir(string rel)
    {
        string p = System.IO.Path.Combine(Path, rel);
        Directory.CreateDirectory(p);
        return p;
    }

    public string this[string rel] => System.IO.Path.Combine(Path, rel);

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories)) System.IO.File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Path, true);
        }
        catch { }
    }
}

/// <summary>
/// Stand-in for the Windows Recycle Bin: "recycling" moves items into a private folder and
/// remembers where they came from, so undo of deletes can be tested without touching the real bin.
/// </summary>
public sealed class FakeRecycleBin : IRecycleBin
{
    private readonly string _store;
    private readonly List<(string Original, DateTime When, string Stored)> _items = new();

    public FakeRecycleBin(string store) { _store = store; Directory.CreateDirectory(store); }

    public int Count => _items.Count;

    public bool Recycle(IReadOnlyList<string> paths, out string? error)
    {
        error = null;
        foreach (var p in paths)
        {
            string stored = System.IO.Path.Combine(_store, Guid.NewGuid().ToString("N"));
            if (Directory.Exists(p)) Directory.Move(p, stored);
            else if (File.Exists(p)) File.Move(p, stored);
            else { error = "missing " + p; return false; }
            _items.Add((p, DateTime.UtcNow, stored));
        }
        return true;
    }

    public bool TryRestore(string originalPath, DateTime deletedAfterUtc, out string? error)
    {
        error = null;
        // Same rule as the real bin: the item deleted closest to the recorded time.
        var m = _items.Where(i => string.Equals(i.Original, originalPath, StringComparison.OrdinalIgnoreCase) && i.When >= deletedAfterUtc.AddSeconds(-5))
                      .OrderBy(i => Math.Abs((i.When - deletedAfterUtc).Ticks)).FirstOrDefault();
        if (m.Stored == null) { error = "not in bin"; return false; }
        if (File.Exists(originalPath) || Directory.Exists(originalPath)) { error = "exists"; return false; }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(originalPath)!);
        if (Directory.Exists(m.Stored)) Directory.Move(m.Stored, originalPath); else File.Move(m.Stored, originalPath);
        _items.Remove(m);
        return true;
    }

    public IReadOnlyList<RecycledItem> List() =>
        _items.Select(i => new RecycledItem(i.Original, i.When, 0, i.Stored, i.Stored)).ToList();
}
