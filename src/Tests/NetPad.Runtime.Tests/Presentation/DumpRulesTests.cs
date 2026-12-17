using NetPad.ExecutionModel.ClientServer;
using NetPad.Runtime.Tests.ExecutionModel.ClientServer;
using NetPad.ExecutionModel.External.Interface;
using NetPad.ExecutionModel.ScriptServices;
using NetPad.Presentation;
using NetPad.Presentation.Html;
using O2Html.Dom;
using Spectre.Console;

namespace NetPad.Runtime.Tests.Presentation;

/// <summary>
/// What a value is dumped as when its type declares <c>ToDump()</c> or the script registered a rule for it.
/// </summary>
[Collection(DumpSinkCollection.Name)]
public class DumpRulesTests : IDisposable
{
    public void Dispose() => DumpRules.Reset();

    [Fact]
    public void ATypeWithAToDumpMethodIsDumpedAsWhatItReturns()
    {
        var html = Html(new Money(12.5m, "EUR"));

        Assert.Contains("12.50 EUR", html);
        Assert.DoesNotContain("<table", html);
    }

    [Fact]
    public void APrivateToDumpMethodIsFound()
    {
        Assert.Equal("private", Shown(new WithPrivateToDump()));
    }

    [Fact]
    public void AToDumpMethodOfABaseClassIsFoundAndAnOverrideWins()
    {
        Assert.Equal("base", Shown(new DerivedWithoutToDump()));
        Assert.Equal("derived", Shown(new DerivedWithOverride()));
        Assert.Equal("private base", Shown(new DerivedFromPrivateToDump()));
    }

    [Fact]
    public void AToDumpMethodThatReturnsNothingOrTakesParametersIsIgnored()
    {
        Assert.Null(DumpRules.GetReplacement(typeof(WithVoidToDump)));
        Assert.Null(DumpRules.GetReplacement(typeof(WithToDumpTakingAParameter)));
    }

    [Fact]
    public void WhatAToDumpMethodThrowsIsShownAsItself()
    {
        var html = Html(new { Value = new ThrowingToDump() });

        Assert.Contains("InvalidOperationException: broken", html);
        Assert.DoesNotContain("TargetInvocationException", html);
    }

    [Fact]
    public void ARegisteredRuleWinsOverAToDumpMethod()
    {
        Util.DumpTypeAs<Money>(m => $"{m.Currency} {m.Amount}");

        Assert.Equal("EUR 1", Shown(new Money(1m, "EUR")));
    }

    [Fact]
    public void DumpTypeAsStringWithoutAFormatUsesToString()
    {
        Util.DumpTypeAsString<Plain>();

        Assert.Equal("Plain(3)", Shown(new Plain(3)));
    }

    [Fact]
    public void TheRuleOfTheNearestBaseClassApplies()
    {
        Util.DumpTypeAsString<Animal>(_ => "animal");
        Util.DumpTypeAsString<Dog>(_ => "dog");

        Assert.Equal("dog", Shown(new Puppy()));
        Assert.Equal("animal", Shown(new Cat()));
    }

    [Fact]
    public void TheRuleOfAnInterfaceAppliesAndTheOneRegisteredLastWins()
    {
        Util.DumpTypeAsString<IFirst>(_ => "first");
        Util.DumpTypeAsString<ISecond>(_ => "second");

        Assert.Equal("second", Shown(new BothInterfaces()));

        Util.DumpTypeAsString<IFirst>(_ => "first again");

        Assert.Equal("first again", Shown(new BothInterfaces()));
    }

    [Fact]
    public void ARuleForABaseClassWinsOverARuleForAnInterface()
    {
        Util.DumpTypeAsString<IFirst>(_ => "interface");
        Util.DumpTypeAsString<Animal>(_ => "class");

        Assert.Equal("class", Shown(new AnimalWithInterface()));
    }

    [Fact]
    public void RegisteringARuleAgainReplacesIt()
    {
        Util.DumpTypeAsString<Plain>(_ => "one");
        Util.DumpTypeAsString<Plain>(_ => "two");

        Assert.Equal("two", Shown(new Plain(1)));
    }

