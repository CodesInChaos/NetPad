using NetPad.Apps.Mcp.Dtos;

namespace NetPad.Apps.Mcp.Tools;

internal static class PackageReferenceHelper
{
    public static string? ValidatePackageIds(PackageInput[] packages)
    {
        foreach (var pkg in packages)
        {
            if (string.IsNullOrWhiteSpace(pkg.Id))
            {
                return "Each package must have an 'id' field.";
            }
        }

        return null;
    }

    public static async Task<(PackageInput[] resolved, string? error)> ResolveVersionsAsync(
        NetPadApiClient api,
        PackageInput[] packages,
        CancellationToken cancellationToken)
    {
        var validationError = ValidatePackageIds(packages);
        if (validationError != null)
        {
            return (packages, validationError);
        }

        var needsResolution = packages.Where(p => string.IsNullOrWhiteSpace(p.Version)).ToArray();

        if (needsResolution.Length == 0)
        {
            return (packages, null);
        }

        var resolutionTasks = needsResolution.Select(async pkg =>
        {
            var versions = await api.GetPackageVersionsAsync(pkg.Id, cancellationToken: cancellationToken);
            return (Package: pkg, Versions: versions);
        });

        var results = await Task.WhenAll(resolutionTasks);

        var errors = new List<string>();

        foreach (var (package, versions) in results)
        {
            if (versions.Length == 0)
            {
                errors.Add(package.Id);
            }
            else
            {
                // The versions endpoint returns newest first.
                package.Version = versions[0];
            }
        }

        if (errors.Count > 0)
        {
            return (packages, $"Could not resolve versions for: {string.Join(", ", errors)}. " +
                              "Use search_packages to verify the package IDs.");
        }

        return (packages, null);
    }

    public static ReferenceDto CreatePackageRef(PackageInput pkg) => new()
    {
        Discriminator = ReferenceDto.PackageReferenceDiscriminator,
        Title = pkg.Id,
        PackageId = pkg.Id,
        Version = pkg.Version
    };

    /// <summary>
    /// Creates a reference to an assembly file, or to every assembly in a folder if the path is a folder.
    /// </summary>
    public static ReferenceDto CreateAssemblyRef(string assemblyPath)
    {
        if (IsFolderPath(assemblyPath))
        {
            var folderPath = NormalizeAssemblyPath(assemblyPath);

            return new ReferenceDto
            {
                Discriminator = ReferenceDto.AssemblyFolderReferenceDiscriminator,
                Title = Path.GetFileName(folderPath),
                FolderPath = folderPath
            };
        }

        return new ReferenceDto
        {
            Discriminator = ReferenceDto.AssemblyFileReferenceDiscriminator,
            Title = Path.GetFileName(assemblyPath),
            AssemblyPath = assemblyPath
        };
    }

    /// <summary>
    /// Whether a path names a folder of assemblies and not an assembly file. The folder may not exist yet: the
    /// output folder of a project that has not been built is a folder all the same.
    /// </summary>
    public static bool IsFolderPath(string path)
    {
        if (Path.EndsInDirectorySeparator(path) || Directory.Exists(path))
        {
            return true;
        }

        if (File.Exists(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path);

        return !extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
               && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether there is a file or a folder at a path.
    /// </summary>
    public static bool PathExists(string path)
    {
        return File.Exists(path) || Directory.Exists(path);
    }

    /// <summary>
    /// Removes what makes two spellings of the same assembly or folder path differ: a trailing separator.
    /// </summary>
    public static string NormalizeAssemblyPath(string path)
    {
        return Path.TrimEndingDirectorySeparator(path);
    }

    public static List<ReferenceDto> BuildReferenceDtos(PackageInput[]? packages, string[]? assemblyPaths)
    {
        var refs = new List<ReferenceDto>();

        if (packages is { Length: > 0 })
        {
            foreach (var pkg in packages)
            {
                refs.Add(CreatePackageRef(pkg));
            }
        }

        if (assemblyPaths is { Length: > 0 })
        {
            foreach (var asmPath in assemblyPaths)
            {
                refs.Add(CreateAssemblyRef(asmPath));
            }
        }

        return refs;
    }
}
