using System.IO;

namespace NetPad.DotNet;

/// <summary>
/// The assemblies of the .NET installation the current process runs on: the shared frameworks it was started
/// with, such as Microsoft.NETCore.App and Microsoft.AspNetCore.App.
/// </summary>
public static class InstalledFrameworkAssemblies
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> _pathsByName = new(Find);

    /// <summary>
    /// The path of each assembly, by the assembly's simple name. Names are compared without regard to case.
    /// </summary>
    public static IReadOnlyDictionary<string, string> PathsByName => _pathsByName.Value;

    /// <summary>
    /// These are the assemblies the process was started with, minus the ones that belong to the app itself.
    /// </summary>
    private static IReadOnlyDictionary<string, string> Find()
    {
        var assemblies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string trustedPlatformAssemblies)
        {
            return assemblies;
        }

        var appDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

        foreach (var path in trustedPlatformAssemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!string.Equals(Path.GetDirectoryName(path), appDirectory, StringComparison.Ordinal))
            {
                assemblies.TryAdd(Path.GetFileNameWithoutExtension(path), path);
            }
        }

        return assemblies;
    }
}
