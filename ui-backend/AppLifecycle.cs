using XYVR.AccountAuthority.Basis;
using XYVR.Core;
using XYVR.Data.Collection;
using XYVR.Scaffold;
using XYVR.UI.Backend.AuxiliaryRepositories;

namespace XYVR.UI.Backend;

public class AppLifecycle
{
    public AppBFF AppBff { get; private set; } = null!;
    public DataCollectionBFF DataCollectionBff { get; private set; } = null!;
    public PreferencesBFF PreferencesBff { get; private set; } = null!;
    public LiveBFF LiveBff { get; private set; } = null!;

    public IndividualRepository IndividualRepository { get; private set; } = null!;
    public TagRepository TagRepository { get; private set; } = null!;
    public ConnectorManagement ConnectorsMgt { get; private set; } = null!;
    public CredentialsManagement CredentialsMgt { get; private set; } = null!;
    public NetworkUsages NetworkUsages { get; } = new();
    public LiveStatusMonitoring LiveStatusMonitoring { get; private set; } = null!;
    public LiveMonitoringAgent LiveMonitoringAgent { get; private set; } = null!;
    
    public BasisServerMonitoring BasisServerMonitoring { get; private set; } = null!;
    public ServerFileMonitoring ServerFileMonitoring { get; private set; } = null!;
    
    public ProfileIllustrationRepository ProfileIllustrationRepository { get; private set; } = null!;

    private List<IAuthority> _authorities = null!;

    private readonly Action<Action> _dispatchFn;
    private readonly Func<Func<Task>, Task> _dispatchAsyncFn;
    private Func<EventToSendToReact, Task> _scriptRunnerFn = null!;
    private CancellationTokenSource CancellationTokenSource;
    private bool _closed;

    private static readonly TimeSpan SlowClosingStepTimeout = TimeSpan.FromSeconds(2);

    public AppLifecycle(Action<Action> dispatchFn, Func<Func<Task>, Task> dispatchAsyncFn)
    {
        _dispatchFn = dispatchFn;
        _dispatchAsyncFn = dispatchAsyncFn;
    }

    public void WhenApplicationStarts(string[] args)
    {
        // Order matters
        Scaffolding.DefineSavePathFromArgsOrUseDefault(args);
        Scaffolding.CreateDirectoriesPertainingToSavePath();

        try
        {
            var lockfile = new FileLock(Scaffolding.LockfileFilePath);
            lockfile.AcquireLock();
        }
        catch (InvalidOperationException e)
        {
            // Do not use XYVRLogging here, this error is special.
            var error = "XYVR is already running on this save folder. To prevent data corruption, only one instance of XYVR can run at a time per save folder.";
            Console.Error.WriteLine(error);
            
            throw new InvalidOperationException(error, e);
        }
        
        Scaffolding.OpenDatabase();

        // Setting up the log file must be done after the lock has been acquired.
        XYVRLogging.SetupLogFile();
        // A crash would otherwise only be printed to the console, which may be gone by the time someone looks.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => XYVRLogging.ErrorWriteLine(this, $"Unhandled exception: {e.ExceptionObject}");
        XYVRLogging.WriteLine(this, "Application startup");
        XYVRLogging.WriteLine(this, $"Version is {VERSION.version}");
    }

    public async Task WhenWindowLoaded(Func<EventToSendToReact, Task> scriptRunnerFn)
    {
        _scriptRunnerFn = scriptRunnerFn;
        
        CancellationTokenSource = new();
        
        AppBff = new AppBFF(this);
        DataCollectionBff = new DataCollectionBFF(this);
        PreferencesBff = new PreferencesBFF(this);
        LiveBff = new LiveBFF(this);
        
        _authorities = await IAuthorityScaffolder.FindAll(CancellationTokenSource);
        
        IndividualRepository = new IndividualRepository(await Scaffolding.OpenRepository());
        TagRepository = new TagRepository(await Scaffolding.OpenTags());
        ConnectorsMgt = new ConnectorManagement(await Scaffolding.OpenConnectors());
        CredentialsMgt = new CredentialsManagement(await Scaffolding.OpenCredentials(), _authorities, NetworkUsages);
        LiveStatusMonitoring = new LiveStatusMonitoring();
        BasisServerMonitoring = new BasisServerMonitoring(LiveStatusMonitoring, ConnectorsMgt.WatchedServers, transferred: (address, bytes) =>
        {
            foreach (var guid in ConnectorsMgt.WatchersOf(address)) NetworkUsages.Of(guid).Add(bytes);
        });
        ServerFileMonitoring = new ServerFileMonitoring(LiveStatusMonitoring, ConnectorsMgt.WatchedServerFiles);
        LiveMonitoringAgent = new LiveMonitoringAgent(ConnectorsMgt, CredentialsMgt, LiveStatusMonitoring, CancellationTokenSource, BasisServerMonitoring, ServerFileMonitoring);
        
        ProfileIllustrationRepository = new ProfileIllustrationRepository(await Scaffolding.OpenProfileIllustrationStorage());

        _ = Task.Run(() => LiveBff.StartMonitoring()); // don't wait this;
    }

