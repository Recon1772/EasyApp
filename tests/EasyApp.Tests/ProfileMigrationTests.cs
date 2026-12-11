using System.Text.Json;
using EasyApp.Common;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>
/// Profiles: a config.json from before profiles becomes one profile ("Personal") with exactly its setup;
/// switching, copying, deleting and the time-of-day rules; and profiles surviving save/load and a backup.
/// </summary>
public class ProfileMigrationTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    /// <summary>What v2.8.0 wrote: pins in two groups, folders, widgets, a light theme, no profiles.</summary>
    private const string V280 = """
        {
          "theme": "light",
          "accent": "#2E7DFF",
          "gridColumns": 7,
          "showWidgets": false,
          "pinGroups": [ { "id": "g1", "name": "Main" }, { "id": "g2", "name": "Games" } ],
          "pins": [
            { "name": "Firefox", "target": "C:\\Firefox.lnk", "kind": "app", "group": "g1" },
            { "name": "Steam", "target": "C:\\Steam.lnk", "kind": "app", "group": "g2" },
            { "name": "Docs", "target": "D:\\Docs", "kind": "folder", "group": "g1" }
          ],
          "pinnedFolders": [ "D:\\Projects" ],
          "widgets": [ { "id": "calendar", "visible": false } ],
          "macros": []
        }
        """;

    /// <summary>Loads like the app does: JsonSettingsFile, then Sanitize, then save and load again.</summary>
    private AppConfig LoadStart(string json)
    {
        string path = _t.File("config.json", json);
        var file = new JsonSettingsFile<AppConfig>(path, ConfigService.Json, (_, _) => { }, keepLastGood: true);
        var c = file.Load(new AppConfig());
        ConfigService.Sanitize(c);
        file.Save(c);
        var again = file.Load(new AppConfig());
        ConfigService.Sanitize(again);
        return again;
    }

    private static AppConfig RoundTrip(AppConfig c)
    {
        var back = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(c, ConfigService.Json), ConfigService.Json)!;
        ConfigService.Sanitize(back);
        return back;
    }

    [Fact]
    public void OldConfig_BecomesOneProfile_Personal_WithTheSameSetup()
    {
        var c = LoadStart(V280);

        var p = Assert.Single(c.Profiles);
        Assert.Equal("Personal", p.Name);
        Assert.Equal(p.Id, c.ActiveProfile);
        // The live setup is unchanged...
        Assert.Equal("light", c.Theme);
        Assert.Equal("#2E7DFF", c.Accent);
        Assert.Equal(7, c.GridColumns);
        Assert.False(c.ShowWidgets);
        Assert.Equal(new[] { "Firefox", "Steam", "Docs" }, c.Pins!.Select(x => x.Name));
        Assert.Equal(new[] { "Main", "Games" }, c.PinGroups.Select(g => g.Name));
        Assert.Equal("D:\\Projects", Assert.Single(c.PinnedFolders));
        // ...and the profile holds the same values.
        Assert.Equal(c.Theme, p.Theme);
        Assert.Equal(c.Accent, p.Accent);
        Assert.Equal(c.GridColumns, p.GridColumns);
        Assert.Equal(c.ShowWidgets, p.ShowWidgets);
        Assert.Equal(c.Pins!.Select(x => (x.Name, x.Target, x.Group)), p.Pins!.Select(x => (x.Name, x.Target, x.Group)));
        Assert.Equal(c.PinGroups.Select(g => g.Id), p.PinGroups.Select(g => g.Id));
        Assert.Equal(c.Widgets.Select(w => (w.Id, w.Visible)), p.Widgets.Select(w => (w.Id, w.Visible)));
        Assert.Equal(c.Layout.Sections.Select(s => s.Id), p.Layout.Sections.Select(s => s.Id));
        Assert.False(c.ProfileAutoSwitch);
    }

    [Fact]
    public void Migration_RunsOnce()
    {
        var c = LoadStart(V280);
        string id = c.ActiveProfile;
        var again = RoundTrip(RoundTrip(c));
        Assert.Equal(id, Assert.Single(again.Profiles).Id);
    }

    [Fact]
    public void EmptyConfig_GetsPersonalToo()
    {
        var c = LoadStart("{}");
        Assert.Equal("Personal", Assert.Single(c.Profiles).Name);
        Assert.Null(c.Pins); // first-run pins are still made by the menu
    }

    [Fact]
    public void ExistingProfiles_AreKept_BadOnesDropped()
    {
        var c = LoadStart("""
            {
              "theme": "dark",
              "activeProfile": "w",
              "profiles": [
                { "id": "w", "name": "Work", "theme": "dark" },
                { "id": "s", "name": "  ", "theme": "light", "pins": [ { "name": "Anki", "target": "C:\\Anki.lnk" } ] },
                { "id": "s", "name": "Duplicate" },
                { "id": "", "name": "No id" },
                null
              ]
            }
            """);
        Assert.Equal(new[] { "w", "s" }, c.Profiles.Select(p => p.Id));
        Assert.Equal("Work", c.Profiles[0].Name);
        Assert.Equal("Profile", c.Profiles[1].Name); // blank name repaired
        Assert.Equal("w", c.ActiveProfile);
    }

    [Fact]
    public void UnknownActiveProfile_KeepsTheLiveSetupInANewProfile()
    {
        var c = LoadStart("""
            {
              "theme": "light",
              "activeProfile": "gone",
              "pins": [ { "name": "Live", "target": "C:\\Live.lnk" } ],
              "profiles": [ { "id": "w", "name": "Work", "theme": "dark", "pins": [] } ]
            }
            """);
        Assert.Equal("gone", c.ActiveProfile);
        var restored = ProfileService.Active(c);
        Assert.Equal("Restored", restored.Name);
        Assert.Equal("Live", Assert.Single(restored.Pins!).Name);
        Assert.Empty(ProfileService.Find(c, "w")!.Pins!); // the other profile is untouched
    }

    [Fact]
    public void Switch_SavesTheCurrentProfile_AndLoadsTheOther()
    {
        var c = LoadStart(V280);
        string personal = c.ActiveProfile;
        var study = ProfileService.Create(c, "Study");
        Assert.Equal(personal, c.ActiveProfile); // Create doesn't switch

        Assert.True(ProfileService.Switch(c, study.Id));
        // A new profile starts as a copy.
        Assert.Equal(new[] { "Firefox", "Steam", "Docs" }, c.Pins!.Select(x => x.Name));
        Assert.Equal("light", c.Theme);
        // Change Study only.
        c.Theme = "dark";
        c.Pins!.RemoveAll(x => x.Name == "Steam");
        c.Layout.Compact = true;

        Assert.True(ProfileService.Switch(c, personal));
        Assert.Equal("light", c.Theme);
        Assert.Contains(c.Pins!, x => x.Name == "Steam");
        Assert.False(c.Layout.Compact);

        Assert.True(ProfileService.Switch(c, study.Id));
        Assert.Equal("dark", c.Theme);
        Assert.DoesNotContain(c.Pins!, x => x.Name == "Steam");
        Assert.True(c.Layout.Compact);
    }

    [Fact]
    public void Switch_ToActiveOrUnknown_DoesNothing()
    {
        var c = LoadStart(V280);
        Assert.False(ProfileService.Switch(c, c.ActiveProfile));
        Assert.False(ProfileService.Switch(c, "nope"));
    }

    [Fact]
    public void Profiles_DoNotShareLists()
    {
        var c = LoadStart(V280);
        var work = ProfileService.Create(c, "Work");
        c.Pins!.Clear(); // the live list of Personal
        Assert.Equal(3, work.Pins!.Count);
    }

    [Fact]
    public void Create_GivesUniqueNames()
    {
        var c = LoadStart(V280);
        Assert.Equal("personal 2", ProfileService.Create(c, "personal").Name); // typed casing kept, number added
        Assert.Equal("Work", ProfileService.Create(c, " Work ").Name);
    }

    [Fact]
    public void Delete_NeverTheLast_AndTheActiveSwitchesFirst()
    {
        var c = LoadStart(V280);
        string personal = c.ActiveProfile;
        Assert.False(ProfileService.Delete(c, personal));

        var work = ProfileService.Create(c, "Work");
        c.ProfileSchedule.Add(new ProfileRule { ProfileId = work.Id });
        ProfileService.Switch(c, work.Id);
        c.Theme = "dark";
        Assert.True(ProfileService.Delete(c, work.Id));
        Assert.Equal(personal, c.ActiveProfile);
        Assert.Equal("light", c.Theme); // Personal's own theme came back
        Assert.Empty(c.ProfileSchedule);
    }

    [Fact]
    public void SaveAndLoad_KeepsEveryProfile_AndTheActiveOnesLiveValues()
    {
        var c = LoadStart(V280);
        var work = ProfileService.Create(c, "Work");
        ProfileService.Switch(c, work.Id);
        c.Accent = "#00FF00";
        ProfileService.CaptureActive(c); // what ConfigService.Save does

        var back = RoundTrip(c);
        Assert.Equal(work.Id, back.ActiveProfile);
        Assert.Equal("#00FF00", back.Accent);
        Assert.Equal("#00FF00", ProfileService.Active(back).Accent);
        Assert.Equal(new[] { "Personal", "Work" }, back.Profiles.Select(p => p.Name));
        Assert.Equal("#2E7DFF", back.Profiles[0].Accent);
    }

    [Fact]
    public void Backup_CarriesProfiles()
    {
        var c = LoadStart(V280);
        var work = ProfileService.Create(c, "Work");
        ProfileService.Switch(c, work.Id);
        c.GridColumns = 5; // changed after the switch: export must pick it up

        var b = BackupService.Build(c, "", null, null, "2.9.0", DateTime.Now);
        var cfg = BackupService.ReadStartConfig(BackupService.Parse(BackupService.Serialize(b)).EasyStart!);
        ConfigService.Sanitize(cfg);
        Assert.Equal(2, cfg.Profiles.Count);
        Assert.Equal(work.Id, cfg.ActiveProfile);
        Assert.Equal(5, cfg.GridColumns);
        Assert.Equal(5, ProfileService.Active(cfg).GridColumns);
        Assert.Equal(7, cfg.Profiles[0].GridColumns);
    }

    // ---- Time of day ---------------------------------------------------------------------------

    private static ProfileRule Rule(string id, string from, string to) => new() { ProfileId = id, From = from, To = to };

    [Theory]
    [InlineData("10:00", "work")]
    [InlineData("08:59", null)]
    [InlineData("17:00", "eve")]   // end is exclusive; the evening starts
    [InlineData("23:30", "eve")]
    [InlineData("05:59", "eve")]   // past midnight
    [InlineData("06:00", null)]
    public void Match_FindsTheRuleForTheTime(string time, string? expected)
    {
        var rules = new[] { Rule("work", "09:00", "17:00"), Rule("eve", "17:00", "06:00") };
        var now = DateTime.Parse("2026-12-05T" + time);
        Assert.Equal(expected, ProfileService.Match(rules, now)?.Rule.ProfileId);
    }

    [Fact]
    public void Match_OvernightWindow_StartedYesterday()
    {
        var m = ProfileService.Match(new[] { Rule("eve", "22:00", "06:00") }, new DateTime(2026, 12, 5, 2, 0, 0))!.Value;
        Assert.Equal(new DateTime(2026, 12, 4, 22, 0, 0), m.Start);
    }

    [Fact]
    public void DueSwitch_OncePerWindow_SoAManualSwitchSticks()
    {
        var c = LoadStart(V280);
        var work = ProfileService.Create(c, "Work");
        c.ProfileSchedule.Add(Rule(work.Id, "09:00", "17:00"));
        var morning = new DateTime(2026, 12, 5, 9, 5, 0);

        Assert.Null(ProfileService.DueSwitch(c, morning)); // auto switch is off
        c.ProfileAutoSwitch = true;
        Assert.Equal(work.Id, ProfileService.DueSwitch(c, morning));
        Assert.Null(ProfileService.DueSwitch(c, morning.AddHours(2)));      // same window: the user may have switched back
        Assert.Equal(work.Id, ProfileService.DueSwitch(c, morning.AddDays(1))); // next day's window
    }

    [Fact]
    public void BadRules_AreDropped()
    {
        var c = LoadStart(V280);
        c.ProfileSchedule.Add(Rule(c.ActiveProfile, "9am", "17:00"));
        c.ProfileSchedule.Add(Rule("nobody", "09:00", "17:00"));
        c.ProfileSchedule.Add(Rule(c.ActiveProfile, "7:30", "24:00"));
        c.ProfileSchedule.Add(Rule(c.ActiveProfile, "7:30", "23:59"));
        ConfigService.Sanitize(c);
        Assert.Equal("7:30", Assert.Single(c.ProfileSchedule).From);
    }
}
