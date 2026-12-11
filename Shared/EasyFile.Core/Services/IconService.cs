using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EasyFile.Core.IO;
using EasyFile.Interop;
using EasyFile.ViewModels;

namespace EasyFile.Services;

/// <summary>
/// Monochrome Segoe Fluent glyph per category (the default), or the real Windows icons, loaded
/// on a background STA thread and cached by extension so a 100,000-file folder costs a few calls.
/// </summary>
public static class IconService
{
    public static bool UseRealIcons => ConfigService.Current.IconStyle == "real";

    public static string GlyphFor(FileCategory c) => c switch
    {
        FileCategory.Folder => "",
        FileCategory.Image => "",
        FileCategory.Video => "",
        FileCategory.Audio => "",
        FileCategory.Document => "",
        FileCategory.Code => "",
        FileCategory.Archive => "",
        FileCategory.Executable => "",
        FileCategory.Drive => "",
        _ => "",
    };

    // One icon per extension (few entries); icons embedded in each file (.exe, .lnk…) kept apart and capped,
    // so a folder of 10,000 shortcuts can't fill memory with icons nobody looks at again.
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ImageSource?> PerFileCache = new(StringComparer.OrdinalIgnoreCase);
    private const int PerFileCacheMax = 500;
    // Newest request first: the rows on screen now load before rows that have already scrolled past.
    private static readonly StaWorker Worker = new("IconWorker", newestFirst: true);
    private static int _generation;

    // Extensions whose icon is embedded in each file.
    private static readonly HashSet<string> PerFile = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".ico", ".lnk", ".url", ".msi", ".cur", ".ani", ".appref-ms", ".scr" };

    /// <summary>
    /// A tab moved to another place: icons still queued for earlier rows are not loaded. A row that is still on
    /// screen (the other pane) asks again when it is told its icon was dropped.
    /// </summary>
    public static void CancelPending() => Interlocked.Increment(ref _generation);

    public static void Request(FileItem item)
    {
        string ext = Path.GetExtension(item.Name);
        bool perFile = item.Source == ItemSource.Drive || (!item.IsDirectory && PerFile.Contains(ext) && item.Source == ItemSource.FileSystem);
        string key = item.Source == ItemSource.Drive ? "drive:" + item.FullPath : item.IsDirectory ? "<dir>" : perFile ? item.FullPath : (ext.Length == 0 ? "<noext>" : ext);
        var cache = perFile ? PerFileCache : Cache;
        if (cache.TryGetValue(key, out var cached)) { item.Icon = cached; return; }

        int generation = Volatile.Read(ref _generation);
        Worker.Post(() =>
        {
            if (!cache.TryGetValue(key, out var img))
            {
                if (generation != Volatile.Read(ref _generation))
                {
                    Application.Current?.Dispatcher.BeginInvoke(item.IconDropped);
                    return;
                }
                img = Load(item, perFile);
                if (cache.Count >= (perFile ? PerFileCacheMax : 5000)) cache.Clear();
                cache[key] = img;
            }
            Application.Current?.Dispatcher.BeginInvoke(() => item.Icon = img);
        });
    }

    private static ImageSource? Load(FileItem item, bool perFile)
    {
        var info = new NativeMethods.SHFILEINFO();
        uint flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
        string path = item.FullPath;
        uint attrs = 0;
        if (!perFile)
        {
            flags |= NativeMethods.SHGFI_USEFILEATTRIBUTES;
            attrs = item.IsDirectory ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY : NativeMethods.FILE_ATTRIBUTE_NORMAL;
            path = item.IsDirectory ? "folder" : "file" + Path.GetExtension(item.Name);
        }
        try
        {
            NativeMethods.SHGetFileInfo(path, attrs, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(info), flags);
            if (info.hIcon == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally { NativeMethods.DestroyIcon(info.hIcon); }
        }
        catch (Exception ex)
        {
            Log.Warn($"Icon load failed for {item.Name}: {ex.Message}");
            return null;
        }
    }

    public static void ClearCache() { Cache.Clear(); PerFileCache.Clear(); }
}

/// <summary>One background thread in a single-threaded COM apartment for shell calls.</summary>
public sealed class StaWorker
{
    private readonly BlockingCollection<Action> _queue;

    public StaWorker(string name, bool newestFirst = false)
    {
        _queue = newestFirst ? new BlockingCollection<Action>(new ConcurrentStack<Action>()) : new BlockingCollection<Action>();
        var t = new Thread(Loop) { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private void Loop()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            try { work(); }
            catch (Exception ex) { Log.Error($"{Thread.CurrentThread.Name} task failed", ex); }
        }
    }

    public void Post(Action work) => _queue.Add(work);

    public Task<T> Invoke<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    public static readonly StaWorker Shell = new("ShellWorker");
}
