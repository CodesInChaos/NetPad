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
        Assert.Contains("<div class=\"group text\">changed once</div>", html);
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
        });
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
        });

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

    internal sealed class RecordingSink : IDumpSink
    {
        public List<object?> Results { get; } = [];
        public List<DumpContainerUpdate> Updates { get; } = [];

        public void ResultWrite<T>(T? o, DumpOptions? options = null) => Results.Add(o);

        public void SqlWrite<T>(T? o, DumpOptions? options = null)
        {
        }

        public Action<DumpContainerUpdate>? OnUpdate { get; set; }

        public void ContainerWrite(DumpContainerUpdate update)
        {
            Updates.Add(update);
            OnUpdate?.Invoke(update);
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
