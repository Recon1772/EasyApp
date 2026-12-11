using EasyFile.Core.IO;
using EasyFile.Core.Search;

namespace EasyApp.Tests;

public class FileQueryTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 15, 0, 0); // a Thursday
    private const long GB = 1024L * 1024 * 1024;

    [Fact]
    public void Empty_MatchesEverything()
    {
        var q = FileQuery.Parse("  ", Now);
        Assert.True(q.IsEmpty);
        Assert.True(q.Matches("a.txt", false, 1, Now));
    }

    [Fact]
    public void Words_MustAllAppearInName()
    {
        var q = FileQuery.Parse("trip 2024", Now);
        Assert.True(q.Matches("Trip to Rome 2024.mp4", false, 1, Now));
        Assert.False(q.Matches("trip.mp4", false, 1, Now));
    }

    [Fact]
    public void QuotedPhrase_IsOneWord()
    {
        var q = FileQuery.Parse("\"new york\"", Now);
        Assert.True(q.Matches("New York.jpg", false, 1, Now));
        Assert.False(q.Matches("york new.jpg", false, 1, Now));
    }

    [Fact]
    public void Wildcards_MatchWholeName()
    {
        var q = FileQuery.Parse("*.mp4", Now);
        Assert.True(q.Matches("a.mp4", false, 1, Now));
        Assert.False(q.Matches("a.mp4.part", false, 1, Now));
    }

    [Fact]
    public void Type_Size_Modified_Combined()
    {
        var q = FileQuery.Parse("type:video size:>1GB modified:thisweek", Now);
        Assert.Empty(q.Problems);
        Assert.True(q.Matches("film.mkv", false, 2 * GB, Now.AddDays(-1)));
        Assert.False(q.Matches("film.mkv", false, GB, Now.AddDays(-1)));        // not larger than 1 GB
        Assert.False(q.Matches("film.mkv", false, 2 * GB, Now.AddDays(-10)));   // last week
        Assert.False(q.Matches("film.pdf", false, 2 * GB, Now.AddDays(-1)));    // not a video
        Assert.False(q.Matches("film", true, -1, Now));                         // folders have no size
    }

    [Fact]
    public void SizeRange_AndLessThan()
    {
        Assert.True(FileQuery.Parse("size:1MB..10MB", Now).Matches("a", false, 5 * 1024 * 1024, Now));
        Assert.False(FileQuery.Parse("size:1MB..10MB", Now).Matches("a", false, 11 * 1024 * 1024, Now));
        Assert.True(FileQuery.Parse("size:<1KB", Now).Matches("a", false, 1000, Now));
        Assert.False(FileQuery.Parse("size:<1KB", Now).Matches("a", false, 1024, Now));
    }

    [Theory]
    [InlineData("modified:today", 0, true)]
    [InlineData("modified:today", -1, false)]
    [InlineData("modified:yesterday", -1, true)]
    [InlineData("modified:yesterday", 0, false)]
    [InlineData("modified:7d", -6, true)]
    [InlineData("modified:7d", -8, false)]
    [InlineData("modified:thismonth", -2, true)]
    [InlineData("modified:thisyear", -400, false)]
    [InlineData("modified:2026-12-01", -2, true)]
    [InlineData("modified:>2026-11-30", -2, true)]
    [InlineData("modified:<2026-11-30", -2, false)]
    public void Dates(string query, int daysAgo, bool expected) =>
        Assert.Equal(expected, FileQuery.Parse(query, Now).Matches("a.txt", false, 1, Now.Date.AddDays(daysAgo).AddHours(9)));

    [Fact]
    public void Ext_And_FolderType()
    {
        var q = FileQuery.Parse("ext:pdf,docx", Now);
        Assert.True(q.Matches("a.PDF", false, 1, Now));
        Assert.False(q.Matches("a.txt", false, 1, Now));
        Assert.True(FileQuery.Parse("type:folder", Now).Matches("src", true, -1, Now));
        Assert.False(FileQuery.Parse("type:folder", Now).Matches("a.txt", false, 1, Now));
    }

    [Fact]
    public void UnknownParts_AreReportedAndIgnored()
    {
        var q = FileQuery.Parse("color:red type:banana size:big trip", Now);
        Assert.Equal(new[] { "color:red", "type:banana", "size:big" }, q.Problems);
        Assert.True(q.Matches("trip.txt", false, 1, Now));
        Assert.Contains("Not understood", q.Describe());
    }

    [Fact]
    public void Describe_InPlainWords()
    {
        Assert.Equal("Videos larger than 1 GB, changed this week, name contains \"trip\"",
            FileQuery.Parse("type:video size:>1GB modified:thisweek trip", Now).Describe());
        Assert.Equal("PDF files", FileQuery.Parse("ext:pdf", Now).Describe());
    }

    [Fact]
    public void DriveLetterPaths_AreNameWords()
    {
        var q = FileQuery.Parse("C:", Now);
        Assert.Empty(q.Problems);
        Assert.Single(q.NameWords);
    }

    [Fact]
    public void SearchEngine_AppliesQuery()
    {
        using var t = new TempDir();
        t.File(@"a\movie.mp4", new string('x', 3000));
        t.File(@"a\b\clip.mp4", "x");
        t.File(@"a\notes.txt", new string('x', 3000));
        var hits = new List<SearchHit>();
        SearchEngine.Run(new SearchOptions { Root = t.Path, Query = FileQuery.Parse("type:video size:>2KB") }, b => hits.AddRange(b), null, CancellationToken.None);
        Assert.Equal("movie.mp4", Path.GetFileName(Assert.Single(hits).FullPath));
    }

    // ---- parser edge cases ---------------------------------------------------------------------

    [Fact]
    public void UnclosedQuote_RunsToTheEnd()
    {
        var q = FileQuery.Parse("\"new york", Now);
        Assert.Equal("new york", Assert.Single(q.NameWords));
        Assert.Empty(FileQuery.Parse("\"  \"", Now).NameWords);
    }

    [Fact]
    public void Keys_AreCaseInsensitive_AndHaveAliases()
    {
        Assert.Contains(FileCategory.Video, FileQuery.Parse("TYPE:Video", Now).Types);
        Assert.Contains(FileCategory.Image, FileQuery.Parse("kind:photos", Now).Types);
        Assert.NotNull(FileQuery.Parse("Changed:today", Now).After);
        Assert.NotNull(FileQuery.Parse("date:today", Now).After);
        Assert.Empty(FileQuery.Parse("SIZE:>1mb", Now).Problems);
    }

    [Fact]
    public void Lists_CommaSeparated()
    {
        var q = FileQuery.Parse("type:video,audio ext:.pdf,*.DOCX,", Now);
        Assert.True(q.Types.SetEquals(new[] { FileCategory.Video, FileCategory.Audio }));
        Assert.True(q.Extensions.SetEquals(new[] { ".pdf", ".docx" }));
        var ext = FileQuery.Parse("ext:pdf,docx", Now);
        Assert.True(ext.Matches("a.Docx", false, 1, Now));
        Assert.False(ext.Matches("docx", true, -1, Now));               // folders never match ext:
    }

    [Fact]
    public void Colons_ThatAreNotKeys_AreNameWords()
    {
        foreach (var text in new[] { @"C:\Users", ":leading", "trailing:", "a:" })
        {
            var q = FileQuery.Parse(text, Now);
            Assert.Empty(q.Problems);
            Assert.Equal(text, Assert.Single(q.NameWords));
        }
        Assert.Single(FileQuery.Parse("name:*.log", Now).NamePatterns);
    }

    [Theory]
    [InlineData("100", 100)]
    [InlineData("1k", 1024)]
    [InlineData("1.5KB", 1536)]
    [InlineData("2m", 2 * 1024 * 1024)]
    [InlineData(" 1 GB", -1)]   // spaces inside are not allowed
    [InlineData("1,5KB", -1)]
    [InlineData("-1", -1)]
    [InlineData("KB", -1)]
    [InlineData("", -1)]
    public void Bytes_ParsesUnits(string text, long expected)
    {
        if (expected < 0) Assert.Throws<FormatException>(() => FileQuery.Bytes(text));
        else Assert.Equal(expected, FileQuery.Bytes(text));
    }

    [Fact]
    public void SizeBounds_AreInclusiveOrExclusiveAsWritten()
    {
        Assert.True(FileQuery.Parse("size:>=1KB", Now).Matches("a", false, 1024, Now));
        Assert.False(FileQuery.Parse("size:>1KB", Now).Matches("a", false, 1024, Now));
        Assert.True(FileQuery.Parse("size:<=1KB", Now).Matches("a", false, 1024, Now));
        Assert.True(FileQuery.Parse("size:1KB", Now).Matches("a", false, 1024, Now));
        Assert.False(FileQuery.Parse("size:1KB", Now).Matches("a", false, 1025, Now));
        Assert.Equal("size:x..1KB", Assert.Single(FileQuery.Parse("size:x..1KB", Now).Problems));
    }

    [Fact]
    public void Dates_AbsoluteAndRelative()
    {
        var year = FileQuery.Parse("modified:2025", Now);
        Assert.True(year.Matches("a", false, 1, new DateTime(2025, 12, 31, 23, 0, 0)));
        Assert.False(year.Matches("a", false, 1, new DateTime(2026, 1, 1)));
        var after = FileQuery.Parse("modified:>2026-11", Now);
        Assert.False(after.Matches("a", false, 1, new DateTime(2026, 11, 30)));
        Assert.True(after.Matches("a", false, 1, new DateTime(2026, 12, 1)));
        var before = FileQuery.Parse("modified:<2026-11-15", Now);
        Assert.True(before.Matches("a", false, 1, new DateTime(2026, 11, 14, 23, 0, 0)));
        Assert.False(before.Matches("a", false, 1, new DateTime(2026, 11, 15)));
        Assert.Equal(Now.Date.AddDays(-6), FileQuery.Parse("modified:7d", Now).After);
        Assert.Equal(Now.Date.AddMonths(-2), FileQuery.Parse("modified:2m", Now).After);
        Assert.Equal("modified:2026-13-01", Assert.Single(FileQuery.Parse("modified:2026-13-01", Now).Problems));
        Assert.Equal("modified:soon", Assert.Single(FileQuery.Parse("modified:soon", Now).Problems));
    }
}
