using O2Html.Dom;
using O2Html.Dom.Elements;

namespace O2Html;

/// <summary>
/// The table of a collection that is still being serialized. It gives access to the rows added so far,
/// so they can be shown before the collection has been read to its end.
/// </summary>
public sealed class CollectionProgress
{
    private readonly TextNode _itemCount;

    internal CollectionProgress(Table table, TextNode itemCount)
    {
        Table = table;
        _itemCount = itemCount;
    }

    /// <summary>
    /// The lock the serializer holds whenever it changes <see cref="Table"/>. Hold it to read the table
    /// from a thread other than the one serializing.
    /// </summary>
    public object SyncRoot { get; } = new object();

    /// <summary>
    /// The collection's table. It has its headers from the start, and gains a row for each item read.
    /// </summary>
    public Table Table { get; }

    /// <summary>
    /// The HTML of the item count in the table's header, which counts the items read so far.
    /// </summary>
    public string ItemCountHtml => _itemCount.ToHtml();

    internal void SetItemCount(int count, bool truncated)
    {
        _itemCount.SetText(HtmlExtensions.ItemCountText(count, "items", truncated));
    }
}
