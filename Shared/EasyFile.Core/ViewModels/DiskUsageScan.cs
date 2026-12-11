using EasyFile.Core.IO;
using EasyFile.Core.Tools;

namespace EasyFile.ViewModels;

/// <summary>State of a disk-usage tab: the background scan, its progress and the folder being shown.</summary>
public sealed class DiskUsageScan : ObservableObject
{
    private CancellationTokenSource? _cts;
    private SizeNode? _current;
    private string _status = "";
    private bool _isScanning;

    public DiskUsageScan(string root) { Root = root; }

    public string Root { get; }
    /// <summary>The folder whose children the treemap shows; null until a scan finishes.</summary>
    public SizeNode? Current { get => _current; set => Set(ref _current, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsScanning { get => _isScanning; private set => Set(ref _isScanning, value); }

    /// <summary>Starts (or restarts) the scan. Junctions are not followed; unreadable folders count as 0.</summary>
    public async void Start()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        IsScanning = true;
        Status = "Scanning…";
        var progress = new Progress<(string Folder, long Bytes)>(p => { if (!cts.IsCancellationRequested) Status = $"Scanning… {Format.Size(p.Bytes)} · {p.Folder}"; });
        try
        {
            var node = await Task.Run(() => FolderSizeAnalyzer.Scan(Root, progress, cts.Token));
            if (cts != _cts) return;
            Current = node;
            Status = Describe(node);
        }
        catch (OperationCanceledException) { if (cts == _cts) Status = "Scan cancelled. Press Rescan (or F5) to start again."; }
        catch (Exception ex) { if (cts == _cts) Status = Core.ErrorText.Friendly(ex, Root); }
        finally { if (cts == _cts) IsScanning = false; }
    }

    public void Cancel() => _cts?.Cancel();

    public void Show(SizeNode node)
    {
        Current = node;
        Status = Describe(node);
    }

    /// <summary>Takes a folder that went to the Recycle Bin out of the tree.</summary>
    public void Removed(SizeNode node)
    {
        FolderSizeAnalyzer.Remove(node);
        if (Current != null) Show(Current);
    }

    public static string Describe(SizeNode n) => $"{n.Path}  ·  {Format.Size(n.Size)}  ·  {n.Files:N0} files";
}
