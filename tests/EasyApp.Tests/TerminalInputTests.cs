using EasyFile.Views;

namespace EasyApp.Tests;

public class TerminalInputTests
{
    [Fact]
    public void FocusReports_AreNotTyping() =>
        Assert.Equal((false, false), TerminalBar.ClassifyInput("\x1b[I\x1b[O"));

    [Fact]
    public void Win32Enter_IsEnter() =>
        Assert.Equal((true, false), TerminalBar.ClassifyInput("\x1b[13;28;13;1;0;1_\x1b[13;28;13;0;0;1_"));

    [Fact]
    public void Win32Letter_IsTyping_KeyUpAndShiftAreNot()
    {
        Assert.Equal((false, true), TerminalBar.ClassifyInput("\x1b[65;30;97;1;0;1_"));
        Assert.Equal((false, false), TerminalBar.ClassifyInput("\x1b[65;30;97;0;0;1_"));
        Assert.Equal((false, false), TerminalBar.ClassifyInput("\x1b[16;42;0;1;16;1_"));
    }

    [Fact]
    public void PlainText_AndCommandFromPane()
    {
        Assert.Equal((false, true), TerminalBar.ClassifyInput("dir"));
        Assert.Equal((true, false), TerminalBar.ClassifyInput("cd /d \"C:\\x\"\r"));
    }
}
