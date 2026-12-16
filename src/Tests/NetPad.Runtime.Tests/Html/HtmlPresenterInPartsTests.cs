using NetPad.Presentation;
using NetPad.Presentation.Html;

namespace NetPad.Runtime.Tests.Html;

public class HtmlPresenterInPartsTests
{
    private static readonly TimeSpan _shortInterval = TimeSpan.FromMilliseconds(1);
    private static readonly TimeSpan _intervalThatNeverPasses = TimeSpan.FromHours(1);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public void OutputThatIsNotACollection_IsHandedOverWhole()
    {
        var output = new { Name = "John", Age = 30 };

        var result = Serialize(output, _shortInterval);

        Assert.Equal((HtmlPresenter.Serialize(output), null), Assert.Single(result.Parts));
        Assert.Null(result.FailureHtml);
    }

    [Fact]
    public void ACollectionReadWithinTheInterval_IsHandedOverWhole()
    {
        var options = new DumpOptions(Title: "Numbers");

        var result = Serialize(Enumerable.Range(1, 3), _intervalThatNeverPasses, options);

        Assert.Equal((HtmlPresenter.Serialize(Enumerable.Range(1, 3), options), null), Assert.Single(result.Parts));
    }

    [Fact]
    public void AnIntervalLongerThanATimerCanWaitFor_NeverPasses()
    {
        var result = Serialize(Enumerable.Range(1, 3), TimeSpan.MaxValue);

        Assert.Equal((HtmlPresenter.Serialize(Enumerable.Range(1, 3)), null), Assert.Single(result.Parts));
        Assert.Null(result.FailureHtml);
    }

    // Once the last item of a slow sequence is read, the interval can pass again before the output ends.
    // The rows read last then arrive in a part of their own, followed by a last part without rows. So
    // these tests do not rely on how many parts there are after the first two.

    [Fact]
    public void ACollectionThatTakesLongerThanTheInterval_IsHandedOverInPartsWithOneId()
    {
        var parts = Serialize(wait => SlowSequences.Numbers(3, wait), _shortInterval).Parts.Select(p => p.Part!).ToArray();

        Assert.True(parts.Length >= 3, $"Expected at least 3 parts, got {parts.Length}.");
        Assert.Equal(Enumerable.Range(0, parts.Length), parts.Select(p => p.Index));
        Assert.All(parts.SkipLast(1), part => Assert.False(part.IsLast));
        Assert.True(parts[^1].IsLast);
        Assert.Equal(new[] { "1&nbsp;items", "2&nbsp;items" }, parts.Take(2).Select(p => p.ItemCountHtml));
        Assert.Equal("3&nbsp;items", parts[^1].ItemCountHtml);
        Assert.Single(parts.Select(p => p.Id).Distinct());
    }

    [Fact]
    public void TheFirstPartIsTheWholeOutputWithTheRowsReadSoFar_AndItsTableCarriesTheId()
    {
        var first = Serialize(
            wait => SlowSequences.Numbers(3, wait), _shortInterval, new DumpOptions(Title: "Numbers")).Parts[0];

        Assert.StartsWith("<div class=\"group titled\">", first.Html);
        Assert.Contains("Numbers", first.Html);
        Assert.Contains("1&nbsp;items", first.Html);
        Assert.Contains($"<table data-dump-id=\"{first.Part!.Id}\">", first.Html);
        Assert.Equal(1, CountOf("<tr><td", first.Html));
    }

    [Fact]
    public void EachPartAfterTheFirstIsTheRowsReadSinceThePartBefore()
    {
        var laterParts = Serialize(wait => SlowSequences.Numbers(3, wait), _shortInterval).Parts
            .Skip(1).Select(p => p.Html).ToArray();

        Assert.Equal(1, CountOf("<tr>", laterParts[0]));
        Assert.Contains(">2<", laterParts[0]);

        var rest = string.Concat(laterParts.Skip(1));
        Assert.Equal(1, CountOf("<tr>", rest));
        Assert.Contains(">3<", rest);

        Assert.All(laterParts.Where(html => html.Length > 0), html =>
        {
            Assert.StartsWith("<tr>", html);
            Assert.EndsWith("</tr>", html);
        });
    }

    [Fact]
    public void ThePartsAddUpToTheOutputHandedOverWhole()
    {
        var parts = Serialize(wait => SlowSequences.Numbers(3, wait), _shortInterval).Parts;

        var laterRows = string.Concat(parts.Skip(1).Select(p => p.Html));
        var puttogether = parts[0].Html
            .Replace("</tbody>", laterRows + "</tbody>")
            .Replace(parts[0].Part!.ItemCountHtml!, parts[^1].Part!.ItemCountHtml)
            .Replace($" data-dump-id=\"{parts[0].Part!.Id}\"", string.Empty);

        Assert.Equal(HtmlPresenter.Serialize(SlowSequences.Numbers(3, () => { })), puttogether);
    }

