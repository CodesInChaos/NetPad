using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using NetPad.Apps.UiInterop;
using NetPad.Events;
using NetPad.IO;
using NetPad.Presentation;
using NetPad.Presentation.Html;
using NetPad.Scripts;
using NetPad.Scripts.Events;
using O2Html;
using Timer = System.Timers.Timer;

namespace NetPad.Services;

/// <summary>
/// An <see cref="IOutputWriter{TOutput}"/> that coordinates sending of script output messages emitted by
/// ScriptEnvironments to IPC clients, mainly the front end SPA. It employs queueing and max output limits
/// to prevent over-flooding IPC channel with too many messages.
/// </summary>
public sealed record ScriptEnvironmentIpcOutputWriter : IOutputWriter<object>, IDisposable
{
    /// <summary>The number of messages to send in a single batch.</summary>
    private const int SendMessageQueueBatchSize = 1000;

    // Superseded dump container updates leave a batch again, so its size alone does not limit how many
    // messages are taken off the queue for it. Canceled messages are not counted: they never enter a
    // batch, and what is queued behind them should not have to wait for them.
    internal const int MaxMessagesDequeuedPerBatch = SendMessageQueueBatchSize * 20;

    /// <summary>How often to process the message queue.</summary>
    private const int ProcessSendMessageQueueEveryMs = 50;

    /// <summary>
    /// The max number of messages that is allowed to be outputted by a single script run/execution.
    /// Any messages produced after this number will not be sent to IPC clients.
    /// </summary>
    internal const int MaxUserOutputMessagesPerRun = 10100;

    private readonly ScriptEnvironment _scriptEnvironment;
    private readonly IIpcService _ipcService;
    private readonly List<IDisposable> _disposables = [];
    private readonly ILogger<ScriptEnvironmentIpcOutputWriter> _logger;

    private readonly Accessor<CancellationTokenSource> _ctsAccessor = new(new CancellationTokenSource());
    private readonly ConcurrentQueue<IpcMessage> _sendMessageQueue = new();
    private readonly Timer _sendMessageQueueTimer;
    private readonly Lock _sendMessageQueueTimerLock = new();
    private bool _disposed;
    private int _userOutputMessagesSentThisRun;

    /// <summary>
    /// The ids of the dumps that are emitted in parts, have not ended, and whose first part was sent
    /// during this run.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _dumpsInPartsThisRun = new();
    private bool _sentOutputLimitReachedMessage;
    private readonly Lock _sendOutputLimitReachedMessageLock = new();

    public ScriptEnvironmentIpcOutputWriter(
        ScriptEnvironment scriptEnvironment,
        IIpcService ipcService,
        IEventBus eventBus,
        ILogger<ScriptEnvironmentIpcOutputWriter> logger)
    {
        _scriptEnvironment = scriptEnvironment;
        _ipcService = ipcService;
        _logger = logger;

        _sendMessageQueueTimer = new Timer
        {
            Interval = ProcessSendMessageQueueEveryMs,
            AutoReset = false,
            Enabled = false
        };

        _sendMessageQueueTimer.Elapsed += async (_, _) => await ProcessSendMessageQueueAsync();

        _disposables.Add(eventBus.Subscribe<EnvironmentPropertyChangedEvent>(msg =>
        {
            if (msg.ScriptId == _scriptEnvironment.Script.Id && msg.PropertyName == nameof(ScriptEnvironment.Status))
            {
                OnScriptEnvironmentStatusChanged((ScriptStatus)msg.NewValue!);
            }

            return Task.CompletedTask;
        }));
    }

