using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NetPad.Apps.UiInterop;
using NetPad.Common;
using NetPad.Events;
using NetPad.ExecutionModel;
using NetPad.Presentation;
using NetPad.Scripts;
using NetPad.Scripts.Events;
using NetPad.Services;

namespace NetPad.Apps.App.Tests.Services;

public sealed class ScriptEnvironmentIpcOutputWriterTests : IDisposable
{
    private static readonly TimeSpan _messageTimeout = TimeSpan.FromSeconds(10);

    /// <summary>How long to wait before concluding that a message will not be sent.</summary>
    private static readonly TimeSpan _noMessageGracePeriod = TimeSpan.FromMilliseconds(500);

    private readonly ServiceProvider _serviceProvider;
    private readonly IServiceScope _serviceScope;
    private readonly IEventBus _eventBus;
    private readonly ScriptEnvironment _environment;
    private readonly ScriptEnvironmentIpcOutputWriter _writer;
    private readonly List<IpcMessage> _sentMessages = [];
    private readonly Lock _sentMessagesLock = new();
    private readonly TaskCompletionSource _messageSent = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ScriptEnvironmentIpcOutputWriterTests()
    {
        var runnerFactory = new Mock<IScriptRunnerFactory>();
        runnerFactory.Setup(f => f.CreateRunner(It.IsAny<Script>())).Returns(Mock.Of<IScriptRunner>());

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IEventBus, EventBus>();
        services.AddSingleton(runnerFactory.Object);

        _serviceProvider = services.BuildServiceProvider();
        _serviceScope = _serviceProvider.CreateScope();
        _eventBus = _serviceProvider.GetRequiredService<IEventBus>();

        _environment = new ScriptEnvironment(
            new Script(Guid.NewGuid(), "Test", new ScriptConfig(ScriptKind.Program, GlobalConsts.AppDotNetFrameworkVersion)),
            _serviceScope);

        var ipcService = new Mock<IIpcService>();
        ipcService
            .Setup(s => s.SendAsync(It.IsAny<IpcMessageBatch>(), It.IsAny<CancellationToken>()))
            .Callback<IpcMessageBatch, CancellationToken>((batch, _) =>
            {
                lock (_sentMessagesLock)
                {
                    _sentMessages.AddRange(batch.Messages);
                }

                _messageSent.TrySetResult();
            })
            .Returns(Task.CompletedTask);

        _writer = new ScriptEnvironmentIpcOutputWriter(
            _environment,
            ipcService.Object,
            _eventBus,
            NullLogger<ScriptEnvironmentIpcOutputWriter>.Instance);
    }

