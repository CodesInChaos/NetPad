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
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);

        await _writer.WriteAsync(ContainerUpdate("a", 1, DumpContainerUpdateMode.Replace));
        await _writer.WriteAsync(ContainerUpdate("a", 2, DumpContainerUpdateMode.Append));
        await _writer.WriteAsync(ContainerUpdate("b", 1, DumpContainerUpdateMode.Replace));
        await _writer.WriteAsync(ContainerUpdate("a", 3, DumpContainerUpdateMode.Style));
        await _writer.WriteAsync(ContainerUpdate("a", 4, DumpContainerUpdateMode.Replace));
        await _writer.WriteAsync(ContainerUpdate("a", 5, DumpContainerUpdateMode.Append));
        await _writer.ProcessSendMessageQueueAsync();

        var sent = GetSentMessages()
            .Select(m => Assert.IsType<ScriptOutputEmittedEvent>(m.Message).Output.ContainerUpdate!)
            .Select(u => (u.ContainerId, u.Version));

        Assert.Equal([("b", 1), ("a", 4), ("a", 5)], sent);
    }

    [Fact]
    public async Task ContainerUpdates_ThatOnlyRestyle_AreNotSentWhenALaterUpdateIsInTheSameBatch()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);

        await _writer.WriteAsync(ContainerUpdate("a", 1, DumpContainerUpdateMode.Style));
        await _writer.WriteAsync(ContainerUpdate("b", 1, DumpContainerUpdateMode.Style));
        await _writer.WriteAsync(ContainerUpdate("a", 2, DumpContainerUpdateMode.Style));
        await _writer.WriteAsync(ContainerUpdate("b", 2, DumpContainerUpdateMode.Append));
        await _writer.ProcessSendMessageQueueAsync();

        var sent = GetSentMessages()
            .Select(m => Assert.IsType<ScriptOutputEmittedEvent>(m.Message).Output.ContainerUpdate!)
            .Select(u => (u.ContainerId, u.Version));

        Assert.Equal([("a", 2), ("b", 2)], sent);
    }

    [Fact]
    public async Task ContainerUpdates_ThatKeepReplacingContent_DoNotKeepABatchFromBeingSent()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);

        const int max = ScriptEnvironmentIpcOutputWriter.MaxMessagesDequeuedPerBatch;

        for (var version = 1; version <= max + 5; version++)
        {
            await _writer.WriteAsync(ContainerUpdate("a", version, DumpContainerUpdateMode.Replace));
        }

        await _writer.ProcessSendMessageQueueAsync();
        Assert.Equal(max, Assert.Single(GetSentMessages().Select(VersionOf)));

        await _writer.ProcessSendMessageQueueAsync();
        Assert.Equal([max, max + 5], GetSentMessages().Select(VersionOf));

        static long VersionOf(IpcMessage message) =>
            Assert.IsType<ScriptOutputEmittedEvent>(message.Message).Output.ContainerUpdate!.Version;
    }

    [Fact]
    public async Task SystemNotice_IsNotHeldBackByTheCanceledMessagesQueuedBeforeIt()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);

        for (var version = 1; version <= ScriptEnvironmentIpcOutputWriter.MaxMessagesDequeuedPerBatch + 5; version++)
        {
            await _writer.WriteAsync(ContainerUpdate("a", version, DumpContainerUpdateMode.Replace));
        }

        // Stopping cancels everything that is queued
        await SetStatusAsync(ScriptStatus.Running, ScriptStatus.Stopping);
        await _writer.WriteAsync(new ScriptOutput(ScriptOutputKind.Result, "Script stopped at: 12:00:00 AM"));

        await _writer.ProcessSendMessageQueueAsync();

        Assert.Contains(GetSentMessages(), message =>
            Assert.IsType<ScriptOutputEmittedEvent>(message.Message).Output.Body?.Contains("stopped") == true);
    }

    [Fact]
    public async Task ContainerUpdates_ThatReplaceContent_AreStillSentAfterTheOutputLimitIsReached()
    {
        await SetStatusAsync(ScriptStatus.Ready, ScriptStatus.Running);

        // More than the number of messages a run is allowed to output
        for (var i = 0; i < 11000; i++)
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

        var updates = GetSentMessages()
            .Select(m => Assert.IsType<ScriptOutputEmittedEvent>(m.Message).Output.ContainerUpdate)
            .Where(u => u != null);

        Assert.Equal(2, Assert.Single(updates)!.Version);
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

    private async Task SetStatusAsync(ScriptStatus oldStatus, ScriptStatus newStatus)
    {
        await _eventBus.PublishAsync(new EnvironmentPropertyChangedEvent(
            _environment.Script.Id,
            nameof(ScriptEnvironment.Status),
            oldStatus,
            newStatus));
    }

    private async Task<IReadOnlyList<IpcMessage>> WaitForSentMessagesAsync()
    {
        var completed = await Task.WhenAny(_messageSent.Task, Task.Delay(_messageTimeout));

        Assert.True(completed == _messageSent.Task, "Timed out waiting for output to be sent to IPC clients.");

        return GetSentMessages();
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
