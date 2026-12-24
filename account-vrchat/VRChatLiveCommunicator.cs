using System.Collections.Concurrent;
using System.Collections.Immutable;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XYVR.AccountAuthority.VRChat.ThirdParty;
using XYVR.Core;

namespace XYVR.AccountAuthority.VRChat;

internal interface IQueueJob
{
}

internal record WorldQueueJob : IQueueJob
{
    public string worldId { get; init; }
}

internal record InstanceQueueJob : IQueueJob
{
    public string worldIdAndInstanceId { get; init; }
    public bool useFastFetch { get; init; } = false;
}

internal record GroupQueueJob : IQueueJob
{
    public string groupId { get; init; }
}

internal class VRChatLiveCommunicator
{
    private readonly ICredentialsStorage _credentialsStorage;
    private readonly string _callerInAppIdentifier;
    private readonly IResponseCollector _responseCollector;
    private readonly VariousNameCache _variousNameCache;
    private readonly IThumbnailCache _thumbnailCache;
    private readonly CancellationTokenSource _cancellationTokenSource;

    private readonly Lock _queueLock = new();
    // Contains all that was ever queued. Elements are not removed from it, even if it gets out of the queue.
    private readonly ConcurrentDictionary<IQueueJob, bool> _allQueued = new();
    private readonly ConcurrentQueue<IQueueJob> _queue = new();
    private readonly ConcurrentQueue<IQueueJob> _highPriorityQueue = new();
    private Task _queueTask = Task.CompletedTask;

    private VRChatWebsocketClient _wsClient;
    private VRChatAPI? _api;
    private bool _hasInitiatedDisconnect;
    private readonly Dictionary<string, VRChatInstance> _locationToInstance = new();

    public event VrcLiveUpdateReceived? OnLiveUpdateReceived;
    public delegate Task VrcLiveUpdateReceived(ImmutableLiveUserUpdate liveUserUpdate);

    public event VrcLiveSessionReceived? OnLiveSessionReceived;
    public delegate Task<ImmutableLiveSession> VrcLiveSessionReceived(ImmutableNonIndexedLiveSession liveSession);

    public event WorldResolved? OnWorldCached;
    public delegate Task WorldResolved(CachedWorld world);

    public event GroupResolved? OnGroupCached;
    public delegate Task GroupResolved(CachedGroup world);

    public event FriendsListed? OnFriendsListed;
    public delegate Task FriendsListed(IReadOnlySet<string> inAppIdentifiers);

    public event SessionRetrieved? OnSessionRetrieved;
    public delegate Task SessionRetrieved(VRChatInstance world);

