using NetPad.IO;
using NetPad.Presentation;
using NetPad.Presentation.Html;

namespace NetPad.ExecutionModel.ClientServer;

/// <summary>
/// Wires up IO for a running script.
/// </summary>
public class ClientServerDumpSink : IDumpSink
{
    private static IClientServerProcessOutputWriter? _output;
    private static bool _isHtmlOutput;
    private static readonly Lazy<ClientServerDumpSink> _instance = new(() => new ClientServerDumpSink());

    private ClientServerDumpSink()
    {
    }

    public static ClientServerDumpSink Instance => _instance.Value;

    /// <summary>
    /// Redirects the script's output and input.
    /// </summary>
    /// <param name="onWrite">Receives each output the script emits.</param>
    /// <param name="onRequestInput">Called when the script asks for user input.</param>
    /// <param name="incrementalOutput">
    /// Whether a dump of a collection that takes a while to read is emitted in parts, as its items are
    /// read, instead of all at once when the collection ends.
    /// </param>
    public void RedirectStdIO(Func<string, Task> onWrite, Func<string?> onRequestInput, bool incrementalOutput = true)
    {
        _isHtmlOutput = true;
        _output = new ClientServerOutputHtmlWriter(async str => await onWrite(str), incrementalOutput);

        Console.SetOut(new ActionTextWriter((value, appendNewLine) =>
            ResultWrite(value, new DumpOptions(AppendNewLineToAllTextOutput: appendNewLine))));
        Console.SetIn(new ActionTextReader(onRequestInput));
    }

    public void ResultWrite<T>(T? o, DumpOptions? options = null)
    {
        if (_isHtmlOutput && options?.AppendNewLineToAllTextOutput == null)
        {
            options ??= new DumpOptions();

            // When using Dump() its implied that a new line is added to the end of it when rendered
            // When rendering objects or collections (ie. objects that are NOT rendered as strings)
            // they are rendered in an HTML block element that automatically pushes elements after it
            // to a new line. However when rendering strings (or objects that are rendered as strings)
            // HTML renders them in-line. So here we detect that, and manually add a new line
            bool shouldAddNewLineAfter =
                options.Title == null || HtmlPresenter.IsDotNetTypeWithStringRepresentation(typeof(T));

            if (shouldAddNewLineAfter)
            {
                options = options with { AppendNewLineToAllTextOutput = true };
            }
        }

        _ = _output?.WriteResultAsync(o, options);
    }

    public void SqlWrite<T>(T? o, DumpOptions? options = null)
    {
        _ = _output?.WriteSqlAsync(o, options);
    }

    public bool UpdatesContainersInPlace => true;

    public void ContainerWrite(DumpContainerUpdate update)
    {
        _ = _output?.WriteContainerUpdateAsync(update);
    }
}
