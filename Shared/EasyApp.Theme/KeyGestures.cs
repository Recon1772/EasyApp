using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace EasyApp.Theme;

/// <summary>
/// Reads and writes shortcut text such as "Ctrl+Shift+P", "Del" or "Ctrl++". Shared by both apps so a
/// shortcut saved in config.json means the same everywhere.
/// </summary>
public static class KeyGestures
{
    private static readonly Dictionary<string, Key> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Del"] = Key.Delete, ["Esc"] = Key.Escape, ["Enter"] = Key.Return, ["Backspace"] = Key.Back, ["PgUp"] = Key.PageUp,
        ["PgDn"] = Key.Next, ["PageDown"] = Key.Next, ["`"] = Key.Oem3, [","] = Key.OemComma, ["."] = Key.OemPeriod,
        ["="] = Key.OemPlus, ["-"] = Key.OemMinus, ["Plus"] = Key.OemPlus, ["Minus"] = Key.OemMinus, ["Ins"] = Key.Insert,
        ["/"] = Key.OemQuestion, ["Apps"] = Key.Apps, ["Menu"] = Key.Apps,
        ["0"] = Key.D0, ["1"] = Key.D1, ["2"] = Key.D2, ["3"] = Key.D3, ["4"] = Key.D4, ["5"] = Key.D5, ["6"] = Key.D6, ["7"] = Key.D7, ["8"] = Key.D8, ["9"] = Key.D9,
    };

    private static readonly Dictionary<Key, string> Names = new()
    {
        [Key.Delete] = "Del", [Key.Escape] = "Esc", [Key.Return] = "Enter", [Key.Back] = "Backspace", [Key.Next] = "PgDn", [Key.PageUp] = "PgUp",
        [Key.Oem3] = "`", [Key.OemComma] = ",", [Key.OemPeriod] = ".", [Key.OemPlus] = "=", [Key.OemMinus] = "-", [Key.Insert] = "Ins", [Key.OemQuestion] = "/",
        [Key.D0] = "0", [Key.D1] = "1", [Key.D2] = "2", [Key.D3] = "3", [Key.D4] = "4", [Key.D5] = "5", [Key.D6] = "6", [Key.D7] = "7", [Key.D8] = "8", [Key.D9] = "9",
    };

    public static bool IsModifier(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    public static bool TryParse(string text, out Key key, out ModifierKeys mods)
    {
        key = Key.None;
        mods = ModifierKeys.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Split('+').Select(p => p.Trim()).ToList();
        // "Ctrl++" style: an empty last part means the plus key.
        if (text.EndsWith("++")) { parts.RemoveAll(p => p.Length == 0); parts.Add("Plus"); }
        foreach (var p in parts.Take(parts.Count - 1))
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= ModifierKeys.Control; break;
                case "shift": mods |= ModifierKeys.Shift; break;
                case "alt": mods |= ModifierKeys.Alt; break;
                case "win": mods |= ModifierKeys.Windows; break;
                default: return false;
            }
        }
        string last = parts[^1];
        if (Aliases.TryGetValue(last, out key)) return true;
        return Enum.TryParse(last, true, out key) && key != Key.None;
    }

    public static string Format(Key key, ModifierKeys mods)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Names.TryGetValue(key, out var n) ? n : key.ToString());
        return string.Join("+", parts);
    }

    public static string Normalize(string gesture) => TryParse(gesture, out var k, out var m) ? Format(k, m) : gesture.Trim();

    /// <summary>True when every "|"-separated part is a valid key combination (empty text is valid: no shortcut).</summary>
    public static bool IsValid(string text) =>
        text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(p => TryParse(p, out _, out _));

    /// <summary>Tidies user input: "ctrl+shift+k | f11" -> "Ctrl+Shift+K|F11".</summary>
    public static string NormalizeAll(string text) =>
        string.Join("|", text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Normalize));

    /// <summary>True when <paramref name="gesture"/> (any alternative) is this key press.</summary>
    public static bool Matches(string gesture, Key key, ModifierKeys mods)
    {
        string pressed = Format(key, mods);
        return gesture.Split('|').Any(g => string.Equals(Normalize(g), pressed, StringComparison.OrdinalIgnoreCase));
    }
}
