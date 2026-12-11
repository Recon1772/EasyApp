using System.Windows;
using System.Windows.Threading;
using EasyStart.Services;

namespace EasyStart.ViewModels;

/// <summary>
/// CPU, GPU and disk use, updated every 1.5 s only while the menu is open. Closing the menu stops the
/// timer and closes the counter query, so nothing is sampled while it is hidden.
/// </summary>
public sealed class SystemWidget : Widget
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1.5);

    private DispatcherTimer? _timer;
    private SystemUsageSampler? _sampler;
    private bool _busy;
    private UsageSample _last;

    public override string Id => WidgetLayout.System;

    public string CpuText => Format(_last.Cpu);
    public string GpuText => Format(_last.Gpu);
    public string DiskText => Format(_last.Disk);
    public double CpuFraction => (_last.Cpu ?? 0) / 100;
    public double GpuFraction => (_last.Gpu ?? 0) / 100;
    public double DiskFraction => (_last.Disk ?? 0) / 100;

    private static string Format(double? v) => v.HasValue ? $"{Math.Round(v.Value)}%" : "–";

    public override void Open()
    {
        _sampler = new SystemUsageSampler();
        Sample(); // first reading only primes the counters
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Every };
        _timer.Tick += (_, _) => Sample();
        _timer.Start();
    }

    public override void Close()
    {
        _timer?.Stop();
        _timer = null;
        var s = _sampler;
        _sampler = null;
        if (s != null) Task.Run(s.Dispose); // waits for a reading still in progress
        Show(default); // no stale numbers on the next open
    }

    private void Sample()
    {
        var s = _sampler;
        if (s == null || _busy) return;
        _busy = true;
        // Counter collection can take a few ms; keep it off the UI thread.
        Task.Run(s.Read).ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _busy = false;
            if (_sampler == s && t.IsCompletedSuccessfully) Show(t.Result);
        }), TaskScheduler.Default);
    }

    private void Show(UsageSample u)
    {
        _last = u;
        foreach (var p in new[] { nameof(CpuText), nameof(GpuText), nameof(DiskText), nameof(CpuFraction), nameof(GpuFraction), nameof(DiskFraction) })
            OnPropertyChanged(p);
    }
}
