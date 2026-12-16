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

        return EmitAssembly(path, assemblyName, attributes);
    }

    /// <summary>
    /// Compiles source code to an assembly and writes it to a file.
    /// </summary>
    /// <param name="path">The path to write the assembly to.</param>
    /// <param name="assemblyName">The name of the assembly.</param>
    /// <param name="source">The source code.</param>
    /// <param name="referencePaths">The assemblies the code uses, besides .NET's core library.</param>
    /// <returns>The path the assembly was written to.</returns>
    public static string EmitAssembly(string path, string assemblyName, string source, params string[] referencePaths)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var references = referencePaths
            .Prepend(typeof(object).Assembly.Location)
            .Select(referencePath => MetadataReference.CreateFromFile(referencePath));

        var result = CSharpCompilation.Create(
                assemblyName,
                [CSharpSyntaxTree.ParseText(source)],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .Emit(path);

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));

        return path;
    }

    /// <summary>
    /// Compiles a resource (satellite) assembly that has nothing in it but its name and its culture, and writes it
    /// to a file.
    /// </summary>
    /// <param name="path">The path to write the assembly to.</param>
    /// <param name="parentAssemblyName">The name of the assembly whose resources these are.</param>
    /// <param name="culture">The culture the resources are for.</param>
    /// <returns>The path the assembly was written to.</returns>
    public static string EmitSatelliteAssembly(string path, string parentAssemblyName, string culture)
    {
        return EmitAssembly(
            path,
            $"{parentAssemblyName}.resources",
            $"[assembly: System.Reflection.AssemblyCulture(\"{culture}\")]");
    }
}
