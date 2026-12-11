using System.Globalization;
using Windows.ApplicationModel.Appointments;

namespace EasyStart.Services;

public sealed record AgendaEvent(string Subject, DateTimeOffset Start, TimeSpan Duration, bool AllDay);

/// <summary>
/// Upcoming events from the Windows calendar (the Appointments API, which reads the accounts set up in
/// Windows' Calendar/Outlook). Read-only. Windows can refuse access (Settings > Privacy > Calendar).
/// </summary>
public static class CalendarService
{
    private static AppointmentStore? _store;

    /// <summary>Events from now to 7 days ahead, soonest first; null when no calendar is available or access is refused.</summary>
    public static async Task<List<AgendaEvent>?> UpcomingAsync(int max)
    {
        try
        {
            _store ??= await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadOnly);
            if (_store == null) return null;

            var options = new FindAppointmentsOptions { MaxCount = (uint)(max + 10) };
            foreach (var p in new[] { AppointmentProperties.Subject, AppointmentProperties.StartTime, AppointmentProperties.Duration, AppointmentProperties.AllDay })
                options.FetchProperties.Add(p);
            var now = DateTimeOffset.Now;
            var found = await _store.FindAppointmentsAsync(now, TimeSpan.FromDays(7), options);
            return found
                .Select(a => new AgendaEvent(string.IsNullOrWhiteSpace(a.Subject) ? "(No title)" : a.Subject.Trim(), a.StartTime, a.Duration, a.AllDay))
                .Where(e => e.Start + e.Duration > now)
                .OrderBy(e => e.AllDay ? e.Start.Date : e.Start.LocalDateTime)
                .Take(max)
                .ToList();
        }
        catch (Exception ex)
        {
            // Access refused, or the calendar service is missing: the widget shows the date only.
            Log.Info($"Calendar not available: {ex.GetType().Name} {ex.Message}");
            _store = null;
            return null;
        }
    }

    /// <summary>Short Doto label for when an event happens: NOW, a time today, TMRW 09:30, FRI 09:30.</summary>
    public static string When(AgendaEvent e, DateTime now, CultureInfo culture)
    {
        var start = e.Start.LocalDateTime;
        bool twelve = culture.DateTimeFormat.ShortTimePattern.Contains('h');
        string time = start.ToString(twelve ? "h:mm" : "HH:mm", culture);
        if (e.AllDay)
        {
            if (start.Date <= now.Date) return "TODAY";
            if (start.Date == now.Date.AddDays(1)) return "TMRW";
            return start.ToString("ddd", culture).ToUpper(culture);
        }
        if (start <= now) return "NOW";
        if (start.Date == now.Date) return time;
        if (start.Date == now.Date.AddDays(1)) return "TMRW " + time;
        return start.ToString("ddd", culture).ToUpper(culture) + " " + time;
    }
}
