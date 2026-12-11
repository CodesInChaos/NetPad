using System.Runtime.InteropServices;
using System.Text;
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
    Action<HtmlPart> onPart)
{
    private CollectionProgress? _collection;
    private Timer? _timer;
    private int _rowsHandedOver;
    private int _partsHandedOver;
    private bool _ended;

    public void Serialize()
    {
        bool isError = output is Exception;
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

        bool handedOverInParts = false;

        if (_collection != null)
        {
            lock (_collection.SyncRoot)
            {
                _ended = true;

                if (_partsHandedOver > 0)
                {
                    HandOverRows(isLast: true);
                    handedOverInParts = true;
                }
            }
        }

        if (handedOverInParts)
        {
            if (failure != null)
            {
                // The rows read before the failure are already showing, so the failure follows them
                // instead of replacing them.
                var failureOptions = options with { Title = null, AppendNewLineToAllTextOutput = true };
                var failureGroup = HtmlPresenter.WrapInGroup(
                    HtmlPresenter.SerializeFailure(failure), output, failureOptions, isError: true);

                onPart(new HtmlPart(failureGroup.ToHtml(), 0, true, null));
            }

            return;
        }

        if (failure != null)
        {
            node = HtmlPresenter.SerializeFailure(failure);
            isError = true;
        }

        onPart(new HtmlPart(HtmlPresenter.WrapInGroup(node!, output, options, isError).ToHtml(), 0, true, null));
    }

    private void OnRootCollectionStarted(CollectionProgress collection)
    {
        _collection = collection;

        // The timer fires once and is set again after each part, so that parts never overlap. It is started
        // only after it is assigned, because its callback uses it.
        _timer = new Timer(_ => OnTimerElapsed(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer.Change(partInterval, Timeout.InfiniteTimeSpan);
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

            _timer!.Change(partInterval, Timeout.InfiniteTimeSpan);
        }
        catch
        {
            // An exception here would take down the process. Rows that could not be handed over now are
            // handed over when the collection ends.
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
            html = HtmlPresenter.WrapInGroup(collection.Table, output, options, isError: false).ToHtml();
        }
        else
        {
            var buffer = new List<byte>();

            for (int i = _rowsHandedOver; i < rows.Count; i++)
            {
                rows[i].ToHtml(buffer);
            }

            html = Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(buffer));
        }

        onPart(new HtmlPart(html, _partsHandedOver, isLast, collection.ItemCountHtml));

        _rowsHandedOver = rows.Count;
        _partsHandedOver++;
    }
}
