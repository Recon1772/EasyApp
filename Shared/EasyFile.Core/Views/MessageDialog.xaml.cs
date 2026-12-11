using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace EasyFile.Views;

/// <summary>
/// The one Nothing-styled dialog used for confirmations, info, choices and text input.
/// Destructive dialogs focus Cancel so a stray Enter never deletes anything.
/// </summary>
public partial class MessageDialog : Window
{
    private Func<string, string?>? _validate;
    public int Result { get; private set; } = -1;
    public string InputText => InputBox.Text;
    public bool IsChecked => Check.IsChecked == true;

    public MessageDialog()
    {
        FilesHost.UseTheme(this);
        InitializeComponent();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not TextBox) try { DragMove(); } catch { } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Result = -1; DialogResult = false; } };
    }

    /// <param name="buttons">Captions; index 0 is the primary action.</param>
    /// <param name="destructive">Index of a button to paint red (and not focus), or -1.</param>
    public void Setup(string title, string message, string[] buttons, int destructive = -1, int cancelIndex = -1, string? detail = null, bool showDot = false)
    {
        TitleText.Text = title;
        MessageText.Text = message;
        MessageText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        if (detail != null) { DetailBox.Visibility = Visibility.Visible; DetailText.Text = detail; }
        Dot.Visibility = destructive >= 0 || showDot ? Visibility.Visible : Visibility.Collapsed;
        Button? focus = null;
        // Display order: secondary buttons first, primary last (right-most), like Windows.
        for (int i = buttons.Length - 1; i >= 0; i--)
        {
            int idx = i;
            var b = new Button
            {
                Content = buttons[i],
                Margin = new Thickness(10, 0, 0, 0),
                Style = (Style)FindResource(i == destructive ? "DangerButton" : i == 0 ? "PrimaryButton" : "OutlineButton"),
            };
            if (i == cancelIndex) b.IsCancel = true;
            b.Click += (_, _) => Finish(idx);
            Buttons.Children.Insert(0, b);
            if (destructive >= 0 ? i == cancelIndex : i == 0) focus = b;
        }
        Loaded += (_, _) =>
        {
            if (InputBox.Visibility == Visibility.Visible) InputBox.Focus();
            else focus?.Focus();
        };
    }

    public void SetupInput(string initial, bool selectStem, Func<string, string?>? validate)
    {
        _validate = validate;
        InputBox.Visibility = Visibility.Visible;
        InputBox.Text = initial;
        InputBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Finish(0); } };
        InputBox.TextChanged += (_, _) => InputError.Visibility = Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            int dot = initial.LastIndexOf('.');
            if (selectStem && dot > 0) InputBox.Select(0, dot); else InputBox.SelectAll();
        };
    }

    public void SetupCheck(string text, bool initial)
    {
        Check.Visibility = Visibility.Visible;
        Check.Content = text;
        Check.IsChecked = initial;
    }

    private void Finish(int idx)
    {
        if (idx == 0 && _validate != null && InputBox.Visibility == Visibility.Visible)
        {
            string? err = _validate(InputBox.Text);
            if (err != null) { InputError.Visibility = Visibility.Visible; EasyApp.Theme.Announcer.Say(InputError, err); return; }
        }
        Result = idx;
        DialogResult = true;
    }
}

public static class Dialogs
{
    public static Window? Owner => FilesHost.Windows.FirstOrDefault(w => w.IsActive) ?? FilesHost.MainWin;

    private static MessageDialog Make(Window? owner)
    {
        var d = new MessageDialog();
        owner ??= Owner;
        if (owner != null && owner.IsVisible && owner != d) d.Owner = owner;
        else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return d;
    }

    public static bool Confirm(Window? owner, string title, string message, string confirm = "OK", bool destructive = false, string? detail = null)
    {
        var d = Make(owner);
        d.Setup(title, message, new[] { confirm, "Cancel" }, destructive ? 0 : -1, 1, detail);
        return d.ShowDialog() == true && d.Result == 0;
    }

    public static (bool Ok, bool Checked) ConfirmWithCheck(Window? owner, string title, string message, string confirm, string check, bool destructive = false)
    {
        var d = Make(owner);
        d.Setup(title, message, new[] { confirm, "Cancel" }, destructive ? 0 : -1, 1);
        d.SetupCheck(check, false);
        bool ok = d.ShowDialog() == true && d.Result == 0;
        return (ok, d.IsChecked);
    }

    public static void Info(Window? owner, string title, string message, string? detail = null, bool error = false)
    {
        var d = Make(owner);
        d.Setup(title, message, new[] { "OK" }, -1, 0, detail, showDot: error);
        d.ShowDialog();
    }

    public static string? Input(Window? owner, string title, string prompt, string initial = "", bool selectStem = false, Func<string, string?>? validate = null, string ok = "OK")
    {
        var d = Make(owner);
        d.Setup(title, prompt, new[] { ok, "Cancel" }, -1, 1);
        d.SetupInput(initial, selectStem, validate);
        return d.ShowDialog() == true && d.Result == 0 ? d.InputText : null;
    }

    /// <summary>Returns the index of the chosen button, or -1 when closed.</summary>
    public static int Choose(Window? owner, string title, string message, string[] buttons, int destructive = -1, string? detail = null)
    {
        var d = Make(owner);
        d.Setup(title, message, buttons, destructive, buttons.Length - 1, detail, showDot: destructive >= 0);
        return d.ShowDialog() == true ? d.Result : -1;
    }
}
