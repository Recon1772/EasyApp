using Microsoft.Win32;
using EasyFile.Services;

namespace EasyApp.Tests;

/// <summary>
/// The retired "default file manager": every value written is put back exactly, and leftovers are cleaned up. Runs against a throwaway key under
/// HKCU\Software\EasyAppTests, never the real Software\Classes.
/// </summary>
[Collection(nameof(DefaultFileManagerTests))]
[CollectionDefinition(nameof(DefaultFileManagerTests), DisableParallelization = true)]
public sealed class DefaultFileManagerTests : IDisposable
{
    private readonly string _root = @"Software\EasyAppTests\Classes-" + Guid.NewGuid().ToString("N");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nf-default-" + Guid.NewGuid().ToString("N"));
    private readonly string _exe;
    private readonly (string Classes, string Backup, string Attempts) _saved =
        (DefaultFileManager.ClassesRoot, DefaultFileManager.BackupPath, DefaultFileManager.AttemptsPath);

    public DefaultFileManagerTests()
    {
        Directory.CreateDirectory(_dir);
        _exe = Path.Combine(_dir, "NothingFiles.exe"); // the retired option only ever existed under the old name
        File.WriteAllText(_exe, "");
        DefaultFileManager.ClassesRoot = _root;
        DefaultFileManager.BackupPath = Path.Combine(_dir, "explorer-default.json");
        DefaultFileManager.AttemptsPath = Path.Combine(_dir, "start-attempts.txt");
    }

