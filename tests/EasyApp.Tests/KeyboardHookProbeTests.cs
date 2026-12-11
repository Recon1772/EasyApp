using System.Reflection;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>Two keyboard hooks at once (EasyStart and EasyFile both running) must not take each other's probe key.</summary>
public class KeyboardHookProbeTests
{
    private static ManualResetEventSlim ProbeSeen(KeyboardHook hook) =>
        (ManualResetEventSlim)typeof(KeyboardHook).GetField("_probeSeen", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(hook)!;

    [Fact]
    public void A_hook_ignores_another_hooks_probe()
    {
        // Win+F24: a combo nobody presses, so the hooks are installed but never act on a real key.
        var combo = new[] { new KeyboardHook.Combo(0, 0x87, () => { }) };
        var first = new KeyboardHook(a => a(), _ => { });
        var second = new KeyboardHook(a => a(), _ => { });
        try
        {
            first.Configure(null, combo);
            second.Configure(null, combo); // installed last, so Windows gives it every key first
            if (first.Status != KeyboardHook.State.On || second.Status != KeyboardHook.State.On) return; // no hooks on this machine

            first.CheckAlive();
            Assert.False(ProbeSeen(second).IsSet);
        }
        finally
        {
            second.Stop();
            first.Stop();
        }
    }
}
