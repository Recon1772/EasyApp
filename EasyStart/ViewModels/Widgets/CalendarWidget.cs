using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using EasyStart.Services;

namespace EasyStart.ViewModels;

public sealed class AgendaLine
{
    public string When { get; init; } = "";
    public string Subject { get; init; } = "";
    public string Tip { get; init; } = "";
}

/// <summary>Today's date and the next events from the Windows calendar; the date alone when there is no calendar.</summary>
public sealed class CalendarWidget : Widget
{
    private const int MaxLines = 2;
    private static readonly TimeSpan ReadEvery = TimeSpan.FromMinutes(5);

    private string _dayName = "", _dayNumber = "", _month = "", _status = "";
    private List<AgendaEvent>? _events;
    private DateTime _lastRead = DateTime.MinValue;
    private bool _reading;

    public override string Id => WidgetLayout.Calendar;

    public string DayName { get => _dayName; private set => Set(ref _dayName, value); }
    public string DayNumber { get => _dayNumber; private set => Set(ref _dayNumber, value); }
    public string Month { get => _month; private set => Set(ref _month, value); }
    /// <summary>"No events this week", or "" when there are events or no calendar at all.</summary>
    public string Status { get => _status; private set => Set(ref _status, value); }
    public ObservableCollection<AgendaLine> Lines { get; } = new();

    public override void Open()
    {
        Update();
        // The calendar is only read when the menu opens, and at most every 5 minutes.
        if (_reading || DateTime.Now - _lastRead < ReadEvery) return;
        _reading = true;
        _lastRead = DateTime.Now;
        Task.Run(() => CalendarService.UpcomingAsync(5)).ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _reading = false;
            _events = t.IsCompletedSuccessfully ? t.Result : null;
            Update();
        }), TaskScheduler.Default);
    }

    /// <summary>Redraws the date and the event labels (NOW, TMRW…) for the current time.</summary>
    private void Update()
    {
        var now = DateTime.Now;
        var culture = CultureInfo.CurrentCulture;
        DayName = now.ToString("dddd", culture).ToUpper(culture);
        DayNumber = now.ToString("dd", culture);
        Month = now.ToString("MMMM", culture).ToUpper(culture);

        var upcoming = _events?.Where(e => e.Start + e.Duration > DateTimeOffset.Now).ToList();
        Lines.Clear();
        foreach (var e in upcoming?.Take(MaxLines) ?? Enumerable.Empty<AgendaEvent>())
        {
            string start = e.AllDay ? e.Start.LocalDateTime.ToString("D", culture) : e.Start.LocalDateTime.ToString("f", culture);
            Lines.Add(new AgendaLine { When = CalendarService.When(e, now, culture), Subject = e.Subject, Tip = $"{e.Subject}\n{start}" });
        }
        Status = upcoming == null ? "" : upcoming.Count == 0 ? "No events this week" : "";
    }
}
