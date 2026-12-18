using NetPad.Assemblies;
using NetPad.Compilation.Scripts;
using NetPad.Configuration;
using NetPad.Data;
using NetPad.DotNet;
using NetPad.DotNet.References;
using NetPad.Scripts;

namespace NetPad.Plugins.OmniSharp;

public class OmniSharpProject : DotNetCSharpProject
{
    private readonly ILogger<OmniSharpProject> _logger;
    private readonly HashSet<Reference> _existingDataConnectionReferences;
    private readonly HashSet<Reference> _scriptReferences = [];

    // One lock for both records of who put a reference in the project: a reference can be in both, and each
    // side looks at the other's record to tell whether a reference is still needed.
    private readonly SemaphoreSlim _referencesLock = new(1, 1);

    public OmniSharpProject(
        Script script,
        IDotNetInfo dotNetInfo,
        Settings settings,
        ILogger<OmniSharpProject> logger)
        : base(
            dotNetInfo,
            Consts.OmniSharpServerProcessesDirectoryPath.Combine(
                script.Id.ToString()).Path,
            "script.csproj",
            Path.Combine(settings.PackageCacheDirectoryPath, "NuGet")
        )
    {
        _logger = logger;
        _existingDataConnectionReferences = [];

        Script = script;
        BootstrapperProgramFilePath = Path.Combine(ProjectDirectoryPath.Path, "Bootstrapper_Program.cs");
        UserProgramFilePath = Path.Combine(ProjectDirectoryPath.Path, "User_Program.cs");
        DataConnectionProgramFilePath = Path.Combine(ProjectDirectoryPath.Path, "Data_Connection_Program.cs");
    }

    public Script Script { get; }
    public string BootstrapperProgramFilePath { get; }
    public string UserProgramFilePath { get; }
    public string DataConnectionProgramFilePath { get; }

    public override async Task CreateAsync(
        DotNetFrameworkVersion targetDotNetFrameworkVersion,
        ProjectOutputType outputType,
        DotNetSdkPack sdkPack = DotNetSdkPack.NetApp,
        bool enableNullable = true,
        bool enableImplicitUsings = true)
    {
        await base.CreateAsync(targetDotNetFrameworkVersion, outputType, sdkPack, enableNullable, enableImplicitUsings);

        try
        {
            await SyncScriptReferencesAsync();
        }
        catch (Exception ex)
        {
            // A reference that cannot be added (a package that cannot be restored, say) should cost the editor
            // that reference, not the whole project.
            _logger.LogError(ex, "Failed to add all of the script's references to the project");
        }
    }

