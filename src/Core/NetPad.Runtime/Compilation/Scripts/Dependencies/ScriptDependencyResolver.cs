using NetPad.Data;
using NetPad.Data.Metadata;
using NetPad.DotNet;
using NetPad.DotNet.References;
using NetPad.Packages;
using NetPad.Scripts;

namespace NetPad.Compilation.Scripts.Dependencies;

public class ScriptDependencyResolver(
    IDataConnectionResourcesCache dataConnectionResourcesCache,
    IPackageProvider packageProvider) : IScriptDependencyResolver
{
    /// <summary>
    /// Gets all dependencies a script needs to run.
    /// </summary>
    public async Task<ScriptDependencies> GetDependenciesAsync(
        Script script,
        Action<ScriptDependencyResolutionProgress>? reportProgress,
        CancellationToken cancellationToken)
    {
        var references = new List<ReferenceDependency>();
        var code = new List<CodeDependency>();

        // Add script references, and the references of the files the script loads with #load directives
        references.AddRange(ScriptLoads.ReferencesOf(script)
            .Select(x => new ReferenceDependency(x, Dependant.Script, DependencyLoadStrategy.LoadInPlace)
            {
                IncludeAssemblyFileDependencies = true
            }));

        if (cancellationToken.IsCancellationRequested)
        {
            return new(references, code);
        }

        // Add data connection resources
        if (script.DataConnection != null)
        {
            await AddDataConnectionResourcesAsync(
                script.DataConnection,
                script.Config.TargetFrameworkVersion,
                references,
                code,
                reportProgress,
                cancellationToken);
        }

        // Add built-in assemblies needed to run script
        references.AddRange(((IScriptDependencyResolver)this).GetUserVisibleAssemblies()
            .Select(assemblyPath => new ReferenceDependency(
                new AssemblyFileReference(assemblyPath),
                Dependant.Shared,
                DependencyLoadStrategy.DeployAndLoad))
        );

        if (cancellationToken.IsCancellationRequested)
        {
            return new(references, code);
        }

        reportProgress?.Invoke(new ScriptDependencyResolutionProgress.LoadingReferenceAssets());

        Task.WaitAll(references
                .Select(d => d.LoadAssetsAsync(
                    script.Config.TargetFrameworkVersion,
                    packageProvider,
                    cancellationToken))
                .ToArray(),
            cancellationToken
        );

        var dependencies = new ScriptDependencies(references, code);

        foreach (var reference in references)
        {
            if (reference.AssemblyFileDependencies is not { } fileDependencies)
            {
                continue;
            }

            dependencies.Warnings.AddRange(fileDependencies.GetWarnings(reference.Reference));
            dependencies.CompilationHints.AddRange(fileDependencies.GetCompilationHints(
                reference.Reference,
                script.Config.TargetFrameworkVersion,
                script.Config.UseAspNet));
        }

        return dependencies;
    }

    private async Task AddDataConnectionResourcesAsync(
        DataConnection dataConnection,
        DotNetFrameworkVersion targetFrameworkVersion,
        List<ReferenceDependency> references,
        List<CodeDependency> code,
        Action<ScriptDependencyResolutionProgress>? reportProgress,
        CancellationToken cancellationToken)
    {
        Action<DataConnectionSetupStage>? reportStage = reportProgress == null
            ? null
            : stage => reportProgress(new ScriptDependencyResolutionProgress.SettingUpDataConnection(stage));

        var connectionResources = await dataConnectionResourcesCache.GetResourcesAsync(
            dataConnection,
            targetFrameworkVersion,
            reportStage,
            cancellationToken);

        var applicationCode = connectionResources.SourceCode?.ApplicationCode;
        if (applicationCode?.Count > 0)
        {
            code.Add(new CodeDependency(applicationCode));
        }

        var requiredReferences = connectionResources.RequiredReferences;
        if (requiredReferences?.Length > 0)
        {
            references.AddRange(requiredReferences
                .Select(x => new ReferenceDependency(x, Dependant.Shared, DependencyLoadStrategy.DeployAndLoad)));
        }

        if (connectionResources.Assembly != null)
        {
            references.Add(new ReferenceDependency(
                new AssemblyImageReference(connectionResources.Assembly),
                Dependant.Shared,
                DependencyLoadStrategy.DeployAndLoad));
        }
    }
}
