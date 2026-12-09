using System.IO.Compression;
using System.Text;
using WebFileManager.Services;

namespace WebFileManager.Tests;

public class ServiceTests : IDisposable
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly TestEnv _env = new();
    public void Dispose() => _env.Dispose();

    [Fact]
    public async Task Upload_StoresFile_AndReturnsUrl()
    {
        var svc = _env.Service();
        var stored = await svc.UploadWithResultAsync("akce", new MemoryStream(Png), "foto.png");

        Assert.NotNull(stored);
        Assert.Equal("foto.png", stored!.FileName);
        Assert.Equal("/media/soubory/akce/foto.png", stored.Url);
        Assert.Equal("akce/foto.png", stored.RelativePath);
        Assert.Equal(Png, File.ReadAllBytes(_env.Default("akce", "foto.png")));
    }

    [Fact]
    public async Task Upload_SameName_GetsNewName_DoesNotOverwrite()
    {
        var svc = _env.Service();
        await svc.UploadWithResultAsync("", new MemoryStream(Png), "a.png");
        var second = await svc.UploadWithResultAsync("", new MemoryStream(Png), "a.png");
        Assert.Equal("a-1.png", second!.FileName);
    }

    [Theory]
    [InlineData("page.html")]
    [InlineData("x.svg")]
    [InlineData("web.config")]
    [InlineData("run.exe")]
    [InlineData("x.aspx")]
    public async Task Upload_DisallowedType_IsRefused(string name)
    {
        var svc = _env.Service();
        await Assert.ThrowsAsync<FileManagerAccessDeniedException>(() => svc.UploadWithResultAsync("", new MemoryStream([1, 2, 3]), name));
    }

    [Theory]
    [InlineData("evil.html:x.jpg")]
    [InlineData("x.jpg.")]
    [InlineData("CON.jpg")]
    [InlineData("a*b.jpg")]
    public async Task Upload_InvalidName_IsRefused(string name)
    {
        var svc = _env.Service();
        await Assert.ThrowsAsync<FileManagerAccessDeniedException>(() => svc.UploadWithResultAsync("", new MemoryStream(Png), name));
        Assert.Empty(Directory.GetFiles(_env.DefaultRoot));
    }

    [Fact]
    public async Task Upload_HtmlRenamedToJpg_IsRefused()
    {
        var svc = _env.Service();
        var html = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
        await Assert.ThrowsAsync<FileManagerAccessDeniedException>(() => svc.UploadWithResultAsync("", new MemoryStream(html), "photo.jpg"));
        Assert.False(File.Exists(_env.Default("photo.jpg")));
    }

    [Fact]
    public async Task Upload_PngNamedJpg_IsAccepted()
    {
        var svc = _env.Service();
        Assert.NotNull(await svc.UploadWithResultAsync("", new MemoryStream(Png), "photo.jpg"));
    }

    [Fact]
    public async Task Upload_PathWithFolders_KeepsOnlyFileName()
    {
        var svc = _env.Service();
        var stored = await svc.UploadWithResultAsync("", new MemoryStream(Png), "../../x/foto.png");
        Assert.Equal("foto.png", stored!.FileName);
        Assert.True(File.Exists(_env.Default("foto.png")));
    }

    [Fact]
    public async Task Rename_ToExistingName_IsConflict()
    {
        var svc = _env.Service();
        File.WriteAllText(_env.Default("a.txt"), "a");
        File.WriteAllText(_env.Default("b.txt"), "b");

        await Assert.ThrowsAsync<FileManagerConflictException>(() => svc.RenameAsync("a.txt", "b.txt", false));
        Assert.Equal("b", File.ReadAllText(_env.Default("b.txt")));
    }

    [Fact]
    public async Task Rename_ToDisallowedType_IsRefused()
    {
        var svc = _env.Service();
        File.WriteAllText(_env.Default("a.txt"), "a");
        await Assert.ThrowsAsync<FileManagerAccessDeniedException>(() => svc.RenameAsync("a.txt", "a.html", false));
    }

    [Fact]
    public async Task Rename_CaseOnly_Works()
    {
        var svc = _env.Service();
        File.WriteAllText(_env.Default("a.txt"), "a");
        Assert.True(await svc.RenameAsync("a.txt", "A.txt", false));
        Assert.Contains("A.txt", Directory.GetFiles(_env.DefaultRoot).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Copy_And_Move_Work()
    {
        var svc = _env.Service();
        Directory.CreateDirectory(_env.Default("src", "sub"));
        File.WriteAllText(_env.Default("src", "sub", "f.txt"), "x");
        File.WriteAllText(_env.Default("src", "g.txt"), "g");
        Directory.CreateDirectory(_env.Default("dst"));

        await svc.CopyAsync("src", "dst", ["g.txt"], ["sub"]);
        Assert.True(File.Exists(_env.Default("dst", "sub", "f.txt")));
        Assert.True(File.Exists(_env.Default("src", "g.txt")));

        await svc.CopyAsync("src", "dst", ["g.txt"], ["sub"], move: true);
        Assert.True(File.Exists(_env.Default("dst", "sub_(1)", "f.txt")));
        Assert.True(File.Exists(_env.Default("dst", "g-1.txt")));
        Assert.False(Directory.Exists(_env.Default("src", "sub")));
        Assert.False(File.Exists(_env.Default("src", "g.txt")));
    }

    [Fact]
    public async Task Zip_And_Unzip_RoundTrip()
    {
        var svc = _env.Service();
        Directory.CreateDirectory(_env.Default("d"));
        File.WriteAllText(_env.Default("d", "a.txt"), "a");
        File.WriteAllText(_env.Default("b.txt"), "b");

        var zipName = await svc.CreateZipAsync("", ["b.txt"], ["d"]);
        Assert.True(await svc.ExtractZipAsync("", zipName));

        var extracted = _env.Default(Path.GetFileNameWithoutExtension(zipName));
        Assert.Equal("a", File.ReadAllText(Path.Combine(extracted, "d", "a.txt")));
        Assert.Equal("b", File.ReadAllText(Path.Combine(extracted, "b.txt")));
    }

    [Fact]
    public async Task Unzip_SkipsSlipDisallowedAndDuplicateEntries()
    {
        var svc = _env.Service();
        using (var zip = ZipFile.Open(_env.Default("x.zip"), ZipArchiveMode.Create))
        {
            Write(zip, "ok.txt", "first");
            Write(zip, "ok.txt", "second");   // duplicate: used to end with 500
            Write(zip, "../escape.txt", "x");
            Write(zip, "page.html", "<script>");
            Write(zip, "sub/evil.html:a.txt", "x");
        }

        Assert.True(await svc.ExtractZipAsync("", "x.zip"));

        Assert.Equal("first", File.ReadAllText(_env.Default("x", "ok.txt")));
        Assert.False(File.Exists(_env.Default("escape.txt")));
        Assert.False(File.Exists(_env.Default("x", "page.html")));
        Assert.False(File.Exists(_env.Default("x", "sub", "evil.html")));
    }

    [Fact]
    public async Task Unzip_TooManyEntries_IsRefused_AndLeavesNothing()
    {
        var svc = _env.Service();
        using (var zip = ZipFile.Open(_env.Default("many.zip"), ZipArchiveMode.Create))
        {
            for (var i = 0; i <= CustomFileManagerService.MaxZipEntries; i++)
            {
                zip.CreateEntry($"f{i}.txt");
            }
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => svc.ExtractZipAsync("", "many.zip"));
        Assert.False(Directory.Exists(_env.Default("many")));
    }

    [Fact]
    public async Task Unzip_NonZip_ReturnsFalse()
    {
        var svc = _env.Service();
        File.WriteAllText(_env.Default("a.txt"), "a");
        Assert.False(await svc.ExtractZipAsync("", "a.txt"));
    }

    [Fact]
    public async Task List_PlainFolderNameThatLooksLikeBase64_IsNotDecoded()
    {
        var svc = _env.Service(new FileManagerRoot("media/fotky123"));
        Directory.CreateDirectory(Path.Combine(_env.WebRoot, "media", "fotky123", "inside"));

        var entries = await svc.ListAsync("", "media/fotky123");
        Assert.Contains(entries, e => e.Name == "inside");
    }

    [Fact]
    public async Task List_MissingRegisteredRoot_IsEmpty_NotDefaultRoot()
    {
        var svc = _env.Service(new FileManagerRoot("media/events"));
        File.WriteAllText(_env.Default("in-default.txt"), "x");

        var entries = await svc.ListAsync("", "media/events/12/gallery");

        Assert.Empty(entries);
        Assert.False(Directory.Exists(Path.Combine(_env.WebRoot, "media", "events", "12")));
    }

    [Fact]
    public async Task Thumbnail_OfPng_IsJpeg()
    {
        var svc = _env.Service();
        File.WriteAllBytes(_env.Default("p.png"), Png);
        var thumb = await svc.GetImageThumbnailAsync("", "p.png");
        Assert.NotNull(thumb);
        Assert.Equal(0xFF, thumb![0]);
        Assert.Equal(0xD8, thumb[1]);
    }

    [Fact]
    public async Task Thumbnail_OfNonImage_IsNull()
    {
        var svc = _env.Service();
        File.WriteAllText(_env.Default("a.txt"), "a");
        Assert.Null(await svc.GetImageThumbnailAsync("", "a.txt"));
    }

    [Fact]
    public async Task WebImage_FromPng_CreatesJpegNextToSource()
    {
        var svc = _env.Service();
        File.WriteAllBytes(_env.Default("Logo Firmy.png"), Png);

        var result = await svc.CreateWebImageAsync("", "Logo Firmy.png");

        Assert.Equal("logo-firmy-web.jpg", result!.FileName);
        Assert.True(File.Exists(_env.Default("logo-firmy-web.jpg")));
        Assert.Equal((1, 1), (result.Width, result.Height));
    }

    [Fact]
    public async Task DeleteTempRelativeFile_OutsideRoot_ReturnsFalse()
    {
        var svc = _env.Service();
        Assert.False(await svc.DeleteTempRelativeFileAsync("../other/secret.txt"));
        Assert.True(File.Exists(Path.Combine(_env.WebRoot, "media", "other", "secret.txt")));
    }

    [Fact]
    public void SaveTextPath_NewFileWithInvalidName_IsRefused()
    {
        var svc = _env.Service();
        Assert.Throws<FileManagerAccessDeniedException>(() => svc.GetAbsolutePathForWrite("", "a:b.txt"));
        Assert.Throws<FileManagerAccessDeniedException>(() => svc.GetAbsolutePathForWrite("", ".."));
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }
}
