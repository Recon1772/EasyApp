using Microsoft.Win32;
using EasyFile.Core.IO;

namespace EasyApp.Tests;

/// <summary>Libraries, the New file types (ShellNew) and the names EasyFile suggests for them.</summary>
public sealed class ShellPlacesTests : IDisposable
{
    private readonly string _root = @"Software\EasyAppTests\ShellNew-" + Guid.NewGuid().ToString("N");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nf-shellnew-" + Guid.NewGuid().ToString("N"));

    public ShellPlacesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void A_library_file_gives_its_locations_and_save_folder()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <libraryDescription xmlns="http://schemas.microsoft.com/windows/2009/library">
              <name>@shell32.dll,-34575</name>
              <isLibraryPinned>true</isLibraryPinned>
              <searchConnectorDescriptionList>
                <searchConnectorDescription>
                  <isDefaultNonOwnerSaveLocation>true</isDefaultNonOwnerSaveLocation>
                  <simpleLocation><url>knownfolder:{ED4824AF-DCE4-45A8-81E2-FC7965083634}</url></simpleLocation>
                </searchConnectorDescription>
                <searchConnectorDescription>
                  <isDefaultSaveLocation>true</isDefaultSaveLocation>
                  <simpleLocation><url>D:\Papers</url></simpleLocation>
                </searchConnectorDescription>
              </searchConnectorDescriptionList>
            </libraryDescription>
            """;
        var (name, urls, def) = ShellPlaces.ParseLibrary(xml);
        Assert.Equal("@shell32.dll,-34575", name);
        Assert.Equal(new[] { "knownfolder:{ED4824AF-DCE4-45A8-81E2-FC7965083634}", @"D:\Papers" }, urls);
        Assert.Equal(1, def);
        Assert.Equal(@"D:\Papers", ShellPlaces.ResolveLocation(urls[1]));
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), ShellPlaces.ResolveLocation(urls[0]));
        Assert.Null(ShellPlaces.ResolveLocation("relative\\path"));
    }

    [Fact]
    public void New_types_are_read_from_ShellNew_and_command_ones_are_skipped()
    {
        string template = Path.Combine(_dir, "tpl.abc");
        File.WriteAllText(template, "template!");
        using (var r = Registry.CurrentUser.CreateSubKey(_root))
        {
            using (var k = r.CreateSubKey(@".empt\ShellNew")) k.SetValue("NullFile", "");
            using (var k = r.CreateSubKey(".bin1")) k.SetValue(null, "Bin.File");
            using (var k = r.CreateSubKey(@".bin1\Bin.File\ShellNew")) k.SetValue("Data", new byte[] { 1, 2, 3 }, RegistryValueKind.Binary);
            using (var k = r.CreateSubKey("Bin.File")) k.SetValue(null, "Binary thing");
            using (var k = r.CreateSubKey(@".abc\ShellNew")) k.SetValue("FileName", template);
            using (var k = r.CreateSubKey(@".gone\ShellNew")) k.SetValue("FileName", Path.Combine(_dir, "missing.gone"));
            using (var k = r.CreateSubKey(@".lnk\ShellNew")) k.SetValue("Command", "rundll32 appwiz.cpl,NewLinkHere %1");
            using (var k = r.CreateSubKey(@".cmd1\ShellNew")) k.SetValue("Command", "something.exe");
            r.CreateSubKey("NotAnExtension\\ShellNew").SetValue("NullFile", "");
        }
        using var root = Registry.CurrentUser.OpenSubKey(_root)!;

        var types = ShellPlaces.ReadNewTypes(root);

        Assert.Equal(new[] { ".abc", ".bin1", ".empt" }, types.Select(t => t.Extension).OrderBy(e => e));
        var bin = types.Single(t => t.Extension == ".bin1");
        Assert.Equal("Binary thing", bin.Name);
        Assert.Equal(ShellNewKind.Data, bin.Kind);

        foreach (var t in types)
        {
            string path = Path.Combine(_dir, ShellPlaces.SuggestedName(t));
            ShellPlaces.Create(t, path);
            Assert.Throws<IOException>(() => ShellPlaces.Create(t, path)); // never overwrites
        }
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(_dir, "New Binary thing.bin1")));
        Assert.Equal("template!", File.ReadAllText(Path.Combine(_dir, "New ABC file.abc")));
        Assert.Equal(0, new FileInfo(Path.Combine(_dir, "New EMPT file.empt")).Length);
    }

    [Fact]
    public void Suggested_names_drop_characters_Windows_forbids() =>
        Assert.Equal("New Report A B.rpt", ShellPlaces.SuggestedName(new ShellNewType(".rpt", "Report A/B", ShellNewKind.Empty)));
}
