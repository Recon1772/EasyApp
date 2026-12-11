using System.Text;
using EasyStart.Search;

namespace EasyApp.Tests;

/// <summary>Extra search sources: Everything replies, browser bookmarks, emoji and symbols.</summary>
public class SearchSourcesTests
{
    // ---- Everything ----------------------------------------------------------------------

    private static byte[] EverythingReply(uint requestFlags, params (uint Flags, string[] Strings)[] items)
    {
        var data = new MemoryStream();
        var w = new BinaryWriter(data);
        w.Write((uint)items.Length); w.Write((uint)items.Length); w.Write(0u); w.Write(requestFlags); w.Write(1u);
        int dataStart = 20 + items.Length * 8, offset = dataStart;
        var blobs = new List<byte[]>();
        foreach (var (flags, strings) in items)
        {
            var b = new MemoryStream();
            var bw = new BinaryWriter(b);
            foreach (var s in strings) { bw.Write((uint)s.Length); bw.Write(Encoding.Unicode.GetBytes(s + "\0")); }
            w.Write(flags); w.Write((uint)offset);
            blobs.Add(b.ToArray());
            offset += blobs[^1].Length;
        }
        foreach (var b in blobs) w.Write(b);
        return data.ToArray();
    }

    [Fact]
    public void Everything_ParsesFullPaths_AndSkipsDrives()
    {
        var reply = EverythingReply(0x4,
            (0, new[] { @"C:\Docs\report.pdf" }),
            (1, new[] { @"C:\Docs" }),
            (2, new[] { @"D:" }));
        var list = EverythingClient.ParseReply(reply);
        Assert.Equal(2, list.Count);
        Assert.Equal((@"C:\Docs\report.pdf", false), list[0]);
        Assert.Equal((@"C:\Docs", true), list[1]);
    }

    [Fact]
    public void Everything_SkipsOtherRequestedFieldsInOrder()
    {
        var reply = EverythingReply(0x1 | 0x2 | 0x4, (0, new[] { "a.txt", @"C:\x", @"C:\x\a.txt" }));
        Assert.Equal(@"C:\x\a.txt", Assert.Single(EverythingClient.ParseReply(reply)).Path);
    }

    [Fact]
    public void Everything_BadReplies_GiveNothing()
    {
        Assert.Empty(EverythingClient.ParseReply(new byte[3]));
        Assert.Empty(EverythingClient.ParseReply(EverythingReply(0x1, (0, new[] { "a.txt" }))));
        var cut = EverythingReply(0x4, (0, new[] { @"C:\long\path.txt" }));
        Assert.Empty(EverythingClient.ParseReply(cut[..^10]));
    }

    [Fact]
    public void Everything_QueryLayout()
    {
        var q = EverythingClient.BuildQuery(new IntPtr(0x1234), "abc", 20);
        Assert.Equal(28 + 8, q.Length);
        Assert.Equal(0x1234u, BitConverter.ToUInt32(q, 0));
        Assert.Equal(20u, BitConverter.ToUInt32(q, 16));
        Assert.Equal(0x4u, BitConverter.ToUInt32(q, 20));
        Assert.Equal("abc\0", Encoding.Unicode.GetString(q, 28, 8));
    }

    // ---- Bookmarks -----------------------------------------------------------------------

    [Fact]
    public void Lz4_DecodesLiteralsAndOverlappingMatch()
    {
        // "abc", then copy 6 bytes from 3 back (overlapping), then a literal-only last sequence "!".
        byte[] block = { 0x32, (byte)'a', (byte)'b', (byte)'c', 3, 0, 0x10, (byte)'!' };
        Assert.Equal("abcabcabc!", Encoding.ASCII.GetString(MozLz4.Lz4Block(block, 10)));
    }

