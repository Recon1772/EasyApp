using EasyApp.Common;
using EasyFile.Services;
using EasyStart.Services;
using EasyStart.Views;

namespace EasyApp.Tests;

/// <summary>The command line and easystart:// / easyfile:// links.</summary>
public class CommandLineTests
{
    [Theory]
    [InlineData(new[] { "action", "theme.dark" }, ExternalKind.Action, "theme.dark", false)]
    [InlineData(new[] { "workspace", "Thesis" }, ExternalKind.Workspace, "Thesis", false)]
    [InlineData(new[] { "SEARCH", "notes" }, ExternalKind.Search, "notes", false)]
    [InlineData(new[] { "easystart://action/theme.dark" }, ExternalKind.Action, "theme.dark", true)]
    [InlineData(new[] { "easystart://workspace/Thesis%20draft" }, ExternalKind.Workspace, "Thesis draft", true)]
    [InlineData(new[] { "EasyStart://search/%E2%9C%93%20done/" }, ExternalKind.Search, "✓ done", true)]
    public void Requests_are_read_from_the_command_line_and_links(string[] args, ExternalKind kind, string value, bool link)
    {
        var r = ExternalRequest.Parse(args);
        Assert.Equal(new ExternalRequest(kind, value, link), r);
        Assert.Equal(r, ExternalRequest.FromMessage(r!.ToMessage())); // through the pipe to the running copy
    }

    [Theory]
    [InlineData("")]
    [InlineData("--show")]
    [InlineData("action")]
    [InlineData("action|")]
    [InlineData("run|x")]
    [InlineData("action|a|b")]
    [InlineData("easystart://delete/everything")]
    [InlineData("easystart://action/")]
    [InlineData("easystart://action/a%0Ab")]
    [InlineData("easyfile://action/theme.dark")]
    public void Anything_else_is_not_a_request(string args) =>
        Assert.Null(ExternalRequest.Parse(args.Length == 0 ? Array.Empty<string>() : args.Split('|')));

    [Fact]
    public void Unknown_and_destructive_actions_are_refused_from_outside()
    {
        var safe = new Command { Id = "theme.dark", Title = "Dark", Category = "A", Execute = () => { } };
        var wipe = new Command { Id = "search.clearHistory", Title = "Clear", Category = "A", Execute = () => { }, Destructive = true };
        Assert.Null(MainWindow.ExternalProblem(safe, _ => null));
        Assert.Contains("no action", MainWindow.ExternalProblem(null, _ => null));
        Assert.Contains("without asking", MainWindow.ExternalProblem(wipe, _ => null));
    }

    [Theory]
    [InlineData(new[] { "C:\\Users" }, "C:\\Users")]
    [InlineData(new[] { "open", "C:\\Users", "D:\\" }, "C:\\Users|D:\\")]
    [InlineData(new[] { "--tray", "open", "C:\\Users" }, "C:\\Users")]
    [InlineData(new[] { "easyfile://open?path=C%3A%5CUsers%5CPublic" }, "C:\\Users\\Public")]
    [InlineData(new[] { "easyfile://open?path=C:/Program%20Files" }, "C:\\Program Files")]
    public void Files_opens_paths_and_local_links(string[] args, string expected)
    {
        Assert.Equal(expected.Split('|'), FilesCommandLine.Paths(args, out var problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("easyfile://open?path=%5C%5Cserver%5Cshare", "network shares")]
    [InlineData("easyfile://open?path=Users", "network shares")]
    [InlineData("easyfile://delete?path=C%3A%5C", "not a easyfile")]
    [InlineData("easyfile://open", "not a easyfile")]
    public void Files_refuses_other_links(string link, string expected)
    {
        Assert.Empty(FilesCommandLine.Paths(new[] { link }, out var problem));
        Assert.Contains(expected, problem);
    }

    [Theory]
    [InlineData(">whoami")]
    [InlineData("  > whoami")]
    [InlineData("%Morning")]
    [InlineData("kill chrome")]
    [InlineData("END teams")]
    [InlineData("!calc")] // a custom command-runner prefix
    public void Search_links_cant_stage_something_that_runs(string value)
    {
        Assert.NotNull(MainWindow.LinkSearchProblem(value, new[] { ">", "%", "!" }));
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("=2+2")]
    [InlineData("*bookmark")]
    [InlineData("killer whales")] // "kill" needs a space after it
    public void Search_links_can_open_ordinary_searches(string value)
    {
        Assert.Null(MainWindow.LinkSearchProblem(value, new[] { ">", "%", null, "" })); // no prefix set: ignored
    }

    [Fact]
    public void Logon_task_always_runs_with_normal_rights()
    {
        string xml = EasyStart.Services.StartupService.BuildXml(@"C:\Users\me\AppData\Local\EasyStart\EasyStart.exe");
        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml);
        Assert.DoesNotContain("HighestAvailable", xml);
    }
}
