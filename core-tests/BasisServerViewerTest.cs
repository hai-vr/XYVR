using System.Buffers.Binary;
using System.Text;
using Shouldly;
using XYVR.AccountAuthority.Basis;
using XYVR.Core;

namespace core_tests;

public class BasisServerViewerTest
{
    [TestCase("example.com", "example.com:4296")]
    [TestCase(" Example.COM:4297 ", "example.com:4297")]
    [TestCase("10.0.0.2", "10.0.0.2:4296")]
    [TestCase("::1", "[::1]:4296")]
    [TestCase("[::1]:4300", "[::1]:4300")]
    public void Addresses_are_normalized(string input, string expected) => ServerAddress.ParseOrNull(input)!.ToString().ShouldBe(expected);

    [TestCase("")]
    [TestCase("example.com:0")]
    [TestCase("example.com:70000")]
    [TestCase("example.com:abc")]
    [TestCase("http://example.com")]
    [TestCase("two words")]
    [TestCase("[example.com]:1")]
    public void Bad_addresses_are_refused(string input) => ServerAddress.ParseOrNull(input).ShouldBeNull();

    private static byte[] Response(ushort nonce, ushort online, ushort max, string name, string motd)
    {
        var data = new List<byte> { 0x08 };
        void U16(ushort value) => data.AddRange(BitConverter.GetBytes(value));
        void String(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            U16((ushort)(bytes.Length == 0 ? 0 : bytes.Length + 1));
            data.AddRange(bytes);
        }

        var magic = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(magic, 0xBA515102);
        data.AddRange(magic);
        U16(1);
        U16(nonce);
        U16(online);
        U16(max);
        String(name);
        String(motd);
        return data.ToArray();
    }

    [Test]
    public void Parses_a_response()
    {
        var info = BasisServerQuery.ParseResponseOrNull(Response(7, 3, 32, "サーバー", ""), 7);

        info.ShouldBe(new BasisServerInfo("サーバー", "", 3, 32));
    }

    [Test]
    public void Refuses_another_nonce_and_truncated_data()
    {
        var response = Response(7, 3, 32, "Name", "Motd");

        BasisServerQuery.ParseResponseOrNull(response, 8).ShouldBeNull();
        for (var length = 0; length < response.Length; length++)
        {
            BasisServerQuery.ParseResponseOrNull(response.AsSpan(0, length), 7).ShouldBeNull();
        }
    }

    [Test]
    public void Strips_only_known_rich_text_tags()
    {
        BasisServerQuery.StripRichTextTags("<color=#ff0000><b>Hai</b></color> <3").ShouldBe("Hai <3");
    }

    [Test]
    public async Task Shows_servers_with_players_and_empties_them_when_they_leave_stop_answering_or_are_removed()
    {
        var monitoring = new LiveStatusMonitoring();
        var a = ServerAddress.ParseOrNull("a.example")!;
        var b = ServerAddress.ParseOrNull("b.example")!;
        var servers = new List<ServerAddress> { a, b };
        var answers = new Dictionary<ServerAddress, BasisServerInfo?>
        {
            [a] = new("A", "", 2, 32),
            [b] = new("B", "", 0, 32)
        };
        var viewer = new BasisServerMonitoring(monitoring, () => servers.ToList(), query: (address, _) => Task.FromResult(answers[address]));
        int? Players(ServerAddress address) => monitoring.GetAllSessions().SingleOrDefault(s => s.inAppSessionIdentifier == address.ToString())?.currentAttendance;

        await viewer.Poll(CancellationToken.None);
        Players(a).ShouldBe(2);
        Players(b).ShouldBeNull(); // Never had anyone, so there is no session for it

        answers[a] = null;
        await viewer.Poll(CancellationToken.None);
        Players(a).ShouldBe(2); // One lost answer is not enough
        await viewer.Poll(CancellationToken.None);
        Players(a).ShouldBe(0);

        answers[a] = new("A", "", 5, 32);
        answers[b] = new("B", "", 1, 32);
        await viewer.Poll(CancellationToken.None);
        Players(a).ShouldBe(5);
        Players(b).ShouldBe(1);

        answers[a] = new("A", "", 0, 32);
        servers.Remove(b);
        await viewer.Poll(CancellationToken.None);
        Players(a).ShouldBe(0);
        Players(b).ShouldBe(0);
    }
}
