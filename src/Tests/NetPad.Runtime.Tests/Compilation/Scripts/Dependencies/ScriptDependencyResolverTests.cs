using System.Reflection;
using Moq;
using NetPad.Compilation.Scripts.Dependencies;
using NetPad.Data;
using NetPad.Data.Metadata;
using NetPad.Data.Security;
using NetPad.DotNet;
using NetPad.DotNet.CodeAnalysis;
using NetPad.DotNet.References;
using NetPad.Packages;
using NetPad.Scripts;

namespace NetPad.Runtime.Tests.Compilation.Scripts.Dependencies;

public sealed class ScriptDependencyResolverTests : IDisposable
{
    private readonly string _output = Directory.CreateTempSubdirectory("NetPad_Tests_").FullName;

    public void Dispose()
    {
        Directory.Delete(_output, recursive: true);
    }

    private static Script CreateScript(
        DotNetFrameworkVersion frameworkVersion = DotNetFrameworkVersion.DotNet9,
        DataConnection? dataConnection = null,
        params Reference[] references)
    {
        var script = ScriptTestHelper.CreateScript(frameworkVersion: frameworkVersion);

        foreach (var reference in references)
        {
            script.Config.References.Add(reference);
        }

        if (dataConnection != null)
        {
            script.SetDataConnection(dataConnection);
        }

        return script;
    }

    private static ScriptDependencyResolver CreateResolver(
        IDataConnectionResourcesCache? resourcesCache = null,
        IPackageProvider? packageProvider = null)
    {
        return new ScriptDependencyResolver(
            resourcesCache ?? new NullDataConnectionResourcesCache(),
            packageProvider ?? new NullPackageProvider());
    }

    private static DataConnection CreateMockDataConnection(Guid? id = null)
    {
        var mock = new Mock<DataConnection>(id ?? Guid.NewGuid(), "TestDb", DataConnectionType.PostgreSQL)
        {
            CallBase = true
        };
        mock.Setup(x => x.TestConnectionAsync(It.IsAny<IDataConnectionPasswordProtector>()))
            .ReturnsAsync(DataConnectionTestResult.Succeeded(null));
        return mock.Object;
    }

    [Fact]
    public async Task ScriptWithNoRefsAndNoDataConnection_ReturnsBuiltInAssembliesOnly()
    {
        var script = CreateScript();
        var resolver = CreateResolver();

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        // Should contain at least the built-in user-visible assemblies (NetPad.Runtime, O2Html)
        Assert.NotEmpty(deps.References);
        Assert.All(deps.References, r => Assert.Equal(Dependant.Shared, r.Dependant));
        Assert.All(deps.References, r => Assert.Equal(DependencyLoadStrategy.DeployAndLoad, r.LoadStrategy));
        Assert.Empty(deps.Code);
    }

    [Fact]
    public async Task ScriptReferences_AreIncludedAsScriptDependant_WithLoadInPlace()
    {
        var assemblyRef = new AssemblyFileReference("/some/path/MyLib.dll");
        var script = CreateScript(references: assemblyRef);
        var resolver = CreateResolver();

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        var scriptRef = deps.References.FirstOrDefault(r =>
            r.Dependant == Dependant.Script && r.Reference == assemblyRef);
        Assert.NotNull(scriptRef);
        Assert.Equal(DependencyLoadStrategy.LoadInPlace, scriptRef.LoadStrategy);
    }

    [Fact]
    public async Task MultipleScriptReferences_AreAllIncluded()
    {
        var ref1 = new AssemblyFileReference("/path/Lib1.dll");
        var ref2 = new AssemblyFileReference("/path/Lib2.dll");
        var script = CreateScript(references: [ref1, ref2]);
        var resolver = CreateResolver();

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        var scriptRefs = deps.References.Where(r => r.Dependant == Dependant.Script).ToList();
        Assert.Equal(2, scriptRefs.Count);
        Assert.Contains(scriptRefs, r => r.Reference == ref1);
        Assert.Contains(scriptRefs, r => r.Reference == ref2);
    }

