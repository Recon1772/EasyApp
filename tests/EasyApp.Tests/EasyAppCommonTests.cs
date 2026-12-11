using System.Text.Json;
using EasyApp.Common;

namespace EasyApp.Tests;

/// <summary>Shared plumbing in Shared/EasyApp.Common.</summary>
public class EasyAppCommonTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    public void FileLog_WritesLevelLines_AndCreatesFolder()
    {
        string path = System.IO.Path.Combine(_t.Path, "sub", "log.txt");
        var log = new FileLog(path);
        log.Info("hello");
        log.Warn("careful");
        log.Error("broke", new InvalidOperationException("boom"));

        string text = File.ReadAllText(path);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3} \[INFO\] hello\r?$", text.Split('\n')[0]);
        Assert.Contains("[WARN] careful", text);
        Assert.Contains("[ERROR] broke: InvalidOperationException: boom", text);
    }

    [Fact]
    public void FileLog_Error_IncludesInnerExceptions()
    {
        string path = System.IO.Path.Combine(_t.Path, "log.txt");
        new FileLog(path).Error("save", new IOException("outer", new UnauthorizedAccessException("denied")));
        Assert.Contains("[ERROR] save: IOException: outer ---> UnauthorizedAccessException: denied", File.ReadAllText(path));
    }

    [Fact]
    public void FileLog_RollsPastOneMegabyte()
    {
        string path = System.IO.Path.Combine(_t.Path, "app.log");
        File.WriteAllText(path, new string('x', 1_000_001));
        new FileLog(path).Info("fresh");
        Assert.True(File.Exists(System.IO.Path.Combine(_t.Path, "app.1.log")));
        Assert.Contains("[INFO] fresh", File.ReadAllText(path));
        Assert.True(new FileInfo(path).Length < 1000);
    }

    public sealed class Sample
    {
        public string Theme { get; set; } = "auto";
        public string Hotkey { get; set; } = "Win+Space";
        public List<string> Pins { get; set; } = new();
    }

    // Same shape as both apps' options (camelCase, indented, readable "+" and paths).
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private JsonSettingsFile<Sample> NewFile(List<string>? errors = null) =>
        new(System.IO.Path.Combine(_t.Path, "cfg", "config.json"), Opts, (m, _) => errors?.Add(m));

    [Fact]
    public void Settings_SaveWritesExactlyTheSerializerOutput_AndLoadsItBack()
    {
        var f = NewFile();
        var s = new Sample { Theme = "dark", Pins = { @"C:\Users\x\Desktop" } };
        f.Save(s);

        string text = File.ReadAllText(f.Path);
        Assert.Equal(JsonSerializer.Serialize(s, Opts), text);
        Assert.Contains("\"hotkey\": \"Win+Space\"", text);
        Assert.False(File.Exists(f.Path + ".tmp"));

        var back = f.Load(new Sample());
        Assert.Equal("dark", back.Theme);
        Assert.Equal(@"C:\Users\x\Desktop", back.Pins.Single());
        f.Save(back);
        Assert.Equal(text, File.ReadAllText(f.Path)); // byte-identical round trip
    }

    private JsonSettingsFile<Sample> NewKeptFile(List<string>? errors = null) =>
        new(System.IO.Path.Combine(_t.Path, "cfg", "config.json"), Opts, (m, _) => errors?.Add(m), keepLastGood: true);

    [Fact]
    public void Settings_LastGood_OnlyKeptWhenAsked()
    {
        var plain = NewFile();
        plain.Save(new Sample { Theme = "dark" });
        Assert.False(File.Exists(plain.LastGoodPath));

        var kept = NewKeptFile();
        kept.Save(new Sample { Theme = "dark" });
        Assert.Equal(File.ReadAllText(kept.Path), File.ReadAllText(kept.LastGoodPath));
    }

    [Fact]
    public void Settings_DamagedFile_RestoresLastGood_AndSaysSo()
    {
        var errors = new List<string>();
        var f = NewKeptFile(errors);
        f.Save(new Sample { Theme = "dark", Pins = { "a" } });
        File.WriteAllText(f.Path, "{ \"theme\": \"li");   // cut off mid-write

        var loaded = f.Load(new Sample());

        Assert.Equal("dark", loaded.Theme);
        Assert.Equal("a", loaded.Pins.Single());
        Assert.Contains("damaged", f.LoadNotice);
        Assert.Contains("last good copy", f.LoadNotice);
        Assert.Equal("{ \"theme\": \"li", File.ReadAllText(System.IO.Path.Combine(_t.Path, "cfg", "config.bad.json")));
        Assert.Equal(File.ReadAllText(f.LastGoodPath), File.ReadAllText(f.Path)); // good copy put back
        Assert.Single(errors);
    }

    [Fact]
    public void Settings_MissingOrEmptyFile_RestoresLastGood()
    {
        var f = NewKeptFile();
        f.Save(new Sample { Theme = "light" });

        File.Delete(f.Path);
        Assert.Equal("light", f.Load(new Sample()).Theme);
        Assert.Contains("missing", f.LoadNotice);
        Assert.True(File.Exists(f.Path));

        File.WriteAllText(f.Path, ""); // an empty file is not valid JSON: damaged
        Assert.Equal("light", f.Load(new Sample()).Theme);
        Assert.Contains("damaged", f.LoadNotice);

        File.WriteAllText(f.Path, "null");
        Assert.Equal("light", f.Load(new Sample()).Theme);
        Assert.Contains("empty", f.LoadNotice);
    }

    [Fact]
    public void Settings_GoodLoad_HasNoNotice_AndRefreshesLastGood()
    {
        var f = NewKeptFile();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f.Path)!);
        File.WriteAllText(f.Path, "{ \"theme\": \"dark\" }");
        Assert.Equal("dark", f.Load(new Sample()).Theme);
        Assert.Null(f.LoadNotice);
        Assert.Equal("{ \"theme\": \"dark\" }", File.ReadAllText(f.LastGoodPath));
    }

    [Fact]
    public void Settings_DamagedFile_WithoutLastGood_ResetsAndSaysSo()
    {
        var f = NewKeptFile();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f.Path)!);
        File.WriteAllText(f.Path, "{ not json");
        Assert.Equal("auto", f.Load(new Sample { Theme = "light" }).Theme);
        Assert.Contains("reset to defaults", f.LoadNotice);
    }

    [Fact]
    public void Settings_MissingOrNullFile_KeepsCurrent()
    {
        var f = NewFile();
        var current = new Sample { Theme = "light" };
        Assert.Same(current, f.Load(current));
        File.WriteAllText(f.Path, "null");
        Assert.Same(current, f.Load(current));
    }

    [Fact]
    public void Settings_UnreadableFile_UsesDefaults_AndKeepsBadCopy()
    {
        var errors = new List<string>();
        var f = NewFile(errors);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f.Path)!);
        File.WriteAllText(f.Path, "{ not json");

        var loaded = f.Load(new Sample { Theme = "light" });

        Assert.Equal("auto", loaded.Theme);
        Assert.Equal("{ not json", File.ReadAllText(System.IO.Path.Combine(_t.Path, "cfg", "config.bad.json")));
        Assert.Equal("Config was unreadable; starting from defaults (old file kept as config.bad.json)", errors.Single());
    }

    private static Command Cmd(string id, Action run, Func<bool>? can = null) =>
        new() { Id = id, Title = id, Category = "Test", Execute = run, CanExecute = can };

    [Fact]
    public void Commands_RegisterReplacesSameId_AndKeepsOrder()
    {
        var r = new CommandRegistry<Command>();
        int ran = 0;
        r.Register(Cmd("a", () => ran = 1));
        r.Register(Cmd("b", () => { }));
        r.Register(Cmd("a", () => ran = 2));
        Assert.Equal(new[] { "b", "a" }, r.All.Select(c => c.Id));
        r.Run("a");
        Assert.Equal(2, ran);
        r.Run("missing"); // no-op
        r.Clear();
        Assert.Empty(r.All);
    }

    [Fact]
    public void Commands_RunById_RespectsCanExecute_AndReportsErrors()
    {
        var errors = new List<string>();
        var r = new CommandRegistry<Command> { OnError = (c, ex) => errors.Add($"{c.Id}:{ex.Message}") };
        bool ran = false;
        r.Register(Cmd("off", () => ran = true, () => false));
        r.Register(Cmd("boom", () => throw new InvalidOperationException("bad")));

        r.Run("off");
        Assert.False(ran);
        r.Run(r.Get("off")!); // direct run skips the check, like the menus do
        Assert.True(ran);
        r.Run("boom");
        Assert.Equal("boom:bad", errors.Single());
    }

    [Fact]
    public void AppPaths_PortableOnlyWithTheMarkerFile()
    {
        string folder = _t.Dir("app");
        Assert.Null(AppPaths.PortableRootFor(folder));
        _t.File("app\\" + AppPaths.PortableMarker, "");
        Assert.Equal(Path.Combine(folder, "Data"), AppPaths.PortableRootFor(folder));

        // The tests themselves run in portable mode (see the csproj), so they never touch the user's settings or logs.
        string data = Path.Combine(AppContext.BaseDirectory, "Data");
        Assert.True(AppPaths.IsPortable);
        Assert.Equal(Path.Combine(data, "EasyStart"), AppPaths.Roaming("EasyStart"));
        Assert.Equal(Path.Combine(data, "Local", "EasyStart"), AppPaths.Local("EasyStart"));
    }
}
