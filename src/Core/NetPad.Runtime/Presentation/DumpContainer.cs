using System.Runtime.ExceptionServices;

namespace NetPad.Presentation;

/// <summary>
/// A placeholder in the results console whose content can be changed after it has been dumped.
/// <para>
/// Dump the container once, then set <see cref="Content"/> as often as needed. The output is updated in
/// place instead of being added to the end of the results:
/// </para>
/// <code>
/// var progress = new DumpContainer().Dump("Progress");
///
/// for (int i = 1; i &lt;= 100; i++)
/// {
///     progress.Content = $"Processed {i} of 100";
///     await Task.Delay(50);
/// }
/// </code>
/// <para>
/// A container can be dumped on its own or as part of another object, for example as a property value
/// or an item of a collection.
/// </para>
/// </summary>
/// <remarks>
/// Outputs that cannot change what they have already written (the console, JSON and HTML document outputs
/// of the CLI) write each update as new output instead. The console and JSON outputs do so only for a
/// container that was dumped on its own; one that is part of another object is written as the content
/// it had at that moment.
/// </remarks>
public class DumpContainer
{
    // Guards the fields below. It is never held while calling out of this class.
    private readonly object _stateLock = new();

    // The updates that are still to be written to the sink, in the order of their versions.
    private readonly LinkedList<QueuedUpdate> _updatesToWrite = [];

    // Whether the updates are being written, or are about to be on a thread pool thread. Only one thread
    // writes at a time, so that the updates are written in order.
    private bool _writingUpdates;

    // The thread that is writing the updates, or 0 while they wait for a thread pool thread, and the
    // version of the last update that thread made.
    private int _writerThreadId;
    private long _lastVersionOfWriter;

    // The containers whose content the current thread is in the middle of writing, see WriteContent().
    [ThreadStatic] private static HashSet<DumpContainer>? _contentBeingWritten;

    private readonly List<object> _items = [];
    private string? _style;
    private long _version;
    private bool _dumped;

    /// <summary>
    /// Creates an empty container.
    /// </summary>
    public DumpContainer()
    {
    }

    /// <summary>
    /// Creates a container that starts with the given content.
    /// </summary>
    /// <param name="initialContent">The content to show. A null value leaves the container empty.</param>
    public DumpContainer(object? initialContent)
    {
        if (initialContent != null)
        {
            _items.Add(initialContent);
        }
    }

    /// <summary>
    /// Identifies this container in the output it was dumped to.
    /// </summary>
    internal string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// The content shown in the container. Setting it replaces whatever the container shows, and setting it
    /// to null empties the container. If content was appended, this is the content that was appended last.
    /// </summary>
    public object? Content
    {
        get
        {
            lock (_stateLock)
            {
                return _items.Count == 0 ? null : _items[^1];
            }
        }
        set => UpdateContent(value);
    }

    /// <summary>
    /// CSS declarations applied to the container, for example <c>"color: green; font-weight: bold"</c>.
    /// </summary>
    public string? Style
    {
        get
        {
            lock (_stateLock)
            {
                return _style;
            }
        }
        set
        {
            Change(() =>
            {
                if (_style == value)
                {
                    return null;
                }

                _style = value;
                return NextUpdate(DumpContainerUpdateMode.Style, []);
            });
        }
    }

    /// <summary>
    /// Changes the content of the container.
    /// </summary>
    /// <param name="newContent">The content to show. A null value shows nothing.</param>
    /// <param name="appendToExisting">
    /// If true, the new content is added below what the container already shows instead of replacing it.
    /// </param>
    public void UpdateContent(object? newContent, bool appendToExisting = false)
    {
        Change(() =>
        {
            if (appendToExisting)
            {
                if (newContent == null)
                {
                    return null;
                }

                _items.Add(newContent);
                return NextUpdate(DumpContainerUpdateMode.Append, [newContent]);
            }

            _items.Clear();

            if (newContent != null)
            {
                _items.Add(newContent);
            }

            return NextUpdate(DumpContainerUpdateMode.Replace, _items.ToArray());
        });
    }

