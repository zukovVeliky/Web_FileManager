using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WebFileManager.Services.ComponentSettings;

namespace WebFileManager.Services;

/// <summary>Registration of the component in the host's Program.cs.</summary>
public static class FileManagerSetup
{
    /// <summary>
    /// Authorization policy of the page /FileManager and of the API /api/filemanager. Who may use the file manager is
    /// decided by the host: <see cref="AddWebFileManager"/> requires a signed-in user unless the host passes its own rule.
    /// </summary>
    public const string PolicyName = "WebFileManager";

    /// <summary>Version of the component (semantic versioning; the API contract changes only with a major version).</summary>
    public const string Version = "2.1.0";

    /// <summary>
    /// Registers the file manager service, the component settings (components.settings.json) and the policy
    /// <see cref="PolicyName"/>, and protects the page /FileManager with it. The host still calls
    /// <c>AddRazorPages()</c>, <c>AddControllers()</c>, <c>UseAuthentication()</c>, <c>UseAuthorization()</c>,
    /// <c>MapControllers()</c> and <c>MapRazorPages()</c>.
    /// </summary>
    /// <example>
    /// builder.Services.AddWebFileManager(policy => policy.RequireRole("Administrator", "Editor"));
    /// builder.Services.AddFileManagerRoot(new FileManagerRoot("media/events"));
    /// </example>
    public static IServiceCollection AddWebFileManager(this IServiceCollection services, Action<AuthorizationPolicyBuilder>? policy = null)
    {
        services.AddScoped<CustomFileManagerService>();
        services.AddSingleton<IComponentSettingsProvider, JsonComponentSettingsProvider>();
        services.AddAuthorization(options => options.AddPolicy(PolicyName, builder =>
        {
            if (policy is null)
            {
                builder.RequireAuthenticatedUser();
            }
            else
            {
                policy(builder);
            }
        }));
        services.Configure<RazorPagesOptions>(options => options.Conventions.AuthorizeAreaPage("FileManager", "/FileManager", PolicyName));
        return services;
    }
}
