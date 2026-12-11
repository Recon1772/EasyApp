using System.Globalization;
using System.Text.Json;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Widgets row: saved order/visibility, and the pure helpers each widget uses.</summary>
public class WidgetTests
{
    private static AppConfig Load(string json)
    {
        var c = JsonSerializer.Deserialize<AppConfig>(json, ConfigService.Json)!;
        ConfigService.Sanitize(c);
        return c;
    }

    [Fact]
    public void OldConfig_GetsEveryWidget_InDefaultOrder()
    {
        var c = Load("{\"theme\":\"dark\"}");
        Assert.True(c.ShowWidgets);
        Assert.Equal(WidgetLayout.All.Select(w => w.Id), c.Widgets.Select(w => w.Id));
        Assert.Equal(WidgetLayout.All.Select(w => w.DefaultVisible), c.Widgets.Select(w => w.Visible));
    }

    [Fact]
    public void Normalize_KeepsOrderAndVisibility_DropsUnknownAndDuplicates()
    {
        var saved = new List<WidgetSetting>
        {
            new() { Id = "nope", Visible = true },
            new() { Id = WidgetLayout.Calendar, Visible = false },
            new() { Id = WidgetLayout.Calendar, Visible = true },
            null!,
        };
        var result = WidgetLayout.Normalize(saved);
        Assert.Equal(WidgetLayout.All.Length, result.Count);
        Assert.Equal(WidgetLayout.Calendar, result[0].Id);
        Assert.False(result[0].Visible);
        Assert.Equal(result.Count, result.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public void Weather_IsOffByDefault_AndCityIsTrimmed()
    {
        var c = Load("{\"weatherCity\":\"  Pune \"}");
        Assert.False(c.Widgets.Single(w => w.Id == WidgetLayout.Weather).Visible);
        Assert.False(c.AllowNetwork);
        Assert.Equal("Pune", c.WeatherCity);
    }

    [Fact]
    public void Weather_ShouldFetch_Rules()
    {
        var now = new DateTime(2026, 12, 3, 12, 0, 0);
        var cache = new WeatherCache { City = "Pune", Unit = "C", Fetched = now.AddMinutes(-10) };
        string key = WeatherService.AttemptKey("Pune", "C");

        // Network off or no city: never.
        Assert.False(WeatherService.ShouldFetch(false, "Pune", "C", null, null, null, now));
        Assert.False(WeatherService.ShouldFetch(true, " ", "C", null, null, null, now));
        // Nothing cached yet: fetch.
        Assert.True(WeatherService.ShouldFetch(true, "Pune", "C", null, null, null, now));
        // Fresh reading for the same city (any case): wait.
        Assert.False(WeatherService.ShouldFetch(true, "pune", "C", cache, now.AddMinutes(-10), key, now));
        // 30 minutes old: fetch again.
        Assert.True(WeatherService.ShouldFetch(true, "Pune", "C", cache, now.AddMinutes(-30), key, now.AddMinutes(20)));
        // A failed try 5 minutes ago counts too, even with an old reading.
        var old = new WeatherCache { City = "Pune", Unit = "C", Fetched = now.AddHours(-3) };
        Assert.False(WeatherService.ShouldFetch(true, "Pune", "C", old, now.AddMinutes(-5), key, now));
        // A different city is fetched at once.
        Assert.True(WeatherService.ShouldFetch(true, "London", "C", cache, now.AddMinutes(-5), key, now));
    }

    [Fact]
    public void Weather_Describe()
    {
        Assert.Equal("CLEAR", WeatherService.Describe(0));
        Assert.Equal("RAIN", WeatherService.Describe(63));
        Assert.Equal("STORM", WeatherService.Describe(95));
        Assert.Equal("", WeatherService.Describe(42));
    }

    [Fact]
    public void System_CpuPercent()
    {
        // Kernel time includes idle: 100 ticks elapsed (kernel 60 incl. 50 idle, user 40) → 50 % busy.
        Assert.Equal(50, SystemUsageSampler.CpuPercent(50, 60, 40));
        Assert.Equal(0, SystemUsageSampler.CpuPercent(0, 0, 0));
        Assert.Equal(100, SystemUsageSampler.CpuPercent(0, 10, 10));
    }

    [Fact]
    public void System_GpuPercent_SumsProcessesPerEngine_TakesBusiestEngine()
    {
        var gpu = SystemUsageSampler.GpuPercent(new[]
        {
            ("pid_10_luid_0x0_0xA_phys_0_eng_0_engtype_3D", 20.0),
            ("pid_22_luid_0x0_0xA_phys_0_eng_0_engtype_3D", 15.0),
            ("pid_10_luid_0x0_0xA_phys_0_eng_3_engtype_VideoDecode", 30.0),
        });
        Assert.Equal(35, gpu);
        Assert.Equal(0, SystemUsageSampler.GpuPercent(Array.Empty<(string, double)>()));
        Assert.Equal(100, SystemUsageSampler.GpuPercent(new[] { ("pid_1_luid_x_eng_0", 70.0), ("pid_2_luid_x_eng_0", 60.0) }));
    }

    [Fact]
    public void System_Sampler_ReadsTwice_ThenDisposes()
    {
        using var s = new SystemUsageSampler();
        var first = s.Read();
        Assert.Null(first.Gpu); // needs two readings
        Thread.Sleep(300);
        var second = s.Read();
        Assert.InRange(second.Cpu ?? -1, 0, 100);
        s.Dispose();
        Assert.Equal(default, s.Read());
    }

    [Fact]
    public void Calendar_WhenLabels()
    {
        var culture = CultureInfo.GetCultureInfo("en-GB");
        var now = new DateTime(2026, 12, 3, 10, 0, 0); // a Thursday
        AgendaEvent At(DateTime start, bool allDay = false) => new("x", new DateTimeOffset(start), TimeSpan.FromHours(1), allDay);

        Assert.Equal("NOW", CalendarService.When(At(now.AddMinutes(-10)), now, culture));
        Assert.Equal("14:30", CalendarService.When(At(now.Date.AddHours(14.5)), now, culture));
        Assert.Equal("TMRW 09:00", CalendarService.When(At(now.Date.AddDays(1).AddHours(9)), now, culture));
        Assert.Equal("SAT 09:00", CalendarService.When(At(now.Date.AddDays(2).AddHours(9)), now, culture));
        Assert.Equal("TODAY", CalendarService.When(At(now.Date, allDay: true), now, culture));
        Assert.Equal("TMRW", CalendarService.When(At(now.Date.AddDays(1), allDay: true), now, culture));
    }
}
