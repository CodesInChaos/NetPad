using NetPad.DotNet;
using NetPad.DotNet.References;
using NetPad.Packages;

namespace NetPad.Compilation.Scripts.Dependencies;

/// <summary>
/// A reference (ex. assembly or nuget package) required to run a script.
/// </summary>
/// <param name="Reference">The reference required by the script to run.</param>
/// <param name="Dependant">Which components need this dependency.</param>
/// <param name="LoadStrategy">The manner in which this dependency will be deployed and loaded.</param>
public record ReferenceDependency(Reference Reference, Dependant Dependant, DependencyLoadStrategy LoadStrategy)
{
    public ReferenceAsset[] Assets { get; private set; } = [];

    /// <summary>
    /// Whether an assembly file brings along the files its <c>.deps.json</c> file says it depends on (see
    /// <see cref="NetPad.DotNet.References.AssemblyFileDependencies"/>). Set this for a reference the user added:
    /// an assembly in the output of the project it was built from, or that whole folder. Leave it off for an
    /// assembly NetPad supplies itself: the <c>.deps.json</c> file beside one of those lists NetPad's own packages.
    /// </summary>
    public bool IncludeAssemblyFileDependencies { get; init; }

    /// <summary>
    /// What the reference's <c>.deps.json</c> file says it depends on. Only set, once assets are loaded, when
    /// <see cref="IncludeAssemblyFileDependencies"/> is on and the reference is an assembly file or a folder.
    /// </summary>
    public AssemblyFileDependencies? AssemblyFileDependencies { get; private set; }

    public async Task LoadAssetsAsync(
        DotNetFrameworkVersion dotNetFrameworkVersion,
        IPackageProvider packageProvider,
        CancellationToken cancellationToken = default)
    {
        if (IncludeAssemblyFileDependencies)
        {
            AssemblyFileDependencies = AssemblyFileDependencies.ResolveFor(Reference);
        }

        // A folder is nothing but the files that were just worked out
        if (AssemblyFileDependencies != null && Reference is AssemblyFolderReference)
        {
            Assets = AssemblyFileDependencies.Assets.ToArray();
            return;
        }

        var assets = await Reference.GetAssetsAsync(dotNetFrameworkVersion, packageProvider, cancellationToken);

        if (AssemblyFileDependencies != null)
        {
            assets.AddRange(AssemblyFileDependencies.Assets);
        }

        Assets = assets.ToArray();
    }
}
