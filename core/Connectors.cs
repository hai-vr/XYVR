namespace XYVR.Core;

[Serializable]
public class Connector
{
    public required string guid;
    
    public required string displayName;
    public required ConnectorType type;
    public required RefreshMode refreshMode;
    public required LiveMode liveMode;

    public ConnectorAccount? account;

    /// Server viewer connections only: the addresses being watched. Replaced as a whole when it changes.
    public string[]? servers;

    /// Server viewer connections only. When not null, this connection is for a server file, which an external program
    /// fills with servers, and it has no addresses of its own. Empty while the path isn't known yet.
    public string? serverFile;

    /// The hosts which thumbnails of the server file may come from. Null accepts any host, empty accepts none.
    public string[]? thumbnailHosts;
}

[Serializable]
public class ConnectorAccount
{
    public required NamedApp namedApp;
    public required string qualifiedAppName;

    public required string inAppIdentifier;
    public required string inAppDisplayName;
}

public enum ConnectorType
{
    Offline,
    ResoniteAPI,
    VRChatAPI,
    ChilloutVRAPI,
    ClusterAPI,
    GenericServerViewer,
}

public enum RefreshMode
{
    ManualUpdatesOnly,
    ContinuousLightUpdates,
    ContinuousFullUpdates,
}

public enum LiveMode
{
    NoLiveFunction,
    OnlyInGameStatus,
    FullStatus,
}