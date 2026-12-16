using O2Html;
using O2Html.Common;
using O2Html.Dom;
using O2Html.Dom.Elements;

namespace NetPad.Presentation.Html;

/// <summary>
/// Converts a <see cref="DumpContainer"/> to an element that holds the container's current content and
/// carries what is needed to find that element again when the container changes.
/// </summary>
public class DumpContainerHtmlConverter : HtmlConverter
{
    public const string CssClass = "script-dump-container";
    public const string IdAttribute = "data-container-id";
    public const string VersionAttribute = "data-container-version";

    public override bool CanConvert(Type type)
    {
        return typeof(DumpContainer).IsAssignableFrom(type);
    }

    public override Node WriteHtml<T>(T obj, Type type, SerializationScope serializationScope, HtmlSerializer htmlSerializer)
    {
        if (obj is not DumpContainer container)
            throw new Exception($"Expected an object of type {typeof(DumpContainer).FullName}, got {obj?.GetType().FullName}");

        var snapshot = container.TakeSnapshotForOutput();

        var element = new Element("div")
            .AddClass(CssClass)
            .SetAttribute(IdAttribute, container.Id)
            .SetAttribute(VersionAttribute, snapshot.Version.ToString());

        if (!string.IsNullOrWhiteSpace(snapshot.Style))
        {
            element.SetAttribute("style", EscapeAttributeValue(snapshot.Style));
        }

        foreach (var item in snapshot.Items)
        {
            element.AddChild(HtmlPresenter.SerializeToElement(
                item,
                options: null,
                isError: false,
                serialize: () => htmlSerializer.Serialize(item, item.GetType(), serializationScope)));
        }

        element.AddChild(TextNode.RawText(EndMarker(container.Id)));

        return element;
    }

    /// <summary>
    /// A comment that ends the content of a container's element. It tells where that content ends in
    /// HTML that is not parsed, whatever the content is, see <see cref="DumpContainerHtmlUpdates"/>.
    /// </summary>
    internal static string EndMarker(string containerId) => $"<!--/{CssClass}:{containerId}-->";

    public override void WriteHtmlWithinTableRow<T>(TableRow tr, T obj, Type type, SerializationScope serializationScope, HtmlSerializer htmlSerializer)
    {
        htmlSerializer.AddAndGetValueCell(tr, obj).AddChild(WriteHtml(obj, type, serializationScope, htmlSerializer));
    }

    /// <summary>
    /// Attribute values are written as they are, so a quote in one would end the attribute early.
    /// </summary>
    internal static string EscapeAttributeValue(string value)
    {
        return value
            .Replace("&", HtmlConsts.HtmlAmpersand)
            .Replace("\"", HtmlConsts.HtmlQuote);
    }
}

/// <summary>
/// Converts a collection of <see cref="DumpContainer"/> objects to a table with a container per row.
/// </summary>
public class DumpContainerCollectionHtmlConverter : SingleCellItemCollectionConverter<DumpContainer>;
