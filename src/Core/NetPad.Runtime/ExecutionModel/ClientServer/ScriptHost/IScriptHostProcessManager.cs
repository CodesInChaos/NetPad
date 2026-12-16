using NetPad.Exceptions;
using NetPad.IO;

namespace NetPad.ExecutionModel.ClientServer.ScriptHost;

/// <summary>
/// Manages a single instance of the script-host process and provides a high-level
/// interface to send and receive messages to and from it.
/// </summary>
public interface IScriptHostProcessManager
{
    /// <summary>Checks whether the script-host is currently running.</summary>
    bool IsScriptHostRunning();

    /// <summary>
    /// Checks that script-host can be started for the script, without starting it.
    /// </summary>
    /// <exception cref="CannotRunScriptException">Something script-host needs to start is not available.</exception>
    void EnsureCanStart();

    /// <summary>
    /// Runs a script in script-host, starting script-host if it is not running.
    /// </summary>
    /// <param name="runId">Identifies this run.</param>
    /// <param name="scriptHostDepsDir">The directory holding the dependencies script-host loads itself.</param>
    /// <param name="scriptDir">The directory the script assembly was deployed to.</param>
    /// <param name="scriptAssemblyPath">The path of the compiled script assembly.</param>
    /// <param name="probingPaths">Directories to search for the script's dependencies.</param>
    /// <param name="dependencyFilePaths">
    /// Files known to be dependencies of the script. They are used ahead of anything found in
    /// <paramref name="probingPaths"/>.
    /// </param>
    /// <param name="incrementalOutput">
    /// Whether a dump of a collection that takes a while to read is emitted in parts, as its items are read.
    /// </param>
    void RunScript(
        Guid runId,
        DirectoryPath scriptHostDepsDir,
        DirectoryPath scriptDir,
        FilePath scriptAssemblyPath,
        string[] probingPaths,
        string[] dependencyFilePaths,
        bool incrementalOutput);

    /// <summary>Sends a message to the script-host.</summary>
    void Send<T>(T message) where T : class;

    void StopScriptHost();
}
