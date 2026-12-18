using System;
using System.Collections.Generic;
using System.Linq;
using O2Html.Dom;
using O2Html.Dom.Elements;
using Xunit;

namespace O2Html.Tests;

public class ValueReplacementTests
{
    [Fact]
    public void AReplacedValueAtTheRootIsShownAsWhatItIsReplacedWith()
    {
        var node = HtmlSerializer.Serialize(new Money(12.5m, "EUR"), MoneyAsText());

        var text = Assert.IsType<TextNode>(node);
        Assert.Equal("12.50 EUR", text.Text);
    }

    [Fact]
    public void AReplacedPropertyIsShownAsTextInItsCell()
    {
        var line = new OrderLine("A-1", new Money(3m, "USD"));

        var cells = TestHtml.Tags(line, "td", MoneyAsText()).ToArray();

        Assert.Equal(2, cells.Length);
        Assert.Equal("3.00 USD", cells[1].Text());
        Assert.Empty(TestHtml.Tags(line, "table", MoneyAsText()).Skip(1));
    }

    [Fact]
    public void ACollectionOfAReplacedTypeHasOneColumn()
    {
        var prices = new[] { new Money(1m, "EUR"), new Money(2m, "EUR") };

        var rows = TestHtml.Tags(prices, "tbody", MoneyAsText()).Single().ChildElements.ToArray();

        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Single(row.ChildElements));
        Assert.Equal("2.00 EUR", rows[1].ChildElements.Single().Text());
        // Only the info header: there is no heading per property.
        Assert.Single(TestHtml.Tags(prices, "th", MoneyAsText()));
    }

    [Fact]
    public void AReplacedItemAmongItemsWithColumnsSpansAllColumns()
    {
        var animals = new Animal[] { new Cat("Tom", 3), new Dog("Rex", 5) };
        var options = new HtmlSerializerOptions
        {
            ValueReplacement = type => type == typeof(Dog) ? o => $"Dog {((Dog)o).Name}" : null
        };

        var rows = TestHtml.Tags(animals, "tbody", options).Single().ChildElements.ToArray();

        Assert.Equal(2, rows[0].ChildElements.Count());
        var dogCell = Assert.Single(rows[1].ChildElements);
        Assert.Equal("2", dogCell.GetAttribute("colspan")?.Value);
        Assert.Equal("Dog Rex", dogCell.Text());
    }

    [Fact]
    public void AValueReplacedWithNullIsShownAsNull()
    {
        var options = new HtmlSerializerOptions { ValueReplacement = type => type == typeof(Money) ? _ => null : null };

        Assert.IsType<Null>(HtmlSerializer.Serialize(new Money(1m, "EUR"), options));
    }

    [Fact]
    public void AFailedReplacementIsShownInPlaceOfTheValueAndTheRestIsStillShown()
    {
        var options = new HtmlSerializerOptions
        {
            ValueReplacement = type => type == typeof(Money)
                ? o => ((Money)o).Amount < 0 ? throw new InvalidOperationException("negative") : $"{((Money)o).Amount}"
                : null
        };
        var prices = new[] { new Money(-1m, "EUR"), new Money(2m, "EUR") };

        var cells = TestHtml.Tags(prices, "td", options).ToArray();

        Assert.Equal(2, cells.Length);
        var failure = Assert.IsType<ValueReplacementFailed>(cells[0].ChildElements.Single());
        Assert.True(failure.HasClass(CssClasses.DefaultValueReplacementFailedCssClass));
        Assert.Equal("Could not get what to show for Money. InvalidOperationException: negative", failure.Text());
        Assert.Equal("2", cells[1].Text());
    }

    [Fact]
    public void HtmlAValueIsReplacedWithIsShownAsItIs()
    {
        var html = new Element("b").AddText("bold");
        var options = new HtmlSerializerOptions { ValueReplacement = type => type == typeof(Money) ? _ => html : null };

        var node = HtmlSerializer.Serialize(new Wrapper(new Money(1m, "EUR")), options);

        Assert.Contains(html, TestHtml.Descendants(node));
    }

    [Fact]
    public void AValueReplacedWithAValueOfTheSameTypeIsShownAsItIs()
    {
        var calls = 0;
        var options = new HtmlSerializerOptions
        {
            ValueReplacement = type => type == typeof(Money)
                ? o =>
                {
                    calls++;
                    return (Money)o with { Currency = "XXX" };
                }
                : null
        };

        var node = HtmlSerializer.Serialize(new Money(1m, "EUR"), options);

        Assert.IsType<Table>(node);
        Assert.Contains(TestHtml.Descendants(node), e => e.Text() == "XXX");
        Assert.Equal(1, calls);
    }

    [Fact]
    public void AReplacementIsReplacedInTurnUpToTheLimit()
    {
        // Hop0 is replaced with Hop1, which is replaced with Hop2, and so on: a new type every time.
        var types = new[]
        {
            typeof(Hop0), typeof(Hop1), typeof(Hop2), typeof(Hop3), typeof(Hop4),
            typeof(Hop5), typeof(Hop6), typeof(Hop7), typeof(Hop8), typeof(Hop9)
        };
        var options = new HtmlSerializerOptions
        {
            ValueReplacement = type =>
            {
                var index = Array.IndexOf(types, type);
                return index < 0 ? null : _ => index + 1 < types.Length ? Activator.CreateInstance(types[index + 1]) : "end";
            }
        };

        var node = HtmlSerializer.Serialize(new Hop0(), options);

        // Hop0 is replaced 8 times, ending at Hop8, which is shown as it is.
        Assert.Equal(HtmlSerializer.MaxReplacements, 8);
        Assert.Contains(TestHtml.Descendants(node), e => e.Text() == nameof(Hop8));
    }

    [Fact]
    public void AChainOfReplacementsEndsAtTheFirstTypeThatIsNotReplaced()
    {
        var options = new HtmlSerializerOptions
        {
            ValueReplacement = type =>
                type == typeof(OrderLine) ? o => ((OrderLine)o).Price :
                type == typeof(Money) ? o => $"{((Money)o).Amount:0.00} {((Money)o).Currency}" :
                null
        };

        var node = HtmlSerializer.Serialize(new OrderLine("A-1", new Money(4m, "EUR")), options);

        Assert.Equal("4.00 EUR", Assert.IsType<TextNode>(node).Text);
    }

    [Fact]
    public void TextAValueIsReplacedWithIsShownAtTheLastDepthLevel()
    {
        var nested = new Wrapper(new Wrapper(new Money(1m, "EUR")));

        var replaced = new HtmlSerializerOptions { MaxDepth = 1, ValueReplacement = MoneyAsText().ValueReplacement };
        var notReplaced = new HtmlSerializerOptions { MaxDepth = 1 };

        Assert.Contains(
            TestHtml.Descendants(HtmlSerializer.Serialize(nested, replaced)),
            e => e.Text() == "1.00 EUR");
        Assert.Contains(
            TestHtml.Descendants(HtmlSerializer.Serialize(nested, notReplaced)),
            e => e is MaxDepthReached);
    }

    [Fact]
    public void AReplacementThatLeadsBackToAValueBeingSerializedIsACyclicReference()
    {
        var parent = new Node2("parent");
        var child = new Node2("child") { Other = parent };
        parent.Other = child;

        // Each node is replaced with something new every time, which leads to the other node.
        var options = new HtmlSerializerOptions
        {
            ReferenceLoopHandling = ReferenceLoopHandling.IgnoreAndSerializeCyclicReference,
            ValueReplacement = type => type == typeof(Node2) ? o => new { ((Node2)o).Name, ((Node2)o).Other } : null
        };

        var node = HtmlSerializer.Serialize(parent, options);

        Assert.Single(TestHtml.Descendants(node), e => e is CyclicReference);
    }

    [Fact]
    public void TextAValueBeingSerializedIsReplacedWithIsShown()
    {
        var parent = new Node2("parent");
        parent.Other = parent;

        var options = new HtmlSerializerOptions
        {
            ReferenceLoopHandling = ReferenceLoopHandling.IgnoreAndSerializeCyclicReference,
            ValueReplacement = type => type == typeof(Node2) ? o => ((Node2)o).Name : null
        };

        Assert.Equal("parent", Assert.IsType<TextNode>(HtmlSerializer.Serialize(parent, options)).Text);
    }

    [Fact]
    public void TheCellOfAValueReplacedWithANumberIsMarkedNumeric()
    {
        var options = new HtmlSerializerOptions
        {
            ValueReplacement = type => type == typeof(Money) ? o => ((Money)o).Amount : null
        };

        var cells = TestHtml.Tags(new[] { new Money(-2m, "EUR") }, "td", options).ToArray();

        var cell = Assert.Single(cells);
        Assert.True(cell.HasClass(CssClasses.DefaultNumericCssClass));
        Assert.True(cell.HasClass(CssClasses.DefaultNegativeCssClass));
        // The title names the type of the value, which the cell no longer shows.
        Assert.Equal(typeof(Money).FullName!.Replace('+', '.'), cell.GetAttribute("title")?.Value);
    }

    [Fact]
    public void TheKeyOfAGroupingIsShownAsWhatItIsReplacedWith()
    {
        var groups = new[] { new OrderLine("A-1", new Money(1m, "EUR")) }.GroupBy(l => l.Price).ToArray();

        var header = TestHtml.Tags(groups[0], "th", MoneyAsText()).First();

        Assert.StartsWith("Key = 1.00 EUR", header.Text());
    }

    [Fact]
    public void TheReplacementOfATypeIsLookedUpOncePerSerializer()
    {
        var lookups = new List<Type>();
        var options = new HtmlSerializerOptions
        {
            ValueReplacement = type =>
            {
                lookups.Add(type);
                return null;
            }
        };

        HtmlSerializer.Serialize(new[] { new Money(1m, "EUR"), new Money(2m, "EUR") }, options);

        Assert.Equal(1, lookups.Count(t => t == typeof(Money)));
    }

    [Fact]
    public void WithoutAReplacementOptionNothingIsReplaced()
    {
        Assert.IsType<Table>(HtmlSerializer.Serialize(new Money(1m, "EUR")));
    }

    private static HtmlSerializerOptions MoneyAsText() => new()
    {
        ValueReplacement = type => type == typeof(Money) ? o => $"{((Money)o).Amount:0.00} {((Money)o).Currency}" : null
    };

    private record Money(decimal Amount, string Currency);

    private record OrderLine(string Sku, Money Price);

    private record Wrapper(object Inner);

    private abstract record Animal(string Name, int Age);

    private record Cat(string Name, int Age) : Animal(Name, Age);

    private record Dog(string Name, int Age) : Animal(Name, Age);

    private class Node2
    {
        public Node2(string name) => Name = name;

        public string Name { get; }
        public Node2? Other { get; set; }
    }

    private class Hop0 { }
    private class Hop1 { }
    private class Hop2 { }
    private class Hop3 { }
    private class Hop4 { }
    private class Hop5 { }
    private class Hop6 { }
    private class Hop7 { }
    private class Hop8 { }
    private class Hop9 { }
}
