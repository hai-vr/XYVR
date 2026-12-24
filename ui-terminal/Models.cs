using Newtonsoft.Json.Linq;

namespace XYVR.UI.Terminal;

// These mirror the JSON that the backend sends to the web UI (see ui-backend/FrontObjs.cs).

internal sealed record Individual
{
    public string guid { get; init; } = "";
    public List<Account> accounts { get; init; } = [];
    public string displayName { get; init; } = "";
    public string? note { get; init; }
    public bool isAnyContact { get; init; }
    public bool isExposed { get; init; }
    public string? customName { get; init; }
    public string? onlineStatus { get; init; }
    public List<string> tags { get; init; } = [];
}

internal sealed record Account
{
    public string namedApp { get; init; } = "";
    public string qualifiedAppName { get; init; } = "";
    public string inAppIdentifier { get; init; } = "";
    public string inAppDisplayName { get; init; } = "";
    public List<Caller> callers { get; init; } = [];
    public bool isTechnical { get; init; }
    public JObject? specifics { get; init; }
    public List<string> allDisplayNames { get; init; } = [];
    public string? onlineStatus { get; init; }
    public string? customStatus { get; init; }
    public SessionState? mainSession { get; init; }
    public List<Session> multiSessions { get; init; } = [];

    public string Key => qualifiedAppName + "\0" + inAppIdentifier;
    public bool InKnownSession => mainSession?.knowledge == "Known";

    public string? Bio => specifics?.Value<string>("bio");
    public string? Pronouns => specifics?.Value<string>("pronouns");
    public IEnumerable<string> Urls => specifics?["urls"] is JArray urls ? urls.Values<string>().OfType<string>() : [];
}

internal sealed record Caller
{
    public string? note { get; init; }
    public bool isContact { get; init; }
}

internal sealed record SessionState
{
    public string knowledge { get; init; } = "";
    public string? sessionGuid { get; init; }
    public Session? liveSession { get; init; }
}

internal sealed record Session
{
    public string guid { get; init; } = "";
    public string namedApp { get; init; } = "";
    public string qualifiedAppName { get; init; } = "";
    public string inAppSessionIdentifier { get; init; } = "";
    public string? inAppSessionName { get; init; }
    public string? inAppVirtualSpaceName { get; init; }
    public List<Participant> participants { get; init; } = [];
    public List<Participant> allParticipants { get; init; } = [];
    public int? virtualSpaceDefaultCapacity { get; init; }
    public int? sessionCapacity { get; init; }
    public int? currentAttendance { get; init; }
    public bool? ageGated { get; init; }
    public List<string> markers { get; init; } = [];
    public string callerInAppIdentifier { get; init; } = "";
    public string? supplementalIdentifier { get; init; }
    public string? organizerName { get; init; }

    public int Attendance => Math.Max(currentAttendance ?? 0, participants.Count);
    /// A watched server: only the number of players on it is known.
    public bool IsServer => namedApp == "GenericServerViewer";
    /// Set for servers from a server file, which names its own app.
    public CustomApp? customApp { get; init; }
    public string? displayAddress { get; init; }
    public bool canJoin { get; init; }
    public string? webUrl { get; init; }
}

internal sealed record CustomApp
{
    public string name { get; init; } = "";
    public string trigram { get; init; } = "";
    public string? color { get; init; }
}

internal sealed record Participant
{
    public bool isKnown { get; init; }
    public ParticipantAccount? knownAccount { get; init; }
    public ParticipantAccount? unknownAccount { get; init; }
    public bool isHost { get; init; }
}

internal sealed record ParticipantAccount
{
    public string? inAppIdentifier { get; init; }
    public string? inAppDisplayName { get; init; }
}

internal sealed record LiveUpdate
{
    public string qualifiedAppName { get; init; } = "";
    public string inAppIdentifier { get; init; } = "";
    public string? onlineStatus { get; init; }
    public string? customStatus { get; init; }
    public SessionState? mainSession { get; init; }
    public List<Session>? multiSessions { get; init; }
}

internal sealed record Connection
{
    public string guid { get; init; } = "";
    public string type { get; init; } = "";
    public ConnectionAccount? account { get; init; }
    public List<string> servers { get; init; } = [];
    public string? serverFile { get; init; }
    public List<string> serverFileApps { get; init; } = [];
    public string? serverFileProblem { get; init; }
    public List<string>? thumbnailHosts { get; init; }
    public bool IsServerViewer => type == "GenericServerViewer";
    public bool IsServerFile => IsServerViewer && serverFile != null;
    public bool isLoggedIn { get; init; }
}

internal sealed record NetworkUse
{
    public long lastMinute { get; init; }
    public long last5Minutes { get; init; }
    public long lastHour { get; init; }
    public long lastDay { get; init; }
}

internal sealed record ConnectionAccount
{
    public string inAppDisplayName { get; init; } = "";
}

internal sealed record LoginResult
{
    public string type { get; init; } = "";
    public bool isTwoFactorEmail { get; init; }
}

internal sealed record Progress
{
    public string name { get; init; } = "";
    public int accomplished { get; init; }
    public int total { get; init; }
}
