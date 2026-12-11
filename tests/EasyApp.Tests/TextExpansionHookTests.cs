using System.Reflection;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Switching text expansion off and on: a new hook thread never runs next to an old one.</summary>
public class TextExpansionHookTests
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Type Service = typeof(TextExpansionService);
    private static readonly FieldInfo RunField = Service.GetField("_run", Any)!;

    private static void Start() => Service.GetMethod("Start", Any)!.Invoke(null, null);
    private static Thread ThreadOf(object run) => (Thread)run.GetType().GetField("Thread", Any)!.GetValue(run)!;

    [Fact]
    public void Start_waits_for_an_old_hook_thread_that_is_slow_to_stop()
    {
        // The old run is a stand-in thread without a hook, so the real keyboard is never held up.
        using var release = new ManualResetEventSlim();
        object old = Activator.CreateInstance(RunField.FieldType, nonPublic: true)!;
        var oldThread = new Thread(() => release.Wait()) { IsBackground = true };
        old.GetType().GetField("Thread", Any)!.SetValue(old, oldThread);
        oldThread.Start();
        RunField.SetValue(null, old);
        try
        {
            TextExpansionService.Stop(); // gives up waiting after 2 s
            Assert.False(TextExpansionService.IsRunning);
            Assert.Same(old, RunField.GetValue(null)); // remembered, not forgotten

            var start = new Thread(Start) { IsBackground = true };
            start.Start();
            Thread.Sleep(300);
            Assert.Same(old, RunField.GetValue(null)); // no second thread while the old one lives

            release.Set();
            Assert.True(start.Join(10_000));
            Assert.False(oldThread.IsAlive);
            Assert.NotSame(old, RunField.GetValue(null));
            Assert.True(TextExpansionService.IsRunning);

            // Quick off and on: every stopped thread is gone before the next one runs.
            for (int i = 0; i < 10; i++)
            {
                var before = ThreadOf(RunField.GetValue(null)!);
                TextExpansionService.Stop();
                Start();
                Assert.False(before.IsAlive);
                Assert.True(TextExpansionService.IsRunning);
            }
        }
        finally
        {
            release.Set();
            TextExpansionService.Stop();
        }
        Assert.Null(RunField.GetValue(null));
    }
}
