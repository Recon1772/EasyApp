using System.Windows.Input;
using System.Windows.Threading;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>The shared key→action table (POLISH shortcuts): in-app matching, refused global keys, duplicates, parsing.</summary>
public class ShortcutManagerTests
{
    private static Shortcut InApp(string id, string gesture, Action run, Func<bool>? canRun = null) =>
        new() { Id = id, Name = id, Gesture = gesture, Kind = ShortcutKind.InApp, Run = run, CanRun = canRun };

    [Fact]
    public void HandleKey_SkipsWhatCannotRunOrIsNotAllowedHere_AndPassesTheKeyOn()
    {
        int a = 0, b = 0;
        using var m = new ShortcutManager("Test", _ => { }, _ => { });
        bool aCanRun = false;
        m.InApp = () => [InApp("a", "Ctrl+K", () => a++, () => aCanRun), InApp("b", "Ctrl+K|Ctrl+J", () => b++)];

        Assert.True(m.HandleKey(Key.K, ModifierKeys.Control, _ => true)); // a can't run: b gets it
        Assert.Equal((0, 1), (a, b));
        aCanRun = true;
        Assert.True(m.HandleKey(Key.K, ModifierKeys.Control, _ => true)); // first match wins
        Assert.Equal((1, 1), (a, b));
        Assert.False(m.HandleKey(Key.K, ModifierKeys.Control, _ => false)); // not allowed where focus is: not ours
        Assert.True(m.HandleKey(Key.J, ModifierKeys.Control, s => s.Id == "b"));
        Assert.False(m.HandleKey(Key.L, ModifierKeys.Control, _ => true));
        Assert.False(m.HandleKey(Key.LeftCtrl, ModifierKeys.Control, _ => true));
        Assert.Equal((1, 2), (a, b));
    }

    [Fact]
    public void Set_LogsKeysUsedTwice()
    {
        var warnings = new List<string>();
        using var m = new ShortcutManager("Test", _ => { }, warnings.Add);
        m.InApp = () => [InApp("one", "Ctrl+Shift+K", () => { }), InApp("two", "ctrl+shift+k", () => { }), InApp("three", "Ctrl+L", () => { })];
        m.Set("none", []);
        Assert.Single(warnings);
        Assert.Contains("Ctrl+Shift+K: one, two", warnings[0]);
    }

    [Fact]
    public void Set_InvalidGlobalKey_IsRefusedWithReason()
    {
        using var m = new ShortcutManager("Test", _ => { }, _ => { });
        m.Set("g", [new Shortcut { Id = "bad", Name = "Bad", Gesture = "Ctrl+Nope", Kind = ShortcutKind.Global, Run = () => { } }]);
        var (state, detail) = m.Status("bad");
        Assert.Equal(ShortcutState.Refused, state);
        Assert.Contains("not a key combination", detail);
    }

    [Fact]
    public void GlobalKeyTakenByAnotherOwner_GivesOneNotice_AndWorksAgainOnceFree()
    {
        Sta(() =>
        {
            const string key = "Ctrl+Alt+Shift+F22";
            var problems = new List<string>();
            var owner = new ShortcutManager("Owner", _ => { }, _ => { });
            using var m = new ShortcutManager("Test", _ => { }, _ => { });
            m.Problem += (title, text) => problems.Add(title + ": " + text);
            Shortcut Entry() => new() { Id = "k", Name = "Test key", Gesture = key, Kind = ShortcutKind.Global, Run = () => { }, Hint = "Pick another." };

            owner.Set("g", [Entry()]);
            Assert.Equal(ShortcutState.Registered, owner.Status("k").State);

            m.Set("g", [Entry()]);
            Pump();
            Assert.Equal(ShortcutState.Refused, m.Status("k").State);
            Assert.Contains("already used", m.Status("k").Detail);
            Assert.Single(problems);
            Assert.Contains("Test key", problems[0]);
            Assert.Contains("Pick another.", problems[0]);

            m.Set("g", [Entry()]); // still taken: no second notice for the same key
            Pump();
            Assert.Single(problems);

            owner.Dispose(); // the key is free now; registering again (as after sleep or unlock) gets it
            m.Reapply();
            Assert.Equal(ShortcutState.Registered, m.Status("k").State);
            m.Set("g", []);
            Assert.Equal(ShortcutState.Off, m.Status("k").State);
        });
    }

    [Theory]
    [InlineData("Win+Space", 0x8u, 0x20)]
    [InlineData("Ctrl+Alt+Space", 0x3u, 0x20)]
    [InlineData("Win+Ctrl+Alt+1", 0xBu, 0x31)]
    public void TryParse_Combos(string text, uint mods, int vk)
    {
        Assert.True(ShortcutManager.TryParse(text, out uint m, out int v));
        Assert.Equal((mods, vk), (m, v));
    }

    [Theory]
    [InlineData("Off")]
    [InlineData("")]
    [InlineData("T")]          // no modifier: would steal a plain letter everywhere
    [InlineData("Ctrl+Nope")]
    public void TryParse_Rejects(string text) => Assert.False(ShortcutManager.TryParse(text, out _, out _));

    /// <summary>Runs the queued dispatcher work up to idle priority (the notice waits for ApplicationIdle).</summary>
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.SystemIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static void Sta(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw new Exception("STA test failed", error);
    }
}
