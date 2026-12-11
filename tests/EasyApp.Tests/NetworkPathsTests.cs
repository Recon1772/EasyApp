using EasyFile.Core.IO;

namespace EasyApp.Tests;

public class NetworkPathsTests
{
    [Fact]
    public void Unc_paths_are_network_local_paths_are_not()
    {
        Assert.True(NetworkPaths.IsNetwork(@"\\server\share\folder"));
        Assert.True(NetworkPaths.IsNetwork(@"\\?\UNC\server\share"));
        Assert.False(NetworkPaths.IsNetwork(@"\\?\C:\Windows"));
        Assert.False(NetworkPaths.IsNetwork(Environment.SystemDirectory));
        Assert.False(NetworkPaths.IsNetwork(""));
        Assert.False(NetworkPaths.IsNetwork("search:foo"));
    }

    [Fact]
    public void Share_root_is_server_and_share_or_drive()
    {
        Assert.Equal(@"\\server\share", NetworkPaths.ShareRoot(@"\\server\share\a\b"));
        Assert.Equal(@"\\server\share", NetworkPaths.ShareRoot(@"\\?\UNC\server\share\a"));
        Assert.Equal(@"Z:\", NetworkPaths.ShareRoot(@"z:\docs\x.txt"));
    }

    [Fact]
    public async Task A_hanging_share_times_out_and_is_marked_offline()
    {
        string share = @"\\nf-test-hang\share" + Guid.NewGuid().ToString("N");
        // The fake share hangs until the probe has answered. If ProbeAsync waited for the check instead of
        // timing out, it would get "true" (after 30 s) and the first assert fails. No stopwatch: on busy CI
        // runners the timeout's continuation can wait seconds for a thread-pool thread.
        var release = new ManualResetEventSlim();
        bool online = await NetworkPaths.ProbeAsync(share + @"\sub", TimeSpan.FromMilliseconds(200), _ => { release.Wait(TimeSpan.FromSeconds(30)); return true; });
        release.Set();
        Assert.False(online);
        Assert.Equal(NetState.Offline, NetworkPaths.StateOf(share));
        Assert.False(NetworkPaths.ExistsNoWait(share + @"\anything"));
    }

    [Fact]
    public async Task Probes_of_one_share_share_a_single_check()
    {
        string share = @"\\nf-test-once\share" + Guid.NewGuid().ToString("N");
        int calls = 0;
        var gate = new ManualResetEventSlim();
        bool Exists(string _) { Interlocked.Increment(ref calls); gate.Wait(5000); return true; }
        var a = NetworkPaths.ProbeAsync(share, TimeSpan.FromSeconds(5), Exists);
        var b = NetworkPaths.ProbeAsync(share + @"\x", TimeSpan.FromSeconds(5), Exists);
        gate.Set();
        Assert.True(await a);
        Assert.True(await b);
        Assert.Equal(1, calls);
        Assert.Equal(NetState.Online, NetworkPaths.StateOf(share));

        // After it ends, a new check runs again.
        Assert.True(await NetworkPaths.ProbeAsync(share, TimeSpan.FromSeconds(5), Exists));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RunAsync_gives_up_after_the_timeout()
    {
        string share = @"\\nf-test-run\share" + Guid.NewGuid().ToString("N");
        // The work hangs until the timeout has been seen, so a busy CI runner can't let it finish first (see the probe test above).
        var release = new ManualResetEventSlim();
        await Assert.ThrowsAsync<TimeoutException>(() => NetworkPaths.RunAsync(share, () => { release.Wait(TimeSpan.FromSeconds(30)); return 1; }, TimeSpan.FromMilliseconds(100)));
        release.Set();
        Assert.Equal(NetState.Offline, NetworkPaths.StateOf(share));
    }

    [Fact]
    public void Unknown_share_counts_as_existing_without_waiting()
    {
        Assert.True(NetworkPaths.ExistsNoWait(@"\\nf-never-checked\share" + Guid.NewGuid().ToString("N")));
    }
}
