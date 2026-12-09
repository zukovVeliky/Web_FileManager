using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using WebFileManager.Controllers;
using WebFileManager.Services;

namespace WebFileManager.Tests;

/// <summary>
/// The frozen contract in docs/api-contract.json must match the code. A failing test here means a breaking change:
/// either revert it, or (only for a new major version) change the contract file and docs/KONTRAKT.md on purpose.
/// </summary>
public class ContractTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly JsonElement Contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot, "docs", "api-contract.json"))).RootElement;

    [Fact]
    public void Controller_RouteAndPolicy()
    {
        var route = typeof(FileManagerApiController).GetCustomAttribute<RouteAttribute>()!;
        Assert.Equal(Contract.GetProperty("api").GetProperty("basePath").GetString()!.TrimStart('/'), route.Template);

        var authorize = typeof(FileManagerApiController).GetCustomAttribute<AuthorizeAttribute>()!;
        Assert.Equal(Contract.GetProperty("api").GetProperty("authorizationPolicy").GetString(), authorize.Policy);
        Assert.Equal(FileManagerSetup.PolicyName, authorize.Policy);
    }

    [Fact]
    public void Endpoints_MatchContract_ExactlyAndCompletely()
    {
        var expected = Contract.GetProperty("api").GetProperty("endpoints").EnumerateArray()
            .Select(e => $"{e.GetProperty("method").GetString()} {e.GetProperty("path").GetString()}")
            .OrderBy(x => x)
            .ToList();

        var actual = typeof(FileManagerApiController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
            .SelectMany(a => a.HttpMethods.Select(method => $"{method} {a.Template}"))
            .OrderBy(x => x)
            .ToList();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RequestBodies_KeepTheirProperties()
    {
        var assembly = typeof(FileManagerApiController).Assembly;
        foreach (var body in Contract.GetProperty("api").GetProperty("requestBodies").EnumerateObject())
        {
            var type = assembly.GetType($"WebFileManager.Controllers.{body.Name}");
            Assert.True(type is not null, $"Request type {body.Name} is missing.");
            var properties = type!.GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).ToHashSet();
            foreach (var name in body.Value.EnumerateArray().Select(x => x.GetString()!))
            {
                Assert.True(properties.Contains(name), $"{body.Name}.{name} is missing.");
            }
        }
    }

    [Fact]
    public void PublicTypes_KeepTheirMembers()
    {
        var assembly = typeof(CustomFileManagerService).Assembly;
        foreach (var type in Contract.GetProperty("dotnet").GetProperty("types").EnumerateObject())
        {
            var clrType = assembly.GetType(type.Name);
            Assert.True(clrType is not null && clrType.IsPublic, $"Type {type.Name} is missing or not public.");
            foreach (var member in type.Value.EnumerateArray().Select(x => x.GetString()!))
            {
                Assert.True(clrType!.GetMember(member, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).Length > 0,
                    $"{type.Name}.{member} is missing.");
            }
        }
    }

    [Fact]
    public void RegistrationMethods_Exist()
    {
        Assert.NotNull(typeof(FileManagerSetup).GetMethod("AddWebFileManager"));
        Assert.NotNull(typeof(FileManagerRoots).GetMethod("AddFileManagerRoot"));
    }

    [Fact]
    public void Page_RouteInstanceAndDefaults()
    {
        var page = File.ReadAllText(Path.Combine(RepoRoot, "Areas", "FileManager", "Pages", "FileManager.cshtml"));
        Assert.Contains($"@page \"{Contract.GetProperty("page").GetProperty("route").GetString()}\"", page);

        var model = File.ReadAllText(Path.Combine(RepoRoot, "Areas", "FileManager", "Pages", "FileManager.cshtml.cs"));
        Assert.Contains($"\"{Contract.GetProperty("page").GetProperty("instanceId").GetString()}\"", model);

        var js = File.ReadAllText(Path.Combine(RepoRoot, "wwwroot", "lib", "Filemanager", "js", "filemanager.js"));
        Assert.Contains($"'{Contract.GetProperty("page").GetProperty("defaultCallback").GetString()}'", js);
        foreach (var alias in Contract.GetProperty("page").GetProperty("queryAliases").EnumerateObject().SelectMany(p => p.Value.EnumerateArray()))
        {
            Assert.Contains($"params.get('{alias.GetString()}')", js);
        }
    }

    [Fact]
    public void DefaultRoot_AndVersion()
    {
        Assert.Equal(FileManagerRoots.DefaultRoot, Contract.GetProperty("files").GetProperty("defaultRootFolder").GetString());
        Assert.Equal(FileManagerSetup.Version, Contract.GetProperty("componentVersion").GetString());
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "api-contract.json")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root (docs/api-contract.json) not found.");
    }
}
