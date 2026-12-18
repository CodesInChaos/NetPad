using System.IO;
using System.Reflection;
using Microsoft.CodeAnalysis;
using NetPad.Common;
using NetPad.Compilation;
using NetPad.Compilation.Scripts;
using NetPad.Configuration;
using NetPad.Data;
using NetPad.DotNet;
using NetPad.DotNet.References;
using NetPad.IO;
using NetPad.Packages;
using NetPad.Presentation;
using O2Html;
using SourceCodeCollection = NetPad.DotNet.CodeAnalysis.SourceCodeCollection;

namespace NetPad.ExecutionModel.External;

public partial class ExternalScriptRunner
{
    private readonly ICodeParser _codeParser;
    private readonly ICodeCompiler _codeCompiler;
    private readonly IPackageProvider _packageProvider;
    private readonly Settings _settings;

    private async Task<DeploymentDirectory?> BuildAndDeployAsync(RunOptions runOptions, bool noCache, bool forceRebuild)
    {
        // The files the script loads, for what is built. The fingerprint of the deployment directory has them as
        // they are when it is taken, which is the same unless one of them changes in between.
        var loads = ScriptLoads.Of(_script);

        var deploymentDirectory = noCache
            ? _deploymentCache.CreateTempDeploymentDirectory()
            : _deploymentCache.GetOrCreateDeploymentDirectory(_script, forceRebuild);

        if (deploymentDirectory.ContainsDeployment)
        {
            return deploymentDirectory;
        }

        var deployDependencies = await BuildAsync(runOptions, loads);
        if (deployDependencies == null)
        {
            // Nothing is going to be deployed to the directory, and the caller is not told of it
            DeleteUnusedDirectory(deploymentDirectory);
            return null;
        }

        // A deployment made while a reference has files missing must not be reused. Once the files are back,
        // nothing the cache goes by has changed, so it would go on being used without them.
        // Nor one of files the script loads that changed after the fingerprint was taken: what it has is not what
        // the fingerprint says.
        var loadsChanged = !loads.HasSameFilesAs(deployDependencies.ParsingResult.ExpandedUserCode?.Loads);

        if ((deployDependencies.FilesAreMissing || loadsChanged) && !deploymentDirectory.IsTemporary)
        {
            DeleteUnusedDirectory(deploymentDirectory);
            deploymentDirectory = _deploymentCache.CreateTempDeploymentDirectory();
        }

        _ = _appStatusMessagePublisher.PublishTransientAsync(_script.Id, "Preparing...");
        var deploymentInfo = await DeployAsync(deploymentDirectory, deployDependencies);
        deploymentDirectory.SaveDeploymentInfo(deploymentInfo);
        return deploymentDirectory;
    }

    private static void DeleteUnusedDirectory(DeploymentDirectory deploymentDirectory)
    {
        Try.Run(() => Directory.Delete(deploymentDirectory.Path, true));
    }

    private async Task<DeployDependencies?> BuildAsync(RunOptions runOptions, ScriptLoads loads)
    {
        var references = new List<Reference>();
        var additionalCode = new SourceCodeCollection();

        // Add script references, and the references of the files the script loads with #load directives
        var scriptReferences = ScriptLoads.ReferencesOf(_script, loads);

        references.AddRange(scriptReferences);

        // TODO find another way. 2 issues with this:
        // 1. It increases build time because it has to resolve dependency graph of package, download missing...etc
        // 2. Version is explicit
        references.Add(new PackageReference(
            "Microsoft.AspNetCore.DataProtection.Extensions",
            "Microsoft.AspNetCore.DataProtection.Extensions",
            "6.0.36"));

        // Add data connection resources
        if (_script.DataConnection != null)
        {
            var dcResources = await GetDataConnectionResourcesAsync(_script.DataConnection);

            if (dcResources.Code.Count > 0)
            {
                additionalCode.AddRange(dcResources.Code);
            }

            if (dcResources.References.Count > 0)
            {
                references.AddRange(dcResources.References);
            }
        }

        // Resolve all assembly images
        var images = references
            .Select(r => r is AssemblyImageReference air ? air.AssemblyImage : null!)
            .Where(r => r != null!)
            .ToList();

        _ = _appStatusMessagePublisher.PublishTransientAsync(_script.Id, "Resolving dependencies...");

        // An assembly the script references brings along what its .deps.json file says it depends on, and a
        // folder is all its assemblies and what they depend on
        var fileDependencies = scriptReferences
            .Select(reference => (Reference: reference, Dependencies: AssemblyFileDependencies.ResolveFor(reference)!))
            .Where(x => x.Dependencies != null)
            .ToArray();

        var warnings = fileDependencies.SelectMany(x => x.Dependencies.GetWarnings(x.Reference)).ToArray();

        // Resolve all assembly assets
        var referenceAssets = (
                // A folder's files are all in what was just worked out for it
                await references
                    .Where(reference => reference is not AssemblyFolderReference)
                    .GetAssetsAsync(_script.Config.TargetFrameworkVersion, _packageProvider)
            )
            .Concat(fileDependencies.SelectMany(x => x.Dependencies.Assets))
            .DistinctBy(a => a.Path)
            .ToArray();

        // Get assembly file assets
        var assemblyFilePaths = referenceAssets
            .Where(a => a.IsManagedAssembly)
            .Select(x => new
            {
                x.Path,
                AssemblyName = AssemblyName.GetAssemblyName(x.Path)
            })
            // Choose the highest version of duplicate assemblies
            .GroupBy(a => a.AssemblyName.Name)
            .Select(grp => grp.OrderBy(x => x.AssemblyName.Version).Last())
            .Select(x => x.Path)
            .ToHashSet();


        // Add assembly files needed to support running external process
        var supportAssemblies = _supportAssemblies.Concat([
            typeof(INetPadRuntimeLibMarker).Assembly.Location,
            typeof(HtmlSerializer).Assembly.Location
        ]);
        foreach (var assemblyPath in supportAssemblies)
        {
            assemblyFilePaths.Add(assemblyPath);
        }

        // Parse Code & Compile
        _ = _appStatusMessagePublisher.PublishTransientAsync(_script.Id, "Compiling...");
        var (parsingResult, compilationResult) = ParseAndCompile.Do(
            runOptions.SpecificCodeToRun ?? _script.Code,
            _script,
            _codeParser,
            _codeCompiler,
            images,
            assemblyFilePaths,
            additionalCode);

        if (!compilationResult.Success)
        {
            var errors = compilationResult
                .Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => DiagnosticsHelper.FormatUserProgramDiagnostic(d, parsingResult));

            var notices = warnings
                .Concat(fileDependencies.SelectMany(x => x.Dependencies.GetCompilationHints(
                    x.Reference,
                    _script.Config.TargetFrameworkVersion,
                    _script.Config.UseAspNet)))
                .ToArray();

            await _output.WriteAsync(new ScriptOutput(
                ScriptOutputKind.Error,
                "Compilation failed:\n" + errors.JoinToString("\n") +
                (notices.Length > 0 ? "\n\n" + notices.JoinToString("\n") : "")));

            return null;
        }

