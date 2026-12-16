using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using NetPad.Common;
using NetPad.ExecutionModel.ClientServer;
using NetPad.ExecutionModel.External.Interface;
using NetPad.Presentation;
using NetPad.Presentation.Html;

namespace NetPad.Runtime.Tests.Presentation;

[Collection(DumpSinkCollection.Name)]
public class DumpContainerTests : IDisposable
{
    private readonly RecordingSink _sink = new();

    public DumpContainerTests() => DumpExtension.UseSink(_sink);

    public void Dispose() => DumpExtension.UseSink(new NullDumpSink());

    [Fact]
    public void DumpReturnsTheContainer()
    {
        var container = new DumpContainer();

        Assert.Same(container, container.Dump("Title"));
        Assert.Same(container, Assert.Single(_sink.Results));
    }

    [Fact]
    public void AContainerThatWasNotDumpedSendsNoUpdates()
    {
        var container = new DumpContainer("initial");

        container.Content = "changed";
        container.AppendContent("more");
        container.Style = "color: red";
        container.Refresh();
        container.ClearContent();

        Assert.Empty(_sink.Updates);
    }

    [Fact]
    public void SettingTheContentOfADumpedContainerReplacesWhatItShows()
    {
        var container = Dumped(new DumpContainer("initial"));

        container.Content = "changed";

        var update = Assert.Single(_sink.Updates);
        Assert.Same(container, update.Container);
        Assert.Equal(DumpContainerUpdateMode.Replace, update.Mode);
        Assert.Equal(new object[] { "changed" }, update.Items);
        Assert.Equal("changed", container.Content);
    }

    [Fact]
    public void AppendedContentIsSentOnItsOwn()
    {
        var container = Dumped(new DumpContainer("first"));

        container.AppendContent("second");
        container.UpdateContent("third", appendToExisting: true);

        Assert.Equal(
            [DumpContainerUpdateMode.Append, DumpContainerUpdateMode.Append],
            _sink.Updates.Select(u => u.Mode));
        Assert.Equal(new object[] { "second" }, _sink.Updates[0].Items);
        Assert.Equal(new object[] { "third" }, _sink.Updates[1].Items);
        Assert.Equal("third", container.Content);
    }

    [Fact]
    public void RefreshSendsEverythingTheContainerShows()
    {
        var container = Dumped(new DumpContainer("first"));
        container.AppendContent("second");

        container.Refresh();

        var update = _sink.Updates[^1];
        Assert.Equal(DumpContainerUpdateMode.Replace, update.Mode);
        Assert.Equal(new object[] { "first", "second" }, update.Items);
    }

    [Fact]
    public void ClearingTheContentReplacesItWithNothing()
    {
        var container = Dumped(new DumpContainer("initial"));

        container.ClearContent();

        var update = Assert.Single(_sink.Updates);
        Assert.Equal(DumpContainerUpdateMode.Replace, update.Mode);
        Assert.Empty(update.Items);
        Assert.Null(container.Content);
    }

    [Fact]
    public void SettingTheContentToNullEmptiesTheContainer()
    {
        var container = Dumped(new DumpContainer("initial"));

        container.Content = null;

        Assert.Empty(Assert.Single(_sink.Updates).Items);
    }

    [Fact]
    public void AppendingNullChangesNothing()
    {
        var container = Dumped(new DumpContainer("initial"));

        container.AppendContent(null);

        Assert.Empty(_sink.Updates);
        Assert.Equal("initial", container.Content);
    }

    [Fact]
    public void ChangingTheStyleSendsTheStyleWithoutContent()
    {
        var container = Dumped(new DumpContainer("initial"));

        container.Style = "color: red";
        container.Style = "color: red";

        var update = Assert.Single(_sink.Updates);
        Assert.Equal(DumpContainerUpdateMode.Style, update.Mode);
        Assert.Equal("color: red", update.Style);
        Assert.Empty(update.Items);
    }

