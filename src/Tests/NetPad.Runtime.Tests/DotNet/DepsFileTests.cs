using NetPad.DotNet;

namespace NetPad.Runtime.Tests.DotNet;

public class DepsFileTests
{
    [Fact]
    public void Parse_ReadsLibrariesOfTheRuntimeTarget()
    {
        var depsFile = DepsFile.Parse(
            """
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v10.0/linux-x64", "signature": "" },
              "targets": {
                ".NETCoreApp,Version=v10.0": {},
                ".NETCoreApp,Version=v10.0/linux-x64": {
                  "App/1.0.0": {
                    "dependencies": { "Humanizer.Core": "2.14.1" },
                    "runtime": { "App.dll": {} }
                  },
                  "Humanizer.Core/2.14.1": {
                    "runtime": { "lib/net6.0/Humanizer.dll": { "assemblyVersion": "2.14.0.0" } }
                  }
                }
              },
              "libraries": {
                "App/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
                "Humanizer.Core/2.14.1": { "type": "package", "path": "humanizer.core/2.14.1" }
              }
            }
            """);

        Assert.Equal(".NETCoreApp,Version=v10.0/linux-x64", depsFile.TargetName);
        Assert.Equal(10, depsFile.NetCoreAppMajorVersion);
        Assert.Collection(
            depsFile.Libraries,
            app =>
            {
                Assert.Equal("App", app.Name);
                Assert.Equal("1.0.0", app.Version);
                Assert.Equal("project", app.Type);
                Assert.Null(app.Path);
                Assert.Equal(["Humanizer.Core/2.14.1"], app.Dependencies);
                Assert.Equal([new DepsAsset("App.dll", DepsAssetKind.Runtime, null, null)], app.Assets);
            },
            humanizer =>
            {
                Assert.Equal("Humanizer.Core/2.14.1", humanizer.Key);
                Assert.Equal("package", humanizer.Type);
                Assert.Equal("humanizer.core/2.14.1", humanizer.Path);
                Assert.Equal(
                    [new DepsAsset("lib/net6.0/Humanizer.dll", DepsAssetKind.Runtime, null, null)],
                    humanizer.Assets);
            });
    }

    [Fact]
    public void Parse_ReadsPlatformSpecificAndNativeAssets()
    {
        var depsFile = DepsFile.Parse(
            """
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0" },
              "targets": {
                ".NETCoreApp,Version=v8.0": {
                  "Some.Package/1.0.0": {
                    "runtime": { "lib/net8.0/Some.dll": {} },
                    "native": { "runtimes/linux-x64/native/libsome.so": { "localPath": "libsome.so" } },
                    "runtimeTargets": {
                      "runtimes/unix/lib/net8.0/Some.dll": { "rid": "unix", "assetType": "runtime" },
                      "runtimes/win-x64/native/some.dll": { "rid": "win-x64", "assetType": "native" },
                      "runtimes/win/lib/net8.0/Some.resources.dll": { "rid": "win", "assetType": "resources" }
                    }
                  }
                }
              }
            }
            """);

        var library = Assert.Single(depsFile.Libraries);

        Assert.Equal(
            [
                new DepsAsset("lib/net8.0/Some.dll", DepsAssetKind.Runtime, null, null),
                new DepsAsset("runtimes/linux-x64/native/libsome.so", DepsAssetKind.Native, null, "libsome.so"),
                new DepsAsset("runtimes/unix/lib/net8.0/Some.dll", DepsAssetKind.Runtime, "unix", null),
                new DepsAsset("runtimes/win-x64/native/some.dll", DepsAssetKind.Native, "win-x64", null)
            ],
            library.Assets);

        // A library that "libraries" says nothing about is taken to be a package
        Assert.Equal("package", library.Type);
    }

    [Fact]
    public void Parse_UsesFirstTarget_WhenRuntimeTargetIsNotNamed()
    {
        var depsFile = DepsFile.Parse(
            """
            {
              "targets": {
                ".NETStandard,Version=v2.0": { "Lib/1.0.0": { "runtime": { "Lib.dll": {} } } }
              }
            }
            """);

        Assert.Equal(".NETStandard,Version=v2.0", depsFile.TargetName);
        Assert.Null(depsFile.NetCoreAppMajorVersion);
        Assert.Single(depsFile.Libraries);
    }

    [Fact]
    public void Parse_ReturnsNoLibraries_WhenFileHasNoTargets()
    {
        var depsFile = DepsFile.Parse("{}");

        Assert.Null(depsFile.TargetName);
        Assert.Empty(depsFile.Libraries);
    }

    [Theory]
    [InlineData("lib/net8.0/Some.dll", null, "Some.dll")]
    [InlineData("runtimes/linux-x64/native/libsome.so", "native/libother.so", "libother.so")]
    public void Asset_FileName_ComesFromWhereTheFileIs(string path, string? localPath, string expected)
    {
        Assert.Equal(expected, new DepsAsset(path, DepsAssetKind.Runtime, null, localPath).FileName);
    }


    [Fact]
    public void Parse_ReadsResourceAssembliesWithTheirCulture()
    {
        var depsFile = DepsFile.Parse(
            """
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v10.0" },
              "targets": {
                ".NETCoreApp,Version=v10.0": {
                  "Lib/1.0.0": {
                    "runtime": { "Lib.dll": {} },
                    "resources": { "de/Lib.resources.dll": { "locale": "de" } }
                  },
                  "Humanizer.Core.de/2.14.1": {
                    "resources": {
                      "lib/net6.0/de/Humanizer.resources.dll": { "locale": "de", "localPath": "de/Humanizer.resources.dll" },
                      "lib/net6.0/xx/NoCulture.resources.dll": {}
                    }
                  }
                }
              }
            }
            """);

        var resources = depsFile.Libraries
            .SelectMany(library => library.Assets)
            .Where(asset => asset.Kind == DepsAssetKind.Resource)
            .ToArray();

        Assert.Equal(
            [("de/Lib.resources.dll", "de", null), ("lib/net6.0/de/Humanizer.resources.dll", "de", "de/Humanizer.resources.dll")],
            resources.Select(asset => (asset.Path, asset.Locale!, asset.LocalPath)));
    }
}
