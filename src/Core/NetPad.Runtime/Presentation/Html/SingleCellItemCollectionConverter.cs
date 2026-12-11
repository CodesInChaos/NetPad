using System.Collections;
using O2Html;
using O2Html.Common;
using O2Html.Converters;
using O2Html.Dom;
using O2Html.Dom.Elements;

namespace NetPad.Presentation.Html;

/// <summary>
/// Converts a collection whose items are each written to a single cell, instead of to a cell per
/// property under a heading per property.
/// </summary>
/// <typeparam name="TItem">The type of the items of the collections this converts.</typeparam>
public abstract class SingleCellItemCollectionConverter<TItem> : CollectionHtmlConverter
{
    public override bool CanConvert(Type type)
    {
        if (!typeof(IEnumerable).IsAssignableFrom(type))
        {
            return false;
        }

        var itemType = HtmlSerializer.GetCollectionElementType(type);

        return typeof(TItem).IsAssignableFrom(itemType);
    }

    protected override (Node node, int? collectionLength) Convert<T>(T obj, Type type, SerializationScope serializationScope, HtmlSerializer htmlSerializer)
    {
        var enumerable = ToEnumerable(obj);

        var table = new Table();

        var enumerationResult = Enumerate.Max(enumerable, htmlSerializer.SerializerOptions.MaxCollectionSerializeLength, (item, _) =>
        {
            var tr = table.Body.AddAndGetRow();

            htmlSerializer.SerializeWithinTableRow(tr, item, item?.GetType() ?? typeof(TItem), serializationScope);

            if (!tr.Children.Any()) table.Body.RemoveChild(tr);
        });

        string headerRowText = GetHeaderRowText(enumerable, type);

        table.Head
            .AddAndGetHeading(headerRowText)
            .AddItemCount(htmlSerializer, enumerationResult.ItemsProcessed, "items", enumerationResult.CollectionLengthExceedsMax);

        table.Head.ChildElements.Single()
            .AddClass(htmlSerializer.SerializerOptions.CssClasses.TableInfoHeader)
            .SetTitle(TypeNames.GetReadableName(type, withNamespace: true));

        return (table, enumerationResult.ItemsProcessed);
    }
}
