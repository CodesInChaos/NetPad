using System.Text.RegularExpressions;
using NetPad.Presentation;
using NetPad.Presentation.Html;

namespace NetPad.Runtime.Tests.Presentation;

public class DumpContainerHtmlUpdatesTests
{
    [Fact]
    public void OutputsWithoutUpdatesAreReturnedAsTheyAre()
    {
        var outputs = new[] { Html(Text("one")), Html(Container("a", 0, Text("two"))) };

        Assert.Equal(outputs, DumpContainerHtmlUpdates.Fold(outputs));
    }

    [Fact]
    public void AReplacementTakesThePlaceOfWhatTheContainerShowed()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html($"<div class=\"group titled\"><h6 class=\"title\">Status</h6>{Container("a", 0, Text("Waiting"))}</div>"),
            Html(Text("after")),
            Update("a", 1, DumpContainerUpdateMode.Replace, Text("Done"))
        ]);

        Assert.Equal(
        [
            $"<div class=\"group titled\"><h6 class=\"title\">Status</h6>{Container("a", 1, Text("Done"))}</div>",
            Text("after")
        ], folded.Select(o => o.Body));
    }

    [Fact]
    public void AppendedContentIsAddedAfterWhatTheContainerShowed()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Container("a", 0, Text("one"))),
            Update("a", 1, DumpContainerUpdateMode.Append, Text("two")),
            Update("a", 2, DumpContainerUpdateMode.Append, Text("three"))
        ]);

        Assert.Equal(Container("a", 2, Text("one") + Text("two") + Text("three")), Assert.Single(folded).Body);
    }

    [Fact]
    public void AnEmptyReplacementEmptiesTheContainer()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Container("a", 0, Text("one"))),
            Update("a", 1, DumpContainerUpdateMode.Replace, null)
        ]);

        Assert.Equal(Container("a", 1), Assert.Single(folded).Body);
    }

    [Fact]
    public void AStyleUpdateChangesOnlyTheStyle()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Container("a", 0, Text("one"))),
            Update("a", 1, DumpContainerUpdateMode.Style, null, "color: \"red\"")
        ]);

        Assert.Equal(Container("a", 1, Text("one"), "color: &quot;red&quot;"), Assert.Single(folded).Body);
    }

    [Fact]
    public void AnUpdateWithoutAStyleRemovesTheStyle()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Container("a", 0, style: "color: red")),
            Update("a", 1, DumpContainerUpdateMode.Replace, Text("one"))
        ]);

        Assert.Equal(Container("a", 1, Text("one")), Assert.Single(folded).Body);
    }

    [Fact]
    public void AnUpdateTheContainerAlreadyShowsIsNotApplied()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Container("a", 2, Text("newest"))),
            Update("a", 1, DumpContainerUpdateMode.Replace, Text("stale")),
            Update("a", 2, DumpContainerUpdateMode.Append, Text("stale"))
        ]);

        Assert.Equal(Container("a", 2, Text("newest")), Assert.Single(folded).Body);
    }

    [Fact]
    public void UpdatesAreAppliedInTheOrderOfTheirVersions()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Update("a", 3, DumpContainerUpdateMode.Append, Text("three")),
            Update("a", 2, DumpContainerUpdateMode.Replace, Text("two")),
            Html(Container("a", 0, Text("zero")))
        ]);

        Assert.Equal(Container("a", 3, Text("two") + Text("three")), Assert.Single(folded).Body);
    }

    [Fact]
    public void OnlyTheContentOfTheContainerIsReplaced()
    {
        // Content that does not close what it opens, the way raw HTML dumped by a script can
        var nested = $"<div class=\"group\"><div><div>deep</div></div>{Text("sibling")}";

        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html($"<div class=\"group\">{Container("a", 0, nested)}<div>after the container</div></div>"),
            Update("a", 1, DumpContainerUpdateMode.Replace, Text("changed"))
        ]);

        Assert.Equal(
            $"<div class=\"group\">{Container("a", 1, Text("changed"))}<div>after the container</div></div>",
            Assert.Single(folded).Body);
    }

    [Fact]
    public void AContainerThatShowsItselfIsReplacedAsAWhole()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Container("a", 0, Container("a", 5, Text("inner")) + Text("after itself")) + Text("after")),
            Update("a", 3, DumpContainerUpdateMode.Replace, Text("changed"))
        ]);

        Assert.Equal(Container("a", 3, Text("changed")) + Text("after"), Assert.Single(folded).Body);
    }

    [Fact]
    public void AContainerIsUpdatedEverywhereItIsShown()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Container("a", 0) + Container("b", 0, Text("other")) + Container("a", 0)),
            Html(Container("a", 0)),
            Update("a", 1, DumpContainerUpdateMode.Replace, Text("done"))
        ]);

        Assert.Equal(
        [
            Container("a", 1, Text("done")) + Container("b", 0, Text("other")) + Container("a", 1, Text("done")),
            Container("a", 1, Text("done"))
        ], folded.Select(o => o.Body));
    }

    [Fact]
    public void AContainerShownByAnUpdateIsUpdatedToo()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Container("outer", 0)),
            Update("inner", 1, DumpContainerUpdateMode.Replace, Text("inner content")),
            Update("outer", 5, DumpContainerUpdateMode.Replace, Container("inner", 0))
        ]);

        Assert.Equal(
            Container("outer", 5, Container("inner", 1, Text("inner content"))),
            Assert.Single(folded).Body);
    }

    [Fact]
    public void AnUpdateForAContainerThatNoOutputShowsIsLeftOut()
    {
        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(Text("one")),
            Update("a", 1, DumpContainerUpdateMode.Replace, Text("done")),
            new ScriptOutput(ScriptOutputKind.Result, "[Output truncated: exceeded 100KB limit]")
        ]);

        Assert.Equal([Text("one"), "[Output truncated: exceeded 100KB limit]"], folded.Select(o => o.Body));
    }

    [Fact]
    public void TheHtmlOfARealContainerIsUpdated()
    {
        var html = HtmlPresenter.Serialize(new DumpContainer("Waiting") { Style = "color: gray" }, new DumpOptions(Title: "Status"));
        var id = Regex.Match(html, $"{DumpContainerHtmlConverter.IdAttribute}=\"([^\"]+)\"").Groups[1].Value;

        var folded = DumpContainerHtmlUpdates.Fold(
        [
            Html(html),
            Update(id, 100, DumpContainerUpdateMode.Replace, HtmlPresenter.SerializeContainerContent(["Done"]), "color: green")
        ]);

        var body = Assert.Single(folded).Body!;
        Assert.Contains("Status", body);
        Assert.Contains("Done", body);
        Assert.Contains("color: green", body);
        Assert.DoesNotContain("Waiting", body);
        Assert.DoesNotContain("color: gray", body);
        Assert.EndsWith($"{DumpContainerHtmlConverter.EndMarker(id)}</div></div>", body);
        Assert.Equal(html.Split("<div").Length, body.Split("<div").Length);
        Assert.Equal(html.Split("</div>").Length, body.Split("</div>").Length);
    }

    private static string Text(string content) => $"<div class=\"group text\">{content}</div>";

    private static string Container(string id, long version, string content = "", string? style = null)
    {
        var styleAttribute = style == null ? null : $" style=\"{style}\"";

        return $"<div class=\"{DumpContainerHtmlConverter.CssClass}\" {DumpContainerHtmlConverter.IdAttribute}=\"{id}\" "
               + $"{DumpContainerHtmlConverter.VersionAttribute}=\"{version}\"{styleAttribute}>{content}"
               + $"{DumpContainerHtmlConverter.EndMarker(id)}</div>";
    }

    private static ScriptOutput Html(string body) => new(ScriptOutputKind.Result, 1, body, ScriptOutputFormat.Html);

    private static ScriptOutput Update(string id, long version, DumpContainerUpdateMode mode, string? body, string? style = null)
    {
        return new ScriptOutput(ScriptOutputKind.Result, 0, body, ScriptOutputFormat.Html)
        {
            ContainerUpdate = new ScriptOutputContainerUpdate(id, version, mode, style)
        };
    }
}
