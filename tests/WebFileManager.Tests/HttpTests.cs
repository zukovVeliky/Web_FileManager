using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Options;
using WebFileManager.Controllers;
using WebFileManager.Services;

namespace WebFileManager.Tests;

/// <summary>The API over HTTP, registered exactly as the README tells a host to do it.</summary>
public class HttpTests : IAsyncLifetime
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private readonly TestEnv _env = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = _env.ContentRoot,
            WebRootPath = _env.WebRoot,
            EnvironmentName = "Development"
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(TestAuth.SchemeName).AddScheme<AuthenticationSchemeOptions, TestAuth>(TestAuth.SchemeName, null);
        builder.Services.AddControllers().AddApplicationPart(typeof(FileManagerApiController).Assembly);
        builder.Services.AddWebFileManager(policy => policy.RequireRole("Editor"));

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();

        _client = _app.GetTestClient();
        _client.BaseAddress = new Uri("http://localhost");
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        _env.Dispose();
    }

    private HttpRequestMessage Request(HttpMethod method, string url, string? user = "editor;Editor", object? json = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (user is not null)
        {
            request.Headers.Add(TestAuth.Header, user);
        }

        if (json is not null)
        {
            request.Content = JsonContent.Create(json);
        }

        return request;
    }

    [Fact]
    public async Task Anonymous_Gets401()
    {
        var response = await _client.SendAsync(Request(HttpMethod.Get, "/api/filemanager/list", user: null));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task WrongRole_Gets403()
    {
        var response = await _client.SendAsync(Request(HttpMethod.Get, "/api/filemanager/list", user: "reader;Reader"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task List_ReturnsEntries_WithNoSniffAndNoStore()
    {
        File.WriteAllText(_env.Default("a.txt"), "a");
        var response = await _client.SendAsync(Request(HttpMethod.Get, "/api/filemanager/list?path="));

        response.EnsureSuccessStatusCode();
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.True(response.Headers.CacheControl?.NoStore);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var entry = json.EnumerateArray().Single();
        Assert.Equal("a.txt", entry.GetProperty("name").GetString());
        Assert.Equal("/media/soubory/a.txt", entry.GetProperty("url").GetString());
        foreach (var property in new[] { "relativePath", "isDirectory", "size", "modified" })
        {
            Assert.True(entry.TryGetProperty(property, out _), property);
        }
    }

    [Fact]
    public async Task List_B64Path_Works()
    {
        Directory.CreateDirectory(_env.Default("Účty", "x"));
        var b64 = "b64:" + Convert.ToBase64String("Účty"u8.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var response = await _client.SendAsync(Request(HttpMethod.Get, $"/api/filemanager/list?path={Uri.EscapeDataString(b64)}"));
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Účty/x", json.EnumerateArray().Single().GetProperty("relativePath").GetString());
    }

    [Theory]
    [InlineData("Origin", "https://evil.example")]
    [InlineData("Referer", "https://evil.example/page")]
    [InlineData("Origin", "null")]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    public async Task CrossSiteWrite_IsRefused(string header, string value)
    {
        var request = Request(HttpMethod.Post, "/api/filemanager/create-folder", json: new { path = "", folderName = "x" });
        request.Headers.TryAddWithoutValidation(header, value);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(Directory.Exists(_env.Default("x")));
    }

    [Fact]
    public async Task SameSiteWrite_IsAccepted()
    {
        var request = Request(HttpMethod.Post, "/api/filemanager/create-folder", json: new { path = "", folderName = "x" });
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");

        (await _client.SendAsync(request)).EnsureSuccessStatusCode();
        Assert.True(Directory.Exists(_env.Default("x")));
    }

    [Fact]
    public async Task DeleteMultiple_DotDot_Is403_AndDeletesNothing()
    {
        var response = await _client.SendAsync(Request(HttpMethod.Post, "/api/filemanager/delete-multiple",
            json: new { path = "", fileNames = Array.Empty<string>(), directoryNames = new[] { ".." } }));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True(File.Exists(Path.Combine(_env.WebRoot, "media", "other", "secret.txt")));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(_env.WebRoot, body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Upload_ReturnsUploadedList()
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Png);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "files", "foto.png");
        var request = Request(HttpMethod.Post, "/api/filemanager/upload?path=akce");
        request.Content = form;

        var response = await _client.SendAsync(request);

        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var uploaded = json.GetProperty("uploaded").EnumerateArray().Single();
        Assert.Equal("/media/soubory/akce/foto.png", uploaded.GetProperty("url").GetString());
        Assert.Equal("akce/foto.png", uploaded.GetProperty("relativePath").GetString());
    }

    [Fact]
    public async Task Upload_OnlyImages_RefusesPdf()
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent("%PDF-1.4"u8.ToArray()), "files", "a.pdf" } };
        var request = Request(HttpMethod.Post, "/api/filemanager/upload?onlyImages=1");
        request.Content = form;
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Thumbnail_Png_IsJpegWithETag_And304()
    {
        File.WriteAllBytes(_env.Default("p.png"), Png);
        var response = await _client.SendAsync(Request(HttpMethod.Get, "/api/filemanager/thumbnail?path=&fileName=p.png"));

        response.EnsureSuccessStatusCode();
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType!.MediaType);
        var etag = response.Headers.ETag!;

        var again = Request(HttpMethod.Get, "/api/filemanager/thumbnail?path=&fileName=p.png");
        again.Headers.IfNoneMatch.Add(etag);
        Assert.Equal(HttpStatusCode.NotModified, (await _client.SendAsync(again)).StatusCode);
    }

    [Fact]
    public async Task Thumbnail_Svg_IsNeverServed()
    {
        File.WriteAllText(Path.Combine(_env.WebRoot, "lib", "x", "a.svg"), "<svg xmlns='http://www.w3.org/2000/svg' onload='alert(1)'/>");
        var response = await _client.SendAsync(Request(HttpMethod.Get, "/api/filemanager/thumbnail?path=x&fileName=a.svg&root=lib"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Thumbnail_OutsideRoot_Is403()
    {
        var response = await _client.SendAsync(Request(HttpMethod.Get, "/api/filemanager/thumbnail?path=../other&fileName=secret.txt"));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Rename_Conflict_Is409()
    {
        File.WriteAllText(_env.Default("a.txt"), "a");
        File.WriteAllText(_env.Default("b.txt"), "b");
        var response = await _client.SendAsync(Request(HttpMethod.Post, "/api/filemanager/rename",
            json: new { path = "a.txt", newName = "b.txt", isDirectory = false }));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task SaveText_OnlyPlainText()
    {
        var ok = await _client.SendAsync(Request(HttpMethod.Post, "/api/filemanager/save-text",
            json: new { path = "", fileName = "n.txt", content = "ahoj" }));
        ok.EnsureSuccessStatusCode();
        Assert.Equal("ahoj", File.ReadAllText(_env.Default("n.txt")));

        var html = await _client.SendAsync(Request(HttpMethod.Post, "/api/filemanager/save-text",
            json: new { path = "", fileName = "n.html", content = "<script>" }));
        Assert.Equal(HttpStatusCode.BadRequest, html.StatusCode);
    }

    [Fact]
    public async Task Info_DescribesRules()
    {
        var json = await (await _client.SendAsync(Request(HttpMethod.Get, "/api/filemanager/info"))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(FileManagerSetup.Version, json.GetProperty("version").GetString());
        Assert.Contains("pdf", json.GetProperty("allowedExtensions").EnumerateArray().Select(x => x.GetString()));
        Assert.DoesNotContain("svg", json.GetProperty("allowedExtensions").EnumerateArray().Select(x => x.GetString()));
    }

    /// <summary>Header "X-Test-User: name;role" signs in; no header means anonymous.</summary>
    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";
        public const string Header = "X-Test-User";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var value = Request.Headers[Header].ToString();
            if (string.IsNullOrEmpty(value))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var parts = value.Split(';');
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, parts[0]), new Claim(ClaimTypes.Role, parts[1])], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
