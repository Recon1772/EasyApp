using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace EasyApp.Theme;

/// <summary>
/// "Show in folder" goes to EasyFile. Watches for new File Explorer windows (class CabinetWClass). A window opened by
/// SHOpenFolderAndSelectItems or "explorer /select," already has its file selected the first time it can be read; a
/// window the user opens has nothing selected then, and is left alone for good (measured on Windows 11, 2026-12-06).
/// For a taken window the selected item goes to <c>open</c> and, only if that worked, that one Explorer window is closed.
/// Nothing in Windows is changed: while this isn't running (app closed, crashed or missing) Explorer works as always.
/// One process at a time owns it (named mutex), so EasyStart and a standalone EasyFile never both act; Win+E
/// hooks follow <see cref="IsOwner"/> too. Start it on a thread with a message loop (the UI thread).
/// </summary>
public sealed class ExplorerTakeover : IDisposable
{
    private const string DefaultMutexName = @"Local\EasyFile.ExplorerTakeover";
    private static readonly string AllowFile = Path.Combine(Path.GetTempPath(), "EasyFile.explorer-allow");

    private readonly Func<string, bool> _open;
    private readonly Action<string> _log;
    private readonly HashSet<IntPtr> _seen = new();
    private WinEventDelegate? _proc; // kept in a field so the GC never collects it
    private IntPtr _hook;
    private Mutex? _mutex;
    private DispatcherTimer? _retry;

    /// <param name="open">Opens a file (selected in its folder) or folder in EasyFile; called on a worker thread. False = leave Explorer open.</param>
    /// <param name="mutexName">Tests only: a lock of their own, so a running EasyStart doesn't matter.</param>
    public ExplorerTakeover(Func<string, bool> open, Action<string> log, string mutexName = DefaultMutexName)
    {
        _open = open;
        _log = log;
        _mutexName = mutexName;
    }

    private readonly string _mutexName;

    public bool IsOwner => _mutex != null;

    /// <summary>Raised on the UI thread when this process starts or stops owning the takeover.</summary>
    public event Action? OwnerChanged;

    /// <summary>On: own it now, or keep trying every 10 s while another process owns it. Off: stop and let go.</summary>
    public void Set(bool on)
    {
        if (on)
        {
            if (IsOwner || _retry != null) return;
            if (TryOwn()) return;
            _retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _retry.Tick += (_, _) => { if (TryOwn()) { _retry?.Stop(); _retry = null; } };
            _retry.Start();
            _log("Show in folder: another EasyStart / EasyFile handles it");
            return;
        }
        _retry?.Stop();
        _retry = null;
        if (!IsOwner) return;
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        _mutex!.ReleaseMutex();
        _mutex.Dispose();
        _mutex = null;
        _log("Show in folder: off");
        OwnerChanged?.Invoke();
    }

    private bool TryOwn()
    {
        var m = new Mutex(false, _mutexName);
        bool got;
        try { got = m.WaitOne(0); }
        catch (AbandonedMutexException) { got = true; } // the last owner crashed; the mutex is ours now
        if (!got) { m.Dispose(); return false; }
        _mutex = m;
        _proc ??= OnShow;
        _hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        _log(_hook == IntPtr.Zero ? "Show in folder: Windows refused the window hook (error " + Marshal.GetLastWin32Error() + ")" : "Show in folder: on");
        OwnerChanged?.Invoke();
        return true;
    }

    /// <summary>The next Explorer window with a selection (within 10 s) is the user's own choice: leave it in Explorer.</summary>
    public static void AllowNextWindow()
    {
        try { File.WriteAllText(AllowFile, ""); }
        catch (IOException) { } // at worst that one window opens in EasyFile instead
        catch (UnauthorizedAccessException) { }
    }

    private static bool Allowed()
    {
        try
        {
            if (!File.Exists(AllowFile)) return false;
            bool recent = DateTime.UtcNow - File.GetLastWriteTimeUtc(AllowFile) < TimeSpan.FromSeconds(10);
            File.Delete(AllowFile);
            return recent;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void OnShow(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;
        var sb = new StringBuilder(32);
        if (GetClassName(hwnd, sb, sb.Capacity) == 0 || sb.ToString() != "CabinetWClass") return;
        _seen.RemoveWhere(h => !IsWindow(h));
        if (!_seen.Add(hwnd)) return;
        // Explorer can be slow to answer: never ask it from the UI thread.
        var t = new Thread(() => Inspect(hwnd)) { IsBackground = true, Name = "Show in folder" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private void Inspect(IntPtr hwnd)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 5000 && IsWindow(hwnd))
        {
            if (Read(hwnd) is { } w)
            {
                if (w.Items.Count == 0) return; // opened by the user: Explorer keeps it
                if (!w.IsFileSystem || w.Tabs != 1 || w.Items.Any(i => i.Length == 0)) { _log("Show in folder: left in Explorer (not a plain folder): " + w.Folder); return; }
                if (Allowed()) { _log("Show in folder: left in Explorer (asked for by EasyFile): " + w.Folder); return; }
                string item = w.Items[0];
                string target = Directory.Exists(item) ? w.Folder : item; // a folder: show where it is, not inside it
                if (!_open(target)) { _log("Show in folder: EasyFile could not open it, left in Explorer: " + target); return; }
                try { w.Window.Quit(); }
                catch (COMException ex) { _log("Show in folder: could not close the Explorer window: " + ex.Message); }
                _log($"Show in folder: {target} opened in EasyFile after {sw.ElapsedMilliseconds} ms");
                return;
            }
            Thread.Sleep(80);
        }
    }

    private sealed record ExplorerWindow(dynamic Window, int Tabs, bool IsFileSystem, string Folder, List<string> Items);

    /// <summary>Explorer's view of the window, or null while it isn't ready yet.</summary>
    private static ExplorerWindow? Read(IntPtr hwnd)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellWindowsClsid)!)!;
            dynamic? match = null;
            int tabs = 0, count = shell.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic? w = shell.Item(i);
                if (w is null || (IntPtr)Convert.ToInt64(w!.HWND) != hwnd) continue;
                tabs++;
                match = w;
            }
            if (match == null) return null;
            dynamic? doc = match.Document;
            if (doc == null) return null;
            dynamic self = doc.Folder.Self;
            var items = new List<string>();
            dynamic selected = doc.SelectedItems();
            int n = selected.Count;
            for (int i = 0; i < n; i++)
            {
                dynamic it = selected.Item(i);
                items.Add((bool)it.IsFileSystem ? (string)it.Path : "");
            }
            return new ExplorerWindow(match, tabs, (bool)self.IsFileSystem, (string)self.Path, items);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null; // still loading (or just closed); asked again shortly
        }
    }

    public void Dispose() => Set(false);

    private static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private const uint EVENT_OBJECT_SHOW = 0x8002, WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
    private delegate void WinEventDelegate(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventDelegate fn, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hwnd);
}
