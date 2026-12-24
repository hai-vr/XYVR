using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using XYVR.Core;

namespace XYVR.AccountAuthority.ChilloutVR;

internal class ChilloutVRLiveCommunicator
{
    private readonly ICredentialsStorage _credentialsStorage;
    private readonly string _callerInAppIdentifier;

    private ChilloutVRWebsocketClient _wsClient;
    private ChilloutVRAPI? _api;
    private bool _hasInitiatedDisconnect;
    private readonly ConnectionRoundCall _roundCall = new();

    private readonly Lock _queueLock = new();
    private readonly ConcurrentQueue<string> _fetchInstanceQueue = new();
    private Task _queueTask = Task.CompletedTask;

    public event CvrLiveUpdateReceived? OnLiveUpdateReceived;
    public delegate Task CvrLiveUpdateReceived(ImmutableLiveUserUpdate liveUserUpdate);

    public event CvrLiveSessionReceived? OnLiveSessionReceived;
    public delegate Task<ImmutableLiveSession> CvrLiveSessionReceived(ImmutableNonIndexedLiveSession liveSession);

    public event CvrContactsConfirmed? OnContactsConfirmed;
    public delegate Task CvrContactsConfirmed(IReadOnlySet<string> inAppIdentifiers);

    public ChilloutVRLiveCommunicator(ICredentialsStorage credentialsStorage, string callerInAppIdentifier)
    {
        _credentialsStorage = credentialsStorage;
        _callerInAppIdentifier = callerInAppIdentifier;
    }

    public async Task Connect()
    {
        _hasInitiatedDisconnect = false;

        if (_wsClient != null)
        {
            _wsClient.Disconnected -= WhenDisconnected;
            try { await _wsClient.Disconnect(); }
            catch
            { // ignored
            }

            try { _wsClient.Dispose(); }
            catch
            { // ignored
            }
            _wsClient = null;
        }

        _wsClient = new ChilloutVRWebsocketClient(_credentialsStorage.NetworkUsage);
        _wsClient.Connected += WhenConnected;
        _wsClient.MessageReceived += msg => WhenMessageReceived(msg);
        _wsClient.Disconnected += WhenDisconnected;

        _api ??= await InitializeAPI();

        var token__sensitive = await GetToken__sensitive();
        if (token__sensitive != null)
        {
            _ = _roundCall.Start(ReportContacts);
            await _wsClient.Connect(token__sensitive.username, token__sensitive.accessKey);
        }
    }

    private async Task ReportContacts(IReadOnlySet<string> inAppIdentifiers)
    {
        try
        {
            if (OnContactsConfirmed != null) await OnContactsConfirmed.Invoke(inAppIdentifiers);
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
        }
    }

    public async Task Disconnect()
    {
        _roundCall.Cancel();
        _hasInitiatedDisconnect = true;
        await _wsClient.Disconnect();
    }

    private void WakeUpQueue()
    {
        lock (_queueLock)
        {
            if (_queueTask.IsCompleted)
            {
                _queueTask = Task.Run(async () =>
                {
                    try
                    {
                        await ProcessQueue();
                    }
                    catch (Exception e)
                    {
                        XYVRLogging.ErrorWriteLine(this, e);
                        throw;
                    }
                });
            }
        }
    }


    private async Task ProcessQueue()
    {
        XYVRLogging.WriteLine(this, "Processing queue");
        _api ??= await InitializeAPI();

        while (_fetchInstanceQueue.Count > 0)
        {
            var anythingDequeued = _fetchInstanceQueue.TryDequeue(out var instanceId);
            if (anythingDequeued && instanceId != null)
            {
                var locationResponse = await _api.GetInstance(instanceId);
                if (locationResponse != null)
                {
                    if (OnLiveSessionReceived != null)
                    {
                        var location = locationResponse.data;
                        await OnLiveSessionReceived(new ImmutableNonIndexedLiveSession
                        {
                            namedApp = NamedApp.ChilloutVR,
                            qualifiedAppName = ChilloutVRAuthority.QualifiedAppName,
                            inAppSessionIdentifier = instanceId,

                            inAppSessionName = location.name,
                            inAppVirtualSpaceName = location.world.name,

                            inAppHost = new ImmutableLiveSessionHost
                            {
                                inAppHostIdentifier = location.owner.id,
                                inAppHostDisplayName = location.owner.name
                            },

                            virtualSpaceDefaultCapacity = location.maxPlayer,
                            sessionCapacity = location.maxPlayer,
                            currentAttendance = location.currentPlayerCount,

                            thumbnailUrl = location.world.imageUrl,

                            allParticipants = location.members
                                .Select(x => new ImmutableParticipant { isHost = location.owner.id == x.id, isKnown = false, unknownAccount = new() { inAppDisplayName = x.name, inAppIdentifier = x.id} }
                            ).ToImmutableArray(),

                            callerInAppIdentifier = _callerInAppIdentifier,
                        });
                    }
                }
            }
        }
    }


