namespace XYVR.Core;

public class ConnectorManagement
{
    public List<Connector> Connectors { get; }

    public ConnectorManagement(Connector[] connectors)
    {
        Connectors = connectors.ToList();
        SeparateServerFiles();
    }
    
    public Connector CreateNewConnector(ConnectorType connectorType)
    {
        var connector = new Connector
        {
            guid = XYVRGuids.ForConnector(),
            displayName = "",
            type = connectorType,
            refreshMode = RefreshMode.ContinuousFullUpdates,
            liveMode = LiveMode.OnlyInGameStatus,
            account = null
        };
        
        Connectors.Add(connector);

        return connector;
    }

    public Connector CreateServerFileConnector()
    {
        var connector = CreateNewConnector(ConnectorType.GenericServerViewer);
        connector.serverFile = "";
        return connector;
    }

    // An earlier build let one connection have both addresses and a file.
    private void SeparateServerFiles()
    {
        foreach (var connector in Connectors.Where(connector => connector.serverFile != null && connector.servers is { Length: > 0 }).ToList())
        {
            if (connector.serverFile != "")
            {
                var file = CreateServerFileConnector();
                file.liveMode = connector.liveMode;
                file.serverFile = connector.serverFile;
                file.thumbnailHosts = connector.thumbnailHosts;
            }

            connector.serverFile = null;
            connector.thumbnailHosts = null;
        }
    }

    public void UpdateConnector(Connector connector)
    {
        var existingConnector = Connectors.First(conn => conn.guid == connector.guid);
        existingConnector.displayName = connector.displayName;
        existingConnector.refreshMode = connector.refreshMode;
        existingConnector.liveMode = connector.liveMode;
        existingConnector.account = connector.account;
        existingConnector.servers = connector.servers;
        existingConnector.serverFile = connector.serverFile;
        existingConnector.thumbnailHosts = connector.thumbnailHosts;
    }

    /// Returns false if that is not a valid server address, or not a server viewer connection.
    public bool AddServer(string guid, string address)
    {
        var connector = GetConnector(guid);
        if (connector.type != ConnectorType.GenericServerViewer || connector.serverFile != null || ServerAddress.ParseOrNull(address) is not { } server) return false;

        var servers = connector.servers ?? [];
        if (!servers.Contains(server.ToString())) connector.servers = [..servers, server.ToString()];

        return true;
    }

    public void RemoveServer(string guid, string address)
    {
        var connector = GetConnector(guid);
        connector.servers = connector.servers?.Where(server => server != address).ToArray();
    }

    /// The servers of all server viewer connections that are monitored.
    public IReadOnlyList<ServerAddress> WatchedServers() => Connectors.ToArray()
        .Where(connector => connector.type == ConnectorType.GenericServerViewer && connector.liveMode != LiveMode.NoLiveFunction)
        .SelectMany(connector => connector.servers ?? [])
        .Select(ServerAddress.ParseOrNull)
        .OfType<ServerAddress>()
        .Distinct()
        .ToList();

    /// The server viewer connections which are the reason for watching this server.
    public IReadOnlyList<string> WatchersOf(ServerAddress address) => Connectors.ToArray()
        .Where(connector => connector.type == ConnectorType.GenericServerViewer && connector.liveMode != LiveMode.NoLiveFunction)
        .Where(connector => (connector.servers ?? []).Any(server => Equals(ServerAddress.ParseOrNull(server), address)))
        .Select(connector => connector.guid)
        .ToList();

    /// Returns false if that is not a full path, or not a server file connection.
    public bool SetServerFile(string guid, string path)
    {
        var connector = GetConnector(guid);
        if (connector.serverFile == null || ServerFile.PathOrNull(path) is not { } fullPath) return false;

        connector.serverFile = fullPath;
        return true;
    }

    public void SetThumbnailHosts(string guid, bool acceptAny, string hosts)
    {
        var connector = GetConnector(guid);
        connector.thumbnailHosts = acceptAny ? null : ServerFile.ParseHosts(hosts);
    }

    /// The files of all server viewer connections that are monitored.
    public IReadOnlyList<ServerFileSource> WatchedServerFiles() => Connectors.ToArray()
        .Where(connector => connector.type == ConnectorType.GenericServerViewer && connector.liveMode != LiveMode.NoLiveFunction && !string.IsNullOrEmpty(connector.serverFile))
        .Select(connector => new ServerFileSource(connector.serverFile!, connector.thumbnailHosts))
        .ToList();

    public void DeleteConnector(string guid)
    {
        Connectors.Remove(Connectors.First(conn => conn.guid == guid));
    }

    public Connector GetConnector(string guid)
    {
        return Connectors.First(conn => conn.guid == guid);
    }
}