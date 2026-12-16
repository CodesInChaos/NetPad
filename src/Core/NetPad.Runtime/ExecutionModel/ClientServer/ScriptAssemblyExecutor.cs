using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using NetPad.Assemblies;
using NetPad.DotNet;
using NetPad.ExecutionModel.ScriptServices;
using NetPad.IO;

namespace NetPad.ExecutionModel.ClientServer;

/// <summary>
/// Runs a compiled script assembly in its own collectible <see cref="AssemblyLoadContext"/>.
/// </summary>
public static class ScriptAssemblyExecutor
{
    private static readonly ConcurrentDictionary<string, (Version? Assembly, Version? File)>
        _installedFrameworkAssemblyVersions = new();

    /// <summary>
    /// Loads the script assembly in a new collectible context, invokes its entry point, and unloads the context.
    /// </summary>
    /// <param name="scriptAssemblyPath">The path of the compiled script assembly.</param>
    /// <param name="probingPaths">Directories to search for the script's dependencies.</param>
    /// <param name="dependencyFilePaths">
    /// Files known to be dependencies of the script. They are used ahead of anything found in
    /// <paramref name="probingPaths"/>.
    /// </param>
    /// <exception cref="TargetInvocationException">The script threw; the script's exception is the inner exception.</exception>
    // The caller collects right after this returns, so the context and the script assembly must be out of scope
    // by then. Inlining into the caller would not guarantee that.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Execute(string scriptAssemblyPath, string[] probingPaths, string[] dependencyFilePaths)
    {
        using var context = CreateLoadContext(scriptAssemblyPath, probingPaths, dependencyFilePaths);

        InvokeEntryPoint(context, scriptAssemblyPath);
    }

    internal static UnloadableAssemblyLoadContext CreateLoadContext(
        string scriptAssemblyPath,
        string[] probingPaths,
        string[] dependencyFilePaths)
    {
        var context = new UnloadableAssemblyLoadContext(scriptAssemblyPath);

        context.UseProbing(probingPaths, [IsNotAlreadyLoadedInDefaultContext, IsNewerThanInstalledFramework]);
        context.UseDependencyFiles(dependencyFilePaths);

        return context;
    }

    internal static void InvokeEntryPoint(UnloadableAssemblyLoadContext context, string scriptAssemblyPath)
    {
        var assembly = context.LoadFromAssemblyPath(scriptAssemblyPath);

        Util.Stopwatch.Restart();

        assembly.EntryPoint!.Invoke(null, [Array.Empty<string>()]);

        Util.Stopwatch.Stop();
    }

    /// <summary>
    /// Prevents loading assemblies from probing paths if they are already loaded in the default
    /// AssemblyLoadContext. Loading the same assembly in both the custom ALC and the default ALC
    /// creates type identity splits that cause TypeLoadExceptions.
    /// </summary>
    /// <remarks>
    /// Unless the one that is loaded is older than what is asked for. The default context cannot stand in for a
    /// newer version, so leaving the load to it is sure to fail; the copy at least works for everything that does
    /// not pass the assembly's types between the script and its host.
    /// </remarks>
    private static bool IsNotAlreadyLoadedInDefaultContext(FilePath filePath, AssemblyName assemblyName)
    {
        if (assemblyName.Name == null)
        {
            return true;
        }

        foreach (var loadedAssembly in AssemblyLoadContext.Default.Assemblies)
        {
            var loadedName = loadedAssembly.GetName();

            if (string.Equals(loadedName.Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
            {
                return !CanStandInFor(loadedName.Version, assemblyName.Version);
            }
        }

        return true;
    }

    /// <summary>
    /// Whether an assembly that is loaded can be used where a given version of it is asked for: .NET accepts the
    /// same version or a higher one.
    /// </summary>
    internal static bool CanStandInFor(Version? loadedVersion, Version? requestedVersion)
    {
        return loadedVersion == null || requestedVersion == null || loadedVersion >= requestedVersion;
    }

    /// <summary>
    /// Prevents loading a copy of an assembly that the installed .NET (ASP.NET Core included) also has, unless the
    /// copy is newer. This is the choice .NET makes for an app, and the one the compiler makes when it picks the
    /// script's references, so the script runs against what it was compiled against. Such copies come with a
    /// project's packages (a Microsoft.Extensions.* assembly, say) and, in a self-contained publish directory,
    /// with a whole copy of .NET. Loading one next to the installed assembly also splits type identities the same
    /// way as above.
    /// </summary>
    /// <remarks>
    /// A fix to an assembly is released without changing its assembly version, so when those are the same the file
    /// versions decide, as they do for .NET.
    /// </remarks>
    internal static bool IsNewerThanInstalledFramework(FilePath filePath, AssemblyName assemblyName)
    {
        if (assemblyName.Name == null
            || !InstalledFrameworkAssemblies.PathsByName.TryGetValue(assemblyName.Name, out var installedPath))
        {
            return true;
        }

        var installed = _installedFrameworkAssemblyVersions.GetOrAdd(installedPath, GetVersions);
        if (installed.Assembly == null)
        {
            return true;
        }

        var copy = GetVersions(filePath.Path);
        if (copy.Assembly == null)
        {
            return false;
        }

        return copy.Assembly != installed.Assembly
            ? copy.Assembly > installed.Assembly
            : copy.File != null && installed.File != null && copy.File > installed.File;
    }

    private static (Version? Assembly, Version? File) GetVersions(string assemblyPath)
    {
        return (
            Try.Run(() => AssemblyName.GetAssemblyName(assemblyPath).Version),
            Try.Run(() =>
            {
                var info = FileVersionInfo.GetVersionInfo(assemblyPath);

                return info.FileVersion == null
                    ? null
                    : new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            }));
    }
}
