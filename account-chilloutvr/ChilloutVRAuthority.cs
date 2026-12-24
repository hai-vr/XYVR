using Newtonsoft.Json;
using XYVR.Core;
using XYVR.Login;

namespace XYVR.AccountAuthority.ChilloutVR;

public class ChilloutVRAuthority : IAuthority
{
    public ConnectorType GetConnectorType()
    {
        return ConnectorType.ChilloutVRAPI;
    }

    public Task<ILoginService> NewLoginService()
    {
        return Task.FromResult<ILoginService>(new ChilloutVRLoginService());
    }

    public Task<IDataCollection> NewDataCollection(IndividualRepository repository, ICredentialsStorage credentialsStorage, IResponseCollector storage)
    {
        return Task.FromResult<IDataCollection>(new ChilloutVRDataCollection(repository, credentialsStorage, storage));
    }

    public Task<ILiveMonitoring> NewLiveMonitoring(LiveStatusMonitoring monitoring, ICredentialsStorage credentialsStorage)
    {
        return Task.FromResult<ILiveMonitoring>(new ChilloutVRLiveMonitoring(monitoring, credentialsStorage));
    }

    public async Task<ImmutableNonIndexedAccount> ResolveCallerAccount(ICredentialsStorage credentialsStorage)
    {
        // The live updates tell about ourselves among the contacts, so we need to know which one we are.
        var session__sensitive = JsonConvert.DeserializeObject<ChilloutVRAuthStorage>(await credentialsStorage.RequireCookieOrToken())!;
        return new ImmutableNonIndexedAccount
        {
            qualifiedAppName = QualifiedAppName,
            inAppIdentifier = session__sensitive.userId,
            inAppDisplayName = session__sensitive.username
        };
    }

    public Task SaveWhateverNecessary()
    {
        return Task.CompletedTask;
    }

    public const string QualifiedAppName = "chilloutvr";
}