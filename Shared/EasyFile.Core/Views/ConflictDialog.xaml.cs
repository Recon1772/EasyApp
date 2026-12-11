using System.Windows;
using System.Windows.Input;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Services;

namespace EasyFile.Views;

/// <summary>Replace / Skip / Keep both / Compare / Apply to all. Skip is the default (safe) choice.</summary>
public partial class ConflictDialog : Window
{
    private readonly ConflictInfo _info;
    public ConflictResolution Resolution { get; private set; } = new(ConflictChoice.Skip);

    public ConflictDialog(ConflictInfo info)
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        _info = info;
        NameText.Text = Path.GetFileName(info.Target);
        FolderText.Text = "in " + Path.GetDirectoryName(info.Target);
        SrcSize.Text = info.SourceIsDirectory ? "Folder" : info.SourceSize >= 0 ? Format.Size(info.SourceSize) : "Size unknown";
        DstSize.Text = info.TargetIsDirectory ? "Folder" : Format.Size(info.TargetSize);
        SrcDate.Text = info.SourceModified == DateTime.MinValue ? "" : "Modified " + Format.Date(info.SourceModified);
        DstDate.Text = "Modified " + Format.Date(info.TargetModified);
        if (info.SourceModified > info.TargetModified.AddSeconds(2)) SrcNewer.Visibility = Visibility.Visible;
        else if (info.TargetModified > info.SourceModified.AddSeconds(2)) DstNewer.Visibility = Visibility.Visible;
        CompareBtn.IsEnabled = !info.SourceIsDirectory && !info.TargetIsDirectory && File.Exists(info.Source) && File.Exists(info.Target);
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
        Loaded += (_, _) => SkipBtn.Focus();
    }

    private void Done(ConflictChoice c)
    {
        Resolution = new ConflictResolution(c, ApplyAll.IsChecked == true);
        DialogResult = true;
    }

    private void Replace_Click(object sender, RoutedEventArgs e) => Done(ConflictChoice.Replace);
    private void Skip_Click(object sender, RoutedEventArgs e) => Done(ConflictChoice.Skip);
    private void KeepBoth_Click(object sender, RoutedEventArgs e) => Done(ConflictChoice.KeepBoth);
    private void Cancel_Click(object sender, RoutedEventArgs e) => Done(ConflictChoice.Cancel);

    private void Compare_Click(object sender, RoutedEventArgs e)
    {
        var w = new CompareFilesWindow(_info.Source, _info.Target) { Owner = this };
        w.ShowDialog();
    }
}

/// <summary>Bridges the worker thread to the conflict dialog on the UI thread.</summary>
public sealed class UiConflictResolver : IConflictResolver
{
    public static readonly UiConflictResolver Instance = new();

    public ConflictResolution Resolve(ConflictInfo info, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return new ConflictResolution(ConflictChoice.Cancel);
        return Application.Current.Dispatcher.Invoke(() =>
        {
            var d = new ConflictDialog(info);
            var owner = FilesHost.MainWin;
            if (owner != null && owner.IsVisible) d.Owner = owner; else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return d.ShowDialog() == true ? d.Resolution : new ConflictResolution(ConflictChoice.Skip);
        });
    }
}

/// <summary>Bridges a remote job's one-off questions to dialogs on the UI thread.</summary>
public sealed class UiRemoteQuestions : EasyFile.Core.Remote.IRemoteQuestions
{
    public static readonly UiRemoteQuestions Instance = new();

    public ConflictChoice CaseClash(IReadOnlyList<string> remotePaths, CancellationToken ct) =>
        Ask(ct, "SAME NAME, DIFFERENT CASE",
            "Some names on the server differ only in letter case (like Readme.txt and README.txt). Windows treats them as one name, " +
            "so they would overwrite each other here.",
            ["Keep both", "Skip the extra ones", "Cancel"], -1, remotePaths) switch
        {
            0 => ConflictChoice.KeepBoth,
            1 => ConflictChoice.Skip,
            _ => ConflictChoice.Cancel,
        };

    public ConflictChoice UnsureLinks(IReadOnlyList<string> remotePaths, CancellationToken ct) =>
        Ask(ct, "FOLDER LINKS?",
            $"The server can't say whether {(remotePaths.Count == 1 ? "this folder is a link" : $"these {remotePaths.Count} folders are links")} " +
            "to another folder. If one is, deleting its contents empties the folder it points to.\n\n" +
            "\"Keep contents\" removes only links and empty folders among them and leaves everything inside.",
            ["Delete everything", "Keep contents", "Cancel"], 0, remotePaths) switch
        {
            0 => ConflictChoice.Replace,
            1 => ConflictChoice.Skip,
            _ => ConflictChoice.Cancel,
        };

    private static int Ask(CancellationToken ct, string title, string message, string[] buttons, int destructive, IReadOnlyList<string> paths)
    {
        if (ct.IsCancellationRequested) return -1;
        string detail = string.Join("\n", paths.Take(12)) + (paths.Count > 12 ? $"\n… and {paths.Count - 12} more" : "");
        return Application.Current.Dispatcher.Invoke(() => Dialogs.Choose(Dialogs.Owner, title, message, buttons, destructive, detail));
    }
}
