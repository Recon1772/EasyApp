using EasyFile.Core.IO;
using EasyFile.Core.Undo;

namespace EasyApp.Tests;

/// <summary>
/// Uses the real Windows Recycle Bin with one uniquely named temp file, which the test restores
/// (or, if restore fails, purges) so the user's bin is left as it was.
/// </summary>
public class RealRecycleBinTests
{
    [Fact]
    public void Recycle_then_restore_through_undo()
    {
        using var t = new TempDir();
        if (!WindowsRecycleBin.DriveHasRecycleBin(t.Path, out _)) return; // temp on a drive with no bin
        string f = t.File($"nf-bin-test-{Guid.NewGuid():N}.txt", "restore me");
        var start = DateTime.UtcNow;
        Assert.True(WindowsRecycleBin.Instance.Recycle(new[] { f }, out var err), err);
        Assert.False(File.Exists(f));
        try
        {
            var listed = WindowsRecycleBin.Instance.List().FirstOrDefault(i => string.Equals(i.OriginalPath, f, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(listed);
            Assert.True(listed!.DeletedUtc >= start.AddSeconds(-5));

            var undo = new UndoManager(RealFileSystem.Instance);
            undo.Push(new RecycleUndo(new[] { f }, start));
            var r = undo.Undo();
            Assert.True(r.Success, r.Message + string.Join(";", r.Problems));
            Assert.Equal("restore me", File.ReadAllText(f));
        }
        finally
        {
            var leftover = WindowsRecycleBin.Instance.List().Where(i => string.Equals(i.OriginalPath, f, StringComparison.OrdinalIgnoreCase));
            foreach (var i in leftover) WindowsRecycleBin.DeletePermanently(i, out _);
        }
    }

    [Fact]
    public void Network_paths_have_no_bin() =>
        Assert.False(WindowsRecycleBin.DriveHasRecycleBin(@"\\server\share\file.txt", out _));
}
