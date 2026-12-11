using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>"Open EasyFile instead of File Explorer": only one process (here: thread) owns the takeover at a time.</summary>
public sealed class ExplorerTakeoverTests
{
    private readonly string _lock = @"Local\EasyAppTests.ExplorerTakeover." + Guid.NewGuid().ToString("N");

    private static bool OnOtherThread(Func<bool> f)
    {
        bool r = false;
        var t = new Thread(() => r = f());
        t.Start();
        t.Join();
        return r;
    }

    [Fact]
    public void Only_one_owner_and_turning_off_lets_go()
    {
        var log = new List<string>();
        using var first = new ExplorerTakeover(_ => false, log.Add, _lock);
        first.Set(true);
        Assert.True(first.IsOwner);

        // A second owner while the first holds it: no (the mutex is per process in real life, per thread here).
        Assert.False(OnOtherThread(() =>
        {
            var second = new ExplorerTakeover(_ => false, _ => { }, _lock);
            second.Set(true);
            bool owner = second.IsOwner;
            second.Set(false);
            return owner;
        }));

        first.Set(false);
        Assert.False(first.IsOwner);
        Assert.True(OnOtherThread(() =>
        {
            var second = new ExplorerTakeover(_ => false, _ => { }, _lock);
            second.Set(true);
            bool owner = second.IsOwner;
            second.Set(false);
            return owner;
        }));
        Assert.Contains("Show in folder: on", log);
        Assert.Contains("Show in folder: off", log);
    }

    [Fact]
    public void OwnerChanged_fires_on_and_off()
    {
        int changes = 0;
        using var t = new ExplorerTakeover(_ => false, _ => { }, _lock);
        t.OwnerChanged += () => changes++;
        t.Set(true);
        t.Set(true); // already on: nothing new
        t.Set(false);
        Assert.Equal(2, changes);
    }
}