    [Fact]
    public async Task DataConnection_WithSourceCode_AddsCodeDependency()
    {
        var dataConnection = CreateMockDataConnection();
        var sourceCode = new DataConnectionSourceCode
        {
            ApplicationCode = new SourceCodeCollection([new SourceCode("public class DbContext {}")])
        };

        var resourcesCache = new Mock<IDataConnectionResourcesCache>();
        resourcesCache
            .Setup(c => c.GetResourcesAsync(
                dataConnection,
                It.IsAny<DotNetFrameworkVersion>(),
                It.IsAny<Action<DataConnectionSetupStage>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataConnectionResources(dataConnection, DateTime.UtcNow) { SourceCode = sourceCode });

        var script = CreateScript(dataConnection: dataConnection);
        var resolver = CreateResolver(resourcesCache: resourcesCache.Object);

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        Assert.Single(deps.Code);
        Assert.Equal("public class DbContext {}", deps.Code[0].Code[0].Code.Value);
    }

    [Fact]
    public async Task DataConnection_WithAssembly_AddsSharedReferenceDependency()
    {
        var dataConnection = CreateMockDataConnection();
        var assemblyImage = new AssemblyImage(new AssemblyName("TestAssembly"), [0x00, 0x01, 0x02]);

        var resourcesCache = new Mock<IDataConnectionResourcesCache>();
        resourcesCache
            .Setup(c => c.GetResourcesAsync(
                dataConnection,
                It.IsAny<DotNetFrameworkVersion>(),
                It.IsAny<Action<DataConnectionSetupStage>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataConnectionResources(dataConnection, DateTime.UtcNow) { Assembly = assemblyImage });

        var script = CreateScript(dataConnection: dataConnection);
        var resolver = CreateResolver(resourcesCache: resourcesCache.Object);

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        var assemblyRef = deps.References.FirstOrDefault(r =>
            r.Reference is AssemblyImageReference air && air.AssemblyImage == assemblyImage);
        Assert.NotNull(assemblyRef);
        Assert.Equal(Dependant.Shared, assemblyRef.Dependant);
        Assert.Equal(DependencyLoadStrategy.DeployAndLoad, assemblyRef.LoadStrategy);
    }

    [Fact]
    public async Task DataConnection_WithRequiredReferences_AddsSharedReferenceDependencies()
    {
        var dataConnection = CreateMockDataConnection();
        var requiredRef = new AssemblyFileReference("/provider/EFCore.dll");

        var resourcesCache = new Mock<IDataConnectionResourcesCache>();
        resourcesCache
            .Setup(c => c.GetResourcesAsync(
                dataConnection,
                It.IsAny<DotNetFrameworkVersion>(),
                It.IsAny<Action<DataConnectionSetupStage>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataConnectionResources(dataConnection, DateTime.UtcNow)
            {
                RequiredReferences = [requiredRef]
            });

        var script = CreateScript(dataConnection: dataConnection);
        var resolver = CreateResolver(resourcesCache: resourcesCache.Object);

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        var providerRef = deps.References.FirstOrDefault(r => r.Reference == requiredRef);
        Assert.NotNull(providerRef);
        Assert.Equal(Dependant.Shared, providerRef.Dependant);
        Assert.Equal(DependencyLoadStrategy.DeployAndLoad, providerRef.LoadStrategy);
    }

    [Fact]
    public async Task NoDataConnection_DoesNotAddCodeOrDataConnectionReferences()
    {
        var script = CreateScript();
        var resolver = CreateResolver();

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        Assert.Empty(deps.Code);
        // All references should be the built-in Shared ones
        Assert.All(deps.References, r => Assert.Equal(Dependant.Shared, r.Dependant));
    }

    [Fact]
    public async Task DataConnection_WithEmptyResources_AddsNothingExtra()
    {
        var dataConnection = CreateMockDataConnection();
        var script = CreateScript(dataConnection: dataConnection);
        // NullDataConnectionResourcesCache returns empty resources
        var resolver = CreateResolver();

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        Assert.Empty(deps.Code);
        // Only script refs (none) + built-in shared refs
        Assert.DoesNotContain(deps.References, r => r.Dependant == Dependant.Script);
    }

    [Fact]
    public async Task Cancellation_ReturnsEarly()
    {
        var script = CreateScript();
        var resolver = CreateResolver();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var deps = await resolver.GetDependenciesAsync(script, null, cts.Token);

        // Should return whatever was collected before cancellation (at minimum, script references).
        // The important thing is it doesn't throw
        Assert.NotNull(deps);
    }

    [Fact]
    public async Task BuiltInAssemblies_AreDeployAndLoad()
    {
        var script = CreateScript();
        var resolver = CreateResolver();

        var deps = await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        var builtIns = deps.References.Where(r =>
            r.Dependant == Dependant.Shared && r.Reference is AssemblyFileReference).ToList();
        Assert.NotEmpty(builtIns);
        Assert.All(builtIns, r => Assert.Equal(DependencyLoadStrategy.DeployAndLoad, r.LoadStrategy));
    }

    [Fact]
    public async Task DataConnectionSetupStages_ReportedInOrder_ThenLoadingReferenceAssets()
    {
        var dataConnection = CreateMockDataConnection();
        var resourcesCache = new Mock<IDataConnectionResourcesCache>();
        resourcesCache
            .Setup(c => c.GetResourcesAsync(
                dataConnection,
                It.IsAny<DotNetFrameworkVersion>(),
                It.IsAny<Action<DataConnectionSetupStage>?>(),
                It.IsAny<CancellationToken>()))
            .Callback((
                DataConnection _,
                DotNetFrameworkVersion _,
                Action<DataConnectionSetupStage>? reportStage,
                CancellationToken _) =>
            {
                reportStage?.Invoke(DataConnectionSetupStage.Scaffolding);
                reportStage?.Invoke(DataConnectionSetupStage.Compiling);
            })
            .ReturnsAsync(new DataConnectionResources(dataConnection, DateTime.UtcNow));

        var script = CreateScript(dataConnection: dataConnection);
        var resolver = CreateResolver(resourcesCache: resourcesCache.Object);
        var reports = new List<ScriptDependencyResolutionProgress>();

        await resolver.GetDependenciesAsync(script, reports.Add, CancellationToken.None);

        Assert.Equal(
            [
                new ScriptDependencyResolutionProgress.SettingUpDataConnection(DataConnectionSetupStage.Scaffolding),
                new ScriptDependencyResolutionProgress.SettingUpDataConnection(DataConnectionSetupStage.Compiling),
                new ScriptDependencyResolutionProgress.LoadingReferenceAssets(),
            ],
            reports);
    }

    [Fact]
    public async Task NoDataConnection_ReportsOnlyLoadingReferenceAssets()
    {
        var script = CreateScript();
        var resolver = CreateResolver();
        var reports = new List<ScriptDependencyResolutionProgress>();

        await resolver.GetDependenciesAsync(script, reports.Add, CancellationToken.None);

        Assert.Equal([new ScriptDependencyResolutionProgress.LoadingReferenceAssets()], reports);
    }

    [Fact]
    public async Task NullReportProgress_PassesNoStageCallbackToCache()
    {
        var dataConnection = CreateMockDataConnection();
        var resourcesCache = new Mock<IDataConnectionResourcesCache>();
        resourcesCache
            .Setup(c => c.GetResourcesAsync(
                dataConnection,
                It.IsAny<DotNetFrameworkVersion>(),
                It.IsAny<Action<DataConnectionSetupStage>?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataConnectionResources(dataConnection, DateTime.UtcNow));

        var script = CreateScript(dataConnection: dataConnection);
        var resolver = CreateResolver(resourcesCache: resourcesCache.Object);

        await resolver.GetDependenciesAsync(script, null, CancellationToken.None);

        resourcesCache.Verify(c => c.GetResourcesAsync(
            dataConnection,
            It.IsAny<DotNetFrameworkVersion>(),
            null,
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task ScriptAssemblyReference_BringsTheFilesItsDepsFileLists()
    {
        var assemblyRef = new AssemblyFileReference(ProjectOutputTestHelper.WriteAppOutput(_output));
        var script = CreateScript(references: assemblyRef);

        var deps = await CreateResolver().GetDependenciesAsync(script, null, CancellationToken.None);

        var scriptRef = Assert.Single(deps.References, r => r.Reference == assemblyRef);
        Assert.Equal(
            [Path.Combine(_output, "App.dll"), Path.Combine(_output, "Dep.dll")],
            scriptRef.Assets.Select(a => a.Path).Order());
        Assert.Empty(deps.Warnings);
        Assert.Empty(deps.CompilationHints);
    }

    [Fact]
    public async Task ScriptAssemblyReference_WarnsAboutFilesItsDepsFileListsThatAreMissing()
    {
        var appPath = ProjectOutputTestHelper.WriteAppOutput(_output, withPackageFile: false);
        var script = CreateScript(references: new AssemblyFileReference(appPath));

        var deps = await CreateResolver().GetDependenciesAsync(script, null, CancellationToken.None);

        var warning = Assert.Single(deps.Warnings);
        Assert.Contains("'App.dll'", warning);
        Assert.Contains("Dep.dll (NetPad.Tests.NoSuchPackage 1.2.3)", warning);
        Assert.Contains("App.deps.json", warning);
    }

    [Fact]
    public async Task ScriptAssemblyReference_HintsWhenItWasBuiltForANewerDotNetThanTheScriptTargets()
    {
        var appPath = ProjectOutputTestHelper.WriteAppOutput(_output, targetFramework: ".NETCoreApp,Version=v10.0");
        var script = CreateScript(DotNetFrameworkVersion.DotNet9, references: new AssemblyFileReference(appPath));

        var deps = await CreateResolver().GetDependenciesAsync(script, null, CancellationToken.None);

        var hint = Assert.Single(deps.CompilationHints);
        Assert.Contains("built for .NET 10", hint);
        Assert.Contains("targets .NET 9", hint);
        Assert.Empty(deps.Warnings);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ScriptAssemblyReference_HintsWhenItComesFromAnAspNetAppAndTheScriptDoesNotReferenceAspNet(
        bool scriptUsesAspNet,
        bool expectHint)
    {
        var appPath = ProjectOutputTestHelper.WriteAppOutput(_output, runtimeFramework: "Microsoft.AspNetCore.App");
        var script = CreateScript(references: new AssemblyFileReference(appPath));
        script.Config.SetUseAspNet(scriptUsesAspNet);

        var deps = await CreateResolver().GetDependenciesAsync(script, null, CancellationToken.None);

        Assert.Equal(expectHint, deps.CompilationHints.Any(h => h.Contains("Reference ASP.NET")));
    }

    [Fact]
    public async Task ScriptFolderReference_IsEveryAssemblyInTheFolder()
    {
        ProjectOutputTestHelper.WriteAppOutput(_output);
        File.WriteAllText(Path.Combine(_output, "Extra.dll"), "");
        var folderRef = new AssemblyFolderReference(_output);
        var script = CreateScript(references: folderRef);

        var deps = await CreateResolver().GetDependenciesAsync(script, null, CancellationToken.None);

        var scriptRef = Assert.Single(deps.References, r => r.Reference == folderRef);
        Assert.Equal(DependencyLoadStrategy.LoadInPlace, scriptRef.LoadStrategy);
        Assert.Equal(
            [Path.Combine(_output, "App.dll"), Path.Combine(_output, "Dep.dll"), Path.Combine(_output, "Extra.dll")],
            scriptRef.Assets.Select(a => a.Path).Order());
        Assert.Empty(deps.Warnings);
    }

    [Fact]
    public async Task ScriptFolderReference_WarnsAboutFilesItsDepsFilesListThatAreMissing()
    {
        ProjectOutputTestHelper.WriteAppOutput(_output, withPackageFile: false);
        var script = CreateScript(references: new AssemblyFolderReference(_output));

        var deps = await CreateResolver().GetDependenciesAsync(script, null, CancellationToken.None);

        var warning = Assert.Single(deps.Warnings);
        Assert.Contains($"'{Path.GetFileName(_output)}'", warning);
        Assert.Contains("Dep.dll (NetPad.Tests.NoSuchPackage 1.2.3)", warning);
    }

    [Fact]
    public async Task BuiltInAssemblies_DoNotBringWhatTheDepsFileBesideThemLists()
    {
        // The directory NetPad's own assemblies sit in has a deps file that lists them and all their packages.
        // Those are not for scripts.
        var deps = await CreateResolver().GetDependenciesAsync(CreateScript(), null, CancellationToken.None);

        Assert.All(deps.References, r =>
        {
            Assert.Null(r.AssemblyFileDependencies);
            Assert.Single(r.Assets);
        });
    }
}