    private void OnScriptEnvironmentStatusChanged(ScriptStatus newStatus)
    {
        try
        {
            if (newStatus == ScriptStatus.Running)
            {
                // Starting a new run
                _sendMessageQueueTimer.Stop();

                // Cancel the old CTS, don't dispose it till further down
                var old = _ctsAccessor.Value;
                Try.Run(old.Cancel);

                _sendMessageQueue.Clear();
                _userOutputMessagesSentThisRun = 0;
                _sentOutputLimitReachedMessage = false;
                _dumpsInPartsThisRun.Clear();

                // Swap in a new CTS for this run then dispose old one
                _ctsAccessor.Update(new CancellationTokenSource());
                Try.Run(old.Dispose);

                StartSendMessageQueueTimer();
            }
            else if (newStatus == ScriptStatus.Stopping)
            {
                // When a script is stopped explicitly, cancel sending all cancellable output messages
                Try.Run(_ctsAccessor.Value.Cancel);
                Try.Run(_ctsAccessor.Value.Dispose);
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Error handling script status change");
        }
    }


    /// <summary>
    /// Decides which output types should be queued vs sent right-away.
    /// When a message is queued, this method will return a completed task. The queued message might not go out till later.
    /// </summary>
    public async Task WriteAsync(object? output, string? title = null, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (output is not ScriptOutput so)
        {
            return;
        }

        // Ensure output is HTML-formatted for the frontend
        var isSystemNotice = false;

        if (so.Format != ScriptOutputFormat.Html)
        {
            switch (so.Kind)
            {
                case ScriptOutputKind.Error:
                    so = so with
                    {
                        Body = HtmlPresenter.Serialize(
                            so.Body, new DumpOptions(Title: title, AppendNewLineToAllTextOutput: true), isError: true),
                        Format = ScriptOutputFormat.Html
                    };
                    break;

                case ScriptOutputKind.Sql:
                    so = so with
                    {
                        Body = HtmlPresenter.Serialize(so.Body, new DumpOptions(Title: title)),
                        Format = ScriptOutputFormat.Html
                    };
                    break;

                default:
                    // Not user script output: this is backend-origin text (ex. the "Script stopped at ..."
                    // notice) or unstructured process output, which is rendered as a raw system notice.
                    so = so with
                    {
                        Body = HtmlPresenter
                            .SerializeToElement(
                                so.Body, new DumpOptions(Title: title, AppendNewLineToAllTextOutput: true))
                            .AddClass("raw").ToHtml(),
                        Format = ScriptOutputFormat.Html
                    };
                    isSystemNotice = true;
                    break;
            }
        }

        // Route based on kind
        switch (so.Kind)
        {
            case ScriptOutputKind.Result:
                if (isSystemNotice)
                {
                    // Stopping a script cancels this run's pending output, and the "Script stopped at ..."
                    // notice is written after that happens, so system notices must be uncancellable to
                    // survive the stop. They are not counted against the user output limit either.
                    QueueMessage(so, false);
                    break;
                }

                // Replacing the content of a dump container, or restyling it, does not add to the output,
                // so it is not counted against the user output limit. A script may do it any number of
                // times; only the latest one of each batch is sent, see DequeueBatch().
                if (so.ContainerUpdate is { Mode: not DumpContainerUpdateMode.Append })
                {
                    QueueMessage(so, true);
                    break;
                }

                if (so.Part is { Index: > 0 } laterPart)
                {
                    // The later parts of a dump add rows to an output that was already counted. They are
                    // sent even after the limit is reached, so that a dump is not cut short part-way, but
                    // only if its first part was sent.
                    bool firstPartWasSent = laterPart.IsLast
                        ? _dumpsInPartsThisRun.TryRemove(laterPart.Id, out _)
                        : _dumpsInPartsThisRun.ContainsKey(laterPart.Id);

                    if (firstPartWasSent)
                    {
                        QueueMessage(so, true);
                    }

                    break;
                }

                if (HasReachedUserOutputMessageLimitForThisRun())
                {
                    // Content that would be added to a dump container is left out like any other output,
                    // but the update also carries the style of its container, which may not have been
                    // sent in any other update.
                    if (so.ContainerUpdate != null)
                    {
                        QueueMessage(so.WithoutContainerContent(), true);
                    }

                    if (_sentOutputLimitReachedMessage) return;

                    lock (_sendOutputLimitReachedMessageLock)
                    {
                        if (_sentOutputLimitReachedMessage) return;

                        var message = new ScriptOutput(
                            ScriptOutputKind.Result, 0,
                            HtmlPresenter.SerializeToElement("Output limit reached.",
                                                             new DumpOptions(AppendNewLineToAllTextOutput: true))
                                .AddClass("raw").ToHtml(),
                            ScriptOutputFormat.Html);
                        QueueMessage(message, true);
                        _sentOutputLimitReachedMessage = true;
                    }

                    return;
                }

                Interlocked.Increment(ref _userOutputMessagesSentThisRun);

                if (so.Part is { IsLast: false })
                {
                    _dumpsInPartsThisRun.TryAdd(so.Part.Id, true);
                }

                QueueMessage(so, true);
                break;

            case ScriptOutputKind.Sql:
                await PushToIpcAsync(new ScriptOutputEmittedEvent(_scriptEnvironment.Script.Id, so),
                                     _ctsAccessor.Value.Token);
                break;

            case ScriptOutputKind.Error:
                QueueMessage(so, false);
                break;
        }
    }

    private bool HasReachedUserOutputMessageLimitForThisRun()
    {
        return _userOutputMessagesSentThisRun >= MaxUserOutputMessagesPerRun;
    }

    private void QueueMessage(ScriptOutput output, bool isCancellable)
    {
        var cancellationToken = CancellationToken.None;

        if (isCancellable)
        {
            try
            {
                cancellationToken = _ctsAccessor.Value.Token;
            }
            catch (ObjectDisposedException)
            {
                // CTS was disposed or swapped out; treat as canceled and drop the message
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }

        var message = new IpcMessage(
            new ScriptOutputEmittedEvent(_scriptEnvironment.Script.Id, output),
            cancellationToken);

        _sendMessageQueue.Enqueue(message);
    }

    internal async Task ProcessSendMessageQueueAsync()
    {
        try
        {
            if (_sendMessageQueue.IsEmpty) return;

            var messages = DequeueBatch();

            if (messages.Count == 0) return;

            await PushToIpcAsync(new IpcMessageBatch(messages), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending messages from queue to clients");
        }
        finally
        {
            StartSendMessageQueueTimer();
        }
    }

    /// <summary>
    /// Takes the next batch of messages off the queue. An update to a dump container that a later update
    /// in the batch supersedes is left out, so a script that updates a container in a tight loop sends
    /// one message per batch instead of one per update.
    /// </summary>
    private List<IpcMessage> DequeueBatch()
    {
        // A message that was superseded is set to null, and left out at the end.
        var messages = new List<IpcMessage?>();
        var batchSize = 0;

        // Where in the batch the updates of each container are
        Dictionary<string, List<int>>? containerUpdateIndexes = null;

        while (batchSize <= SendMessageQueueBatchSize
               && messages.Count < MaxMessagesDequeuedPerBatch
               && _sendMessageQueue.TryDequeue(out var queuedMessage))
        {
            if (queuedMessage.CancellationToken.IsCancellationRequested)
            {
                continue;
            }

            if (ContainerUpdateOf(queuedMessage) is { } update)
            {
                containerUpdateIndexes ??= [];

                if (!containerUpdateIndexes.TryGetValue(update.ContainerId, out var indexes))
                {
                    containerUpdateIndexes[update.ContainerId] = indexes = [];
                }

                batchSize -= indexes.RemoveAll(index =>
                {
                    if (!update.Supersedes(ContainerUpdateOf(messages[index]!)!))
                    {
                        return false;
                    }

                    messages[index] = null;
                    return true;
                });

                indexes.Add(messages.Count);
            }

            messages.Add(queuedMessage);
            batchSize++;
        }

        messages.RemoveAll(message => message == null);

        return messages!;
    }

    private static ScriptOutputContainerUpdate? ContainerUpdateOf(IpcMessage message)
    {
        return (message.Message as ScriptOutputEmittedEvent)?.Output.ContainerUpdate;
    }

    /// <summary>
    /// Whether queued messages are sent on a timer. A test turns this off before a run starts, so that
    /// messages are only sent when it calls <see cref="ProcessSendMessageQueueAsync"/>.
    /// </summary>
    internal bool SendsQueuedMessagesOnTimer { get; set; } = true;

    private void StartSendMessageQueueTimer()
    {
        lock (_sendMessageQueueTimerLock)
        {
            if (_disposed || !SendsQueuedMessagesOnTimer) return;
            _sendMessageQueueTimer.Start();
        }
    }

    private async Task PushToIpcAsync<T>(T message, CancellationToken cancellationToken) where T : class
    {
        await _ipcService.SendAsync(message, cancellationToken);
    }

    public void Dispose()
    {
        Try.Run(() =>
        {
            Try.Run(_ctsAccessor.Value.Cancel);
            Try.Run(_ctsAccessor.Value.Dispose);
        });

        lock (_sendMessageQueueTimerLock)
        {
            _disposed = true;
            _sendMessageQueueTimer.Stop();
            _sendMessageQueueTimer.Dispose();
        }

        _sendMessageQueue.Clear();

        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }
    }
}
