using System.Windows;
using EasyFile.Core.Archives;
using EasyFile.Core.IO;
using EasyFile.Services;

namespace EasyFile.Views;

public partial class CreateArchiveDialog : Window
{
    private readonly string _dir;
    private readonly string? _otherDir;
    public string Destination { get; private set; } = "";
    public ArchiveFormat Format { get; private set; } = ArchiveFormat.Zip;
    public int Level => (int)LevelSlider.Value;

    public CreateArchiveDialog(IReadOnlyList<string> sources, string dir, string? otherDir)
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        ThemeService.ApplyTitleBar(this);
        _dir = dir;
        _otherDir = otherDir;
        WhatText.Text = sources.Count == 1 ? Path.GetFileName(sources[0].TrimEnd('\\')) : $"{sources.Count} items";
        NameBox.Text = sources.Count == 1 ? Path.GetFileNameWithoutExtension(sources[0].TrimEnd('\\')) : Path.GetFileName(dir.TrimEnd('\\')) is { Length: > 0 } n ? n : "archive";
        ToOther.IsEnabled = otherDir != null;
        Fmt_Changed(this, new RoutedEventArgs());
        Level_Changed(this, new RoutedPropertyChangedEventArgs<double>(0, 6));
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private string Ext => Format switch { ArchiveFormat.SevenZip => ".7z", ArchiveFormat.TarGz => ".tar.gz", _ => ".zip" };

    private void Fmt_Changed(object sender, RoutedEventArgs e)
    {
        if (FmtNote == null) return;
        Format = Fmt7z.IsChecked == true ? ArchiveFormat.SevenZip : FmtTgz.IsChecked == true ? ArchiveFormat.TarGz : ArchiveFormat.Zip;
        FmtNote.Text = Format switch
        {
            ArchiveFormat.SevenZip => ArchiveService.TarExe != null ? "LZMA2, written by the tar.exe built into Windows. Progress is shown as busy, not a percentage." : "Not available: needs Windows' tar.exe.",
            ArchiveFormat.TarGz => "Best for sharing with Linux and macOS.",
            _ => "Opens everywhere. Files can be added later.",
        };
    }

    private void Level_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LevelText != null && LevelSlider != null) LevelText.Text = ((int)LevelSlider.Value).ToString();
    }

    private void Create_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (!name.EndsWith(Ext, StringComparison.OrdinalIgnoreCase)) name += Ext;
        if (!PathParser.IsValidFileName(name, out var err)) { Show(err); return; }
        string dir = ToOther.IsChecked == true && _otherDir != null ? _otherDir : _dir;
        string dest = Path.Combine(dir, name);
        if (File.Exists(dest)) { Show("A file with that name already exists."); return; }
        if (Format == ArchiveFormat.SevenZip && ArchiveService.TarExe == null) { Show("7z creation is not available on this PC."); return; }
        Destination = dest;
        DialogResult = true;
    }

    private void Show(string msg) { ErrorText.Visibility = Visibility.Visible; EasyApp.Theme.Announcer.Say(ErrorText, msg); }
}
