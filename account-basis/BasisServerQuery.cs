using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using XYVR.Core;

namespace XYVR.AccountAuthority.Basis;

public sealed record BasisServerInfo(string name, string motd, int online, int max);

/// Asks a Basis server for its public information, the same way the server list of the Basis client does:
/// one UDP datagram each way, no login and no password.
/// See BasisServerInfoQuery.cs and BasisServerInfoClient.cs in basisVR/Basis.
public static partial class BasisServerQuery
{
    private const byte UnconnectedMessage = 0x08; // LiteNetLib packet header
    private const uint QueryMagic = 0xBA515101;
    private const uint ResponseMagic = 0xBA515102;
    private const ushort ProtocolVersion = 1;
    private const int QueryPayloadBytes = 384; // Shorter queries are dropped by the server (anti-amplification)

    // A server answers each IP at most once per 500 ms.
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(600);

    /// Returns null if the server did not answer. IPv6 is tried first, then IPv4.
    public static async Task<BasisServerInfo?> QueryOrNull(ServerAddress address, TimeSpan timeout, CancellationToken cancellationToken, Action<long>? transferred = null)
    {
        IPAddress[] resolved;
        try
        {
            resolved = await Dns.GetHostAddressesAsync(address.host, cancellationToken);
        }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            return null;
        }

        var candidates = new[] { AddressFamily.InterNetworkV6, AddressFamily.InterNetwork }
            .Select(family => resolved.FirstOrDefault(ip => ip.AddressFamily == family))
            .OfType<IPAddress>()
            .ToList();

        for (var i = 0; i < candidates.Count; i++)
        {
            var budget = i < candidates.Count - 1 ? timeout / 2 : timeout;
            var info = await QueryEndpointOrNull(new IPEndPoint(candidates[i], address.port), budget, cancellationToken, transferred);
            if (info != null) return info;
        }

        return null;
    }

    private static async Task<BasisServerInfo?> QueryEndpointOrNull(IPEndPoint endpoint, TimeSpan timeout, CancellationToken cancellationToken, Action<long>? transferred)
    {
        var nonce = (ushort)RandomNumberGenerator.GetInt32(0, ushort.MaxValue + 1);
        var query = BuildQuery(nonce);
        var buffer = new byte[4096];

        try
        {
            using var socket = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            await socket.ConnectAsync(endpoint, cancellationToken); // Only accept datagrams from the server

            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < timeout)
            {
                await socket.SendAsync(query, SocketFlags.None, cancellationToken);
                transferred?.Invoke(query.Length);

                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var remaining = timeout - elapsed.Elapsed;
                attempt.CancelAfter(remaining < RetryInterval ? TimeSpan.FromMilliseconds(Math.Max(1, remaining.TotalMilliseconds)) : RetryInterval);
                try
                {
                    while (true)
                    {
                        var length = await socket.ReceiveAsync(buffer, SocketFlags.None, attempt.Token);
                        transferred?.Invoke(length);
                        if (ParseResponseOrNull(buffer.AsSpan(0, length), nonce) is { } info) return info;
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Not answered yet, send again.
                }
            }
        }
        catch (SocketException)
        {
            // No route, port unreachable, etc.
        }

        return null;
    }

    public static byte[] BuildQuery(ushort nonce)
    {
        var packet = new byte[1 + QueryPayloadBytes];
        packet[0] = UnconnectedMessage;
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(1), QueryMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(5), ProtocolVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(7), nonce);
        return packet;
    }

    /// Returns null for anything that is not a well-formed answer to the query with that nonce.
    public static BasisServerInfo? ParseResponseOrNull(ReadOnlySpan<byte> data, ushort nonce)
    {
        // header, u32 magic, u16 protocol, u16 nonce, u16 online, u16 max, string name, string motd
        if (data.Length < 13 || (data[0] & 0x1F) != UnconnectedMessage) return null;
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[1..]) != ResponseMagic) return null;
        if (BinaryPrimitives.ReadUInt16LittleEndian(data[7..]) != nonce) return null;

        var online = BinaryPrimitives.ReadUInt16LittleEndian(data[9..]);
        var max = BinaryPrimitives.ReadUInt16LittleEndian(data[11..]);

        var position = 13;
        if (!TryReadString(data, ref position, out var name) || !TryReadString(data, ref position, out var motd)) return null;

        return new BasisServerInfo(name, motd, online, max);
    }

    private static bool TryReadString(ReadOnlySpan<byte> data, ref int position, out string value)
    {
        value = "";
        if (position + 2 > data.Length) return false;

        int size = BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
        position += 2;
        if (size == 0) return true;

        var length = size - 1;
        if (position + length > data.Length) return false;

        value = Encoding.UTF8.GetString(data.Slice(position, length));
        position += length;
        return true;
    }

    /// Server names may contain TextMeshPro rich-text tags. Only known tags are removed, so that text like "&lt;3" survives.
    public static string StripRichTextTags(string text)
    {
        var parts = NoParse().Split(text); // Odd indexes are the contents of noparse tags
        for (var i = 0; i < parts.Length; i += 2) parts[i] = Tags().Replace(parts[i], "");

        return string.Join("", parts).Trim();
    }

    [GeneratedRegex("<noparse>(.*?)(?:</noparse>|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NoParse();

    [GeneratedRegex(@"<(?:/?(?:align|allcaps|alpha|b|br|color|cspace|font|font-weight|gradient|i|indent|line-height|line-indent|link|lowercase|margin|margin-left|margin-right|mark|mspace|nobr|page|pos|rotate|s|size|smallcaps|space|sprite|strikethrough|style|sub|sup|u|uppercase|voffset|width)(?:[\s=/][^<>]*)?|#[0-9a-fA-F]{3,8}|/#?)>", RegexOptions.IgnoreCase)]
    private static partial Regex Tags();
}
