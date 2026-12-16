using System.IO;
using System.Text.Json;
using NetPad.Assemblies;
using NuGet.Configuration;

namespace NetPad.DotNet.References;

/// <summary>
/// The files an assembly needs alongside it, worked out from the <c>.deps.json</c> file that the assembly's project
/// was built with.
/// </summary>
/// <remarks>
/// <para>
/// A project's output directory does not always hold everything the project needs to run. A class library's
/// <c>bin</c> directory only has the library itself; its NuGet packages stay in NuGet's package folders. An app's
/// output has its packages, but keeps the files that differ by platform in a <c>runtimes</c> sub-directory. The
/// <c>.deps.json</c> file is the build's own record of which files are needed and where each one comes from.
/// </para>
/// <para>
/// An assembly that has no <c>.deps.json</c> file has no dependencies as far as this type can tell.
/// </para>
/// </remarks>
/// <param name="DepsFilePath">The <c>.deps.json</c> file the dependencies were read from, or <c>null</c> if none was found.</param>
/// <param name="Assets">The managed assemblies and native libraries the assembly depends on. The assembly itself is not included.</param>
/// <param name="MissingFiles">Files the <c>.deps.json</c> file lists that could not be found.</param>
/// <param name="NetCoreAppMajorVersion">The major version of .NET the project was built for, if it was built for .NET (Core).</param>
/// <param name="UsesAspNet">
/// Whether the project needs the ASP.NET Core framework: it is an app that runs on it, or a library that uses its
/// assemblies without bringing them along.
/// </param>
public sealed record AssemblyFileDependencies(
    string? DepsFilePath,
    IReadOnlyList<ReferenceAsset> Assets,
    IReadOnlyList<MissingDependencyFile> MissingFiles,
    int? NetCoreAppMajorVersion,
    bool UsesAspNet)
{
    private const string DepsFileExtension = ".deps.json";
    private const string CoreLibraryFileName = "System.Private.CoreLib.dll";

    /// <summary>
    /// The dependencies of an assembly that has no <c>.deps.json</c> file.
    /// </summary>
    public static AssemblyFileDependencies None { get; } = new(null, [], [], null, false);

    /// <summary>
    /// The resource assemblies that go with the assembly and with <see cref="Assets"/>: their resources, translated
    /// for one culture each. They are kept apart from <see cref="Assets"/> because they are not for referencing;
    /// .NET loads one when code asks for a resource in its culture.
    /// </summary>
    public IReadOnlyList<SatelliteAssembly> SatelliteAssemblies { get; init; } = [];

    /// <summary>
    /// Gets what the user should be told whether or not their script compiles: files the <c>.deps.json</c> file
    /// lists that could not be found, which is likely to fail the script when it runs.
    /// </summary>
    /// <param name="reference">The reference these dependencies belong to.</param>
    public IEnumerable<string> GetWarnings(Reference reference)
    {
        const int maxFilesToName = 3;

        if (DepsFilePath == null || MissingFiles.Count == 0)
        {
            yield break;
        }

        var named = MissingFiles
            .Take(maxFilesToName)
            .Select(file => $"{file.FileName} ({file.LibraryName} {file.LibraryVersion})");

        var more = MissingFiles.Count - maxFilesToName;

        yield return
            $"Reference {Describe(reference)} needs files that could not be found: {named.JoinToString(", ")}" +
            (more > 0 ? $", and {more} more" : "") +
            $". {Path.GetFileName(DepsFilePath)} lists them, but they are not next to it or in a NuGet package " +
            "folder. Building or restoring the project the reference comes from should bring them back.";
    }

    /// <summary>
    /// Gets what could explain a compilation error in a script that uses the reference. It is only worth telling
    /// the user if their script fails to compile.
    /// </summary>
    /// <param name="reference">The reference these dependencies belong to.</param>
    /// <param name="scriptFrameworkVersion">The .NET version the script targets.</param>
    /// <param name="scriptUsesAspNet">Whether the script references ASP.NET Core.</param>
    public IEnumerable<string> GetCompilationHints(
        Reference reference,
        DotNetFrameworkVersion scriptFrameworkVersion,
        bool scriptUsesAspNet)
    {
        var description = Describe(reference);

        if (reference is AssemblyFolderReference && Assets.Count == 0)
        {
            yield return
                $"Reference {description} is a folder that does not exist or has no assemblies in it. If it is " +
                "the output folder of a project, build the project.";
        }

        if (reference is AssemblyFileReference file && !File.Exists(file.AssemblyPath))
        {
            yield return
                $"Reference {description} does not exist: {file.AssemblyPath}. If a project builds it, build the " +
                "project.";
        }

        var scriptVersion = scriptFrameworkVersion.GetMajorVersion();

        if (NetCoreAppMajorVersion > scriptVersion)
        {
            yield return
                $"Reference {description} was built for .NET {NetCoreAppMajorVersion}, but this script targets " +
                $".NET {scriptVersion}. Try changing the script's .NET version to {NetCoreAppMajorVersion}.";
        }

        if (UsesAspNet && !scriptUsesAspNet)
        {
            yield return
                $"Reference {description} uses ASP.NET Core. If the errors are about ASP.NET types, " +
                "turn on \"Reference ASP.NET\" in the script's properties.";
        }
    }

    /// <summary>
    /// Names a reference in a message. A folder is named with its path: its title is only the folder's name, and
    /// the output folders of different projects are all named after the same target framework.
    /// </summary>
    private static string Describe(Reference reference)
    {
        return reference is AssemblyFolderReference folder
            ? $"'{folder.Title}' ({folder.FolderPath})"
            : $"'{reference.Title}'";
    }

    /// <summary>
    /// Gets the <c>.deps.json</c> files that could describe an assembly, without reading them. That is the file named
    /// after the assembly, or failing that, every one in the same directory: a library that was copied into the
    /// output of an app is listed in the app's file.
    /// </summary>
    /// <param name="assemblyPath">The path of the assembly.</param>
    /// <returns>The paths of the files, in a stable order. Empty if there are none.</returns>
    public static IReadOnlyList<string> GetCandidateDepsFiles(string assemblyPath)
    {
        return Try.Run(() =>
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(assemblyPath));
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                return [];
            }

            var ownDepsFilePath = Path.Combine(
                directory,
                Path.GetFileNameWithoutExtension(assemblyPath) + DepsFileExtension);

            if (File.Exists(ownDepsFilePath))
            {
                return [ownDepsFilePath];
            }

            return (IReadOnlyList<string>)GetDepsFilesIn(directory);
        }, [])!;
    }

    /// <summary>
    /// Works out which files an assembly depends on.
    /// </summary>
    /// <param name="assemblyPath">The path of the assembly.</param>
    /// <param name="packageFolders">
    /// The folders to look for packages in. Defaults to the folders NuGet is configured to use for the assembly's
    /// directory.
    /// </param>
    /// <param name="runtimeIdentifiers">
    /// The runtime identifiers to pick platform-specific files for, most specific first. Defaults to
    /// <see cref="RuntimeIdentifierChain.Current"/>.
    /// </param>
    /// <returns>
    /// The dependencies, or <see cref="None"/> if the assembly has no <c>.deps.json</c> file or the file could not
    /// be read.
    /// </returns>
    public static AssemblyFileDependencies Resolve(
        string assemblyPath,
        IReadOnlyList<string>? packageFolders = null,
        IReadOnlyList<string>? runtimeIdentifiers = null)
    {
        return Try.Run(() => ResolveCore(assemblyPath, packageFolders, runtimeIdentifiers), None)!;
    }

    private static AssemblyFileDependencies ResolveCore(
        string assemblyPath,
        IReadOnlyList<string>? packageFolders,
        IReadOnlyList<string>? runtimeIdentifiers)
    {
        assemblyPath = Path.GetFullPath(assemblyPath);

        var located = LocateDepsFile(assemblyPath);
        if (located == null)
        {
            return None;
        }

        var (depsFilePath, depsFile, owner) = located.Value;
        var directory = Path.GetDirectoryName(assemblyPath)!;

        runtimeIdentifiers ??= RuntimeIdentifierChain.Current;

        // Finding NuGet's folders means reading its config files. Most outputs carry their packages, so put it off
        // until a file turns out not to be in the output directory.
        var lazyPackageFolders = new Lazy<IReadOnlyList<string>>(
            () => packageFolders ?? GetNuGetPackageFolders(directory));

        var found = new FoundFiles();
        found.SeenPaths.Add(assemblyPath);
        found.ProjectAssemblies.Add(assemblyPath);

        AddLibraryAssets(
            GetLibrariesNeededBy(owner, depsFile),
            directory,
            runtimeIdentifiers,
            lazyPackageFolders,
            found);

        return new AssemblyFileDependencies(
            depsFilePath,
            found.Assets,
            found.Missing,
            depsFile.NetCoreAppMajorVersion,
            RunsOnAspNet(depsFilePath) || UsesAspNetWithoutBringingIt(found))
        {
            SatelliteAssemblies = found.Satellites
        };
    }

    /// <summary>
    /// Works out which files a folder of assemblies comes to: the assemblies in it, and what the <c>.deps.json</c>
    /// files in it say they depend on. Going by the <c>.deps.json</c> files matters even though the assemblies are
    /// right there: a class library's folder does not hold its packages, and an app's folder has two files for an
    /// assembly that differs by platform, of which only one is right.
    /// </summary>
    /// <param name="folderPath">The path of the folder.</param>
    /// <param name="packageFolders">
    /// The folders to look for packages in. Defaults to the folders NuGet is configured to use for the folder.
    /// </param>
    /// <param name="runtimeIdentifiers">
    /// The runtime identifiers to pick platform-specific files for, most specific first. Defaults to
    /// <see cref="RuntimeIdentifierChain.Current"/>.
    /// </param>
    /// <returns>The files, or <see cref="None"/> if the folder does not exist or could not be read.</returns>
    public static AssemblyFileDependencies ResolveFolder(
        string folderPath,
        IReadOnlyList<string>? packageFolders = null,
        IReadOnlyList<string>? runtimeIdentifiers = null)
    {
        return Try.Run(() => ResolveFolderCore(folderPath, packageFolders, runtimeIdentifiers), None)!;
    }

    /// <summary>
    /// Works out which files a reference that the user added brings along with it: the dependencies of an assembly
    /// file, or everything a folder of assemblies comes to.
    /// </summary>
    /// <returns>The files, or <c>null</c> if the reference is not an assembly file or a folder of assemblies.</returns>
    public static AssemblyFileDependencies? ResolveFor(Reference reference)
    {
        return reference switch
        {
            AssemblyFileReference file when !string.IsNullOrWhiteSpace(file.AssemblyPath) => Resolve(file.AssemblyPath),
            AssemblyFolderReference folder when !string.IsNullOrWhiteSpace(folder.FolderPath) =>
                ResolveFolder(folder.FolderPath),
            _ => null
        };
    }

    /// <summary>
    /// Gets the assemblies in a folder that are not there because a package brought them: the ones the folder's
    /// own projects built, and any that no <c>.deps.json</c> file in the folder lists. These are the assemblies
    /// whose namespaces a user would want to import. Without a <c>.deps.json</c> file there is no telling a
    /// package's assembly apart, and every assembly in the folder counts.
    /// </summary>
    /// <param name="folderPath">The path of the folder.</param>
    /// <returns>The paths of the assemblies. Empty if the folder does not exist or could not be read.</returns>
    public static IReadOnlyList<string> GetProjectAssemblies(string folderPath)
    {
        return Try.Run(() =>
        {
            folderPath = Path.GetFullPath(folderPath);

            var libraries = GetDepsFilesIn(folderPath)
                .Select(depsFilePath => Try.Run(() => DepsFile.Read(depsFilePath)))
                .OfType<DepsFile>()
                .SelectMany(depsFile => depsFile.Libraries)
                .ToArray();

            var fromPackages = libraries
                .Where(library => !library.Type.Equals("project", StringComparison.OrdinalIgnoreCase))
                .SelectMany(library => library.Assets)
                .Select(asset => asset.FileName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var bundlesUnaccountedForDotNet = BundlesUnaccountedForDotNet(folderPath, fromPackages);

            return (IReadOnlyList<string>)GetAssembliesIn(folderPath)
                .Where(assemblyPath => !fromPackages.Contains(Path.GetFileName(assemblyPath)))
                .Where(assemblyPath => !bundlesUnaccountedForDotNet || !IsPartOfDotNet(assemblyPath))
                .ToArray();
        }, [])!;
    }

    private static AssemblyFileDependencies ResolveFolderCore(
        string folderPath,
        IReadOnlyList<string>? packageFolders,
        IReadOnlyList<string>? runtimeIdentifiers)
    {
        folderPath = Path.GetFullPath(folderPath);

        if (!Directory.Exists(folderPath))
        {
            return None;
        }

        runtimeIdentifiers ??= RuntimeIdentifierChain.Current;

        var lazyPackageFolders = new Lazy<IReadOnlyList<string>>(
            () => packageFolders ?? GetNuGetPackageFolders(folderPath));

        var found = new FoundFiles();

        string? firstDepsFilePath = null;
        int? netCoreAppMajorVersion = null;
        var usesAspNet = false;

        foreach (var depsFilePath in GetDepsFilesIn(folderPath))
        {
            var depsFile = Try.Run(() => DepsFile.Read(depsFilePath));
            if (depsFile == null)
            {
                continue;
            }

            firstDepsFilePath ??= depsFilePath;
            usesAspNet |= RunsOnAspNet(depsFilePath);

            if (depsFile.NetCoreAppMajorVersion > (netCoreAppMajorVersion ?? 0))
            {
                netCoreAppMajorVersion = depsFile.NetCoreAppMajorVersion;
            }

            AddLibraryAssets(
                depsFile.Libraries,
                folderPath,
                runtimeIdentifiers,
                lazyPackageFolders,
                found);
        }

        var bundlesUnaccountedForDotNet = BundlesUnaccountedForDotNet(folderPath, found.AccountedForFileNames);

        // Then what no .deps.json file accounts for: the folder may have none, or hold assemblies that were put
        // there some other way. What one does account for is left to it. That keeps out the file it did not pick
        // (the platform-neutral one, when there is one for this platform) and a self-contained app's copy of .NET.
        foreach (var assemblyPath in GetAssembliesIn(folderPath))
        {
            if (found.AccountedForFileNames.Contains(Path.GetFileName(assemblyPath)))
            {
                continue;
            }

            if (bundlesUnaccountedForDotNet && IsPartOfDotNet(assemblyPath))
            {
                continue;
            }

            if (found.SeenPaths.Add(assemblyPath))
            {
                found.Assets.Add(new ReferenceAsset(assemblyPath));
            }
        }

        AddUnaccountedForSatelliteAssemblies(folderPath, found);

        return new AssemblyFileDependencies(
            firstDepsFilePath,
            found.Assets,
            found.Missing.Distinct().ToArray(),
            netCoreAppMajorVersion,
            usesAspNet || UsesAspNetWithoutBringingIt(found))
        {
            SatelliteAssemblies = found.Satellites
        };
    }

    /// <summary>
    /// Whether a folder carries a copy of .NET that no <c>.deps.json</c> file accounts for. A folder that holds
    /// .NET's core library carries a whole copy of .NET: it is the output of a self-contained app. A
    /// <c>.deps.json</c> file says which files those are. Without one, <see cref="IsPartOfDotNet"/> has to.
    /// </summary>
    private static bool BundlesUnaccountedForDotNet(string folderPath, HashSet<string> accountedForFileNames)
    {
        return !accountedForFileNames.Contains(CoreLibraryFileName)
               && File.Exists(Path.Combine(folderPath, CoreLibraryFileName));
    }

    /// <summary>
    /// Whether an assembly is one that every script already gets from the installed .NET, going by its name.
    /// Scripts run on the installed .NET, and its assemblies are not for referencing a second time. That is only
    /// the base framework: a script gets ASP.NET Core's assemblies only if it asks for them, so a folder's own
    /// copies of those stay, and the compiler and the script host each pick between a copy and the installed one.
    /// </summary>
    private static bool IsPartOfDotNet(string assemblyPath)
    {
        return InstalledFrameworkAssemblies.IsIn(
            Path.GetFileNameWithoutExtension(assemblyPath),
            DotNetRuntimeVersion.NetCoreFrameworkName);
    }

    /// <summary>
    /// Adds the resource assemblies in a folder's culture sub-directories (<c>de/Lib.resources.dll</c>) that go
    /// with an assembly of the folder and that no <c>.deps.json</c> file listed.
    /// </summary>
    private static void AddUnaccountedForSatelliteAssemblies(string folderPath, FoundFiles found)
    {
        const string satelliteSuffix = ".resources.dll";

        var assemblyNames = found.Assets
            .Select(asset => Path.GetFileNameWithoutExtension(asset.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var cultureDirectory in Directory.GetDirectories(folderPath).OrderBy(d => d, StringComparer.Ordinal))
        {
            foreach (var path in Directory.GetFiles(cultureDirectory, "*" + satelliteSuffix)
                         .OrderBy(f => f, StringComparer.Ordinal))
            {
                var parentName = Path.GetFileName(path)[..^satelliteSuffix.Length];

                if (assemblyNames.Contains(parentName) && found.SeenPaths.Add(path))
                {
                    found.Satellites.Add(new SatelliteAssembly(path, Path.GetFileName(cultureDirectory)));
                }
            }
        }
    }

    /// <summary>
    /// Whether the assemblies a project built use ASP.NET Core's assemblies without the project bringing those
    /// along. That is how a class library with a framework reference to ASP.NET Core comes out: nothing in its
    /// <c>.deps.json</c> file says so, and it has no <c>.runtimeconfig.json</c> file.
    /// </summary>
    private static bool UsesAspNetWithoutBringingIt(FoundFiles found)
    {
        if (found.ProjectAssemblies.Count == 0)
        {
            return false;
        }

        // A file that should be there but is not, is not one that ASP.NET Core is expected to supply
        var broughtAlong = found.Assets.Select(asset => asset.Path)
            .Concat(found.ProjectAssemblies)
            .Concat(found.Missing.Select(file => file.FileName))
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return found.ProjectAssemblies
            .SelectMany(assemblyPath => Try.Run(() =>
            {
                using var reader = new AssemblyInfoReader(assemblyPath);
                return reader.GetReferencedAssemblyNames();
            }, [])!)
            .Any(name => !broughtAlong.Contains(name) && IsAspNetAssemblyName(name));
    }

    private static bool IsAspNetAssemblyName(string assemblyName)
    {
        // The installed ASP.NET Core says exactly, when this process runs on it. The name is the next best thing.
        return assemblyName.StartsWith("Microsoft.AspNetCore.", StringComparison.OrdinalIgnoreCase)
               || InstalledFrameworkAssemblies.IsIn(assemblyName, DotNetRuntimeVersion.AspNetCoreFrameworkName);
    }

    /// <summary>
    /// Gets the <c>.deps.json</c> files in a directory that are about an assembly that is there. A build writes
    /// the file beside the assembly it is named after, so one without its assembly is a leftover, and what it
    /// lists says nothing about what the directory needs.
    /// </summary>
    private static string[] GetDepsFilesIn(string directory)
    {
        return Directory.GetFiles(directory, "*" + DepsFileExtension)
            .Where(path => File.Exists(path[..^DepsFileExtension.Length] + ".dll"))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
    }

    private static string[] GetAssembliesIn(string directory)
    {
        return Directory.GetFiles(directory, "*.dll")
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// What resolving has come to so far.
    /// </summary>
    private sealed class FoundFiles
    {
        /// <summary>The managed assemblies and native libraries that were found.</summary>
        public List<ReferenceAsset> Assets { get; } = [];

        /// <summary>The files that could not be found.</summary>
        public List<MissingDependencyFile> Missing { get; } = [];

        /// <summary>The resource assemblies that were found.</summary>
        public List<SatelliteAssembly> Satellites { get; } = [];

        /// <summary>The assemblies that projects built, as opposed to the ones that packages brought.</summary>
        public List<string> ProjectAssemblies { get; } = [];

        /// <summary>The paths of the files that were found, to add each only once.</summary>
        public HashSet<string> SeenPaths { get; } = new(StringComparer.Ordinal);

        /// <summary>The name of every file a library listed, whether or not the file was picked.</summary>
        public HashSet<string> AccountedForFileNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Locates the files that libraries contribute on the current platform.
    /// </summary>
    /// <param name="libraries">The libraries to get the files of.</param>
    /// <param name="directory">The output directory the libraries' <c>.deps.json</c> file is in.</param>
    /// <param name="runtimeIdentifiers">The runtime identifiers to pick platform-specific files for.</param>
    /// <param name="packageFolders">The folders to look for packages in.</param>
    /// <param name="found">What is found, and what is not, is added to this.</param>
    private static void AddLibraryAssets(
        IEnumerable<DepsLibrary> libraries,
        string directory,
        IReadOnlyList<string> runtimeIdentifiers,
        Lazy<IReadOnlyList<string>> packageFolders,
        FoundFiles found)
    {
        foreach (var library in libraries)
        {
            found.AccountedForFileNames.UnionWith(library.Assets.Select(asset => asset.FileName));

            // A self-contained app carries its own copy of .NET. Scripts run on the installed .NET instead.
            if (library.Type.Equals("runtimepack", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var isProject = library.Type.Equals("project", StringComparison.OrdinalIgnoreCase);

            var libraryAssets = SelectAssets(library, DepsAssetKind.Runtime, runtimeIdentifiers)
                .Concat(SelectAssets(library, DepsAssetKind.Native, runtimeIdentifiers));

            foreach (var asset in libraryAssets)
            {
                var path = LocateAsset(directory, library, asset, packageFolders);

                if (path == null)
                {
                    found.Missing.Add(new MissingDependencyFile(library.Name, library.Version, asset.FileName));
                    continue;
                }

                if (isProject && asset.Kind == DepsAssetKind.Runtime && !found.ProjectAssemblies.Contains(path))
                {
                    found.ProjectAssemblies.Add(path);
                }

                if (found.SeenPaths.Add(path))
                {
                    found.Assets.Add(new ReferenceAsset(path));
                }
            }

            // A resource assembly that is not there only costs a translation, so it is not reported as missing
            foreach (var asset in library.Assets.Where(asset => asset.Kind == DepsAssetKind.Resource))
            {
                var path = LocateAsset(directory, library, asset, packageFolders);

                if (path != null && found.SeenPaths.Add(path))
                {
                    found.Satellites.Add(new SatelliteAssembly(path, asset.Locale!));
                }
            }
        }
    }

    private static (string Path, DepsFile File, DepsLibrary? Owner)? LocateDepsFile(string assemblyPath)
    {
        var assemblyFileName = Path.GetFileName(assemblyPath);
        var ownDepsFileName = Path.GetFileNameWithoutExtension(assemblyPath) + DepsFileExtension;

        foreach (var depsFilePath in GetCandidateDepsFiles(assemblyPath))
        {
            var depsFile = Try.Run(() => DepsFile.Read(depsFilePath));
            if (depsFile == null)
            {
                continue;
            }

            var owner = FindOwner(depsFile, assemblyFileName);

            // The file named after the assembly is about the assembly, whether or not it lists it. Any other file
            // only counts if it does.
            if (owner != null || Path.GetFileName(depsFilePath).Equals(ownDepsFileName, StringComparison.OrdinalIgnoreCase))
            {
                return (depsFilePath, depsFile, owner);
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the library that an assembly file belongs to.
    /// </summary>
    private static DepsLibrary? FindOwner(DepsFile depsFile, string assemblyFileName)
    {
        return depsFile.Libraries.FirstOrDefault(library => library.Assets.Any(asset =>
            asset.Kind == DepsAssetKind.Runtime
            && asset.FileName.Equals(assemblyFileName, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Gets a library and everything it depends on, directly or through other libraries. When the library is not
    /// known, every library in the file counts.
    /// </summary>
    private static IEnumerable<DepsLibrary> GetLibrariesNeededBy(DepsLibrary? owner, DepsFile depsFile)
    {
        if (owner == null)
        {
            return depsFile.Libraries;
        }

        var byKey = new Dictionary<string, DepsLibrary>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in depsFile.Libraries)
        {
            byKey.TryAdd(library.Key, library);
        }

        var needed = new List<DepsLibrary>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<DepsLibrary>();
        pending.Enqueue(owner);
        visited.Add(owner.Key);

        while (pending.Count > 0)
        {
            var library = pending.Dequeue();
            needed.Add(library);

            foreach (var dependencyKey in library.Dependencies)
            {
                if (visited.Add(dependencyKey) && byKey.TryGetValue(dependencyKey, out var dependency))
                {
                    pending.Enqueue(dependency);
                }
            }
        }

        return needed;
    }

    /// <summary>
    /// Picks the files of one kind that a library contributes on the current platform: the files for the most
    /// specific matching runtime identifier, plus any platform-neutral file those don't replace.
    /// </summary>
    private static IEnumerable<DepsAsset> SelectAssets(
        DepsLibrary library,
        DepsAssetKind kind,
        IReadOnlyList<string> runtimeIdentifiers)
    {
        var assets = library.Assets.Where(asset => asset.Kind == kind).ToArray();

        var platformSpecific = runtimeIdentifiers
            .Select(rid => assets
                .Where(asset => rid.Equals(asset.RuntimeIdentifier, StringComparison.OrdinalIgnoreCase))
                .ToArray())
            .FirstOrDefault(matches => matches.Length > 0) ?? [];

        var replaced = platformSpecific
            .Select(asset => asset.FileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return platformSpecific.Concat(assets.Where(asset =>
            asset.RuntimeIdentifier == null && !replaced.Contains(asset.FileName)));
    }

    private static string? LocateAsset(
        string directory,
        DepsLibrary library,
        DepsAsset asset,
        Lazy<IReadOnlyList<string>> packageFolders)
    {
        // In the output directory. Depending on the SDK and on how the project was built, a file sits where
        // "localPath" says, at its path within the package (runtimes/...), or directly in the directory. A
        // resource assembly sits in a sub-directory named after its culture instead.
        var fileName = Path.GetFileName(asset.Path);
        var localCandidates = new[]
        {
            asset.LocalPath,
            asset.Path,
            asset.Kind == DepsAssetKind.Resource ? Path.Combine(asset.Locale ?? "", fileName) : fileName
        };

        foreach (var candidate in localCandidates)
        {
            if (string.IsNullOrEmpty(candidate))
            {
                continue;
            }

            var path = TryGetExistingFile(directory, candidate);
            if (path != null)
            {
                return path;
            }
        }

        if (!library.Type.Equals("package", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // In a package folder, where a class library's packages stay
        var packageDirectory = library.Path ?? $"{library.Name}/{library.Version}".ToLowerInvariant();

        foreach (var packageFolder in packageFolders.Value)
        {
            var path = TryGetExistingFile(Path.Combine(packageFolder, packageDirectory), asset.Path);
            if (path != null)
            {
                return path;
            }
        }

        return null;
    }

    private static string? TryGetExistingFile(string directory, string relativePath)
    {
        var path = Path.GetFullPath(Path.Combine(directory, relativePath));
        return File.Exists(path) ? path : null;
    }

    private static IReadOnlyList<string> GetNuGetPackageFolders(string directory)
    {
        var folders = Try.Run(() =>
        {
            var context = NuGetPathContext.Create(directory);
            return context.FallbackPackageFolders.Prepend(context.UserPackageFolder).ToArray();
        });

        // Reading NuGet's config files failed. Its default folder does not depend on them.
        return folders ?? [SettingsUtility.GetGlobalPackagesFolder(NullSettings.Instance)];
    }

    /// <summary>
    /// Whether the app a <c>.deps.json</c> file belongs to runs on the ASP.NET Core framework, going by the
    /// <c>.runtimeconfig.json</c> file next to it. A class library has no such file.
    /// </summary>
    private static bool RunsOnAspNet(string depsFilePath)
    {
        var runtimeConfigPath = depsFilePath[..^DepsFileExtension.Length] + ".runtimeconfig.json";

        return Try.Run(() =>
        {
            if (!File.Exists(runtimeConfigPath))
            {
                return false;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(runtimeConfigPath));

            if (!document.RootElement.TryGetProperty("runtimeOptions", out var options)
                || options.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var frameworks = new List<JsonElement>();

            if (options.TryGetProperty("framework", out var framework))
            {
                frameworks.Add(framework);
            }

            foreach (var listName in new[] { "frameworks", "includedFrameworks" })
            {
                if (options.TryGetProperty(listName, out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    frameworks.AddRange(list.EnumerateArray());
                }
            }

            return frameworks.Any(f =>
                f.ValueKind == JsonValueKind.Object
                && f.TryGetProperty("name", out var name)
                && name.ValueKind == JsonValueKind.String
                && name.GetString() == DotNetRuntimeVersion.AspNetCoreFrameworkName);
        });
    }
}

/// <summary>
/// A file that a <c>.deps.json</c> file lists but that could not be found.
/// </summary>
/// <param name="LibraryName">The package or project the file belongs to.</param>
/// <param name="LibraryVersion">The version of that package or project.</param>
/// <param name="FileName">The name of the file.</param>
public sealed record MissingDependencyFile(string LibraryName, string LibraryVersion, string FileName);

/// <summary>
/// A resource (satellite) assembly: the resources of another assembly, translated for one culture.
/// </summary>
/// <param name="Path">The path of the file.</param>
/// <param name="Culture">The culture the resources are for, for example <c>de</c>.</param>
public sealed record SatelliteAssembly(string Path, string Culture);
