using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using EasyFile.Core.IO;
using EasyFile.Core.Search;
using EasyFile.Services;

namespace EasyFile.Views;

public partial class SearchDialog : Window
{
    private static SearchOptions? _last;
    public SearchOptions? Options { get; private set; }
    public bool InNewTab => NewTab.IsChecked == true;

    public SearchDialog(string root)
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        ThemeService.ApplyTitleBar(this);
        RootBox.Text = root;
        if (_last != null)
        {
            NameBox.Text = _last.NamePattern;
            NameRegex.IsChecked = _last.NameIsRegex;
            MatchCase.IsChecked = _last.MatchCase;
            ContentBox.Text = _last.ContentText;
            ContentRegex.IsChecked = _last.ContentIsRegex;
            ContentFilter.Text = _last.ContentFileFilter;
            Hidden.IsChecked = _last.IncludeHidden;
        }
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    public static long? ParseSize(string s)
    {
        s = s.Trim().ToUpperInvariant().Replace(" ", "");
        if (s.Length == 0) return null;
        var m = Regex.Match(s, @"^(\d+(?:\.\d+)?)(B|K|KB|M|MB|G|GB|T|TB)?$");
        if (!m.Success) throw new FormatException($"\"{s}\" is not a size (try 500KB or 2GB).");
        double v = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        string u = m.Groups[2].Value;
        double mult = u.StartsWith("K") ? 1024 : u.StartsWith("M") ? 1024 * 1024 : u.StartsWith("G") ? 1024d * 1024 * 1024 : u.StartsWith("T") ? 1024d * 1024 * 1024 * 1024 : 1;
        return (long)(v * mult);
    }

    private static DateTime? ParseDate(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return null;
        if (DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out var d)) return d;
        throw new FormatException($"\"{s}\" is not a date (try 2024-01-31).");
    }

    private void Search_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var root = PathParser.Parse(RootBox.Text);
            if (!root.IsValid || !Directory.Exists(root.Path)) throw new FormatException("The folder to search does not exist.");
            if (NameRegex.IsChecked == true) _ = new Regex(NameBox.Text);
            if (ContentRegex.IsChecked == true && ContentBox.Text.Length > 0) _ = new Regex(ContentBox.Text);
            Options = new SearchOptions
            {
                Root = root.Path,
                NamePattern = NameBox.Text.Trim().Length == 0 ? "*" : NameBox.Text.Trim(),
                NameIsRegex = NameRegex.IsChecked == true,
                MatchCase = MatchCase.IsChecked == true,
                ContentText = ContentBox.Text,
                ContentIsRegex = ContentRegex.IsChecked == true,
                ContentFileFilter = ContentFilter.Text.Trim(),
                MinSize = ParseSize(MinSize.Text),
                MaxSize = ParseSize(MaxSize.Text),
                ModifiedAfter = ParseDate(After.Text),
                ModifiedBefore = ParseDate(Before.Text) is DateTime b ? b.Date.AddDays(1).AddTicks(-1) : null,
                IncludeHidden = Hidden.IsChecked == true,
                IncludeFolders = Folders.IsChecked == true,
                Recursive = Recursive.IsChecked == true,
            };
            _last = Options;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