    public void Dispose()
    {
        (DefaultFileManager.ClassesRoot, DefaultFileManager.BackupPath, DefaultFileManager.AttemptsPath) = _saved;
        Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private RegistryKey Root => Registry.CurrentUser.CreateSubKey(_root);

    /// <summary>Every key and value under the test root, as text, to compare before and after.</summary>
    private string Snapshot()
    {
        var lines = new List<string>();
        void Walk(RegistryKey k, string path)
        {
            foreach (var n in k.GetValueNames().OrderBy(n => n)) lines.Add($"{path}|{n}={k.GetValue(n)}");
            foreach (var s in k.GetSubKeyNames().OrderBy(n => n))
            {
                lines.Add(path + "\\" + s);
                using var sub = k.OpenSubKey(s)!;
                Walk(sub, path + "\\" + s);
            }
        }
        using var r = Root;
        Walk(r, "");
        return string.Join("\n", lines);
    }

    [Fact]
    public void Turning_on_then_off_puts_every_value_and_key_back()
    {
        using (var r = Root)
        {
            using (var k = r.CreateSubKey(@"Directory\shell")) k.SetValue(null, "none");          // existing default verb
            using (var k = r.CreateSubKey(@"Directory\shell\EasyFile")) k.SetValue(null, "Open in EasyFile"); // context entry
        }
        string before = Snapshot();

        DefaultFileManager.TurnOn(_exe);
        Assert.True(DefaultFileManager.IsOn);
        using (var r = Root)
        {
            Assert.Equal(DefaultFileManager.VerbName, r.OpenSubKey(@"Directory\shell")!.GetValue(null));
            Assert.Equal(DefaultFileManager.VerbName, r.OpenSubKey(@"Drive\shell")!.GetValue(null));
            Assert.Equal($"\"{_exe}\" \"%1\"", r.OpenSubKey($@"Directory\shell\{DefaultFileManager.VerbName}\command")!.GetValue(null));
            var winE = r.OpenSubKey($@"CLSID\{DefaultFileManager.HomeClsid}\shell\opennewwindow\command")!;
            Assert.Equal($"\"{_exe}\" {DefaultFileManager.WinESwitch}", winE.GetValue(null));
            Assert.Equal("", winE.GetValue("DelegateExecute"));
            Assert.Null(r.OpenSubKey("Folder")); // special locations are never taken over
        }

        Assert.Empty(DefaultFileManager.Restore());
        Assert.False(DefaultFileManager.IsOn);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void A_value_another_program_changed_since_is_left_alone_and_reported()
    {
        DefaultFileManager.TurnOn(_exe);
        using (var r = Root)
        using (var k = r.OpenSubKey(@"Drive\shell", writable: true)!)
            k.SetValue(null, "otherapp");

        var skipped = DefaultFileManager.Restore();

        Assert.Single(skipped);
        Assert.Contains(@"Drive\shell", skipped[0]);
        using (var r = Root)
        {
            Assert.Equal("otherapp", r.OpenSubKey(@"Drive\shell")!.GetValue(null));
            Assert.Null(r.OpenSubKey(@"Directory\shell\" + DefaultFileManager.VerbName));
            Assert.Null(r.OpenSubKey("CLSID"));
        }
    }

    [Fact]
    public void Without_a_backup_only_NothingFiles_entries_are_removed()
    {
        using (var r = Root)
        using (var k = r.CreateSubKey(@"Directory\shell\Git_Bash")) k.SetValue(null, "Open Git Bash here");
        DefaultFileManager.TurnOn(_exe);
        File.Delete(DefaultFileManager.BackupPath);

        DefaultFileManager.Restore();

        using var root = Root;
        Assert.Null(root.OpenSubKey(@"Directory\shell")!.GetValue(null));
        Assert.NotNull(root.OpenSubKey(@"Directory\shell\Git_Bash"));
        Assert.Null(root.OpenSubKey(@"Directory\shell\" + DefaultFileManager.VerbName));
        Assert.Null(root.OpenSubKey("Drive"));
        Assert.Null(root.OpenSubKey($@"CLSID\{DefaultFileManager.HomeClsid}"));
    }

    [Fact]
    public void Leftovers_without_a_backup_are_found_and_cleaned_up_keeping_other_menus()
    {
        // What this PC had before v2.19.0: no backup file, the default verb still set, Win+E still pointing at Files.
        using (var r = Root)
        {
            using (var k = r.CreateSubKey(@"Directory\shell")) k.SetValue(null, DefaultFileManager.VerbName);
            using (var k = r.CreateSubKey(@"Directory\shell\NxTools")) k.SetValue("MUIVerb", "PC Tools");
            using (var k = r.CreateSubKey(@"Drive\shell")) k.SetValue(null, DefaultFileManager.VerbName);
            r.CreateSubKey(@"Drive\shell\" + DefaultFileManager.VerbName).Dispose();
            using (var k = r.CreateSubKey($@"CLSID\{DefaultFileManager.HomeClsid}\shell\opennewwindow\command"))
                k.SetValue(null, $"\"{_exe}\" {DefaultFileManager.WinESwitch}");
        }
        Assert.True(DefaultFileManager.HasLeftovers());

        Assert.True(DefaultFileManager.CleanUpLeftovers());

        Assert.False(DefaultFileManager.HasLeftovers());
        Assert.False(DefaultFileManager.CleanUpLeftovers()); // nothing left: says so, changes nothing
        using var root = Root;
        Assert.Null(root.OpenSubKey(@"Directory\shell")!.GetValue(null));
        Assert.Equal("PC Tools", root.OpenSubKey(@"Directory\shell\NxTools")!.GetValue("MUIVerb"));
        Assert.Null(root.OpenSubKey("Drive"));
        Assert.Null(root.OpenSubKey($@"CLSID\{DefaultFileManager.HomeClsid}"));
    }

    [Fact]
    public void Someone_elses_Win_E_or_folder_verb_is_not_a_leftover()
    {
        using (var r = Root)
        {
            using (var k = r.CreateSubKey(@"Directory\shell")) k.SetValue(null, "otherapp");
            using (var k = r.CreateSubKey($@"CLSID\{DefaultFileManager.HomeClsid}\shell\opennewwindow\command")) k.SetValue(null, @"C:\Other\other.exe");
        }
        Assert.False(DefaultFileManager.HasLeftovers());
        Assert.False(DefaultFileManager.CleanUpLeftovers());
        using var root = Root;
        Assert.Equal("otherapp", root.OpenSubKey(@"Directory\shell")!.GetValue(null));
    }

    [Fact]
    public void A_missing_exe_changes_nothing()
    {
        string before = Snapshot();
        Assert.Throws<InvalidOperationException>(() => DefaultFileManager.TurnOn(Path.Combine(_dir, "missing.exe")));
        Assert.False(DefaultFileManager.IsOn);
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData("::{26EE0668-A00A-44D7-9371-BEB064C98683}", true)]                     // Control Panel
    [InlineData("::{26EE0668-A00A-44D7-9371-BEB064C98683}\\0\\::{BB06C0E4-D293-4F75-8A90-CB05B6477EEE}", true)]
    [InlineData("shell:::{031E4825-7B94-4dc3-B131-E946B44C8DD5}", true)]               // Libraries
    [InlineData("shell:ControlPanelFolder", true)]
    [InlineData(@"C:\Users\Me\AppData\Roaming\Microsoft\Windows\Libraries\Documents.library-ms", true)]
    [InlineData("search-ms:query=x", true)]
    [InlineData("shell:RecycleBinFolder", false)]
    [InlineData("shell:::{645FF040-5081-101B-9F08-00AA002F954E}", false)]
    [InlineData("shell:MyComputerFolder", false)]
    [InlineData("shell:downloads", false)]
    [InlineData(@"C:\Users", false)]
    [InlineData(@"""D:\Projects\""", false)]
    [InlineData(@"\\server\share", false)]
    public void Special_locations_go_back_to_File_Explorer(string arg, bool explorer) =>
        Assert.Equal(explorer, FilesCommandLine.BelongsToExplorer(arg));
}
