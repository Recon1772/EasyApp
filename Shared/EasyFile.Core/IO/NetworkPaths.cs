using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace EasyFile.Core.IO;

public enum NetState { Unknown, Online, Offline }

/// <summary>
/// Network shares and mapped drives. A file call on an offline share can block for a minute, so anything
/// that touches one runs on a worker with a timeout, and the UI only reads the last known state.
/// </summary>
public static class NetworkPaths
{
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);

    private sealed record Entry(NetState State, DateTime CheckedUtc);
    private static readonly ConcurrentDictionary<string, Entry> States = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<bool>> InFlight = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised (on a worker thread) when a share's state changes.</summary>
    public static event Action<string>? StateChanged;

    /// <summary>True for \\server\share paths and for drive letters mapped to a share. Never touches the network.</summary>
    public static bool IsNetwork(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\")) return false;
        if (path.StartsWith(@"\\")) return true;
        return path.Length >= 2 && path[1] == ':' && char.IsLetter(path[0]) && GetDriveType(path[..2] + "\\") == DRIVE_REMOTE;
    }

    /// <summary>The part that is online or offline as a whole: "\\server\share" or "Z:\".</summary>
    public static string ShareRoot(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        if (path.StartsWith(@"\\"))
        {
            var parts = path[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? $@"\\{parts[0]}\{parts[1]}" : path.TrimEnd('\\');
        }
        return path.Length >= 2 ? char.ToUpperInvariant(path[0]) + @":\" : path;
    }

    /// <summary>Last known state of the share holding this path (no network call).</summary>
    public static NetState StateOf(string path) => States.TryGetValue(ShareRoot(path), out var e) ? e.State : NetState.Unknown;

    /// <summary>When the share was last checked, or null.</summary>
    public static DateTime? CheckedUtc(string path) => States.TryGetValue(ShareRoot(path), out var e) ? e.CheckedUtc : null;

    /// <summary>
    /// Checks whether the share answers within the timeout. Only one check per share runs at a time; a check
    /// that hangs is left behind on its worker (Windows gives up on it eventually) and the share counts as offline.
    /// </summary>
    public static async Task<bool> ProbeAsync(string path, TimeSpan? timeout = null, Func<string, bool>? exists = null)
    {
        string root = ShareRoot(path);
        exists ??= Directory.Exists;
        var mine = new Task<bool>(() =>
        {
            try { return exists(root); }
            catch { return false; }
        });
        var probe = InFlight.GetOrAdd(root, mine);
        if (probe != mine && probe.IsCompleted)
        {
            // A finished check not yet forgotten: replace it with this one.
            InFlight.TryUpdate(root, mine, probe);
            probe = InFlight.GetOrAdd(root, mine);
        }
        if (probe == mine) mine.Start(TaskScheduler.Default);
        // Forget the check once it ends (removes only this task, not a newer one).
        _ = probe.ContinueWith(t => InFlight.TryRemove(new KeyValuePair<string, Task<bool>>(root, t)), TaskScheduler.Default);
        bool online;
        try { online = await probe.WaitAsync(timeout ?? ProbeTimeout).ConfigureAwait(false); }
        catch (TimeoutException) { online = false; }
        Record(root, online ? NetState.Online : NetState.Offline);
        return online;
    }

    internal static void Record(string root, NetState state)
    {
        var old = States.TryGetValue(root, out var e) ? e.State : NetState.Unknown;
        States[root] = new Entry(state, DateTime.UtcNow);
        if (old != state) StateChanged?.Invoke(root);
    }

    /// <summary>
    /// Directory.Exists that never blocks on a network path: for shares it answers from the last check
    /// (unknown counts as existing, so lists don't drop entries before the first check).
    /// </summary>
    public static bool ExistsNoWait(string path) =>
        IsNetwork(path) ? StateOf(path) != NetState.Offline : Directory.Exists(path);

    /// <summary>Runs a file-system call for a network path on a worker, giving up after the timeout.</summary>
    public static async Task<T> RunAsync<T>(string path, Func<T> work, TimeSpan timeout)
    {
        try { return await Task.Run(work).WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException)
        {
            Record(ShareRoot(path), NetState.Offline);
            throw new TimeoutException($"{ShareRoot(path)} is not responding.");
        }
    }

    /// <summary>The share a mapped drive points to ("Z:" -> "\\server\share"), from the local mapping table. No network call.</summary>
    public static string? MappedTarget(string driveRoot)
    {
        var sb = new StringBuilder(512);
        int len = sb.Capacity;
        int r = WNetGetConnection(driveRoot[..2], sb, ref len);
        // ERROR_CONNECTION_UNAVAIL (1201): remembered but not connected; the name is still filled in.
        return r is 0 or 1201 && sb.Length > 0 ? sb.ToString() : null;
    }

    /// <summary>A mapped drive Windows remembers but has not reconnected (shown with a red X in Explorer).</summary>
    public static bool IsDisconnectedMapping(string driveRoot)
    {
        var sb = new StringBuilder(512);
        int len = sb.Capacity;
        return WNetGetConnection(driveRoot[..2], sb, ref len) == 1201;
    }

    private const uint DRIVE_REMOTE = 4;
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetDriveType(string root);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);
}