    [Fact]
    public void MozLz4_ChecksMagic_AndRejectsBadData()
    {
        var file = Encoding.ASCII.GetBytes("mozLz40\0").Concat(BitConverter.GetBytes(2)).Concat(new byte[] { 0x20, (byte)'h', (byte)'i' }).ToArray();
        Assert.Equal("hi", Encoding.ASCII.GetString(MozLz4.Decode(file)));
        Assert.Throws<InvalidDataException>(() => MozLz4.Decode(Encoding.ASCII.GetBytes("notmozlz4data")));
        Assert.Throws<InvalidDataException>(() => MozLz4.Lz4Block(new byte[] { 0x02, 9, 0 }, 10)); // offset before the start
        Assert.Throws<InvalidDataException>(() => MozLz4.Lz4Block(new byte[] { 0xF0 }, 10));       // truncated
    }

    [Fact]
    public void Chromium_Bookmarks_WalkFolders_AndSkipBookmarklets()
    {
        const string json = """
        { "roots": {
            "bookmark_bar": { "type": "folder", "name": "Bookmarks bar", "children": [
                { "type": "url", "name": "Docs", "url": "https://learn.microsoft.com/" },
                { "type": "folder", "name": "Dev", "children": [
                    { "type": "url", "name": "", "url": "https://github.com/" },
                    { "type": "url", "name": "Bookmarklet", "url": "javascript:alert(1)" } ] } ] },
            "other": { "type": "folder", "name": "Other", "children": [] },
            "sync_transaction_version": "1" } }
        """;
        var list = BookmarksPlugin.ParseChromium(json, "Edge", "Profile 1");
        Assert.Equal(2, list.Count);
        Assert.Equal(new Bookmark("Docs", "https://learn.microsoft.com/", "Bookmarks bar", "Edge", "Profile 1"), list[0]);
        Assert.Equal(("https://github.com/", "https://github.com/", "Bookmarks bar/Dev"), (list[1].Title, list[1].Url, list[1].Folder));
    }

    [Fact]
    public void Firefox_Bookmarks_FromBackupJson()
    {
        const string json = """
        { "title": "", "children": [
            { "title": "menu", "children": [
                { "title": "Mozilla", "uri": "https://www.mozilla.org/" },
                { "title": "Recent tags", "uri": "place:type=6" } ] },
            { "title": "toolbar", "children": [ { "title": "News", "children": [ { "title": "BBC", "uri": "https://www.bbc.co.uk/" } ] } ] } ] }
        """;
        var list = BookmarksPlugin.ParseFirefox(json);
        Assert.Equal(2, list.Count);
        Assert.Equal(("Mozilla", "menu"), (list[0].Title, list[0].Folder));
        Assert.Equal(("BBC", "toolbar/News", "Firefox"), (list[1].Title, list[1].Folder, list[1].Browser));
    }

    [Fact]
    public void Bookmarks_AreOffByDefault()
    {
        var p = SearchPlugins.Get("bookmarks")!;
        Assert.False(p.DefaultEnabled);
        Assert.Equal("*", p.DefaultPrefix);
    }

    // ---- Emoji and symbols ---------------------------------------------------------------

    [Theory]
    [InlineData("grinning face", "😀")]
    [InlineData("rightwards arrow", "→")]
    [InlineData("greek small letter alpha", "α")]
    [InlineData("hebrew letter alef", "א")]
    [InlineData("not equal to", "≠")]
    [InlineData("euro sign", "€")]
    public void Symbols_FindByName(string query, string expected)
    {
        Assert.True(SymbolsPlugin.All.Count > 4000);
        Assert.Equal(expected, SymbolsPlugin.Find(query, 5)[0].Entry.Text);
    }

    [Fact]
    public void Symbols_PrefixOnly_AndResultsPaste()
    {
        var p = SearchPlugins.Get("symbols")!;
        Assert.Equal(":", p.DefaultPrefix);
        Assert.False(p.RunsWithoutPrefix);
        var hit = p.Query("small alpha", true, default).First();
        Assert.Equal("α", ((PluginResult)hit.Item).PasteText);
        Assert.True(p.Query("zzqqxx", true, default).Single().Item.IsNotice);
    }
}
