using System.Text.RegularExpressions;
using NetPad.ExecutionModel.ScriptServices;
using NetPad.Presentation;
using NetPad.Presentation.Html;

namespace NetPad.ExecutionModel.ClientServer;

/// <summary>
/// Converts output emitted by the script (ex. using Dump() or Console.Write)
/// to <see cref="ScriptOutput"/> and writes it to the main output.
/// </summary>
public class ClientServerOutputHtmlWriter(Func<string, Task> writeToMainOut) : IClientServerProcessOutputWriter
{
    private static readonly Lazy<Regex> _ansiColorsRegex = new(() => new Regex(@"\x1B\[[^@-~]*[@-~]"));
    private uint _resultOutputCounter;
    private uint _sqlOutputCounter;

    public async Task WriteResultAsync(object? output, DumpOptions? options = null)
    {
        long? elapsedMs = ElapsedMsIfRunning();

        options ??= new DumpOptions();

        uint order = options.Order ?? Interlocked.Increment(ref _resultOutputCounter);

        // Added because ASP.NET Core output includes ANSI color formatting on Windows OS
        if (output is string str && str.StartsWith("\u001B[", StringComparison.Ordinal))
        {
            output = _ansiColorsRegex.Value.Replace(str, string.Empty);
        }

        var html = HtmlPresenter.Serialize(output, options: options);

        var scriptOutput = new ScriptOutput(ScriptOutputKind.Result, order, html, ScriptOutputFormat.Html, elapsedMs);
        var serializedOutput = Common.JsonSerializer.Serialize(scriptOutput);
        await writeToMainOut(serializedOutput);
    }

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
