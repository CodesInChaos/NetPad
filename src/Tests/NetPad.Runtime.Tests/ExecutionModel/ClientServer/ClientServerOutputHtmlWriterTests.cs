using JsonSerializer = NetPad.Common.JsonSerializer;
using NetPad.ExecutionModel.ClientServer;
using NetPad.Presentation;
using NetPad.Presentation.Html;
using NetPad.Runtime.Tests.Html;

namespace NetPad.Runtime.Tests.ExecutionModel.ClientServer;

public class ClientServerOutputHtmlWriterTests
{
    private static readonly TimeSpan _shortInterval = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan _intervalThatNeverPasses = TimeSpan.FromHours(1);

    private readonly List<ScriptOutput> _written = [];

    [Fact]
    public async Task ADumpThatIsReadWithinTheInterval_IsWrittenWhole()
    {
        var writer = CreateWriter(_intervalThatNeverPasses);

        await writer.WriteResultAsync(new[] { 1, 2, 3 });

        var output = Assert.Single(_written);
        Assert.Null(output.Part);
        Assert.Equal(1u, output.Order);
        Assert.Equal(HtmlPresenter.Serialize(new[] { 1, 2, 3 }), output.Body);
    }

    [Fact]
    public async Task ACollectionThatIsSlowToRead_IsWrittenInPartsOfOneDump()
    {
        var writer = CreateWriter(_shortInterval);

        await writer.WriteResultAsync(SlowSequences.Numbers(3, WaitForOutput));

        Assert.All(_written, output =>
        {
            Assert.Equal(ScriptOutputKind.Result, output.Kind);
            Assert.Equal(ScriptOutputFormat.Html, output.Format);
            Assert.Equal(1u, output.Order);
            Assert.Equal(_written[0].Part!.Id, output.Part!.Id);
        });

        // The interval can pass once more after the last number is read, which adds a part.
        Assert.True(_written.Count >= 3, $"Expected at least 3 parts, got {_written.Count}.");
        Assert.Equal(Enumerable.Range(0, _written.Count), _written.Select(o => o.Part!.Index));
        Assert.True(_written[^1].Part!.IsLast);
    }

    [Fact]
    public async Task EachDumpWrittenInParts_HasItsOwnId()
    {
        var writer = CreateWriter(_shortInterval);

        await writer.WriteResultAsync(SlowSequences.Numbers(2, WaitForOutput));
        await writer.WriteResultAsync(SlowSequences.Numbers(2, WaitForOutput));

        var dumps = _written.GroupBy(o => o.Part!.Id).ToArray();

        Assert.Equal(2, dumps.Length);
        Assert.Equal(new uint[] { 1 }, dumps[0].Select(o => o.Order).Distinct());
        Assert.Equal(new uint[] { 2 }, dumps[1].Select(o => o.Order).Distinct());
    }

    [Fact]
    public async Task OutputWrittenWhileACollectionIsRead_IsOrderedAfterTheCollection()
    {
        var writer = CreateWriter(_intervalThatNeverPasses);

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
        var writer = CreateWriter(_shortInterval);

        await writer.WriteResultAsync(SlowSequences.FailingNumbers(WaitForOutput));

        Assert.Equal(3, _written.Count);
        Assert.Equal(new uint[] { 1, 1, 2 }, _written.Select(o => o.Order));
        Assert.True(_written[1].Part!.IsLast);
        Assert.Null(_written[2].Part);
        Assert.Contains("ran&nbsp;out&nbsp;of&nbsp;numbers", _written[2].Body);
    }

    [Fact]
    public async Task WithIncrementalOutputOff_ACollectionThatIsSlowToRead_IsWrittenWhole()
    {
        var writer = CreateWriter(_shortInterval, incrementalOutput: false);

        IEnumerable<int> SleepyNumbers()
        {
            yield return 1;
            Thread.Sleep(100);
            yield return 2;
        }

        await writer.WriteResultAsync(SleepyNumbers());

        var output = Assert.Single(_written);
        Assert.Null(output.Part);
        Assert.Contains("2&nbsp;items", output.Body);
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

    private ClientServerOutputHtmlWriter CreateWriter(TimeSpan partInterval, bool incrementalOutput = true)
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
            incrementalOutput,
            partInterval);
    }
}
