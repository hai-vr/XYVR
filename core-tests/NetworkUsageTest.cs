using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using XYVR.Core;

namespace core_tests;

[TestFixture]
public class NetworkUsageTest
{
    [Test]
    public void It_should_forget_what_is_older_than_each_period()
    {
        var now = new DateTime(2000, 1, 1);
        var usage = new NetworkUsage(() => now);

        usage.Add(1);
        now += TimeSpan.FromHours(23);
        usage.Add(10);
        now += TimeSpan.FromMinutes(30);
        usage.Add(100);
        now += TimeSpan.FromMinutes(4);
        usage.Add(1000);
        Assert.That(usage.Totals(), Is.EqualTo(new NetworkUsageTotals(1000, 1100, 1110, 1111)));

        now += TimeSpan.FromMinutes(1);
        Assert.That(usage.Totals(), Is.EqualTo(new NetworkUsageTotals(0, 1000, 1110, 1111)));

        now += TimeSpan.FromHours(1);
        Assert.That(usage.Totals(), Is.EqualTo(new NetworkUsageTotals(0, 0, 0, 1110)));

        now += TimeSpan.FromDays(1);
        Assert.That(usage.Totals(), Is.EqualTo(new NetworkUsageTotals(0, 0, 0, 0)));
    }

    [Test]
    public async Task It_should_count_every_byte_of_a_request()
    {
        const string response = "HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello";
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var buffer = new byte[4096];
            var received = 0;
            while (!Encoding.ASCII.GetString(buffer, 0, received).Contains("\r\n\r\n")) received += await client.GetStream().ReadAsync(buffer.AsMemory(received));
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(response));
            return received;
        });

        var usage = new NetworkUsage();
        using var http = new HttpClient(usage.NewHttpHandler());
        Assert.That(await http.GetStringAsync($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/"), Is.EqualTo("hello"));

        Assert.That(usage.Totals().lastMinute, Is.EqualTo(await server + response.Length));
    }

    [Test]
    public async Task It_should_keep_counting_a_websocket_after_its_handler_is_disposed()
    {
        using var listener = new HttpListener();
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var release = new TaskCompletionSource();
        var server = Task.Run(async () =>
        {
            var socket = (await (await listener.GetContextAsync()).AcceptWebSocketAsync(null)).WebSocket;
            await release.Task;
            await socket.SendAsync(new byte[50_000], WebSocketMessageType.Binary, true, CancellationToken.None);
        });

        var usage = new NetworkUsage();
        using var client = new ClientWebSocket();
        using (var http = new HttpMessageInvoker(usage.NewHttpHandler()))
        {
            await client.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), http, CancellationToken.None);
        }

        var before = usage.Totals().lastMinute;
        release.SetResult();
        var buffer = new byte[60_000];
        var received = 0;
        while (received < 50_000) received += (await client.ReceiveAsync(buffer, CancellationToken.None)).Count;
        await server;

        Assert.That(before, Is.GreaterThan(0));
        Assert.That(usage.Totals().lastMinute - before, Is.InRange(50_000, 50_100));
    }
}
