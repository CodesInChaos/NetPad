namespace NetPad.ExecutionModel.ClientServer;

/// <summary>
/// Options for a single run by <see cref="ClientServerScriptRunner"/>.
/// </summary>
public class ClientServerScriptRunnerOptions
{
    /// <summary>
    /// Whether a dump of a collection that takes a while to read is emitted in parts, as its items are
    /// read, instead of all at once when the collection ends. Turn this off when the run's output goes to
    /// something that does not put the parts of a dump back together. (Default: true)
    /// </summary>
    public bool IncrementalOutput { get; set; } = true;
}
