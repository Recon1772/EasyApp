using EasyStart.Services;

namespace EasyStart.Views;

/// <summary>Macros: one palette command per macro (rebuilt when Settings are saved or imported).</summary>
public partial class MainWindow
{
    private void RegisterMacroCommands()
    {
        CommandService.RemoveWhere(c => c.Id.StartsWith(MacroService.CommandPrefix, StringComparison.Ordinal));
        Reg("macros.edit", "Edit macros", "Macros", "", () => App.Current.OpenSettings("macros"), keywords: "chain sequence automate steps new");
        foreach (var m in ConfigService.Current.Macros)
        {
            var macro = m;
            string steps = string.Join(", ", m.Steps.Select(s => CommandService.Get(s.Command)?.Title ?? s.Command));
            Reg(MacroService.CommandId(m), "Macro: " + m.Name, "Macros", "", () => RunMacro(macro), keywords: "macro chain " + steps);
        }
    }

    private async void RunMacro(Macro m)
    {
        try { await MacroService.RunAsync(m, CommandService.Get, c => CommandService.Run(c.Id), ms => Task.Delay(ms)); }
        catch (Exception ex) { Log.Error($"Macro '{m.Name}' failed", ex); }
    }
}