    public VRChatLiveCommunicator(ICredentialsStorage credentialsStorage, string callerInAppIdentifier, IResponseCollector responseCollector, VariousNameCache variousNameCache, IThumbnailCache thumbnailCache, CancellationTokenSource cancellationTokenSource)
    {
        _credentialsStorage = credentialsStorage;
        _callerInAppIdentifier = callerInAppIdentifier;
        _responseCollector = responseCollector;
        _variousNameCache = variousNameCache;
        _thumbnailCache = thumbnailCache;
        _cancellationTokenSource = cancellationTokenSource;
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
                }, _cancellationTokenSource.Token);
            }
        }
    }

    private async Task ProcessQueue()
    {
        XYVRLogging.WriteLine(this, "Processing queue");
        _api ??= await InitializeAPI();

        var liveSessionsBatch = new List<ImmutableNonIndexedLiveSession>();
        
        while ((_queue.Count > 0 || _highPriorityQueue.Count > 0) && !_cancellationTokenSource.IsCancellationRequested)
        {
            var isHighPriority = _highPriorityQueue.TryDequeue(out var dequeued);
            var anythingDequeued = isHighPriority || _queue.TryDequeue(out dequeued);
            if (anythingDequeued && dequeued is WorldQueueJob worldQueueJob)
            {
                var worldId = worldQueueJob.worldId;
                var worldLenient = await _api.GetWorldLenient(DataCollectionReason.CollectSessionLocationInformation, worldId);
                if (worldLenient != null)
                {
                    var cache = new CachedWorld
                    {
                        cachedAt = DateTime.Now,
                        name = worldLenient.name,
                        worldId = worldId,
                        author = worldLenient.authorId,
                        authorName = worldLenient.authorName,
                        releaseStatus = worldLenient.releaseStatus,
                        description = worldLenient.description,
                        thumbnailUrl = worldLenient.thumbnailImageUrl,
                        capacity = worldLenient.capacity,
                    };
                    
                    if (!await _thumbnailCache.ExistsInCache(worldLenient.thumbnailImageUrl))
                    {
                        var thumbnail = await _api.DownloadThumbnailImage(worldLenient.thumbnailImageUrl);
                        if (thumbnail != null)
                        {
                            XYVRLogging.WriteLine(this, $"Downloaded world thumbnail {worldLenient.thumbnailImageUrl}, this will be cached.");
                            await _thumbnailCache.Save(worldLenient.thumbnailImageUrl, thumbnail);
                        }
                        else
                        {
                            XYVRLogging.ErrorWriteLine(this, $"Failed to download world thumbnail {worldLenient.thumbnailImageUrl}");
                        }
                    }
                    else
                    {
                        XYVRLogging.WriteLine(this, $"Thumbnail already exists in cache for world {worldLenient.name}, will not be downloading again.");
                    }

                    _variousNameCache.VRCWorlds[worldId] = cache;

                    if (OnWorldCached != null)
                    {
                        await OnWorldCached.Invoke(cache);
                    }
                }
            }
            else if (dequeued is InstanceQueueJob instanceQueueJob)
            {
                var worldIdAndInstanceId = instanceQueueJob.worldIdAndInstanceId;
                var locationInformation = await _api.GetInstanceLenient(DataCollectionReason.CollectSessionLocationInformation, worldIdAndInstanceId, instanceQueueJob.useFastFetch);
                if (locationInformation != null)
                {
                    _locationToInstance.TryAdd(instanceQueueJob.worldIdAndInstanceId, locationInformation);
                    
                    var liveSession = new ImmutableNonIndexedLiveSession
                    {
                        namedApp = NamedApp.VRChat,
                        qualifiedAppName = VRChatCommunicator.VRChatQualifiedAppName,
                        inAppSessionIdentifier = instanceQueueJob.worldIdAndInstanceId,
                        inAppSessionName = locationInformation.displayName,
                        sessionCapacity = locationInformation.capacity,
                        currentAttendance = locationInformation.userCount,
                        ageGated = locationInformation.ageGate,
                        callerInAppIdentifier = _callerInAppIdentifier,
                    };

                    if (isHighPriority && OnLiveSessionReceived != null)
                    {
                        // Someone is waiting on this one, so it doesn't wait for the batch. An older result for the same
                        // instance may still be in the batch, and it must not overwrite this newer one later.
                        liveSessionsBatch.RemoveAll(batched => batched.inAppSessionIdentifier == worldIdAndInstanceId);
                        await OnLiveSessionReceived(liveSession);
                    }
                    else
                    {
                        liveSessionsBatch.Add(liveSession);
                        XYVRLogging.WriteLine(this, $"Collected live session about {instanceQueueJob.worldIdAndInstanceId}, will batch results... ({liveSessionsBatch.Count} sessions batched so far)");
                    }
                }
            }
            else if (dequeued is GroupQueueJob groupQueueJob)
            {
                var groupId = groupQueueJob.groupId;
                var groupInformation = await _api.GetGroupLenient(DataCollectionReason.CollectSessionLocationInformation, groupId, false);
                if (groupInformation != null)
                {
                    var cachedGroup = new CachedGroup
                    {
                        cachedAt = DateTime.Now,
                        
                        groupId = groupId,
                        groupName = $"{groupInformation.name}",
                        groupFullCode = $"{groupInformation.shortCode}.{groupInformation.discriminator}"
                    };
                    
                    _variousNameCache.VRCGroups[groupId] = cachedGroup;
                    
                    if (OnGroupCached != null)
                    {
                        await OnGroupCached.Invoke(cachedGroup);
                    }
                }
            }

            var instanceQueueJobRemainingCount = _queue.Count(job => job is InstanceQueueJob);
            if (instanceQueueJobRemainingCount == 0
                // If there's a lot of updates remaining and we already have a huge batch, then flush it. This is for worst case scenarios.
                || instanceQueueJobRemainingCount >= 50 && liveSessionsBatch.Count >= 50)
            {
                // We batch the session updates, so that the UI doesn't reorder every time a session updates when the queue is being processed.
                if (liveSessionsBatch.Count > 0 && OnLiveSessionReceived != null)
                {
                    XYVRLogging.WriteLine(this, "Submitting batch of live sessions...");
                    foreach (var immutableNonIndexedLiveSession in liveSessionsBatch)
                    {
                        await OnLiveSessionReceived(immutableNonIndexedLiveSession);
                    }
                    liveSessionsBatch.Clear();
                }
            }
        }
    }

    public async Task Connect()
    {
        _hasInitiatedDisconnect = false;
        
        if (_wsClient != null)
        {
            _wsClient.Disconnected -= WhenDisconnected;
            try { await _wsClient.Disconnect(); }
            catch { // ignored
            }

            try { _wsClient.Dispose(); }
            catch { // ignored
            }
            _wsClient = null;
        }
        
        _wsClient = new VRChatWebsocketClient(_credentialsStorage.NetworkUsage);
        _wsClient.Connected += WhenConnected;
        _wsClient.MessageReceived += msg => WhenMessageReceived(msg);
        _wsClient.Disconnected += WhenDisconnected;
        
        _api ??= await InitializeAPI();

        var listed = new HashSet<string>();
        var contactsAsyncEnum = _api.ListFriends(ListFriendsRequestType.OnlyOnline, DataCollectionReason.FindUndiscoveredAccounts);
        await foreach (var friend in contactsAsyncEnum)
        {
            if (_cancellationTokenSource.IsCancellationRequested)
            {
                throw new OperationCanceledException(_cancellationTokenSource.Token);
            }
            listed.Add(friend.id);
            if (OnLiveUpdateReceived != null && OnLiveSessionReceived != null)
            {
                try
                {
                    var worldId = LocationAsWorldIdOrNull(friend.location);
                    CachedWorld? cachedWorld = worldId != null ? GetOrQueueWorldFetch(worldId) : null;

                    LiveUserSessionKnowledge? knowledgePartial = friend.location == "traveling" ? LiveUserSessionKnowledge.VRCTraveling
                        : friend.location == "private" ? LiveUserSessionKnowledge.PrivateWorld
                        : friend.location == "offline" ? LiveUserSessionKnowledge.Offline
                        : null;
                    
                    ImmutableLiveUserSessionState sessionState;
                    if (knowledgePartial == null && (cachedWorld != null || worldId != null))
                    {
                        var nonIndexedLiveSession = MakeNonIndexedBasedOnWorld(friend.location, cachedWorld, _callerInAppIdentifier);
                        if (nonIndexedLiveSession.organizerId != null && nonIndexedLiveSession.organizerId.StartsWith("grp_"))
                        {
                            var cachedGroup = GetOrQueueGroupFetch(nonIndexedLiveSession.organizerId);
                            if (cachedGroup != null)
                            {
                                nonIndexedLiveSession = nonIndexedLiveSession with
                                {
                                    organizerName = cachedGroup.GroupDisplayableName,
                                };
                            }
                        }
                        var actualSession = await OnLiveSessionReceived(nonIndexedLiveSession);
                        sessionState = new ImmutableLiveUserSessionState
                        {
                            knowledge = LiveUserSessionKnowledge.Known,
                            sessionGuid = actualSession.guid
                        };
                    }
                    else
                    {
                        sessionState = new ImmutableLiveUserSessionState
                        {
                            knowledge = knowledgePartial ?? LiveUserSessionKnowledge.KnownButNoData,
                        };
                    }
                    
                    await QueueSessionFetchIfApplicable(friend.location, useFastFetch: true);

                    await OnLiveUpdateReceived(new ImmutableLiveUserUpdate
                    {
                        trigger = "API-ListFriends",
                        namedApp = NamedApp.VRChat,
                        qualifiedAppName = VRChatCommunicator.VRChatQualifiedAppName,
                        inAppIdentifier = friend.id,
                        onlineStatus = friend.platform == "web" ? OnlineStatus.Offline : ParseStatus(friend.status, friend.platform),
                        callerInAppIdentifier = _callerInAppIdentifier,
                        customStatus = friend.statusDescription,
                        mainSession = sessionState,
                        sessionSpecifics = new ImmutableVRChatLiveSessionSpecifics
                        {
                            worldId = worldId
                        }
                    });
                }
                catch (Exception e)
                {
                    XYVRLogging.ErrorWriteLine(this, e);
                    throw;
                }
            }
        }
        
        // Only reached if the whole list was read. After a reconnection, those missing from it have gone offline.
        if (OnFriendsListed != null) await OnFriendsListed.Invoke(listed);
        
        await _wsClient.Connect(await GetToken__sensitive());
    }

    public async Task Disconnect()
    {
        _hasInitiatedDisconnect = true;
        await _wsClient.Disconnect();
    }

    private async Task WhenMessageReceived(string msg)
    {
        if (_cancellationTokenSource.IsCancellationRequested) return;
        try
        {
            if (OnLiveUpdateReceived == null || OnLiveSessionReceived == null) return;

            var rootObj = JObject.Parse(msg);
            var type = rootObj["type"].Value<string>();
            
            var isSessionKnowable = type is "friend-online" or "friend-location" or "friend-offline" or "friend-active";
            if (isSessionKnowable)
            {
                var content = JsonConvert.DeserializeObject<VRChatWebsocketContentContainingUser>(rootObj["content"].Value<string>())!;
                
                var isOffline = type is "friend-offline" or "friend-active";
                if (!isOffline)
                {
                    await HandleSession(content, type, isSessionKnowable);
                }
                else
                {
                    await OnLiveUpdateReceived(new ImmutableLiveUserUpdate
                    {
                        trigger = $"WS-{type}",
                        namedApp = NamedApp.VRChat,
                        qualifiedAppName = VRChatCommunicator.VRChatQualifiedAppName,
                        inAppIdentifier = content.userId,
                        onlineStatus = OnlineStatus.Offline,
                        callerInAppIdentifier = _callerInAppIdentifier,
                        customStatus = content.user?.statusDescription,
                        mainSession = new ImmutableLiveUserSessionState
                        {
                            knowledge = LiveUserSessionKnowledge.Offline,
                        }
                    });
                };
            }
            else if (type is "friend-update" or "user-location" or "user-update")
            {
                var content = JsonConvert.DeserializeObject<VRChatWebsocketContentContainingUser>(rootObj["content"].Value<string>())!;

                if (type is "user-location")
                {
                    await HandleSession(content, type, true);
                }
                else
                {
                    await OnLiveUpdateReceived(new ImmutableLiveUserUpdate
                    {
                        trigger = $"WS-{type}",
                        namedApp = NamedApp.VRChat,
                        qualifiedAppName = VRChatCommunicator.VRChatQualifiedAppName,
                        inAppIdentifier = content.userId,
                        onlineStatus = null,
                        callerInAppIdentifier = _callerInAppIdentifier,
                        customStatus = content.user?.statusDescription,
                        mainSession = null
                    });
                }
            }
            else
            {
                XYVRLogging.WriteLine(this, $"Received UNHANDLED message of type {type} from VRC WS API");
            }
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }

    private async Task HandleSession(VRChatWebsocketContentContainingUser content, string? type, bool isSessionKnowable)
    {
        var worldId = content.location != null ? LocationAsWorldIdOrNull(content.location) : null;
        CachedWorld? cachedWorld;
        if (worldId != null)
        {
            cachedWorld = GetOrQueueWorldFetch(worldId);
        }
        else
        {
            cachedWorld = null;
        }
                
        ImmutableLiveSession session = null;
        if (content.location != null && content.location.StartsWith("wrld_"))
        {
            var nonIndexedLiveSession = MakeNonIndexedBasedOnWorld(content.location, cachedWorld, _callerInAppIdentifier);
            if (nonIndexedLiveSession.organizerId != null && nonIndexedLiveSession.organizerId.StartsWith("grp_"))
            {
                var cachedGroup = GetOrQueueGroupFetch(nonIndexedLiveSession.organizerId);
                if (cachedGroup != null)
                {
                    nonIndexedLiveSession = nonIndexedLiveSession with
                    {
                        organizerName = cachedGroup.GroupDisplayableName,
                    };
                }
            }
            
            session = await OnLiveSessionReceived(nonIndexedLiveSession);

            // The contact is added to the participants further below, so if they are already there, they haven't moved.
            var hasJoined = !session.participants.Any(participant => participant.isKnown && participant.knownAccount!.inAppIdentifier == content.userId);
            if (hasJoined)
            {
                QueueSessionFetchForJoin(content.location);
            }
            else
            {
                await QueueSessionFetchIfApplicable(content.location);
            }
        }
                
        // When the local user leaves VRChat, "user-location" has an offline location, while the user status may still say "active".
        OnlineStatus? onlineStatus = content.location is "offline" or "offline:offline" ? OnlineStatus.Offline
            : content.user != null ? ParseStatus(content.user.status, content.user.platform)
            : null;
        var figureOutSessionStateOrNull = session != null ? new ImmutableLiveUserSessionState
        {
            knowledge = LiveUserSessionKnowledge.Known,
            sessionGuid = session.guid
        } : FigureOutSessionStateOrNull(type, onlineStatus, content, session);
        await OnLiveUpdateReceived(new ImmutableLiveUserUpdate
        {
            trigger = $"WS-{type}",
            namedApp = NamedApp.VRChat,
            qualifiedAppName = VRChatCommunicator.VRChatQualifiedAppName,
            inAppIdentifier = content.userId,
            onlineStatus = onlineStatus,
            callerInAppIdentifier = _callerInAppIdentifier,
            customStatus = content.user?.statusDescription,
            mainSession = isSessionKnowable ? figureOutSessionStateOrNull : null
        });
    }

    public async Task QueueUpdateSessionsIfApplicable(List<ImmutableLiveSession> sessionsToUpdate)
    {
        foreach (var session in sessionsToUpdate)
        {
            await QueueSessionFetchIfApplicable(session.inAppSessionIdentifier, onlyConsiderItemsInQueue: true, useFastFetch: false);
        }
    }

    private async Task QueueSessionFetchIfApplicable(string location, bool onlyConsiderItemsInQueue = false, bool useFastFetch = false)
    {
        _api ??= await InitializeAPI();
        
        var worldIdAndInstanceId = WorldIdAndInstanceIdOrNull(location);
        if (worldIdAndInstanceId != null)// && !_locationToInstance.TryGetValue(location, out var instance))
        {
            var queueJob = new InstanceQueueJob
            {
                worldIdAndInstanceId = worldIdAndInstanceId,
                useFastFetch = useFastFetch
            };
            if (!onlyConsiderItemsInQueue && !_allQueued.ContainsKey(queueJob)
                || onlyConsiderItemsInQueue && !_queue.Contains(queueJob) && !_highPriorityQueue.Contains(queueJob))
            {
                _allQueued[queueJob] = true;
                _queue.Enqueue(queueJob);
                WakeUpQueue();
            }
        }
    }

    // The number of players has changed, so this fetches again even if the instance was fetched before.
    // The initial friend list doesn't go through here.
    private void QueueSessionFetchForJoin(string location)
    {
        var worldIdAndInstanceId = WorldIdAndInstanceIdOrNull(location);
        if (worldIdAndInstanceId == null) return;

        var queueJob = new InstanceQueueJob { worldIdAndInstanceId = worldIdAndInstanceId };
        if (_highPriorityQueue.Contains(queueJob)) return;

        _allQueued[queueJob] = true;
        _highPriorityQueue.Enqueue(queueJob);
        WakeUpQueue();
    }

    private string? WorldIdAndInstanceIdOrNull(string contentLocation)
    {
        if (!contentLocation.StartsWith("wrld_")) return null;
        return contentLocation;
    }

    public static ImmutableNonIndexedLiveSession MakeNonIndexedBasedOnWorld(string location, CachedWorld? cachedWorld, string callerInAppIdentifier)
    {
        var vrcxLocationContext = VRCXLocation.ParseLocation(location);
        
        return new ImmutableNonIndexedLiveSession
        {
            namedApp = NamedApp.VRChat,
            qualifiedAppName = VRChatCommunicator.VRChatQualifiedAppName,
            inAppSessionIdentifier = location,
            inAppVirtualSpaceName = cachedWorld?.name,
            virtualSpaceDefaultCapacity = cachedWorld?.capacity,
            isVirtualSpacePrivate = cachedWorld?.releaseStatus == "private",
            thumbnailUrl = cachedWorld?.thumbnailUrl,
            callerInAppIdentifier = callerInAppIdentifier,
            markers = ToMarker(vrcxLocationContext.AccessType),
            organizerId = vrcxLocationContext.GroupId,
        };
    }

    private static ImmutableArray<LiveSessionMarker>? ToMarker(VRCXLocationInferredAccessType accessType)
    {
        return accessType switch
        {
            VRCXLocationInferredAccessType.Indeterminate => [],
            VRCXLocationInferredAccessType.Public => [LiveSessionMarker.VRCPublic],
            VRCXLocationInferredAccessType.InvitePlus => [LiveSessionMarker.VRCInvitePlus],
            VRCXLocationInferredAccessType.Invite => [LiveSessionMarker.VRCInvite],
            VRCXLocationInferredAccessType.Friends => [LiveSessionMarker.VRCFriends],
            VRCXLocationInferredAccessType.FriendsPlus => [LiveSessionMarker.VRCFriendsPlus],
            VRCXLocationInferredAccessType.Group => [LiveSessionMarker.VRCGroup],
            VRCXLocationInferredAccessType.GroupPublic => [LiveSessionMarker.VRCGroupPublic],
            VRCXLocationInferredAccessType.GroupPlus => [LiveSessionMarker.VRCGroupPlus],
            _ => throw new ArgumentOutOfRangeException(nameof(accessType), accessType, null)
        };
    }

    private ImmutableLiveUserSessionState? FigureOutSessionStateOrNull(string type, OnlineStatus? onlineStatus, VRChatWebsocketContentContainingUser content, ImmutableLiveSession? session)
    {
        // Order matters. This checks acts on non-friend-location types.
        if (onlineStatus == OnlineStatus.Offline)
        {
            return new ImmutableLiveUserSessionState
            {
                knowledge = LiveUserSessionKnowledge.Offline,
            };
        }

        if (content.location == "private")
        {
            return new ImmutableLiveUserSessionState
            {
                knowledge = LiveUserSessionKnowledge.PrivateWorld,
            };
        }
        else if (content.location is "traveling" or "traveling:traveling")
        {
            return new ImmutableLiveUserSessionState
            {
                knowledge = LiveUserSessionKnowledge.VRCTraveling,
            };
        }
        else if (type == "friend-location")
        {
            var sessionGuid = session?.guid;
            if (sessionGuid == null)
            {
                return new ImmutableLiveUserSessionState
                {
                    knowledge = LiveUserSessionKnowledge.Indeterminate,
                };
            }
            else
            {
                return new ImmutableLiveUserSessionState
                {
                    knowledge = LiveUserSessionKnowledge.Known,
                    sessionGuid = sessionGuid
                };
            }
        }
        else
        {
            return null;
        }
    }

    private string? LocationAsWorldIdOrNull(string location)
    {
        if (location.StartsWith("wrld_"))
        {
            var separator = location.IndexOf(':');
            if (separator != -1)
            {
                var worldId = location.Substring(0, separator);
                return worldId;
            }
            else
            {
                XYVRLogging.WriteLine(this, $"Location is not parseable as a world: {location}");
                return null;
            }
        }
        else
        {
            return null;
        }
    }

    private CachedWorld? GetOrQueueWorldFetch(string worldId)
    {
        var cachedWorldNullable = _variousNameCache.GetValidWorldOrNull(worldId);

        var shouldAttemptQueueing = cachedWorldNullable == null || cachedWorldNullable.needsRefresh;

        var job = new WorldQueueJob { worldId = worldId };
        if (shouldAttemptQueueing && !_allQueued.ContainsKey(job))
        {
            _allQueued[job] = true;
            if (cachedWorldNullable == null)
            {
                XYVRLogging.WriteLine(this, $"We don't know world id {worldId}, will queue fetch...");
                _highPriorityQueue.Enqueue(job);
            }
            else
            {
                XYVRLogging.WriteLine(this, $"We need to refresh our knowledge of world id {worldId}, will queue fetch...");
                _queue.Enqueue(job);
            }

            WakeUpQueue();
        }
            
        return cachedWorldNullable;
    }

    private CachedGroup? GetOrQueueGroupFetch(string groupId)
    {
        if (!groupId.StartsWith("grp_"))
        {
            XYVRLogging.ErrorWriteLine(this, $"Programming error: {nameof(GetOrQueueGroupFetch)} must only be called on identifiers that start with grp_, but a {groupId} was passed.");
            return null;
        }
        
        var cachedGroupNullable = _variousNameCache.GetValidGroupOrNull(groupId);

        var shouldAttemptQueueing = cachedGroupNullable == null || cachedGroupNullable.needsRefresh;
        
        var job = new GroupQueueJob { groupId = groupId };

        if (shouldAttemptQueueing && !_allQueued.ContainsKey(job))
        {
            _allQueued[job] = true;
            if (cachedGroupNullable == null)
            {
                XYVRLogging.WriteLine(this, $"We don't know group id {groupId}, will queue fetch...");
                _highPriorityQueue.Enqueue(job);
            }
            else
            {
                XYVRLogging.WriteLine(this, $"We need to refresh our knowledge of group id {groupId} ({cachedGroupNullable.GroupDisplayableName}), will queue fetch...");
                _queue.Enqueue(job);
            }
        
            WakeUpQueue();
        }
        
        return cachedGroupNullable;
    }

    private OnlineStatus ParseStatus(string userStatus, string platform)
    {
        if (platform == "web") return OnlineStatus.Offline;
        
        return userStatus switch
        {
            "offline" => OnlineStatus.Offline,
            "active" => OnlineStatus.Online,
            "busy" => OnlineStatus.VRChatDND,
            "ask me" => OnlineStatus.VRChatAskMe,
            "join me" => OnlineStatus.VRChatJoinMe,
            _ => OnlineStatus.Indeterminate
        };
    }

    private void WhenConnected()
    {
    }

    private void WhenDisconnected(string reason)
    {
        try
        {
            XYVRLogging.WriteLine(this, $"We got disconnected from the VRC WS API. Reason: {reason}");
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
                            XYVRLogging.WriteLine(this, "Successfully reconnected to the VRC WS API.");
                            success = true;
                        }
                        catch (Exception e)
                        {
                            XYVRLogging.ErrorWriteLine(this, e);
                            var nextRetryDelay = RetryHttpClientHelper.NextRetryDelay(attempt);
                            XYVRLogging.WriteLine(this, $"Failed to reconnect to the VRC WS API ({attempt + 1} times), will try again in {nextRetryDelay.TotalSeconds} seconds...");
                            await Task.Delay(nextRetryDelay);
                            attempt++;
                        }
                    }
                }, _cancellationTokenSource.Token).Wait();
            }
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }

    private async Task<string> GetToken__sensitive()
    {
        return JsonConvert.DeserializeObject<VRChatAuthStorage>(await _credentialsStorage.RequireCookieOrToken())
            .auth.Value;
    }
    
    private async Task<VRChatAPI> InitializeAPI()
    {
        var api = new VRChatAPI(_responseCollector, _cancellationTokenSource, _credentialsStorage.NetworkUsage);
        var userinput_cookies__sensitive = await _credentialsStorage.RequireCookieOrToken();
        if (userinput_cookies__sensitive != null)
        {
            api.ProvideCookies(userinput_cookies__sensitive);
        }

        if (!api.IsLoggedIn)
        {
            throw new ArgumentException("User must be already logged in before establishing communication");
        }

        return api;
    }

    public async Task InviteMyselfTo(string worldIdAndInstanceId)
    {
        XYVRLogging.WriteLine(this, $"Sending an invite to join session {worldIdAndInstanceId}");
        _api ??= await InitializeAPI();
        await _api.InviteMyselfTo(worldIdAndInstanceId);
    }
}