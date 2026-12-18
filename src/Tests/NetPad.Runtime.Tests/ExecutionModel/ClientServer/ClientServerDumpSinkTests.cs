using System.Text.Json;
using NetPad.ExecutionModel.ClientServer;
using NetPad.Presentation;
using NetPad.Runtime.Tests.Presentation;

namespace NetPad.Runtime.Tests.ExecutionModel.ClientServer;

[Collection(DumpSinkCollection.Name)]
public class ClientServerDumpSinkTests
{
    [Fact]
    public void ATitledDumpOfTextEndsWithALineBreakWhateverTypeItIsDumpedAs()
    {
        object text = "some text";

        var html = WriteAndGetHtml(() => ClientServerDumpSink.Instance.ResultWrite(text, new DumpOptions(Title: "Title")));

        Assert.EndsWith("some&nbsp;text</span><br/></div>", html);
    }

    [Fact]
    public void ATitledDumpOfAnObjectHasNoLineBreak()
    {
        var html = WriteAndGetHtml(() => ClientServerDumpSink.Instance.ResultWrite(new { Name = "a" }, new DumpOptions(Title: "Title")));

        Assert.DoesNotContain("<br/>", html);
    }

    /// <summary>
    /// The HTML of the one output that <paramref name="write"/> makes the sink write.
    /// </summary>
    internal static string WriteAndGetHtml(Action write)
    {
        var written = new List<string>();
        var originalOut = Console.Out;
        var originalIn = Console.In;

        ClientServerDumpSink.Instance.RedirectStdIO(
            str =>
            {
                lock (written) written.Add(str);
                return Task.CompletedTask;
            },
            () => null,
            incrementalOutput: false);

        try
        {
            write();

            Assert.True(SpinWait.SpinUntil(() => { lock (written) return written.Count > 0; }, TimeSpan.FromSeconds(5)));

            lock (written)
            {
                return BodyOf(Assert.Single(written));
            }
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetIn(originalIn);
        }
    }

    /// <summary>
    /// The HTML in a message the sink writes to the console.
    /// </summary>
    internal static string BodyOf(string output)
    {
        return JsonDocument.Parse(output).RootElement.GetProperty("body").GetString()!;
    }
}