    [Fact]
    public void TheCollectionIsReadOnTheCallingThread_AndOnlyItsLastPartIsHandedOverThere()
    {
        var readOn = new List<int>();
        var handedOverOn = new List<int>();

        Serialize(
            wait => SlowSequences.Numbers(3, () =>
            {
                readOn.Add(Environment.CurrentManagedThreadId);
                wait();
            }),
            _shortInterval,
            onPart: () => handedOverOn.Add(Environment.CurrentManagedThreadId));

        int callingThread = Environment.CurrentManagedThreadId;

        Assert.All(readOn, thread => Assert.Equal(callingThread, thread));
        Assert.All(handedOverOn.SkipLast(1), thread => Assert.NotEqual(callingThread, thread));
        Assert.Equal(callingThread, handedOverOn[^1]);
    }

    [Fact]
    public void ACollectionThatFailsBeforeItsFirstPart_IsHandedOverAsTheFailure()
    {
        var result = Serialize(SlowSequences.FailingNumbers(() => { }), _intervalThatNeverPasses);

        var whole = Assert.Single(result.Parts);
        Assert.Null(whole.Part);
        Assert.StartsWith("<div class=\"group error", whole.Html);
        Assert.Contains(Escaped("Could not serialize object to HTML."), whole.Html);
        Assert.Contains(Escaped("ran out of numbers"), whole.Html);
        Assert.Null(result.FailureHtml);
    }

    [Fact]
    public void ACollectionThatFailsAfterItsFirstPart_KeepsItsRowsAndReturnsTheFailure()
    {
        var result = Serialize(SlowSequences.FailingNumbers, _shortInterval, new DumpOptions(Title: "Numbers"));

        // The rows read before the failure stay, and the dump ends.
        Assert.Equal(2, result.Parts.Count);
        Assert.False(result.Parts[0].Part!.IsLast);
        Assert.Equal(
            (string.Empty, result.Parts[0].Part! with { Index = 1, IsLast = true }),
            result.Parts[1]);

        // The failure is an output of its own.
        Assert.StartsWith("<div class=\"group error", result.FailureHtml);
        Assert.Contains(Escaped("ran out of numbers"), result.FailureHtml);
        Assert.DoesNotContain("titled", result.FailureHtml);
    }

    [Fact]
    public void RowsReadWithoutWaitingForAPart_AreAllHandedOverByTheLastPart()
    {
        var parts = Serialize(wait => SlowSequences.Numbers(4, wait, waitUntil: 2), _shortInterval).Parts;

        Assert.Equal("1&nbsp;items", parts[0].Part!.ItemCountHtml);
        Assert.Equal(3, CountOf("<tr>", string.Concat(parts.Skip(1).Select(p => p.Html))));
        Assert.Equal("4&nbsp;items", parts[^1].Part!.ItemCountHtml);
        Assert.True(parts[^1].Part!.IsLast);
    }

    [Fact]
    public void RowsReadBeforeAnItemThatIsSlowToSerialize_AreHandedOverWhileItIsSerialized()
    {
        // The second item only gives its value once a part was handed over, which has to be the first row.
        var parts = Serialize(
            wait => new[] { new SlowToSerialize(() => { }), new SlowToSerialize(wait) }, _shortInterval).Parts;

        Assert.Equal("1&nbsp;items", parts[0].Part!.ItemCountHtml);
        Assert.Equal("2&nbsp;items", parts[^1].Part!.ItemCountHtml);
    }

    private sealed class SlowToSerialize(Action beforeValueIsRead)
    {
        public int Value
        {
            get
            {
                beforeValueIsRead();
                return 1;
            }
        }
    }

    private static Result Serialize(object? output, TimeSpan interval, DumpOptions? options = null)
    {
        return Serialize(_ => output, interval, options);
    }

    /// <summary>
    /// Serializes the output in parts. The output is given a delegate that blocks until the next part is
    /// handed over, which lets a collection hold back an item until the items before it were handed over.
    /// </summary>
    private static Result Serialize(
        Func<Action, object?> getOutput,
        TimeSpan interval,
        DumpOptions? options = null,
        Action? onPart = null)
    {
        var parts = new List<(string Html, ScriptOutputPart? Part)>();
        using var partHandedOver = new SemaphoreSlim(0);

        var output = getOutput(() => Assert.True(partHandedOver.Wait(_timeout), "No part was handed over."));

        var failureHtml = HtmlPresenter.SerializeInParts(output, options, interval, (html, part) =>
        {
            lock (parts)
            {
                parts.Add((html, part));
            }

            onPart?.Invoke();
            partHandedOver.Release();
        });

        return new Result(parts, failureHtml);
    }

    private static string Escaped(string text) => text.Replace(" ", "&nbsp;");

    private static int CountOf(string value, string text)
    {
        return text.Split(value).Length - 1;
    }

    private record Result(List<(string Html, ScriptOutputPart? Part)> Parts, string? FailureHtml);
}