    /// Can be called more than once (Windows session end, then the window closing); only the first call closes the application.
    /// This may be called on the UI thread, which can't serve the dispatcher while it waits here: the steps run on other threads,
    /// and the ones that may wait on the network or the dispatcher have a time limit, as Windows only gives about 5 seconds at session end.
    public async Task WhenApplicationCloses()
    {
        if (_closed) return;
        _closed = true;
        
        XYVRLogging.WriteLine(this, "We're about to start the synchronous Task to close the application.");
        XYVRLogging.WriteLine(this, "Application is closing.");
        
        // The preferences are saved first, so that nothing slow can delay them.
        RunClosingStep("Saving...", "Executed PreferencesBff.OnClosed", () => PreferencesBff.OnClosed(), Timeout.InfiniteTimeSpan);
        
        // This will cause the live monitoring tokens to cancel.
        RunClosingStep("Stopping live monitoring...", "Executed LiveBff.OnClosed", () => LiveBff.OnClosed(), SlowClosingStepTimeout);
        
        // Saved after live monitoring stops (or gives up), as live monitoring fills the caches that the authorities save.
        RunClosingStep("Saving authorities...", "Saved all authorities", async () =>
        {
            foreach (var authority in _authorities)
            {
                await authority.SaveWhateverNecessary();
                XYVRLogging.WriteLine(this, $"Saved authority of type {authority.GetType().Name}");
            }
        }, Timeout.InfiniteTimeSpan);
        
        RunClosingStep("Cancelling token...", "Token cancelled", () => CancellationTokenSource.CancelAsync(), SlowClosingStepTimeout);
        
        XYVRLogging.WriteLine(this, "We waited for the closing steps to end.");
        Scaffolding.CloseDatabase();
        XYVRLogging.WriteLine(this, "We have closed the database. We are about to flush the log file; no more logs after that.");
        XYVRLogging.CleanupLogFile();
    }

    private void RunClosingStep(string startMessage, string endMessage, Func<Task> step, TimeSpan timeout)
    {
        XYVRLogging.WriteLine(this, startMessage);
        try
        {
            // Task.Run so that the step does not try to continue on the thread that is waiting for it.
            if (Task.Run(step).Wait(timeout))
            {
                XYVRLogging.WriteLine(this, endMessage);
            }
            else
            {
                XYVRLogging.ErrorWriteLine(this, $"Gave up waiting after {timeout.TotalSeconds} seconds: {startMessage}");
            }
        }
        catch (Exception exception)
        {
            // One failed step must not prevent the next ones from saving.
            var cause = exception.GetBaseException();
            XYVRLogging.ErrorWriteLine(this, $"WhenApplicationCloses raised an error: {cause.Message}");
            XYVRLogging.ErrorWriteLine(this, cause);
        }
    }

    public void Dispatch(Action action)
    {
        _dispatchFn.Invoke(action);
    }

    public async Task DispatchAsync(Func<Task> action)
    {
        await _dispatchAsyncFn.Invoke(action);
    }

    internal async Task SendEventToReact(string eventType__vulnerableToInjections, object? obj)
    {
        if (eventType__vulnerableToInjections.Contains('\'')) throw new ArgumentException("Event type cannot contain single quotes.");
    
        await _scriptRunnerFn(new EventToSendToReact(eventType__vulnerableToInjections, obj));
    }
}

public record EventToSendToReact(string eventType__vulnerableToInjections, object? obj);