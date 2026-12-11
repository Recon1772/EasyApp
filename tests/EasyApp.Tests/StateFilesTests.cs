using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using EasyFile.Core.IO;
using EasyFile.Core.Operations;
using EasyFile.Services;

namespace EasyApp.Tests;

/// <summary>folders.json / session.json are written all-or-nothing; Shift+Del counting reports folders it can't read.</summary>
public class StateFilesTests : IDisposable
{
    private readonly TempDir _t = new();
    public void Dispose() => _t.Dispose();

    private static string[] Temps(string dir) => Directory.GetFiles(dir, "*" + SafeReplace.TempExtension);

    [Fact]
    public void Session_round_trips_through_WriteJson()
    {
        string path = Path.Combine(_t.Path, "sub", "session.json"); // folder is created
        var s = new StateService.Session { ActivePane = 1, Panes = { new() { Tabs = { @"C:\a", @"D:\b" }, Active = 1 } } };
        StateService.WriteJson(path, s);

        var back = JsonSerializer.Deserialize<StateService.Session>(File.ReadAllText(path), ConfigService.Json)!;
        Assert.Equal(1, back.ActivePane);
        Assert.Equal(new[] { @"C:\a", @"D:\b" }, back.Panes[0].Tabs);
        Assert.Empty(Temps(Path.GetDirectoryName(path)!));
    }

    private sealed class Breaks
    {
        public string First { get; set; } = new('x', 100_000); // written before the failure
        public string Second => throw new InvalidOperationException("boom");
    }

    [Fact]
    public void A_write_that_fails_part_way_keeps_the_old_file()
    {
        string path = _t.File("folders.json", "{\"old\":true}");
        Assert.Throws<InvalidOperationException>(() => StateService.WriteJson(path, new Breaks()));
        Assert.Equal("{\"old\":true}", File.ReadAllText(path));
        Assert.Empty(Temps(_t.Path));
    }

    [Fact]
    public void A_successful_write_replaces_the_old_file()
    {
        string path = _t.File("folders.json", "{\"old\":true}");
        StateService.WriteJson(path, new Dictionary<string, StateService.FolderView> { [@"C:\x"] = new() { View = "grid" } });
        Assert.Contains("grid", File.ReadAllText(path));
        Assert.Empty(Temps(_t.Path));
    }

    [Fact]
    public void Measure_reports_a_folder_it_cannot_list()
    {
        string root = Path.Combine(_t.Path, "del");
        _t.File("del\\a.txt", "a");
        _t.File("del\\locked\\b.txt", "b");
        var locked = new DirectoryInfo(Path.Combine(root, "locked"));
        var me = WindowsIdentity.GetCurrent().User!;
        var deny = new FileSystemAccessRule(me, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = locked.GetAccessControl();
        acl.AddAccessRule(deny);
        locked.SetAccessControl(acl);
        try
        {
            var (items, _, unreadable) = DeleteJobs.MeasureWithUnreadable(new[] { root });
            Assert.Equal(1, unreadable);
            Assert.Equal(3, items); // del, a.txt, locked (its contents unknown)
        }
        finally
        {
            acl = locked.GetAccessControl();
            acl.RemoveAccessRule(deny);
            locked.SetAccessControl(acl);
        }
    }
}
