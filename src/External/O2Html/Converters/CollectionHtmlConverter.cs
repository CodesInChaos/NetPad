using System;
using System.Collections;
using System.Linq;
using O2Html.Common;
using O2Html.Dom;
using O2Html.Dom.Elements;

namespace O2Html.Converters;

public class CollectionHtmlConverter : HtmlConverter
{
    public override bool CanConvert(Type type)
    {
        return HtmlSerializer.GetTypeCategory(type) == TypeCategory.Collection;
    }

    public override Node WriteHtml<T>(
        T obj,
        Type type,
        SerializationScope serializationScope,
        HtmlSerializer htmlSerializer)
    {
        var result = Convert(obj, type, serializationScope, htmlSerializer);

        if (result.collectionLength == 0 && serializationScope.Depth > 0 && htmlSerializer.SerializerOptions.DoNotSerializeNonRootEmptyCollections)
        {
            return new EmptyCollection(type).AddClass(htmlSerializer.SerializerOptions.CssClasses.EmptyCollection);
        }

        return result.node;
    }

    public override void WriteHtmlWithinTableRow<T>(
        TableRow tr,
        T obj,
        Type type,
        SerializationScope serializationScope,
        HtmlSerializer htmlSerializer)
    {
        var td = htmlSerializer.AddAndGetValueCell(tr, obj);

        var result = Convert(obj, type, serializationScope, htmlSerializer);

        if (result.collectionLength == 0 && serializationScope.Depth > 0 && htmlSerializer.SerializerOptions.DoNotSerializeNonRootEmptyCollections)
        {
            td.AddChild(new EmptyCollection(type).AddClass(htmlSerializer.SerializerOptions.CssClasses.EmptyCollection));
        }
        else
        {
            td.AddChild(result.node);
        }
    }

    protected virtual (Node node, int? collectionLength) Convert<T>(T obj, Type type, SerializationScope serializationScope, HtmlSerializer htmlSerializer)
    {
        Type elementType = HtmlSerializer.GetCollectionElementType(type) ?? typeof(object);
        var enumerable = ToEnumerable(obj);

        var table = new Table();

        // The headers don't depend on the items, and are added first so that the table is complete
        // while the items are being read.
        string headerRowText = GetHeaderRowText(enumerable, type, htmlSerializer);
        Element infoHeader;
        var columnCount = 1;

        // Items of a type that is replaced are each shown in a single cell, as what they are replaced with is not
        // known before they are read.
        if (HtmlSerializer.GetTypeCategory(elementType) == TypeCategory.SingleObject && !htmlSerializer.HasReplacement(elementType))
        {
            var properties = HtmlSerializer.GetReadableProperties(elementType);
            columnCount = Math.Max(properties.Length, 1);

            if (properties.Any())
            {
                foreach (var property in properties)
                {
                    table.Head
                        .AddAndGetHeading(property.Name, property.PropertyType.GetReadableName(true))
                        .AddClass(htmlSerializer.SerializerOptions.CssClasses.PropertyName);
                }

                table.Head.ChildElements.Single().AddClass(htmlSerializer.SerializerOptions.CssClasses.TableDataHeader);
            }

            var infoHeaderRow = table.Head.InsertAndGetChild(0, new Element("tr"));

            infoHeader = infoHeaderRow
                .AddClass(htmlSerializer.SerializerOptions.CssClasses.TableInfoHeader)
                .SetTitle(type.GetReadableName(true))
                .AddAndGetElement("th")
                .SetAttribute("colspan", properties.Length.ToString())
                .AddEscapedText(headerRowText);
        }
        else
        {
            infoHeader = table.Head.AddAndGetHeading(headerRowText);

            table.Head.ChildElements.Single()
                .AddClass(htmlSerializer.SerializerOptions.CssClasses.TableInfoHeader)
                .SetTitle(type.GetReadableName(true));
        }

        var enumerationResult = AddRows(table, infoHeader, enumerable, _ => elementType, serializationScope, htmlSerializer, columnCount);

        return (table, enumerationResult.ItemsProcessed);
    }

