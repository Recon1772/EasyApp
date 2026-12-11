using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace EasyStart.IconStudio.Patching;

/// <summary>
/// One icon change at a time, across every process that uses the same Icon Studio data folder: the Icon Studio
/// window, EasyStart's startup check, a second EasyStart, the administrator helper and the uninstaller's
/// restore. A named mutex per data folder; nested use on the same thread (a batch calling PatchFolder) is fine.
/// </summary>
public sealed class PatcherLock : IDisposable
{
    public const string BusyMessage =
        "Icon Studio is already changing icons (in another window, EasyStart's startup check or the uninstaller). " +
        "Nothing was changed; try again when it has finished.";

    // The handle stays open for the life of the process, so the mutex keeps the security of the process that made
    // it first. Made by the normal (non-elevated) process, the elevated helper can open it too.
    private static readonly Dictionary<string, Mutex> Handles = new(StringComparer.OrdinalIgnoreCase);

    [ThreadStatic] private static Dictionary<string, int>? _depth;

    private readonly Mutex _mutex;
    private readonly string _name;

    /// <summary>True for the outermost hold on this thread; then the caller reloads backups.json from disk.</summary>
    public bool IsOutermost { get; }

    private PatcherLock(Mutex mutex, string name, bool outermost)
    {
        _mutex = mutex;
        _name = name;
        IsOutermost = outermost;
    }

    public static string NameFor(string dataDirectory)
    {
        string full = Path.GetFullPath(dataDirectory).TrimEnd('\\').ToLowerInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..16];
        return $@"Local\EasyStart.IconStudio.Patcher.{hash}";
    }

    /// <summary>Takes the lock, waiting up to <paramref name="wait"/>; null if another process or thread holds it.</summary>
    public static PatcherLock? TryEnter(string dataDirectory, TimeSpan wait)
    {
        string name = NameFor(dataDirectory);
        Mutex mutex;
        try
        {
            lock (Handles)
            {
                if (!Handles.TryGetValue(name, out mutex!))
                {
                    mutex = new Mutex(false, name);
                    Handles[name] = mutex;
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Made first by an elevated process (the uninstaller's restore) that is still running: it is busy.
            return null;
        }

        try
        {
            if (!mutex.WaitOne(wait)) return null;
        }
        catch (AbandonedMutexException)
        {
            // The last holder ended without releasing it (crash, killed). We own it now; an unfinished batch it
            // left is found from its journal (BatchJournal).
            IconStudioLog.Warn("Icon Studio's patch lock was abandoned by a process that ended while changing icons.");
        }

        _depth ??= new(StringComparer.OrdinalIgnoreCase);
        _depth.TryGetValue(name, out int depth);
        _depth[name] = depth + 1;
        return new PatcherLock(mutex, name, depth == 0);
    }

    public void Dispose()
    {
        _depth![_name]--;
        _mutex.ReleaseMutex();
    }
}
