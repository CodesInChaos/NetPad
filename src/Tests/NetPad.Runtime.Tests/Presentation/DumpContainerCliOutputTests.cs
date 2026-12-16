using System.Text.Json;
using NetPad.ExecutionModel.External.Interface;
using NetPad.Presentation;
using Spectre.Console;

namespace NetPad.Runtime.Tests.Presentation;

/// <summary>
/// How a <see cref="DumpContainer"/> is written by the outputs of the CLI that cannot change what they
/// have already written.
/// </summary>
[Collection(DumpSinkCollection.Name)]
public class DumpContainerCliOutputTests : IDisposable
{
    private readonly IAnsiConsole _originalConsole = AnsiConsole.Console;
    private readonly StringWriter _consoleOutput = new();

    public DumpContainerCliOutputTests()
    {
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(_consoleOutput)
        });

        ExternalProcessDumpSink.Instance.UseConsoleOutput(plainText: true, minimal: true);
    }

    public void Dispose() => AnsiConsole.Console = _originalConsole;

    [Fact]
    public void TheConsoleWritesTheTitleOfAContainerOnceAboveItsItems()
    {
        var container = new DumpContainer("first item");
        container.AppendContent("second item");

        ExternalProcessDumpSink.Instance.ResultWrite(container, new DumpOptions(Title: "Progress"));

        var written = _consoleOutput.ToString();
        Assert.Equal(1, CountOf("Progress", written));
        Assert.True(written.IndexOf("Progress", StringComparison.Ordinal) < written.IndexOf("first item", StringComparison.Ordinal));
        Assert.True(written.IndexOf("first item", StringComparison.Ordinal) < written.IndexOf("second item", StringComparison.Ordinal));
    }

    [Fact]
    public void TheConsoleWritesTheTitleOfAnEmptyContainer()
    {
        ExternalProcessDumpSink.Instance.ResultWrite(new DumpContainer(), new DumpOptions(Title: "Progress"));

        Assert.Equal(1, CountOf("Progress", _consoleOutput.ToString()));
    }

    [Fact]
    public async Task OnlyAnOutputWriterThatWritesTitlesGetsTheTitleOfAnEmptyContainer()
    {
        Assert.True(JsonWriter(dumpRawJson: true, []).WritesTitles);
        Assert.False(JsonWriter(dumpRawJson: false, []).WritesTitles);

        // A message envelope has no title, so what is written for the title alone would be an empty output.
        var lines = new List<string>();
        await JsonWriter(dumpRawJson: false, lines).WriteResultAsync("value", new DumpOptions(Title: "Title"));
        Assert.DoesNotContain("Title", Assert.Single(lines));
    }

    [Fact]
    public void TheConsoleWritesNothingForAnEmptyContainerWithoutATitle()
    {
        ExternalProcessDumpSink.Instance.ResultWrite(new DumpContainer());

        Assert.Equal(string.Empty, _consoleOutput.ToString());
    }

    [Fact]
    public void TheConsoleWritesAContainerInsideAnotherObjectAsItsContent()
    {
        var status = new DumpContainer("Pending");
        status.AppendContent("Running");

        ExternalProcessDumpSink.Instance.ResultWrite(new { Name = "Import", Status = status });

        var written = _consoleOutput.ToString();
        Assert.Contains("Pending", written);
        Assert.Contains("Running", written);
        Assert.DoesNotContain(nameof(DumpContainer.Content), written);
        Assert.DoesNotContain(nameof(DumpContainer.Style), written);
    }

    [Fact]
    public void TheConsoleCutsOffAContainerThatContainsItselfInsideAnotherObject()
    {
        var container = new DumpContainer();
        container.Content = new { Self = container };

        // Returns, instead of writing the container's content without end
        ExternalProcessDumpSink.Instance.ResultWrite(new { Container = container });
    }

    [Fact]
    public async Task JsonWritesAContainerInsideAnotherObjectAsItsContent()
    {
        var one = new DumpContainer("Pending");
        var many = new DumpContainer("Pending");
        many.AppendContent(new { Step = 2 });

        var value = await WriteJsonAsync(new { None = new DumpContainer(), One = one, Many = many });

        Assert.Equal(JsonValueKind.Null, value.GetProperty("none").ValueKind);
        Assert.Equal("Pending", value.GetProperty("one").GetString());
        Assert.Equal("Pending", value.GetProperty("many")[0].GetString());
        Assert.Equal(2, value.GetProperty("many")[1].GetProperty("step").GetInt32());
    }

    [Fact]
    public async Task JsonCutsOffAContainerThatContainsItselfInsideAnotherObject()
    {
        var container = new DumpContainer();
        container.Content = container;

        var value = await WriteJsonAsync(new { Container = container });

        Assert.Equal(JsonValueKind.Null, value.GetProperty("container").ValueKind);
    }

    [Fact]
    public async Task AContainerWrittenInsideAnotherObjectSendsNoUpdates()
    {
        var sink = new DumpContainerTests.RecordingSink();
        DumpExtension.UseSink(sink);

        try
        {
            var container = new DumpContainer("Pending");
            await WriteJsonAsync(new { Status = container });
            ExternalProcessDumpSink.Instance.ResultWrite(new { Status = container });

            container.Content = "Done";

            Assert.Empty(sink.Updates);
        }
        finally
        {
            DumpExtension.UseSink(new NullDumpSink());
        }
    }

    private static async Task<JsonElement> WriteJsonAsync(object output)
    {
        var lines = new List<string>();

        await JsonWriter(dumpRawJson: true, lines).WriteResultAsync(output);

        return JsonDocument.Parse(Assert.Single(lines)).RootElement.GetProperty("value");
    }

    private static ExternalProcessOutputJsonWriter JsonWriter(bool dumpRawJson, List<string> lines)
    {
        return new ExternalProcessOutputJsonWriter(
            line =>
            {
                lines.Add(line);
                return Task.CompletedTask;
            },
            dumpRawJson,
            includeSql: false);
    }

    private static int CountOf(string value, string text)
    {
        return text.Split(value).Length - 1;
    }
}
