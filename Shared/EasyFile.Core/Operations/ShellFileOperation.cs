using System.Runtime.InteropServices;

namespace EasyFile.Core.Operations;

/// <summary>What happened to one queued item. <see cref="NewPath"/> is where it ended up (copy, move, rename).</summary>
public sealed record ShellItemResult(string Source, string? NewPath, int HResult)
{
    /// <summary>Any success code except "skipped" (a same-drive move reports COPYENGINE_S_DONT_PROCESS_CHILDREN).</summary>
    public bool Done => HResult >= 0 && HResult != ShellFileOperation.S_USER_IGNORED;
}

/// <summary>
/// Windows' own file operation engine (IFileOperation, what Explorer uses): its progress window, Retry/Skip for
/// files in use, the admin prompt, long paths and cloud placeholders. Queue items, then <see cref="Run"/> once on an
/// STA thread (the FileOps workers are STA). The progress sink keeps the in-app job's progress, pause and cancel
/// working, and records what really happened to each queued item, for undo.
/// </summary>
public sealed class ShellFileOperation
{
    /// <summary>Owner of Windows' progress and error windows (the main Files window).</summary>
    public static IntPtr OwnerWindow { get; set; }

    /// <summary>False in tests: no progress window and no error dialogs, errors only come back as results.</summary>
    public static bool ShowUi { get; set; } = true;

    private enum Kind { Copy, Move, Delete, Rename }
    private sealed record Op(Kind Kind, string Source, string? DestFolder, string? NewName);
    private readonly List<Op> _ops = new();

    /// <summary>Deletes go to the Recycle Bin (Del) instead of being permanent (Shift+Del).</summary>
    public bool Recycle { get; set; }

    public void Copy(string source, string destFolder, string? newName = null) => _ops.Add(new(Kind.Copy, source, destFolder, newName));
    public void Move(string source, string destFolder, string? newName = null) => _ops.Add(new(Kind.Move, source, destFolder, newName));
    public void Delete(string source) => _ops.Add(new(Kind.Delete, source, null, null));
    public void Rename(string source, string newName) => _ops.Add(new(Kind.Rename, source, null, newName));
    public int Count => _ops.Count;

    /// <summary>
    /// Runs every queued item in one shell operation. Returns one result per queued item, in queue order (an item
    /// the shell never reported gets <see cref="E_NOT_REPORTED"/>). Errors on any item, also files inside a copied
    /// folder, are added to <paramref name="job"/>. <paramref name="cancelled"/> is true when the user stopped it
    /// (in Files or in Windows' window); the caller records what was done, then throws.
    /// </summary>
    public IReadOnlyList<ShellItemResult> Run(FileJob job, Action<double>? progress, out bool cancelled)
    {
        cancelled = false;
        var results = new ShellItemResult[_ops.Count];
        if (_ops.Count == 0) return results;
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("The Windows file operation must run on an STA thread.");

        var sink = new Sink(job, progress);
        IFileOperation? op = null;
        try
        {
            op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_FileOperation, true)!)!;
            op.SetOperationFlags(Flags());
            if (OwnerWindow != IntPtr.Zero && ShowUi) op.SetOwnerWindow(OwnerWindow);
            uint cookie = op.Advise(sink);

            var folders = new Dictionary<string, IShellItem>(StringComparer.OrdinalIgnoreCase);
            int queued = 0;
            for (int i = 0; i < _ops.Count; i++)
            {
                var o = _ops[i];
                int hr = CreateItem(o.Source, out var item);
                IShellItem? dest = null;
                if (hr == 0 && o.DestFolder != null && !folders.TryGetValue(o.DestFolder, out dest))
                {
                    hr = CreateItem(o.DestFolder, out dest);
                    if (hr == 0) folders[o.DestFolder] = dest!;
                }
                if (hr != 0)
                {
                    results[i] = new ShellItemResult(o.Source, null, hr);
                    job.AddError(o.Source, ErrorText.FromHResult(hr, o.Source));
                    continue;
                }
                sink.Expect(o.Source, i);
                switch (o.Kind)
                {
                    case Kind.Copy: op.CopyItem(item!, dest!, o.NewName, null); break;
                    case Kind.Move: op.MoveItem(item!, dest!, o.NewName, null); break;
                    case Kind.Delete: op.DeleteItem(item!, null); break;
                    case Kind.Rename: op.RenameItem(item!, o.NewName!, null); break;
                }
                queued++;
            }

