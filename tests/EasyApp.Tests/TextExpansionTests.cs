using System.Globalization;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Text expansion without the keyboard hook: codes, the typed-text buffer, placeholders, saved codes.</summary>
public class TextExpansionTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private static readonly DateTime T0 = new(2026, 12, 4, 9, 5, 0);
    private static readonly string[] Codes = { ";addr", ";sig", ";a", "brb" };

    private static string? Type(ExpansionBuffer b, string text)
    {
        string? hit = null;
        foreach (char c in text) hit = b.Add(c.ToString(), Codes) ?? hit;
        return hit;
    }

    [Fact]
    public void Buffer_MatchesCodeAtTheEnd_AndForgetsAfterAMatch()
    {
        var b = new ExpansionBuffer();
        Assert.Equal(";sig", Type(b, "hello ;sig"));
        Assert.Equal(0, b.Length);
        Assert.Null(Type(b, "sig"));
    }

    [Fact]
    public void Buffer_PrefersTheLongestCode()
    {
        var codes = new[] { "sig", ";sig" };
        var b = new ExpansionBuffer();
        b.Add(";si", codes);
        Assert.Equal(";sig", b.Add("g", codes));
    }

    [Fact]
    public void Buffer_LetterCode_NeedsAWordStart()
    {
        var b = new ExpansionBuffer();
        Assert.Null(Type(b, "xbrb"));
        b.Clear();
        Assert.Equal("brb", Type(b, "ok brb"));
    }

    [Fact]
    public void Buffer_Backspace_AndLengthCap()
    {
        var b = new ExpansionBuffer();
        Type(b, ";sx");
        b.Backspace();
        Assert.Equal(";sig", Type(b, "ig"));
        Type(b, new string('x', 100));
        Assert.Equal(TextExpansion.MaxCodeLength, b.Length);
        b.Add("😀", Codes);
        b.Backspace(); // both halves of a surrogate pair go in one press
        Assert.Equal(TextExpansion.MaxCodeLength - 2, b.Length);
    }

    [Theory]
    [InlineData(";a", true)]
    [InlineData(";addr", true)]
    [InlineData("x", false)]
    [InlineData("; a", false)]
    [InlineData("a\tb", false)]
    public void CodeProblem_Rules(string code, bool ok) => Assert.Equal(ok, TextExpansion.CodeProblem(code) == null);

    [Fact]
    public void CodeProblem_TooLong() => Assert.NotNull(TextExpansion.CodeProblem(new string('x', TextExpansion.MaxCodeLength + 1)));

    [Fact]
    public void Expand_FillsPlaceholders_AndLeavesTheRest()
    {
        var old = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
        try
        {
            int reads = 0;
            string r = TextExpansion.Expand("{date} {TIME} {date:yyyy-MM-dd} {clipboard}/{clipboard} {name} {date:%}", T0, () => { reads++; return "clip"; });
            Assert.Equal("04/12/2026 09:05 2026-12-04 clip/clip {name} {date:%}", r);
            Assert.Equal(1, reads);
            Assert.Equal("[]", TextExpansion.Expand("[{clipboard}]", T0, () => null));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Store_Codes_OnlyPinned_Unique_DroppedOnUnpin_AndSaved()
    {
        string path = Path.Combine(_t.Path, "clipboard.dat");
        var s = new ClipboardStore(path);
        s.Add("plain", T0);
        s.AddPinned("12 High Street", T0);
        s.AddPinned("Best wishes", T0);
        var plain = s.Entries.First(e => e.Text == "plain");
        var addr = s.Entries.First(e => e.Text == "12 High Street");
        var sig = s.Entries.First(e => e.Text == "Best wishes");

        Assert.NotNull(s.SetCode(plain, ";p"));
        Assert.Null(s.SetCode(addr, ";addr"));
        Assert.NotNull(s.SetCode(sig, ";addr"));
        Assert.NotNull(s.SetCode(sig, "x"));
        Assert.Null(s.SetCode(sig, ";sig"));

        s.Save();
        var back = new ClipboardStore(path);
        back.Load();
        Assert.Equal(";addr", back.Entries.First(e => e.Text == "12 High Street").Code);

        s.SetPinned(sig, false);
        Assert.Null(sig.Code);
        Assert.Null(s.SetCode(addr, ""));
        Assert.Null(addr.Code);
    }

    [Fact]
    public void Store_AddPinned_KeepsImportedCode_UnlessTaken()
    {
        var s = new ClipboardStore(Path.Combine(_t.Path, "c.dat"));
        Assert.True(s.AddPinned("a", T0, ";a1"));
        Assert.True(s.AddPinned("b", T0, ";a1"));   // code taken: added without it
        Assert.Null(s.Entries.First(e => e.Text == "b").Code);
        s.Add("c", T0);
        Assert.True(s.AddPinned("c", T0, ";c"));    // pins the existing copy and gives it the code
        Assert.Equal(";c", s.Entries.First(e => e.Text == "c").Code);
        Assert.False(s.AddPinned("a", T0, ";other")); // already pinned with a code: unchanged
        Assert.Equal(";a1", s.Entries.First(e => e.Text == "a").Code);
    }

    [Fact]
    public void Backup_CarriesCodes()
    {
        var entries = new[] { new ClipEntry { Text = "x", Pinned = true, Code = ";x", Copied = T0 } };
        var b = BackupService.Build(new AppConfig(), null, entries, null, "2.7.0", T0);
        var back = BackupService.Parse(BackupService.Serialize(b));
        Assert.Equal(";x", back.PinnedClips![0].Code);
    }

    [Fact]
    public void Config_ExpansionOffByDefault_WithExcludedApps()
    {
        var c = new AppConfig();
        Assert.False(c.TextExpansion);
        c.TextExpansionExcludedApps = new() { " KeePass.exe ", "keepass.exe", "" };
        ConfigService.Sanitize(c);
        Assert.Equal(new[] { "KeePass.exe" }, c.TextExpansionExcludedApps);
    }
}
