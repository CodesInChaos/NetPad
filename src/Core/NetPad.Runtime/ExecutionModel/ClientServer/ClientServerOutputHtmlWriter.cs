using System.Text.RegularExpressions;
using NetPad.ExecutionModel.ScriptServices;
using NetPad.Presentation;
using NetPad.Presentation.Html;

namespace NetPad.ExecutionModel.ClientServer;

/// <summary>
/// Converts output emitted by the script (ex. using Dump() or Console.Write)
/// to <see cref="ScriptOutput"/> and writes it to the main output.
/// </summary>
/// <param name="writeToMainOut">Receives each output, serialized.</param>
/// <param name="incrementalOutput">
/// Whether a dump of a collection that takes a while to read is emitted in parts.
/// </param>
/// <param name="partInterval">
/// A dump of a collection that takes longer than this to read is emitted in parts, one each time this
/// interval passes. (Default: 100 ms)
/// </param>
public class ClientServerOutputHtmlWriter(
    Func<string, Task> writeToMainOut,
    bool incrementalOutput,
    TimeSpan? partInterval = null)
    : IClientServerProcessOutputWriter
{
    private readonly TimeSpan _partInterval = partInterval ?? TimeSpan.FromMilliseconds(100);

    private static readonly Lazy<Regex> _ansiColorsRegex = new(() => new Regex(@"\x1B\[[^@-~]*[@-~]"));
    private uint _resultOutputCounter;
    private uint _sqlOutputCounter;

    public Task WriteResultAsync(object? output, DumpOptions? options = null)
    {
        try
        {
            WriteResult(output, options ?? new DumpOptions());
            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            return Task.FromException(ex);
        }
    }

    private void WriteResult(object? output, DumpOptions options)
    {
        long? elapsedMs = ElapsedMsIfRunning();

        // The order is taken before the output is serialized, so that anything dumped while a collection
        // is being read is shown after it.
        uint order = NextResultOrder(options);

        // Added because ASP.NET Core output includes ANSI color formatting on Windows OS
        if (output is string str && str.StartsWith("\u001B[", StringComparison.Ordinal))
        {
            output = _ansiColorsRegex.Value.Replace(str, string.Empty);
        }

        // Text is never written in parts, and is most of what a script writes.
        if (!incrementalOutput || output is null or string)
        {
            Write(order, HtmlPresenter.Serialize(output, options: options));
            return;
        }

        var failureHtml = HtmlPresenter.SerializeInParts(
            output, options, _partInterval, (html, part) => Write(order, html, part));

        if (failureHtml != null)
        {
            // Reading the collection failed after its first part was written. The failure is an output of
            // its own.
            Write(NextResultOrder(options), failureHtml);
        }

        void Write(uint outputOrder, string html, ScriptOutputPart? part = null)
        {
            var scriptOutput = new ScriptOutput(
                ScriptOutputKind.Result, outputOrder, html, ScriptOutputFormat.Html, elapsedMs, part);

            writeToMainOut(Common.JsonSerializer.Serialize(scriptOutput)).GetAwaiter().GetResult();
        }
    }

    private uint NextResultOrder(DumpOptions options) =>
        options.Order ?? Interlocked.Increment(ref _resultOutputCounter);

    public async Task WriteSqlAsync(object? output, DumpOptions? options = null)
    {
        options ??= new DumpOptions();

        uint order = options.Order ?? Interlocked.Increment(ref _sqlOutputCounter);

        var html = HtmlPresenter.Serialize(output, options: options);

        var scriptOutput = new ScriptOutput(ScriptOutputKind.Sql, order, html, ScriptOutputFormat.Html);
        var serializedOutput = Common.JsonSerializer.Serialize(scriptOutput);
        await writeToMainOut(serializedOutput);
    }

    public async Task WriteContainerUpdateAsync(DumpContainerUpdate update)
    {
        string? html = update.Mode == DumpContainerUpdateMode.Style
            ? null
            : HtmlPresenter.SerializeContainerContent(update.Items);

        // The update takes no place in the ordered sequence of outputs: it changes output that is already
        // there, and its version says how it relates to other updates of the same container.
        var scriptOutput = new ScriptOutput(ScriptOutputKind.Result, 0, html, ScriptOutputFormat.Html)
        {
            ContainerUpdate = new ScriptOutputContainerUpdate(
                update.Container.Id,
                update.Version,
                update.Mode,
                update.Style)
        };

        var serializedOutput = Common.JsonSerializer.Serialize(scriptOutput);
        await writeToMainOut(serializedOutput);
    }

    private static long? ElapsedMsIfRunning() =>
        Util.Stopwatch.IsRunning ? Util.Stopwatch.ElapsedMilliseconds : null;
}
