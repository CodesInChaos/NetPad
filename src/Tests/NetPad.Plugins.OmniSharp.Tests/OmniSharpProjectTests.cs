using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NetPad.Common;
using NetPad.Configuration;
using NetPad.DotNet;
using NetPad.DotNet.References;
using NetPad.Scripts;

namespace NetPad.Plugins.OmniSharp.Tests;

public sealed class OmniSharpProjectTests : IDisposable
{
    private readonly string _outputs = Directory.CreateTempSubdirectory("NetPad_Tests_").FullName;
    private readonly List<OmniSharpProject> _projects = [];

    public void Dispose()
    {
        foreach (var project in _projects)
        {
            project.ProjectDirectoryPath.DeleteIfExists();
        }

        Directory.Delete(_outputs, recursive: true);
    }

    /// <summary>
    /// Lays out the output directory of a library that uses one package. The files are copies of real assemblies,
    /// because the project reads each assembly's name.
    /// </summary>
    /// <returns>The paths of the library and of the package's assembly.</returns>
    private (string Lib, string Dep) CreateLibraryOutput(string name)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_outputs, name)).FullName;
        var lib = Path.Combine(directory, "Lib.dll");
        var dep = Path.Combine(directory, "Dep.dll");

        File.Copy(typeof(OmniSharpProject).Assembly.Location, lib);
        File.Copy(typeof(Script).Assembly.Location, dep);

        File.WriteAllText(
            Path.Combine(directory, "Lib.deps.json"),
            """
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v10.0" },
              "targets": {
                ".NETCoreApp,Version=v10.0": {
                  "Lib/1.0.0": { "dependencies": { "Dep": "1.0.0" }, "runtime": { "Lib.dll": {} } },
                  "Dep/1.0.0": { "runtime": { "lib/net10.0/Dep.dll": {} } }
                }
              },
              "libraries": {
                "Lib/1.0.0": { "type": "project" },
                "Dep/1.0.0": { "type": "package", "path": "dep/1.0.0" }
              }
            }
            """);

        return (lib, dep);
    }

    private async Task<OmniSharpProject> CreateProjectAsync(params Reference[] scriptReferences)
    {
        var script = new Script(
            Guid.NewGuid(),
            "Test",
            new ScriptConfig(ScriptKind.Program, GlobalConsts.AppDotNetFrameworkVersion));

        script.Config.SetReferences(scriptReferences);

        var tempDir = Path.GetTempPath();
        var project = new OmniSharpProject(
            script,
            Mock.Of<IDotNetInfo>(),
            new Settings(tempDir, tempDir),
            NullLogger<OmniSharpProject>.Instance);

        _projects.Add(project);

        await project.CreateAsync(script.Config.TargetFrameworkVersion, ProjectOutputType.Executable);

        return project;
    }

    private static Task SetScriptReferencesAsync(OmniSharpProject project, params Reference[] scriptReferences)
    {
        project.Script.Config.SetReferences(scriptReferences);
        return project.SyncScriptReferencesAsync();
    }

    private static string[] ReferencedAssemblyPaths(OmniSharpProject project)
    {
        return XDocument.Load(project.ProjectFilePath.Path)
            .Descendants("Reference")
            .Select(reference => reference.Element("HintPath")!.Value)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
    }

    [Fact]
    public async Task Create_ReferencesWhatAScriptAssemblyReferenceDependsOn()
    {
        var (lib, dep) = CreateLibraryOutput("one");

        var project = await CreateProjectAsync(new AssemblyFileReference(lib));

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_ReferencesWhatANewAssemblyReferenceDependsOn()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync();

        await SetScriptReferencesAsync(project, new AssemblyFileReference(lib));

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_RemovesWhatARemovedAssemblyReferenceBroughtAlong()
    {
        var (lib, _) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync(new AssemblyFileReference(lib));

        await SetScriptReferencesAsync(project);

        Assert.Empty(ReferencedAssemblyPaths(project));
        Assert.Empty(project.References);
    }

    [Fact]
    public async Task Sync_KeepsADependencyTheScriptAlsoReferencesItself()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync(new AssemblyFileReference(lib), new AssemblyFileReference(dep));

        await SetScriptReferencesAsync(project, new AssemblyFileReference(dep));

        Assert.Equal([dep], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_KeepsAnAssemblyThatAnotherReferenceStillDependsOn()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync(new AssemblyFileReference(lib), new AssemblyFileReference(dep));

        await SetScriptReferencesAsync(project, new AssemblyFileReference(lib));

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_LeavesAloneWhatTheProjectReferencesForAnotherReason()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync();
        await project.AddReferenceAsync(new AssemblyFileReference(dep));

        await SetScriptReferencesAsync(project, new AssemblyFileReference(lib));
        await SetScriptReferencesAsync(project);

        Assert.Equal([dep], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_PicksUpDependenciesThatChangedSinceTheLastSync()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync(new AssemblyFileReference(lib));

        // The project was rebuilt without the package
        File.Delete(Path.Combine(Path.GetDirectoryName(lib)!, "Lib.deps.json"));
        await project.SyncScriptReferencesAsync();

        Assert.Equal([lib], ReferencedAssemblyPaths(project));
    }

    // A package cannot be added in these tests: there is no dotnet CLI to run
    private static readonly PackageReference _packageThatCannotBeAdded = new("Some.Package", "Some.Package", "1.0.0");

    [Fact]
    public async Task Sync_AddsBackAReferenceItRemoved_AfterASyncThatFailedPartWay()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync(new AssemblyFileReference(lib));

        // Removes the library, then fails to add the package
        await Assert.ThrowsAnyAsync<Exception>(() => SetScriptReferencesAsync(project, _packageThatCannotBeAdded));
        Assert.Empty(ReferencedAssemblyPaths(project));

        await SetScriptReferencesAsync(project, new AssemblyFileReference(lib));

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Create_StillCreatesTheProject_WhenAReferenceCannotBeAdded()
    {
        var (lib, dep) = CreateLibraryOutput("one");

        var project = await CreateProjectAsync(_packageThatCannotBeAdded, new AssemblyFileReference(lib));

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_LeavesOutAnAssemblyFileThatIsNotThere_AndPicksItUpOnceItIs()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var notBuiltYet = Path.Combine(_outputs, "NotBuiltYet.dll");
        var project = await CreateProjectAsync(new AssemblyFileReference(lib), new AssemblyFileReference(notBuiltYet));

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));

        // Nothing to do, however often it is asked
        Assert.False(await project.SyncScriptReferencesAsync(assemblyFilesOnly: true));

        // The project it comes from is built
        File.Copy(typeof(OmniSharpProjectTests).Assembly.Location, notBuiltYet);

        Assert.True(await project.SyncScriptReferencesAsync(assemblyFilesOnly: true));
        Assert.Equal(new[] { dep, lib, notBuiltYet }.Order(StringComparer.Ordinal), ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_OfAssemblyFilesOnly_DoesNotTryAgainToAddAPackage()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var folder = Path.GetDirectoryName(lib)!;
        var project = await CreateProjectAsync(_packageThatCannotBeAdded, new AssemblyFolderReference(folder));

        var added = Path.Combine(folder, "Added.dll");
        File.Copy(typeof(OmniSharpProjectTests).Assembly.Location, added);

        // Would throw if it tried the package again
        Assert.True(await project.SyncScriptReferencesAsync(assemblyFilesOnly: true));
        Assert.Equal([added, dep, lib], ReferencedAssemblyPaths(project));
        Assert.False(await project.SyncScriptReferencesAsync(assemblyFilesOnly: true));
    }

    [Fact]
    public async Task Create_ReferencesTheAssembliesOfAFolderReference()
    {
        var (lib, dep) = CreateLibraryOutput("one");

        var project = await CreateProjectAsync(new AssemblyFolderReference(Path.GetDirectoryName(lib)!));

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));
        Assert.DoesNotContain(project.References, reference => reference is AssemblyFolderReference);
    }

    [Fact]
    public async Task Sync_FollowsAFolderReferenceAsItsAssembliesChange()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var folder = Path.GetDirectoryName(lib)!;
        var project = await CreateProjectAsync(new AssemblyFolderReference(folder));

        // A build adds an assembly
        var added = Path.Combine(folder, "Added.dll");
        File.Copy(typeof(OmniSharpProjectTests).Assembly.Location, added);

        Assert.True(await project.SyncScriptReferencesAsync());
        Assert.Equal([added, dep, lib], ReferencedAssemblyPaths(project));

        // Nothing changed since
        Assert.False(await project.SyncScriptReferencesAsync());

        // A build removes it again
        File.Delete(added);

        Assert.True(await project.SyncScriptReferencesAsync());
        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_RemovesTheAssembliesOfARemovedFolderReference()
    {
        var (lib, _) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync(new AssemblyFolderReference(Path.GetDirectoryName(lib)!));

        await SetScriptReferencesAsync(project);

        Assert.Empty(ReferencedAssemblyPaths(project));
    }


    private static readonly NetPad.Data.DataConnection _dataConnection =
        new Mock<NetPad.Data.DataConnection>(Guid.NewGuid(), "Test", NetPad.Data.DataConnectionType.SQLite).Object;

    [Fact]
    public async Task DataConnection_LeavesAReferenceTheScriptAlsoNeeds_WhenItIsRemoved()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync(new AssemblyFileReference(lib));

        await project.UpdateReferencesFromDataConnectionAsync(_dataConnection, [new AssemblyFileReference(dep)]);
        await project.RemoveDataConnectionReferencesAsync();

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));

        // And the script's claim on it still counts
        await SetScriptReferencesAsync(project);
        Assert.Empty(ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_LeavesAReferenceTheDataConnectionAlsoNeeds_WhenTheScriptDropsIt()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync();
        await project.UpdateReferencesFromDataConnectionAsync(_dataConnection, [new AssemblyFileReference(dep)]);

        await SetScriptReferencesAsync(project, new AssemblyFileReference(lib));
        Assert.False(await project.SyncScriptReferencesAsync());
        await SetScriptReferencesAsync(project);

        Assert.Equal([dep], ReferencedAssemblyPaths(project));

        await project.RemoveDataConnectionReferencesAsync();
        Assert.Empty(ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Sync_KeepsAReferenceTheScriptNeeds_AfterTheDataConnectionThatBroughtItIsRemoved()
    {
        var (lib, dep) = CreateLibraryOutput("one");
        var project = await CreateProjectAsync();
        await project.UpdateReferencesFromDataConnectionAsync(_dataConnection, [new AssemblyFileReference(dep)]);
        await SetScriptReferencesAsync(project, new AssemblyFileReference(lib));

        await project.RemoveDataConnectionReferencesAsync();

        Assert.Equal([dep, lib], ReferencedAssemblyPaths(project));
    }

    [Fact]
    public async Task Create_AddsEveryReferenceItCan_WhenOneBeforeThemCannotBeAdded()
    {
        var image = new AssemblyImageReference(new AssemblyImage(
            typeof(Script).Assembly.GetName(),
            File.ReadAllBytes(typeof(Script).Assembly.Location)));

        var project = await CreateProjectAsync(_packageThatCannotBeAdded, image);

        Assert.Contains(image, project.References);
    }
}
