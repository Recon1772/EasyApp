using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using EasyFile.Core.Undo;

namespace EasyFile.Core.Operations;

public enum JobStatus { Queued, Scanning, Running, Paused, Completed, CompletedWithErrors, Failed, Cancelled }

public sealed record JobError(string Path, string Message);

/// <summary>
/// A background operation (copy, move, delete, extract...). Progress properties are raised at most
/// ~20 times a second so a 100,000-file copy never floods the UI thread.
/// </summary>
public sealed class FileJob : INotifyPropertyChanged
{
    private readonly ManualResetEventSlim _runGate = new(true);
    private readonly CancellationTokenSource _cts = new();
    private readonly Stopwatch _clock = new();
    private readonly ConcurrentQueue<JobError> _errors = new();
    private long _doneBytes, _totalBytes;
    private int _doneItems, _totalItems;
    private string _currentItem = "";
    private JobStatus _status = JobStatus.Queued;
    private long _lastRaiseTicks;
    private long _speedBytesMark;
    private double _speedTimeMark;
    private double _bytesPerSecond;

    public FileJob(string title, Action<FileJob> work, string kind = "task")
    {
        Title = title;
        Work = work;
        Kind = kind;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string Title { get; set; }
    public string Kind { get; }
    internal Action<FileJob> Work { get; }
    public DateTime CreatedUtc { get; } = DateTime.UtcNow;

    public CancellationToken Token => _cts.Token;
    public bool IsCancellationRequested => _cts.IsCancellationRequested;

    public JobStatus Status
    {
        get => _status;
        internal set
        {
            // Work code moves Scanning → Running by itself; a pause made in between must stick until Resume.
            lock (_statusLock)
            {
                if (_status == JobStatus.Paused && value is JobStatus.Scanning or JobStatus.Running) return;
                _status = value;
            }
            RaiseStatus();
        }
    }

    private readonly object _statusLock = new();

    private void RaiseStatus() { Raise(nameof(Status)); Raise(nameof(IsActive)); Raise(nameof(IsFinished)); Raise(nameof(StatusText)); }

    public bool IsActive => _status is JobStatus.Queued or JobStatus.Scanning or JobStatus.Running or JobStatus.Paused;
    public bool IsFinished => !IsActive;
    public bool IsPaused => _status == JobStatus.Paused;

    public long TotalBytes { get => Interlocked.Read(ref _totalBytes); set { Interlocked.Exchange(ref _totalBytes, value); RaiseProgress(true); } }
    public long DoneBytes => Interlocked.Read(ref _doneBytes);
    public int TotalItems { get => _totalItems; set { _totalItems = value; RaiseProgress(true); } }
    public int DoneItems => _doneItems;
    public bool Indeterminate { get; set; }

    public string CurrentItem
    {
        get => _currentItem;
        set { _currentItem = value; RaiseProgress(false); }
    }

    public double Progress
    {
        get
        {
            long tb = TotalBytes;
            if (tb > 0) return Math.Clamp((double)DoneBytes / tb, 0, 1);
            return _totalItems > 0 ? Math.Clamp((double)_doneItems / _totalItems, 0, 1) : 0;
        }
    }

    public double BytesPerSecond => _bytesPerSecond;

    public TimeSpan? Eta
    {
        get
        {
            if (_bytesPerSecond <= 1 || TotalBytes <= 0) return null;
            return TimeSpan.FromSeconds(Math.Max(0, (TotalBytes - DoneBytes) / _bytesPerSecond));
        }
    }

    public string StatusText => _status switch
    {
        JobStatus.Queued => "Waiting",
        JobStatus.Scanning => "Scanning…",
        JobStatus.Running => Indeterminate ? "Working…" : $"{Progress:P0}" +
            (_bytesPerSecond > 0 ? $" · {IO.Format.Speed(_bytesPerSecond)}" : "") +
            (Eta is { } eta ? $" · {IO.Format.Duration(eta)} left" : ""),
        JobStatus.Paused => $"Paused at {Progress:P0}",
        JobStatus.Completed => "Done" + (Summary != null ? " · " + Summary : ""),
        JobStatus.CompletedWithErrors => $"Done with {ErrorCount} error(s)",
        JobStatus.Failed => "Failed" + (Errors.FirstOrDefault() is { } e ? ": " + e.Message : ""),
        JobStatus.Cancelled => "Cancelled",
        _ => "",
    };

    public IReadOnlyList<JobError> Errors => _errors.ToArray();
    public int ErrorCount => _errors.Count;
    public string? Summary { get; set; }

    /// <summary>The undo step this job produced, if any. Pushed to the undo stack when it finishes.</summary>
    public UndoEntry? UndoEntry { get; set; }

    /// <summary>Folders whose listing changed (the panes refresh them when the job ends).</summary>
    public HashSet<string> AffectedFolders { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Paths the job created that the UI may want to select afterwards.</summary>
    public List<string> Outputs { get; } = new();

    public event Action<FileJob>? Finished;

    // ---- control -------------------------------------------------------------------------
    public void Pause()
    {
        lock (_statusLock)
        {
            if (_status is not (JobStatus.Running or JobStatus.Scanning)) return;
            _runGate.Reset();
            _status = JobStatus.Paused;
        }
        RaiseStatus();
    }

    public void Resume()
    {
        lock (_statusLock)
        {
            if (_status != JobStatus.Paused) return;
            _status = JobStatus.Running;
            _runGate.Set();
        }
        RaiseStatus();
    }

    public void Cancel()
    {
        _cts.Cancel();
        _runGate.Set();
    }

    /// <summary>Called by work code between chunks: blocks while paused, throws when cancelled.</summary>
    public void Checkpoint()
    {
        if (!_runGate.IsSet) _runGate.Wait(_cts.Token);
        _cts.Token.ThrowIfCancellationRequested();
    }

    // ---- progress ------------------------------------------------------------------------
    public void AddBytes(long n)
    {
        Interlocked.Add(ref _doneBytes, n);
        RaiseProgress(false);
    }

    /// <summary>Progress reported as a fraction (Windows' file operation engine): sets the done bytes, or items when there are no bytes.</summary>
    public void SetFraction(double fraction)
    {
        long tb = TotalBytes;
        if (tb > 0) Interlocked.Exchange(ref _doneBytes, (long)(tb * fraction));
        else if (_totalItems > 0) _doneItems = (int)(_totalItems * fraction);
        RaiseProgress(false);
    }

    public void ItemDone(long bytesIfNotCounted = 0)
    {
        Interlocked.Increment(ref _doneItems);
        if (bytesIfNotCounted > 0) Interlocked.Add(ref _doneBytes, bytesIfNotCounted);
        RaiseProgress(false);
    }

    public void AddError(string path, string message)
    {
        _errors.Enqueue(new JobError(path, message));
        CoreLog.Info($"Job '{Title}': {path}: {message}");
        Raise(nameof(ErrorCount));
    }

    internal void Run()
    {
        _clock.Start();
        Status = JobStatus.Running;
        try
        {
            Work(this);
            Status = _errors.IsEmpty ? JobStatus.Completed : JobStatus.CompletedWithErrors;
        }
        catch (OperationCanceledException)
        {
            Status = JobStatus.Cancelled;
        }
        catch (Exception ex)
        {
            CoreLog.Error($"Job '{Title}' failed", ex);
            AddError("", ErrorText.Friendly(ex));
            Status = JobStatus.Failed;
        }
        finally
        {
            _clock.Stop();
            RaiseProgress(true);
            try { Finished?.Invoke(this); } catch (Exception ex) { CoreLog.Error("Job finished handler failed", ex); }
        }
    }

    internal void MarkCancelledBeforeStart()
    {
        Status = JobStatus.Cancelled;
        try { Finished?.Invoke(this); } catch { }
    }

    private void RaiseProgress(bool force)
    {
        long now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _lastRaiseTicks) < 50) return;
        Interlocked.Exchange(ref _lastRaiseTicks, now);

        double t = _clock.Elapsed.TotalSeconds;
        if (t - _speedTimeMark >= 0.5)
        {
            long done = DoneBytes;
            double inst = (done - _speedBytesMark) / (t - _speedTimeMark);
            _bytesPerSecond = _bytesPerSecond <= 0 ? inst : _bytesPerSecond * 0.6 + inst * 0.4;
            _speedBytesMark = done;
            _speedTimeMark = t;
        }
        Raise(nameof(Progress));
        Raise(nameof(DoneBytes));
        Raise(nameof(DoneItems));
        Raise(nameof(CurrentItem));
        Raise(nameof(StatusText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Runs jobs on two background STA threads (STA because the shell's Recycle Bin call prefers it).
/// Two lanes mean a quick delete is not stuck behind a 50 GB copy.
/// </summary>
public sealed class FileOperationQueue
{
    private readonly BlockingCollection<FileJob> _queue = new();
    private readonly List<FileJob> _all = new();
    private readonly object _gate = new();

    public FileOperationQueue(int workers = 2)
    {
        for (int i = 0; i < workers; i++)
        {
            var t = new Thread(Loop) { IsBackground = true, Name = $"FileOps{i + 1}" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    public event Action<FileJob>? JobAdded;
    public event Action<FileJob>? JobFinished;

    public IReadOnlyList<FileJob> Jobs { get { lock (_gate) return _all.ToList(); } }
    public int ActiveCount { get { lock (_gate) return _all.Count(j => j.IsActive); } }

    public FileJob Enqueue(FileJob job)
    {
        lock (_gate) _all.Add(job);
        job.Finished += j => JobFinished?.Invoke(j);
        JobAdded?.Invoke(job);
        _queue.Add(job);
        return job;
    }

    public void ClearFinished()
    {
        lock (_gate) _all.RemoveAll(j => j.IsFinished);
    }

    /// <summary>Drops the given finished jobs so their memory can be reclaimed.</summary>
    public void Forget(IEnumerable<FileJob> jobs)
    {
        var set = jobs.ToHashSet();
        lock (_gate) _all.RemoveAll(j => j.IsFinished && set.Contains(j));
    }

    /// <summary>Lets the worker threads finish so the queue (and whoever listens to it) can be freed.</summary>
    public void Shutdown() => _queue.CompleteAdding();

    private void Loop()
    {
        foreach (var job in _queue.GetConsumingEnumerable())
        {
            if (job.IsCancellationRequested) { job.MarkCancelledBeforeStart(); continue; }
            job.Run();
        }
    }
}
