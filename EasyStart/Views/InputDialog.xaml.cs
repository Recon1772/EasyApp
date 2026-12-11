using System.Windows;
using System.Windows.Input;

namespace EasyStart.Views;

/// <summary>Nothing-styled prompt for one or two lines of text (group names, web addresses).</summary>
public partial class InputDialog : Window
{
    /// <summary>Checks the answers; returns an error to show, or null to accept.</summary>
    private readonly Func<string, string, string?>? _validate;

    private InputDialog(string title, string label, string value, string okText, string? label2, string value2, Func<string, string, string?>? validate)
    {
        InitializeComponent();
        _validate = validate;
        TitleText.Text = title;
        Label1.Text = label;
        Field1.Text = value;
        OkButton.Content = okText;
        if (label2 != null)
        {
            Second.Visibility = Visibility.Visible;
            Label2.Text = label2;
            Field2.Text = value2;
        }
        Loaded += (_, _) => { Field1.Focus(); Field1.SelectAll(); };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.TextBox) DragMove(); };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_validate?.Invoke(Field1.Text, Field2.Text) is { } error)
        {
            ErrorText.Visibility = Visibility.Visible;
            EasyApp.Theme.Announcer.Say(ErrorText, error);
            Field1.Focus();
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Asks for one or two values; null when cancelled.</summary>
    public static (string First, string Second)? Ask(Window? owner, string title, string label, string value, string okText,
        string? label2 = null, string value2 = "", Func<string, string, string?>? validate = null)
    {
        var d = new InputDialog(title, label, value, okText, label2, value2, validate);
        if (owner != null && owner.IsVisible) d.Owner = owner; else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return d.ShowDialog() == true ? (d.Field1.Text.Trim(), d.Field2.Text.Trim()) : null;
    }
}
