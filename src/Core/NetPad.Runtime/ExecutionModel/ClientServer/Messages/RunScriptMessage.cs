namespace NetPad.ExecutionModel.ClientServer.Messages;

/// <summary>
/// Tells script-host to run a script.
/// </summary>
/// <param name="RunId">Identifies this run.</param>
/// <param name="ScriptId">The ID of the script.</param>
/// <param name="ScriptName">The name of the script.</param>
/// <param name="ScriptFilePath">Where the script is saved, if it is.</param>
/// <param name="IsDirty">Whether the script has unsaved changes.</param>
/// <param name="ScriptHostDepDirPath">The directory holding the dependencies script-host loads itself.</param>
/// <param name="ScriptDirPath">The directory the script assembly was deployed to.</param>
/// <param name="ScriptAssemblyPath">The path of the compiled script assembly.</param>
/// <param name="ProbingPaths">Directories to search for the script's dependencies.</param>
/// <param name="DependencyFilePaths">
/// Files known to be dependencies of the script: managed assemblies and native libraries. They are used ahead of
/// anything found in <paramref name="ProbingPaths"/>.
/// </param>
/// <param name="IncrementalOutput">
/// Whether a dump of a collection that takes a while to read is emitted in parts, as its items are read.
/// </param>
public record RunScriptMessage(
    Guid RunId,
    Guid ScriptId,
    string ScriptName,
    string? ScriptFilePath,
    bool IsDirty,
    string ScriptHostDepDirPath,
    string ScriptDirPath,
    string ScriptAssemblyPath,
    string[] ProbingPaths,
    string[] DependencyFilePaths,
    bool IncrementalOutput
);
