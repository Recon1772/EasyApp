using EasyApp.Common;

namespace EasyStart.Services;

/// <summary>A named list of palette actions run one after another. Saved in config as <c>macros</c>.</summary>
public sealed class Macro
{
    /// <summary>Stable id; the palette command is "macro." + Id (shortcuts refer to it), so never change it.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<MacroStep> Steps { get; set; } = new();
}

public sealed class MacroStep
{
    /// <summary>A registered command id. Never another macro.</summary>
    public string Command { get; set; } = "";
    /// <summary>Wait after this step before the next one, in milliseconds (0–10 s).</summary>
    public int DelayMs { get; set; }
}

/// <summary>Macros: config rules and the runner. Only registered commands run; there is no other code.</summary>
public static class MacroService
{
    public const string CommandPrefix = "macro.";
    public const int MaxDelayMs = 10_000;

    public static string CommandId(Macro m) => CommandPrefix + m.Id;

    /// <summary>Drops unnamed macros, repeated ids, empty steps and steps that run a macro; clamps delays.</summary>
    public static void Normalize(AppConfig c)
    {
        var ids = new HashSet<string>();
        c.Macros = (c.Macros ?? new()).Where(m => m != null && !string.IsNullOrWhiteSpace(m.Name)).ToList();
        foreach (var m in c.Macros)
        {
            m.Name = m.Name.Trim();
            if (string.IsNullOrWhiteSpace(m.Id) || !ids.Add(m.Id)) { m.Id = NewId(); ids.Add(m.Id); }
            m.Steps = (m.Steps ?? new())
                .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Command) && !s.Command.StartsWith(CommandPrefix, StringComparison.Ordinal))
                .ToList();
            foreach (var s in m.Steps) s.DelayMs = Math.Clamp(s.DelayMs, 0, MaxDelayMs);
        }
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..8];

    private static readonly HashSet<string> Running = new();

    /// <summary>
    /// Runs the steps in order (UI thread), waiting each step's delay before the next. A step whose
    /// command is missing or can't run right now is skipped. Starting a macro that is still running does
    /// nothing. Returns how many steps ran.
    /// </summary>
    public static async Task<int> RunAsync(Macro m, Func<string, Command?> get, Action<Command> run, Func<int, Task> delay)
    {
        if (!Running.Add(m.Id)) return 0;
        int ran = 0;
        try
        {
            var steps = m.Steps.ToList(); // edits while it runs don't change this run
            for (int i = 0; i < steps.Count; i++)
            {
                var s = steps[i];
                var c = s.Command.StartsWith(CommandPrefix, StringComparison.Ordinal) ? null : get(s.Command);
                if (c == null || !c.CanRun) Log.Info($"Macro '{m.Name}': step {i + 1} ({s.Command}) skipped, not available now");
                else { run(c); ran++; }
                if (i < steps.Count - 1 && s.DelayMs > 0) await delay(Math.Min(s.DelayMs, MaxDelayMs));
            }
        }
        finally { Running.Remove(m.Id); }
        return ran;
    }
}
