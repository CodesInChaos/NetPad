using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using OmniSharp.Models.Events;
using NetPad.Apps.ProcessSetup;
using NetPad.Compilation;
using NetPad.Compilation.Scripts;
using NetPad.Compilation.Scripts.Dependencies;
using NetPad.Configuration;
using NetPad.Data;
using NetPad.Data.Events;
using NetPad.Data.Metadata;
using NetPad.DotNet;
using NetPad.DotNet.References;
using NetPad.Events;
using NetPad.Plugins.OmniSharp.Events;
using NetPad.Scripts;
using NetPad.Scripts.Events;
using NetPad.Utilities;
using OmniSharp;
using OmniSharp.FileWatching;
using OmniSharp.Models.FilesChanged;
using OmniSharp.Models.UpdateBuffer;
using OmniSharp.Stdio;

namespace NetPad.Plugins.OmniSharp.Services;

/// <summary>
/// A wrapper around an <see cref="IOmniSharpServer"/> that includes app-specific functionality. Each script
/// has its own instance of an <see cref="AppOmniSharpServer"/>.
/// </summary>
public class AppOmniSharpServer(
    ScriptEnvironment environment,
    IOmniSharpServerFactory omniSharpServerFactory,
    IOmniSharpServerLocator omniSharpServerLocator,
    IDataConnectionResourcesCache dataConnectionResourcesCache,
    IScriptDependencyResolver scriptDependencyResolver,
    Settings settings,
    CodeToolingLanguage codeToolingLanguage,
    ICodeParser codeParser,
    IEventBus eventBus,
    IDotNetInfo dotNetInfo,
    ILogger<AppOmniSharpServer> logger,
    ILogger<OmniSharpProject> scriptProjectLogger)
{
    private const int MaxAutoRestartAttempts = 3;
    private static readonly TimeSpan _autoRestartStabilityThreshold = TimeSpan.FromSeconds(60);

    private readonly ILogger _logger = logger;
    private readonly List<EventSubscriptionToken> _subscriptionTokens = [];
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _bufferUpdateSemaphores = new();
    private readonly CodeParsingOptions _codeParsingOptions = new();
    private readonly SemaphoreSlim _codeBufferUpdateLock = new(1, 1);
    private readonly Dictionary<string, FileSystemWatcher> _loadedFileWatchers = [];
    private Action? _onLoadedFileChanged;
    private IOmniSharpStdioServer? _omniSharpServer;
    private CancellationTokenSource? _backgroundTasksCts;
    private TaskCompletionSource? _projectLoadedTcs;
    private int _autoRestartCount;
    private DateTime _lastSuccessfulStart;
    private int _isRestarting;

    private CancellationToken BackgroundCancellationToken => _backgroundTasksCts?.Token ?? CancellationToken.None;

    /// <summary>
    /// The script's code as OmniSharp has it, with the code of the files the script loads with <c>#load</c>
    /// directives put in. Null when the script has no <c>#load</c> directives, and OmniSharp has the script's code
    /// as it is.
    /// </summary>
    public ExpandedScriptCode? LoadedCode { get; internal set; }

    public Guid ScriptId => environment.Script.Id;

    public OmniSharpProject Project { get; } = new(environment.Script, dotNetInfo, settings, scriptProjectLogger);

    public IOmniSharpStdioServer OmniSharpServer => _omniSharpServer ?? throw new InvalidOperationException(
        $"OmniSharp server has not been started yet. Script ID: {environment.Script.Id}");

    /// <summary>
    /// Starts the server.
    /// </summary>
    public async Task<bool> StartAsync()
    {
        _logger.LogDebug("Initializing script project for script: {Script}", environment.Script);

        Project.ProjectDirectoryPath.DeleteIfExists();

        await Project.CreateAsync(
            environment.Script.Config.TargetFrameworkVersion,
            ProjectOutputType.Executable,
            environment.Script.Config.UseAspNet ? DotNetSdkPack.AspNetApp : DotNetSdkPack.NetApp,
            true,
            false);

        await Project.SetProjectGroupItemAsync("AllowUnsafeBlocks", "true");

        await SetPreprocessorSymbolsAsync();

        await Project.AddReferencesAsync(
            scriptDependencyResolver
                .GetUserVisibleAssemblies()
                .Select(a => new AssemblyFileReference(a)));

        await Project.RestoreAsync();

        // Write initial code to disk so OmniSharp picks it up during project load,
        // rather than needing a post-load buffer update round-trip.
        if (!string.IsNullOrWhiteSpace(environment.Script.Code))
        {
            WriteInitialCodeToDisk();
        }

        InitializeEventHandlers();

        await StartOmniSharpServerAsync();

        return true;
    }

    private async Task SetPreprocessorSymbolsAsync()
    {
        await Project.ModifyProjectFileAsync(root =>
        {
            var existing = root.Elements()
                .FirstOrDefault(el =>
                {
                    var children = el.Elements().ToArray();

                    return children.Length == 1 && children[0].Name == "DefineConstants";
                });

            // Remove the existing group
            existing?.Remove();

            var symbols = string.Join(";", PreprocessorSymbols.For(environment.Script.Config.OptimizationLevel)) + ";";

            // Add a new group
            root.Add(XElement.Parse(@$"<PropertyGroup>
    <DefineConstants>{symbols}</DefineConstants>
</PropertyGroup>"));
        });
    }

    /// <summary>
    /// Stops the server.
    /// </summary>
    public async Task StopAsync()
    {
        foreach (var token in _subscriptionTokens)
        {
            eventBus.Unsubscribe(token);
        }

        WatchLoadedFiles([]);

        await StopOmniSharpServerAsync();

        var semaphores = _bufferUpdateSemaphores.Values.ToArray();
        foreach (var semaphore in semaphores)
        {
            semaphore.Dispose();
        }

        _bufferUpdateSemaphores.Clear();

        Project.Delete();
    }

    public async Task<bool> RestartAsync(Action<string>? progress = null)
    {
        _autoRestartCount = 0;

        progress?.Invoke("Stopping OmniSharp server...");
        await StopOmniSharpServerAsync();

        progress?.Invoke("Starting OmniSharp server...");
        await StartOmniSharpServerAsync();

        await eventBus.PublishAsync(new OmniSharpServerRestartedEvent(this));

        return true;
    }

    private async Task StartOmniSharpServerAsync()
    {
        var omnisharpServerLocation = await omniSharpServerLocator.GetServerLocationAsync();
        var executablePath = omnisharpServerLocation?.ExecutablePath;

        if (!IsValidServerExecutablePath(executablePath))
        {
            throw new Exception($"Server executable path: {executablePath} is not valid");
        }

        var args = new List<string>
        {
            $"--hostPID {Environment.ProcessId}",
            "--encoding utf-8",
            "--loglevel Information",
            //"-z",

            "Sdk:IncludePrereleases=true",

            "FileOptions:SystemExcludeSearchPatterns:0=**/.git",
            "FileOptions:SystemExcludeSearchPatterns:1=**/.svn",
            "FileOptions:SystemExcludeSearchPatterns:2=**/.hg",
            "FileOptions:SystemExcludeSearchPatterns:3=**/CVS",
            "FileOptions:SystemExcludeSearchPatterns:4=**/.DS_Store",
            "FileOptions:SystemExcludeSearchPatterns:5=**/Thumbs.db",
            $"RoslynExtensionsOptions:EnableAnalyzersSupport={settings.OmniSharp.EnableAnalyzersSupport}",
            "RoslynExtensionsOptions:EnableEditorConfigSupport=false",
            "RoslynExtensionsOptions:EnableDecompilationSupport=true",
            $"RoslynExtensionsOptions:EnableImportCompletion={settings.OmniSharp.EnableImportCompletion}",
            "RoslynExtensionsOptions:EnableAsyncCompletion=false",

            $"RoslynExtensionsOptions:InlayHintsOptions:EnableForParameters={settings.OmniSharp.InlayHints.EnableParameters}",
            $"RoslynExtensionsOptions:InlayHintsOptions:ForLiteralParameters={settings.OmniSharp.InlayHints.EnableLiteralParameters}",
            $"RoslynExtensionsOptions:InlayHintsOptions:ForIndexerParameters={settings.OmniSharp.InlayHints.EnableIndexerParameters}",
            $"RoslynExtensionsOptions:InlayHintsOptions:ForObjectCreationParameters={settings.OmniSharp.InlayHints.EnableObjectCreationParameters}",
            $"RoslynExtensionsOptions:InlayHintsOptions:ForOtherParameters={settings.OmniSharp.InlayHints.EnableOtherParameters}",
            $"RoslynExtensionsOptions:InlayHintsOptions:SuppressForParametersThatDifferOnlyBySuffix={settings.OmniSharp.InlayHints.SuppressForParametersThatDifferOnlyBySuffix}",
            $"RoslynExtensionsOptions:InlayHintsOptions:SuppressForParametersThatMatchMethodIntent={settings.OmniSharp.InlayHints.SuppressForParametersThatMatchMethodIntent}",
            $"RoslynExtensionsOptions:InlayHintsOptions:SuppressForParametersThatMatchArgumentName={settings.OmniSharp.InlayHints.SuppressForParametersThatMatchArgumentName}",
            $"RoslynExtensionsOptions:InlayHintsOptions:EnableForTypes={settings.OmniSharp.InlayHints.EnableTypes}",
            $"RoslynExtensionsOptions:InlayHintsOptions:ForImplicitVariableTypes={settings.OmniSharp.InlayHints.EnableImplicitVariableTypes}",
            $"RoslynExtensionsOptions:InlayHintsOptions:ForLambdaParameterTypes={settings.OmniSharp.InlayHints.EnableLambdaParameterTypes}",
            $"RoslynExtensionsOptions:InlayHintsOptions:ForImplicitObjectCreation={settings.OmniSharp.InlayHints.EnableImplicitObjectCreation}"
        };

        if (codeToolingLanguage.UsesEnglish)
        {
            // Last, because OmniSharp builds older than 1.39.14 stop reading options at one they don't know.
            args.Add($"--locale {CodeToolingLanguage.EnglishCultureName}");
        }

        var argsString = args.JoinToString(" ");

        var dotNetSdk = GetDotNetSdkForScript();

        EnsureRequiredRuntimeIsInstalled(executablePath!, dotNetSdk?.RootDirectoryPath);

        var omniSharpServer = omniSharpServerFactory.CreateStdioServerFromNewProcess(
            executablePath!,
            Project.ProjectDirectoryPath.Path,
            argsString,
            dotNetSdk);

        _logger.LogDebug(
            "Starting omnisharp server\nFrom path: {OmniSharpExePath}\nProject dir: {ProjDirPath}\nWith args: {Args}\n.NET root: {DotNetRootDir}\nSDK version: {SdkVersion}",
            executablePath,
            Project.ProjectDirectoryPath,
            argsString,
            dotNetSdk?.RootDirectoryPath,
            dotNetSdk?.Version ?? "newest installed");

        await omniSharpServer.StartAsync();

        omniSharpServer.OnProcessUnexpectedExit = HandleProcessUnexpectedExit;
        _omniSharpServer = omniSharpServer;
        _backgroundTasksCts = new CancellationTokenSource();
        var projectLoadedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _projectLoadedTcs = projectLoadedTcs;
        _lastSuccessfulStart = DateTime.UtcNow;

        // Gate all OmniSharp communication until the project is loaded
        omniSharpServer.SubscribeToEvent(EventTypes.ProjectAdded, _ =>
        {
            projectLoadedTcs.TrySetResult();
            return Task.CompletedTask;
        });
        omniSharpServer.SubscribeToEvent(EventTypes.ProjectChanged, _ =>
        {
            projectLoadedTcs.TrySetResult();
            return Task.CompletedTask;
        });

        // Fallback: open the gate if OmniSharp doesn't fire ProjectAdded/ProjectChanged
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), _backgroundTasksCts.Token);
                projectLoadedTcs.TrySetResult();
            }
            catch (OperationCanceledException)
            {
            }
        }, _backgroundTasksCts.Token);

        _ = PublishReadyWhenProjectLoadedAsync(projectLoadedTcs.Task, omniSharpServer);

        if (!string.IsNullOrWhiteSpace(environment.Script.Code) || environment.Script.DataConnection != null)
        {
            var ct = _backgroundTasksCts.Token;
            var bufferUpdated = 0;
            var projectEventTokens = new List<IDisposable>(2);

            async Task UpdateBuffersOnProjectEvent(JsonNode _)
            {
                if (Interlocked.CompareExchange(ref bufferUpdated, 1, 0) != 0)
                    return;

                try
                {
                    var dataConnection = environment.Script.DataConnection;

                    bool canLoadWithoutScaffolding =
                        dataConnection == null
                        || await dataConnectionResourcesCache.HasCachedResourcesAsync(
                            dataConnection.Id,
                            environment.Script.Config.TargetFrameworkVersion
                        );

                    if (canLoadWithoutScaffolding)
                    {
                        await UpdateOmniSharpCodeBufferWithDataConnectionAsync(dataConnection);
                    }
                    else
                    {
                        // Scaffolding can take a while, so the code is loaded first for completions to work meanwhile
                        await UpdateOmniSharpCodeBufferAsync();
                        UpdateDataConnectionBuffersInBackground(dataConnection, "after OmniSharp server started");
                    }

                    foreach (var token in projectEventTokens)
                    {
                        token.Dispose();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Failed to update OmniSharp buffers after project loaded");
                    Interlocked.Exchange(ref bufferUpdated, 0);
                }
            }

            projectEventTokens.Add(omniSharpServer.SubscribeToEvent(EventTypes.ProjectAdded,
                UpdateBuffersOnProjectEvent));
            projectEventTokens.Add(omniSharpServer.SubscribeToEvent(EventTypes.ProjectChanged,
                UpdateBuffersOnProjectEvent));

            // Fallback if no event fires
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(20), ct);
                    if (Interlocked.CompareExchange(ref bufferUpdated, 0, 0) == 0)
                    {
                        _logger.LogWarning(
                            "No ProjectAdded/ProjectChanged event received within 20s, updating buffers as fallback");
                        projectLoadedTcs.TrySetResult();
                        await UpdateBuffersOnProjectEvent(null!);
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }, ct);
        }

        await eventBus.PublishAsync(new OmniSharpServerStartedEvent(this));
    }

    private OmniSharpDotNetSdk? GetDotNetSdkForScript()
    {
        // Pass the script's own SDK so OmniSharp doesn't choose one itself. Left alone, it uses the newest SDK
        // installed, which can fail to load the .NET types of a script targeting an older .NET.
        var sdk = dotNetInfo.LocateLatestSdkForFramework(environment.Script.Config.TargetFrameworkVersion);
        if (sdk != null)
        {
            return new OmniSharpDotNetSdk(sdk.DotNetRootDirectory!, sdk.Version.ToString());
        }

        var dotNetRootDir = dotNetInfo.LocateDotNetRootDirectory();
        return dotNetRootDir != null ? new OmniSharpDotNetSdk(dotNetRootDir) : null;
    }

    /// <summary>
    /// Throws an <see cref="OmniSharpRuntimeMissingException"/> when the .NET root OmniSharp will run from lacks the
    /// runtime it needs. Without this, the process exits at once and the user only learns that it failed to start.
    /// </summary>
    private void EnsureRequiredRuntimeIsInstalled(string executablePath, string? dotNetRoot)
    {
        var requirement = OmniSharpRuntimeRequirement.Read(executablePath, _logger);

        if (requirement == null || requirement.IsMet(dotNetInfo, dotNetRoot))
        {
            return;
        }

        _logger.LogError(
            "OmniSharp at {OmniSharpExePath} needs the {Runtime}, which is not installed in the .NET root: {DotNetRootDir}",
            executablePath,
            requirement,
            dotNetRoot ?? "(none found)");

        throw new OmniSharpRuntimeMissingException(requirement);
    }

    private async Task PublishReadyWhenProjectLoadedAsync(Task projectLoaded, IOmniSharpStdioServer server)
    {
        try
        {
            await projectLoaded;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!server.IsProcessRunning())
        {
            return;
        }

        try
        {
            _logger.LogDebug("OmniSharp server is ready for script {ScriptId}", environment.Script.Id);
            await eventBus.PublishAsync(new OmniSharpServerReadyEvent(environment.Script.Id));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish that the OmniSharp server is ready for script {ScriptId}",
                environment.Script.Id);
        }
    }

    private async Task StopOmniSharpServerAsync()
    {
        if (_backgroundTasksCts != null)
        {
            await _backgroundTasksCts.CancelAsync();
            _backgroundTasksCts.Dispose();
            _backgroundTasksCts = null;
        }

        if (_projectLoadedTcs != null)
        {
            _projectLoadedTcs.TrySetCanceled();
            _projectLoadedTcs = null;
        }

        if (_omniSharpServer == null)
        {
            return;
        }

        _omniSharpServer.OnProcessUnexpectedExit = null;
        await _omniSharpServer.StopAsync();

        _omniSharpServer = null;

        await eventBus.PublishAsync(new OmniSharpServerStoppedEvent(this));
    }

    private void HandleProcessUnexpectedExit()
    {
        if (Interlocked.CompareExchange(ref _isRestarting, 1, 0) != 0)
        {
            return;
        }

        _logger.LogWarning(
            "OmniSharp server process exited unexpectedly for script {ScriptId}. Attempting auto-restart...",
            environment.Script.Id);

        // Reset counter if the server was stable long enough
        if (DateTime.UtcNow - _lastSuccessfulStart > _autoRestartStabilityThreshold)
        {
            _autoRestartCount = 0;
        }

        _autoRestartCount++;

        if (_autoRestartCount > MaxAutoRestartAttempts)
        {
            _logger.LogError(
                "OmniSharp server for script {ScriptId} has crashed {Count} times. Not restarting. Use manual restart.",
                environment.Script.Id, _autoRestartCount);

            Interlocked.Exchange(ref _isRestarting, 0);
            _ = eventBus.PublishAsync(new OmniSharpServerStoppedEvent(this));
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                // Cancel old background tasks first so they can't fire against a null server
                if (_backgroundTasksCts != null)
                {
                    await _backgroundTasksCts.CancelAsync();
                    _backgroundTasksCts.Dispose();
                    _backgroundTasksCts = null;
                }

                if (_projectLoadedTcs != null)
                {
                    _projectLoadedTcs.TrySetCanceled();
                    _projectLoadedTcs = null;
                }

                // Unsubscribe from the dead server before dropping the reference
                var deadServer = _omniSharpServer;
                if (deadServer != null)
                {
                    deadServer.OnProcessUnexpectedExit = null;
                }

                _omniSharpServer = null;

                await StartOmniSharpServerAsync();

                _logger.LogInformation(
                    "OmniSharp server auto-restarted successfully for script {ScriptId} (attempt {Count}/{Max})",
                    environment.Script.Id, _autoRestartCount, MaxAutoRestartAttempts);

                await eventBus.PublishAsync(new OmniSharpServerRestartedEvent(this));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to auto-restart OmniSharp server for script {ScriptId} (attempt {Count}/{Max})",
                    environment.Script.Id, _autoRestartCount, MaxAutoRestartAttempts);

                await eventBus.PublishAsync(new OmniSharpServerStoppedEvent(this));
            }
            finally
            {
                Interlocked.Exchange(ref _isRestarting, 0);
            }
        });
    }

    private bool IsValidServerExecutablePath(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            _logger.LogError(
                "Could not locate the OmniSharp Server executable. OmniSharp functionality will be disabled");
            return false;
        }

        if (!File.Exists(executablePath))
        {
            _logger.LogError("OmniSharp executable path does not exist at: {OmniSharpExecutablePath}. " +
                             "OmniSharp functionality will not be enabled", executablePath);
            return false;
        }

        return true;
    }


    # region Event Handlers

    internal void InitializeEventHandlers()
    {
        Subscribe<ScriptCodeUpdatedEvent>(async ev =>
        {
            if (ev.Script.Id != environment.Script.Id) return;
            await UpdateOmniSharpCodeBufferAsync();
        });

        Subscribe<ScriptTargetFrameworkVersionUpdatedEvent>(async ev =>
        {
            if (ev.Script.Id != environment.Script.Id) return;

            await Project.RemoveDataConnectionReferencesAsync();
            await Project.UpdateTargetFrameworkAsync(ev.NewVersion);
            await Project.RestoreAsync();

            // OmniSharp must be restarted because the SDK it uses is set at startup and cannot be changed without a restart.
            await RestartAsync();

            // When target framework version changes, we need to update OmniSharp's data connection assembly references
            if (ev.Script.DataConnection != null)
            {
                UpdateDataConnectionBuffersInBackground(ev.Script.DataConnection, "after target framework change");
            }
        });

        Subscribe<ScriptOptimizationLevelUpdatedEvent>(async ev =>
        {
            if (ev.Script.Id != environment.Script.Id) return;

            await SetPreprocessorSymbolsAsync();
            await NotifyOmniSharpServerProjectFileChangedAsync();

            // Which #load directives count can depend on the symbols, in #if blocks
            await UpdateOmniSharpCodeBufferAsync(publishCompletedEvent: false);

            await eventBus.PublishAsync(new OmniSharpAsyncBufferUpdateCompletedEvent(environment.Script.Id));
        });

        Subscribe<ScriptUseAspNetUpdatedEvent>(async ev =>
        {
            if (ev.Script.Id != environment.Script.Id) return;

            await Project.SetProjectAttributeAsync(
                "Sdk",
                DotNetCSharpProject.GetProjectSdkName(ev.NewValue ? DotNetSdkPack.AspNetApp : DotNetSdkPack.NetApp));
            await NotifyOmniSharpServerProjectFileChangedAsync();
            await eventBus.PublishAsync(new OmniSharpAsyncBufferUpdateCompletedEvent(environment.Script.Id));
        });

        Subscribe<ScriptNamespacesUpdatedEvent>(async ev =>
        {
            if (ev.Script.Id != environment.Script.Id) return;
            await UpdateOmniSharpCodeBufferAsync();
        });

        Subscribe<ScriptReferencesUpdatedEvent>(async ev =>
        {
            if (ev.Script.Id != environment.Script.Id) return;

            if (!ev.Added.Any() && !ev.Removed.Any()) return;

            await SyncScriptReferencesAsync(afterRun: false);
        });

        // What a reference to an assembly file or to a folder comes to follows the project it comes from: a
        // rebuild can add and remove assemblies. A run takes that in, so the editor should too.
        Subscribe<ScriptRanEvent>(async ev =>
        {
            if (ev.ScriptEnvironment.Script.Id != environment.Script.Id) return;

            await SyncScriptReferencesAsync(afterRun: true);
        });

        Subscribe<DataConnectionResourcesUpdatedEvent>(ev =>
        {
            // The script's own connection, not the event's: a generation that started before the connection was
            // edited carries the old details, and loading with those would scaffold them again.
            var dataConnection = environment.Script.DataConnection;

            if (dataConnection == null
                || ev.DataConnection.Id != dataConnection.Id
                || ev.TargetFrameworkVersion != environment.Script.Config.TargetFrameworkVersion)
            {
                return Task.CompletedTask;
            }

            UpdateDataConnectionBuffersInBackground(dataConnection, "after resource update");
            return Task.CompletedTask;
        });

        Subscribe<DataConnectionResourcesInvalidatedEvent>(ev =>
        {
            var dataConnection = environment.Script.DataConnection;

            if (dataConnection == null || ev.DataConnectionId != dataConnection.Id)
            {
                return Task.CompletedTask;
            }

            UpdateDataConnectionBuffersInBackground(dataConnection, "after resources were invalidated");
            return Task.CompletedTask;
        });

        Subscribe<ScriptDataConnectionChangedEvent>(ev =>
        {
            if (ev.Script.Id != environment.Script.Id) return Task.CompletedTask;

            UpdateDataConnectionBuffersInBackground(ev.DataConnection, "after connection change");
            return Task.CompletedTask;
        });
    }

    private void UpdateDataConnectionBuffersInBackground(DataConnection? dataConnection, string reason)
    {
        var ct = BackgroundCancellationToken;

        Task.Run(async () =>
        {
            try
            {
                await UpdateOmniSharpCodeBufferWithDataConnectionAsync(dataConnection);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Failed to update OmniSharp data connection buffers {Reason}", reason);
            }
        }, ct);
    }

    /// <summary>
    /// Brings the project's references in line with the script's and tells OmniSharp if the project changed.
    /// </summary>
    /// <param name="afterRun">
    /// Whether this is after a run, where the script's references are the same as before and only the assembly
    /// files they come to may have changed. Nothing else is touched then, and OmniSharp is only told when
    /// something did change, so that a run that changes nothing costs the editor nothing.
    /// </param>
    private async Task SyncScriptReferencesAsync(bool afterRun)
    {
        bool changed;

        try
        {
            changed = await Project.SyncScriptReferencesAsync(assemblyFilesOnly: afterRun);
        }
        catch
        {
            // A sync that failed part of the way through may still have changed the project
            await NotifyScriptReferencesChangedAsync();
            throw;
        }

        if (changed || !afterRun)
        {
            await NotifyScriptReferencesChangedAsync();
        }
    }

    private async Task NotifyScriptReferencesChangedAsync()
    {
        await NotifyOmniSharpServerProjectFileChangedAsync();
        await eventBus.PublishAsync(new OmniSharpAsyncBufferUpdateCompletedEvent(environment.Script.Id));
    }

    private void Subscribe<TEvent>(Func<TEvent, Task> handler) where TEvent : class, IEvent
    {
        var token = eventBus.Subscribe<TEvent>(ev =>
        {
            if (_omniSharpServer != null && _backgroundTasksCts is { IsCancellationRequested: false })
            {
                _ = handler(ev).ContinueWith(t =>
                {
                    if (t.Exception != null)
                    {
                        _logger.LogError(t.Exception.InnerException ?? t.Exception,
                            "Error in OmniSharp event handler for {EventType}",
                            typeof(TEvent).Name);
                    }
                }, TaskContinuationOptions.OnlyOnFaulted);
            }

            return Task.CompletedTask;
        });
        _subscriptionTokens.Add(token);
    }

    #endregion

    /// <summary>
    /// Waits until OmniSharp has loaded its project (signaled by ProjectAdded/ProjectChanged).
    /// All buffer updates and project notifications should await this before sending requests.
    /// </summary>
    private async Task WaitForProjectLoadedAsync()
    {
        if (_projectLoadedTcs is { Task.IsCompleted: false })
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await _projectLoadedTcs.Task.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Timed out waiting for OmniSharp project to load");
            }
        }
    }

    /// <summary>
    /// Writes parsed script code to the project's .cs files on disk before OmniSharp starts,
    /// so OmniSharp picks up the correct code during its initial project load.
    /// </summary>
    private void WriteInitialCodeToDisk()
    {
        _codeParsingOptions.IncludeAspNetUsings = environment.Script.Config.UseAspNet;
        var parsingResult = codeParser.Parse(environment.Script, options: _codeParsingOptions);
        SetLoadedCode(parsingResult);

        var userCode = parsingResult.UserProgram.Code.Value;
        File.WriteAllText(Project.UserProgramFilePath,
            !string.IsNullOrWhiteSpace(userCode) ? userCode : "//");

        var usings = parsingResult.GetFullProgram().GetAllUsings()
            .Select(u => u.ToCodeString(true))
            .JoinToString(Environment.NewLine);
        var bootstrapperCode = $"{usings}\n\n{parsingResult.BootstrapperProgram.Code.ToCodeString()}";
        File.WriteAllText(Project.BootstrapperProgramFilePath, bootstrapperCode);
    }

    private async Task UpdateOmniSharpCodeBufferAsync(bool publishCompletedEvent = true)
    {
        await WaitForProjectLoadedAsync();

        var script = environment.Script;
        _codeParsingOptions.IncludeAspNetUsings = script.Config.UseAspNet;

        IReadOnlyList<Reference> loadedReferencesBefore;

        // One update at a time from parsing to OmniSharp having the code, so that what LoadedCode says is about the
        // code OmniSharp has, when the script and a file it loads change at once
        await _codeBufferUpdateLock.WaitAsync();
        try
        {
            var parsingResult = codeParser.Parse(script, options: _codeParsingOptions);
            loadedReferencesBefore = LoadedCode?.Loads.References ?? [];
            SetLoadedCode(parsingResult);
            await UpdateOmniSharpCodeBufferWithBootstrapperProgramAsync(parsingResult);
            await UpdateOmniSharpCodeBufferWithUserProgramAsync(parsingResult);
        }
        finally
        {
            _codeBufferUpdateLock.Release();
        }

        // A #load directive that was added, removed or changed, or a loaded file that changed, can change what the
        // script references
        if (!loadedReferencesBefore.ToHashSet().SetEquals(LoadedCode?.Loads.References ?? []))
        {
            await SyncScriptReferencesAsync(afterRun: false);
        }

        if (publishCompletedEvent)
        {
            await eventBus.PublishAsync(new OmniSharpAsyncBufferUpdateCompletedEvent(environment.Script.Id));
        }
    }

    private void SetLoadedCode(CodeParsingResult parsingResult)
    {
        LoadedCode = parsingResult.ExpandedUserCode;
        // Every file a directive names, so that one the script cannot load yet is picked up when it is fixed or made
        WatchLoadedFiles(LoadedCode?.Loads.Paths.ToHashSet() ?? []);
    }

    /// <summary>
    /// Watches the files the script loads with <c>#load</c> directives, so that OmniSharp gets what they have
    /// when one of them is changed, outside NetPad as a rule, and not only the next time the script is.
    /// </summary>
    private void WatchLoadedFiles(HashSet<string> filePaths)
    {
        lock (_loadedFileWatchers)
        {
            foreach (var path in _loadedFileWatchers.Keys.Where(p => !filePaths.Contains(p)).ToArray())
            {
                _loadedFileWatchers[path].Dispose();
                _loadedFileWatchers.Remove(path);
            }

            if (_omniSharpServer == null)
            {
                return;
            }

            foreach (var path in filePaths.Where(p => !_loadedFileWatchers.ContainsKey(p)))
            {
                if (!Directory.Exists(Path.GetDirectoryName(path)))
                {
                    continue;
                }

                try
                {
                    var watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
                    };

                    // An editor that saves a file can change it several times in a row
                    var onChanged = _onLoadedFileChanged ??= new Func<Task>(UpdateAfterLoadedFileChangedAsync)
                        .DebounceAsync();

                    watcher.Changed += (_, _) => onChanged();
                    watcher.Created += (_, _) => onChanged();
                    watcher.Deleted += (_, _) => onChanged();
                    watcher.Renamed += (_, _) => onChanged();
                    watcher.EnableRaisingEvents = true;

                    _loadedFileWatchers.Add(path, watcher);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not watch loaded file {Path} for changes", path);
                }
            }
        }
    }

    private async Task UpdateAfterLoadedFileChangedAsync()
    {
        if (_omniSharpServer == null || _backgroundTasksCts is not { IsCancellationRequested: false })
        {
            return;
        }

        try
        {
            await UpdateOmniSharpCodeBufferAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update OmniSharp after a loaded file changed");
        }
    }

    /// <summary>
    /// The script's code as the editor has it.
    /// </summary>
    internal string ScriptCode => environment.Script.Code;

    /// <summary>
    /// Code of the script as the editor has it, made into the code OmniSharp has, with what the script loads with
    /// <c>#load</c> directives put in. Null when the script loads nothing.
    /// </summary>
    internal ExpandedScriptCode? ExpandLoads(string code) => LoadedCode?.Loads.Expand(code);

    private async Task UpdateOmniSharpCodeBufferWithUserProgramAsync(CodeParsingResult parsingResult)
    {
        await UpdateBufferAsync(Project.UserProgramFilePath, parsingResult.UserProgram.Code.Value);
    }

    private async Task UpdateOmniSharpCodeBufferWithBootstrapperProgramAsync(CodeParsingResult parsingResult)
    {
        var usings = parsingResult.GetFullProgram().GetAllUsings()
            .Select(u => u.ToCodeString(true))
            .JoinToString(Environment.NewLine);

        var bootstrapperProgramCode = $"{usings}\n\n{parsingResult.BootstrapperProgram.Code.ToCodeString()}";

        await UpdateBufferAsync(Project.BootstrapperProgramFilePath, bootstrapperProgramCode);
    }

    private async Task UpdateOmniSharpCodeBufferWithDataConnectionAsync(DataConnection? dataConnection)
    {
        await WaitForProjectLoadedAsync();

        var connectionResources = dataConnection == null
            ? null
            : await dataConnectionResourcesCache.GetResourcesAsync(
                dataConnection,
                environment.Script.Config.TargetFrameworkVersion);

        List<Reference> references = [];

        if (connectionResources?.RequiredReferences?.Length > 0)
        {
            references.AddRange(connectionResources.RequiredReferences);
        }

        if (connectionResources?.Assembly != null)
        {
            references.Add(new AssemblyImageReference(connectionResources.Assembly));
        }

        await Project.UpdateReferencesFromDataConnectionAsync(dataConnection, references);
        await NotifyOmniSharpServerProjectFileChangedAsync();
        await UpdateOmniSharpCodeBufferWithDataConnectionProgramAsync(connectionResources?.SourceCode);
        await UpdateOmniSharpCodeBufferAsync(publishCompletedEvent: false);

        // Notify project file changed again
        await NotifyOmniSharpServerProjectFileChangedAsync();

        await eventBus.PublishAsync(new OmniSharpAsyncBufferUpdateCompletedEvent(environment.Script.Id));
    }

    private async Task UpdateOmniSharpCodeBufferWithDataConnectionProgramAsync(DataConnectionSourceCode? sourceCode)
    {
        string? dataConnectionProgramCode = null;

        if (sourceCode != null)
        {
            dataConnectionProgramCode = sourceCode.ApplicationCode.ToCodeString(true);
        }

        await UpdateBufferAsync(Project.DataConnectionProgramFilePath, dataConnectionProgramCode);
    }

    private async Task NotifyOmniSharpServerProjectFileChangedAsync()
    {
        await WaitForProjectLoadedAsync();

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            await OmniSharpServer.SendAsync(new[]
            {
                new FilesChangedRequest
                {
                    FileName = Project.ProjectFilePath.Path,
                    ChangeType = FileChangeType.Create
                }
            }, cts.Token);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to notify OmniSharp server that project file changed");
            throw;
        }
    }

    private async Task UpdateBufferAsync(string filePath, string? buffer)
    {
        var semaphore = _bufferUpdateSemaphores.GetOrAdd(filePath, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync();

        try
        {
            buffer = !string.IsNullOrWhiteSpace(buffer) ? buffer : "//";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            await OmniSharpServer.SendAsync(new UpdateBufferRequest
            {
                FileName = filePath,
                Buffer = buffer
            }, cts.Token);
        }
        catch (Exception e)
        {
            logger.LogError(e, "Failed to update OmniSharp server buffer for file: '{FilePath}'", filePath);
            throw;
        }
        finally
        {
            semaphore.Release();
        }
    }
}