    /// <summary>
    /// Makes the project reference what the script references now. An assembly file brings along the assemblies
    /// its <c>.deps.json</c> file says it depends on, and a folder stands for the assemblies in it and what they
    /// depend on (see <see cref="AssemblyFileDependencies"/>), so code that uses them gets completions and is not
    /// flagged as an error. What those come to can change without the script's references changing, when the
    /// project they come from is rebuilt, so this is worth calling again then.
    /// </summary>
    /// <param name="assemblyFilesOnly">
    /// Whether to only bring assembly files up to date and leave every other kind of reference as it is. This is
    /// for when the script's references have not changed and only what they come to may have. A package does not
    /// change on its own, and adding one that could not be added before would run the dotnet CLI all over again.
    /// </param>
    /// <returns>Whether the project's references changed.</returns>
    public async Task<bool> SyncScriptReferencesAsync(bool assemblyFilesOnly = false)
    {
        await _referencesLock.WaitAsync();

        try
        {
            var wanted = new HashSet<Reference>();

            // With what the files the script loads with #load directives reference
            foreach (var reference in ScriptLoads.ReferencesOf(Script))
            {
                // A folder is not something a project can reference; its assemblies are. Nor is an assembly file
                // that is not there or is not an assembly. Its project may not be built yet, and once it is, the
                // next sync picks the file up.
                var canBeReferenced = reference switch
                {
                    AssemblyFolderReference => false,
                    AssemblyFileReference file => AssemblyInfoReader.IsManaged(file.AssemblyPath),
                    _ => true
                };

                if (canBeReferenced)
                {
                    wanted.Add(reference);
                }

                var dependencies = AssemblyFileDependencies.ResolveFor(reference);
                if (dependencies != null)
                {
                    wanted.UnionWith(dependencies.Assets
                        .Where(asset => asset.IsManagedAssembly)
                        .Select(asset => new AssemblyFileReference(asset.Path)));
                }
            }

            var toRemove = _scriptReferences
                .Where(reference => !wanted.Contains(reference))
                .Where(reference => !assemblyFilesOnly || reference is AssemblyFileReference)
                .ToArray();

            // A reference the data connection also put in the project is shared with it. Leave alone what the
            // project references for any other reason, such as an assembly NetPad supplies.
            var toAdd = wanted
                .Where(reference => !_scriptReferences.Contains(reference))
                .Where(reference =>
                    !References.Contains(reference) || _existingDataConnectionReferences.Contains(reference))
                .Where(reference => !assemblyFilesOnly || reference is AssemblyFileReference)
                .ToArray();

            // What the data connection needs as well stays in the project, and what it already put there needs
            // no adding. Only the record of who needs it changes.
            var toRemoveFromProject = toRemove
                .Where(reference => !_existingDataConnectionReferences.Contains(reference))
                .ToArray();

            var toAddToProject = toAdd.Where(reference => !References.Contains(reference)).ToArray();

            // Either step can fail part of the way through (a package that cannot be restored, say). Whatever
            // happens, the record of what the script's references put in the project
            // has to match the project, or a later sync would skip a reference it wrongly takes to be there.
            try
            {
                await RemoveReferencesAsync(toRemoveFromProject);
                await AddReferencesAsync(toAddToProject);
            }
            finally
            {
                _scriptReferences.ExceptWith(toRemove.Where(reference =>
                    !References.Contains(reference) || _existingDataConnectionReferences.Contains(reference)));
                _scriptReferences.UnionWith(toAdd.Where(References.Contains));
            }

            return toRemoveFromProject.Length > 0 || toAddToProject.Length > 0;
        }
        finally
        {
            _referencesLock.Release();
        }
    }

    public Task RemoveDataConnectionReferencesAsync() => UpdateReferencesFromDataConnectionAsync(null, []);

    public async Task UpdateReferencesFromDataConnectionAsync(DataConnection? dataConnection, IEnumerable<Reference> dataConnectionReferences)
    {
        if (dataConnection == null && !_existingDataConnectionReferences.Any())
        {
            return;
        }

        await _referencesLock.WaitAsync();

        try
        {
            if (dataConnection == null)
            {
                foreach (var reference in _existingDataConnectionReferences.ToArray())
                {
                    await RemoveDataConnectionReferenceAsync(reference);
                }

                return;
            }

            if (dataConnectionReferences.All(_existingDataConnectionReferences.Contains) &&
                _existingDataConnectionReferences.All(dataConnectionReferences.Contains))
            {
                return;
            }

            // Remove the ones we no longer need
            var toRemove = _existingDataConnectionReferences.Except(dataConnectionReferences).ToArray();
            foreach (var reference in toRemove)
            {
                await RemoveDataConnectionReferenceAsync(reference);
            }

            // Add new ones
            var toAdd = dataConnectionReferences.Except(_existingDataConnectionReferences).ToArray();
            foreach (var reference in toAdd)
            {
                await AddDataConnectionReferenceAsync(reference);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while updating project references from data connection");
        }
        finally
        {
            _referencesLock.Release();
        }
    }

    private async Task AddDataConnectionReferenceAsync(Reference reference)
    {
        try
        {
            await AddReferenceAsync(reference);
            _existingDataConnectionReferences.Add(reference);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add data connection reference: {Reference}", reference.ToString());
        }
    }

    private async Task RemoveDataConnectionReferenceAsync(Reference reference)
    {
        try
        {
            // A reference the script needs as well stays in the project. Only the data connection's claim on
            // it goes.
            if (!_scriptReferences.Contains(reference))
            {
                await RemoveReferenceAsync(reference);
            }

            _existingDataConnectionReferences.Remove(reference);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove data connection reference: {Reference}", reference.ToString());
        }
    }
}
