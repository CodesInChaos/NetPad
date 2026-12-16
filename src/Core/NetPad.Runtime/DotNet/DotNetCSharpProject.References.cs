using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Xml.Linq;
using NetPad.DotNet.References;
using NetPad.IO;
using NuGet.Versioning;
using NuGetSettings = NuGet.Configuration.Settings;
using NuGetSettingsUtility = NuGet.Configuration.SettingsUtility;
using VersionFolderPathResolver = NuGet.Packaging.VersionFolderPathResolver;

namespace NetPad.DotNet;

public partial class DotNetCSharpProject
{
    /// <summary>
    /// Adds a reference to this project.
    /// </summary>
    /// <param name="reference">The reference to add.</param>
    /// <exception cref="InvalidOperationException">When the type of Reference being added is unsupported.</exception>
    public Task AddReferenceAsync(Reference reference)
    {
        if (reference is AssemblyFileReference assemblyFileReference)
        {
            return AddAssemblyFileReferenceAsync(assemblyFileReference);
        }

        if (reference is AssemblyImageReference assemblyImageReference)
        {
            return AddAssemblyImageReferenceAsync(assemblyImageReference);
        }

        if (reference is PackageReference packageReference)
        {
            return AddPackageAsync(packageReference);
        }

        throw new InvalidOperationException($"Unhandled reference type: {reference.GetType().FullName}");
    }

    /// <summary>
    /// Removes a reference to this project.
    /// </summary>
    /// <param name="reference">The reference to remove.</param>
    /// <exception cref="InvalidOperationException">When the type of Reference being removed is unsupported.</exception>
    public Task RemoveReferenceAsync(Reference reference)
    {
        if (reference is AssemblyFileReference assemblyFileReference)
        {
            return RemoveAssemblyFileReferenceAsync(assemblyFileReference);
        }

        if (reference is AssemblyImageReference assemblyImageReference)
        {
            return RemoveAssemblyImageReferenceAsync(assemblyImageReference);
        }

        if (reference is PackageReference packageReference)
        {
            return RemovePackageAsync(packageReference);
        }

        throw new InvalidOperationException($"Unhandled reference type: {reference.GetType().FullName}");
    }

    /// <summary>
    /// Adds references to this project. Assembly files are written to the project file together, so adding many
    /// of them costs one rewrite of the file and not one each.
    /// </summary>
    /// <param name="references">The references to add.</param>
    /// <remarks>
    /// A reference that cannot be added does not keep the others from being added: an assembly file that cannot be
    /// read is left out, as is a package that cannot be restored. The failures are thrown once the rest are added,
    /// as they are if there is one and in an <see cref="AggregateException"/> if there are more.
    /// </remarks>
    public async Task AddReferencesAsync(IEnumerable<Reference> references)
    {
        var all = references.ToArray();
        var failures = new List<ExceptionDispatchInfo?>();

        // Assembly files first. Adding them only touches the project file, where adding a package runs the dotnet
        // CLI and can fail for reasons that have nothing to do with them.
        try
        {
            await AddAssemblyFileReferencesAsync(all.OfType<AssemblyFileReference>());
        }
        catch (Exception ex)
        {
            failures.Add(ExceptionDispatchInfo.Capture(ex));
        }

        foreach (var reference in all)
        {
            if (reference is AssemblyFileReference)
            {
                continue;
            }

            try
            {
                await AddReferenceAsync(reference);
            }
            catch (Exception ex)
            {
                failures.Add(ExceptionDispatchInfo.Capture(ex));
            }
        }

        ThrowIfAny(failures.ToArray());
    }

    /// <summary>
    /// Removes references from this project. Assembly files are removed from the project file together, so
    /// removing many of them costs one rewrite of the file and not one each.
    /// </summary>
    /// <param name="references">The references to remove.</param>
    public async Task RemoveReferencesAsync(IEnumerable<Reference> references)
    {
        var assemblyFileReferences = new List<AssemblyFileReference>();

        foreach (var reference in references)
        {
            if (reference is AssemblyFileReference assemblyFileReference)
            {
                assemblyFileReferences.Add(assemblyFileReference);
            }
            else
            {
                await RemoveReferenceAsync(reference);
            }
        }

        await RemoveAssemblyFileReferencesAsync(assemblyFileReferences);
    }

