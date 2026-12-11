using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using EasyApp.Theme;

namespace EasyApp.Tests;

/// <summary>Screen reader names and roles (Shared/EasyApp.Theme/Accessibility.cs and the theme styles).</summary>
public class AccessibilityTests
{
    private static void OnSta(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error != null) throw error;
    }

    [Fact]
    public void Name_PrefersTooltip_AndSkipsIconGlyphs() => OnSta(() =>
    {
        Assert.Equal("Close tab", AccessibleName.For("Close tab", ""));
        Assert.Equal("", AccessibleName.For(null, ""));
        Assert.Equal("Back", AccessibleName.For(null, "Back"));
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = "" });
        panel.Children.Add(new TextBlock { Text = "All apps" });
        panel.Children.Add(new TextBlock { Text = "hint text" });
        Assert.Equal("All apps", AccessibleName.For(null, panel));
        Assert.True(AccessibleName.IsGlyph("  "));
        Assert.False(AccessibleName.IsGlyph("A"));
    });

    [Theory]
    [InlineData("USER NAME", "User name")]
    [InlineData("KEY PASSPHRASE (IF THE KEY HAS ONE)", "Key passphrase (if the key has one)")]
    [InlineData("Encryption (FTP)", "Encryption (FTP)")] // mixed case is kept as written
    public void Label_TurnsCapsHeadersIntoSentenceCase(string header, string expected) => OnSta(() =>
    {
        var box = new TextBox();
        AccessibleName.Label(box, header);
        Assert.Equal(expected, AutomationProperties.GetName(box));
    });

    [Fact]
    public void AccessibleBorder_IsANamedButton_ThatInvokesWithEnter() => OnSta(() =>
    {
        var b = new AccessibleBorder { Focusable = true, ToolTip = "Pin a folder", Child = new TextBlock { Text = "" } };
        Key? got = null;
        b.KeyDown += (_, e) => got = e.Key;
        var w = new Window { Content = b, Width = 200, Height = 100, ShowInTaskbar = false, Left = -10000, Top = -10000, ShowActivated = false };
        w.Show();
        try
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(b);
            Assert.Equal(AutomationControlType.Button, peer.GetAutomationControlType());
            Assert.Equal("Pin a folder", peer.GetName());
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            Assert.Equal(Key.Enter, got);

            var item = new AccessibleBorder { Role = AutomationControlType.ListItem };
            AutomationProperties.SetName(item, "Downloads");
            var itemPeer = UIElementAutomationPeer.CreatePeerForElement(item);
            Assert.Equal(AutomationControlType.ListItem, itemPeer.GetAutomationControlType());
            Assert.Equal("Downloads", itemPeer.GetName());

            // Widget cards: a named group, not something to activate.
            var group = new AccessibleBorder { Role = AutomationControlType.Group };
            AutomationProperties.SetName(group, "Calendar");
            var groupPeer = UIElementAutomationPeer.CreatePeerForElement(group);
            Assert.Equal(AutomationControlType.Group, groupPeer.GetAutomationControlType());
            Assert.Equal("Calendar", groupPeer.GetName());
            Assert.Null(groupPeer.GetPattern(PatternInterface.Invoke));
        }
        finally { w.Close(); }
    });

    [Fact]
    public void ThemeStyles_NameIconButtonsFromTheirTooltip() => OnSta(() =>
    {
        // Own copy: the shared FilesHost.Resources belongs to whichever test thread loaded it first.
        var res = new System.Windows.ResourceDictionary { Source = new Uri("/EasyFile.Core;component/Themes/Styles.xaml", UriKind.Relative) };
        var icon = new Button { Style = (Style)res["GhostButton"], Content = "", ToolTip = "Close tab (Ctrl+W)" };
        var text = new Button { Style = (Style)res["GhostButton"], Content = "Clear finished" };
        var toggle = new CheckBox { Style = (Style)res["Toggle"], Content = new StackPanel { Children = { new TextBlock { Text = "Reduce motion" }, new TextBlock { Text = "hint" } } } };
        var host = new StackPanel { Children = { icon, text, toggle } };
        host.Resources.MergedDictionaries.Add(res);
        host.Measure(new Size(400, 400));
        Assert.Equal("Close tab (Ctrl+W)", AutomationProperties.GetName(icon));
        Assert.Equal("Clear finished", AutomationProperties.GetName(text));
        Assert.Equal("Reduce motion", AutomationProperties.GetName(toggle));
    });
}
