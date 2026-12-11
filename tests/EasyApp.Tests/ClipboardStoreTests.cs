using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>EasyStart's clipboard history list and its encrypted file.</summary>
public class ClipboardStoreTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private string DataPath => System.IO.Path.Combine(_t.Path, "clipboard.dat");
    private static readonly DateTime T0 = new(2026, 12, 3, 12, 0, 0);

    [Fact]
    public void Add_PutsNewestFirst_AndSkipsBlankAndHuge()
    {
        var s = new ClipboardStore(DataPath);
        Assert.True(s.Add("one", T0));
        Assert.True(s.Add("two", T0.AddMinutes(1)));
        Assert.False(s.Add("   ", T0));
        Assert.False(s.Add(null, T0));
        Assert.False(s.Add(new string('x', ClipboardStore.MaxChars + 1), T0));
        Assert.Equal(new[] { "two", "one" }, s.Entries.Select(e => e.Text));
    }

    [Fact]
    public void Add_Repeat_MovesToTopWithoutDuplicating()
    {
        var s = new ClipboardStore(DataPath);
        s.Add("a", T0); s.Add("b", T0); s.Add("c", T0);
        Assert.True(s.Add("a", T0.AddMinutes(5)));
        Assert.Equal(new[] { "a", "c", "b" }, s.Entries.Select(e => e.Text));
        Assert.Equal(T0.AddMinutes(5), s.Entries[0].Copied);
        Assert.False(s.Add("a", T0)); // already newest: no change
    }

    [Fact]
    public void Limit_DropsOldestUnpinned_KeepsPinned()
    {
        var s = new ClipboardStore(DataPath);
        s.Add("keep me", T0);
        s.SetPinned(s.Entries[0], true);
        for (int i = 0; i < ClipboardStore.MaxEntries + 10; i++) s.Add($"item {i}", T0);

        Assert.Equal(ClipboardStore.MaxEntries + 1, s.Entries.Count);
        Assert.Contains(s.Entries, e => e.Text == "keep me" && e.Pinned);
        Assert.DoesNotContain(s.Entries, e => e.Text == "item 0");
        Assert.Equal($"item {ClipboardStore.MaxEntries + 9}", s.Entries[0].Text);
    }

    [Fact]
    public void ClearUnpinned_And_Delete()
    {
        var s = new ClipboardStore(DataPath);
        s.Add("a", T0); s.Add("b", T0); s.Add("c", T0);
        s.SetPinned(s.Entries.First(e => e.Text == "b"), true);
        Assert.True(s.Delete(s.Entries.First(e => e.Text == "c")));
        s.ClearUnpinned();
        Assert.Equal(new[] { "b" }, s.Entries.Select(e => e.Text));
    }

    [Fact]
    public void SaveAndLoad_RoundTrips_AndFileIsNotPlainText()
    {
        var s = new ClipboardStore(DataPath);
        s.Add("secret-looking text 123", T0);
        s.Add("pinned snippet", T0.AddMinutes(1));
        s.SetPinned(s.Entries[0], true);
        s.Save();

        string raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(DataPath));
        Assert.DoesNotContain("secret-looking", raw);
        Assert.DoesNotContain("pinned snippet", raw);

        var loaded = new ClipboardStore(DataPath);
        loaded.Load();
        Assert.Equal(new[] { "pinned snippet", "secret-looking text 123" }, loaded.Entries.Select(e => e.Text));
        Assert.True(loaded.Entries[0].Pinned);
        Assert.Equal(T0, loaded.Entries[1].Copied);
    }

    [Fact]
    public void Load_UnreadableFile_StartsEmpty_AndKeepsItAside()
    {
        File.WriteAllText(DataPath, "not encrypted data");
        var s = new ClipboardStore(DataPath);
        s.Load();
        Assert.Empty(s.Entries);
        Assert.True(File.Exists(DataPath + ".bad"));
    }

    [Fact]
    public void Load_MissingFile_IsEmpty()
    {
        var s = new ClipboardStore(DataPath);
        s.Load();
        Assert.Empty(s.Entries);
    }
}
