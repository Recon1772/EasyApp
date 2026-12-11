using System.Text;
using EasyFile.Core.Hashing;

namespace EasyApp.Tests;

public class HashTests
{
    // Well-known digests of "abc".
    private const string Md5 = "900150983cd24fb0d6963f7d28e17f72";
    private const string Sha1 = "a9993e364706816aba3e25717850c26c9cd0d89d";
    private const string Sha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    private const string Sha512 = "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f";

    [Fact]
    public void Sum_line_uses_sha256sum_format_and_reads_back()
    {
        string line = HashService.SumLine(Sha256, @"C:\x\file name.iso");
        Assert.Equal(Sha256 + " *file name.iso", line);
        Assert.Equal(Sha256, HashService.Normalize(line));
        Assert.Equal("SHA-256", HashService.Label(HashAlgo.SHA256));
    }

    [Fact]
    public void Computes_all_algorithms_in_one_pass()
    {
        using var t = new TempDir();
        string f = t.File("abc.txt");
        File.WriteAllBytes(f, Encoding.ASCII.GetBytes("abc"));
        var all = HashService.Compute(f, new[] { HashAlgo.MD5, HashAlgo.SHA1, HashAlgo.SHA256, HashAlgo.SHA512 });
        Assert.Equal(Md5, all[HashAlgo.MD5]);
        Assert.Equal(Sha1, all[HashAlgo.SHA1]);
        Assert.Equal(Sha256, all[HashAlgo.SHA256]);
        Assert.Equal(Sha512, all[HashAlgo.SHA512]);
    }

    [Fact]
    public void Large_file_reports_progress_and_cancels()
    {
        using var t = new TempDir();
        string f = t["big.bin"];
        File.WriteAllBytes(f, new byte[12 * 1024 * 1024]);
        var reports = new List<double>();
        HashService.Compute(f, HashAlgo.SHA256, new SyncProgress(reports.Add));
        Assert.Equal(1.0, reports.Last());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => HashService.Compute(f, HashAlgo.SHA256, null, cts.Token));
    }

    [Theory]
    [InlineData("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD")]
    [InlineData("ba:78:16:bf:8f:01:cf:ea:41:41:40:de:5d:ae:22:23:b0:03:61:a3:96:17:7a:9c:b4:10:ff:61:f2:00:15:ad")]
    [InlineData("  ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  abc.txt")]
    [InlineData("SHA256 (abc.txt) = ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    public void Normalizes_pasted_hashes(string pasted) => Assert.Equal(Sha256, HashService.Normalize(pasted));

    [Fact]
    public void Verifies_and_guesses()
    {
        var computed = new Dictionary<HashAlgo, string> { [HashAlgo.MD5] = Md5, [HashAlgo.SHA256] = Sha256 };
        Assert.Equal(HashAlgo.MD5, HashService.Verify(Md5.ToUpperInvariant(), computed));
        Assert.Null(HashService.Verify("deadbeef", computed));
        Assert.Equal(HashAlgo.SHA1, HashService.Guess(Sha1));
        Assert.Null(HashService.Guess("abc"));
    }

    [Fact]
    public void Files_equal()
    {
        using var t = new TempDir();
        string a = t.File("a", "same"), b = t.File("b", "same"), c = t.File("c", "diff");
        Assert.True(HashService.FilesEqual(a, b));
        Assert.False(HashService.FilesEqual(a, c));
    }

    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double> _a;
        public SyncProgress(Action<double> a) { _a = a; }
        public void Report(double value) => _a(value);
    }
}