    /// <summary>
    /// Adds content below what the container already shows.
    /// </summary>
    /// <param name="content">The content to add. A null value adds nothing.</param>
    public void AppendContent(object? content) => UpdateContent(content, appendToExisting: true);

    /// <summary>
    /// Empties the container.
    /// </summary>
    public void ClearContent() => UpdateContent(null);

    /// <summary>
    /// Dumps the current content again. Use it after changing an object the container already shows.
    /// </summary>
    public void Refresh()
    {
        Change(() => NextUpdate(DumpContainerUpdateMode.Replace, _items.ToArray()));
    }

    /// <summary>
    /// Captures what the container shows right now so it can be written to an output. Changes made after
    /// this call are sent to that output as updates.
    /// </summary>
    internal DumpContainerSnapshot TakeSnapshotForOutput()
    {
        lock (_stateLock)
        {
            _dumped = true;
            return new DumpContainerSnapshot(_version, _items.ToArray(), _style);
        }
    }

    /// <summary>
    /// Has <paramref name="write"/> write what the container shows right now, for an output that has no
    /// representation for the container itself and writes its content in its place.
    /// </summary>
    /// <param name="write">
    /// Writes the content it is given. A container that contains itself would be written without end, so
    /// it is given no content when the current thread is already writing the content of this container.
    /// </param>
    /// <param name="updatesFollow">
    /// If true, changes made to the container after this call are sent to the output as updates.
    /// </param>
    internal void WriteContent(Action<IReadOnlyList<object>> write, bool updatesFollow)
    {
        _contentBeingWritten ??= [];

        if (!_contentBeingWritten.Add(this))
        {
            write([]);
            return;
        }

        try
        {
            IReadOnlyList<object> items;

            if (updatesFollow)
            {
                items = TakeSnapshotForOutput().Items;
            }
            else
            {
                lock (_stateLock)
                {
                    items = _items.ToArray();
                }
            }

            write(items);
        }
        finally
        {
            _contentBeingWritten.Remove(this);
        }
    }

    /// <summary>
    /// Makes a change to the container and has the update it results in, if any, written to the sink.
    /// Updates are written one at a time, in the order of their versions.
    /// </summary>
    /// <param name="change">Changes the fields. It is called while holding the state lock.</param>
    private void Change(Func<DumpContainerUpdate?> change)
    {
        var threadId = Environment.CurrentManagedThreadId;
        var updatesInPlace = DumpExtension.Sink.UpdatesContainersInPlace;

        lock (_stateLock)
        {
            var update = change();

            if (update == null)
            {
                return;
            }

            if (updatesInPlace)
            {
                // An update that is replaced before it is written does not need to be written: a
                // replacement makes every update before it pointless, and since every update carries
                // the style, so does any update for an earlier change of style.
                if (update.Mode == DumpContainerUpdateMode.Replace)
                {
                    _updatesToWrite.Clear();
                }
                else if (_updatesToWrite.Last?.Value.Update.Mode == DumpContainerUpdateMode.Style)
                {
                    _updatesToWrite.RemoveLast();
                }
            }

            _updatesToWrite.AddLast(new QueuedUpdate(update, threadId));

            if (_writingUpdates)
            {
                // The writer writes this update after the ones before it. No call waits for another
                // one: writing an update serializes its content, which runs code of the objects in it,
                // and that code can change this container from this thread or from one this thread
                // waits for.
                if (_writerThreadId == threadId)
                {
                    _lastVersionOfWriter = update.Version;
                }

                return;
            }

            _writingUpdates = true;
            _writerThreadId = threadId;
            _lastVersionOfWriter = update.Version;
        }

        WriteUpdates(forCaller: true);
    }

