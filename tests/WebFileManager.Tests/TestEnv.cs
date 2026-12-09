using Microsoft.Extensions.FileProviders;
using WebFileManager.Services;

namespace WebFileManager.Tests;

/// <summary>A throw-away web root on disk: wwwroot with media/soubory and a few files, deleted after the test.</summary>
public sealed class TestEnv : IDisposable
{
    public string ContentRoot { get; }
    public string WebRoot { get; }
    public string DefaultRoot => Path.Combine(WebRoot, "media", "soubory");

    public TestEnv()
    {
        ContentRoot = Path.Combine(Path.GetTempPath(), "wfm-tests", Guid.NewGuid().ToString("N"));
        WebRoot = Path.Combine(ContentRoot, "wwwroot");
        Directory.CreateDirectory(DefaultRoot);
        Directory.CreateDirectory(Path.Combine(WebRoot, "lib", "x"));
        Directory.CreateDirectory(Path.Combine(WebRoot, "media", "other"));
        File.WriteAllText(Path.Combine(WebRoot, "media", "other", "secret.txt"), "secret");
        File.WriteAllText(Path.Combine(WebRoot, "site.css"), "body{}");
    }

    public CustomFileManagerService Service(params FileManagerRoot[] roots)
        => new(new FakeEnv(ContentRoot, WebRoot), null, roots);

    public string Default(params string[] parts) => Path.Combine([DefaultRoot, .. parts]);

    public void Dispose()
    {
        try { Directory.Delete(ContentRoot, true); } catch { /* best effort */ }
    }

    private sealed class FakeEnv(string contentRoot, string webRoot) : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = webRoot;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Development";
    }
}
