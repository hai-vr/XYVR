using System.Net;
using System.Net.Sockets;

namespace XYVR.Core;

/// The address of a server watched by a server viewer connection.
public sealed record ServerAddress(string host, int port)
{
    public const int DefaultPort = 4296;

    public override string ToString() => host.Contains(':') ? $"[{host}]:{port}" : $"{host}:{port}";

    /// Accepts host, host:port, [IPv6], [IPv6]:port, or a bare IPv6 address.
    public static ServerAddress? ParseOrNull(string? text)
    {
        var input = text?.Trim() ?? "";
        var host = input;
        string? port = null;

        if (input.StartsWith('['))
        {
            var end = input.IndexOf(']');
            if (end < 0) return null;

            host = input[1..end];
            var rest = input[(end + 1)..];
            if (rest.StartsWith(':')) port = rest[1..];
            else if (rest != "") return null;

            if (!IsIPv6(host)) return null;
        }
        else if (input.Count(c => c == ':') == 1)
        {
            var parts = input.Split(':');
            (host, port) = (parts[0], parts[1]);
        }

        var number = DefaultPort;
        if (port != null && (!int.TryParse(port, out number) || number is < 1 or > 65535)) return null;

        host = host.ToLowerInvariant();
        return Uri.CheckHostName(host) == UriHostNameType.Unknown ? null : new ServerAddress(host, number);
    }

    private static bool IsIPv6(string host) => IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6;
}
