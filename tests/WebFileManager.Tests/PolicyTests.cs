using System.Text;
using WebFileManager.Services;

namespace WebFileManager.Tests;

public class PolicyTests
{
    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("A.PDF", true)]
    [InlineData("x.zip", true)]
    [InlineData("x.svg", false)]
    [InlineData("x.html", false)]
    [InlineData("x.htm", false)]
    [InlineData("x.js", false)]
    [InlineData("web.config", false)]
    [InlineData(".htaccess", false)]
    [InlineData("x.tiff", false)]
    [InlineData("noextension", false)]
    public void FileTypePolicy_IsAllowed(string name, bool expected) => Assert.Equal(expected, FileTypePolicy.IsAllowed(name));

    [Theory]
    [InlineData("a.txt", true)]
    [InlineData("a.json", true)]
    [InlineData("a.md", true)]
    [InlineData("a.html", false)]
    [InlineData("a.js", false)]
    public void FileTypePolicy_IsEditableText(string name, bool expected) => Assert.Equal(expected, FileTypePolicy.IsEditableText(name));

    [Theory]
    [InlineData("ok.jpg", true)]
    [InlineData("Žluťoučký kůň.png", true)]
    [InlineData("..", false)]
    [InlineData(".", false)]
    [InlineData("", false)]
    [InlineData("a:b", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("x.", false)]
    [InlineData("x ", false)]
    [InlineData("nul", false)]
    [InlineData("com1.txt", false)]
    [InlineData("a\u0001b", false)]
    public void FileNameRules_IsValid(string name, bool expected) => Assert.Equal(expected, FileNameRules.IsValid(name));

    [Fact]
    public void ContentSniffing()
    {
        Assert.True(FileTypePolicy.ContentMatchesExtension("a.jpg", [0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.True(FileTypePolicy.ContentMatchesExtension("a.gif", "GIF89a.."u8));
        Assert.False(FileTypePolicy.ContentMatchesExtension("a.png", Encoding.ASCII.GetBytes("<svg onload=alert(1)>")));
        Assert.True(FileTypePolicy.ContentMatchesExtension("a.pdf", "anything"u8));
    }

    [Fact]
    public void Roots_DotDot_IsRefusedAtStartup()
    {
        Assert.Throws<InvalidOperationException>(() => FileManagerRoots.All([new FileManagerRoot("media/../..")]));
    }
}