    [Fact]
    public void EveryUpdateHasAHigherVersionThanTheOneBefore()
    {
        var container = Dumped(new DumpContainer());

        container.Content = 1;
        container.AppendContent(2);
        container.Style = "color: red";
        container.Refresh();

        var versions = _sink.Updates.Select(u => u.Version).ToArray();
        Assert.Equal(versions.OrderBy(v => v).Distinct(), versions);
    }

    [Fact]
    public void TheHtmlOfAContainerCarriesItsIdVersionStyleAndContent()
    {
        var container = new DumpContainer { Style = "color: \"red\"" };
        container.Content = "changed once";

        var html = Readable(HtmlPresenter.Serialize(container));

        Assert.Contains($"class=\"{DumpContainerHtmlConverter.CssClass}\"", html);
        Assert.Contains($"{DumpContainerHtmlConverter.IdAttribute}=\"{container.Id}\"", html);
        Assert.Contains($"{DumpContainerHtmlConverter.VersionAttribute}=\"2\"", html);
        Assert.Contains("style=\"color: &quot;red&quot;\"", html);
        Assert.Contains(
            $"<div class=\"group text\">changed once</div>{DumpContainerHtmlConverter.EndMarker(container.Id)}</div>",
            html);
    }

    [Fact]
    public void AnUpdateSentAfterTheHtmlWasWrittenHasAHigherVersionThanTheHtml()
    {
        var container = new DumpContainer("initial");
        var html = HtmlPresenter.Serialize(container);

        container.Content = "changed";

        Assert.Contains($"{DumpContainerHtmlConverter.VersionAttribute}=\"0\"", html);
        Assert.Equal(1, Assert.Single(_sink.Updates).Version);
    }

    [Fact]
    public void EachItemOfAContainerIsItsOwnGroup()
    {
        var container = new DumpContainer("first");
        container.AppendContent(new { Name = "second" });

        var html = Readable(HtmlPresenter.Serialize(container));

        Assert.Contains("<div class=\"group text\">first</div><div class=\"group\"><table", html);
    }

    [Fact]
    public void AContainerInsideAnotherObjectIsRenderedInPlaceAndCanBeUpdated()
    {
        var container = new DumpContainer("pending");

        var html = Readable(HtmlPresenter.Serialize(new { Status = container }));
        container.Content = "done";

        Assert.Contains($"{DumpContainerHtmlConverter.IdAttribute}=\"{container.Id}\"", html);
        Assert.Contains("pending", html);
        Assert.Single(_sink.Updates);
    }

    [Fact]
    public void AContainerThatContainsItselfIsCutOff()
    {
        var container = new DumpContainer();
        container.Content = container;

        var html = HtmlPresenter.Serialize(container);

        Assert.Single(Regex.Matches(html, DumpContainerHtmlConverter.IdAttribute));
    }

    [Fact]
    public void ACollectionOfContainersIsATableWithAContainerPerRow()
    {
        var first = new DumpContainer("one");
        var second = new DumpContainer("two");

        var html = HtmlPresenter.Serialize(new[] { first, second });

        Assert.Contains($"{DumpContainerHtmlConverter.IdAttribute}=\"{first.Id}\"", html);
        Assert.Contains($"{DumpContainerHtmlConverter.IdAttribute}=\"{second.Id}\"", html);
        Assert.Equal(2, Regex.Matches(html, "<td").Count);

        // No heading per property of the container
        Assert.DoesNotContain(nameof(DumpContainer.Content), html);
        Assert.DoesNotContain(nameof(DumpContainer.Style), html);
    }

    [Fact]
    public void AContainerThatContainsItselfIsWrittenOnceByAnOutputThatCannotUpdate()
    {
        var container = new DumpContainer();
        container.Content = container;

        // Returns, instead of writing the container's content without end
        ExternalProcessDumpSink.Instance.ResultWrite(container);
    }

