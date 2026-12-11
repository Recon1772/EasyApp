using System.Windows;
using System.Windows.Controls;

namespace EasyStart.IconStudio;

/// <summary>
/// A message with a scrollable body (for long lists of targets) and one to three buttons.
/// Colours and button styles come from EasyStart's theme resources.
/// </summary>
public static class ReportDialog
{
    /// <summary>Shows the dialog; returns the index of the button pressed, or -1 if it was closed.</summary>
    public static int Show(Window? owner, string title, string text, params string[] buttons)
    {
        if (buttons.Length == 0) buttons = new[] { "OK" };
        var window = new Window
        {
            Title = title,
            Width = 600,
            Height = 460,
            MinWidth = 380,
            MinHeight = 240,
            ShowInTaskbar = owner == null,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        if (owner != null) window.Owner = owner;
        window.SetResourceReference(Window.BackgroundProperty, "SolidBgBrush");
        window.SetResourceReference(Window.ForegroundProperty, "FgBrush");

        var body = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10),
            FontSize = 13,
        };
        body.SetResourceReference(Control.BackgroundProperty, "CardBrush");
        body.SetResourceReference(Control.ForegroundProperty, "FgBrush");

        int pressed = -1;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            var button = new Button { Content = buttons[i], MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsDefault = i == 0, IsCancel = i == buttons.Length - 1 };
            button.SetResourceReference(FrameworkElement.StyleProperty, i == 0 ? "PrimaryButton" : "OutlineButton");
            button.Click += (_, _) => { pressed = index; window.Close(); };
            row.Children.Add(button);
        }

        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(row, Dock.Bottom);
        layout.Children.Add(row);
        layout.Children.Add(body);
        window.Content = layout;
        window.ShowDialog();
        return pressed;
    }
}
