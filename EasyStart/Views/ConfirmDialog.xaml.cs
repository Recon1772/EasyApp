using System.Windows;
using System.Windows.Input;

namespace EasyStart.Views;

/// <summary>Nothing-styled confirmation dialog. Every destructive action goes through this.</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string confirmText, bool destructive, bool infoOnly = false)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        if (destructive) ConfirmButton.Style = (Style)FindResource("DangerButton");
        else Dot.Visibility = Visibility.Collapsed;
        if (infoOnly) CancelButton.Visibility = Visibility.Collapsed;
        // Destructive dialogs default to Cancel so a stray Enter never shuts the PC down.
        Loaded += (_, _) => { if (destructive && !infoOnly) CancelButton.Focus(); else ConfirmButton.Focus(); };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    public string Message
    {
        get => MessageText.Text;
        set => MessageText.Text = value;
    }

    public bool ConfirmEnabled
    {
        get => ConfirmButton.IsEnabled;
        set => ConfirmButton.IsEnabled = value;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    public static bool Ask(Window? owner, string title, string message, string confirmText, bool destructive, string? cancelText = null, double width = 420)
    {
        var d = new ConfirmDialog(title, message, confirmText, destructive) { Width = width };
        if (cancelText != null) d.CancelButton.Content = cancelText;
        if (owner != null && owner.IsVisible) d.Owner = owner; else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return d.ShowDialog() == true;
    }

    public static void Info(Window? owner, string title, string message)
    {
        var d = new ConfirmDialog(title, message, "OK", destructive: false, infoOnly: true);
        if (owner != null && owner.IsVisible) d.Owner = owner; else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        d.ShowDialog();
    }
}
