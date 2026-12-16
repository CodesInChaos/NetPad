namespace NetPad.Compilation.Scripts.Dependencies;

/// <summary>
/// All dependencies required by a script to run.
/// </summary>
public class ScriptDependencies(List<ReferenceDependency> referenceDependencies, List<CodeDependency> codeDependencies)
{
    /// <summary>
    /// List of references a script needs to run.
    /// </summary>
    public List<ReferenceDependency> References { get; private set; } = referenceDependencies;

    /// <summary>
    /// List of code that should be added to a script for it to run.
    /// </summary>
    public List<CodeDependency> Code { get; private set; } = codeDependencies;

    /// <summary>
    /// Problems found while resolving dependencies that are likely to make the script fail. They are worth telling
    /// the user about whether or not the script goes on to compile.
    /// </summary>
    public List<string> Warnings { get; } = [];

    /// <summary>
    /// Things about the script's references that could explain a compilation error. They are only worth telling
    /// the user about if the script fails to compile.
    /// </summary>
    public List<string> CompilationHints { get; } = [];
}
