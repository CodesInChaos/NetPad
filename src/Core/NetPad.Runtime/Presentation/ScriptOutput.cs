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
/// <param name="Part">
/// Set when this output is one part of a dump that is emitted in parts. Null for output emitted whole.
/// </param>
[method: JsonConstructor]
public record ScriptOutput(
    ScriptOutputKind Kind,
    uint Order,
    string? Body,
    ScriptOutputFormat Format = ScriptOutputFormat.Text,
    long? ElapsedMs = null,
    ScriptOutputPart? Part = null)
{
    public ScriptOutput(ScriptOutputKind kind, string? body, ScriptOutputFormat format = ScriptOutputFormat.Text)
        : this(kind, 0, body, format)
    {
    }
}

/// <summary>
/// Describes an output that is one part of a dump. A dump of a collection that takes a while to read is
/// emitted in parts, so that the rows read so far can be shown while the rest are still being read.
/// </summary>
/// <param name="Id">
/// Identifies the dump this part belongs to. The dump's table carries it in a <c>data-dump-id</c> attribute
/// in the body of the first part.
/// </param>
/// <param name="Index">
/// The position of this part within its dump, starting at 0. The body of the first part is the whole
/// dump, holding the rows read so far. The body of each part after it is the table rows read since the
/// part before.
/// </param>
/// <param name="IsLast">Whether this is the last part of its dump.</param>
/// <param name="ItemCountHtml">
/// The HTML of the item count the dump's table should show once this part is added to it.
/// </param>
public record ScriptOutputPart(string Id, int Index, bool IsLast, string? ItemCountHtml);
