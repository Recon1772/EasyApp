using System.Collections.ObjectModel;
using System.Text;
using EasyFile.Core.IO;
using EasyFile.Interop;
using EasyFile.ViewModels;

namespace EasyApp.Tests;

/// <summary>v2.17.0: auto-refresh merge, virtual files, Windows menu routing, drive removal.</summary>
public class WindowsIntegrationTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private static FileItem File(string name, long size = 10, DateTime? modified = null) =>
        new(name, @"C:\f\" + name, false, size, modified ?? T0, T0, FileAttributes.Normal);

    private static FileItem Dir(string name) => new(name, @"C:\f\" + name, true, -1, T0, T0, FileAttributes.Directory);

    // ---- auto-refresh merge ----------------------------------------------------------------

    [Fact]
    public void Merge_KeepsRowObjects_AddsRemovesAndEndsInFreshOrder()
    {
        var a = File("a.txt"); var b = File("b.txt"); var c = File("c.txt");
        var current = new ObservableCollection<FileItem> { a, b, c };
        var fresh = new List<FileItem> { File("a.txt"), File("ab.txt"), File("c.txt") };

        Assert.True(TabViewModel.MergeInto(current, fresh));

        Assert.Equal(new[] { "a.txt", "ab.txt", "c.txt" }, current.Select(i => i.Name));
        Assert.Same(a, current[0]);
        Assert.Same(fresh[1], current[1]);
        Assert.Same(c, current[2]);
    }

    [Fact]
    public void Merge_ChangedFile_UpdatedInPlaceAndResorted()
    {
        var a = File("a.txt", 10); var b = File("b.txt", 20);
        var current = new ObservableCollection<FileItem> { a, b };
        var later = T0.AddMinutes(5);
        // Sorted by size, descending: a grew past b.
        var fresh = new List<FileItem> { File("a.txt", 99, later), File("b.txt", 20) };
        var changed = new List<string?>();
        a.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.True(TabViewModel.MergeInto(current, new List<FileItem> { fresh[0], fresh[1] }));

        Assert.Same(a, current[0]);
        Assert.Same(b, current[1]);
        Assert.Equal(99, a.Size);
        Assert.Equal(later, a.Modified);
        Assert.Contains(nameof(FileItem.ModifiedText), changed);
        Assert.Contains(nameof(FileItem.SizeText), changed);

        // Re-sort: b first now.
        Assert.True(TabViewModel.MergeInto(current, new List<FileItem> { File("b.txt", 20), File("a.txt", 99, later) }));
        Assert.Same(b, current[0]);
        Assert.Same(a, current[1]);
    }

    [Fact]
    public void Merge_FileReplacedByFolderOfSameName_GetsNewRow()
    {
        var x = File("x");
        var current = new ObservableCollection<FileItem> { x };
        var folder = Dir("x");
        Assert.True(TabViewModel.MergeInto(current, new List<FileItem> { folder }));
        Assert.Same(folder, Assert.Single(current));
    }

    [Fact]
    public void Merge_FolderKeepsWorkedOutSize()
    {
        var d = Dir("src");
        d.Size = 12345;
        var current = new ObservableCollection<FileItem> { d };
        Assert.True(TabViewModel.MergeInto(current, new List<FileItem> { Dir("src") }));
        Assert.Same(d, current[0]);
        Assert.Equal(12345, d.Size);
    }

    [Fact]
    public void Merge_TooManyChanges_LeavesListAlone()
    {
        var a = File("a");
        var current = new ObservableCollection<FileItem> { a };
        var fresh = Enumerable.Range(0, TabViewModel.MaxMergeChanges + 1).Select(i => File("n" + i)).ToList();
        Assert.False(TabViewModel.MergeInto(current, fresh));
        Assert.Same(a, Assert.Single(current));
    }

    [Fact]
    public void Merge_RenameCaseOnly_ShowsTheNewSpelling()
    {
        var a = File("Readme.md");
        var current = new ObservableCollection<FileItem> { a };
        var renamed = File("README.md");
        Assert.True(TabViewModel.MergeInto(current, new List<FileItem> { renamed }));
        Assert.Same(renamed, Assert.Single(current));
    }

    // ---- virtual files ----------------------------------------------------------------------

    private static byte[] Descriptor(params (string Name, bool Dir, long Size)[] entries)
    {
        var b = new byte[4 + entries.Length * 592];
        BitConverter.GetBytes(entries.Length).CopyTo(b, 0);
        for (int i = 0; i < entries.Length; i++)
        {
            int o = 4 + i * 592;
            BitConverter.GetBytes(0x4u | 0x40u).CopyTo(b, o); // FD_ATTRIBUTES | FD_FILESIZE
            BitConverter.GetBytes(entries[i].Dir ? 0x10u : 0x80u).CopyTo(b, o + 36);
            BitConverter.GetBytes((uint)(entries[i].Size >> 32)).CopyTo(b, o + 64);
            BitConverter.GetBytes((uint)entries[i].Size).CopyTo(b, o + 68);
            Encoding.Unicode.GetBytes(entries[i].Name).CopyTo(b, o + 72);
        }
        return b;
    }

    [Fact]
    public void VirtualFiles_ParsesEveryEntry_NotJustTheFirst()
    {
        var list = VirtualFiles.Parse(Descriptor(("report.pdf", false, 5_000_000_000), ("photos", true, 0), (@"photos\a.jpg", false, 7)));
        Assert.Equal(3, list.Count);
        Assert.Equal("report.pdf", list[0].RelativePath);
        Assert.Equal(5_000_000_000, list[0].Size);
        Assert.True(list[1].IsDirectory);
        Assert.Equal(@"photos\a.jpg", list[2].RelativePath);
    }

    [Fact]
    public void VirtualFiles_CountLargerThanData_StopsAtTheData()
    {
        var b = Descriptor(("one.txt", false, 1));
        BitConverter.GetBytes(50).CopyTo(b, 0);
        Assert.Single(VirtualFiles.Parse(b));
        Assert.Empty(VirtualFiles.Parse(new byte[2]));
    }

    [Theory]
    [InlineData(@"..\..\Windows\evil.dll", @"Windows\evil.dll")]
    [InlineData(@"C:\temp\x.txt", @"C\temp\x.txt")]
    [InlineData("a/b/c.txt", @"a\b\c.txt")]
    [InlineData("bad<>|name?.txt", "badname.txt")]
    [InlineData("..", "download")]
    [InlineData("", "download")]
    public void VirtualFiles_NamesCannotLeaveTheTargetFolder(string sent, string expected) =>
        Assert.Equal(expected, VirtualFiles.SafeRelative(sent));

    // ---- Windows menu ----------------------------------------------------------------------

    [Theory]
    [InlineData("delete", "file.delete")]
    [InlineData("rename", "file.rename")]
    [InlineData("cut", "edit.cut")]
    [InlineData("copy", "edit.copy")]
    [InlineData("paste", "edit.paste")]
    [InlineData("properties", null)]
    [InlineData("open", null)]
    [InlineData("pastelink", null)]
    [InlineData("", null)]
    public void WindowsVerbs_ThatSkipUndo_GoToFilesCommands(string verb, string? command) =>
        Assert.Equal(command, ShellContextMenu.FilesCommandFor(verb));

    [Fact]
    public void MenuText_DoublesAmpersandsAndAddsShortcut()
    {
        Assert.Equal("Copy && paste\tCtrl+C", ShellContextMenu.MenuText("Copy & paste", "Ctrl+C"));
        Assert.Equal("Tools", ShellContextMenu.MenuText("Tools", ""));
    }

    // ---- drives -----------------------------------------------------------------------------

    [Fact]
    public void MissingDrive_OnlyForDriveLettersThatAreGone()
    {
        var roots = new HashSet<string>(new[] { @"C:\", @"D:\" }, StringComparer.OrdinalIgnoreCase);
        Assert.Null(MainViewModel.MissingDrive(@"c:\Users", roots));
        Assert.Equal(@"E:\", MainViewModel.MissingDrive(@"e:\photos\2026", roots));
        Assert.Equal(@"E:\", MainViewModel.MissingDrive(@"E:", roots));
        Assert.Null(MainViewModel.MissingDrive(@"\\server\share\x", roots));
        Assert.Null(MainViewModel.MissingDrive("shell:MyComputerFolder", roots));
    }
}
