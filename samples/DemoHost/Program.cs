using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.FileProviders;
using WebFileManager.Services;

// Demo host of Web_FileManager. NOT for production: /login signs anybody in as an editor.
var builder = WebApplication.CreateBuilder(args);

// The component reads components.settings.json from the content root; the demo uses the repository's copy.
var repoRoot = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", ".."));
builder.Environment.ContentRootPath = repoRoot;

builder.Services.AddRazorPages();
builder.Services.AddControllers();
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.HttpOnly = true;
    });

// Exactly what a host does (README, step 3).
builder.Services.AddWebFileManager(policy => policy.RequireRole("Administrator", "Editor"));
builder.Services.AddFileManagerRoot(new FileManagerRoot(
    "media/events",
    ShrinkImages: path => path.Contains("/gallery", StringComparison.OrdinalIgnoreCase),
    MaxDimension: 1920));

var app = builder.Build();

// The component's static files come straight from the repository (a host has them in its own wwwroot/lib).
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(Path.Combine(repoRoot, "wwwroot", "lib", "Filemanager")),
    RequestPath = "/lib/Filemanager"
});

// The picker page expects ~/lib/bootstrap and ~/lib/jquery in the host; the demo forwards them to a CDN.
app.MapGet("/lib/bootstrap/dist/{**file}", (string file) => Results.Redirect($"https://cdn.jsdelivr.net/npm/bootstrap@5.3.3/dist/{file}"));
app.MapGet("/lib/jquery/dist/{**file}", (string file) => Results.Redirect($"https://cdn.jsdelivr.net/npm/jquery@3.7.1/dist/{file}"));

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/login", async (HttpContext http, string? returnUrl) =>
{
    var identity = new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "demo"), new Claim(ClaimTypes.Role, "Editor")],
        CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(new ClaimsPrincipal(identity));
    return Results.LocalRedirect(string.IsNullOrEmpty(returnUrl) || !returnUrl.StartsWith('/') ? "/" : returnUrl);
});
app.MapGet("/logout", async (HttpContext http) =>
{
    await http.SignOutAsync();
    return Results.LocalRedirect("/");
});

app.MapControllers();
app.MapRazorPages();
app.Run();