    [Fact]
    public void ARuleForANullableTypeAppliesToItsValues()
    {
        Util.DumpTypeAsString<Point?>(p => $"({p!.Value.X}, {p.Value.Y})");

        Assert.Equal("(1, 2)", Shown(new Point(1, 2)));
    }

    [Fact]
    public void ANullableTypeHasTheRuleOfItsUnderlyingType()
    {
        Util.DumpTypeAsString<Point>(p => $"({p.X}, {p.Y})");

        Assert.NotNull(DumpRules.GetReplacement(typeof(Point?)));
    }

    [Fact]
    public void TheRuleOfAValueIsFoundByItsOwnTypeNotTheTypeItIsDeclaredAs()
    {
        object price = new Money(2m, "USD");

        Assert.Contains("2.00 USD", Html(new { Price = price }));
    }

    [Fact]
    public void ACollectionOfATypeWithARuleIsShownWithOneColumn()
    {
        var html = Html(new List<Money> { new(1m, "EUR"), new(2m, "EUR") });

        Assert.Contains("1.00 EUR", html);
        Assert.Contains("2.00 EUR", html);
        Assert.DoesNotContain(">Amount<", html);
    }

    [Fact]
    public void AValueInsideADumpContainerIsShownAsWhatItsRuleReturns()
    {
        var html = Html(new { Status = new DumpContainer(new Money(5m, "EUR")) });

        Assert.Contains("5.00 EUR", html);
    }

    [Fact]
    public void ResettingRemovesTheRulesAndChangesTheVersion()
    {
        Util.DumpTypeAsString<Plain>(_ => "rule");
        var version = DumpRules.Version;

        DumpRules.Reset();

        Assert.NotEqual(version, DumpRules.Version);
        Assert.Null(DumpRules.GetReplacement(typeof(Plain)));
    }

    [Fact]
    public void ATitledDumpOfAValueShownAsTextEndsWithALineBreak()
    {
        var html = ClientServerDumpSinkTests.WriteAndGetHtml(
            () => ClientServerDumpSink.Instance.ResultWrite(new Money(1m, "EUR"), new DumpOptions(Title: "Price")));

        Assert.EndsWith("1.00&nbsp;EUR</span><br/></div>", html);
    }

    [Fact]
    public void TheConsoleShowsAValueAndACollectionOfItAsWhatTheRuleReturns()
    {
        var output = WriteToConsole(() =>
        {
            ExternalProcessDumpSink.Instance.ResultWrite(new Money(7m, "EUR"));
            ExternalProcessDumpSink.Instance.ResultWrite(new[] { new Money(8m, "EUR"), new Money(9m, "EUR") });
        });

        Assert.Contains("7.00 EUR", output);
        Assert.Contains("8.00 EUR", output);
        Assert.Contains("9.00 EUR", output);
        Assert.DoesNotContain("Currency", output);
    }

