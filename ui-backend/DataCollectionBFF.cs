using System.Runtime.InteropServices;
using Newtonsoft.Json;
using XYVR.Core;
using XYVR.Login;
using XYVR.Scaffold;

namespace XYVR.UI.Backend;

[ComVisible(true)]
public interface IDataCollectionBFF
{
    Task<string> GetCurrentDataCollectionProgress();
    Task<string> GetConnectors();
    Task<string> GetNetworkUsage();
    Task<string> CreateConnector(string connectorType);
    Task DeleteConnector(string guid);
    Task<string> AddServer(string guid, string address);
    Task RemoveServer(string guid, string address);
    Task<string> CreateServerFileConnector();
    Task<string> SetServerFile(string guid, string path);
    Task SetThumbnailHosts(string guid, bool acceptAny, string hosts);
    Task<string> TryLogin(string guid, string login__sensitive, string password__sensitive, string? twoFactorCode__sensitive, bool stayLoggedIn);
    Task<string> TryTwoFactor(string guid, bool isTwoFactorEmail, string twoFactorCode__sensitive, bool stayLoggedIn);
    Task<string> TryLogout(string guid);
    Task StartDataCollection();
    Task StartDataCollectionFor(string guid);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public class DataCollectionBFF : IDataCollectionBFF
{
    private readonly AppLifecycle _appLifecycle;
    private readonly JsonSerializerSettings _serializer;
    private static readonly SemaphoreSlim Lock = new(1, 1);
    
    private bool _isRunningDataCollection;
    private IncrementalEnumerationTracker? _lastDataCollectionTracker;

    public DataCollectionBFF(AppLifecycle appLifecycle)
    {
        _appLifecycle = appLifecycle;
        _serializer = BFFUtils.NewSerializer();
    }

    /// Every connection that isn't limited to manual updates.
    public async Task StartDataCollection() => await RunDataCollection(connector => connector.refreshMode != RefreshMode.ManualUpdatesOnly);

    /// One connection, which was asked for by name: its refresh mode doesn't matter.
    public async Task StartDataCollectionFor(string guid) => await RunDataCollection(connector => connector.guid == guid);

    private async Task RunDataCollection(Func<Connector, bool> included) => await BFFUtils.LogErrors(this, async () =>
    {
        if (_isRunningDataCollection) return;
        if (!await Lock.WaitAsync(TimeSpan.FromSeconds(1))) return;

        try
        {
            _isRunningDataCollection = true;

            var repository = _appLifecycle.IndividualRepository;
            var connectors = _appLifecycle.ConnectorsMgt;
            var credentials = _appLifecycle.CredentialsMgt;
            var storage = new ResponseCollectionStorage();

            var dataCollection = new CompoundDataCollection(repository, (await Task.WhenAll(connectors.Connectors
                    .Where(included)
                    .Select(async connector => await credentials.GetConnectedDataCollectionOrNull(connector, repository, storage))
                    .ToList()))
                .Where(collection => collection != null)
                .Cast<IDataCollection>()
                .ToList()) as IDataCollection;

            await dataCollection.IncrementalUpdateRepository(new UIProgressJobHandler(repository,
                async individual =>
                {
                    await _appLifecycle.SendEventToReact(FrontEvents.EventForIndividualUpdated, FrontIndividual.FromCore(individual, _appLifecycle.LiveStatusMonitoring, _appLifecycle.ProfileIllustrationRepository));
                },
                async tracker =>
                {
                    _lastDataCollectionTracker = tracker;
                    await _appLifecycle.SendEventToReact(FrontEvents.EventForDataCollectionUpdated, FrontProgressTracker.FromCore(tracker));
                }
            ));
            await Scaffolding.SaveRepository(repository);
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
        finally
        {
            _lastDataCollectionTracker = null;
            _isRunningDataCollection = false;
            Lock.Release();
            // Also after a failure, or the interface would keep showing progress and not offer to start again.
            await _appLifecycle.SendEventToReact(FrontEvents.EventForDataCollectionUpdated, null);
        }
    });

    public Task<string> GetCurrentDataCollectionProgress()
    {
        if (_lastDataCollectionTracker == null) return Task.FromResult<string>(null!);
        return Task.FromResult(ToJSON(FrontProgressTracker.FromCore(_lastDataCollectionTracker)));
    }

    public async Task<string> GetConnectors() => await BFFUtils.LogErrors(this, async () =>
    {
        var connectors = _appLifecycle.ConnectorsMgt.Connectors;
        
        var connectorF = (await Task.WhenAll(connectors
            .Select(async connector => FrontConnector.FromCore(connector, await _appLifecycle.CredentialsMgt.IsLoggedInWithoutRequest(connector)))
            .ToList())).ToList();
        
        return ToJSON(connectorF);
    });

    /// By connector GUID. Server files are left out, as reading them does not use the network.
    public async Task<string> GetNetworkUsage() => await BFFUtils.LogErrors(this, () =>
    {
        var usage = _appLifecycle.ConnectorsMgt.Connectors.ToArray()
            .Where(connector => connector.serverFile == null && connector.type != ConnectorType.Offline)
            .ToDictionary(connector => connector.guid, connector => _appLifecycle.NetworkUsages.Of(connector.guid).Totals());

        return Task.FromResult(ToJSON(usage));
    });

    public async Task<string> CreateConnector(string connectorType) => await BFFUtils.LogErrors(this, async () =>
    {
        var newConnector = _appLifecycle.ConnectorsMgt.CreateNewConnector(Enum.Parse<ConnectorType>(connectorType));
        await Scaffolding.SaveConnectors(_appLifecycle.ConnectorsMgt);
        
        return ToJSON(newConnector);
    });

    public async Task<string> CreateServerFileConnector() => await BFFUtils.LogErrors(this, async () =>
    {
        var newConnector = _appLifecycle.ConnectorsMgt.CreateServerFileConnector();
        await Scaffolding.SaveConnectors(_appLifecycle.ConnectorsMgt);

        return ToJSON(newConnector);
    });

    public async Task DeleteConnector(string guid) => await BFFUtils.LogErrors(this, async () =>
    {
        _appLifecycle.ConnectorsMgt.DeleteConnector(guid);
        await Scaffolding.SaveConnectors(_appLifecycle.ConnectorsMgt);
        _appLifecycle.BasisServerMonitoring.Refresh();
        _appLifecycle.ServerFileMonitoring.Refresh();
    });

    /// Returns an empty string, or why the server could not be added.
    public async Task<string> AddServer(string guid, string address) => await BFFUtils.LogErrors(this, async () =>
    {
        if (!_appLifecycle.ConnectorsMgt.AddServer(guid, address)) return "Not a server address. Use host or host:port.";

        await Scaffolding.SaveConnectors(_appLifecycle.ConnectorsMgt);
        _appLifecycle.BasisServerMonitoring.Refresh();
        return "";
    });

    public async Task RemoveServer(string guid, string address) => await BFFUtils.LogErrors(this, async () =>
    {
        _appLifecycle.ConnectorsMgt.RemoveServer(guid, address);
        await Scaffolding.SaveConnectors(_appLifecycle.ConnectorsMgt);
        _appLifecycle.BasisServerMonitoring.Refresh();
    });

    /// Returns an empty string, or why the file could not be set.
    public async Task<string> SetServerFile(string guid, string path) => await BFFUtils.LogErrors(this, async () =>
    {
        if (!_appLifecycle.ConnectorsMgt.SetServerFile(guid, path)) return "Not a full path to a file.";

        await Scaffolding.SaveConnectors(_appLifecycle.ConnectorsMgt);
        _appLifecycle.ServerFileMonitoring.Refresh();
        return "";
    });

    public async Task SetThumbnailHosts(string guid, bool acceptAny, string hosts) => await BFFUtils.LogErrors(this, async () =>
    {
        _appLifecycle.ConnectorsMgt.SetThumbnailHosts(guid, acceptAny, hosts);
        await Scaffolding.SaveConnectors(_appLifecycle.ConnectorsMgt);
        _appLifecycle.ServerFileMonitoring.Refresh();
    });

    public async Task<string> TryLogin(string guid, string login__sensitive, string password__sensitive, string? twoFactorCode__sensitive, bool stayLoggedIn) => await BFFUtils.LogErrors(this, async () =>
    {
        var connector = _appLifecycle.ConnectorsMgt.GetConnector(guid);
        var connectionResult = await _appLifecycle.CredentialsMgt.TryConnect(connector, new ConnectionAttempt
        {
            connector = connector,
            login__sensitive = login__sensitive,
            password__sensitive = password__sensitive,
            twoFactorCode__sensitive = twoFactorCode__sensitive,
            stayLoggedIn = stayLoggedIn
        });
        await ContinueLogin(connectionResult, stayLoggedIn);

        return ToJSON(connectionResult);
    });

    public async Task<string> TryLogout(string guid) => await BFFUtils.LogErrors(this, async () =>
    {
        try
        {
            var connector = _appLifecycle.ConnectorsMgt.GetConnector(guid);
            var connectionResult = await _appLifecycle.CredentialsMgt.TryLogout(connector);
            await Scaffolding.SaveCredentials(await _appLifecycle.CredentialsMgt.SerializeCredentials());

            return ToJSON(connectionResult);
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    });

    public async Task<string> TryTwoFactor(string guid, bool isTwoFactorEmail, string twoFactorCode__sensitive, bool stayLoggedIn) => await BFFUtils.LogErrors(this, async () =>
    {
        var connector = _appLifecycle.ConnectorsMgt.GetConnector(guid);
        var connectionResult = await _appLifecycle.CredentialsMgt.TryConnect(connector, new ConnectionAttempt
        {
            connector = connector,
            twoFactorCode__sensitive = twoFactorCode__sensitive,
            stayLoggedIn = stayLoggedIn,
            isTwoFactorEmail = isTwoFactorEmail
        });
        await ContinueLogin(connectionResult, stayLoggedIn);

        return ToJSON(connectionResult);
    });

    private async Task ContinueLogin(ConnectionAttemptResult connectionResult, bool stayLoggedIn)
    {
        if (connectionResult.type == ConnectionAttemptResultType.Success)
        {
            if (stayLoggedIn)
            {
                await Scaffolding.SaveCredentials(await _appLifecycle.CredentialsMgt.SerializeCredentials());
            }
            
            var connector = _appLifecycle.ConnectorsMgt.GetConnector(connectionResult.guid);
            connector.account = connectionResult.account;
            _appLifecycle.ConnectorsMgt.UpdateConnector(connector);
            
            await Scaffolding.SaveConnectors(_appLifecycle.ConnectorsMgt);
        }
    }

    private string ToJSON(object result)
    {
        return JsonConvert.SerializeObject(result, Formatting.None, _serializer);
    }
}