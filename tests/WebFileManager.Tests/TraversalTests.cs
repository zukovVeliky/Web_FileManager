using WebFileManager.Services;

namespace WebFileManager.Tests;

/// <summary>Nothing outside the chosen root may be read, written or deleted, whatever the client sends.</summary>
public class TraversalTests : IDisposable
{
    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    public async Task DeleteMultiple_DotNames_DoNotEscapeRoot(string name)
    {
        var svc = _env.Service();
        Directory.CreateDirectory(_env.Default("keep"));

        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.DeleteMultipleAsync("", [], [name]));

        Assert.True(File.Exists(Path.Combine(_env.WebRoot, "media", "other", "secret.txt")));
        Assert.True(Directory.Exists(_env.Default("keep")));
    }

    [Fact]
    public async Task Copy_DotDotDirectory_IsRefused()
    {
        var svc = _env.Service();
        Directory.CreateDirectory(_env.Default("target"));

        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.CopyAsync("", "target", [], [".."], move: true));

        Assert.True(File.Exists(Path.Combine(_env.WebRoot, "media", "other", "secret.txt")));
    }

    [Fact]
    public async Task Zip_DotDotDirectory_IsRefused()
    {
        var svc = _env.Service();
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.CreateZipAsync("", [], [".."]));
    }

    [Fact]
    public async Task CopyDirectoryIntoItsOwnSubfolder_IsRefused()
    {
        var svc = _env.Service();
        Directory.CreateDirectory(_env.Default("a", "b"));
        File.WriteAllText(_env.Default("a", "f.txt"), "x");

        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.CopyAsync("", "a/b", [], ["a"], move: false));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.CopyAsync("", "a/b", [], ["a"], move: true));

        Assert.True(File.Exists(_env.Default("a", "f.txt")));
        Assert.False(Directory.Exists(_env.Default("a", "b", "a")));
    }

    [Theory]
    [InlineData("../other")]
    [InlineData("a/../../other")]
    [InlineData("..\\other")]
    public async Task List_PathOutsideRoot_IsRefused(string path)
    {
        var svc = _env.Service();
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.ListAsync(path));
    }

    [Theory]
    [InlineData("media/soubory/../..")]
    [InlineData("..")]
    [InlineData("../..")]
    public async Task Root_OutsideAllowedFolders_IsRefusedForWrite(string root)
    {
        var svc = _env.Service();
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.CreateFolderAsync("", "x", root));
    }

    [Fact]
    public async Task Root_Lib_IsReadOnly()
    {
        var svc = _env.Service();
        var entries = await svc.ListAsync("", "lib");
        Assert.Contains(entries, e => e.Name == "x");
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.CreateFolderAsync("", "y", "lib"));
    }

    [Fact]
    public async Task List_ReadOnlyRoot_DoesNotCreateFolders()
    {
        var svc = _env.Service();
        await svc.ListAsync("does-not-exist", "lib");
        Assert.False(Directory.Exists(Path.Combine(_env.WebRoot, "lib", "does-not-exist")));
    }

    [Fact]
    public async Task DeleteRootFolder_IsRefused()
    {
        var svc = _env.Service();
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.DeleteAsync("", true));
        Assert.True(Directory.Exists(_env.DefaultRoot));
    }

    [Fact]
    public async Task DeleteSubfolder_DeletesOnlySubfolder()
    {
        var svc = _env.Service();
        Directory.CreateDirectory(_env.Default("sub"));
        File.WriteAllText(_env.Default("keep.txt"), "x");

        Assert.True(await svc.DeleteAsync("sub", true));

        Assert.False(Directory.Exists(_env.Default("sub")));
        Assert.True(File.Exists(_env.Default("keep.txt")));
    }

    [Fact]
    public async Task RegisteredRoot_IsWritable()
    {
        var svc = _env.Service(new FileManagerRoot("media/events"));
        await svc.CreateFolderAsync("", "akce", "media/events");
        Assert.True(Directory.Exists(Path.Combine(_env.WebRoot, "media", "events", "akce")));
    }

    [Fact]
    public async Task UnregisteredRoot_IsNotWritable()
    {
        var svc = _env.Service();
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => svc.CreateFolderAsync("", "x", "media/other"));
    }
}
