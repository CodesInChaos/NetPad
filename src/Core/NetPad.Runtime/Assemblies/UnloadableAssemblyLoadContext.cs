using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using NetPad.IO;

namespace NetPad.Assemblies;

/// <summary>
/// Initializes a collectible <see cref="AssemblyLoadContext"/> that will attempt to unload any loaded assemblies
/// when disposed.
/// </summary>
public sealed class UnloadableAssemblyLoadContext() : AssemblyLoadContext(isCollectible: true), IDisposable
{
    private readonly AssemblyDependencyResolver? _resolver;
    private bool _unloaded;
    private IList<string> _probingPaths = [];
    private IList<Func<FilePath, AssemblyName, bool>> _probedAssemblyUseConditions = [];
    private Dictionary<string, (string Path, Version? Version)>? _assembliesInProbingPaths;
    private Dictionary<string, (string Path, Version? Version)> _dependencyAssemblies = new();
    private Dictionary<(string Name, string Culture), string> _dependencySatelliteAssemblies = new();
    private List<string> _dependencyNativeLibraries = [];

    // A context is created for every run of a script, in a process that outlives the runs. The files it looks at
    // are mostly the same each time, so what was read from them is kept for as long as they do not change.
    private static readonly ConcurrentDictionary<string, (DateTime LastWriteTimeUtc, AssemblyName? Name)>
        _assemblyNames = new();

    /// <summary>
    /// Initializes a collectible <see cref="AssemblyLoadContext"/> that will attempt to unload any loaded assemblies
    /// when disposed.
    /// </summary>
    /// <param name="mainAssemblyPath">The main assembly this AssemblyLoadContext was created for.
    /// Providing this path will enable this AssemblyLoadContext to find and load assemblies located
    /// in the same directory.
    /// </param>
    public UnloadableAssemblyLoadContext(string mainAssemblyPath) : this()
    {
        _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
    }

    /// <summary>
    /// Adds specified paths to list of locations to scan for assemblies during assembly loading.
    /// </summary>
    /// <param name="probingPaths">Directory paths to probe for assemblies.</param>
    /// <param name="probedAssemblyUseConditions">An assembly must pass all these checks to be loaded from an
    /// assembly found while scanning probe paths. If one of these conditions fail, the assembly will not be
    /// loaded from the probed assembly and will be loaded from the default assembly load context instead.
    /// </param>
    public UnloadableAssemblyLoadContext UseProbing(
        IList<string> probingPaths,
        IList<Func<FilePath, AssemblyName, bool>>? probedAssemblyUseConditions = null)
    {
        _probingPaths = probingPaths;
        _probedAssemblyUseConditions = probedAssemblyUseConditions ?? [];

        return this;
    }

    /// <summary>
    /// Adds files that are known to be dependencies: managed assemblies and native libraries. They are loaded ahead
    /// of anything found by scanning probing paths, so the exact file that was picked for a dependency is the one
    /// that gets loaded, even when a probing path has another file of the same name. A resource assembly among
    /// them is loaded when its assembly is asked for in its culture.
    /// </summary>
    /// <param name="dependencyFilePaths">The paths of the files.</param>
    public UnloadableAssemblyLoadContext UseDependencyFiles(IList<string> dependencyFilePaths)
    {
        var assemblies = new Dictionary<string, (string Path, Version? Version)>();
        var satelliteAssemblies = new Dictionary<(string Name, string Culture), string>(SatelliteKeyComparer.Instance);
        var nativeLibraries = new List<string>();

        foreach (var filePath in dependencyFilePaths)
        {
            var name = GetAssemblyNameOrNull(filePath);

            if (name == null)
            {
                nativeLibraries.Add(filePath);
            }
            else if (!string.IsNullOrEmpty(name.CultureName))
            {
                // Resource assemblies of different cultures share a name, so they are kept apart from the rest
                if (name.Name != null)
                {
                    satelliteAssemblies.TryAdd((name.Name, name.CultureName), filePath);
                }
            }
            else
            {
                AddUnlessLowerVersion(assemblies, name, filePath);
            }
        }

        _dependencyAssemblies = assemblies;
        _dependencySatelliteAssemblies = satelliteAssemblies;
        _dependencyNativeLibraries = nativeLibraries;

        return this;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // First attempt to resolve assembly using resolver
        var assemblyPath = _resolver?.ResolveAssemblyToPath(assemblyName);
        if (assemblyPath != null)
        {
            return LoadFromAssemblyPath(assemblyPath);
        }

        // A resource assembly is only ever one of the files known to be dependencies. Failing that, .NET looks
        // for it in a culture sub-directory beside the assembly it belongs to.
        if (!string.IsNullOrEmpty(assemblyName.CultureName))
        {
            return assemblyName.Name != null
                   && _dependencySatelliteAssemblies.TryGetValue(
                       (assemblyName.Name, assemblyName.CultureName),
                       out var satellitePath)
                   && File.Exists(satellitePath)
                ? LoadFromAssemblyPath(satellitePath)
                : null;
        }

        // If not found, try the files known to be dependencies, then scan probe paths
        var probedAssembly = SearchForAssemblyInDependencyFiles(assemblyName)
                             ?? SearchForAssemblyInProbingPaths(assemblyName);
        if (probedAssembly != null && File.Exists(probedAssembly))
        {
            var useProbedAssembly =
                _probedAssemblyUseConditions.Count == 0
                || _probedAssemblyUseConditions.All(condition => condition(probedAssembly, assemblyName));

            if (useProbedAssembly)
            {
                return LoadFromAssemblyPath(probedAssembly);
            }
        }

        // If still not found, attempt to load from default load context
        return base.Load(assemblyName);
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        // First try the resolver (looks next to the main assembly)
        var libraryPath = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (libraryPath != null)
        {
            return NativeLibrary.Load(libraryPath);
        }

        // Then the native libraries known to be dependencies
        foreach (var filePath in _dependencyNativeLibraries)
        {
            if (IsNativeLibraryNamed(filePath, unmanagedDllName) && NativeLibrary.TryLoad(filePath, out var handle))
            {
                return handle;
            }
        }

        // Then search probing paths for the native library
        foreach (var probingPath in _probingPaths)
        {
            if (!Directory.Exists(probingPath))
            {
                continue;
            }

            foreach (var filePath in Directory.GetFiles(probingPath))
            {
                if (!IsNativeLibraryNamed(filePath, unmanagedDllName))
                {
                    continue;
                }

                if (NativeLibrary.TryLoad(filePath, out var handle))
                {
                    return handle;
                }
            }
        }

        return base.LoadUnmanagedDll(unmanagedDllName);
    }

