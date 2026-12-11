using System.Text.Json;
using EasyStart.Services;

namespace EasyApp.Tests;

/// <summary>Jump lists: the CustomDestinations reader and the saved jump-list pins.</summary>
public class JumpListTests
{
    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");

    /// <summary>A .lnk file's bytes are exactly a shell link's saved stream, which is what jump-list files hold.</summary>
    private static byte[] MakeLinkBytes(string target, string args, string description)
    {
        string lnk = Path.Combine(Path.GetTempPath(), "nothing-test-" + Guid.NewGuid().ToString("N") + ".lnk");
        dynamic wsh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic s = wsh.CreateShortcut(lnk);
        s.TargetPath = target;
        s.Arguments = args;
        s.Description = description;
        s.Save();
        try { return File.ReadAllBytes(lnk); }
        finally { File.Delete(lnk); }
    }

    private static byte[] MakeFile(byte[] link, bool knownCategoryFirst)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(2); w.Write(knownCategoryFirst ? 2 : 1); w.Write(0);   // version, categories, reserved
        if (knownCategoryFirst) { w.Write(1); w.Write(-1); w.Write(0xBABFFBABu); }
        w.Write(2); w.Write(1);                                         // tasks, one entry
        w.Write(ShellLinkClsid.ToByteArray());
        w.Write(link);
        w.Write(0xBABFFBABu);
        return ms.ToArray();
    }

    [Fact]
    public void CustomDestinations_ReadsTasks_AfterAKnownCategory()
    {
        string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        var links = JumpListService.ParseCustomDestinations(MakeFile(MakeLinkBytes(notepad, "/x", "New note"), knownCategoryFirst: true));

        var t = Assert.Single(links);
        Assert.Equal("New note", t.Title);
        Assert.Equal(notepad, t.Path, ignoreCase: true);
        Assert.Equal("/x", t.Arguments);
    }

    [Fact]
    public void CustomDestinations_JunkOrTruncated_GivesWhatItCan_NeverThrows()
    {
        Assert.Empty(JumpListService.ParseCustomDestinations(new byte[] { 1, 2, 3 }));
        Assert.Empty(JumpListService.ParseCustomDestinations(new byte[64]));
        string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        var full = MakeFile(MakeLinkBytes(notepad, "", "x"), knownCategoryFirst: false);
        Assert.Empty(JumpListService.ParseCustomDestinations(full[..40])); // cut inside the link
    }

    [Fact]
    public void JumpItem_TasksAreProgramsOnly()
    {
        Assert.True(new JumpItem("New window", @"C:\a\chrome.EXE", "--new").IsTask);
        Assert.False(new JumpItem("Report", @"C:\docs\report.docx", null).IsTask);
    }

    [Fact]
    public void JumpListPins_MatchAppTargetsIgnoringCase_AndDropEmptyLists()
    {
        var c = JsonSerializer.Deserialize<AppConfig>(
            "{\"jumpListPins\":{\"C:\\\\Word.lnk\":[{\"name\":\"a\",\"path\":\"C:\\\\a.docx\"}],\"C:\\\\Empty.lnk\":[]}}", ConfigService.Json)!;
        ConfigService.Sanitize(c);

        Assert.True(c.JumpListPins.ContainsKey(@"c:\word.lnk"));
        Assert.False(c.JumpListPins.ContainsKey(@"C:\Empty.lnk"));
        Assert.True(new AppConfig().ShowJumpLists);
    }
}
