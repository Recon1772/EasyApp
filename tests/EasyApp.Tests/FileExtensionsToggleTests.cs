using EasyFile.ViewModels;

namespace EasyApp.Tests;

public class FileExtensionsToggleTests
{
    [Theory]
    [InlineData("report.pdf", "report")]
    [InlineData("archive.tar.gz", "archive.tar")]
    [InlineData(".gitignore", ".gitignore")]
    [InlineData("README", "README")]
    [InlineData("trailing.", "trailing.")]
    public void Hidden_extensions_drop_only_the_last_one(string name, string shown) =>
        Assert.Equal(shown, FileItem.NameShown(name, isContainer: false, showExtensions: false));

    [Fact]
    public void Folders_and_shown_extensions_keep_the_full_name()
    {
        Assert.Equal("v1.2", FileItem.NameShown("v1.2", isContainer: true, showExtensions: false));
        Assert.Equal("report.pdf", FileItem.NameShown("report.pdf", isContainer: false, showExtensions: true));
    }
}
