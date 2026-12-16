using O2Html;
using O2Html.Dom;

namespace NetPad.Presentation.Html;

/// <summary>
/// Serializes a single output to HTML, handing it over in parts if it is a collection that takes a while
/// to read. See <see cref="HtmlPresenter.SerializeInParts"/>.
/// </summary>
internal sealed class HtmlPartSerializer(
    object? output,
    DumpOptions options,
    TimeSpan partInterval,
    Action<string, ScriptOutputPart?> onPart)
{
    /// <summary>
    /// Marks the table of an output that is being handed over in parts, and holds the id of its parts.
    /// </summary>
    internal const string DumpIdAttribute = "data-dump-id";

    // A timer cannot wait for longer than this. Such an interval never passes anyway.
    private static readonly TimeSpan _longestPartInterval = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly TimeSpan _partInterval =
        partInterval > _longestPartInterval ? _longestPartInterval : partInterval;

    private CollectionProgress? _collection;
    private Timer? _timer;
    private string? _dumpId;
    private int _rowsHandedOver;
    private int _partsHandedOver;
    private bool _ended;

    public string? Serialize()
    {
        Node? node = null;
        Exception? failure = null;

        try
        {
            node = HtmlPresenter.SerializeToNode(output, options, OnRootCollectionStarted);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _timer?.Dispose();
        }

        if (HandOverLastPart())
        {
            // The rows read before a failure are already showing, so the failure follows them instead of
            // replacing them.
            return failure == null
                ? null
                : HtmlPresenter.WrapFailure(
                    failure, output, options with { Title = null, AppendNewLineToAllTextOutput = true }).ToHtml();
        }

        var whole = failure == null
            ? HtmlPresenter.WrapInGroup(node!, output, options, isError: false)
            : HtmlPresenter.WrapFailure(failure, output, options);

        onPart(whole.ToHtml(), null);
        return null;
    }

    private void OnRootCollectionStarted(CollectionProgress collection)
    {
        _collection = collection;

        // The timer fires once and is set again after each part, so that parts never overlap. It is started
        // only after it is assigned, because its callback uses it.
        _timer = new Timer(_ => OnTimerElapsed(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer.Change(_partInterval, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Runs on a timer thread while the serializing thread reads the collection. It only reads the rows
    /// already serialized, never the objects being dumped.
    /// </summary>
    private void OnTimerElapsed()
    {
        try
        {
            lock (_collection!.SyncRoot)
            {
                if (_ended)
                {
                    return;
                }

                if (_collection.Table.Body.Children.Count > _rowsHandedOver)
                {
                    HandOverRows(isLast: false);
                }
            }

            _timer!.Change(_partInterval, Timeout.InfiniteTimeSpan);
        }
        catch
        {
            // An exception here would take down the process. Rows that could not be handed over now are
            // handed over when the collection ends.
        }
    }

    /// <summary>
    /// Ends the output if it was handed over in parts, by handing over its last part.
    /// </summary>
    /// <returns>Whether the output was handed over in parts.</returns>
    private bool HandOverLastPart()
    {
        if (_collection == null)
        {
            return false;
        }

        lock (_collection.SyncRoot)
        {
            _ended = true;

            if (_partsHandedOver == 0)
            {
                return false;
            }

            HandOverRows(isLast: true);
            return true;
        }
    }

    /// <summary>
    /// Hands over the rows added since the last part. The caller must hold the collection's lock.
    /// </summary>
    private void HandOverRows(bool isLast)
    {
        var collection = _collection!;
        var rows = collection.Table.Body.Children;
        string html;

        if (_partsHandedOver == 0)
        {
            // Only the HTML of the first part carries the mark. The table itself stays unmarked, in case
            // this part cannot be handed over and the output ends up being handed over whole.
            _dumpId ??= Guid.NewGuid().ToString("N");
            collection.Table.SetAttribute(DumpIdAttribute, _dumpId);
            html = HtmlPresenter.WrapInGroup(collection.Table, output, options, isError: false).ToHtml();
            collection.Table.DeleteAndGetAttribute(DumpIdAttribute);
        }
        else
        {
            html = string.Concat(rows.Skip(_rowsHandedOver).Select(row => row.ToHtml()));
        }

        onPart(html, new ScriptOutputPart(_dumpId!, _partsHandedOver, isLast, collection.ItemCountHtml));

        _rowsHandedOver = rows.Count;
        _partsHandedOver++;
    }
}
