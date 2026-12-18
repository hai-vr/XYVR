using System.Collections.Immutable;

namespace XYVR.Core;

public class LiveStatusMonitoring : IDisposable
{
    private readonly Dictionary<NamedApp, Dictionary<string, ImmutableLiveUserUpdate>> _liveUpdatesByAppByUser = new();
    private readonly List<SessionRef> _sessions = new();
    private readonly Dictionary<string, SessionRef> _guidToSession = new();
    private readonly Dictionary<NamedApp, Dictionary<string, SessionRef>> _namedAppToInAppIdToSession = new();
    private readonly Dictionary<NamedApp, Dictionary<string, string>> _namedAppToAccountGuidToSessionParticipationGuid = new();

    private readonly ReaderWriterLockSlim _lock = new();

    private event LiveUserUpdateMerged? OnLiveUserUpdateMerged;
    public delegate Task LiveUserUpdateMerged(ImmutableLiveUserUpdate liveUpdate);

    private event LiveSessionUpdated? OnLiveSessionUpdated;
    public delegate Task LiveSessionUpdated(ImmutableLiveSession session);

    private class SessionRef(ImmutableLiveSession value)
    {
        internal string guid => value.guid;
        internal ImmutableLiveSession value = value;
    }

    public LiveStatusMonitoring()
    {
        foreach (var namedApp in Enum.GetValues<NamedApp>())
        {
            _liveUpdatesByAppByUser[namedApp] = new Dictionary<string, ImmutableLiveUserUpdate>();
            _namedAppToInAppIdToSession[namedApp] = new Dictionary<string, SessionRef>();
            _namedAppToAccountGuidToSessionParticipationGuid[namedApp] = new Dictionary<string, string>();
        }
    }