    private async Task WhenMessageReceived(string msg)
    {
        try
        {
            if (OnLiveUpdateReceived == null || OnLiveSessionReceived == null) return;

            var rootObj = JObject.Parse(msg);
            var type = (CvrWebsocketMessageType) rootObj["ResponseType"].Value<int>();

            if (type == CvrWebsocketMessageType.ONLINE_FRIENDS)
            {
                var friendData = rootObj["Data"].ToObject<CvrWebsocketOnlineFriendsResponse[]>();
                _roundCall.Answered();
                foreach (var friend in friendData)
                {
                    _roundCall.Heard(friend.Id);
                    // Our own connection to this websocket is enough for us to be reported as online, so for ourselves,
                    // only being connected to the game counts.
                    var isOnline = friend.IsOnline && (friend.IsConnected || friend.Id != _callerInAppIdentifier);
                    ImmutableLiveUserSessionState state = await GetSessionState(friend, isOnline);

                    await OnLiveUpdateReceived(new ImmutableLiveUserUpdate()
                    {
                        trigger = $"WS-{type}",
                        namedApp = NamedApp.ChilloutVR,
                        qualifiedAppName = ChilloutVRAuthority.QualifiedAppName,
                        inAppIdentifier = friend.Id,
                        onlineStatus = isOnline ? OnlineStatus.Online : OnlineStatus.Offline,
                        callerInAppIdentifier = _callerInAppIdentifier,
                        mainSession = state,
                    });
                }
            }
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }

    private async Task<ImmutableLiveUserSessionState> GetSessionState(CvrWebsocketOnlineFriendsResponse friend, bool isOnline)
    {
        if (!isOnline)
        {
            return new ImmutableLiveUserSessionState() { knowledge = LiveUserSessionKnowledge.Offline };
        }
        if (!friend.IsConnected)
        {
            return new ImmutableLiveUserSessionState() { knowledge = LiveUserSessionKnowledge.OfflineInstance };
        }
        if (friend.Instance != null && friend.Instance.Id != null)
        {
            var nonIndexed = new ImmutableNonIndexedLiveSession()
            {
                namedApp = NamedApp.ChilloutVR,
                
                qualifiedAppName = ChilloutVRAuthority.QualifiedAppName,
                inAppSessionIdentifier = friend.Instance.Id,

                inAppSessionName = friend.Instance.Name,
                markers = ToMarkers(friend.Instance.Privacy),
                
                callerInAppIdentifier = _callerInAppIdentifier,
            };
            var instance = await OnLiveSessionReceived(nonIndexed);
            if (instance != null)
            {
                QueueUpdateInstance(friend.Instance.Id);
                return new ImmutableLiveUserSessionState() { knowledge = LiveUserSessionKnowledge.Known, sessionGuid = instance.guid };
            }
        }
        return new ImmutableLiveUserSessionState() { knowledge = LiveUserSessionKnowledge.PrivateInstance };
    }

    private ImmutableArray<LiveSessionMarker>? ToMarkers(int instancePrivacy)
    {
        return instancePrivacy switch
        {
            CvrPrivacyLevel.Public => [ LiveSessionMarker.CVRPublic ],
            CvrPrivacyLevel.FriendsOfFriends => [ LiveSessionMarker.CVRFriendsOfFriends ],
            CvrPrivacyLevel.Friends => [ LiveSessionMarker.CVRFriends ],
            CvrPrivacyLevel.Group => [ LiveSessionMarker.CVRGroup ],
            CvrPrivacyLevel.EveryoneCanInvite => [ LiveSessionMarker.CVREveryoneCanInvite ],
            CvrPrivacyLevel.OwnerMustInvite => [ LiveSessionMarker.CVROwnerMustInvite ],
            CvrPrivacyLevel.GroupPlus => [ LiveSessionMarker.CVRGroupPlus ],
            CvrPrivacyLevel.GroupPublic => [ LiveSessionMarker.CVRGroupPublic ],
            _ => []
        };
    }

    private void WhenConnected()
    {
    }

    private void WhenDisconnected(string reason)
    {
        try
        {
            XYVRLogging.WriteLine(this, $"We got disconnected from the CVR WS API. Reason: {reason}");
            _roundCall.Cancel();
            if (!_hasInitiatedDisconnect)
            {
                XYVRLogging.WriteLine(this, "Will try reconnecting.");
                Task.Run(async () =>
                {
                    var attempt = 0;
                    var success = false;
                    while (!success)
                    {
                        try
                        {
                            await Connect();
                            XYVRLogging.WriteLine(this, "Successfully reconnected to the CVR WS API.");
                            success = true;
                        }
                        catch (Exception e)
                        {
                            XYVRLogging.ErrorWriteLine(this, e);
                            var nextRetryDelay = RetryHttpClientHelper.NextRetryDelay(attempt);
                            XYVRLogging.WriteLine(this, $"Failed to reconnect to the CVR WS API ({attempt + 1} times), will try again in {nextRetryDelay.TotalSeconds} seconds...");
                            await Task.Delay(nextRetryDelay);
                            attempt++;
                        }
                    }
                }).Wait();
            }
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }

    public void QueueUpdateInstances(IEnumerable<ImmutableLiveSession> instances)
    {
        foreach (var instance in instances)
        {
            QueueUpdateInstance(instance.inAppSessionIdentifier);
        }
    }

    public void QueueUpdateInstance(string instanceId)
    {
        if (instanceId == null || _fetchInstanceQueue.Contains(instanceId)) return;
        _fetchInstanceQueue.Enqueue(instanceId);
        WakeUpQueue();
    }

    private async Task<ChilloutVRAuthStorage?> GetToken__sensitive()
    {
        return JsonConvert.DeserializeObject<ChilloutVRAuthStorage>(await _credentialsStorage.RequireCookieOrToken());
    }

    private async Task<ChilloutVRAPI> InitializeAPI()
    {
        var api = new ChilloutVRAPI(_credentialsStorage.NetworkUsage);
        var token__sensitive = await GetToken__sensitive();
        if (token__sensitive != null)
        {
            api.Provide(token__sensitive);
        }

        return api;
    }
}