    [Fact]
    public void TheContentCanBeReadWhileAnUpdateIsBeingWritten()
    {
        var container = Dumped(new DumpContainer("initial"));
        object? readWhileWriting = null;

        _sink.OnUpdate = _ => Task.Run(() => readWhileWriting = container.Content).Wait(TimeSpan.FromSeconds(10));
        container.Content = "changed";

        Assert.Equal("changed", readWhileWriting);
    }

    [Fact]
    public void AChangeMadeWhileAnUpdateIsBeingWrittenIsWrittenAfterThatUpdate()
    {
        var container = Dumped(new DumpContainer());
        var written = new List<long>();

        // Stands for content that changes the container when it is serialized, such as a lazy sequence
        // that reports its progress to the container it is shown in.
        _sink.OnUpdate = update =>
        {
            if (update.Version == 1)
            {
                container.AppendContent("added while the first update was being written");
                container.Style = "color: red";
            }

            written.Add(update.Version);
        };

        container.Content = "first";

        Assert.Equal([1, 2, 3], written);
        Assert.Equal(
            [DumpContainerUpdateMode.Replace, DumpContainerUpdateMode.Append, DumpContainerUpdateMode.Style],
            _sink.Updates.Select(u => u.Mode));
    }

    [Fact]
    public void AChangeMadeOnAnotherThreadWhileAnUpdateIsBeingWrittenDoesNotWaitForThatUpdate()
    {
        var container = Dumped(new DumpContainer());
        var changedWhileWriting = false;

        // Stands for content that is evaluated on other threads which report to the container it is
        // shown in, while the thread that writes the content waits for them.
        _sink.OnUpdate = update =>
        {
            if (update.Version == 1)
            {
                changedWhileWriting = Task.Run(() => container.AppendContent("from another thread"))
                    .Wait(TimeSpan.FromSeconds(10));
            }
        };

        container.Content = "first";

        Assert.True(changedWhileWriting);

        // The call wrote its own update. The one of the other thread is written after it has returned.
        _sink.WaitForUpdates(2);
        Assert.Equal([1, 2], _sink.Updates.Select(u => u.Version));
    }

    [Fact]
    public void ACallDoesNotWriteTheUpdatesThatOtherThreadsMakeAfterItsOwn()
    {
        var container = Dumped(new DumpContainer());
        using var stop = new CancellationTokenSource();
        using var otherThreadMadeAnUpdate = new ManualResetEventSlim();
        var writers = new ConcurrentQueue<(long Version, int ThreadId)>();
        Thread? otherThread = null;

        _sink.OnUpdate = update =>
        {
            writers.Enqueue((update.Version, Environment.CurrentManagedThreadId));

            if (update.Version != 1) return;

            // While the first update is being written, another thread starts to change the container
            // and does not stop. A call that wrote every update there is would not return.
            otherThread = new Thread(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    container.Content = "from another thread";
                    otherThreadMadeAnUpdate.Set();
                }
            });

