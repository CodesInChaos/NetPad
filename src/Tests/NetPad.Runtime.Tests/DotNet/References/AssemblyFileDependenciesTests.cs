using NetPad.DotNet;
using NetPad.DotNet.References;

namespace NetPad.Runtime.Tests.DotNet.References;

public class AssemblyFileDependenciesTests : IDisposable
{
    private static readonly string[] _linux = ["linux-x64", "linux", "unix-x64", "unix", "any", "base"];
    private static readonly string[] _windows = ["win-x64", "win", "any", "base"];

    // A library that uses three packages: one plain, one with a different assembly per platform, and one that is
    // only a native library. This is how a build that is not tied to a platform records them.
    private const string PortableLibraries =
        """
        "Humanizer.Core/2.14.1": {
          "runtime": { "lib/net6.0/Humanizer.dll": {} }
        },
        "Microsoft.Data.SqlClient/5.1.9": {
          "dependencies": { "SQLitePCLRaw.lib.e_sqlite3": "2.1.2" },
          "runtime": { "lib/net6.0/Microsoft.Data.SqlClient.dll": {} },
          "runtimeTargets": {
            "runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll": { "rid": "unix", "assetType": "runtime" },
            "runtimes/win/lib/net6.0/Microsoft.Data.SqlClient.dll": { "rid": "win", "assetType": "runtime" }
          }
        },
        "SQLitePCLRaw.lib.e_sqlite3/2.1.2": {
          "runtimeTargets": {
            "runtimes/linux-musl-x64/native/libe_sqlite3.so": { "rid": "linux-musl-x64", "assetType": "native" },
            "runtimes/linux-x64/native/libe_sqlite3.so": { "rid": "linux-x64", "assetType": "native" },
            "runtimes/win-x64/native/e_sqlite3.dll": { "rid": "win-x64", "assetType": "native" }
          }
        }
        """;

    private const string LibraryInfos =
        """
        "App/1.0.0": { "type": "project" },
        "Lib/1.0.0": { "type": "project" },
        "Unrelated/1.0.0": { "type": "package", "path": "unrelated/1.0.0" },
        "Humanizer.Core/2.14.1": { "type": "package", "path": "humanizer.core/2.14.1" },
        "Microsoft.Data.SqlClient/5.1.9": { "type": "package", "path": "microsoft.data.sqlclient/5.1.9" },
        "SQLitePCLRaw.lib.e_sqlite3/2.1.2": { "type": "package", "path": "sqlitepclraw.lib.e_sqlite3/2.1.2" },
        "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.1": { "type": "runtimepack" }
        """;

    private const string LibLibrary =
        """
        "Lib/1.0.0": {
          "dependencies": { "Humanizer.Core": "2.14.1", "Microsoft.Data.SqlClient": "5.1.9" },
          "runtime": { "Lib.dll": {} }
        }
        """;

    private readonly string _root;
    private readonly string _output;
    private readonly string _packages;

