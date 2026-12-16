using NetPad.Presentation;

namespace NetPad.ExecutionModel.External.Interface;

internal interface IExternalProcessOutputWriter
{
    /// <summary>
    /// Whether the title of an output is part of what is written for it.
    /// </summary>
    bool WritesTitles { get; }

    Task WriteResultAsync(object? output, DumpOptions? options = null);
    Task WriteSqlAsync(object? output, DumpOptions? options = null);
}
