using System.Text.RegularExpressions;
using NetPad.ExecutionModel.ScriptServices;
using NetPad.Presentation;
using NetPad.Presentation.Html;

namespace NetPad.ExecutionModel.ClientServer;

/// <summary>
/// Converts output emitted by the script (ex. using Dump() or Console.Write)
/// to <see cref="ScriptOutput"/> and writes it to the main output.
/// </summary>
public class ClientServerOutputHtmlWriter(Func<string, Task> writeToMainOut, bool incrementalOutput = true)
    : IClientServerProcessOutputWriter
{
    /// <summary>
    /// A dump of a collection that takes longer than this to read is emitted in parts, one each time
    /// this interval passes.
    /// </summary>
    private static readonly TimeSpan _partInterval = TimeSpan.FromMilliseconds(100);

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

        if (!incrementalOutput)
        {
            Write(new ScriptOutput(
                ScriptOutputKind.Result,
                order,
                HtmlPresenter.Serialize(output, options: options),
                ScriptOutputFormat.Html,
                elapsedMs));
            return;
        }

        string? partId = null;
        bool orderIsTaken = false;

        HtmlPresenter.SerializeInParts(output, options, _partInterval, part =>
        {
            if (part.Index == 0)
            {
                if (orderIsTaken)
                {
                    // This is the failure that follows a dump whose collection could not be read to its
                    // end. It is an output of its own.
                    order = NextResultOrder(options);
                }

                orderIsTaken = true;
                partId = part.IsLast ? null : Guid.NewGuid().ToString("N");
            }

            Write(new ScriptOutput(
                ScriptOutputKind.Result,
                order,
                part.Html,
                ScriptOutputFormat.Html,
                elapsedMs,
                partId == null ? null : new ScriptOutputPart(partId, part.Index, part.IsLast, part.ItemCountHtml)));
        });
    }

    private uint NextResultOrder(DumpOptions options) =>
        options.Order ?? Interlocked.Increment(ref _resultOutputCounter);

    private void Write(ScriptOutput scriptOutput)
    {
        writeToMainOut(Common.JsonSerializer.Serialize(scriptOutput)).GetAwaiter().GetResult();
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

    private static long? ElapsedMsIfRunning() =>
        Util.Stopwatch.IsRunning ? Util.Stopwatch.ElapsedMilliseconds : null;
}
