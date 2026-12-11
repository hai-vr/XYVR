namespace XYVR.Core;

public class ConnectorManagement
{
    public List<Connector> Connectors { get; }

    public ConnectorManagement(Connector[] connectors)
    {
        Connectors = connectors.ToList();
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

    public void UpdateConnector(Connector connector)
    {
        var existingConnector = Connectors.First(conn => conn.guid == connector.guid);
        existingConnector.displayName = connector.displayName;
        existingConnector.refreshMode = connector.refreshMode;
        existingConnector.liveMode = connector.liveMode;
        existingConnector.account = connector.account;
        existingConnector.servers = connector.servers;
    }

    /// Returns false if that is not a valid server address, or not a server viewer connection.
    public bool AddServer(string guid, string address)
    {
        var connector = GetConnector(guid);
        if (connector.type != ConnectorType.GenericServerViewer || ServerAddress.ParseOrNull(address) is not { } server) return false;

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

    public void DeleteConnector(string guid)
    {
        Connectors.Remove(Connectors.First(conn => conn.guid == guid));
    }

    public Connector GetConnector(string guid)
    {
        return Connectors.First(conn => conn.guid == guid);
    }
}