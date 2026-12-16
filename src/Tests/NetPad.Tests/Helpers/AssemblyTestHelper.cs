using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace NetPad.Tests.Helpers;

public static class AssemblyTestHelper
{
    /// <summary>
    /// Compiles an assembly that has nothing in it but a name and a version, and writes it to a file.
    /// </summary>
    /// <returns>The path the assembly was written to.</returns>
    public static string EmitEmptyAssembly(string path, string assemblyName, string version, string? fileVersion = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var attributes = $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")]";

        if (fileVersion != null)
        {
            attributes += $"[assembly: System.Reflection.AssemblyFileVersion(\"{fileVersion}\")]";
        }

        var result = CSharpCompilation.Create(
                assemblyName,
                [CSharpSyntaxTree.ParseText(attributes)],
                [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .Emit(path);

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        return path;
    }
}
