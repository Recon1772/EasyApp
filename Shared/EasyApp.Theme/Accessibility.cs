using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace EasyApp.Theme;

/// <summary>
/// A clickable Border (tile, chip, card) that screen readers see as a button or list item with a
/// name, and can activate: Invoke sends the element the same Enter key the keyboard would.
/// </summary>
public class AccessibleBorder : Border
{
    public static readonly DependencyProperty RoleProperty =
        DependencyProperty.Register(nameof(Role), typeof(AutomationControlType), typeof(AccessibleBorder), new PropertyMetadata(AutomationControlType.Button));

    /// <summary>Button (default), ListItem, TabItem, or Group (a named container that is not activated).</summary>
    public AutomationControlType Role { get => (AutomationControlType)GetValue(RoleProperty); set => SetValue(RoleProperty, value); }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    /// <summary>What Narrator's "activate" does: the element's own Enter handling.</summary>
    internal void Activate()
    {
        if (PresentationSource.FromVisual(this) is not { } source) return;
        RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
    }

    private sealed class Peer : FrameworkElementAutomationPeer, IInvokeProvider
    {
        public Peer(AccessibleBorder owner) : base(owner) { }
        private AccessibleBorder B => (AccessibleBorder)Owner;

        protected override AutomationControlType GetAutomationControlTypeCore() => B.Role;
        protected override string GetClassNameCore() => B.Role.ToString();

        /// <summary>A Group only holds other elements; everything else can be activated.</summary>
        private bool CanInvoke => B.Role != AutomationControlType.Group;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;

        protected override string GetNameCore()
        {
            string n = base.GetNameCore();
            return n.Length > 0 ? n : AccessibleName.For(B.ToolTip, B.Child);
        }

        public override object? GetPattern(PatternInterface p) => p == PatternInterface.Invoke && CanInvoke ? this : base.GetPattern(p);

        public void Invoke()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            B.Activate();
        }
    }
}

/// <summary>
/// Accessible name for a button-like control: its tooltip, else its visible text. Icon-font
/// glyphs (private-use characters) are skipped, so an icon-only button is never read as "".
/// In XAML: a MultiBinding of ToolTip and Content with <see cref="AccessibleNameConverter"/>.
/// </summary>
public static class AccessibleName
{
    public static string For(object? toolTip, object? content)
    {
        string tip = Text(toolTip);
        return tip.Length > 0 ? tip : Text(content);
    }

    /// <summary>The first readable text in a value: a string, a TextBlock, or the first one inside a panel/decorator.</summary>
    public static string Text(object? v) => v switch
    {
        string s => IsGlyph(s) ? "" : s.Trim(),
        TextBlock t => IsGlyph(t.Text) ? "" : t.Text.Trim(),
        AccessText a => a.Text.Replace("_", "").Trim(),
        ContentControl c when c is not Window => Text(c.Content),
        Decorator d => Text(d.Child),
        Panel p => p.Children.Cast<object>().Select(Text).FirstOrDefault(s => s.Length > 0) ?? "",
        _ => "",
    };

    /// <summary>
    /// Names a field in code from its on-screen label. All-caps section headers ("USER NAME") become
    /// sentence case ("User name") so screen readers don't spell them out.
    /// </summary>
    public static void Label(DependencyObject field, string label)
    {
        string t = label.Trim();
        if (t.Length > 1 && t == t.ToUpperInvariant()) t = t[0] + t[1..].ToLowerInvariant();
        AutomationProperties.SetName(field, t);
    }

    /// <summary>True for empty text or text made only of icon-font characters (Segoe Fluent/MDL2 use U+E000–U+F8FF).</summary>
    public static bool IsGlyph(string? s) =>
        string.IsNullOrWhiteSpace(s) || s.All(ch => char.IsWhiteSpace(ch) || (ch >= '' && ch <= ''));
}

/// <summary>values[0] = ToolTip, values[1] = Content → <see cref="AccessibleName.For"/>.</summary>
public sealed class AccessibleNameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        AccessibleName.For(values.Length > 0 ? values[0] : null, values.Length > 1 ? values[1] : null);

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Speaks a short message through a screen reader via a polite live region (a tiny, invisible TextBlock).</summary>
public static class Announcer
{
    public static void Say(TextBlock live, string text)
    {
        if (live.Text == text) live.Text = "";
        live.Text = text;
        var peer = UIElementAutomationPeer.FromElement(live) ?? UIElementAutomationPeer.CreatePeerForElement(live);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
