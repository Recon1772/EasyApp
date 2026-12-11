using System.Collections.Concurrent;

namespace EasyStart.Services;

/// <summary>
/// A single background thread in a single-threaded COM apartment. Shell APIs (icon
/// extraction, Shell.Application, WScript.Shell) are happiest on STA threads, and doing that
/// work here keeps the UI thread free so the menu opens instantly.
/// </summary>
public sealed class StaWorker
{
    private readonly BlockingCollection<Action> _queue = new();

    public StaWorker(string name)
    {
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

    /// <summary>Shared worker for misc shell work (app folder enumeration, shortcut resolving).</summary>
    public static readonly StaWorker Shell = new("ShellWorker");
}
