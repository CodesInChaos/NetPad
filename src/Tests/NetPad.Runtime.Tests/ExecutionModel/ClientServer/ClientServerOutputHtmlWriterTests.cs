using JsonSerializer = NetPad.Common.JsonSerializer;
using NetPad.ExecutionModel.ClientServer;
using NetPad.Presentation;
using NetPad.Presentation.Html;

namespace NetPad.Runtime.Tests.ExecutionModel.ClientServer;

public class ClientServerOutputHtmlWriterTests
{
    private readonly List<ScriptOutput> _written = [];

    [Fact]
    public async Task ADumpThatIsQuickToRead_IsWrittenWhole()
    {
        var writer = CreateWriter();

        await writer.WriteResultAsync(new[] { 1, 2, 3 });

        var output = Assert.Single(_written);
        Assert.Null(output.Part);
        Assert.Equal(1u, output.Order);
        Assert.Equal(HtmlPresenter.Serialize(new[] { 1, 2, 3 }), output.Body);
    }

    [Fact]
    public async Task ACollectionThatIsSlowToRead_IsWrittenInPartsOfOneDump()
    {
        var writer = CreateWriter();

        await writer.WriteResultAsync(SlowNumbers(3));

        Assert.Equal(3, _written.Count);
        Assert.All(_written, output =>
        {
            Assert.Equal(ScriptOutputKind.Result, output.Kind);
            Assert.Equal(ScriptOutputFormat.Html, output.Format);
            Assert.Equal(1u, output.Order);
            Assert.Equal(_written[0].Part!.Id, output.Part!.Id);
        });

        Assert.Equal(
            new[] { (0, false, "1&nbsp;items"), (1, false, "2&nbsp;items"), (2, true, "3&nbsp;items") },
            _written.Select(o => (o.Part!.Index, o.Part.IsLast, o.Part.ItemCountHtml!)));
    }

    [Fact]
    public async Task EachDumpWrittenInParts_HasItsOwnId()
    {
        var writer = CreateWriter();

        await writer.WriteResultAsync(SlowNumbers(2));
        await writer.WriteResultAsync(SlowNumbers(2));

        Assert.Equal(2, _written.Select(o => o.Part!.Id).Distinct().Count());
        Assert.Equal(new uint[] { 1, 1, 2, 2 }, _written.Select(o => o.Order));
    }

    [Fact]
    public async Task OutputWrittenWhileACollectionIsRead_IsOrderedAfterTheCollection()
    {
        var writer = CreateWriter();

        IEnumerable<int> NumbersThatWrite()
        {
            _ = writer.WriteResultAsync("reading");
            yield return 1;
        }

        await writer.WriteResultAsync(NumbersThatWrite());

        Assert.Equal(new uint[] { 2, 1 }, _written.Select(o => o.Order));
        Assert.Contains("reading", _written[0].Body);
        Assert.Contains("<table>", _written[1].Body);
    }

    [Fact]
    public async Task ACollectionThatFailsAfterItsFirstPart_IsFollowedByTheFailureAsTheNextOutput()
    {
        var writer = CreateWriter();

        IEnumerable<int> FailingNumbers()
        {
            yield return 1;
            WaitForOutput();
            throw new InvalidOperationException("ran out of numbers");
        }

        await writer.WriteResultAsync(FailingNumbers());

        Assert.Equal(3, _written.Count);
        Assert.Equal(new uint[] { 1, 1, 2 }, _written.Select(o => o.Order));
        Assert.True(_written[1].Part!.IsLast);
        Assert.Null(_written[2].Part);
        Assert.Contains("ran&nbsp;out&nbsp;of&nbsp;numbers", _written[2].Body);
    }

    [Fact]
    public async Task WithIncrementalOutputOff_ACollectionThatIsSlowToRead_IsWrittenWhole()
    {
        var writer = CreateWriter(incrementalOutput: false);

        IEnumerable<int> SleepyNumbers()
        {
            yield return 1;
            Thread.Sleep(300);
            yield return 2;
        }

        await writer.WriteResultAsync(SleepyNumbers());

        var output = Assert.Single(_written);
        Assert.Null(output.Part);
        Assert.Contains("2&nbsp;items", output.Body);
    }

    /// <summary>
    /// Yields numbers starting at 1, holding back each number after the first until the numbers before it
    /// were written.
    /// </summary>
    private IEnumerable<int> SlowNumbers(int count)
    {
        for (int number = 1; number <= count; number++)
        {
            if (number > 1)
            {
                WaitForOutput();
            }

            yield return number;
        }
    }

    /// <summary>
    /// Blocks until another output is written.
    /// </summary>
    private void WaitForOutput()
    {
        lock (_written)
        {
            int count = _written.Count;

            while (_written.Count == count)
            {
                Assert.True(Monitor.Wait(_written, TimeSpan.FromSeconds(30)), "No output was written.");
            }
        }
    }

    private ClientServerOutputHtmlWriter CreateWriter(bool incrementalOutput = true)
    {
        return new ClientServerOutputHtmlWriter(
            json =>
            {
                lock (_written)
                {
                    _written.Add(JsonSerializer.Deserialize<ScriptOutput>(json)!);
                    Monitor.PulseAll(_written);
                }

                return Task.CompletedTask;
            },
            incrementalOutput);
    }
}
