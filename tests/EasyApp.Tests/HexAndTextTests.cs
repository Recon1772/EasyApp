using System.Text;
using EasyFile.Core.Hex;
using EasyFile.Core.Text;
using EasyApp.Common;

namespace EasyApp.Tests;

public class HexAndTextTests
{
    [Fact]
    public void Hex_reads_across_pages_edits_and_saves_in_place()
    {
        using var t = new TempDir();
        string f = t["data.bin"];
        var data = Enumerable.Range(0, 200_000).Select(i => (byte)(i % 251)).ToArray();
        File.WriteAllBytes(f, data);
        using (var doc = new HexDocument(f))
        {
            var buf = new byte[300];
            Assert.Equal(300, doc.Read(65_400, buf, 300)); // crosses the 64 KB page border
            Assert.Equal(data.Skip(65_400).Take(300), buf);
            doc.Write(10, 0xAB);
            doc.Write(65_536, 0xCD);
            Assert.True(doc.IsModified);
            Assert.Equal(0xAB, doc[10]);
            Assert.True(doc.Undo(out long undone));
            Assert.Equal(65_536, undone);
            Assert.Equal(data[65_536], doc[65_536]);
            doc.Save();
            Assert.False(doc.IsModified);
        }
        var after = File.ReadAllBytes(f);
        Assert.Equal(data.Length, after.Length);
        Assert.Equal(0xAB, after[10]);
        Assert.Equal(data[65_536], after[65_536]);
    }

    [Fact]
    public void Hex_find_forward_backward_and_across_chunks()
    {
        using var t = new TempDir();
        string f = t["find.bin"];
        var data = new byte[3_000_000];
        byte[] marker = { 0xDE, 0xAD, 0xBE, 0xEF };
        marker.CopyTo(data, 1_048_575); // straddles the 1 MB chunk border
        marker.CopyTo(data, 2_500_000);
        File.WriteAllBytes(f, data);
        using var doc = new HexDocument(f);
        Assert.Equal(1_048_575, doc.Find(marker, 0, true, null, CancellationToken.None));
        Assert.Equal(2_500_000, doc.Find(marker, 1_048_576, true, null, CancellationToken.None));
        Assert.Equal(1_048_575, doc.Find(marker, 2_500_000, false, null, CancellationToken.None));
        Assert.Equal(-1, doc.Find(new byte[] { 1, 2, 3 }, 0, true, null, CancellationToken.None));
    }

    [Theory]
    [InlineData("4D 5A 90", new byte[] { 0x4D, 0x5A, 0x90 })]
    [InlineData("0x4D,0x5A", new byte[] { 0x4D, 0x5A })]
    [InlineData("4d5a", new byte[] { 0x4D, 0x5A })]
    public void Parse_hex(string s, byte[] expected) => Assert.Equal(expected, HexDocument.ParseHex(s));

    [Theory]
    [InlineData("0x1F00", 0x1F00)]
    [InlineData("1F00h", 0x1F00)]
    [InlineData("7936", 7936)]
    [InlineData("ff", 255)]
    public void Parse_offset(string s, long expected) => Assert.Equal(expected, HexDocument.ParseOffset(s));

    [Fact]
    public void Detects_encodings()
    {
        Assert.Equal(EncodingKind.Utf8Bom, TextEncoding.Detect(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'a' }));
        Assert.Equal(EncodingKind.Utf16LE, TextEncoding.Detect(new byte[] { 0xFF, 0xFE, (byte)'a', 0 }));
        Assert.Equal(EncodingKind.Utf16LE, TextEncoding.Detect(Encoding.Unicode.GetBytes("hello world, no bom here")));
        Assert.Equal(EncodingKind.Utf8, TextEncoding.Detect(Encoding.UTF8.GetBytes("café ✓")));
        Assert.Equal(EncodingKind.Ansi, TextEncoding.Detect(new byte[] { (byte)'c', (byte)'a', (byte)'f', 0xE9 })); // "café" in 1252
        Assert.Equal(EncodingKind.Utf8, TextEncoding.Detect(new byte[] { (byte)'a', 0xE2, 0x9C }, partialSample: true)); // cut-off "✓"
    }

    [Fact]
    public void Round_trips_each_encoding_and_line_endings()
    {
        string s = "line1\r\nline2 é\r\n";
        foreach (EncodingKind k in Enum.GetValues(typeof(EncodingKind)))
        {
            var bytes = TextEncoding.Encode(s, k);
            Assert.Equal(k, TextEncoding.Detect(bytes));
            Assert.Equal(s, TextEncoding.Decode(bytes, k));
        }
        Assert.Equal(LineEnding.CRLF, TextEncoding.DetectLineEnding(s));
        Assert.Equal(LineEnding.Mixed, TextEncoding.DetectLineEnding("a\nb\r\n"));
        Assert.Equal("a\nb\n", TextEncoding.ConvertLineEndings("a\r\nb\r\n", LineEnding.LF));
        Assert.False(TextEncoding.CanRepresent("emoji 😀", EncodingKind.Ansi));
        Assert.True(TextEncoding.LooksBinary(new byte[] { 0x4D, 0x5A, 0, 0, 3 }));
    }

    [Fact]
    public void Fuzzy_prefers_word_starts()
    {
        Assert.NotNull(Fuzzy.Score("cpo", "Copy to other pane"));
        Assert.Null(Fuzzy.Score("xyz", "Copy"));
        Assert.True(Fuzzy.Score("dl", "Downloads") > Fuzzy.Score("dl", "Old files"));
    }
}
