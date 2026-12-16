using System.Reflection;
using NetPad.ExecutionModel.ClientServer;

namespace NetPad.Runtime.Tests.ExecutionModel.ClientServer;

public sealed class ScriptAssemblyExecutorTests : IDisposable
{
    // An assembly that is part of .NET but not of this test project
    private static readonly string _installedAssemblyPath = typeof(System.Linq.Expressions.Expression).Assembly.Location;

    private readonly string _directory = Directory.CreateTempSubdirectory("NetPad_Tests_").FullName;

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private string CopyInstalledAssembly()
    {
        var path = Path.Combine(_directory, Path.GetFileName(_installedAssemblyPath));
        File.Copy(_installedAssemblyPath, path);
        return path;
    }

    private string EmitAssembly(string assemblyName, string version, string? fileVersion = null)
    {
        return AssemblyTestHelper.EmitEmptyAssembly(
            Path.Combine(_directory, $"{assemblyName}.dll"),
            assemblyName,
            version,
            fileVersion);
    }

    private static bool WouldLoad(string path)
    {
        return ScriptAssemblyExecutor.IsNewerThanInstalledFramework(path, AssemblyName.GetAssemblyName(path));
    }

    [Fact]
    public void CopyOfInstalledFrameworkAssembly_IsNotLoaded()
    {
        // What a self-contained publish directory holds, or a package that carries an assembly .NET also has
        Assert.False(WouldLoad(CopyInstalledAssembly()));
    }

    [Fact]
    public void OlderCopyOfInstalledFrameworkAssembly_IsNotLoaded()
    {
        var name = AssemblyName.GetAssemblyName(_installedAssemblyPath).Name!;

        Assert.False(WouldLoad(EmitAssembly(name, "1.0.0.0")));
    }

    [Fact]
    public void CopyOfFrameworkAssembly_IsLoaded_WhenNewerThanTheInstalledOne()
    {
        var name = AssemblyName.GetAssemblyName(_installedAssemblyPath).Name!;

        Assert.True(WouldLoad(EmitAssembly(name, "999.0.0.0")));
    }

    [Theory]
    [InlineData("999.0.0.0", true)]
    [InlineData("0.0.0.1", false)]
    public void CopyWithTheSameAssemblyVersion_IsLoaded_WhenItsFileVersionIsNewer(string fileVersion, bool expected)
    {
        // A fix to an assembly is released with a new file version and the same assembly version
        var installed = AssemblyName.GetAssemblyName(_installedAssemblyPath);

        Assert.Equal(expected, WouldLoad(EmitAssembly(installed.Name!, installed.Version!.ToString(), fileVersion)));
    }

    [Fact]
    public void AssemblyThatIsNotPartOfDotNet_IsLoaded()
    {
        Assert.True(WouldLoad(EmitAssembly("NetPad.Tests.NotPartOfDotNet", "1.0.0.0")));
    }


    [Theory]
    [InlineData("2.0.0.0", "1.0.0.0", true)]
    [InlineData("1.0.0.0", "1.0.0.0", true)]
    [InlineData("1.0.0.0", "2.0.0.0", false)]
    [InlineData(null, "2.0.0.0", true)]
    [InlineData("1.0.0.0", null, true)]
    public void LoadedAssembly_StandsInForARequest_UnlessANewerVersionIsAskedFor(
        string? loadedVersion,
        string? requestedVersion,
        bool expected)
    {
        Assert.Equal(
            expected,
            ScriptAssemblyExecutor.CanStandInFor(
                loadedVersion == null ? null : Version.Parse(loadedVersion),
                requestedVersion == null ? null : Version.Parse(requestedVersion)));
    }
}