        if (warnings.Length > 0)
        {
            await _output.WriteAsync(new ScriptOutput(ScriptOutputKind.Error, warnings.JoinToString("\n")));
        }

        // Get non-assembly file assets
        var fileAssets = referenceAssets
            .Where(a => !a.IsManagedAssembly)
            .Select(a => new FileAssetCopy(a.Path, $"./{Path.GetFileName(a.Path)}"))
            .ToHashSet();

        // A resource assembly goes in a sub-directory named after its culture, which is where .NET looks for it
        foreach (var satellite in fileDependencies.SelectMany(x => x.Dependencies.SatelliteAssemblies))
        {
            fileAssets.Add(new FileAssetCopy(
                satellite.Path,
                $"./{satellite.Culture}/{Path.GetFileName(satellite.Path)}"));
        }

        // A library that sits in the output of an ASP.NET Core app gets some of its packages from the ASP.NET Core
        // framework instead of from that directory, so it only runs on that framework.
        var referencesNeedAspNet = fileDependencies.Any(x => x.Dependencies.UsesAspNet);

        return new DeployDependencies(
            parsingResult,
            compilationResult.AssemblyBytes,
            images,
            assemblyFilePaths,
            fileAssets,
            referencesNeedAspNet,
            fileDependencies.Any(x => x.Dependencies.MissingFiles.Count > 0)
        );
    }

    private async Task<(SourceCodeCollection Code, IReadOnlyList<Reference> References)>
        GetDataConnectionResourcesAsync(DataConnection dataConnection)
    {
        var code = new SourceCodeCollection();
        var references = new List<Reference>();

        var targetFrameworkVersion = _script.Config.TargetFrameworkVersion;

        var connectionResources = await _dataConnectionResourcesCache.GetResourcesAsync(
            dataConnection,
            targetFrameworkVersion,
            stage => _ = _appStatusMessagePublisher.PublishTransientAsync(_script.Id, stage.GetDescription()));

        var applicationCode = connectionResources.SourceCode?.ApplicationCode;
        if (applicationCode?.Count > 0)
        {
            code.AddRange(applicationCode);
        }

        var connectionAssembly = connectionResources.Assembly;
        if (connectionAssembly != null)
        {
            references.Add(new AssemblyImageReference(connectionAssembly));
        }

        var requiredReferences = connectionResources.RequiredReferences;
        if (requiredReferences?.Length > 0)
        {
            references.AddRange(requiredReferences);
        }

        return (code, references);
    }

    private async Task<DeploymentInfo> DeployAsync(DeploymentDirectory deploymentDirectory,
        DeployDependencies deployDependencies)
    {
        var buildDirectoryPath = deploymentDirectory.Path;

        // Write compiled assembly to dir
        var fileSafeScriptName = StringUtil
                                     .RemoveInvalidFileNameCharacters(_script.Name, "_")
                                     .Replace(" ", "_")
                                 // Arbitrary suffix so we don't match an assembly/asset with the same name.
                                 // Example: Assume user names script "Microsoft.Extensions.DependencyInjection"
                                 // If user also has a reference to "Microsoft.Extensions.DependencyInjection.dll"
                                 // then code further below will not copy the "Microsoft.Extensions.DependencyInjection.dll"
                                 // to the output directory, resulting in the referenced assembly not being found.
                                 + "__";

        FilePath scriptAssemblyFilePath = deploymentDirectory.CombineFilePath($"{fileSafeScriptName}.dll");

        await File.WriteAllBytesAsync(scriptAssemblyFilePath.Path, deployDependencies.ScriptAssemblyBytes);

        // A runtimeconfig.json file tells .NET how to run the assembly
        await File.WriteAllTextAsync(
            Path.Combine(buildDirectoryPath, $"{fileSafeScriptName}.runtimeconfig.json"),
            GenerateRuntimeConfigFileContents(deployDependencies)
        );

        // The scriptconfig.json is custom and passes some options to the running script
        await File.WriteAllTextAsync(
            Path.Combine(buildDirectoryPath, "scriptconfig.json"),
            $@"{{
    ""output"": {{
        ""maxDepth"": {_settings.Results.MaxSerializationDepth},
        ""maxCollectionSerializeLength"": {_settings.Results.MaxCollectionSerializeLength}
    }}
}}");

        foreach (var referenceAssemblyImage in deployDependencies.AssemblyImageDependencies)
        {
            var fileName = referenceAssemblyImage.ConstructAssemblyFileName();

            await File.WriteAllBytesAsync(
                Path.Combine(buildDirectoryPath, fileName),
                referenceAssemblyImage.Image);
        }

        foreach (var referenceAssemblyPath in deployDependencies.AssemblyPathDependencies)
        {
            var destPath = Path.Combine(buildDirectoryPath, Path.GetFileName(referenceAssemblyPath));

            // Checking file exists means that the first assembly in the list of paths will win.
            // Later assemblies with the same file name will not be copied to the output directory.
            if (!File.Exists(destPath))
                File.Copy(referenceAssemblyPath, destPath, true);
        }

        foreach (var asset in deployDependencies.FileAssetsToCopy)
        {
            if (!asset.CopyFrom.Exists())
            {
                continue;
            }

            var copyTo = Path.GetFullPath(Path.Combine(buildDirectoryPath, asset.CopyTo.Path));

            if (!copyTo.StartsWith(buildDirectoryPath))
            {
                throw new Exception("Cannot copy asset to path outside the script start directory");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(copyTo)!);
            File.Copy(asset.CopyFrom.Path, copyTo, true);
        }

        return new DeploymentInfo(
            _script.GetFingerprint().CalculateHash(),
            scriptAssemblyFilePath.FileName,
            deployDependencies.ParsingResult.UserProgramStartLineNumber);
    }

    private string GenerateRuntimeConfigFileContents(DeployDependencies deployDependencies)
    {
        var tfm = _script.Config.TargetFrameworkVersion.GetTargetFrameworkMoniker();
        int majorVersion = _script.Config.TargetFrameworkVersion.GetMajorVersion();

        var frameworkName = _script.Config.UseAspNet
            ? DotNetRuntimeVersion.AspNetCoreFrameworkName
            : DotNetRuntimeVersion.NetCoreFrameworkName;

        var runtimeVersion = _dotNetInfo.LocateLatestRuntimeVersion(frameworkName, majorVersion);

        // The script did not ask for ASP.NET Core, but a reference needs it to run. Use it if it is installed.
        if (!_script.Config.UseAspNet && deployDependencies.ReferencesNeedAspNet)
        {
            var aspNetRuntimeVersion = _dotNetInfo.LocateLatestRuntimeVersion(
                DotNetRuntimeVersion.AspNetCoreFrameworkName,
                majorVersion);

            if (aspNetRuntimeVersion != null)
            {
                frameworkName = DotNetRuntimeVersion.AspNetCoreFrameworkName;
                runtimeVersion = aspNetRuntimeVersion;
            }
        }

        if (runtimeVersion == null)
        {
            throw new Exception(
                $"Could not find a {tfm} runtime with the name {frameworkName} and version {majorVersion}");
        }

        var probingPaths =
            JsonSerializer.Serialize(deployDependencies.AssemblyPathDependencies.Select(Path.GetDirectoryName)
                .Distinct());

        return $$"""
                 {
                     "runtimeOptions": {
                         "tfm": "{{tfm}}",
                         "rollForward": "Minor",
                         "framework": {
                             "name": "{{frameworkName}}",
                             "version": "{{runtimeVersion}}"
                         },
                         "additionalProbingPaths": {{probingPaths}}
                     }
                 }
                 """;
    }

    private record DeployDependencies(
        CodeParsingResult ParsingResult,
        byte[] ScriptAssemblyBytes,
        List<AssemblyImage> AssemblyImageDependencies,
        HashSet<string> AssemblyPathDependencies,
        HashSet<FileAssetCopy> FileAssetsToCopy,
        bool ReferencesNeedAspNet,
        bool FilesAreMissing);
}