    /// <summary>
    /// Whether a file is the native library that code asked for by name. Code names a library without the parts
    /// that differ by platform, so <c>e_sqlite3</c> is <c>libe_sqlite3.so</c> on Linux and <c>e_sqlite3.dll</c> on
    /// Windows.
    /// </summary>
    internal static bool IsNativeLibraryNamed(string filePath, string unmanagedDllName)
    {
        var fileName = Path.GetFileName(filePath);
        var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filePath);

        return fileName.Equals(unmanagedDllName, StringComparison.OrdinalIgnoreCase)
               || fileNameWithoutExtension.Equals(unmanagedDllName, StringComparison.OrdinalIgnoreCase)
               || fileNameWithoutExtension.Equals("lib" + unmanagedDllName, StringComparison.OrdinalIgnoreCase)
               || fileName.Equals("lib" + unmanagedDllName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class SatelliteKeyComparer : IEqualityComparer<(string Name, string Culture)>
    {
        public static SatelliteKeyComparer Instance { get; } = new();

        public bool Equals((string Name, string Culture) x, (string Name, string Culture) y)
        {
            return StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name)
                   && StringComparer.OrdinalIgnoreCase.Equals(x.Culture, y.Culture);
        }

        public int GetHashCode((string Name, string Culture) key)
        {
            return HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(key.Name),
                StringComparer.OrdinalIgnoreCase.GetHashCode(key.Culture));
        }
    }

    public Assembly LoadFrom(byte[] assemblyBytes)
    {
        if (_unloaded)
        {
            throw new InvalidOperationException("Assemblies have been unloaded. You cannot load a new assembly");
        }

        using var stream = new MemoryStream(assemblyBytes);
        var assembly = LoadFromStream(stream);
        return assembly;
    }

    private string? SearchForAssemblyInDependencyFiles(AssemblyName assemblyName)
    {
        return assemblyName.Name != null
               && _dependencyAssemblies.TryGetValue(assemblyName.Name, out var match)
            ? match.Path
            : null;
    }

    /// <summary>
    /// Records where an assembly can be loaded from. Assemblies are keyed by simple name (without version) to
    /// allow version roll-forward, matching the .NET runtime's native behavior. When an assembly turns up more
    /// than once, the highest version is kept.
    /// </summary>
    private static void AddUnlessLowerVersion(
        Dictionary<string, (string Path, Version? Version)> assemblies,
        AssemblyName name,
        string filePath)
    {
        if (name.Name == null)
        {
            return;
        }

        if (!assemblies.TryGetValue(name.Name, out var existing)
            || (name.Version != null && (existing.Version == null || name.Version > existing.Version)))
        {
            assemblies[name.Name] = (filePath, name.Version);
        }
    }

    /// <summary>
    /// Reads the name of a managed assembly, or returns <c>null</c> if the file is not one.
    /// </summary>
    private static AssemblyName? GetAssemblyNameOrNull(string filePath)
    {
        // Most files that are not assemblies can be told by their name, without opening them: native libraries
        // on Linux and macOS, and the documentation files that sit beside the assemblies of a package.
        var extension = Path.GetExtension(filePath);
        if (!extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var lastWriteTimeUtc = Try.Run(() => File.GetLastWriteTimeUtc(filePath));

        if (_assemblyNames.TryGetValue(filePath, out var cached) && cached.LastWriteTimeUtc == lastWriteTimeUtc)
        {
            return cached.Name;
        }

        var name = Try.Run(() => AssemblyName.GetAssemblyName(filePath));
        _assemblyNames[filePath] = (lastWriteTimeUtc, name);

        return name;
    }

    private string? SearchForAssemblyInProbingPaths(AssemblyName assemblyName)
    {
        if (_probingPaths.Count == 0)
        {
            return null;
        }

        if (_assembliesInProbingPaths == null)
        {
            _assembliesInProbingPaths = new Dictionary<string, (string Path, Version? Version)>();
            foreach (var probingPath in _probingPaths)
            {
                if (!Directory.Exists(probingPath))
                {
                    continue;
                }

                foreach (var filePath in Directory.GetFiles(probingPath))
                {
                    var name = GetAssemblyNameOrNull(filePath);
                    if (name != null)
                    {
                        AddUnlessLowerVersion(_assembliesInProbingPaths, name, filePath);
                    }
                }
            }
        }

        return assemblyName.Name != null
            && _assembliesInProbingPaths.TryGetValue(assemblyName.Name, out var match)
            ? match.Path
            : null;
    }

    public void Dispose()
    {
        try
        {
            if (_unloaded)
            {
                return;
            }

            Unload();
        }
        finally
        {
            _unloaded = true;
        }
    }
}
