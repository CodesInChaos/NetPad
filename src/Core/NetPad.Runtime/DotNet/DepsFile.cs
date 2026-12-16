using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetPad.DotNet;

/// <summary>
/// What a build recorded in a project's <c>{name}.deps.json</c> file: the libraries the project needs to run and
/// the files each one contributes.
/// </summary>
/// <param name="TargetName">
/// The name of the target the libraries were read from, for example <c>.NETCoreApp,Version=v10.0</c> or
/// <c>.NETCoreApp,Version=v10.0/linux-x64</c>. <c>null</c> if the file has no targets.
/// </param>
/// <param name="Libraries">The libraries of that target, in the order the file lists them.</param>
public sealed record DepsFile(string? TargetName, IReadOnlyList<DepsLibrary> Libraries)
{
    private static readonly Regex _netCoreAppVersion = new(
        @"^\.NETCoreApp,Version=v(\d+)\.",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// The major version of .NET the project was built for, or <c>null</c> if it was not built for .NET (Core).
    /// </summary>
    public int? NetCoreAppMajorVersion
    {
        get
        {
            var match = TargetName == null ? null : _netCoreAppVersion.Match(TargetName);
            return match?.Success == true ? int.Parse(match.Groups[1].Value) : null;
        }
    }

    /// <summary>
    /// Reads a <c>.deps.json</c> file.
    /// </summary>
    /// <param name="depsFilePath">The path to the <c>.deps.json</c> file.</param>
    public static DepsFile Read(string depsFilePath)
    {
        return Parse(File.ReadAllText(depsFilePath));
    }

    /// <summary>
    /// Reads the contents of a <c>.deps.json</c> file.
    /// </summary>
    /// <param name="depsJson">The contents of the file.</param>
    public static DepsFile Parse(string depsJson)
    {
        using var document = JsonDocument.Parse(depsJson);
        var root = document.RootElement;

        if (!TryGetObject(root, "targets", out var targets))
        {
            return new DepsFile(null, []);
        }

        // The file can hold a target per runtime identifier. "runtimeTarget" names the one the project runs as.
        var runtimeTargetName = GetRuntimeTargetName(root);
        JsonProperty? target = null;

        foreach (var candidate in targets.EnumerateObject())
        {
            target ??= candidate;

            if (candidate.Name == runtimeTargetName)
            {
                target = candidate;
                break;
            }
        }

        if (target == null || target.Value.Value.ValueKind != JsonValueKind.Object)
        {
            return new DepsFile(runtimeTargetName, []);
        }

        TryGetObject(root, "libraries", out var libraryInfos);

        var libraries = target.Value.Value.EnumerateObject()
            .Select(library => ParseLibrary(library, libraryInfos))
            .OfType<DepsLibrary>()
            .ToArray();

        return new DepsFile(target.Value.Name, libraries);
    }

    private static string? GetRuntimeTargetName(JsonElement root)
    {
        if (!root.TryGetProperty("runtimeTarget", out var runtimeTarget))
        {
            return null;
        }

        return runtimeTarget.ValueKind switch
        {
            JsonValueKind.String => runtimeTarget.GetString(),
            JsonValueKind.Object => GetString(runtimeTarget, "name"),
            _ => null
        };
    }

    private static DepsLibrary? ParseLibrary(JsonProperty library, JsonElement libraryInfos)
    {
        // Libraries are keyed as "{name}/{version}"
        var separatorIndex = library.Name.IndexOf('/');
        if (separatorIndex <= 0 || library.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? type = null;
        string? path = null;

        if (libraryInfos.ValueKind == JsonValueKind.Object
            && libraryInfos.TryGetProperty(library.Name, out var info)
            && info.ValueKind == JsonValueKind.Object)
        {
            type = GetString(info, "type");
            path = GetString(info, "path");
        }

        var dependencies = TryGetObject(library.Value, "dependencies", out var dependenciesElement)
            ? dependenciesElement.EnumerateObject()
                .Where(dependency => dependency.Value.ValueKind == JsonValueKind.String)
                .Select(dependency => $"{dependency.Name}/{dependency.Value.GetString()}")
                .ToArray()
            : [];

        var assets = new List<DepsAsset>();
        AddAssets(library.Value, "runtime", DepsAssetKind.Runtime, assets);
        AddAssets(library.Value, "native", DepsAssetKind.Native, assets);
        AddAssets(library.Value, "resources", DepsAssetKind.Resource, assets);
        AddRuntimeTargetAssets(library.Value, assets);

        return new DepsLibrary(
            library.Name[..separatorIndex],
            library.Name[(separatorIndex + 1)..],
            type ?? "package",
            path,
            dependencies,
            assets);
    }

    private static void AddAssets(JsonElement library, string propertyName, DepsAssetKind kind, List<DepsAsset> assets)
    {
        if (!TryGetObject(library, propertyName, out var group))
        {
            return;
        }

        foreach (var asset in group.EnumerateObject())
        {
            var locale = kind == DepsAssetKind.Resource ? GetString(asset.Value, "locale") : null;

            // A resource assembly is no use without the culture it is for
            if (kind == DepsAssetKind.Resource && string.IsNullOrEmpty(locale))
            {
                continue;
            }

            assets.Add(new DepsAsset(asset.Name, kind, null, GetString(asset.Value, "localPath"), locale));
        }
    }

    private static void AddRuntimeTargetAssets(JsonElement library, List<DepsAsset> assets)
    {
        if (!TryGetObject(library, "runtimeTargets", out var group))
        {
            return;
        }

        foreach (var asset in group.EnumerateObject())
        {
            var kind = GetString(asset.Value, "assetType") switch
            {
                "runtime" => DepsAssetKind.Runtime,
                "native" => DepsAssetKind.Native,
                _ => (DepsAssetKind?)null
            };

            var runtimeIdentifier = GetString(asset.Value, "rid");

            if (kind == null || string.IsNullOrEmpty(runtimeIdentifier))
            {
                continue;
            }

            assets.Add(new DepsAsset(asset.Name, kind.Value, runtimeIdentifier, GetString(asset.Value, "localPath")));
        }
    }

    private static bool TryGetObject(JsonElement element, string propertyName, out JsonElement value)
    {
        return element.TryGetProperty(propertyName, out value) && value.ValueKind == JsonValueKind.Object;
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.ValueKind == JsonValueKind.Object
               && element.TryGetProperty(propertyName, out var value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}

/// <summary>
/// A library that a project needs to run, as recorded in a <c>.deps.json</c> file.
/// </summary>
/// <param name="Name">The package ID or project name.</param>
/// <param name="Version">The version.</param>
/// <param name="Type">
/// What the library is: <c>package</c>, <c>project</c>, or <c>runtimepack</c> for the copy of .NET that a
/// self-contained app carries.
/// </param>
/// <param name="Path">A package's folder, relative to a package folder. <c>null</c> for a project.</param>
/// <param name="Dependencies">The <c>{name}/{version}</c> keys of the libraries this one depends on.</param>
/// <param name="Assets">The files the library contributes when the project runs.</param>
public sealed record DepsLibrary(
    string Name,
    string Version,
    string Type,
    string? Path,
    IReadOnlyList<string> Dependencies,
    IReadOnlyList<DepsAsset> Assets)
{
    /// <summary>
    /// The key this library is listed under in the <c>.deps.json</c> file.
    /// </summary>
    public string Key => $"{Name}/{Version}";
}

/// <summary>
/// A file that a library contributes when a project runs.
/// </summary>
/// <param name="Path">
/// The file's path within its package, for example <c>lib/net8.0/Humanizer.dll</c> or
/// <c>runtimes/linux-x64/native/libe_sqlite3.so</c>.
/// </param>
/// <param name="Kind">Whether the file is a managed assembly, a native library or a resource assembly.</param>
/// <param name="RuntimeIdentifier">
/// The runtime identifier the file is for, or <c>null</c> if it is used on every platform.
/// </param>
/// <param name="LocalPath">
/// Where the build copied the file, relative to the project's output directory. Only newer SDKs record it.
/// </param>
/// <param name="Locale">The culture a resource assembly is for, for example <c>de</c>. <c>null</c> for any other file.</param>
public sealed record DepsAsset(
    string Path,
    DepsAssetKind Kind,
    string? RuntimeIdentifier,
    string? LocalPath,
    string? Locale = null)
{
    /// <summary>
    /// The file's name, without any directory.
    /// </summary>
    public string FileName => System.IO.Path.GetFileName(LocalPath ?? Path);
}

/// <summary>
/// The kind of file a <see cref="DepsAsset"/> is.
/// </summary>
public enum DepsAssetKind
{
    /// <summary>A managed assembly.</summary>
    Runtime,

    /// <summary>A native library.</summary>
    Native,

    /// <summary>A resource (satellite) assembly: the resources of another assembly, translated for one culture.</summary>
    Resource
}