            if (queued > 0)
            {
                int hrRun = op.PerformOperations();
                op.GetAnyOperationsAborted(out bool aborted);
                if (hrRun < 0 && !aborted && !job.IsCancellationRequested && !sink.AnyReported && hrRun != HR_CANCELLED)
                    job.AddError("", ErrorText.FromHResult(hrRun, null));
                // Aborted = cancelled in the in-app task list or in Windows' progress window.
                cancelled = aborted || job.IsCancellationRequested || sink.CancelledByUser;
            }
            op.Unadvise(cookie);
        }
        finally
        {
            if (op != null) Marshal.FinalReleaseComObject(op);
        }

        for (int i = 0; i < _ops.Count; i++)
            results[i] ??= sink.ResultFor(i) ?? new ShellItemResult(_ops[i].Source, null, E_NOT_REPORTED);
        return results;
    }

    private uint Flags()
    {
        uint f = FOF_NOCONFIRMMKDIR;
        bool hasDelete = _ops.Any(o => o.Kind == Kind.Delete);
        // Files has already asked (its own confirmation, and its own Replace/Skip/Keep both before a copy).
        if (hasDelete) f |= FOF_NOCONFIRMATION;
        if (hasDelete && Recycle) f |= FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOF_WANTNUKEWARNING;
        if (!ShowUi) f |= FOF_SILENT | FOF_NOERRORUI;
        return f;
    }

    private static int CreateItem(string path, out IShellItem? item)
    {
        Guid iid = typeof(IShellItem).GUID;
        // The shell parses plain paths; "\\?\" prefixes are not shell paths.
        string p = path.StartsWith(@"\\?\UNC\") ? @"\\" + path[8..] : path.StartsWith(@"\\?\") ? path[4..] : path;
        return SHCreateItemFromParsingName(p, IntPtr.Zero, ref iid, out item);
    }

    internal static string? PathOf(IShellItem? item)
    {
        if (item == null) return null;
        try
        {
            item.GetDisplayName(SIGDN_FILESYSPATH, out IntPtr p);
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        catch (COMException) { return null; } // not a file system item (e.g. inside the Recycle Bin's namespace)
    }

    // ---- progress sink ---------------------------------------------------------------------

    [ComVisible(true)]
    private sealed class Sink : IFileOperationProgressSink
    {
        private readonly FileJob _job;
        private readonly Action<double>? _progress;
        private readonly Dictionary<string, int> _expected = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, ShellItemResult> _results = new();

        public Sink(FileJob job, Action<double>? progress) { _job = job; _progress = progress; }

        public bool AnyReported { get; private set; }
        public bool CancelledByUser { get; private set; }

        public void Expect(string source, int index) => _expected[Normalize(source)] = index;
        public ShellItemResult? ResultFor(int index) => _results.TryGetValue(index, out var r) ? r : null;

        private static string Normalize(string p) => p.StartsWith(@"\\?\") ? p[4..].TrimEnd('\\') : p.TrimEnd('\\');

        private int Post(IShellItem item, string? newPath, int hr)
        {
            try
            {
                AnyReported = true;
                string? src = PathOf(item);
                if (src == null) return 0;
                if (_expected.TryGetValue(Normalize(src), out int index)) _results[index] = new ShellItemResult(src, newPath, hr);
                if (hr is HR_CANCELLED or E_USER_CANCELLED or E_CANCELLED) CancelledByUser = true;
                else if (hr < 0) _job.AddError(src, ErrorText.FromHResult(hr, src));
                else if (hr == S_USER_IGNORED) _job.AddError(src, $"Skipped ({Path.GetFileName(src.TrimEnd('\\'))}).");
                return 0;
            }
            catch (Exception ex)
            {
                CoreLog.Error("File operation progress callback failed", ex);
                return 0;
            }
        }

        private int Pre(IShellItem? item)
        {
            if (_job.IsCancellationRequested) return HR_CANCELLED;
            try { if (item != null) _job.CurrentItem = PathOf(item) ?? _job.CurrentItem; }
            catch (Exception ex) { CoreLog.Error("File operation progress callback failed", ex); }
            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int hrResult) => 0;
        public int PreRenameItem(uint flags, IShellItem item, string? newName) => Pre(item);
        public int PostRenameItem(uint flags, IShellItem item, string? newName, int hr, IShellItem? created) => Post(item, PathOf(created), hr);
        public int PreMoveItem(uint flags, IShellItem item, IShellItem dest, string? newName) => Pre(item);
        public int PostMoveItem(uint flags, IShellItem item, IShellItem dest, string? newName, int hr, IShellItem? created) => Post(item, PathOf(created), hr);
        public int PreCopyItem(uint flags, IShellItem item, IShellItem dest, string? newName) => Pre(item);
        public int PostCopyItem(uint flags, IShellItem item, IShellItem dest, string? newName, int hr, IShellItem? created) => Post(item, PathOf(created), hr);
        public int PreDeleteItem(uint flags, IShellItem item) => Pre(item);
        public int PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem? created) => Post(item, null, hr);
        public int PreNewItem(uint flags, IShellItem dest, string? newName) => 0;
        public int PostNewItem(uint flags, IShellItem dest, string? newName, string? template, uint attributes, int hr, IShellItem? created) => 0;

        public int UpdateProgress(uint total, uint soFar)
        {
            try
            {
                if (total > 0) _progress?.Invoke(Math.Clamp((double)soFar / total, 0, 1));
                _job.Checkpoint(); // blocks here while the job is paused, so the shell's copy waits too
                return 0;
            }
            catch (OperationCanceledException) { return HR_CANCELLED; }
            catch (Exception ex)
            {
                CoreLog.Error("File operation progress callback failed", ex);
                return 0;
            }
        }

        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    // ---- interop ---------------------------------------------------------------------------

    internal const int S_USER_IGNORED = 0x00270005;
    internal const int E_USER_CANCELLED = unchecked((int)0x80270000), E_CANCELLED = unchecked((int)0x80270001);
    internal const int HR_CANCELLED = unchecked((int)0x800704C7); // HRESULT_FROM_WIN32(ERROR_CANCELLED)
    /// <summary>Our own marker: the shell never reported on this item (the operation stopped before it).</summary>
    public const int E_NOT_REPORTED = unchecked((int)0x8000FFFF);

    private const uint FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMMKDIR = 0x200,
        FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000, FOFX_RECYCLEONDELETE = 0x80000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItem? item);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        uint Advise(IFileOperationProgressSink sink);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IFileOperationProgressSink? sink);
        void RenameItems([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void MoveItem(IShellItem item, IShellItem destFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);
        void MoveItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destFolder);
        void CopyItem(IShellItem item, IShellItem destFolder, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);
        void CopyItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem destFolder);
        void DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
        void DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object items);
        void NewItem(IShellItem destFolder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, IFileOperationProgressSink? sink);
        [PreserveSig] int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hr, IShellItem? created);
        [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hr, IShellItem? created);
        [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int hr, IShellItem? created);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int hr, IShellItem? created);
        [PreserveSig] int PreNewItem(uint flags, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName);
        [PreserveSig] int PostNewItem(uint flags, IShellItem dest, [MarshalAs(UnmanagedType.LPWStr)] string? newName,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, uint attributes, int hr, IShellItem? created);
        [PreserveSig] int UpdateProgress(uint total, uint soFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }
}