            otherThread.Start();
            otherThreadMadeAnUpdate.Wait(TimeSpan.FromSeconds(30));
        };

        var caller = new Thread(() => container.Content = "first");
        caller.Start();
        var returned = caller.Join(TimeSpan.FromSeconds(30));

        stop.Cancel();
        otherThread?.Join(TimeSpan.FromSeconds(30));

        Assert.True(returned);
        Assert.Equal([1], writers.Where(w => w.ThreadId == caller.ManagedThreadId).Select(w => w.Version));

        // The updates of the other thread are written too, in order
        container.Content = "last";
        _sink.WaitForUpdate(u => (string?)u.Items.SingleOrDefault() == "last");

        var versions = _sink.Updates.Select(u => u.Version).ToArray();
        Assert.Equal(versions.OrderBy(v => v), versions);
    }

    [Fact]
    public void AnUpdateThatIsReplacedBeforeItIsWrittenIsNotWritten()
    {
        var container = Dumped(new DumpContainer());

        _sink.OnUpdate = update =>
        {
            if (update.Version != 1) return;

            container.AppendContent("appended, then replaced");
            container.Content = "replaced";
            container.Content = "replaced again";
            container.Style = "color: red";
            container.Style = "color: green";
            container.AppendContent("appended last");
        };

        container.Content = "first";

        Assert.Equal(
            [
                (1, DumpContainerUpdateMode.Replace),
                (4, DumpContainerUpdateMode.Replace),
                (7, DumpContainerUpdateMode.Append)
            ],
            _sink.Updates.Select(u => ((int)u.Version, u.Mode)));
        Assert.Equal("color: green", _sink.Updates[^1].Style);
    }

    [Fact]
    public void ASinkThatWritesUpdatesAsNewOutputGetsTheUpdatesThatWereReplacedBeforeTheyWereWritten()
    {
        var container = Dumped(new DumpContainer());
        _sink.UpdatesContainersInPlace = false;

        _sink.OnUpdate = update =>
        {
            if (update.Version != 1) return;

            container.AppendContent("appended, then replaced");
            container.Content = "replaced";
            container.Style = "color: red";
            container.AppendContent("appended last");
        };

        container.Content = "first";

        Assert.Equal([1, 2, 3, 4, 5], _sink.Updates.Select(u => u.Version));
    }

    [Fact]
    public void AFailureToWriteAnUpdateOfAnotherThreadIsWrittenToTheOutput()
    {
        var container = Dumped(new DumpContainer());

        _sink.OnUpdate = update =>
        {
            if (update.Version == 1)
            {
                Task.Run(() => container.AppendContent("from another thread")).Wait(TimeSpan.FromSeconds(10));
            }
            else if (update.Version == 2)
            {
                throw new InvalidOperationException("The sink failed");
            }
        };

        // Neither this call nor the one on the other thread can be told about the failure
        container.Content = "first";

        _sink.WaitForUpdates(2);
        _sink.WaitForResults(1);
        Assert.IsType<InvalidOperationException>(Assert.Single(_sink.Results));

        container.Content = "second";
        _sink.WaitForUpdates(3);
        Assert.Equal([1, 2, 3], _sink.Updates.Select(u => u.Version));
    }

    [Fact]
    public void AnUpdateThatFailsToBeWrittenDoesNotKeepOtherUpdatesFromBeingWritten()
    {
        var container = Dumped(new DumpContainer());

        _sink.OnUpdate = update =>
        {
            if (update.Version != 1) return;

            container.AppendContent("queued while the first update was being written");
            throw new InvalidOperationException("The sink failed");
        };

        Assert.Throws<InvalidOperationException>(() => container.Content = "first");
        Assert.Equal([1, 2], _sink.Updates.Select(u => u.Version));

        container.Content = "second";
        Assert.Equal(3, _sink.Updates[^1].Version);
    }

    [Fact]
    public void ASinkThatDoesNotHandleUpdatesGetsTheContentAsNewOutput()
    {
        IDumpSink sink = new ResultsOnlySink();
        var container = new DumpContainer();

        sink.ContainerWrite(new DumpContainerUpdate(container, 1, DumpContainerUpdateMode.Replace, ["a", "b"], null));
        sink.ContainerWrite(new DumpContainerUpdate(container, 2, DumpContainerUpdateMode.Append, ["c"], null));
        sink.ContainerWrite(new DumpContainerUpdate(container, 3, DumpContainerUpdateMode.Style, [], "color: red"));

        Assert.Equal(new object[] { "a", "b", "c" }, ((ResultsOnlySink)sink).Results);
    }

    [Fact]
    public async Task TheHtmlWriterSendsAnUpdateAsAnUnorderedOutputThatNamesItsContainer()
    {
        var written = new List<string>();
        var writer = new ClientServerOutputHtmlWriter(str =>
        {
            written.Add(str);
            return Task.CompletedTask;
        }, incrementalOutput: false);
        var container = new DumpContainer();

        await writer.WriteResultAsync("takes order 1");
        await writer.WriteContainerUpdateAsync(new DumpContainerUpdate(
            container, 7, DumpContainerUpdateMode.Replace, ["first", "second"], "color: red"));
        await writer.WriteResultAsync("takes order 2");

        var outputs = written.Select(json => JsonSerializer.Deserialize<ScriptOutput>(json)!).ToArray();
        Assert.Equal(new uint[] { 1, 0, 2 }, outputs.Select(o => o.Order));
        Assert.Null(outputs[0].ContainerUpdate);

        var update = outputs[1];
        Assert.Equal(ScriptOutputKind.Result, update.Kind);
        Assert.Equal(ScriptOutputFormat.Html, update.Format);
        Assert.Equal(
            new ScriptOutputContainerUpdate(container.Id, 7, DumpContainerUpdateMode.Replace, "color: red"),
            update.ContainerUpdate);
        Assert.Equal(
            "<div class=\"group text\">first</div><div class=\"group text\">second</div>",
            Readable(update.Body!));
    }

    [Fact]
    public async Task TheHtmlWriterSendsAStyleUpdateWithoutABody()
    {
        string? written = null;
        var writer = new ClientServerOutputHtmlWriter(str =>
        {
            written = str;
            return Task.CompletedTask;
        }, incrementalOutput: false);

        await writer.WriteContainerUpdateAsync(new DumpContainerUpdate(
            new DumpContainer("content"), 1, DumpContainerUpdateMode.Style, [], "color: red"));

        var output = JsonSerializer.Deserialize<ScriptOutput>(written!)!;
        Assert.Null(output.Body);
        Assert.Equal(DumpContainerUpdateMode.Style, output.ContainerUpdate!.Mode);
        Assert.Equal("color: red", output.ContainerUpdate.Style);
    }

    /// <summary>
    /// Writes the container to an output, which is what makes it send updates.
    /// </summary>
    private static DumpContainer Dumped(DumpContainer container)
    {
        HtmlPresenter.Serialize(container);
        return container;
    }

    private static string Readable(string html) => html.Replace("&nbsp;", " ");

    /// <summary>
    /// Records what is written to it. It stands for the sink of the app, which updates a container in
    /// place, unless <see cref="UpdatesContainersInPlace"/> is turned off.
    /// </summary>
    internal sealed class RecordingSink : IDumpSink
    {
        private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);
        private readonly object _lock = new();
        private readonly List<object?> _results = [];
        private readonly List<DumpContainerUpdate> _updates = [];

        public IReadOnlyList<object?> Results
        {
            get
            {
                lock (_lock) return _results.ToArray();
            }
        }

        public IReadOnlyList<DumpContainerUpdate> Updates
        {
            get
            {
                lock (_lock) return _updates.ToArray();
            }
        }

        public bool UpdatesContainersInPlace { get; set; } = true;

        public void ResultWrite<T>(T? o, DumpOptions? options = null)
        {
            lock (_lock) _results.Add(o);
        }

        public void SqlWrite<T>(T? o, DumpOptions? options = null)
        {
        }

        public Action<DumpContainerUpdate>? OnUpdate { get; set; }

        public void ContainerWrite(DumpContainerUpdate update)
        {
            lock (_lock) _updates.Add(update);
            OnUpdate?.Invoke(update);
        }

        // Updates that another thread made while one was being written are written on a thread pool
        // thread, after the call that made them has returned.
        public void WaitForUpdates(int count) => WaitFor(() => Updates.Count >= count);

        public void WaitForUpdate(Func<DumpContainerUpdate, bool> isTheOne) => WaitFor(() => Updates.Any(isTheOne));

        public void WaitForResults(int count) => WaitFor(() => Results.Count >= count);

        private static void WaitFor(Func<bool> condition)
        {
            Assert.True(SpinWait.SpinUntil(condition, _timeout), "Timed out waiting for the sink to be written to.");
        }
    }

    private sealed class ResultsOnlySink : IDumpSink
    {
        public List<object?> Results { get; } = [];

        public void ResultWrite<T>(T? o, DumpOptions? options = null) => Results.Add(o);

        public void SqlWrite<T>(T? o, DumpOptions? options = null)
        {
        }
    }
}
