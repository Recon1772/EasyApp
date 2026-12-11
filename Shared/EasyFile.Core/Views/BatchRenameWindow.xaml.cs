using System.Windows;
using System.Windows.Threading;
using EasyFile.Core.Rename;
using EasyFile.Services;
using EasyFile.ViewModels;

namespace EasyFile.Views;

/// <summary>Find/replace, regex, numbering, case, dates and extension, with a live preview. Nothing touches the disk until Rename.</summary>
public partial class BatchRenameWindow : Window
{
    private readonly List<RenameInput> _inputs;
    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _timer;
    private IReadOnlyList<RenamePreview> _previews = Array.Empty<RenamePreview>();

    public BatchRenameWindow(IReadOnlyList<string> paths, MainViewModel vm)
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        ThemeService.ApplyTitleBar(this);
        _vm = vm;
        _inputs = paths.Select(RenameInput.FromPath).ToList();
        CountText.Text = $"{_inputs.Count} items";
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += (_, _) => { _timer.Stop(); Update(); };
        Loaded += (_, _) => { Update(); Find.Focus(); };
    }

    public static void Show(Window? owner, IReadOnlyList<string> paths, MainViewModel vm)
    {
        var w = new BatchRenameWindow(paths, vm);
        if (owner != null) w.Owner = owner;
        w.ShowDialog();
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _timer.Stop();
        _timer.Start();
    }

    private RenameOptions Options() => new()
    {
        Template = NameTemplate.Text,
        Find = Find.Text,
        Replace = Replace.Text,
        UseRegex = Regex.IsChecked == true,
        MatchCase = MatchCase.IsChecked == true,
        IncludeExtension = IncludeExt.IsChecked == true,
        Case = CaseLower.IsChecked == true ? CaseMode.Lower : CaseUpper.IsChecked == true ? CaseMode.Upper
             : CaseTitle.IsChecked == true ? CaseMode.Title : CaseSentence.IsChecked == true ? CaseMode.Sentence : CaseMode.None,
        NewExtension = ChangeExt.IsChecked == true ? NewExt.Text : null,
        NumberStart = int.TryParse(NumStart.Text, out var s) ? s : 1,
        NumberStep = int.TryParse(NumStep.Text, out var st) && st != 0 ? st : 1,
    };

    private void Update()
    {
        _previews = BatchRename.Preview(_inputs, Options());
        // Rows with problems always stay visible so they can't be missed.
        Preview.ItemsSource = OnlyChanged.IsChecked == true ? _previews.Where(p => p.Changed || !p.Ok).ToList() : _previews;
        int changed = _previews.Count(p => p.Changed && p.Ok);
        int errors = _previews.Count(p => !p.Ok);
        Summary.Text = errors > 0 ? $"{errors} problem(s) must be fixed before renaming." : $"{changed} of {_previews.Count} will be renamed. Ctrl+Z undoes it afterwards.";
        ApplyBtn.IsEnabled = errors == 0 && changed > 0;
        UndoBtn.IsEnabled = _vm.Undo.Next is Core.Undo.RenameUndo;
        UndoBtn.ToolTip = _vm.Undo.Next is Core.Undo.RenameUndo ? "Undo " + _vm.Undo.NextDescription : "The last file operation was not a rename.";
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        // The undo reverses names on disk, so this window's list would be stale: close it.
        _vm.UndoLastRename();
        DialogResult = false;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        Update();
        if (!ApplyBtn.IsEnabled) return;
        if (_vm.ApplyRenames(_previews)) DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

