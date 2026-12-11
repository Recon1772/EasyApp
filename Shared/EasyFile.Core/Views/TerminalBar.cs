using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EasyWindowsTerminalControl;
using Microsoft.Terminal.Wpf;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

/// <summary>
/// Terminal pane: a real console (ConPTY) drawn by Windows Terminal's own control, running PowerShell, cmd or WSL.
/// Colours, full-screen programs and Ctrl+C work as in Windows Terminal. Nothing runs unless the user types it,
/// apart from the cd that "Follow folder" types, which is visible in the terminal.
/// </summary>
public sealed class TerminalBar : UserControl
{
    private readonly MainViewModel _vm;
    private readonly EasyTerminalControl _term;
    private readonly TextBlock _cwd;
    private readonly ComboBox _shellBox;
    private readonly CheckBox _follow;
    private string _kind = "powershell";
    private bool _loadingShells;
    private TabViewModel? _tab;

    // Shell integration: PowerShell and cmd are started with a prompt that sends OSC 133;A (prompt shown) and
    // OSC 9;9 (current folder), so the pane knows when the shell is waiting at an empty prompt.
    private bool _atPrompt, _typedSincePrompt;
    private string? _shellFolder, _pendingCd;
    private readonly StringBuilder _tail = new();

    public TerminalBar(MainViewModel vm)
    {
        FilesHost.UseTheme(this);
        _vm = vm;
        var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(12, 8, 12, 8) };
        card.SetResourceReference(Border.BackgroundProperty, "SolidBgBrush");
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(230) });

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var restart = new Button { Content = "Restart", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(6, 0, 0, 0),
            ToolTip = "End the shell and start a new one in the current folder" };
        restart.Click += (_, _) => StartShell();
        var stop = new Button { Content = "Ctrl+C", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(6, 0, 0, 0),
            ToolTip = "Send Ctrl+C to the running program (same as pressing Ctrl+C in the terminal)" };
        stop.Click += (_, _) => { Write("\x03"); FocusInput(); };
        var clear = new Button { Content = "Clear", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(6, 0, 0, 0) };
        clear.Click += (_, _) => Clear();
        _follow = new CheckBox { Content = "Follow folder", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0), IsChecked = ConfigService.Current.TerminalFollow,
            ToolTip = "When on, the shell changes to the folder you open in Files (Ctrl+Shift+F). It waits until the shell is at an empty prompt." };
        _follow.Click += (_, _) => SetFollow(_follow.IsChecked == true);
        _shellBox = new ComboBox { MinWidth = 150, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Shell for this pane" };
        _shellBox.SelectionChanged += (_, _) => ShellPicked();
        foreach (var el in new FrameworkElement[] { restart, stop, clear, _follow, _shellBox }) { DockPanel.SetDock(el, Dock.Right); top.Children.Add(el); }
        _cwd = new TextBlock { FontFamily = (FontFamily)FindResource("DotoFont"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        _cwd.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        top.Children.Add(_cwd);
        grid.Children.Add(top);

        _term = new EasyTerminalControl
        {
            FontFamilyWhenSettingTheme = new FontFamily("Cascadia Mono"),
            FontSizeWhenSettingTheme = 12,
            Theme = BuildTheme(),
        };
        Grid.SetRow(_term, 1);
        grid.Children.Add(_term);
        card.Child = grid;
        Content = card;

        LoadShells();
        _term.StartupCommandLine = CommandLine(Cwd);
        _term.WorkingDirectory = Cwd;
        _term.ConPTYTerm = NewPty();
        _shellFolder = Cwd;
        _startFolderPending = true;
        Loaded += (_, _) => Rewire();
        ThemeService.ThemeChanged += () => _term.Theme = BuildTheme();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.Active)) Rewire(); };
        vm.Left.PropertyChanged += Pane_PropertyChanged;
        vm.Right.PropertyChanged += Pane_PropertyChanged;
    }

    private string Cwd => _vm.Active.Folder ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public void FocusInput() => Dispatcher.BeginInvoke(() => _term.Focus(), System.Windows.Threading.DispatcherPriority.Input);

    // ---- theme --------------------------------------------------------------------------------

    private static uint Rgb(string key) => ThemeService.Brush(key) is SolidColorBrush b ? EasyTerminalControl.ColorToVal(b.Color) : 0;

    /// <summary>Background, text and selection from the app theme; the 16 ANSI colours tuned for light or dark.</summary>
    private static TerminalTheme BuildTheme()
    {
        static uint C(uint rgb) => ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF); // 0xRRGGBB -> COLORREF
        uint[] dark = { 0x0C0C0C, 0xE5484D, 0x3FB950, 0xD9A400, 0x4C8DFF, 0xB474E8, 0x2EB8C4, 0xCCCCCC,
                        0x767676, 0xFF6B70, 0x6ADB7C, 0xF2CC3C, 0x7AAEFF, 0xD29BF5, 0x5ED6E0, 0xF2F2F2 };
        uint[] light = { 0x0C0C0C, 0xC21F26, 0x1A7F37, 0x9A6700, 0x0B57D0, 0x8250DF, 0x0A7F8C, 0x6E6E6E,
                         0x5A5A5A, 0xE5484D, 0x2DA44E, 0xB08800, 0x2F6FE4, 0xA475F9, 0x1B95A3, 0x1A1A1A };
        return new TerminalTheme
        {
            DefaultBackground = Rgb("SolidBgBrush"),
            DefaultForeground = Rgb("FgBrush"),
            DefaultSelectionBackground = Rgb("SelectBrush"),
            CursorStyle = CursorStyle.BlinkingBar,
            ColorTable = (ThemeService.IsLight ? light : dark).Select(C).ToArray(),
        };
    }

    // ---- shells -------------------------------------------------------------------------------

    private void LoadShells()
    {
        _loadingShells = true;
        _shellBox.Items.Clear();
        var shells = ShellService.AvailableShells();
        foreach (var (value, text) in shells) _shellBox.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        _kind = shells.Any(s => s.Value == ConfigService.Current.TerminalShell) ? ConfigService.Current.TerminalShell : "powershell";
        _shellBox.SelectedItem = _shellBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _kind);
        _follow.IsEnabled = _kind != "wsl";
        _follow.ToolTip = _kind == "wsl" ? "Not available for WSL: the pane can't tell when a Linux shell is at its prompt." : _follow.ToolTip;
        _loadingShells = false;
    }

    private void ShellPicked()
    {
        if (_loadingShells || _shellBox.SelectedItem is not ComboBoxItem { Tag: string v } || v == _kind) return;
        ConfigService.Current.TerminalShell = v;
        ConfigService.Save();
        LoadShells();
        StartShell();
    }

    /// <summary>The command line for the chosen shell, with a prompt that reports "at prompt" and the folder.</summary>
    private string CommandLine(string folder)
    {
        switch (_kind)
        {
            case "cmd":
                // $e]9;9;<path>$e\ = folder, $e]133;A$e\ = prompt start; then the usual "C:\path>".
                return $"\"{ShellService.ExeFor("cmd")}\" /K prompt $e]9;9;$P$e\\$e]133;A$e\\$P$G";
            case "wsl":
                return $"\"{ShellService.ExeFor("wsl")}\" --cd \"{folder}\"";
            default:
                // Wraps the user's own prompt (profile included) so it also sends the two sequences.
                const string script =
                    "$global:__nfPrompt = $function:prompt; " +
                    "function global:prompt { $e = [char]27; $p = $executionContext.SessionState.Path.CurrentLocation.ProviderPath; " +
                    "\"$e]9;9;$p$e\\$e]133;A$e\\\" + (& $global:__nfPrompt) }";
                string exe = ShellService.ExeFor(_kind == "pwsh" ? "pwsh" : "powershell");
                return $"\"{exe}\" -NoLogo -NoExit -EncodedCommand {Convert.ToBase64String(Encoding.Unicode.GetBytes(script))}";
        }
    }

    private void StartShell()
    {
        string folder = Cwd;
        _term.StartupCommandLine = CommandLine(folder);
        _term.WorkingDirectory = folder;
        _atPrompt = _typedSincePrompt = false;
        _pendingCd = null;
        _shellFolder = folder;
        _tail.Clear();
        _term.RestartTerm(NewPty());
        UpdateCwd();
        Log.Info($"Terminal pane started {_kind} in {folder}");
    }

    /// <summary>A console whose output is watched for the prompt marks, and whose input shows when the user types.</summary>
    private TermPTY NewPty()
    {
        var pty = new TermPTY();
        pty.InterceptOutputToUITerminal = OnOutput;
        pty.InterceptInputToTermApp = OnInput;
        return pty;
    }

    /// <summary>The pane is often built before the active tab has loaded its folder; the first prompt moves there.</summary>
    private bool _startFolderPending;

    private void OnOutput(ref Span<char> str)
    {
        // Runs on the read thread. Keep a short tail so a sequence split across reads is still found.
        _tail.Append(str);
        string text = _tail.ToString();
        int done = Scan(text);
        _tail.Clear();
        if (text.Length - done > 0) _tail.Append(text.AsSpan(Math.Max(done, text.Length - 512)));
    }

    /// <summary>Finds complete OSC 9;9 / 133;A sequences; returns how much of the text was fully handled.</summary>
    private int Scan(string text)
    {
        int handled = 0, i = 0;
        while ((i = text.IndexOf("\x1b]", i, StringComparison.Ordinal)) >= 0)
        {
            int bel = text.IndexOf('\a', i), st = text.IndexOf("\x1b\\", i + 2, StringComparison.Ordinal);
            int end = bel < 0 ? st : st < 0 ? bel : Math.Min(bel, st);
            if (end < 0) return i; // incomplete: keep it for the next read
            string body = text[(i + 2)..end];
            if (body.StartsWith("9;9;")) { string p = body[4..].Trim('"'); Dispatcher.BeginInvoke(() => { _shellFolder = p; UpdateCwd(); }); }
            else if (body == "133;A") Dispatcher.BeginInvoke(OnPrompt);
            i = handled = end + (end == bel ? 1 : 2);
        }
        return text.Length;
    }

    /// <summary>A key in win32-input-mode: ESC [ Vk ; Sc ; Uc ; Kd ; Cs ; Rc _ (Uc = character, Kd = 1 when pressed).</summary>
    private static readonly System.Text.RegularExpressions.Regex Win32Key = new(@"\x1b\[(\d*);(\d*);(\d*);(\d*);(\d*);(\d*)_");

    private void OnInput(ref Span<char> str)
    {
        string s = str.ToString();
        string sent = Dispatcher.CheckAccess() ? ClipboardKeys(s) : Dispatcher.Invoke(() => ClipboardKeys(s));
        if (!ReferenceEquals(sent, s)) str = sent.ToCharArray();
        var (enter, typed) = ClassifyInput(sent);
        if (!enter && !typed) return;
        Dispatcher.BeginInvoke(() =>
        {
            // Enter runs the line: busy until the next prompt. Other keys mean the user is typing at the prompt.
            if (enter) { _atPrompt = false; _typedSincePrompt = false; }
            else if (_atPrompt) _typedSincePrompt = true;
        });
    }

    // ---- copy and paste (the terminal control leaves these to its host, like Windows Terminal) ----

    private TerminalControl? _ui;
    private TerminalControl? UiTerm => _ui ??= FindChild<TerminalControl>(_term);

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var c = VisualTreeHelper.GetChild(parent, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }

    private bool _swallowUp;
    /// <summary>The control clears the selection when C is pressed, so it is read when Ctrl goes down.</summary>
    private string _selectionAtCtrl = "";

    /// <summary>
    /// Ctrl+V, Ctrl+Shift+V and Shift+Insert paste; Ctrl+Shift+C copies, and Ctrl+C copies when text is selected
    /// (otherwise it goes to the program as usual). Returns the input to send, or the same string if unchanged.
    /// </summary>
    private string ClipboardKeys(string s)
    {
        if (!Win32Key.IsMatch(s) && !s.Contains('\x16')) return s;
        bool changed = false;
        string result = Win32Key.Replace(s, m =>
        {
            int vk = Num(m, 1), uc = Num(m, 3), cs = Num(m, 5);
            bool down = m.Groups[4].Value == "1", ctrl = (cs & 0x0C) != 0, shift = (cs & 0x10) != 0;
            bool paste = uc == 22 || (ctrl && shift && vk == 0x56) || (shift && !ctrl && vk == 0x2D);
            if (vk == 0x11) { _selectionAtCtrl = down ? SelectedText() : ""; return m.Value; }
            bool copy = (ctrl && shift && vk == 0x43) || (uc == 3 && !shift && _selectionAtCtrl.Length > 0);
            if (!down && _swallowUp && (vk == 0x56 || vk == 0x43 || vk == 0x2D)) { _swallowUp = false; changed = true; return ""; }
            if (!down) return m.Value;
            if (paste) { changed = true; _swallowUp = true; return Paste(); }
            if (copy) { changed = true; _swallowUp = true; CopySelection(); return ""; }
            return m.Value;
        });
        if (result.Contains('\x16')) { result = result.Replace("\x16", Paste()); changed = true; }
        return changed ? result : s;
    }

    private static int Num(System.Text.RegularExpressions.Match m, int g) => int.TryParse(m.Groups[g].Value, out var n) ? n : 0;

    private string SelectedText()
    {
        try { return UiTerm?.GetSelectedText() ?? ""; } catch { return ""; }
    }

    private void CopySelection()
    {
        string text = _selectionAtCtrl.Length > 0 ? _selectionAtCtrl : SelectedText();
        _selectionAtCtrl = "";
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); } catch (Exception ex) { Log.Warn("Terminal copy failed: " + ex.Message); }
    }

    /// <summary>
    /// Text to send for a paste. One line is sent as is (without a trailing line break, so it doesn't run by itself).
    /// Several lines would each run as a command, so that asks first, like Windows Terminal.
    /// </summary>
    private string Paste()
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText() : ""; } catch { return ""; }
        text = text.Replace("\r\n", "\r").Replace('\n', '\r').TrimEnd('\r');
        int lines = text.Count(c => c == '\r') + 1;
        if (lines == 1) return text;
        Dispatcher.BeginInvoke(() =>
        {
            if (Dialogs.Confirm(Window.GetWindow(this), "PASTE SEVERAL LINES",
                    $"The clipboard has {lines} lines. Pasting them runs each line as a command in the shell.", "Paste and run",
                    detail: text.Length > 600 ? text[..600] + "…" : text.Replace('\r', '\n')))
                Write(text + "\r");
            FocusInput();
        });
        return "";
    }

    /// <summary>Splits terminal input into "Enter pressed" and "something typed"; focus in/out reports are neither.</summary>
    internal static (bool Enter, bool Typed) ClassifyInput(string s)
    {
        bool enter = false, typed = false;
        foreach (System.Text.RegularExpressions.Match m in Win32Key.Matches(s))
        {
            if (m.Groups[4].Value != "1") continue; // key up
            int uc = int.TryParse(m.Groups[3].Value, out var u) ? u : 0;
            if (uc == 13) enter = true;
            else if (uc != 0) typed = true; // letters, backspace, Ctrl+letters; bare Shift/Ctrl have no character
        }
        string rest = Win32Key.Replace(s, "").Replace("\x1b[I", "").Replace("\x1b[O", "");
        if (rest.Contains('\r')) enter = true;
        else if (rest.Length > 0) typed = true; // plain text (paste) or other key sequences
        return (enter, typed);
    }

    private void OnPrompt()
    {
        _atPrompt = true;
        _typedSincePrompt = false;
        if (_startFolderPending)
        {
            _startFolderPending = false;
            if (_vm.Active.Folder is { } start && !Core.IO.PathParser.PathEquals(start, _shellFolder ?? "")) { TryCd(start); return; }
        }
        if (_pendingCd is { } d) { _pendingCd = null; TryCd(d); }
    }

    // ---- following the active folder --------------------------------------------------------

    private void Pane_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaneViewModel.Active) && sender == _vm.Active) Rewire();
    }

    private void Rewire()
    {
        if (_tab != null) _tab.PropertyChanged -= Tab_PropertyChanged;
        _tab = _vm.Active.Active;
        if (_tab != null) _tab.PropertyChanged += Tab_PropertyChanged;
        FolderChanged();
    }

    private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabViewModel.Path)) FolderChanged();
    }

    private void FolderChanged()
    {
        UpdateCwd();
        if (!IsLoaded || !ConfigService.Current.TerminalFollow || _kind == "wsl") return;
        if (_vm.Active.Folder is { } folder) TryCd(folder);
    }

    /// <summary>Types a cd into the shell only when it is at a prompt with nothing typed; otherwise waits for the next prompt.</summary>
    private void TryCd(string folder)
    {
        if (Core.IO.PathParser.PathEquals(folder, _shellFolder ?? "")) return;
        if (!_atPrompt || _typedSincePrompt) { _pendingCd = folder; return; }
        string cmd = _kind == "cmd" ? $"cd /d \"{folder}\"" : $"Set-Location -LiteralPath '{EasyApp.Common.PowerShellText.EscapeSingleQuoted(folder)}'";
        _atPrompt = false;
        Write(cmd + "\r");
    }

    public void ToggleFollow()
    {
        SetFollow(!ConfigService.Current.TerminalFollow);
        _vm.Toast(ConfigService.Current.TerminalFollow ? "Terminal follows the folder you open." : "Terminal stays in its own folder.");
    }

    private void SetFollow(bool on)
    {
        ConfigService.Current.TerminalFollow = on;
        ConfigService.Save();
        _follow.IsChecked = on;
        if (on) FolderChanged(); else _pendingCd = null;
    }

    private void UpdateCwd()
    {
        string shown = _shellFolder ?? Cwd;
        _cwd.Text = (Path.GetFileName(shown.TrimEnd('\\')) is { Length: > 0 } n ? n : shown).ToUpperInvariant();
        _cwd.ToolTip = "Shell folder: " + shown;
    }

    // ---- actions ------------------------------------------------------------------------------

    private void Write(string s)
    {
        try { _term.ConPTYTerm?.WriteToTerm(s.AsSpan()); }
        catch (Exception ex) { Log.Warn("Terminal write failed: " + ex.Message); }
    }

    private void Clear()
    {
        if (_kind == "wsl" || !_atPrompt || _typedSincePrompt) { _term.ConPTYTerm?.ClearUITerminal(true); FocusInput(); return; }
        // At an empty prompt: let the shell clear, so its prompt is redrawn.
        _atPrompt = false;
        Write("cls\r");
        FocusInput();
    }

    /// <summary>After Settings is saved: pick up the shell and follow switches.</summary>
    public void SettingsChanged()
    {
        _follow.IsChecked = ConfigService.Current.TerminalFollow;
        if (ConfigService.Current.TerminalShell == _kind) { FolderChanged(); return; }
        LoadShells();
        StartShell();
    }

    /// <summary>Ends the shell when the window closes.</summary>
    public void Shutdown()
    {
        _vm.Left.PropertyChanged -= Pane_PropertyChanged;
        _vm.Right.PropertyChanged -= Pane_PropertyChanged;
        if (_tab != null) _tab.PropertyChanged -= Tab_PropertyChanged;
        try { _term.ConPTYTerm?.StopExternalTermOnly(); } catch { }
    }
}