    private Task AddAssemblyFileReferenceAsync(AssemblyFileReference reference)
    {
        return AddAssemblyFileReferencesAsync([reference]);
    }

    private Task RemoveAssemblyFileReferenceAsync(AssemblyFileReference reference)
    {
        return RemoveAssemblyFileReferencesAsync([reference]);
    }

    /// <summary>
    /// Adds assembly file references to the project.
    /// </summary>
    /// <param name="references">The assembly references to add.</param>
    /// <exception cref="FormatException">Thrown if the project file XML is not formatted properly.</exception>
    private async Task AddAssemblyFileReferencesAsync(IEnumerable<AssemblyFileReference> references)
    {
        var toAdd = references.Where(reference => !_references.Contains(reference)).Distinct().ToArray();
        if (toAdd.Length == 0)
        {
            return;
        }

        await _projectFileLock.WaitAsync();

        try
        {
            var failures = await AddAssembliesToProjectAsync(
                toAdd.Select(reference => new FilePath(reference.AssemblyPath)).ToArray());

            // Only what made it into the project file counts as referenced
            for (var i = 0; i < toAdd.Length; i++)
            {
                if (failures[i] == null)
                {
                    _references.Add(toAdd[i]);
                }
            }

            ThrowIfAny(failures);
        }
        finally
        {
            _projectFileLock.Release();
        }
    }

    /// <summary>
    /// Removes assembly file references from the project.
    /// </summary>
    /// <param name="references">The assembly references to remove.</param>
    /// <exception cref="FormatException">Thrown if the project file XML is not formatted properly.</exception>
    private async Task RemoveAssemblyFileReferencesAsync(IEnumerable<AssemblyFileReference> references)
    {
        var toRemove = references.Where(reference => _references.Contains(reference)).Distinct().ToArray();
        if (toRemove.Length == 0)
        {
            return;
        }

        await _projectFileLock.WaitAsync();

        try
        {
            await RemoveAssembliesFromProjectAsync(toRemove.Select(reference => new FilePath(reference.AssemblyPath)));

            foreach (var reference in toRemove)
            {
                _references.Remove(reference);
            }
        }
        finally
        {
            _projectFileLock.Release();
        }
    }

    /// <summary>
    /// Adds an assembly image reference to the project.
    /// </summary>
    /// <param name="reference">The assembly reference to add.</param>
    /// <exception cref="FormatException">Thrown if the project file XML is not formatted properly.</exception>
    private async Task AddAssemblyImageReferenceAsync(AssemblyImageReference reference)
    {
        if (_references.Contains(reference))
        {
            return;
        }

        await _projectFileLock.WaitAsync();

        try
        {
            var assemblyImage = reference.AssemblyImage;

            var assemblyPath = GetAssemblyImageFilePath(assemblyImage);

            await File.WriteAllBytesAsync(assemblyPath.Path, assemblyImage.Image);

            await AddAssemblyToProjectAsync(assemblyPath);

            _references.Add(reference);
        }
        finally
        {
            _projectFileLock.Release();
        }
    }

    /// <summary>
    /// Removes an assembly image reference to the project.
    /// </summary>
    /// <param name="reference">The assembly reference to remove.</param>
    /// <exception cref="FormatException">Thrown if the project file XML is not formatted properly.</exception>
    private async Task RemoveAssemblyImageReferenceAsync(AssemblyImageReference reference)
    {
        if (!_references.Contains(reference))
        {
            return;
        }

        await _projectFileLock.WaitAsync();

        try
        {
            var assemblyPath = GetAssemblyImageFilePath(reference.AssemblyImage);

            assemblyPath.DeleteIfExists();

            await RemoveAssemblyFromProjectAsync(assemblyPath);

            _references.Remove(reference);
        }
        finally
        {
            _projectFileLock.Release();
        }
    }