    [Fact]
    public async Task SystemNotice_IsSentAfterScriptIsStopped()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);
        await SetStatusAsync(ScriptStatus.Running, ScriptStatus.Stopping);

        await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Result, "Script stopped at: 12:00:00 AM"));

        var message = Assert.Single(await WaitForSentMessagesAsync());
        var emitted = Assert.IsType<ScriptOutputEmittedEvent>(message.Message);
        var body = emitted.Output.Body?.Replace("&nbsp;", " ");

        Assert.Contains("Script stopped at: 12:00:00 AM", body);
        Assert.Contains("raw", body);
    }

    [Fact]
    public async Task UserOutput_IsSentWhileScriptIsRunning()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);

        await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Result, 0, "<span>output</span>", ScriptOutputFormat.Html));

        var message = Assert.Single(await WaitForSentMessagesAsync());
        var emitted = Assert.IsType<ScriptOutputEmittedEvent>(message.Message);
        Assert.Equal("<span>output</span>", emitted.Output.Body);
    }

    [Fact]
    public async Task UserOutput_IsNotSentAfterScriptIsStopped()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);
        await SetStatusAsync(ScriptStatus.Running, ScriptStatus.Stopping);

        await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Result, 0, "<span>output</span>", ScriptOutputFormat.Html));

        await Task.Delay(_noMessageGracePeriod);

        Assert.Empty(GetSentMessages());
    }

    [Fact]
    public async Task ContainerUpdates_ReplacedByALaterOneInTheSameBatch_AreNotSent()
    {
        await StartRunWithoutSendingOnTimerAsync();

        await _writer.WriteAsync(ContainerUpdate("a", 1, DumpContainerUpdateMode.Replace));
        await _writer.WriteAsync(ContainerUpdate("a", 2, DumpContainerUpdateMode.Append));
        await _writer.WriteAsync(ContainerUpdate("b", 1, DumpContainerUpdateMode.Replace));
        await _writer.WriteAsync(ContainerUpdate("a", 3, DumpContainerUpdateMode.Style));
        await _writer.WriteAsync(ContainerUpdate("a", 4, DumpContainerUpdateMode.Replace));
        await _writer.WriteAsync(ContainerUpdate("a", 5, DumpContainerUpdateMode.Append));
        await _writer.ProcessSendMessageQueueAsync();

        var sent = GetSentContainerUpdates().Select(u => (u.ContainerId, u.Version));

        Assert.Equal([("b", 1), ("a", 4), ("a", 5)], sent);
    }

    [Fact]
    public async Task ContainerUpdates_ThatOnlyRestyle_AreNotSentWhenALaterUpdateIsInTheSameBatch()
    {
        await StartRunWithoutSendingOnTimerAsync();

        await _writer.WriteAsync(ContainerUpdate("a", 1, DumpContainerUpdateMode.Style));
        await _writer.WriteAsync(ContainerUpdate("b", 1, DumpContainerUpdateMode.Style));
        await _writer.WriteAsync(ContainerUpdate("a", 2, DumpContainerUpdateMode.Style));
        await _writer.WriteAsync(ContainerUpdate("b", 2, DumpContainerUpdateMode.Append));
        await _writer.ProcessSendMessageQueueAsync();

        var sent = GetSentContainerUpdates().Select(u => (u.ContainerId, u.Version));

        Assert.Equal([("a", 2), ("b", 2)], sent);
    }

    [Fact]
    public async Task ContainerUpdates_ThatKeepReplacingContent_DoNotKeepABatchFromBeingSent()
    {
        await StartRunWithoutSendingOnTimerAsync();

        const int max = ScriptEnvironmentIpcOutputWriter.MaxMessagesDequeuedPerBatch;

        for (var version = 1; version <= max + 5; version++)
        {
            await _writer.WriteAsync(ContainerUpdate("a", version, DumpContainerUpdateMode.Replace));
        }

        await _writer.ProcessSendMessageQueueAsync();
        Assert.Equal(max, Assert.Single(GetSentContainerUpdates()).Version);

        await _writer.ProcessSendMessageQueueAsync();
        Assert.Equal([max, max + 5], GetSentContainerUpdates().Select(u => u.Version));
    }

    [Fact]
    public async Task SystemNotice_IsNotHeldBackByTheCanceledMessagesQueuedBeforeIt()
    {
        await StartRunWithoutSendingOnTimerAsync();

        for (var version = 1; version <= ScriptEnvironmentIpcOutputWriter.MaxMessagesDequeuedPerBatch + 5; version++)
        {
            await _writer.WriteAsync(ContainerUpdate("a", version, DumpContainerUpdateMode.Replace));
        }

        // Stopping cancels everything that is queued
        await SetStatusAsync(ScriptStatus.Running, ScriptStatus.Stopping);
        await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Result, "Script stopped at: 12:00:00 AM"));

        await _writer.ProcessSendMessageQueueAsync();

        var sent = Assert.IsType<ScriptOutputEmittedEvent>(Assert.Single(GetSentMessages()).Message);
        Assert.Contains("stopped", sent.Output.Body);
    }

    [Fact]
    public async Task ContainerUpdates_ThatReplaceContent_AreStillSentAfterTheOutputLimitIsReached()
    {
        await StartRunWithoutSendingOnTimerAsync();

        // More than the number of messages a run is allowed to output
        for (var i = 0; i < ScriptEnvironmentIpcOutputWriter.MaxUserOutputMessagesPerRun + 100; i++)
        {
            await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Result, 0, "<span>output</span>", ScriptOutputFormat.Html));
        }

        await _writer.WriteAsync(ContainerUpdate("a", 1, DumpContainerUpdateMode.Append));
        await _writer.WriteAsync(ContainerUpdate("a", 2, DumpContainerUpdateMode.Replace));

        // Messages are sent in batches
        for (var i = 0; i < 20; i++)
        {
            await _writer.ProcessSendMessageQueueAsync();
        }

        Assert.Equal(2, Assert.Single(GetSentContainerUpdates()).Version);
    }

    [Fact]
    public async Task ContainerUpdates_ThatAddContent_StillBringTheStyleOfTheContainerAfterTheOutputLimitIsReached()
    {
        await StartRunWithoutSendingOnTimerAsync();

        for (var i = 0; i < ScriptEnvironmentIpcOutputWriter.MaxUserOutputMessagesPerRun; i++)
        {
            await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Result, 0, "<span>output</span>", ScriptOutputFormat.Html));
        }

        var append = ContainerUpdate("a", 1, DumpContainerUpdateMode.Append);
        await _writer.WriteAsync(append with { ContainerUpdate = append.ContainerUpdate! with { Style = "color: red" } });

        // Messages are sent in batches
        for (var i = 0; i < 20; i++)
        {
            await _writer.ProcessSendMessageQueueAsync();
        }

        var sent = Assert.Single(
            GetSentMessages().Select(m => ((ScriptOutputEmittedEvent)m.Message).Output),
            o => o.ContainerUpdate != null);

        Assert.Null(sent.Body);
        Assert.Equal(new ScriptOutputContainerUpdate("a", 1, DumpContainerUpdateMode.Style, "color: red"), sent.ContainerUpdate);
    }

    [Fact]
    public async Task LaterPartsOfADump_AreSentAfterTheOutputLimitIsReached()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);

        await _writer.WriteAsync(PartOfDump("dump", index: 0));
        await ReachOutputLimitAsync();
        await _writer.WriteAsync(PartOfDump("dump", index: 1));
        await _writer.WriteAsync(PartOfDump("dump", index: 2, isLast: true));

        var sent = await WaitForSentOutputsAsync(outputs => outputs.Any(o => o.Part is { IsLast: true }));

        Assert.Equal(new[] { 0, 1, 2 }, sent.Where(o => o.Part != null).Select(o => o.Part!.Index));
    }

    [Fact]
    public async Task PartsOfADumpThatStartsAfterTheOutputLimitIsReached_AreNotSent()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);

        await ReachOutputLimitAsync();
        await _writer.WriteAsync(PartOfDump("dump", index: 0));
        await _writer.WriteAsync(PartOfDump("dump", index: 1, isLast: true));

        // Errors are always sent, and in the order they were written, so nothing written before this one
        // is still on its way once it arrives.
        await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Error, "last"));

        var sent = await WaitForSentOutputsAsync(outputs => outputs.Any(o => o.Kind == ScriptOutputKind.Error));

        Assert.DoesNotContain(sent, o => o.Part != null);
    }

    [Fact]
    public async Task QueueDrain_InFlightWhenDisposed_CompletesWithoutThrowing()
    {
        var sendStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var ipcService = new Mock<IIpcService>();
        ipcService
            .Setup(s => s.SendAsync(It.IsAny<IpcMessageBatch>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                sendStarted.TrySetResult();
                return releaseSend.Task;
            });

        var writer = new ScriptEnvironmentIpcOutputWriter(
            _environment,
            ipcService.Object,
            _eventBus,
            NullLogger<ScriptEnvironmentIpcOutputWriter>.Instance);

        await writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Error, "error"));
        var drain = writer.ProcessSendMessageQueueAsync();
        await sendStarted.Task.WaitAsync(_messageTimeout);

        writer.Dispose();
        releaseSend.SetResult();

        await drain.WaitAsync(_messageTimeout);
    }

    private static ScriptOutput ContainerUpdate(string containerId, long version, DumpContainerUpdateMode mode)
    {
        return new ScriptOutput(ScriptOutputKind.Result, 0, "<div class=\"group text\">content</div>", ScriptOutputFormat.Html)
        {
            ContainerUpdate = new ScriptOutputContainerUpdate(containerId, version, mode)
        };
    }

    /// <summary>
    /// Starts a run in which messages are only sent when the test calls
    /// <see cref="ScriptEnvironmentIpcOutputWriter.ProcessSendMessageQueueAsync"/>, so that the test
    /// decides which messages end up in a batch.
    /// </summary>
    private async Task StartRunWithoutSendingOnTimerAsync()
    {
        _writer.SendsQueuedMessagesOnTimer = false;
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);
    }

    private async Task SetStatusAsync(ScriptStatus oldStatus, ScriptStatus newStatus)
    {
        await _eventBus.PublishAsync(new EnvironmentPropertyChangedEvent(
            _environment.Script.Id,
            nameof(ScriptEnvironment.Status),
            oldStatus,
            newStatus));
    }

    private static ScriptOutput PartOfDump(string id, int index, bool isLast = false)
    {
        return new ScriptOutput(
            ScriptOutputKind.Result,
            1,
            "<tr><td>row</td></tr>",
            ScriptOutputFormat.Html,
            Part: new ScriptOutputPart(id, index, isLast, "1&nbsp;items"));
    }

    /// <summary>
    /// Writes enough user output for the writer to refuse any more of it during this run.
    /// </summary>
    private async Task ReachOutputLimitAsync()
    {
        // More than the writer's limit of 10,100 user output messages per run.
        for (int i = 0; i < 10_200; i++)
        {
            await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Result, 0, "<span>output</span>", ScriptOutputFormat.Html));
        }
    }

    private async Task<IReadOnlyList<ScriptOutput>> WaitForSentOutputsAsync(Func<IReadOnlyList<ScriptOutput>, bool> until)
    {
        using var timeout = new CancellationTokenSource(_messageTimeout);

        while (true)
        {
            var outputs = GetSentMessages()
                .Select(m => m.Message)
                .OfType<ScriptOutputEmittedEvent>()
                .Select(e => e.Output)
                .ToArray();

            if (until(outputs))
            {
                return outputs;
            }

            Assert.False(timeout.IsCancellationRequested, "Timed out waiting for output to be sent to IPC clients.");
            await Task.Delay(20);
        }
    }

    private async Task<IReadOnlyList<IpcMessage>> WaitForSentMessagesAsync()
    {
        var completed = await Task.WhenAny(_messageSent.Task, Task.Delay(_messageTimeout));

        Assert.True(completed == _messageSent.Task, "Timed out waiting for output to be sent to IPC clients.");

        return GetSentMessages();
    }

    private IReadOnlyList<ScriptOutputContainerUpdate> GetSentContainerUpdates()
    {
        return GetSentMessages()
            .Select(m => Assert.IsType<ScriptOutputEmittedEvent>(m.Message).Output.ContainerUpdate)
            .OfType<ScriptOutputContainerUpdate>()
            .ToArray();
    }

    private IReadOnlyList<IpcMessage> GetSentMessages()
    {
        lock (_sentMessagesLock)
        {
            return _sentMessages.ToArray();
        }
    }

    public void Dispose()
    {
        _writer.Dispose();
        _environment.Dispose();
        _serviceScope.Dispose();
        _serviceProvider.Dispose();
    }
}