    /// <summary>
    /// Writes the queued updates to the sink.
    /// </summary>
    /// <param name="forCaller">
    /// If true, this is a call that changed the container. It writes up to the last update its thread
    /// made and leaves the ones other threads queued after that to a thread pool thread, so that it does
    /// not keep writing for as long as other threads keep changing the container. A failure to write an
    /// update its thread made is thrown.
    /// </param>
    private void WriteUpdates(bool forCaller)
    {
        var threadId = Environment.CurrentManagedThreadId;
        var handOff = false;
        Exception? failure = null;

        while (true)
        {
            QueuedUpdate next;

            lock (_stateLock)
            {
                if (_updatesToWrite.First == null)
                {
                    _writingUpdates = false;
                    _writerThreadId = 0;
                    break;
                }

                next = _updatesToWrite.First.Value;

                if (forCaller && next.Update.Version > _lastVersionOfWriter)
                {
                    _writerThreadId = 0;
                    handOff = true;
                    break;
                }

                _updatesToWrite.RemoveFirst();
            }

            try
            {
                // Not under the state lock: serializing the content takes the state lock of every
                // container in it.
                DumpExtension.Sink.ContainerWrite(next.Update);
            }
            catch (Exception e)
            {
                // The updates after this one are still written.
                if (forCaller && next.ThreadId == threadId)
                {
                    failure ??= e;
                }
                else
                {
                    ReportFailedWrite(e);
                }
            }
        }

        if (handOff)
        {
            ThreadPool.QueueUserWorkItem(
                static container =>
                {
                    lock (container._stateLock)
                    {
                        container._writerThreadId = Environment.CurrentManagedThreadId;
                    }

                    container.WriteUpdates(forCaller: false);
                },
                this,
                preferLocal: false);
        }

        if (failure != null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>
    /// Shows a failure to write an update that the call which made the update cannot be told about,
    /// because it has returned or is on another thread.
    /// </summary>
    private static void ReportFailedWrite(Exception failure)
    {
        try
        {
            DumpExtension.Sink.ResultWrite(failure);
        }
        catch
        {
            // There is nowhere left to report it.
        }
    }

    // Must be called while holding the state lock.
    private DumpContainerUpdate? NextUpdate(DumpContainerUpdateMode mode, IReadOnlyList<object> items)
    {
        _version++;

        // Nothing shows the container until it has been dumped, so there is nothing to update.
        return _dumped ? new DumpContainerUpdate(this, _version, mode, items, _style) : null;
    }
}

/// <summary>
/// How an update changes what a <see cref="DumpContainer"/> shows.
/// </summary>
public enum DumpContainerUpdateMode
{
    /// <summary>The update's content replaces the content of the container.</summary>
    Replace,

    /// <summary>The update's content is added below the content of the container.</summary>
    Append,

    /// <summary>Only the style of the container changes.</summary>
    Style
}

/// <summary>
/// A change to a <see cref="DumpContainer"/> that was already dumped.
/// </summary>
/// <param name="Container">The container that changed.</param>
/// <param name="Version">
/// The number of changes made to the container so far. A later update always has a higher version.
/// </param>
/// <param name="Mode">How the update changes what the container shows.</param>
/// <param name="Items">
/// The content to show: all of the container's content when replacing, only the new content when appending,
/// and nothing when only the style changed.
/// </param>
/// <param name="Style">The CSS declarations of the container after this update.</param>
public record DumpContainerUpdate(
    DumpContainer Container,
    long Version,
    DumpContainerUpdateMode Mode,
    IReadOnlyList<object> Items,
    string? Style);

/// <summary>
/// What a <see cref="DumpContainer"/> showed at one point in time.
/// </summary>
internal record DumpContainerSnapshot(long Version, IReadOnlyList<object> Items, string? Style);

/// <summary>
/// An update that is waiting to be written, and the thread that made it.
/// </summary>
internal readonly record struct QueuedUpdate(DumpContainerUpdate Update, int ThreadId);