    public AssemblyFileDependenciesTests()
    {
        _root = Path.Combine(
            Path.GetTempPath(),
            "NetPad_Tests",
            nameof(AssemblyFileDependenciesTests),
            Guid.NewGuid().ToString("N"));

        _output = Path.Combine(_root, "output");
        _packages = Path.Combine(_root, "packages");

        Directory.CreateDirectory(_output);
        Directory.CreateDirectory(_packages);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string InOutput(string relativePath) => Path.GetFullPath(Path.Combine(_output, relativePath));

    private string InPackages(string relativePath) => Path.GetFullPath(Path.Combine(_packages, relativePath));

    private static string Touch(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private void WriteDepsFile(string name, string libraries, string target = ".NETCoreApp,Version=v10.0")
    {
        File.WriteAllText(
            InOutput($"{name}.deps.json"),
            $$"""
              {
                "runtimeTarget": { "name": "{{target}}", "signature": "" },
                "targets": { "{{target}}": { {{libraries}} } },
                "libraries": { {{LibraryInfos}} }
              }
              """);
    }

    private AssemblyFileDependencies Resolve(string assemblyFileName, string[]? runtimeIdentifiers = null)
    {
        return AssemblyFileDependencies.Resolve(
            InOutput(assemblyFileName),
            [_packages],
            runtimeIdentifiers ?? _linux);
    }

    private static string[] PathsOf(AssemblyFileDependencies dependencies)
    {
        return dependencies.Assets.Select(asset => asset.Path).OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    private static string[] Sorted(params string[] paths)
    {
        return paths.OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void Resolve_ReturnsNone_WhenAssemblyHasNoDepsFile()
    {
        Touch(InOutput("Lib.dll"));
        Touch(InOutput("Humanizer.dll"));

        var dependencies = Resolve("Lib.dll");

        Assert.Same(AssemblyFileDependencies.None, dependencies);
        Assert.Null(dependencies.DepsFilePath);
        Assert.Empty(dependencies.Assets);
    }

    [Fact]
    public void Resolve_ReturnsNone_WhenDepsFileCannotBeRead()
    {
        Touch(InOutput("Lib.dll"));
        File.WriteAllText(InOutput("Lib.deps.json"), "not json");

        Assert.Same(AssemblyFileDependencies.None, Resolve("Lib.dll"));
    }

    [Fact]
    public void Resolve_LibraryBuildOutput_FindsPackagesInPackageFolder()
    {
        // A class library's bin directory: just the library. Its packages stay in the package folder.
        Touch(InOutput("Lib.dll"));
        WriteDepsFile("Lib", $"{LibLibrary}, {PortableLibraries}");

        var humanizer = Touch(InPackages("humanizer.core/2.14.1/lib/net6.0/Humanizer.dll"));
        Touch(InPackages("microsoft.data.sqlclient/5.1.9/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        var sqlClient = Touch(InPackages("microsoft.data.sqlclient/5.1.9/runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        Touch(InPackages("microsoft.data.sqlclient/5.1.9/runtimes/win/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        var sqlite = Touch(InPackages("sqlitepclraw.lib.e_sqlite3/2.1.2/runtimes/linux-x64/native/libe_sqlite3.so"));
        Touch(InPackages("sqlitepclraw.lib.e_sqlite3/2.1.2/runtimes/linux-musl-x64/native/libe_sqlite3.so"));
        Touch(InPackages("sqlitepclraw.lib.e_sqlite3/2.1.2/runtimes/win-x64/native/e_sqlite3.dll"));

        var dependencies = Resolve("Lib.dll");

        Assert.Equal(InOutput("Lib.deps.json"), dependencies.DepsFilePath);
        Assert.Equal(Sorted(humanizer, sqlClient, sqlite), PathsOf(dependencies));
        Assert.Empty(dependencies.MissingFiles);
        Assert.Equal(10, dependencies.NetCoreAppMajorVersion);
        Assert.False(dependencies.UsesAspNet);
    }

    [Fact]
    public void Resolve_PicksFilesForTheGivenPlatform()
    {
        Touch(InOutput("Lib.dll"));
        WriteDepsFile("Lib", $"{LibLibrary}, {PortableLibraries}");

        var humanizer = Touch(InPackages("humanizer.core/2.14.1/lib/net6.0/Humanizer.dll"));
        Touch(InPackages("microsoft.data.sqlclient/5.1.9/runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        var sqlClient = Touch(InPackages("microsoft.data.sqlclient/5.1.9/runtimes/win/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        Touch(InPackages("sqlitepclraw.lib.e_sqlite3/2.1.2/runtimes/linux-x64/native/libe_sqlite3.so"));
        var sqlite = Touch(InPackages("sqlitepclraw.lib.e_sqlite3/2.1.2/runtimes/win-x64/native/e_sqlite3.dll"));

        var dependencies = Resolve("Lib.dll", _windows);

        Assert.Equal(Sorted(humanizer, sqlClient, sqlite), PathsOf(dependencies));
    }

    [Fact]
    public void Resolve_UsesPlatformNeutralFile_WhenNoPlatformSpecificOneMatches()
    {
        Touch(InOutput("Lib.dll"));
        WriteDepsFile("Lib", $"{LibLibrary}, {PortableLibraries}");

        Touch(InPackages("humanizer.core/2.14.1/lib/net6.0/Humanizer.dll"));
        var sqlClient = Touch(InPackages("microsoft.data.sqlclient/5.1.9/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        Touch(InPackages("microsoft.data.sqlclient/5.1.9/runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll"));

        var dependencies = Resolve("Lib.dll", ["browser-wasm", "browser", "any", "base"]);

        Assert.Contains(sqlClient, PathsOf(dependencies));
        Assert.DoesNotContain(dependencies.Assets, asset => asset.Path.Contains("runtimes"));
        Assert.Empty(dependencies.MissingFiles);
    }

    [Fact]
    public void Resolve_AppBuildOutput_PrefersPlatformSpecificFilesUnderRuntimes()
    {
        // An app's bin directory (or a library's publish directory): packages are copied in, with the files
        // that differ by platform under runtimes/. The top-level copy is the platform-neutral one.
        Touch(InOutput("Lib.dll"));
        WriteDepsFile("Lib", $"{LibLibrary}, {PortableLibraries}");

        var humanizer = Touch(InOutput("Humanizer.dll"));
        Touch(InOutput("Microsoft.Data.SqlClient.dll"));
        var sqlClient = Touch(InOutput("runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        Touch(InOutput("runtimes/win/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        var sqlite = Touch(InOutput("runtimes/linux-x64/native/libe_sqlite3.so"));

        // The package folder has them too. What is in the output wins.
        Touch(InPackages("humanizer.core/2.14.1/lib/net6.0/Humanizer.dll"));

        var dependencies = Resolve("Lib.dll");

        Assert.Equal(Sorted(humanizer, sqlClient, sqlite), PathsOf(dependencies));
        Assert.Empty(dependencies.MissingFiles);
    }

    [Fact]
    public void Resolve_LibraryInsideAppOutput_UsesTheAppsDepsFile_AndOnlyWhatTheLibraryNeeds()
    {
        Touch(InOutput("App.dll"));
        Touch(InOutput("Lib.dll"));
        Touch(InOutput("Unrelated.dll"));
        var humanizer = Touch(InOutput("Humanizer.dll"));
        var sqlClient = Touch(InOutput("runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        var sqlite = Touch(InOutput("runtimes/linux-x64/native/libe_sqlite3.so"));

        WriteDepsFile(
            "App",
            $$"""
              "App/1.0.0": {
                "dependencies": { "Lib": "1.0.0", "Unrelated": "1.0.0" },
                "runtime": { "App.dll": {} }
              },
              "Unrelated/1.0.0": { "runtime": { "lib/net8.0/Unrelated.dll": {} } },
              {{LibLibrary}},
              {{PortableLibraries}}
              """);

        var dependencies = Resolve("Lib.dll");

        Assert.Equal(InOutput("App.deps.json"), dependencies.DepsFilePath);
        Assert.Equal(Sorted(humanizer, sqlClient, sqlite), PathsOf(dependencies));
    }

    [Fact]
    public void Resolve_App_IncludesTheLibrariesItReferences()
    {
        Touch(InOutput("App.dll"));
        var lib = Touch(InOutput("Lib.dll"));
        var humanizer = Touch(InOutput("Humanizer.dll"));

        WriteDepsFile(
            "App",
            """
            "App/1.0.0": { "dependencies": { "Lib": "1.0.0" }, "runtime": { "App.dll": {} } },
            "Lib/1.0.0": { "dependencies": { "Humanizer.Core": "2.14.1" }, "runtime": { "Lib.dll": {} } },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """);

        Assert.Equal(Sorted(lib, humanizer), PathsOf(Resolve("App.dll")));
    }

    [Fact]
    public void Resolve_IgnoresDepsFilesOfOtherAssemblies()
    {
        Touch(InOutput("Other.dll"));
        Touch(InOutput("Humanizer.dll"));
        WriteDepsFile("Lib", $"{LibLibrary}, {PortableLibraries}");

        Assert.Same(AssemblyFileDependencies.None, Resolve("Other.dll"));
    }

    [Fact]
    public void Resolve_PublishForOnePlatform_FindsFilesFlatInTheDirectory()
    {
        // Publishing for one platform puts every file directly in the directory. The deps file still names each
        // file by its path in the package; newer SDKs add where it was copied to.
        Touch(InOutput("Lib.dll"));
        var humanizer = Touch(InOutput("Humanizer.dll"));
        var sqlClient = Touch(InOutput("Microsoft.Data.SqlClient.dll"));
        var sqlite = Touch(InOutput("libe_sqlite3.so"));

        WriteDepsFile(
            "Lib",
            $$"""
              {{LibLibrary}},
              "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } },
              "Microsoft.Data.SqlClient/5.1.9": {
                "dependencies": { "SQLitePCLRaw.lib.e_sqlite3": "2.1.2" },
                "runtime": {
                  "runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll": { "localPath": "Microsoft.Data.SqlClient.dll" }
                }
              },
              "SQLitePCLRaw.lib.e_sqlite3/2.1.2": {
                "native": { "runtimes/linux-x64/native/libe_sqlite3.so": {} }
              }
              """,
            ".NETCoreApp,Version=v10.0/linux-x64");

        var dependencies = Resolve("Lib.dll");

        Assert.Equal(Sorted(humanizer, sqlClient, sqlite), PathsOf(dependencies));
        Assert.Empty(dependencies.MissingFiles);
        Assert.Equal(10, dependencies.NetCoreAppMajorVersion);
    }

    [Fact]
    public void Resolve_SelfContainedPublish_LeavesOutTheBundledDotNet()
    {
        Touch(InOutput("App.dll"));
        Touch(InOutput("System.Text.Json.dll"));
        Touch(InOutput("libcoreclr.so"));
        var humanizer = Touch(InOutput("Humanizer.dll"));

        WriteDepsFile(
            "App",
            """
            "App/1.0.0": {
              "dependencies": {
                "Humanizer.Core": "2.14.1",
                "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64": "10.0.1"
              },
              "runtime": { "App.dll": {} }
            },
            "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.1": {
              "runtime": { "System.Text.Json.dll": {} },
              "native": { "libcoreclr.so": {} }
            },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """,
            ".NETCoreApp,Version=v10.0/linux-x64");

        Assert.Equal([humanizer], PathsOf(Resolve("App.dll")));
    }

    [Fact]
    public void Resolve_ReportsFilesThatCannotBeFound()
    {
        Touch(InOutput("Lib.dll"));
        WriteDepsFile("Lib", $"{LibLibrary}, {PortableLibraries}");

        var humanizer = Touch(InPackages("humanizer.core/2.14.1/lib/net6.0/Humanizer.dll"));

        var dependencies = Resolve("Lib.dll");

        Assert.Equal([humanizer], PathsOf(dependencies));
        Assert.Equal(
            [
                new MissingDependencyFile("Microsoft.Data.SqlClient", "5.1.9", "Microsoft.Data.SqlClient.dll"),
                new MissingDependencyFile("SQLitePCLRaw.lib.e_sqlite3", "2.1.2", "libe_sqlite3.so")
            ],
            dependencies.MissingFiles);
    }

    [Fact]
    public void Resolve_LooksInEveryPackageFolder()
    {
        Touch(InOutput("Lib.dll"));
        WriteDepsFile(
            "Lib",
            """
            "Lib/1.0.0": { "dependencies": { "Humanizer.Core": "2.14.1" }, "runtime": { "Lib.dll": {} } },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """);

        var fallbackFolder = Path.Combine(_root, "fallback");
        var humanizer = Touch(Path.Combine(fallbackFolder, "humanizer.core/2.14.1/lib/net6.0/Humanizer.dll"));

        var dependencies = AssemblyFileDependencies.Resolve(InOutput("Lib.dll"), [_packages, fallbackFolder], _linux);

        Assert.Equal([Path.GetFullPath(humanizer)], PathsOf(dependencies));
    }

    [Theory]
    [InlineData("""{ "runtimeOptions": { "framework": { "name": "Microsoft.AspNetCore.App", "version": "10.0.0" } } }""", true)]
    [InlineData("""{ "runtimeOptions": { "frameworks": [ { "name": "Microsoft.NETCore.App" }, { "name": "Microsoft.AspNetCore.App" } ] } }""", true)]
    [InlineData("""{ "runtimeOptions": { "includedFrameworks": [ { "name": "Microsoft.AspNetCore.App" } ] } }""", true)]
    [InlineData("""{ "runtimeOptions": { "framework": { "name": "Microsoft.NETCore.App", "version": "10.0.0" } } }""", false)]
    [InlineData("not json", false)]
    public void Resolve_UsesAspNet_GoesByTheRuntimeConfigFile(string runtimeConfig, bool expected)
    {
        Touch(InOutput("App.dll"));
        WriteDepsFile("App", """ "App/1.0.0": { "runtime": { "App.dll": {} } } """);
        File.WriteAllText(InOutput("App.runtimeconfig.json"), runtimeConfig);

        Assert.Equal(expected, Resolve("App.dll").UsesAspNet);
    }

    [Fact]
    public void GetCandidateDepsFiles_IsTheAssemblysOwnFile_WhenItHasOne()
    {
        Touch(InOutput("Lib.dll"));
        WriteDepsFile("Lib", LibLibrary);
        WriteDepsFile("App", LibLibrary);

        Assert.Equal([InOutput("Lib.deps.json")], AssemblyFileDependencies.GetCandidateDepsFiles(InOutput("Lib.dll")));
    }

    [Fact]
    public void GetCandidateDepsFiles_IsEveryFileInTheDirectory_WhenTheAssemblyHasNone()
    {
        Touch(InOutput("Lib.dll"));
        Touch(InOutput("Tests.dll"));
        Touch(InOutput("App.dll"));
        WriteDepsFile("Tests", LibLibrary);
        WriteDepsFile("App", LibLibrary);

        // Left behind by an assembly that is no longer there
        WriteDepsFile("Old", LibLibrary);

        Assert.Equal(
            [InOutput("App.deps.json"), InOutput("Tests.deps.json")],
            AssemblyFileDependencies.GetCandidateDepsFiles(InOutput("Lib.dll")));
    }

    [Fact]
    public void GetCandidateDepsFiles_IsEmpty_WhenDirectoryDoesNotExist()
    {
        Assert.Empty(AssemblyFileDependencies.GetCandidateDepsFiles(Path.Combine(_root, "nowhere", "Lib.dll")));
    }

    private AssemblyFileDependencies ResolveFolder(string[]? runtimeIdentifiers = null)
    {
        return AssemblyFileDependencies.ResolveFolder(_output, [_packages], runtimeIdentifiers ?? _linux);
    }

    [Fact]
    public void ResolveFolder_ReturnsNone_WhenFolderDoesNotExist()
    {
        var dependencies = AssemblyFileDependencies.ResolveFolder(Path.Combine(_root, "nowhere"), [_packages], _linux);

        Assert.Same(AssemblyFileDependencies.None, dependencies);
    }

    [Fact]
    public void ResolveFolder_WithoutDepsFile_IsEveryAssemblyInTheFolder()
    {
        var a = Touch(InOutput("A.dll"));
        var b = Touch(InOutput("B.dll"));
        Touch(InOutput("notes.txt"));
        Touch(InOutput("sub/C.dll"));

        var dependencies = ResolveFolder();

        Assert.Null(dependencies.DepsFilePath);
        Assert.Equal(Sorted(a, b), PathsOf(dependencies));
        Assert.Empty(dependencies.MissingFiles);
    }

    [Fact]
    public void ResolveFolder_LibraryBuildOutput_IncludesTheLibraryAndItsPackagesFromThePackageFolder()
    {
        var lib = Touch(InOutput("Lib.dll"));
        WriteDepsFile("Lib", $"{LibLibrary}, {PortableLibraries}");

        var humanizer = Touch(InPackages("humanizer.core/2.14.1/lib/net6.0/Humanizer.dll"));
        var sqlClient = Touch(InPackages("microsoft.data.sqlclient/5.1.9/runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        var sqlite = Touch(InPackages("sqlitepclraw.lib.e_sqlite3/2.1.2/runtimes/linux-x64/native/libe_sqlite3.so"));

        var dependencies = ResolveFolder();

        Assert.Equal(InOutput("Lib.deps.json"), dependencies.DepsFilePath);
        Assert.Equal(Sorted(lib, humanizer, sqlClient, sqlite), PathsOf(dependencies));
        Assert.Empty(dependencies.MissingFiles);
        Assert.Equal(10, dependencies.NetCoreAppMajorVersion);
    }

    [Fact]
    public void ResolveFolder_AppBuildOutput_LeavesOutTheFileThatIsNotForThisPlatform()
    {
        // The top-level SqlClient is the platform-neutral one. The deps file picks the one under runtimes/, and
        // the folder must not bring the other back in.
        var app = Touch(InOutput("App.dll"));
        var lib = Touch(InOutput("Lib.dll"));
        var humanizer = Touch(InOutput("Humanizer.dll"));
        Touch(InOutput("Microsoft.Data.SqlClient.dll"));
        var sqlClient = Touch(InOutput("runtimes/unix/lib/net6.0/Microsoft.Data.SqlClient.dll"));
        var sqlite = Touch(InOutput("runtimes/linux-x64/native/libe_sqlite3.so"));

        WriteDepsFile(
            "App",
            $$"""
              "App/1.0.0": { "dependencies": { "Lib": "1.0.0" }, "runtime": { "App.dll": {} } },
              {{LibLibrary}},
              {{PortableLibraries}}
              """);

        Assert.Equal(Sorted(app, lib, humanizer, sqlClient, sqlite), PathsOf(ResolveFolder()));
    }

    [Fact]
    public void ResolveFolder_IncludesAssembliesThatNoDepsFileLists()
    {
        var lib = Touch(InOutput("Lib.dll"));
        var humanizer = Touch(InOutput("Humanizer.dll"));
        var plugin = Touch(InOutput("Plugin.dll"));

        WriteDepsFile(
            "Lib",
            """
            "Lib/1.0.0": { "dependencies": { "Humanizer.Core": "2.14.1" }, "runtime": { "Lib.dll": {} } },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """);

        Assert.Equal(Sorted(lib, humanizer, plugin), PathsOf(ResolveFolder()));
    }

    [Fact]
    public void ResolveFolder_SelfContainedPublish_LeavesOutTheBundledDotNet()
    {
        var app = Touch(InOutput("App.dll"));
        var humanizer = Touch(InOutput("Humanizer.dll"));
        Touch(InOutput("System.Private.CoreLib.dll"));
        Touch(InOutput("System.Text.Json.dll"));

        WriteDepsFile(
            "App",
            """
            "App/1.0.0": {
              "dependencies": {
                "Humanizer.Core": "2.14.1",
                "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64": "10.0.1"
              },
              "runtime": { "App.dll": {} }
            },
            "runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.1": {
              "runtime": { "System.Private.CoreLib.dll": {}, "System.Text.Json.dll": {} }
            },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """,
            ".NETCoreApp,Version=v10.0/linux-x64");

        Assert.Equal(Sorted(app, humanizer), PathsOf(ResolveFolder()));
    }

    [Fact]
    public void ResolveFolder_CombinesEveryDepsFileInTheFolder()
    {
        var app = Touch(InOutput("App.dll"));
        var tests = Touch(InOutput("Tests.dll"));
        var humanizer = Touch(InOutput("Humanizer.dll"));

        WriteDepsFile(
            "App",
            """
            "App/1.0.0": { "dependencies": { "Humanizer.Core": "2.14.1" }, "runtime": { "App.dll": {} } },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """,
            ".NETCoreApp,Version=v8.0");
        WriteDepsFile(
            "Tests",
            """
            "Tests/1.0.0": { "dependencies": { "Unrelated": "1.0.0" }, "runtime": { "Tests.dll": {} } },
            "Unrelated/1.0.0": { "runtime": { "lib/net8.0/Unrelated.dll": {} } }
            """);

        var dependencies = ResolveFolder();

        Assert.Equal(Sorted(app, tests, humanizer), PathsOf(dependencies));
        Assert.Equal([new MissingDependencyFile("Unrelated", "1.0.0", "Unrelated.dll")], dependencies.MissingFiles);
        Assert.Equal(10, dependencies.NetCoreAppMajorVersion);
    }

    [Fact]
    public void ResolveFor_ResolvesAssemblyFilesAndFolders_AndNothingElse()
    {
        var lib = Touch(InOutput("Lib.dll"));
        var other = Touch(InOutput("Other.dll"));

        var forFolder = AssemblyFileDependencies.ResolveFor(new AssemblyFolderReference(_output));
        var forFile = AssemblyFileDependencies.ResolveFor(new AssemblyFileReference(lib));
        var forPackage = AssemblyFileDependencies.ResolveFor(new PackageReference("Some.Package", "Some", "1.0.0"));

        Assert.Equal(Sorted(lib, other), PathsOf(forFolder!));
        Assert.Same(AssemblyFileDependencies.None, forFile);
        Assert.Null(forPackage);
    }

    [Fact]
    public void GetProjectAssemblies_IsWhatTheProjectsBuilt_WhenADepsFileTellsThemApart()
    {
        var app = Touch(InOutput("App.dll"));
        var lib = Touch(InOutput("Lib.dll"));
        Touch(InOutput("Humanizer.dll"));

        // Not from a package either: put there some other way
        var plugin = Touch(InOutput("Plugin.dll"));

        WriteDepsFile(
            "App",
            """
            "App/1.0.0": { "dependencies": { "Lib": "1.0.0" }, "runtime": { "App.dll": {} } },
            "Lib/1.0.0": { "dependencies": { "Humanizer.Core": "2.14.1" }, "runtime": { "Lib.dll": {} } },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """);

        Assert.Equal(Sorted(app, lib, plugin), AssemblyFileDependencies.GetProjectAssemblies(_output).Order());
    }

    [Fact]
    public void GetProjectAssemblies_IsEveryAssembly_WhenThereIsNoDepsFile()
    {
        var a = Touch(InOutput("A.dll"));
        var b = Touch(InOutput("B.dll"));

        Assert.Equal(Sorted(a, b), AssemblyFileDependencies.GetProjectAssemblies(_output).Order());
    }

    [Fact]
    public void ResolveFolder_IgnoresADepsFileWhoseAssemblyIsNotThere()
    {
        var app = Touch(InOutput("App.dll"));
        WriteDepsFile("App", """ "App/1.0.0": { "runtime": { "App.dll": {} } } """);

        // Left behind by an assembly that is no longer there. What it lists is nothing the folder needs.
        WriteDepsFile(
            "Old",
            """
            "Old/1.0.0": { "dependencies": { "Humanizer.Core": "2.14.1" }, "runtime": { "Old.dll": {} } },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """);

        var dependencies = ResolveFolder();

        Assert.Equal([app], PathsOf(dependencies));
        Assert.Empty(dependencies.MissingFiles);
    }

    [Fact]
    public void ResolveFolder_SelfContainedPublishWithoutItsDepsFile_LeavesOutWhatDotNetHas()
    {
        var app = Touch(InOutput("App.dll"));
        var humanizer = Touch(InOutput("Humanizer.dll"));
        Touch(InOutput("System.Private.CoreLib.dll"));
        Touch(InOutput("System.Runtime.dll"));
        Touch(InOutput("System.Linq.Expressions.dll"));

        Assert.Equal(Sorted(app, humanizer), PathsOf(ResolveFolder()));
    }

    [Fact]
    public void ResolveFolder_KeepsAnAssemblyDotNetAlsoHas_WhenTheFolderDoesNotCarryDotNet()
    {
        // Put there by a package, not by a copy of .NET
        var app = Touch(InOutput("App.dll"));
        var linq = Touch(InOutput("System.Linq.Expressions.dll"));

        Assert.Equal(Sorted(app, linq), PathsOf(ResolveFolder()));
    }

    [Fact]
    public void GetCompilationHints_SaysWhenAFolderHasNoAssemblies()
    {
        var reference = new AssemblyFolderReference(Path.Combine(_root, "not-built"));
        var dependencies = AssemblyFileDependencies.ResolveFor(reference)!;

        var hint = Assert.Single(dependencies.GetCompilationHints(reference, DotNetFrameworkVersion.DotNet10, false));

        Assert.Contains("does not exist or has no assemblies", hint);
        Assert.Contains(reference.FolderPath, hint);
    }

    [Fact]
    public void GetCompilationHints_SaysWhenAnAssemblyFileDoesNotExist()
    {
        var reference = new AssemblyFileReference(InOutput("NotBuilt.dll"));
        var dependencies = AssemblyFileDependencies.ResolveFor(reference)!;

        var hint = Assert.Single(dependencies.GetCompilationHints(reference, DotNetFrameworkVersion.DotNet10, false));

        Assert.Contains("'NotBuilt.dll' does not exist", hint);
    }

    [Fact]
    public void GetCompilationHints_SaysNothing_WhenAllIsWell()
    {
        var lib = Touch(InOutput("Lib.dll"));

        foreach (Reference reference in new Reference[] { new AssemblyFileReference(lib), new AssemblyFolderReference(_output) })
        {
            var dependencies = AssemblyFileDependencies.ResolveFor(reference)!;

            Assert.Empty(dependencies.GetCompilationHints(reference, DotNetFrameworkVersion.DotNet10, false));
            Assert.Empty(dependencies.GetWarnings(reference));
        }
    }

    [Fact]
    public void GetWarnings_NamesAFolderByItsPath()
    {
        Touch(InOutput("Lib.dll"));
        WriteDepsFile(
            "Lib",
            """
            "Lib/1.0.0": { "dependencies": { "Humanizer.Core": "2.14.1" }, "runtime": { "Lib.dll": {} } },
            "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } }
            """);

        var reference = new AssemblyFolderReference(_output);
        var dependencies = AssemblyFileDependencies.ResolveFolder(_output, [_packages], _linux);

        var warning = Assert.Single(dependencies.GetWarnings(reference));

        Assert.Contains($"'output' ({_output})", warning);
        Assert.Contains("Humanizer.dll (Humanizer.Core 2.14.1)", warning);
    }


    [Fact]
    public void ResolveFolder_SelfContainedPublishWithoutItsDepsFile_KeepsWhatOnlyAspNetHas()
    {
        // A script only gets ASP.NET Core's assemblies if it asks for them, so the folder's own are not left out,
        // whether or not the process that resolves the folder runs on ASP.NET Core
        var app = Touch(InOutput("App.dll"));
        var logging = Touch(InOutput("Microsoft.Extensions.Logging.dll"));
        var aspNet = Touch(InOutput("Microsoft.AspNetCore.Http.dll"));
        Touch(InOutput("System.Private.CoreLib.dll"));
        Touch(InOutput("System.Runtime.dll"));

        Assert.Equal(Sorted(app, logging, aspNet), PathsOf(ResolveFolder()));
    }

    [Theory]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/System.Runtime.dll", "Microsoft.NETCore.App", true)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.AspNetCore.App/10.0.1/Microsoft.Extensions.Logging.dll", "Microsoft.NETCore.App", false)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.AspNetCore.App/10.0.1/Microsoft.Extensions.Logging.dll", "Microsoft.AspNetCore.App", true)]
    [InlineData("/app/System.Runtime.dll", "Microsoft.NETCore.App", false)]
    [InlineData("System.Runtime.dll", "Microsoft.NETCore.App", false)]
    public void InstalledFrameworkAssemblies_TellsAFrameworksAssembliesByTheirDirectory(
        string assemblyPath,
        string frameworkName,
        bool expected)
    {
        Assert.Equal(expected, InstalledFrameworkAssemblies.IsInFrameworkDirectory(assemblyPath, frameworkName));
    }

    [Fact]
    public void InstalledFrameworkAssemblies_KnowsWhatTheBaseFrameworkHas()
    {
        Assert.True(InstalledFrameworkAssemblies.IsIn("System.Runtime", DotNetRuntimeVersion.NetCoreFrameworkName));
        Assert.False(InstalledFrameworkAssemblies.IsIn("System.Runtime", DotNetRuntimeVersion.AspNetCoreFrameworkName));
        Assert.False(InstalledFrameworkAssemblies.IsIn("NetPad.Runtime", DotNetRuntimeVersion.NetCoreFrameworkName));
    }

    [Fact]
    public void GetProjectAssemblies_LeavesOutTheBundledDotNet_WhenThereIsNoDepsFile()
    {
        var app = Touch(InOutput("App.dll"));
        Touch(InOutput("System.Private.CoreLib.dll"));
        Touch(InOutput("System.Runtime.dll"));

        Assert.Equal([app], AssemblyFileDependencies.GetProjectAssemblies(_output));
    }

    /// <summary>
    /// Builds a library that uses a type from another assembly, and leaves that other assembly out of the output.
    /// </summary>
    private void EmitLibThatUses(string otherAssemblyName)
    {
        var other = AssemblyTestHelper.EmitAssembly(
            Path.Combine(_root, "elsewhere", $"{otherAssemblyName}.dll"),
            otherAssemblyName,
            "namespace Other { public class Thing { } }");

        AssemblyTestHelper.EmitAssembly(
            InOutput("Lib.dll"),
            "Lib",
            "public class UsesIt { public Other.Thing? Thing; }",
            other);
    }

    [Theory]
    [InlineData("Microsoft.AspNetCore.Http.Abstractions", true)]
    [InlineData("Some.Other.Library", false)]
    public void Resolve_UsesAspNet_WhenALibraryUsesAspNetAssembliesItDoesNotBringAlong(
        string referencedAssemblyName,
        bool expected)
    {
        // A class library with a framework reference to ASP.NET Core: no runtime config file, and nothing in
        // its .deps.json file about it
        EmitLibThatUses(referencedAssemblyName);
        WriteDepsFile("Lib", """ "Lib/1.0.0": { "runtime": { "Lib.dll": {} } } """);

        Assert.Equal(expected, Resolve("Lib.dll").UsesAspNet);
        Assert.Equal(expected, ResolveFolder().UsesAspNet);
    }

    [Fact]
    public void Resolve_DoesNotUseAspNet_WhenTheAspNetAssemblyComesWithAPackage()
    {
        EmitLibThatUses("Microsoft.AspNetCore.Http.Abstractions");
        Touch(InPackages("aspnet.http/2.3.0/lib/netstandard2.0/Microsoft.AspNetCore.Http.Abstractions.dll"));
        WriteDepsFile(
            "Lib",
            """
            "Lib/1.0.0": { "dependencies": { "AspNet.Http": "2.3.0" }, "runtime": { "Lib.dll": {} } },
            "AspNet.Http/2.3.0": { "runtime": { "lib/netstandard2.0/Microsoft.AspNetCore.Http.Abstractions.dll": {} } }
            """);

        Assert.False(Resolve("Lib.dll").UsesAspNet);
    }

    [Fact]
    public void GetCompilationHints_SuggestsAspNet_ForALibraryThatUsesIt()
    {
        EmitLibThatUses("Microsoft.AspNetCore.Http.Abstractions");
        WriteDepsFile("Lib", """ "Lib/1.0.0": { "runtime": { "Lib.dll": {} } } """);
        var reference = new AssemblyFileReference(InOutput("Lib.dll"));
        var dependencies = Resolve("Lib.dll");

        Assert.Contains(
            dependencies.GetCompilationHints(reference, DotNetFrameworkVersion.DotNet10, scriptUsesAspNet: false),
            hint => hint.Contains("uses ASP.NET Core"));
        Assert.Empty(dependencies.GetCompilationHints(reference, DotNetFrameworkVersion.DotNet10, scriptUsesAspNet: true));
    }

    private static (string Path, string Culture)[] SatellitesOf(AssemblyFileDependencies dependencies)
    {
        return dependencies.SatelliteAssemblies
            .Select(satellite => (satellite.Path, satellite.Culture))
            .OrderBy(satellite => satellite.Path, StringComparer.Ordinal)
            .ToArray();
    }

    private const string LibWithResources =
        """
        "Lib/1.0.0": {
          "dependencies": { "Humanizer.Core": "2.14.1", "Humanizer.Core.de": "2.14.1" },
          "runtime": { "Lib.dll": {} },
          "resources": { "de/Lib.resources.dll": { "locale": "de" } }
        },
        "Humanizer.Core/2.14.1": { "runtime": { "lib/net6.0/Humanizer.dll": {} } },
        "Humanizer.Core.de/2.14.1": {
          "dependencies": { "Humanizer.Core": "2.14.1" },
          "resources": { "lib/net6.0/de/Humanizer.resources.dll": { "locale": "de" } }
        },
        "Unrelated/1.0.0": { "resources": { "lib/net6.0/fr/Unrelated.resources.dll": { "locale": "fr" } } }
        """;

    [Fact]
    public void Resolve_LibraryBuildOutput_FindsResourceAssembliesBesideItAndInPackageFolders()
    {
        Touch(InOutput("Lib.dll"));
        var own = Touch(InOutput("de/Lib.resources.dll"));
        var humanizer = Touch(InPackages("humanizer.core/2.14.1/lib/net6.0/Humanizer.dll"));
        var fromPackage = Touch(InPackages("humanizer.core.de/2.14.1/lib/net6.0/de/Humanizer.resources.dll"));
        Touch(InPackages("unrelated/1.0.0/lib/net6.0/fr/Unrelated.resources.dll"));
        WriteDepsFile("Lib", LibWithResources);

        var dependencies = Resolve("Lib.dll");

        // Resource assemblies are not for referencing, so they are kept apart from the rest
        Assert.Equal([humanizer], PathsOf(dependencies));
        Assert.Equal([(own, "de"), (fromPackage, "de")], SatellitesOf(dependencies));
        Assert.Empty(dependencies.MissingFiles);
    }

    [Fact]
    public void Resolve_AppBuildOutput_FindsResourceAssembliesInCultureDirectories()
    {
        Touch(InOutput("Lib.dll"));
        Touch(InOutput("Humanizer.dll"));
        var own = Touch(InOutput("de/Lib.resources.dll"));
        var fromPackage = Touch(InOutput("de/Humanizer.resources.dll"));
        WriteDepsFile("Lib", LibWithResources);

        Assert.Equal([(fromPackage, "de"), (own, "de")], SatellitesOf(Resolve("Lib.dll")));
    }

    [Fact]
    public void Resolve_DoesNotReportAResourceAssemblyThatIsNotThere()
    {
        Touch(InOutput("Lib.dll"));
        Touch(InOutput("Humanizer.dll"));
        WriteDepsFile("Lib", LibWithResources);

        var dependencies = Resolve("Lib.dll");

        Assert.Empty(dependencies.SatelliteAssemblies);
        Assert.Empty(dependencies.MissingFiles);
    }

    [Fact]
    public void ResolveFolder_FindsResourceAssembliesThatNoDepsFileLists()
    {
        var lib = Touch(InOutput("Lib.dll"));
        var german = Touch(InOutput("de/Lib.resources.dll"));
        var french = Touch(InOutput("fr/Lib.resources.dll"));

        // Not the resources of an assembly in the folder
        Touch(InOutput("de/Gone.resources.dll"));

        var dependencies = ResolveFolder();

        Assert.Equal([lib], PathsOf(dependencies));
        Assert.Equal([(german, "de"), (french, "fr")], SatellitesOf(dependencies));
    }
}
