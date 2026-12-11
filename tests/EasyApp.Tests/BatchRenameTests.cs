using EasyFile.Core.Rename;

namespace EasyApp.Tests;

public class BatchRenameTests
{
    private static readonly DateTime When = new(2024, 3, 9, 14, 30, 0);

    private static List<RenameInput> Inputs(params string[] names) =>
        names.Select(n => new RenameInput(@"C:\fake\" + n, n.EndsWith('/'), When, When)).ToList();

    private static IReadOnlyList<RenamePreview> Run(RenameOptions o, params string[] names) =>
        BatchRename.Preview(Inputs(names), o, _ => false);

    [Fact]
    public void Find_replace_plain_text_leaves_extension()
    {
        var r = Run(new RenameOptions { Find = "IMG", Replace = "Photo" }, "IMG_001.jpg", "img_002.jpg");
        Assert.Equal(new[] { "Photo_001.jpg", "Photo_002.jpg" }, r.Select(x => x.NewName));
    }

    [Fact]
    public void Match_case_is_respected()
    {
        var r = Run(new RenameOptions { Find = "IMG", Replace = "P", MatchCase = true }, "IMG_1.jpg", "img_2.jpg");
        Assert.Equal(new[] { "P_1.jpg", "img_2.jpg" }, r.Select(x => x.NewName));
        Assert.False(r[1].Changed);
    }

    [Fact]
    public void Regex_with_groups()
    {
        var r = Run(new RenameOptions { Find = @"(\d+)-(\d+)", Replace = "$2-$1", UseRegex = true }, "a 12-34.txt");
        Assert.Equal("a 34-12.txt", r[0].NewName);
    }

    [Fact]
    public void Invalid_regex_is_reported_not_thrown()
    {
        var r = Run(new RenameOptions { Find = "(unclosed", UseRegex = true }, "a.txt");
        Assert.NotNull(r[0].Error);
    }

    [Fact]
    public void Numbering_and_padding()
    {
        var r = Run(new RenameOptions { Template = "holiday_{n:000}", NumberStart = 9, NumberStep = 1 }, "a.jpg", "b.jpg", "c.png");
        Assert.Equal(new[] { "holiday_009.jpg", "holiday_010.jpg", "holiday_011.png" }, r.Select(x => x.NewName));
    }

    [Fact]
    public void Date_insertion()
    {
        var r = Run(new RenameOptions { Template = "{date:yyyyMMdd}_{name}" }, "scan.pdf");
        Assert.Equal("20240309_scan.pdf", r[0].NewName);
    }

    [Theory]
    [InlineData(CaseMode.Lower, "My File.TXT", "my file.TXT")]
    [InlineData(CaseMode.Upper, "My File.txt", "MY FILE.txt")]
    [InlineData(CaseMode.Title, "my fILE.txt", "My File.txt")]
    [InlineData(CaseMode.Sentence, "mY FILE.txt", "My file.txt")]
    public void Case_changes_keep_extension(CaseMode mode, string input, string expected) =>
        Assert.Equal(expected, Run(new RenameOptions { Case = mode }, input)[0].NewName);

    [Fact]
    public void Case_change_including_extension()
    {
        var r = Run(new RenameOptions { Case = CaseMode.Lower, IncludeExtension = true }, "PHOTO.JPG");
        Assert.Equal("photo.jpg", r[0].NewName);
    }

    [Fact]
    public void Extension_change_and_removal()
    {
        Assert.Equal("a.jpeg", Run(new RenameOptions { NewExtension = ".jpeg" }, "a.jpg")[0].NewName);
        Assert.Equal("a", Run(new RenameOptions { NewExtension = "" }, "a.jpg")[0].NewName);
        Assert.Equal("archive.tar.zip", Run(new RenameOptions { NewExtension = "zip" }, "archive.tar.gz")[0].NewName);
    }

    [Fact]
    public void Duplicate_targets_are_flagged()
    {
        var r = Run(new RenameOptions { Template = "same" }, "a.txt", "b.txt");
        Assert.Null(r[0].Error);
        Assert.NotNull(r[1].Error);
    }

    [Fact]
    public void Existing_file_outside_batch_is_flagged()
    {
        var r = BatchRename.Preview(Inputs("a.txt"), new RenameOptions { Template = "b" }, p => p.EndsWith("b.txt"));
        Assert.Contains("already exists", r[0].Error);
    }

    [Fact]
    public void Illegal_names_are_flagged()
    {
        var r = Run(new RenameOptions { Find = "a", Replace = "a:b" }, "a.txt");
        Assert.NotNull(r[0].Error);
    }

    [Fact]
    public void Swap_on_disk_goes_through_temp_names()
    {
        using var t = new TempDir();
        string a = t.File("a.txt", "A"), b = t.File("b.txt", "B");
        var previews = new List<RenamePreview>
        {
            new(a, "a.txt", "b.txt", null),
            new(b, "b.txt", "a.txt", null),
        };
        BatchRename.Apply(previews);
        Assert.Equal("B", File.ReadAllText(a));
        Assert.Equal("A", File.ReadAllText(b));
        Assert.Equal(2, Directory.GetFiles(t.Path).Length);
    }

    [Fact]
    public void Case_only_rename_on_disk()
    {
        using var t = new TempDir();
        string a = t.File("photo.JPG");
        string d = t.Dir("Folder");
        var p = BatchRename.Preview(new[] { RenameInput.FromPath(a), RenameInput.FromPath(d) }, new RenameOptions { Case = CaseMode.Lower, IncludeExtension = true });
        BatchRename.Apply(p);
        var names = Directory.EnumerateFileSystemEntries(t.Path).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "folder", "photo.jpg" }, names);
    }

    [Fact]
    public void Failure_rolls_back_the_whole_batch()
    {
        using var t = new TempDir();
        string a = t.File("a.txt"), b = t.File("b.txt");
        var previews = new List<RenamePreview>
        {
            new(a, "a.txt", "a2.txt", null),
            new(b, "b.txt", "b2.txt", null),
        };
        File.Delete(b); // second step will fail
        Assert.ThrowsAny<Exception>(() => BatchRename.Apply(previews));
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(t["a2.txt"]));
    }
}
