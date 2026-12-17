using System.Collections.Immutable;

namespace XYVR.Core;

public record ImmutableLiveUserUpdate
{
    public required NamedApp namedApp { get; init; }
    public required string trigger { get; init; }
    public required string qualifiedAppName { get; init; }
    public required string inAppIdentifier { get; init; }

    public OnlineStatus? onlineStatus { get; init; }
    public ImmutableLiveUserSessionState? mainSession { get; init; }
    public string? customStatus { get; init; }

    public required string callerInAppIdentifier { get; init; }
    
    public object? sessionSpecifics { get; init; }
    public ImmutableArray<string> multiSessionGuids { get; init; } = ImmutableArray<string>.Empty;

    public ImmutableParticipant AsNonHostParticipant()
    {
        return new ImmutableParticipant
        {
            isHost = false,
            isKnown = true,
            knownAccount = new ImmutableKnownParticipantAccount
            {
                inAppIdentifier = inAppIdentifier
            }
        };
    }

    public virtual bool Equals(ImmutableLiveUserUpdate? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return namedApp == other.namedApp &&
               trigger == other.trigger &&
               qualifiedAppName == other.qualifiedAppName &&
               inAppIdentifier == other.inAppIdentifier &&
               onlineStatus == other.onlineStatus &&
               Equals(mainSession, other.mainSession) &&
               customStatus == other.customStatus &&
               callerInAppIdentifier == other.callerInAppIdentifier &&
               Equals(sessionSpecifics, other.sessionSpecifics) &&
               multiSessionGuids.SequenceEqual(other.multiSessionGuids);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            var hashCode = (int)namedApp;
            hashCode = (hashCode * 397) ^ trigger.GetHashCode();
            hashCode = (hashCode * 397) ^ qualifiedAppName.GetHashCode();
            hashCode = (hashCode * 397) ^ inAppIdentifier.GetHashCode();
            hashCode = (hashCode * 397) ^ onlineStatus.GetHashCode();
            hashCode = (hashCode * 397) ^ (mainSession != null ? mainSession.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (customStatus != null ? customStatus.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ callerInAppIdentifier.GetHashCode();
            hashCode = (hashCode * 397) ^ (sessionSpecifics != null ? sessionSpecifics.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ XYVRSequenceHash.HashCodeOf(multiSessionGuids);
            return hashCode;
        }
    }
}

public enum OnlineStatus
{
    Indeterminate,
    Offline,
    Online,
    // Resonite
    ResoniteSociable,
    ResoniteBusy,
    ResoniteAway,
    ResoniteInvisible,
    // VRChat
    VRChatJoinMe,
    VRChatAskMe,
    VRChatDND,
}

public record ImmutableLiveUserSessionState
{
    public required LiveUserSessionKnowledge knowledge { get; init; }
    public string? sessionGuid { get; init; } // Non-null if knowledge is set to Known
}

public record ImmutableLiveSession
{
    public required string guid { get; init; }

    public required NamedApp namedApp { get; init; }
    public required string qualifiedAppName { get; init; }
    
    public required string inAppSessionIdentifier { get; init; }
    
    public string? inAppSessionName { get; init; }
    public string? inAppVirtualSpaceName { get; init; }
    
    public ImmutableLiveSessionHost? inAppHost { get; init; }

    public ImmutableArray<ImmutableParticipant> participants { get; init; } = ImmutableArray<ImmutableParticipant>.Empty;
    
    public int? virtualSpaceDefaultCapacity { get; init; }
    public int? sessionCapacity { get; init; }
    public int? currentAttendance { get; init; }
    
    public string? thumbnailUrl { get; init; }
    public ImmutableCustomApp? customApp { get; init; }
    /// The address of a server as it may be shown, without any password.
    public string? displayAddress { get; init; }
    /// Servers from a server file only. The first may hold a password: it is not shown, logged, or given to the interfaces.
    public string? joinUrl { get; init; }
    public string? webUrl { get; init; }
    public bool? isVirtualSpacePrivate { get; init; }
    
    public bool? ageGated { get; init; }
    public ImmutableArray<LiveSessionMarker> markers { get; init; }
    
    public ImmutableArray<ImmutableParticipant> allParticipants { get; init; } = ImmutableArray<ImmutableParticipant>.Empty;
    public required string callerInAppIdentifier { get; init; }
    
    public required string? supplementalIdentifier { get; init; }
    
    public required string? organizerId { get; init; }
    public required string? organizerName { get; init; }

    public virtual bool Equals(ImmutableLiveSession? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return guid == other.guid &&
               namedApp == other.namedApp &&
               qualifiedAppName == other.qualifiedAppName &&
               inAppSessionIdentifier == other.inAppSessionIdentifier &&
               inAppSessionName == other.inAppSessionName &&
               inAppVirtualSpaceName == other.inAppVirtualSpaceName &&
               Equals(inAppHost, other.inAppHost) &&
               participants.SequenceEqual(other.participants) && 
               virtualSpaceDefaultCapacity == other.virtualSpaceDefaultCapacity &&
               sessionCapacity == other.sessionCapacity &&
               currentAttendance == other.currentAttendance &&
               thumbnailUrl == other.thumbnailUrl &&
               Equals(customApp, other.customApp) &&
               displayAddress == other.displayAddress &&
               joinUrl == other.joinUrl &&
               webUrl == other.webUrl &&
               isVirtualSpacePrivate == other.isVirtualSpacePrivate &&
               ageGated == other.ageGated &&
               markers.SequenceEqual(other.markers) &&
               allParticipants.SequenceEqual(other.allParticipants) &&
               callerInAppIdentifier == other.callerInAppIdentifier &&
               supplementalIdentifier == other.supplementalIdentifier &&
               organizerId == other.organizerId &&
               organizerName == other.organizerName;
    }

    public override int GetHashCode()
    {
        unchecked
        {
            var hashCode = guid.GetHashCode();
            hashCode = (hashCode * 397) ^ (int)namedApp;
            hashCode = (hashCode * 397) ^ qualifiedAppName.GetHashCode();
            hashCode = (hashCode * 397) ^ inAppSessionIdentifier.GetHashCode();
            hashCode = (hashCode * 397) ^ (inAppSessionName != null ? inAppSessionName.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (inAppVirtualSpaceName != null ? inAppVirtualSpaceName.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (inAppHost != null ? inAppHost.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ XYVRSequenceHash.HashCodeOf(participants);
            hashCode = (hashCode * 397) ^ virtualSpaceDefaultCapacity.GetHashCode();
            hashCode = (hashCode * 397) ^ sessionCapacity.GetHashCode();
            hashCode = (hashCode * 397) ^ currentAttendance.GetHashCode();
            hashCode = (hashCode * 397) ^ (thumbnailUrl != null ? thumbnailUrl.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (customApp != null ? customApp.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (displayAddress != null ? displayAddress.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (joinUrl != null ? joinUrl.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (webUrl != null ? webUrl.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (isVirtualSpacePrivate != null ? isVirtualSpacePrivate.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ ageGated.GetHashCode();
            hashCode = (hashCode * 397) ^ XYVRSequenceHash.HashCodeOf(markers);
            hashCode = (hashCode * 397) ^ XYVRSequenceHash.HashCodeOf(allParticipants);
            hashCode = (hashCode * 397) ^ callerInAppIdentifier.GetHashCode();
            hashCode = (hashCode * 397) ^ (supplementalIdentifier != null ? supplementalIdentifier.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (organizerId != null ? organizerId.GetHashCode() : 0);
            hashCode = (hashCode * 397) ^ (organizerName != null ? organizerName.GetHashCode() : 0);
            return hashCode;
        }
    }

    public override string ToString()
    {
        var participantsStr = participants.IsEmpty 
            ? "[]" 
            : $"[{string.Join(", ", participants)}]";
            
        return $"ImmutableLiveSession {{ guid: {guid}, namedApp: {namedApp}, qualifiedAppName: {qualifiedAppName}, " +
               $"inAppSessionIdentifier: {inAppSessionIdentifier}, inAppSessionName: {inAppSessionName}, " +
               $"inAppVirtualSpaceName: {inAppVirtualSpaceName}, inAppHost: {inAppHost}, " +
               $"participants: {participantsStr}, virtualSpaceDefaultCapacity: {virtualSpaceDefaultCapacity}, " +
               $"sessionCapacity: {sessionCapacity}, currentAttendance: {currentAttendance} }}, " +
               $"thumbnailUrl: {thumbnailUrl}, isVirtualSpacePrivate: {isVirtualSpacePrivate}, ageGated: {ageGated}, " +
               $"markers: {markers}, allParticipants: {allParticipants}, callerInAppIdentifier: {callerInAppIdentifier}, " +
               $"supplementalIdentifier: {supplementalIdentifier}, organizerId: {organizerId}, organizerName: {organizerName} }}";
    }
}

public record ImmutableNonIndexedLiveSession
{
    public NamedApp namedApp { get; init; }
    public required string qualifiedAppName { get; init; }
    
    public required string inAppSessionIdentifier { get; init; }
    
    public string? inAppSessionName { get; init; }
    public string? inAppVirtualSpaceName { get; init; }
    
    public ImmutableLiveSessionHost? inAppHost { get; init; }
    
    public int? virtualSpaceDefaultCapacity { get; init; }
    public int? sessionCapacity { get; init; }
    public int? currentAttendance { get; init; }
    
    public string? thumbnailUrl { get; init; }
    
    public bool? isVirtualSpacePrivate { get; init; }

    public bool? ageGated { get; init; }
    public ImmutableArray<LiveSessionMarker>? markers { get; init; }
    
    public ImmutableArray<ImmutableParticipant>? allParticipants { get; init; }
    
    public required string callerInAppIdentifier { get; init; }
    
    public string? supplementalIdentifier { get; init; }
    
    public string? organizerId { get; init; }
    public string? organizerName { get; init; }

    public string? displayAddress { get; init; }
    public string? joinUrl { get; init; }
    public string? webUrl { get; init; }

    /// The app of a server from a server file, which names its own app.
    public ImmutableCustomApp? customApp { get; init; }

    /// Set when this says everything there is to say: a value which is absent is removed, instead of being left as it was.
    public bool isComplete { get; init; }

    public static ImmutableLiveSession MakeIndexed(ImmutableNonIndexedLiveSession inputSession)
    {
        return new ImmutableLiveSession
        {
            guid = XYVRGuids.ForSession(),
            namedApp = inputSession.namedApp,
            qualifiedAppName = inputSession.qualifiedAppName,
            inAppSessionIdentifier = inputSession.inAppSessionIdentifier,
            inAppSessionName = inputSession.inAppSessionName,
            inAppVirtualSpaceName = inputSession.inAppVirtualSpaceName,
            inAppHost = inputSession.inAppHost,
            participants = ImmutableArray<ImmutableParticipant>.Empty,
            virtualSpaceDefaultCapacity = inputSession.virtualSpaceDefaultCapacity,
            sessionCapacity = inputSession.sessionCapacity,
            currentAttendance = inputSession.currentAttendance,
            thumbnailUrl = inputSession.thumbnailUrl,
            customApp = inputSession.customApp,
            displayAddress = inputSession.displayAddress,
            joinUrl = inputSession.joinUrl,
            webUrl = inputSession.webUrl,
            isVirtualSpacePrivate = inputSession.isVirtualSpacePrivate,
            ageGated = inputSession.ageGated,
            allParticipants = inputSession.allParticipants ?? ImmutableArray<ImmutableParticipant>.Empty,
            callerInAppIdentifier = inputSession.callerInAppIdentifier,
            markers = inputSession.markers ?? [],
            supplementalIdentifier = inputSession.supplementalIdentifier,
            organizerId = inputSession.organizerId,
            organizerName = inputSession.organizerName,
        };
    }
}

public record ImmutableCustomApp(string name, string trigram, string? color, string? icon = null);

public record ImmutableParticipant
{
    public bool isKnown { get; init; }
    public ImmutableKnownParticipantAccount? knownAccount { get; init; }
    public ImmutableUnknownParticipantAccount? unknownAccount { get; init; }

    public bool isHost { get; init; }
}

public record ImmutableKnownParticipantAccount
{
    public required string inAppIdentifier { get; init; }
}

public record ImmutableUnknownParticipantAccount
{
    public string? inAppIdentifier { get; init; }
    public string? inAppDisplayName { get; init; }
}

public enum LiveUserSessionKnowledge
{
    Indeterminate,
    Known,
    KnownButNoData,
    Offline,
    // Resonite
    ContactsOnlyWorld,
    PrivateSession,
    // VRChat
    PrivateWorld,
    OffPlatform,
    VRCTraveling,
    // ChilloutVR
    OfflineInstance,
    PrivateInstance,
    // Cluster
    ClusterOnlinePrivate,
}

public enum LiveSessionMarker
{
    Indeterminate,
    // VRChat
    VRCPublic,
    VRCInvitePlus,
    VRCInvite,
    VRCFriends,
    VRCFriendsPlus,
    VRCGroup,
    VRCGroupPublic,
    VRCGroupPlus,
    // Resonite
    ResoniteAnyone,
    ResoniteRegisteredUsers,
    ResoniteContactsPlus,
    ResoniteContacts,
    ResoniteLAN,
    ResonitePrivate,
    // ChilloutVR
    CVRPublic,
    CVRFriendsOfFriends,
    CVRFriends,
    CVRGroup,
    CVREveryoneCanInvite,
    CVROwnerMustInvite,
    CVRGroupPlus,
    CVRGroupPublic,
    // Resonite non-access
    ResoniteHeadless,
    // Cluster
    ClusterEvent
}

public record ImmutableLiveSessionHost
{
    public required string inAppHostIdentifier { get; init; }
    public string? inAppHostDisplayName { get; init; }
}