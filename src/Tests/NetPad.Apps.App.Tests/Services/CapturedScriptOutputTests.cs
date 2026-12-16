using NetPad.Presentation;
using NetPad.Services;

namespace NetPad.Apps.App.Tests.Services;

public class CapturedScriptOutputTests
{
    [Fact]
    public void OutputAndErrorsAreCapturedApart()
    {
        var captured = new CapturedScriptOutput(maxOutputSize: 100);

        captured.Add(Result("one"));
        captured.Add(new ScriptOutput(ScriptOutputKind.Error, "failed"));

        Assert.Equal(["one"], captured.Output.Select(o => o.Body));
        Assert.Equal(["failed"], captured.Errors);
    }

    [Fact]
    public void OutputBeyondTheMaximumSizeIsLeftOutWithOneNotice()
    {
        var captured = new CapturedScriptOutput(maxOutputSize: 2048);

        captured.Add(Result(new string('a', 2000)));
        captured.Add(Result(new string('b', 100)));
        captured.Add(Result("c"));
        captured.Add(new ScriptOutput(ScriptOutputKind.Error, "failed"));

        Assert.Equal(2, captured.Output.Count);
        Assert.Equal("[Output truncated: exceeded 2KB limit]", captured.Output[1].Body);
        Assert.Empty(captured.Errors);
    }

    [Fact]
    public void AnUpdateMakesRoomByReplacingTheUpdatesItSupersedes()
    {
        var captured = new CapturedScriptOutput(maxOutputSize: 100);

        for (var version = 1; version <= 50; version++)
        {
            captured.Add(Update("a", version, DumpContainerUpdateMode.Replace, new string('x', 60)));
        }

        Assert.Equal(50, Assert.Single(captured.Output).ContainerUpdate!.Version);
    }

    [Fact]
    public void AnUpdateThatDoesNotFitLeavesTheUpdatesItSupersedesInPlace()
    {
        var captured = new CapturedScriptOutput(maxOutputSize: 2048);

        captured.Add(Update("a", 1, DumpContainerUpdateMode.Replace, "50%"));
        captured.Add(Update("a", 2, DumpContainerUpdateMode.Replace, new string('x', 5000)));

        Assert.Equal(
            ["50%", "[Output truncated: exceeded 2KB limit]"],
            captured.Output.Select(o => o.Body));
    }

    [Fact]
    public void AReplacementOrChangeOfStyleIsStillCapturedAfterTheOutputWasTruncated()
    {
        var captured = new CapturedScriptOutput(maxOutputSize: 2048);

        captured.Add(Update("a", 1, DumpContainerUpdateMode.Replace, "50%"));
        captured.Add(Result(new string('x', 5000)));

        captured.Add(Update("a", 2, DumpContainerUpdateMode.Append, "appended"));
        captured.Add(Update("a", 3, DumpContainerUpdateMode.Replace, "Done"));
        captured.Add(Update("b", 1, DumpContainerUpdateMode.Style, null));
        captured.Add(Result("more output"));

        Assert.Equal(
            ["[Output truncated: exceeded 2KB limit]", "Done", null],
            captured.Output.Select(o => o.Body));
    }

    [Fact]
    public void ContentAddedToAContainerThatIsLeftOutStillGivesTheContainerItsStyle()
    {
        var captured = new CapturedScriptOutput(maxOutputSize: 2048);

        // The one that truncates the output, and one that comes after
        captured.Add(Styled(Update("a", 1, DumpContainerUpdateMode.Append, new string('x', 5000)), "color: red"));
        captured.Add(Styled(Update("b", 1, DumpContainerUpdateMode.Append, "appended"), "color: green"));

        Assert.Equal(
            [
                (null, null),
                (DumpContainerUpdateMode.Style, "color: red"),
                (DumpContainerUpdateMode.Style, "color: green")
            ],
            captured.Output.Select(o => (o.ContainerUpdate?.Mode, o.ContainerUpdate?.Style)));
        Assert.Equal(
            ["[Output truncated: exceeded 2KB limit]", null, null],
            captured.Output.Select(o => o.Body));
    }

    private static ScriptOutput Styled(ScriptOutput update, string style)
    {
        return update with { ContainerUpdate = update.ContainerUpdate! with { Style = style } };
    }

    private static ScriptOutput Result(string body) => new(ScriptOutputKind.Result, 1, body, ScriptOutputFormat.Html);

    private static ScriptOutput Update(string id, long version, DumpContainerUpdateMode mode, string? body)
    {
        return new ScriptOutput(ScriptOutputKind.Result, 0, body, ScriptOutputFormat.Html)
        {
            ContainerUpdate = new ScriptOutputContainerUpdate(id, version, mode)
        };
    }
}
