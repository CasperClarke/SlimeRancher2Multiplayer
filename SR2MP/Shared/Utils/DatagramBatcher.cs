using System.Net;
using System.Net.Sockets;

namespace SR2MP.Shared.Utils;

/// <summary>
/// Packs the small datagrams sent to one player within a couple of milliseconds into one UDP
/// datagram. Most packets are well under 100 bytes (actor updates, acknowledgements) and were sent
/// one datagram each, hundreds a second. On Wi-Fi each frame costs about the same airtime however
/// small it is, and each send was its own call into the network stack, mostly on the game's thread.
/// </summary>
/// <remarks>
/// A batch is <see cref="BatchMarker"/>, then for each datagram its length (2 bytes, little endian)
/// and its bytes. A batch holding a single datagram is sent as that datagram alone.
/// </remarks>
internal sealed class DatagramBatcher : IDisposable
{
    /// <summary>First byte of a batch. Not a packet type, so it can't be mistaken for a packet.</summary>
    internal const byte BatchMarker = (byte)SR2MP.Packets.Utils.PacketType.ReservedBatch;

    // Fits an Ethernet frame without IP fragmentation (1472 bytes of UDP payload) with room for
    // tunnels and VPNs, and fits the receive buffers (2048 bytes).
    private const int MaxBatchBytes = 1200;
    private const int LengthPrefixBytes = 2;

    // How long the first datagram of a batch waits for others. Windows may round it up to ~16 ms.
    private const int GatherMilliseconds = 2;

    private sealed class Batch
    {
        public readonly byte[] Buffer = new byte[MaxBatchBytes];
        public int Length = 1;
        public int Count;
    }

    private readonly Action<byte[], int, int, IPEndPoint> sendTo;
    private readonly Dictionary<IPEndPoint, Batch> batches = new();
    private readonly object gate = new();
    private readonly System.Threading.AutoResetEvent wake = new(false);
    private readonly System.Threading.Thread thread;
    private volatile bool running = true;
    private bool flushScheduled;
    private long lastErrorLog;

    public DatagramBatcher(Action<byte[], int, int, IPEndPoint> sendTo, string threadName)
    {
        this.sendTo = sendTo;
        thread = new System.Threading.Thread(FlushLoop) { IsBackground = true, Name = threadName };
        thread.Start();
    }

    /// <summary>Queues a datagram. The bytes are copied, so the caller may reuse its buffer.</summary>
    public void Send(byte[] data, int offset, int count, IPEndPoint endPoint)
    {
        lock (gate)
        {
            batches.TryGetValue(endPoint, out var batch);

            if (!running || 1 + LengthPrefixBytes + count > MaxBatchBytes)
            {
                // Too big to share a datagram: send what was queued first, to keep the order.
                if (batch != null)
                    FlushBatch(batch, endPoint);

                SendSafely(data, offset, count, endPoint, 1);
                return;
            }

            if (batch == null)
            {
                batch = new Batch();
                batch.Buffer[0] = BatchMarker;
                batches[endPoint] = batch;
            }

            if (batch.Length + LengthPrefixBytes + count > MaxBatchBytes)
                FlushBatch(batch, endPoint);

            var buffer = batch.Buffer;
            buffer[batch.Length]     = (byte)count;
            buffer[batch.Length + 1] = (byte)(count >> 8);
            System.Buffer.BlockCopy(data, offset, buffer, batch.Length + LengthPrefixBytes, count);
            batch.Length += LengthPrefixBytes + count;
            batch.Count++;

            if (flushScheduled)
                return;

            flushScheduled = true;
        }

        wake.Set();
    }

    /// <summary>Sends everything queued now, e.g. before the socket closes.</summary>
    public void FlushAll()
    {
        lock (gate)
        {
            flushScheduled = false;

            foreach (var (endPoint, batch) in batches)
                FlushBatch(batch, endPoint);
        }
    }

    /// <summary>Sends what is queued and stops batching; later sends go out at once.</summary>
    public void Dispose()
    {
        running = false;
        wake.Set();
        FlushAll();
    }

    private void FlushLoop()
    {
        while (running)
        {
            wake.WaitOne();

            if (!running)
                break;

            System.Threading.Thread.Sleep(GatherMilliseconds);
            FlushAll();
        }
    }

    // Call with the lock held.
    private void FlushBatch(Batch batch, IPEndPoint endPoint)
    {
        if (batch.Count == 0)
            return;

        if (batch.Count == 1)
            SendSafely(batch.Buffer, 1 + LengthPrefixBytes, batch.Length - 1 - LengthPrefixBytes, endPoint, 1);
        else
            SendSafely(batch.Buffer, 0, batch.Length, endPoint, batch.Count);

        batch.Length = 1;
        batch.Count  = 0;
    }

    private void SendSafely(byte[] data, int offset, int count, IPEndPoint endPoint, int packetsInside)
    {
        try
        {
            sendTo(data, offset, count, endPoint);
            NetStats.DatagramSent(count, packetsInside);
        }
        catch (ObjectDisposedException)
        {
            // The socket closed: the connection is over.
        }
        catch (SocketException ex)
        {
            NetStats.SendFailed();
            var now = Environment.TickCount64;
            if (now - lastErrorLog > 10_000)
            {
                lastErrorLog = now;
                SrLogger.LogWarning($"Sending to {endPoint} failed (network error {ex.ErrorCode}).");
            }
        }
    }

    /// <summary>
    /// Calls <paramref name="handle"/> for each datagram in what was received, copied to the start of
    /// <paramref name="scratch"/> (packet handlers read from offset 0), or once for a plain datagram.
    /// </summary>
    public static void Unpack<TState>(byte[] received, int length, byte[] scratch, TState state,
        Action<TState, byte[], int> handle)
    {
        NetStats.DatagramReceived(length);

        if (length == 0 || received[0] != BatchMarker)
        {
            if (length > 0)
                NetStats.PacketReceived(received[0], length);

            handle(state, received, length);
            return;
        }

        var offset = 1;
        while (offset + LengthPrefixBytes <= length)
        {
            var count = received[offset] | (received[offset + 1] << 8);
            offset += LengthPrefixBytes;

            if (count == 0 || offset + count > length || count > scratch.Length)
            {
                SrLogger.LogPacketSize($"Malformed batch dropped ({length} bytes)");
                return;
            }

            System.Buffer.BlockCopy(received, offset, scratch, 0, count);
            offset += count;

            NetStats.PacketReceived(scratch[0], count);

            handle(state, scratch, count);
        }
    }
}