    /// <summary>
    /// Adds a NuGet package reference to the project by invoking <c>dotnet add package</c>.
    /// </summary>
    /// <param name="reference">The package to add.</param>
    /// <param name="cancellationToken">Token used to cancel waiting for the process to exit.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the CLI invocation returns a non-zero exit code.
    /// </exception>
    private async Task AddPackageAsync(PackageReference reference, CancellationToken cancellationToken = default)
    {
        if (_references.Contains(reference))
        {
            return;
        }

        await _projectFileLock.WaitAsync();

        try
        {
            var args = new List<string>
            {
                ProjectFilePath.Path,
                "package",
                reference.PackageId,
                "--version", reference.Version,
            };

            if (PackageCacheDirectoryPath is not null)
            {
                args.Add("--package-directory");
                args.Add(PackageCacheDirectoryPath.Path);
            }

            var result = await InvokeDotNetAsync(
                "add",
                args.ToArray(),
                true,
                cancellationToken);

            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"dotnet add package failed: {result.FormattedOutput}");
            }

            _references.Add(reference);
        }
        finally
        {
            _projectFileLock.Release();
        }
    }

    /// <summary>
    /// Removes a NuGet package reference from the project by invoking <c>dotnet remove package</c>.
    /// </summary>
    /// <param name="reference">The package to remove.</param>
    /// <param name="cancellationToken">Token used to cancel waiting for the process to exit.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the CLI invocation returns a non-zero exit code.
    /// </exception>
    private async Task RemovePackageAsync(PackageReference reference, CancellationToken cancellationToken = default)
    {
        if (!_references.Contains(reference))
        {
            return;
        }

        await _projectFileLock.WaitAsync();

        try
        {
            var args = new[]
            {
                ProjectFilePath.Path,
                "package",
                reference.PackageId,
            };

            var result = await InvokeDotNetAsync(
                "remove",
                args,
                true,
                cancellationToken);

            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"dotnet remove package failed: {result.FormattedOutput}");
            }

            // This is needed so that 'project.assets.json' file is updated properly
            await RestoreAsync(null, cancellationToken);

            _references.Remove(reference);
        }
        finally
        {
            _projectFileLock.Release();
        }
    }

    /// <summary>
    /// Determines whether a package has already been extracted to the directory this project restores packages into:
    /// <see cref="PackageCacheDirectoryPath"/>, or NuGet's global packages folder when that is <c>null</c>.
    /// </summary>
    /// <param name="reference">The package to look for.</param>
    /// <returns>
    /// <c>true</c> if the package is fully extracted there; <c>false</c> if it isn't, or its version can't be parsed.
    /// </returns>
    public bool IsPackageInPackageCache(PackageReference reference)
    {
        if (!NuGetVersion.TryParse(reference.Version, out var version))
        {
            return false;
        }

        var packageDirectoryPath = PackageCacheDirectoryPath?.Path
                                   ?? NuGetSettingsUtility.GetGlobalPackagesFolder(
                                       NuGetSettings.LoadDefaultSettings(ProjectDirectoryPath.Path));

        // NuGet writes these files last when it extracts a package, so a folder left by an interrupted download
        // doesn't count.
        var resolver = new VersionFolderPathResolver(packageDirectoryPath);
        return File.Exists(resolver.GetNupkgMetadataPath(reference.PackageId, version))
            || File.Exists(resolver.GetHashPath(reference.PackageId, version));
    }

    private async Task AddAssemblyToProjectAsync(FilePath assemblyPath)
    {
        ThrowIfAny(await AddAssembliesToProjectAsync([assemblyPath]));
    }

    private Task RemoveAssemblyFromProjectAsync(FilePath assemblyPath)
    {
        return RemoveAssembliesFromProjectAsync([assemblyPath]);
    }

    /// <summary>
    /// Adds assemblies to the project file, writing the file once. An assembly that cannot be read does not keep
    /// the others from being added.
    /// </summary>
    /// <returns>
    /// For each assembly, in the order given: why it could not be added, or <c>null</c> if it is in the project
    /// file now.
    /// </returns>
    private async Task<ExceptionDispatchInfo?[]> AddAssembliesToProjectAsync(IReadOnlyList<FilePath> assemblyPaths)
    {
        var xmlDoc = XDocument.Load(ProjectFilePath.Path);

        var root = xmlDoc.Elements("Project").FirstOrDefault();

        if (root == null)
        {
            throw new FormatException("Project XML file is not formatted correctly.");
        }

        var failures = new ExceptionDispatchInfo?[assemblyPaths.Count];
        var changed = false;

        for (var i = 0; i < assemblyPaths.Count; i++)
        {
            var assemblyPath = assemblyPaths[i];

            // Check if it is already added
            if (FindAssemblyReferenceElement(assemblyPath, xmlDoc) != null)
            {
                continue;
            }

            string assemblyFullName;

            try
            {
                assemblyFullName = AssemblyName.GetAssemblyName(assemblyPath.Path).FullName;
            }
            catch (Exception ex)
            {
                failures[i] = ExceptionDispatchInfo.Capture(ex);
                continue;
            }

            var referenceGroup = root.Elements("ItemGroup").FirstOrDefault(g => g.Elements("Reference").Any());

            if (referenceGroup == null)
            {
                referenceGroup = new XElement("ItemGroup");
                root.Add(referenceGroup);
            }

            var referenceElement = new XElement("Reference");

            referenceElement.SetAttributeValue("Include", assemblyFullName);

            var hintPathElement = new XElement("HintPath");
            hintPathElement.SetValue(assemblyPath);
            referenceElement.Add(hintPathElement);

            referenceGroup.Add(referenceElement);
            changed = true;
        }

        if (changed)
        {
            await File.WriteAllTextAsync(ProjectFilePath.Path, xmlDoc.ToString());
        }

        return failures;
    }

    private static void ThrowIfAny(ExceptionDispatchInfo?[] failures)
    {
        var failed = failures.OfType<ExceptionDispatchInfo>().ToArray();

        if (failed.Length == 1)
        {
            failed[0].Throw();
        }

        if (failed.Length > 1)
        {
            // One of them can itself be several failures put together
            throw new AggregateException(failed
                .Select(failure => failure.SourceException)
                .SelectMany(exception => exception is AggregateException aggregate
                    ? aggregate.InnerExceptions.AsEnumerable()
                    : [exception]));
        }
    }

    private async Task RemoveAssembliesFromProjectAsync(IEnumerable<FilePath> assemblyPaths)
    {
        var xmlDoc = XDocument.Load(ProjectFilePath.Path);

        var root = xmlDoc.Elements("Project").FirstOrDefault();

        if (root == null)
        {
            throw new FormatException("Project XML file is not formatted correctly.");
        }

        var changed = false;

        foreach (var assemblyPath in assemblyPaths)
        {
            var referenceElementToRemove = FindAssemblyReferenceElement(assemblyPath, xmlDoc);

            if (referenceElementToRemove != null)
            {
                referenceElementToRemove.Remove();
                changed = true;
            }
        }

        if (changed)
        {
            await File.WriteAllTextAsync(ProjectFilePath.Path, xmlDoc.ToString());
        }
    }

    /// <summary>
    /// The file an assembly image is written to in the project directory. The name ends with a hash of the image,
    /// so a changed image of the same assembly gets a new file.
    /// </summary>
    private FilePath GetAssemblyImageFilePath(AssemblyImage assemblyImage)
    {
        var name = Path.GetFileNameWithoutExtension(assemblyImage.ConstructAssemblyFileName());
        var hash = Convert.ToHexString(SHA256.HashData(assemblyImage.Image), 0, 8).ToLowerInvariant();

        return ProjectDirectoryPath.CombineFilePath($"{name}.{hash}.dll");
    }

    private XElement? FindAssemblyReferenceElement(FilePath assemblyPath, XDocument xmlDoc)
    {
        var root = xmlDoc.Elements("Project").First();

        var itemGroups = root.Elements("ItemGroup");
        foreach (var itemGroup in itemGroups)
        {
            var assemblyReferenceElements = itemGroup.Elements("Reference");

            foreach (var assemblyReferenceElement in assemblyReferenceElements)
            {
                if (assemblyReferenceElement.Elements("HintPath").Any(hp => hp.Value == assemblyPath))
                {
                    return assemblyReferenceElement;
                }
            }
        }

        return null;
    }
}
