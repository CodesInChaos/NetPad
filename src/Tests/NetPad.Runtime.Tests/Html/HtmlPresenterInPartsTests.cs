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

        var part = Assert.Single(Parts(output, _shortInterval));

        Assert.Equal(new HtmlPart(HtmlPresenter.Serialize(output), 0, true, null), part);
    }

    [Fact]
    public void ACollectionReadWithinTheInterval_IsHandedOverWhole()
    {
        var options = new DumpOptions(Title: "Numbers");

        var part = Assert.Single(Parts(Numbers(3), _intervalThatNeverPasses, options));

        Assert.Equal(new HtmlPart(HtmlPresenter.Serialize(Numbers(3), options), 0, true, null), part);
    }

    [Fact]
    public void ACollectionThatTakesLongerThanTheInterval_IsHandedOverInParts()
    {
        var parts = Parts(waitForPart => SlowNumbers(3, waitForPart), _shortInterval);

        Assert.Equal(new[] { 0, 1, 2 }, parts.Select(p => p.Index));
        Assert.Equal(new[] { false, false, true }, parts.Select(p => p.IsLast));
        Assert.Equal(new[] { "1&nbsp;items", "2&nbsp;items", "3&nbsp;items" }, parts.Select(p => p.ItemCountHtml));
    }

    [Fact]
    public void TheFirstPartIsTheWholeOutputWithTheRowsReadSoFar()
    {
        var parts = Parts(waitForPart => SlowNumbers(3, waitForPart), _shortInterval, new DumpOptions(Title: "Numbers"));

        var first = parts[0].Html;

        Assert.StartsWith("<div class=\"group titled\">", first);
        Assert.Contains("Numbers", first);
        Assert.Contains("1&nbsp;items", first);
        Assert.Equal(1, CountOf("<tr><td", first));
    }

    [Fact]
    public void EachPartAfterTheFirstIsTheRowsReadSinceThePartBefore()
    {
        var parts = Parts(waitForPart => SlowNumbers(3, waitForPart), _shortInterval);

        Assert.All(parts.Skip(1), part =>
        {
            Assert.StartsWith("<tr>", part.Html);
            Assert.EndsWith("</tr>", part.Html);
            Assert.Equal(1, CountOf("<tr>", part.Html));
        });

        Assert.Contains(">2<", parts[1].Html);
        Assert.Contains(">3<", parts[2].Html);
    }

    [Fact]
    public void ThePartsAddUpToTheOutputHandedOverWhole()
    {
        var parts = Parts(waitForPart => SlowNumbers(3, waitForPart), _shortInterval);

        var laterRows = string.Concat(parts.Skip(1).Select(p => p.Html));
        var puttogether = parts[0].Html
            .Replace("</tbody>", laterRows + "</tbody>")
            .Replace(parts[0].ItemCountHtml!, parts[^1].ItemCountHtml);

        Assert.Equal(HtmlPresenter.Serialize(SlowNumbers(3, () => { })), puttogether);
    }

    [Fact]
    public void TheCollectionIsReadOnTheCallingThread_AndOnlyItsLastPartIsHandedOverThere()
    {
        var readOn = new List<int>();
        var handedOverOn = new List<int>();

        Parts(
            waitForPart => SlowNumbers(3, () =>
            {
                readOn.Add(Environment.CurrentManagedThreadId);
                waitForPart();
            }),
            _shortInterval,
            onPart: _ => handedOverOn.Add(Environment.CurrentManagedThreadId));

        int callingThread = Environment.CurrentManagedThreadId;

        Assert.All(readOn, thread => Assert.Equal(callingThread, thread));
        Assert.All(handedOverOn.SkipLast(1), thread => Assert.NotEqual(callingThread, thread));
        Assert.Equal(callingThread, handedOverOn[^1]);
    }

    [Fact]
    public void ACollectionThatFailsBeforeItsFirstPart_IsHandedOverAsTheFailure()
    {
        var part = Assert.Single(Parts(FailingNumbers(() => { }), _intervalThatNeverPasses));

        Assert.Equal((0, true, (string?)null), (part.Index, part.IsLast, part.ItemCountHtml));
        Assert.StartsWith("<div class=\"group error", part.Html);
        Assert.Contains(Escaped("Could not serialize object to HTML."), part.Html);
        Assert.Contains(Escaped("ran out of numbers"), part.Html);
    }

    [Fact]
    public void ACollectionThatFailsAfterItsFirstPart_KeepsItsRowsAndIsFollowedByTheFailure()
    {
        var parts = Parts(FailingNumbers, _shortInterval, new DumpOptions(Title: "Numbers"));

        Assert.Equal(3, parts.Count);

        // The rows read before the failure stay, and the dump ends.
        Assert.Equal((0, false, "1&nbsp;items"), (parts[0].Index, parts[0].IsLast, parts[0].ItemCountHtml));
        Assert.Equal(new HtmlPart(string.Empty, 1, true, "1&nbsp;items"), parts[1]);

        // The failure is an output of its own.
        Assert.Equal((0, true, (string?)null), (parts[2].Index, parts[2].IsLast, parts[2].ItemCountHtml));
        Assert.StartsWith("<div class=\"group error", parts[2].Html);
        Assert.Contains(Escaped("ran out of numbers"), parts[2].Html);
        Assert.DoesNotContain("titled", parts[2].Html);
    }

    [Fact]
    public void RowsReadAfterTheLastIntervalPassed_AreInTheLastPart()
    {
        var parts = Parts(waitForPart => SlowNumbers(4, waitForPart, waitUntil: 2), _shortInterval);

        Assert.Equal(new[] { "1&nbsp;items", "4&nbsp;items" }, parts.Select(p => p.ItemCountHtml));
        Assert.Equal(3, CountOf("<tr>", parts[1].Html));
    }

    private static IEnumerable<int> Numbers(int count) => Enumerable.Range(1, count).Select(n => n);

    /// <summary>
    /// Yields numbers starting at 1, waiting before each number after the first, up to
    /// <paramref name="waitUntil"/>.
    /// </summary>
    private static IEnumerable<int> SlowNumbers(int count, Action wait, int waitUntil = int.MaxValue)
    {
        for (int number = 1; number <= count; number++)
        {
            if (number > 1 && number <= waitUntil)
            {
                wait();
            }

            yield return number;
        }
    }

    private static IEnumerable<int> FailingNumbers(Action wait)
    {
        yield return 1;
        wait();
        throw new InvalidOperationException("ran out of numbers");
    }

    private static List<HtmlPart> Parts(object? output, TimeSpan interval, DumpOptions? options = null)
    {
        return Parts(_ => output, interval, options);
    }

    /// <summary>
    /// Serializes the output in parts and returns the parts. The output is given a delegate that blocks
    /// until the next part is handed over, which lets a collection hold back an item until the items
    /// before it were handed over.
    /// </summary>
    private static List<HtmlPart> Parts(
        Func<Action, object?> getOutput,
        TimeSpan interval,
        DumpOptions? options = null,
        Action<HtmlPart>? onPart = null)
    {
        var parts = new List<HtmlPart>();
        using var partHandedOver = new SemaphoreSlim(0);

        var output = getOutput(() => Assert.True(partHandedOver.Wait(_timeout), "No part was handed over."));

        HtmlPresenter.SerializeInParts(output, options, interval, part =>
        {
            lock (parts)
            {
                parts.Add(part);
            }

            onPart?.Invoke(part);
            partHandedOver.Release();
        });

        return parts;
    }

    private static string Escaped(string text) => text.Replace(" ", "&nbsp;");

    private static int CountOf(string value, string text)
    {
        return text.Split(value).Length - 1;
    }
}
