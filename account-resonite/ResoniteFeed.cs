using XYVR.Core;

namespace XYVR.AccountAuthority.Resonite;

/// What the polling monitor needs from Resonite.
internal interface IResoniteFeed
{
    /// Opens a connection to the hub. It should be disposed soon, as the hub sends the updates of every public session.
    Task<IResoniteVisit> Visit(Func<UserStatusUpdate, Task> onStatus, Func<SessionUpdateJsonObject, Task> onSession);
    Task<SessionUpdateJsonObject[]> PublicSessions();
    Task<SessionUpdateJsonObject?> PublicSessionOrNull(string sessionId);
}

internal interface IResoniteVisit : IAsyncDisposable
{
    Task RequestStatus();
    Task ListenOnKey(string broadcastKey);
}

internal class ResoniteFeed(ICredentialsStorage credentialsStorage, string uid__sensitive) : IResoniteFeed
{
    private readonly ResoniteAPI _api = new(XYVRGuids.ForResoniteMachineId(), uid__sensitive, new DoNotStoreAnythingStorage(), credentialsStorage.NetworkUsage, useRateLimiting: false);

    public async Task<IResoniteVisit> Visit(Func<UserStatusUpdate, Task> onStatus, Func<SessionUpdateJsonObject, Task> onSession)
    {
        var client = new ResoniteSignalRClient(credentialsStorage.NetworkUsage);
        client.OnStatusUpdate += update => onStatus(update);
        client.OnSessionUpdate += update => onSession(update);

        var auth__sensitive = Newtonsoft.Json.JsonConvert.DeserializeObject<ResoniteAuthStorage>(await credentialsStorage.RequireCookieOrToken());
        try
        {
            await client.StartAsync(auth__sensitive!);
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }

        return new Visiting(client);
    }

    public Task<SessionUpdateJsonObject[]> PublicSessions() => _api.GetPublicSessions(DataCollectionReason.CollectSessionLocationInformation);

    public Task<SessionUpdateJsonObject?> PublicSessionOrNull(string sessionId) => _api.GetPublicSessionOrNull(sessionId, DataCollectionReason.CollectSessionLocationInformation);

    private class Visiting(ResoniteSignalRClient client) : IResoniteVisit
    {
        public Task RequestStatus() => client.SubmitRequestStatus();
        public Task ListenOnKey(string broadcastKey) => client.ListenOnKey(broadcastKey);
        public async ValueTask DisposeAsync() => await client.StopAsync();
    }
}
