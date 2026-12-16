using System.Text.Json.Serialization;

namespace NetPad.Presentation;

public enum ScriptOutputKind
{
    Result,
    Sql,
    Error
}

public enum ScriptOutputFormat
{
    Text,
    Html,
    Json
}

/// <summary>
/// Output produced by running a user's script.
/// </summary>
/// <param name="Kind">The type of the output.</param>
/// <param name="Order">The order in which this output was emitted.</param>
/// <param name="Body">The body contents.</param>
/// <param name="Format">The format of the output.</param>
/// <param name="ElapsedMs">
/// Milliseconds between the start of user code and the moment this output was emitted.
/// </param>
[method: JsonConstructor]
public record ScriptOutput(
    ScriptOutputKind Kind,
    uint Order,
    string? Body,
    ScriptOutputFormat Format = ScriptOutputFormat.Text,
    long? ElapsedMs = null)
{
    public ScriptOutput(ScriptOutputKind kind, string? body, ScriptOutputFormat format = ScriptOutputFormat.Text)
        : this(kind, 0, body, format)
    {
    }

    /// <summary>
    /// If set, this output changes a <see cref="DumpContainer"/> that was dumped earlier, and
    /// <see cref="Body"/> is the content to put in it. Such an output is not part of the ordered
    /// sequence of outputs, so its <see cref="Order"/> is 0.
    /// </summary>
    public ScriptOutputContainerUpdate? ContainerUpdate { get; init; }

    /// <summary>
    /// For an output that changes a <see cref="DumpContainer"/>: the same update without its content,
    /// which only gives the container the style it has after the update. This is what is left of an
    /// update when its content has to be left out, because an update is also what brings the style of
    /// its container up to date.
    /// </summary>
    public ScriptOutput WithoutContainerContent()
    {
        if (ContainerUpdate == null)
        {
            throw new InvalidOperationException("This output does not change a container.");
        }

        return this with
        {
            Body = null,
            ContainerUpdate = ContainerUpdate with { Mode = DumpContainerUpdateMode.Style }
        };
    }
}

/// <summary>
/// Describes which <see cref="DumpContainer"/> an output changes, and how.
/// </summary>
/// <param name="ContainerId">The ID of the container, as written to the output when it was dumped.</param>
/// <param name="Version">
/// The version of the container after this update. An update with a version that is not higher than
/// the one already shown is out of date.
/// </param>
/// <param name="Mode">How the update changes what the container shows.</param>
/// <param name="Style">The CSS declarations of the container after this update.</param>
public record ScriptOutputContainerUpdate(
    string ContainerId,
    long Version,
    DumpContainerUpdateMode Mode,
    string? Style = null)
{
    /// <summary>
    /// Whether an <paramref name="earlier"/> update no longer needs to be applied once this one is.
    /// A replacement makes every earlier update of its container pointless, and since every update
    /// carries the container's style, so does any update for an earlier change of style.
    /// </summary>
    public bool Supersedes(ScriptOutputContainerUpdate earlier)
    {
        return ContainerId == earlier.ContainerId
               && Version > earlier.Version
               && (Mode == DumpContainerUpdateMode.Replace || earlier.Mode == DumpContainerUpdateMode.Style);
    }
}
