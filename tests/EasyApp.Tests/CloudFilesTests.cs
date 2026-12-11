using EasyFile.Core.IO;

namespace EasyApp.Tests;

public class CloudFilesTests
{
    [Fact]
    public void Attributes_map_to_status()
    {
        Assert.Equal(CloudState.Available, CloudFiles.FromAttributes(FileAttributes.Archive));
        Assert.Equal(CloudState.AlwaysKeep, CloudFiles.FromAttributes(FileAttributes.Archive | CloudFiles.Pinned));
        Assert.Equal(CloudState.OnlineOnly, CloudFiles.FromAttributes(FileAttributes.Archive | CloudFiles.RecallOnDataAccess | CloudFiles.Unpinned));
        Assert.Equal(CloudState.OnlineOnly, CloudFiles.FromAttributes(FileAttributes.Offline));
        Assert.Equal(CloudState.Available, CloudFiles.FromAttributes(FileAttributes.Directory | CloudFiles.Unpinned));
        Assert.True(CloudFiles.IsOnlineOnly(CloudFiles.RecallOnDataAccess));
        Assert.False(CloudFiles.IsOnlineOnly(CloudFiles.Pinned | FileAttributes.Archive));
    }

    [Fact]
    public void Plain_folder_is_not_a_sync_root_and_has_nothing_syncing()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "a.txt"), "x");
        Directory.CreateDirectory(Path.Combine(dir.Path, "sub"));
        Assert.False(CloudFiles.IsInSyncRoot(dir.Path));
        Assert.Empty(CloudFiles.NotInSync(dir.Path, CancellationToken.None));
        // Reads one shell property; a normal file has no sync error.
        Assert.Equal(CloudState.Syncing, CloudFiles.SyncingOrError(Path.Combine(dir.Path, "a.txt")));
    }

    [Fact]
    public void Network_paths_are_never_checked_for_sync_roots()
    {
        Assert.False(CloudFiles.IsInSyncRoot(@"\\nf-test-host\share\folder"));
    }
}
