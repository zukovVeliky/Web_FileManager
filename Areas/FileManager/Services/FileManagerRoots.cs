namespace WebFileManager.Services;

/// <summary>
/// A folder under the web root (wwwroot) that the file manager may read and write. The component always has its
/// default folder <see cref="FileManagerRoots.DefaultRoot"/>; the host adds more with
/// <see cref="FileManagerRoots.AddFileManagerRoot"/>. Any other folder is refused for writing.
/// </summary>
/// <param name="Path">Relative to wwwroot with forward slashes, e.g. "media/events".</param>
/// <param name="ShrinkImages">
/// Optional. For an uploaded image whose path (e.g. "media/events/12/gallery") this returns true, the file manager shrinks
/// it to <paramref name="MaxDimension"/> px on the long edge and saves it again, so metadata (camera, GPS) never reach
/// the public web. Other uploads are kept as they are.
/// </param>
/// <param name="MaxDimension">Long edge in px for <paramref name="ShrinkImages"/>.</param>
public sealed record FileManagerRoot(string Path, Func<string, bool>? ShrinkImages = null, int MaxDimension = 1920);

public static class FileManagerRoots
{
    /// <summary>The component's own folder for free files (relative to wwwroot).</summary>
    public const string DefaultRoot = "media/soubory";

    /// <summary>Allows the file manager to write into one more folder under wwwroot.</summary>
    public static IServiceCollection AddFileManagerRoot(this IServiceCollection services, FileManagerRoot root)
        => services.AddSingleton(root);

    /// <summary>The folders the file manager uses: the default one first, then the registered ones (each once).</summary>
    public static IReadOnlyList<FileManagerRoot> All(IEnumerable<FileManagerRoot>? registered)
    {
        var all = new List<FileManagerRoot> { new(DefaultRoot) };
        foreach (var root in registered ?? [])
        {
            var path = Normalize(root.Path);
            if (path.Length == 0 || path.Contains("..", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Neplatná kořenová složka správce souborů: '{root.Path}'.");
            }

            if (!all.Any(x => string.Equals(Normalize(x.Path), path, StringComparison.OrdinalIgnoreCase)))
            {
                all.Add(root with { Path = path });
            }
        }

        return all;
    }

    public static string Normalize(string path) => path.Replace('\\', '/').Trim('/');
}