    public List<ImmutableLiveUserUpdate> GetAllUserData(NamedApp namedApp)
    {
        _lock.EnterReadLock();
        try
        {
            return _liveUpdatesByAppByUser[namedApp].Values.ToList();
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public List<ImmutableLiveUserUpdate> GetAllUserData()
    {
        _lock.EnterReadLock();
        try
        {
            return _liveUpdatesByAppByUser.Values.SelectMany(it => it.Values).ToList();
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public List<ImmutableLiveSession> GetAllSessions(NamedApp namedApp)
    {
        _lock.EnterReadLock();
        try
        {
            return _sessions.Select(it => it.value).Where(session => session.namedApp == namedApp).ToList();
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public List<ImmutableLiveSession> GetAllSessions()
    {
        _lock.EnterReadLock();
        try
        {
            return _sessions.Select(it => it.value).ToList();
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public async Task MergeUser(ImmutableLiveUserUpdate inputUpdate)
    {
        ImmutableLiveUserUpdate actualUpdate;
        bool updateWasModified;

        ImmutableLiveSession? previousSession = null;
        ImmutableLiveSession? targetedSession = null;

        _lock.EnterWriteLock();
        try
        {
            // TODO:
            // It is possible to have the same inAppIdentifier being updated with a different status,
            // if the caller has multiple connections on the same app.
            // For example, if someone's status is set to invisible, it may be possible that the status
            // of that account is shown as Offline on one connection, and Online/InSameInstance for another connection.
            // In that case, we may need to avoid deduplicating status by inAppIdentifier alone,
            // and also use the callerInAppIdentifier, to know where we got the status from.
            // The UI side or BFF would have to decide what status to associate with that account.
            if (_liveUpdatesByAppByUser[inputUpdate.namedApp].TryGetValue(inputUpdate.inAppIdentifier, out var existingUpdate))
            {
                var modifiedUpdate = existingUpdate;

                if (inputUpdate.onlineStatus != null) modifiedUpdate = modifiedUpdate with { onlineStatus = inputUpdate.onlineStatus };
                if (inputUpdate.customStatus != null) modifiedUpdate = modifiedUpdate with { customStatus = inputUpdate.customStatus };
                if (inputUpdate.mainSession != null) modifiedUpdate = modifiedUpdate with { mainSession = inputUpdate.mainSession };
                modifiedUpdate = modifiedUpdate with { multiSessionGuids = inputUpdate.multiSessionGuids };

                // Did anything actually change?
                if (modifiedUpdate != existingUpdate)
                {
                    // The trigger is only relevant if an event actually causes any content to change
                    modifiedUpdate = modifiedUpdate with { trigger = inputUpdate.trigger };

                    _liveUpdatesByAppByUser[inputUpdate.namedApp][inputUpdate.inAppIdentifier] = modifiedUpdate;

                    actualUpdate = modifiedUpdate;
                    updateWasModified = true;
                }
                else
                {
                    actualUpdate = existingUpdate;
                    updateWasModified = false;
                }
            }
            else
            {
                _liveUpdatesByAppByUser[inputUpdate.namedApp][inputUpdate.inAppIdentifier] = inputUpdate;

                actualUpdate = inputUpdate;
                updateWasModified = true;
            }

            var participant = actualUpdate.AsNonHostParticipant();

            if (actualUpdate.mainSession is { knowledge: LiveUserSessionKnowledge.Known } mainSession)
            {
                if (_namedAppToAccountGuidToSessionParticipationGuid[actualUpdate.namedApp].TryGetValue(actualUpdate.inAppIdentifier, out var existingParticipationGuid))
                {
                    if (existingParticipationGuid != mainSession.sessionGuid)
                    {
                        previousSession = InternalRemoveParticipant(inputUpdate.namedApp, participant);
                    }
                }

                if (mainSession.sessionGuid != null)
                {
                    var currentSession = _guidToSession[mainSession.sessionGuid].value;
                    if (!currentSession.participants.Contains(participant))
                    {
                        targetedSession = currentSession with
                        {
                            participants = [.._guidToSession[mainSession.sessionGuid].value.participants.Append(participant)]
                        };
                        _guidToSession[mainSession.sessionGuid].value = targetedSession;
                        _namedAppToAccountGuidToSessionParticipationGuid[actualUpdate.namedApp][actualUpdate.inAppIdentifier] = mainSession.sessionGuid;
                    }
                }
            }
            else
            {
                previousSession = InternalRemoveParticipant(inputUpdate.namedApp, participant);
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }

        if (updateWasModified && OnLiveUserUpdateMerged != null)
        {
            await OnLiveUserUpdateMerged.Invoke(inputUpdate);
        }

        if (previousSession != null && OnLiveSessionUpdated != null)
        {
            await OnLiveSessionUpdated.Invoke(previousSession);
        }
        if (targetedSession != null && OnLiveSessionUpdated != null)
        {
            await OnLiveSessionUpdated.Invoke(targetedSession);
        }
    }

    /// After connecting again to a service, marks those it did not tell us about again as offline: they went away
    /// while we could not hear it. This takes them out of their sessions, so that those don't stay around forever.
    public async Task MarkUnconfirmedAsOffline(NamedApp namedApp, string callerInAppIdentifier, IReadOnlySet<string> confirmedInAppIdentifiers)
    {
        foreach (var update in GetAllUserData(namedApp))
        {
            // The list of contacts does not include ourselves.
            if (update.callerInAppIdentifier != callerInAppIdentifier
                || update.inAppIdentifier == callerInAppIdentifier
                || confirmedInAppIdentifiers.Contains(update.inAppIdentifier)) continue;
            
            if (update.onlineStatus == OnlineStatus.Offline
                && update.mainSession is not { knowledge: LiveUserSessionKnowledge.Known }
                && update.multiSessionGuids.IsEmpty) continue;

            await MergeUser(update with
            {
                trigger = "Reconnection",
                onlineStatus = OnlineStatus.Offline,
                mainSession = new ImmutableLiveUserSessionState { knowledge = LiveUserSessionKnowledge.Offline },
                multiSessionGuids = []
            });
        }
    }

    private ImmutableLiveSession? InternalRemoveParticipant(NamedApp namedApp, ImmutableParticipant usingParticipant)
    {
        if (usingParticipant is not { isKnown: true }) return null;

        if (!_namedAppToAccountGuidToSessionParticipationGuid[namedApp]
                .TryGetValue(usingParticipant.knownAccount!.inAppIdentifier, out var existingParticipationGuid)) return null;
        
        var previous = _guidToSession[existingParticipationGuid].value;
        var participantRemoval = previous with
        {
            participants =
            [
                ..previous.participants
                    .Where(participant => !participant.isKnown || participant.knownAccount!.inAppIdentifier != usingParticipant.knownAccount!.inAppIdentifier)
            ]
        };
        _guidToSession[existingParticipationGuid].value = participantRemoval;

        _namedAppToAccountGuidToSessionParticipationGuid[namedApp].Remove(usingParticipant.knownAccount!.inAppIdentifier);

        return participantRemoval;
    }

    public async Task<ImmutableLiveSession> MergeSession(ImmutableNonIndexedLiveSession inputSession)
    {
        ImmutableLiveSession liveSession;
        bool changed;
        ImmutableLiveSession? previousSession;

        _lock.EnterWriteLock();
        try
        {
            (liveSession, changed, previousSession) = InternalMergeSessionAndGet(inputSession);
        }
        finally
        {
            _lock.ExitWriteLock();
        }

        if (previousSession != null && OnLiveSessionUpdated != null)
        {
            await OnLiveSessionUpdated.Invoke(previousSession);
        }
        if (changed && OnLiveSessionUpdated != null)
        {
            await OnLiveSessionUpdated.Invoke(liveSession);
        }

        return liveSession;
    }

    private (ImmutableLiveSession liveSession, bool liveSessionChanged, ImmutableLiveSession? previousSession) InternalMergeSessionAndGet(ImmutableNonIndexedLiveSession inputSession, ImmutableParticipant? usingParticipant = null)
    {
        ImmutableLiveSession actualSession;
        bool outChanged;
        ImmutableLiveSession? participantRemoval = null;
        
        if (_namedAppToInAppIdToSession[inputSession.namedApp].TryGetValue(inputSession.inAppSessionIdentifier, out var existingSession))
        {
            var modifiedSession = existingSession.value;
            if (inputSession.isComplete)
            {
                modifiedSession = ImmutableNonIndexedLiveSession.MakeIndexed(inputSession) with
                {
                    guid = modifiedSession.guid,
                    participants = modifiedSession.participants
                };
            }
            
            if (inputSession.inAppSessionName != null) modifiedSession = modifiedSession with { inAppSessionName = inputSession.inAppSessionName };
            if (inputSession.inAppVirtualSpaceName != null) modifiedSession = modifiedSession with { inAppVirtualSpaceName = inputSession.inAppVirtualSpaceName };
            if (inputSession.virtualSpaceDefaultCapacity != null) modifiedSession = modifiedSession with { virtualSpaceDefaultCapacity = inputSession.virtualSpaceDefaultCapacity };
            if (inputSession.sessionCapacity != null) modifiedSession = modifiedSession with { sessionCapacity = inputSession.sessionCapacity };
            if (inputSession.currentAttendance != null) modifiedSession = modifiedSession with { currentAttendance = inputSession.currentAttendance };
            if (inputSession.thumbnailUrl != null) modifiedSession = modifiedSession with { thumbnailUrl = inputSession.thumbnailUrl };
            if (inputSession.displayAddress != null) modifiedSession = modifiedSession with { displayAddress = inputSession.displayAddress };
            if (inputSession.isVirtualSpacePrivate != null) modifiedSession = modifiedSession with { isVirtualSpacePrivate = inputSession.isVirtualSpacePrivate };
            if (inputSession.ageGated != null) modifiedSession = modifiedSession with { ageGated = inputSession.ageGated };
            if (inputSession.markers != null) modifiedSession = modifiedSession with { markers = (ImmutableArray<LiveSessionMarker>)inputSession.markers };
            if (inputSession.allParticipants != null) modifiedSession = modifiedSession with { allParticipants = inputSession.allParticipants.Value };
            if (inputSession.supplementalIdentifier != null) modifiedSession = modifiedSession with { supplementalIdentifier = inputSession.supplementalIdentifier };
            if (inputSession.organizerId != null) modifiedSession = modifiedSession with { organizerId = inputSession.organizerId };
            if (inputSession.organizerName != null) modifiedSession = modifiedSession with { organizerName = inputSession.organizerName };
            
            if (usingParticipant != null && !modifiedSession.participants.Contains(usingParticipant))
                modifiedSession = modifiedSession with { participants = [..modifiedSession.participants.Append(usingParticipant)] };

            var changed = modifiedSession != existingSession.value;
            if (changed)
            {
                existingSession.value = modifiedSession;
            }
            
            (actualSession, outChanged) = (modifiedSession, changed);
        }
        else
        {
            var liveSession = ImmutableNonIndexedLiveSession.MakeIndexed(inputSession);
            
            if (usingParticipant != null) liveSession = liveSession with { participants = [usingParticipant] };

            var sessionRef = new SessionRef(liveSession);
            _sessions.Add(sessionRef);
            _guidToSession[liveSession.guid] = sessionRef;
            _namedAppToInAppIdToSession[liveSession.namedApp][liveSession.inAppSessionIdentifier] = sessionRef;
            
            (actualSession, outChanged) = (liveSession, true);
        }

        if (usingParticipant is { isKnown: true })
        {
            if (_namedAppToAccountGuidToSessionParticipationGuid[inputSession.namedApp]
                    .TryGetValue(usingParticipant.knownAccount!.inAppIdentifier, out var existingParticipationGuid)
                && existingParticipationGuid != actualSession.guid)
            {
                var previous = _guidToSession[existingParticipationGuid].value;
                participantRemoval = previous with
                {
                    participants = [
                        ..previous.participants
                            .Where(participant => !participant.isKnown || participant.knownAccount!.inAppIdentifier != usingParticipant.knownAccount!.inAppIdentifier)
                    ]
                };
                _guidToSession[existingParticipationGuid].value = participantRemoval;
            }

            _namedAppToAccountGuidToSessionParticipationGuid[inputSession.namedApp][usingParticipant.knownAccount!.inAppIdentifier]
                = actualSession.guid;
        }

        return (actualSession, outChanged, participantRemoval);
    }

    public void AddUserUpdateMergedListener(LiveUserUpdateMerged listener)
    {
        OnLiveUserUpdateMerged -= listener;
        OnLiveUserUpdateMerged += listener;
    }

    public void RemoveUserUpdateMergedListener(LiveUserUpdateMerged listener)
    {
        OnLiveUserUpdateMerged -= listener;
    }

    public void AddSessionUpdatedListener(LiveSessionUpdated listener)
    {
        OnLiveSessionUpdated -= listener;
        OnLiveSessionUpdated += listener;
    }

    public void RemoveSessionUpdatedListener(LiveSessionUpdated listener)
    {
        OnLiveSessionUpdated -= listener;
    }

    public ImmutableLiveUserUpdate? GetLiveSessionStateOrNull(NamedApp accountNamedApp, string accountInAppIdentifier)
    {
        _lock.EnterReadLock();
        try
        {
            return _liveUpdatesByAppByUser[accountNamedApp].GetValueOrDefault(accountInAppIdentifier);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public ImmutableLiveSession? GetSessionByGuid(string sessionGuid)
    {
        _lock.EnterReadLock();
        try
        {
            return _guidToSession.GetValueOrDefault(sessionGuid)?.value;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
    }
}