    /// <summary>
    /// Reads a collection into a table, one row per item, and adds the number of items read to the
    /// table's info header.
    /// </summary>
    /// <param name="table">The table to add rows to.</param>
    /// <param name="infoHeader">The info header element to add the item count to.</param>
    /// <param name="enumerable">The collection to read.</param>
    /// <param name="getItemType">Gets the type to serialize an item as.</param>
    /// <param name="serializationScope"></param>
    /// <param name="htmlSerializer"></param>
    /// <param name="columnCount">
    /// The number of columns of the table. An item shown in a single cell, such as a null or an item that is
    /// replaced, spans them all.
    /// </param>
    protected EnumerationResult AddRows(
        Table table,
        Element infoHeader,
        IEnumerable enumerable,
        Func<object?, Type> getItemType,
        SerializationScope serializationScope,
        HtmlSerializer htmlSerializer,
        int columnCount = 1)
    {
        var max = htmlSerializer.SerializerOptions.MaxCollectionSerializeLength;
        var colspan = columnCount > 1 ? columnCount.ToString() : null;
        var rootCollectionStarted = serializationScope.Depth == 0 ? htmlSerializer.RootCollectionStarted : null;
        CollectionProgress? progress = null;

        if (rootCollectionStarted != null)
        {
            // Someone is following this collection. The item count is there from the start and kept current,
            // and the table is only changed under a lock, so that the follower can read the table while an
            // item is being awaited.
            progress = new CollectionProgress(table, infoHeader.AddAndGetItemCount(htmlSerializer, 0, "items", false));
            rootCollectionStarted(progress);
        }

        var enumerationResult = Enumerate.Max(enumerable, max, (item, index) =>
        {
            // The row joins the table only once the item is serialized, so that the table never holds a
            // row that is half done, even if serializing the item fails.
            var tr = new TableRow();

            htmlSerializer.SerializeWithinTableRow(tr, item, getItemType(item), serializationScope);

            if (colspan != null && tr.Children.Count == 1 && tr.Children[0] is Element onlyCell)
            {
                onlyCell.SetAttribute("colspan", colspan);
            }

            if (progress == null)
            {
                AddRow(tr);
                return;
            }

            // Serializing an item can take a while, so the lock is only held to add the finished row.
            lock (progress.SyncRoot)
            {
                AddRow(tr);
                progress.SetItemCount(index + 1, false);
            }
        });

        int count = enumerationResult.ItemsProcessed;
        bool truncated = enumerationResult.CollectionLengthExceedsMax;

        if (progress == null)
        {
            infoHeader.AddItemCount(htmlSerializer, count, "items", truncated);
        }
        else
        {
            lock (progress.SyncRoot)
            {
                progress.SetItemCount(count, truncated);
            }
        }

        return enumerationResult;

        void AddRow(TableRow tr)
        {
            if (tr.Children.Any()) table.Body.AddChild(tr);
        }
    }

    /// <param name="collection">The collection.</param>
    /// <param name="collectionType">The type of the collection.</param>
    /// <param name="htmlSerializer">
    /// The serializer, which says what the key of a grouping is shown as if its type is replaced.
    /// </param>
    protected string GetHeaderRowText(IEnumerable collection, Type collectionType, HtmlSerializer htmlSerializer)
    {
        string headerRowText = "";

        var collectionTypeName = collectionType.GetReadableName();

        var groupingInterface = FindGroupingInterface(collectionType);

        if (groupingInterface != null)
        {
            // TODO This needs to be simplified
            var keyProp = groupingInterface.GetProperty(nameof(IGrouping<object, object>.Key));
            if (keyProp != null)
            {
                object? keyValue = keyProp.GetValue(collection);

                if (keyValue != null)
                {
                    keyValue = htmlSerializer.GetReplacementOrSelf(keyValue);
                }

                string? keyValueStr = null;

                if (keyValue != null)
                {
                    var keyValueType = keyValue.GetType();
                    var typeCategory = HtmlSerializer.GetTypeCategory(keyValueType);

                    if (typeCategory == TypeCategory.DotNetTypeWithStringRepresentation)
                    {
                        keyValueStr = keyValue.ToString();
                    }
                    else if (typeCategory == TypeCategory.Collection)
                    {
                        keyValueStr = keyValue.GetType().GetReadableName();
                    }
                    else if (typeCategory == TypeCategory.SingleObject)
                    {
                        var properties = HtmlSerializer.GetReadableProperties(keyValueType);
                        keyValueStr += "{";
                        for (var iProp = 0; iProp < properties.Length; iProp++)
                        {
                            var property = properties[iProp];
                            var propValue = property.GetValue(keyValue);
                            string? propValueStr = null;
                            if (propValue != null)
                            {
                                var propValueTypeCategory = HtmlSerializer.GetTypeCategory(property.PropertyType);
                                propValueStr = propValueTypeCategory == TypeCategory.DotNetTypeWithStringRepresentation
                                    ? propValue.ToString()
                                    : property.PropertyType.GetReadableName();
                            }

                            propValueStr ??= "(null)";

                            if (iProp > 0) keyValueStr += ", ";
                            keyValueStr += $"{property.Name}: {propValueStr}";
                        }

                        keyValueStr += "}";
                    }
                }

                keyValueStr = keyValueStr == null
                    ? "(null)"
                    : keyValueStr.Length <= 50
                        ? keyValueStr
                        : keyValueStr.Substring(0, 50);

                headerRowText += $"Key = {keyValueStr}    ";
            }
        }

        headerRowText += collectionTypeName;

        return headerRowText;
    }

    private static Type? FindGroupingInterface(Type type)
    {
        if (IsGrouping(type))
        {
            return type;
        }

        return type.GetInterfaces().FirstOrDefault(IsGrouping);

        static bool IsGrouping(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IGrouping<,>);
    }

    protected IEnumerable ToEnumerable<T>(T obj)
    {
        return obj as IEnumerable ??
               throw new HtmlSerializationException($"Value of type {obj!.GetType()} is not an {nameof(IEnumerable)}.");
    }
}
