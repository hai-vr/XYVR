using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace XYVR.Core;

/// Bytes sent and received during the latest minute, 5 minutes, hour, and day.
public record NetworkUsageTotals(long lastMinute, long last5Minutes, long lastHour, long lastDay);

/// Counts the bytes that one connection sends and receives. This is only kept in memory.
public class NetworkUsage(Func<DateTime>? now = null)
{
    // A day of slots is at most 17280 entries.
    private static readonly long SlotTicks = TimeSpan.FromSeconds(5).Ticks;

    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);
    private readonly LinkedList<(long slot, long bytes)> _slots = new();

    public void Add(long bytes)
    {
        if (bytes <= 0) return;

        lock (_slots)
        {
            var slot = _now().Ticks / SlotTicks;
            if (_slots.Last is { } last && last.Value.slot >= slot)
            {
                last.Value = (last.Value.slot, last.Value.bytes + bytes);
                return;
            }

            _slots.AddLast((slot, bytes));
            while (_slots.First!.Value.slot <= slot - Slots(TimeSpan.FromDays(1))) _slots.RemoveFirst();
        }
    }

    public NetworkUsageTotals Totals()
    {
        lock (_slots)
        {
            var slot = _now().Ticks / SlotTicks;
            long minute = 0, fiveMinutes = 0, hour = 0, day = 0;
            for (var node = _slots.Last; node != null; node = node.Previous)
            {
                var age = slot - node.Value.slot;
                if (age >= Slots(TimeSpan.FromDays(1))) break;

                day += node.Value.bytes;
                if (age < Slots(TimeSpan.FromHours(1))) hour += node.Value.bytes;
                if (age < Slots(TimeSpan.FromMinutes(5))) fiveMinutes += node.Value.bytes;
                if (age < Slots(TimeSpan.FromMinutes(1))) minute += node.Value.bytes;
            }

            return new NetworkUsageTotals(minute, fiveMinutes, hour, day);
        }
    }

    private static long Slots(TimeSpan duration) => duration.Ticks / SlotTicks;

    /// All requests must go through a handler made here to be counted. The bytes are those of the TCP stream, so they
    /// include the encryption and the headers, and compressed contents count for their compressed size.
    public SocketsHttpHandler NewHttpHandler(CookieContainer? cookies = null, DecompressionMethods decompression = DecompressionMethods.None)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = decompression,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
                    return new CountingStream(new NetworkStream(socket, ownsSocket: true), this);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
        if (cookies != null) handler.CookieContainer = cookies;
        return handler;
    }

    private sealed class CountingStream(Stream inner, NetworkUsage usage) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await inner.ReadAsync(buffer, cancellationToken);
            usage.Add(count);
            return count;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken);
            usage.Add(buffer.Length);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            usage.Add(read);
            return read;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            usage.Add(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            await base.DisposeAsync();
        }
    }
}

/// The network usage of each connection, by connector GUID.
public class NetworkUsages
{
    private readonly ConcurrentDictionary<string, NetworkUsage> _usages = new();

    public NetworkUsage Of(string connectorGuid) => _usages.GetOrAdd(connectorGuid, _ => new NetworkUsage());
}
