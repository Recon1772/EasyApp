using System.Windows;
using System.Windows.Media;

namespace EasyApp.Theme;

/// <summary>
/// Corner radius scale shared by both apps. XAML: CornerRadius="{x:Static nt:Radius.Control}".
/// Window and dialog frames use the CardCornerRadius resource instead (16, EasyStart 20).
/// Shape radii (scrollbar thumbs, dots, round toggle tracks) stay as half the element's height.
/// </summary>
public static class Radius
{
    /// <summary>Menu items, chips, tags, small images.</summary>
    public static readonly CornerRadius Small = new(8);
    /// <summary>Buttons, text boxes, list rows, nav items.</summary>
    public static readonly CornerRadius Control = new(10);
    /// <summary>Menus, popups, tiles, cards inside a window.</summary>
    public static readonly CornerRadius Panel = new(12);
    /// <summary>Large panels inside a window (search card, file pane frame).</summary>
    public static readonly CornerRadius Large = new(16);
}

/// <summary>Fonts for code-built controls; XAML uses the matching Theme.xaml resources.</summary>
public static class ThemeFonts
{
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
}
