using EasyFile.Core.IO;

namespace EasyApp.Tests;

public class PathParserTests
{
    [Fact]
    public void Expands_environment_variables()
    {
        var r = PathParser.Parse("%USERPROFILE%\\Documents");
        Assert.True(r.IsValid);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents"), r.Path, ignoreCase: true);
    }

    [Fact]
    public void Unknown_variable_is_an_error()
    {
        var r = PathParser.Parse("%NOPE_NOT_A_VAR_123%\\x");
        Assert.False(r.IsValid);
        Assert.Contains("NOPE_NOT_A_VAR_123", r.Error);
    }

    [Fact]
    public void Shell_folders_resolve()
    {
        var r = PathParser.Parse("shell:AppData\\Microsoft");
        Assert.True(r.IsValid);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft"), r.Path, ignoreCase: true);
        Assert.True(PathParser.Parse("shell:downloads").IsValid);
        Assert.False(PathParser.Parse("shell:doesnotexist").IsValid);
    }

    [Theory]
    [InlineData("shell:RecycleBinFolder", PathKind.RecycleBin)]
    [InlineData("This PC", PathKind.ThisPC)]
    [InlineData("shell:MyComputerFolder", PathKind.ThisPC)]
    public void Virtual_locations(string input, PathKind kind) => Assert.Equal(kind, PathParser.Parse(input).Kind);

    [Theory]
    [InlineData("C:/Windows/System32", @"C:\Windows\System32")]
    [InlineData("\"C:\\Windows\\\"", @"C:\Windows")]
    [InlineData("c:", @"C:\")]
    [InlineData("/c/Users", @"C:\Users")]
    [InlineData("/mnt/d/data", @"D:\data")]
    [InlineData("file:///C:/Program%20Files", @"C:\Program Files")]
    [InlineData(@"C:\Windows\..\Users\.\", @"C:\Users")]
    public void Normalizes(string input, string expected) => Assert.Equal(expected, PathParser.Parse(input).Path, ignoreCase: true);

    [Fact]
    public void Relative_paths_use_current_folder()
    {
        Assert.Equal(@"C:\Windows\System32", PathParser.Parse("System32", @"C:\Windows").Path, ignoreCase: true);
        Assert.Equal(@"C:\", PathParser.Parse("..", @"C:\Windows").Path, ignoreCase: true);
        Assert.False(PathParser.Parse("relative").IsValid);
    }

    [Fact]
    public void Rejects_wildcards() => Assert.False(PathParser.Parse(@"C:\a*b").IsValid);

    [Fact]
    public void Long_paths_parse()
    {
        string longPath = @"C:\" + string.Join("\\", Enumerable.Repeat("abcdefghij", 40));
        var r = PathParser.Parse(longPath);
        Assert.True(r.IsValid);
        Assert.True(r.Path.Length > 260);
        Assert.StartsWith(@"\\?\C:\", PathParser.ToLongPath(r.Path));
        Assert.StartsWith(@"\\?\UNC\server\share", PathParser.ToLongPath(@"\\server\share\x"));
    }

    [Fact]
    public void Breadcrumb_segments()
    {
        var s = PathParser.Segments(@"C:\Users\me\Docs");
        Assert.Equal(new[] { "C:", "Users", "me", "Docs" }, s.Select(x => x.Name));
        Assert.Equal(@"C:\", s[0].Path);
        Assert.Equal(@"C:\Users\me", s[2].Path);
        var unc = PathParser.Segments(@"\\server\share\folder");
        Assert.Equal(@"\\server\share", unc[0].Name);
        Assert.Equal(@"\\server\share\folder", unc[1].Path);
    }

    [Theory]
    [InlineData(@"C:\Users\me\file.txt", "/c/Users/me/file.txt", "/mnt/c/Users/me/file.txt")]
    [InlineData(@"D:\", "/d", "/mnt/d")]
    public void Unix_paths(string win, string unix, string wsl)
    {
        Assert.Equal(unix, PathParser.ToUnixPath(win));
        Assert.Equal(wsl, PathParser.ToWslPath(win));
    }

    [Theory]
    [InlineData("ok.txt", true)]
    [InlineData("bad:name", false)]
    [InlineData("trailing.", false)]
    [InlineData("CON", false)]
    [InlineData("con.txt", false)]
    [InlineData("  ", false)]
    [InlineData("console.txt", true)]
    public void File_name_validation(string name, bool ok) => Assert.Equal(ok, PathParser.IsValidFileName(name, out _));

    [Fact]
    public void Unique_names()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\x\a.txt", @"C:\x\a (2).txt" };
        Assert.Equal(@"C:\x\a (3).txt", PathParser.MakeUnique(@"C:\x", "a.txt", taken.Contains));
        Assert.Equal(@"C:\x\b.txt", PathParser.MakeUnique(@"C:\x", "b.txt", taken.Contains));
        Assert.Equal(@"C:\x\a (3).txt", PathParser.MakeUnique(@"C:\x", "a (2).txt", taken.Contains));
    }

    [Fact]
    public void Inside_checks()
    {
        Assert.True(PathParser.IsSameOrInside(@"C:\a", @"C:\a\b"));
        Assert.True(PathParser.IsSameOrInside(@"C:\a\", @"c:\A"));
        Assert.False(PathParser.IsSameOrInside(@"C:\a", @"C:\ab"));
    }

    [Theory]
    [InlineData("photo.JPG", "*.jpg", true)]
    [InlineData("photo.png", "*.jpg;*.png", true)]
    [InlineData("photo.gif", "*.jpg;*.png", false)]
    [InlineData("report-01.docx", "report-??.docx", true)]
    [InlineData("my report.docx", "report", true)]
    public void Wildcards(string name, string pattern, bool match) => Assert.Equal(match, Wildcard.IsMatch(name, pattern));
}