    [Fact]
    public void TheConsoleAppliesARuleRegisteredAfterTheTypeWasDumped()
    {
        var before = WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(new Plain(1)));
        Util.DumpTypeAsString<Plain>(_ => "registered later");
        var after = WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(new Plain(1)));

        Assert.DoesNotContain("registered later", before);
        Assert.Contains("registered later", after);
    }

    [Fact]
    public void TheConsoleShowsWhatARuleThrows()
    {
        var output = WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(new ThrowingToDump()));

        Assert.Contains("InvalidOperationException: broken", output);
    }

    [Fact]
    public void TheConsoleAppliesTheRuleOfAPropertyDeclaredAsNullable()
    {
        Util.DumpTypeAsString<Point>(p => $"({p.X}, {p.Y})");

        var output = WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(new { At = (Point?)new Point(1, 2) }));

        Assert.Contains("(1, 2)", output);
    }

    [Fact]
    public void TheConsoleLaysOutATwoDimensionalArrayOfATypeWithARuleAsAGrid()
    {
        var grid = new Money[,] { { new(1m, "EUR"), new(2m, "EUR") } };

        var output = WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(grid));

        Assert.Contains(output.Split('\n'), line => line.Contains("1.00 EUR") && line.Contains("2.00 EUR"));
    }

    [Fact]
    public void TheConsoleShowsAValueThatARuleLeavesAsItIsWithItsOwnConverter()
    {
        Util.DumpTypeAs<System.Xml.Linq.XElement>(x => x);

        var output = WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(new System.Xml.Linq.XElement("price", "12")));

        Assert.Contains("<price>12</price>", output);
        Assert.DoesNotContain("FirstAttribute", output);
    }

    [Fact]
    public void TheConsoleShowsAThreeDimensionalArrayOfATypeWithARuleWithOneColumn()
    {
        var cube = new Money[,,] { { { new(1m, "EUR"), new(2m, "EUR") } } };

        var output = WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(cube));

        Assert.Contains("1.00 EUR", output);
        Assert.Contains("2.00 EUR", output);
        Assert.DoesNotContain("Currency", output);
    }

    [Fact]
    public void TheConsoleShowsAReplacedValueAsDeepAsAValueThatIsNot()
    {
        // The deepest a number is shown.
        var depth = Enumerable.Range(0, 20)
            .Last(n => WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(Nest(4242, n))).Contains("4242"));

        var output = WriteToConsole(() => ExternalProcessDumpSink.Instance.ResultWrite(Nest(new Money(1m, "EUR"), depth)));

        Assert.Contains("1.00 EUR", output);
    }

    /// <summary>
    /// A value inside <paramref name="depth"/> boxes, each declaring the type of what it holds.
    /// </summary>
    private static object Nest<T>(T value, int depth) => depth == 0 ? value! : Nest(new Box<T>(value), depth - 1);

    /// <summary>
    /// The HTML of a value, with the spaces it escapes put back.
    /// </summary>
    private static string Html(object value) => HtmlPresenter.Serialize(value).Replace("&nbsp;", " ");

    /// <summary>
    /// The text a value is shown as, when it is shown as text.
    /// </summary>
    private static string Shown(object value)
    {
        var node = HtmlPresenter.SerializeToNode(value, new DumpOptions());

        return Assert.IsType<TextNode>(node).Text ?? string.Empty;
    }

    private static string WriteToConsole(Action write)
    {
        var originalConsole = AnsiConsole.Console;
        var consoleOutput = new StringWriter();

        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(consoleOutput)
        });

        // Wide enough that deep values are not wrapped.
        AnsiConsole.Console.Profile.Width = 1000;

        try
        {
            ExternalProcessDumpSink.Instance.UseConsoleOutput(plainText: true, minimal: true);
            write();
            return consoleOutput.ToString();
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }

    private record Money(decimal Amount, string Currency)
    {
        // ReSharper disable once UnusedMember.Local
        public object ToDump() => $"{Amount:0.00} {Currency}";
    }

    private record Plain(int Value)
    {
        public override string ToString() => $"Plain({Value})";
    }

    private readonly record struct Point(int X, int Y);

    private record Box<T>(T Inner);

    private class WithPrivateToDump
    {
        public int Value { get; } = 1;

        // ReSharper disable once UnusedMember.Local
        private string ToDump() => "private";
    }

    private class BaseWithToDump
    {
        public int Value { get; } = 1;

        public virtual object ToDump() => "base";
    }

    private class DerivedWithoutToDump : BaseWithToDump;

    private class DerivedWithOverride : BaseWithToDump
    {
        public override object ToDump() => "derived";
    }

    private class BaseWithPrivateToDump
    {
        public int Value { get; } = 1;

        // ReSharper disable once UnusedMember.Local
        private object ToDump() => "private base";
    }

    private class DerivedFromPrivateToDump : BaseWithPrivateToDump;

    private class WithVoidToDump
    {
        public void ToDump()
        {
        }
    }

    private class WithToDumpTakingAParameter
    {
        public object ToDump(int format) => format;
    }

    private class ThrowingToDump
    {
        public int Value { get; } = 1;

        public object ToDump() => throw new InvalidOperationException("broken");
    }

    private abstract class Animal
    {
        public int Legs { get; } = 4;
    }

    private class Dog : Animal;

    private class Puppy : Dog;

    private class Cat : Animal;

    private interface IFirst;

    private interface ISecond;

    private class BothInterfaces : IFirst, ISecond
    {
        public int Value { get; } = 1;
    }

    private class AnimalWithInterface : Animal, IFirst;
}
