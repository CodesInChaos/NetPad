using System;
using System.IO;
using System.Threading.Tasks;
using Moq;
using NetPad.Controllers;
using NetPad.DotNet.References;
using NetPad.Packages;
using Xunit;

namespace NetPad.Apps.App.Tests.Controllers;

public sealed class AssembliesControllerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("NetPad_Tests_").FullName;
    private readonly AssembliesController _controller = new(Mock.Of<IPackageProvider>());

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>
    /// Lays out the output folder of a project "Lib" that uses a package: the project's assembly is a copy of
    /// NetPad's app assembly and the package's is a copy of xunit's, so the two have namespaces to tell apart.
    /// </summary>
    private void WriteProjectOutput(bool withDepsFile)
    {
        File.Copy(typeof(AssembliesController).Assembly.Location, Path.Combine(_folder, "Lib.dll"));
        File.Copy(typeof(Assert).Assembly.Location, Path.Combine(_folder, "Dep.dll"));

        if (!withDepsFile)
        {
            return;
        }

        File.WriteAllText(
            Path.Combine(_folder, "Lib.deps.json"),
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
    }

    [Fact]
    public async Task GetNamespaces_OfAFolder_AreThoseOfWhatItsProjectsBuilt()
    {
        WriteProjectOutput(withDepsFile: true);

        var namespaces = await _controller.GetNamespaces(new AssemblyFolderReference(_folder));

        Assert.Contains("NetPad.Controllers", namespaces);
        Assert.DoesNotContain("Xunit", namespaces);
    }

    [Fact]
    public async Task GetNamespaces_OfAFolderWithoutADepsFile_AreThoseOfEveryAssembly()
    {
        WriteProjectOutput(withDepsFile: false);

        var namespaces = await _controller.GetNamespaces(new AssemblyFolderReference(_folder));

        Assert.Contains("NetPad.Controllers", namespaces);
        Assert.Contains("Xunit", namespaces);
    }

    [Fact]
    public async Task GetNamespaces_OfAFolderThatDoesNotExist_Throws()
    {
        var reference = new AssemblyFolderReference(Path.Combine(_folder, "nowhere"));

        var exception = await Assert.ThrowsAsync<Exception>(() => _controller.GetNamespaces(reference));

        Assert.Contains("Folder does not exist", exception.Message);
    }
}
