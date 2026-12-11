using EasyApp.Common;
using EasyStart.Services;
using EasyStart.ViewModels;

namespace EasyApp.Tests;

/// <summary>Macros: config rules and the runner, with a fake command registry.</summary>
public class MacroTests
{
    private static Command Cmd(string id, List<string> log, bool can = true) =>
        new() { Id = id, Title = id, Category = "Test", Execute = () => log.Add(id), CanExecute = () => can };

    private static Macro Make(params (string Command, int Delay)[] steps) =>
        new() { Id = "m1", Name = "Thesis", Steps = steps.Select(s => new MacroStep { Command = s.Command, DelayMs = s.Delay }).ToList() };

    [Fact]
    public async Task Run_RunsInOrder_WaitsBetween_SkipsUnavailableAndMacros()
    {
        var log = new List<string>();
        var waits = new List<int>();
        var all = new[] { Cmd("toggle.focus", log), Cmd("timer.startPause", log), Cmd("off", log, can: false), Cmd("macro.other", log) }
            .ToDictionary(c => c.Id);
        var m = Make(("toggle.focus", 500), ("missing", 0), ("off", 0), ("macro.other", 0), ("timer.startPause", 2000));

        int ran = await MacroService.RunAsync(m, id => all.GetValueOrDefault(id), c => c.Execute(),
            ms => { waits.Add(ms); return Task.CompletedTask; });

        Assert.Equal(2, ran);
        Assert.Equal(new[] { "toggle.focus", "timer.startPause" }, log);
        Assert.Equal(new[] { 500 }, waits); // no wait after the last step
    }

    [Fact]
    public async Task Run_SameMacroTwice_SecondDoesNothingWhileFirstRuns()
    {
        var log = new List<string>();
        var gate = new TaskCompletionSource();
        var all = new[] { Cmd("a", log), Cmd("b", log) }.ToDictionary(c => c.Id);
        var m = Make(("a", 100), ("b", 0));
        var first = MacroService.RunAsync(m, id => all.GetValueOrDefault(id), c => c.Execute(), _ => gate.Task);
        Assert.Equal(0, await MacroService.RunAsync(m, id => all.GetValueOrDefault(id), c => c.Execute(), _ => Task.CompletedTask));
        gate.SetResult();
        Assert.Equal(2, await first);
        Assert.Equal(new[] { "a", "b" }, log);
    }

    [Fact]
    public void Normalize_DropsBadMacrosAndSteps_ClampsDelays_FixesIds()
    {
        var c = new AppConfig
        {
            Macros = new()
            {
                new Macro { Id = "x", Name = " Morning ", Steps = new() { new() { Command = "toggle.focus", DelayMs = 99_000 }, new() { Command = "macro.x" }, new() { Command = " " }, new() { Command = "a", DelayMs = -5 } } },
                new Macro { Id = "x", Name = "Copy" },
                new Macro { Id = "y", Name = "  " },
                null!,
            },
        };
        MacroService.Normalize(c);
        Assert.Equal(new[] { "Morning", "Copy" }, c.Macros.Select(m => m.Name));
        Assert.NotEqual(c.Macros[0].Id, c.Macros[1].Id);
        Assert.Equal(new[] { "toggle.focus", "a" }, c.Macros[0].Steps.Select(s => s.Command));
        Assert.Equal(new[] { MacroService.MaxDelayMs, 0 }, c.Macros[0].Steps.Select(s => s.DelayMs));
    }

    [Fact]
    public void Config_RoundTrip_KeepsMacros()
    {
        var c = new AppConfig { Macros = new() { Make(("toggle.focus", 1500)) } };
        var json = System.Text.Json.JsonSerializer.Serialize(c, ConfigService.Json);
        Assert.Contains("\"macros\"", json);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(json, ConfigService.Json)!;
        Assert.Equal(1500, back.Macros[0].Steps[0].DelayMs);
    }

    [Fact]
    public void Registry_RemoveWhere()
    {
        var r = new CommandRegistry<Command>();
        var log = new List<string>();
        r.Register(Cmd("macro.a", log));
        r.Register(Cmd("macro.b", log));
        r.Register(Cmd("app.x", log));
        Assert.Equal(2, r.RemoveWhere(c => c.Id.StartsWith("macro.")));
        Assert.Equal(new[] { "app.x" }, r.All.Select(c => c.Id));
    }

    [Theory]
    [InlineData("", true, 0)]
    [InlineData("1.5", true, 1500)]
    [InlineData("2,5", true, 2500)]
    [InlineData("10", true, 10_000)]
    [InlineData("11", false, 0)]
    [InlineData("-1", false, 0)]
    [InlineData("soon", false, 0)]
    public void StepDelay_Parses(string text, bool ok, int ms)
    {
        var s = new MacroStepRow { Command = "a", Delay = text };
        Assert.Equal(ok, s.TryDelayMs(out int got));
        Assert.Equal(ms, got);
    }
}
