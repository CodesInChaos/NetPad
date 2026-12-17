using System.Collections;
using Dumpy.Console;
using Dumpy.Console.Converters;
using Dumpy.Console.Widgets;
using HtmlSerializer = O2Html.HtmlSerializer;
using ValueReplacementFailed = O2Html.Dom.Elements.ValueReplacementFailed;
using TypeUtil = Dumpy.Utils.TypeUtil;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace NetPad.Presentation.Console;

/// <summary>
/// Writes a value of a type that <see cref="DumpRules"/> has a rule for as what the rule returns.
/// </summary>
/// <remarks>
/// The console dumper picks the converter of a property or of the items of a collection by the type they are
/// declared as, so the rule of a type a value is only at run time is not used there.
/// </remarks>
/// <param name="withoutRules">
/// Options that give a type's own converter, for a value that is shown as itself though its type has a rule.
/// </param>
internal class DumpRulesConsoleConverter(ConsoleDumpOptions withoutRules) : ConsoleConverter<object>
{
    private static readonly Func<Type, Func<object, object?>?> _getReplacement = DumpRules.GetReplacement;

    public override bool CanConvert(Type typeToConvert) => DumpRules.GetReplacement(typeToConvert) != null;

    public override IRenderable Convert(object? value, Type targetType, ConsoleDumpOptions options)
    {
        if (value == null)
        {
            return NullWidget.New(options);
        }

        if (HtmlSerializer.TryReplace(value, _getReplacement, out var replacement, out var failure) && failure != null)
        {
            return new Text(ValueReplacementFailed.GetMessage(value.GetType(), failure), new Style(Color.Red));
        }

        if (replacement == null)
        {
            return NullWidget.New(options);
        }

        var replacementType = replacement.GetType();

        var converter = options.GetConverter(replacementType);

        // The type has a rule, which led back here: the replacement is shown as itself.
        if (converter is DumpRulesConsoleConverter)
        {
            converter = withoutRules.GetConverter(replacementType);
        }

        // What the value is shown as takes its place, at its depth: the value was already counted as a level deeper,
        // so dumping the replacement anew would count another.
        return converter.ConvertInner(replacement, replacementType, options);
    }
}

/// <summary>
/// Writes a collection whose items are of a type that <see cref="DumpRules"/> has a rule for with one column, as
/// what the rule returns for an item is not known before it is read.
/// </summary>
/// <param name="withoutRules">Options that give a type's own converter.</param>
internal class DumpRulesCollectionConsoleConverter(ConsoleDumpOptions withoutRules) : ConsoleConverter<IEnumerable>
{
    public override bool CanConvert(Type typeToConvert)
    {
        // Only a collection the console dumper would lay out in columns of the type its items are declared as. Its
        // other layouts, such as a grid for a two-dimensional array, convert each item on its own.
        return TypeUtil.GetCollectionElementType(typeToConvert) is { } elementType
               && DumpRules.GetReplacement(elementType) != null
               && withoutRules.GetConverter(typeToConvert).GetType() is { IsGenericType: true } converterType
               && converterType.GetGenericTypeDefinition() == typeof(EnumerableDefaultConsoleConverter<>);
    }

    public override IRenderable Convert(IEnumerable? value, Type targetType, ConsoleDumpOptions options)
    {
        if (value == null)
        {
            return NullWidget.New(options);
        }

        var elementType = TypeUtil.GetCollectionElementType(targetType) ?? typeof(object);

        var table = new Table
        {
            ShowHeaders = options.Tables.ShowHeaders,
            ShowRowSeparators = options.Tables.ShowRowSeparators,
            Expand = options.Tables.Expand,
            Border = options.Styles.TableBorderType,
            BorderStyle = options.Styles.Border,
        };

        table.AddColumn("");

        int rowCount = 0;
        bool truncated = false;

        foreach (var item in value)
        {
            if (rowCount >= options.MaxCollectionItems)
            {
                truncated = true;
                break;
            }

            rowCount++;
            table.AddRow(item.DumpToRenderable(item?.GetType() ?? elementType, options));
        }

        table.Title = options.Tables.ShowTitles
            ? new TableTitle(Markup.Escape(TypeUtil.GetName(targetType)), options.Styles.TableTitleText)
            : null;
        table.Columns[0].Header($"{(truncated ? "First " : "")}{rowCount} items");

        return table;
    }
}
