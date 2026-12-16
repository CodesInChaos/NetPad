using NetPad.Compilation.CSharp;

namespace NetPad.Runtime.Tests.Compilation.CSharp;

public sealed class CSharpCodeCompilerReferencesTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("NetPad_Tests_").FullName;

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private string Emit(string directoryName, string assemblyName, string version)
    {
        return AssemblyTestHelper.EmitEmptyAssembly(
            Path.Combine(_directory, directoryName, $"{assemblyName}.dll"),
            assemblyName,
            version);
    }

    [Fact]
    public void InputAssembly_IsLeftOut_WhenTheFrameworkHasTheSameOrANewerVersion()
    {
        var framework = Emit("framework", "Shared", "10.0.0.0");
        var older = Emit("package-a", "Shared", "6.0.0.0");
        var same = Emit("package-b", "Shared", "10.0.0.0");
        var locations = new HashSet<string> { framework };

        CSharpCodeCompiler.AddInputAssemblies(locations, [older, same]);

        Assert.Equal([framework], locations);
    }

    [Fact]
    public void InputAssembly_ReplacesTheFrameworks_WhenItIsNewer()
    {
        var framework = Emit("framework", "Shared", "8.0.0.0");
        var newer = Emit("package", "Shared", "9.0.0.0");
        var locations = new HashSet<string> { framework };

        CSharpCodeCompiler.AddInputAssemblies(locations, [newer]);

        Assert.Equal([newer], locations);
    }

    [Fact]
    public void InputAssembly_IsAdded_WhenTheFrameworkDoesNotHaveIt()
    {
        var framework = Emit("framework", "Shared", "10.0.0.0");
        var other = Emit("package", "Other", "1.0.0.0");

        // Named like the framework's file, but a different assembly
        var lookalike = AssemblyTestHelper.EmitEmptyAssembly(
            Path.Combine(_directory, "lookalike", "Shared.dll"),
            "NotShared",
            "1.0.0.0");

        var locations = new HashSet<string> { framework };

        CSharpCodeCompiler.AddInputAssemblies(locations, [other, lookalike]);

        Assert.Equal(new[] { framework, other, lookalike }.Order(), locations.Order());
    }
}
