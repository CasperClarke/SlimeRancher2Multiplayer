using System.Text;
using SR2MP.Packets.Utils;

namespace SR2MP.Shared.Utils;

/// <summary>
/// Counts what goes over the network and logs a summary at most once a minute, starting with
/// "Network, last 60 s". Counting is lock-free: it runs on the game, receive and resend threads.
/// </summary>
internal static class NetStats
{
    private const int ReportSeconds = 60;
    private const int TopTypes = 6;

    private sealed class Window
    {
        public readonly long[] SentCount = new long[256];
        public readonly long[] SentBytes = new long[256];
        public readonly long[] ReceivedCount = new long[256];
        public readonly long[] ReceivedBytes = new long[256];
        public readonly long[] Resent = new long[256];
        public readonly long[] GivenUp = new long[256];

        public long DatagramsSent;
        public long DatagramBytesSent;
        public long BatchesSent;
        public long PacketsInBatches;
        public long DatagramsReceived;
        public long DatagramBytesReceived;
        public long Duplicates;
        public long Corrupted;
        public long SendErrors;

        public long AckCount;
        public long AckTotalMicros;
        public long AckMaxMicros;
        public long AckOver250Ms;
        public long AckedAfterResend;

        public long PendingMax;
    }

    private static Window current = new();
    private static long windowStart = Environment.TickCount64;
    private static System.Threading.Timer? timer;

    private static Window W => Volatile.Read(ref current);

    private static void EnsureTimer()
    {
        if (timer != null)
            return;

        var created = new System.Threading.Timer(_ => Report(), null,
            TimeSpan.FromSeconds(ReportSeconds), TimeSpan.FromSeconds(ReportSeconds));

        if (Interlocked.CompareExchange(ref timer, created, null) != null)
            created.Dispose();
    }

    /// <summary>A packet handed to the network (once per player it goes to), before batching.</summary>
    public static void PacketSent(byte type, int bytes)
    {
        EnsureTimer();
        var w = W;
        Interlocked.Increment(ref w.SentCount[type]);
        Interlocked.Add(ref w.SentBytes[type], bytes);
    }

    /// <summary>A datagram or chunk received, after unpacking a batch.</summary>
    public static void PacketReceived(byte type, int bytes)
    {
        EnsureTimer();
        var w = W;
        Interlocked.Increment(ref w.ReceivedCount[type]);
        Interlocked.Add(ref w.ReceivedBytes[type], bytes);
    }

    /// <summary>One UDP datagram on the wire.</summary>
    public static void DatagramSent(int bytes, int packetsInside)
    {
        var w = W;
        Interlocked.Increment(ref w.DatagramsSent);
        Interlocked.Add(ref w.DatagramBytesSent, bytes);

        if (packetsInside > 1)
        {
            Interlocked.Increment(ref w.BatchesSent);
            Interlocked.Add(ref w.PacketsInBatches, packetsInside);
        }
    }

    public static void DatagramReceived(int bytes)
    {
        var w = W;
        Interlocked.Increment(ref w.DatagramsReceived);
        Interlocked.Add(ref w.DatagramBytesReceived, bytes);
    }

    public static void SendFailed() => Interlocked.Increment(ref W.SendErrors);
    public static void Duplicate() => Interlocked.Increment(ref W.Duplicates);
    public static void Corrupted() => Interlocked.Increment(ref W.Corrupted);
    public static void Resent(byte type) => Interlocked.Increment(ref W.Resent[type]);
    public static void GivenUp(byte type, int count) => Interlocked.Add(ref W.GivenUp[type], count);

    /// <summary>A reliable packet fully acknowledged, <paramref name="elapsed"/> after it was first sent.</summary>
    public static void Acked(TimeSpan elapsed, bool wasResent)
    {
        var w = W;

        if (wasResent)
        {
            Interlocked.Increment(ref w.AckedAfterResend);
            return;
        }

        var micros = (long)elapsed.TotalMilliseconds * 1000;
        Interlocked.Increment(ref w.AckCount);
        Interlocked.Add(ref w.AckTotalMicros, micros);

        if (micros > 250_000)
            Interlocked.Increment(ref w.AckOver250Ms);

        long seen;
        while (micros > (seen = Interlocked.Read(ref w.AckMaxMicros))
               && Interlocked.CompareExchange(ref w.AckMaxMicros, micros, seen) != seen)
        {
        }
    }

    /// <summary>Reliable packets still waiting for an acknowledgement.</summary>
    public static void Pending(int count)
    {
        var w = W;
        long seen;
        while (count > (seen = Interlocked.Read(ref w.PendingMax))
               && Interlocked.CompareExchange(ref w.PendingMax, count, seen) != seen)
        {
        }
    }

    private static void Report()
    {
        try
        {
            var w = Interlocked.Exchange(ref current, new Window());
            var now = Environment.TickCount64;
            var seconds = Math.Max(1, (now - Interlocked.Exchange(ref windowStart, now)) / 1000.0);

            var sentPackets = w.SentCount.Sum();
            var receivedPackets = w.ReceivedCount.Sum();
            if (sentPackets == 0 && receivedPackets == 0)
                return;

            var role = Main.Server.IsRunning ? "hosting" : Main.Client.IsConnected ? "connected to a host" : "not connected";
            var text = new StringBuilder();

            text.Append($"Network, last {seconds:0} s ({role}): ");
            text.Append($"sent {sentPackets} packets ({sentPackets / seconds:0}/s, {Kb(w.SentBytes.Sum())}) ");
            text.Append($"in {w.DatagramsSent} datagrams ({w.DatagramsSent / seconds:0}/s, {Kb(w.DatagramBytesSent)}");
            if (w.BatchesSent > 0)
                text.Append($"; {w.BatchesSent} batches of {(double)w.PacketsInBatches / w.BatchesSent:0.0} on average");
            text.Append("); ");
            text.Append($"received {receivedPackets} packets ({receivedPackets / seconds:0}/s) ");
            text.Append($"in {w.DatagramsReceived} datagrams ({Kb(w.DatagramBytesReceived)}).");

            text.Append($"\n  Acknowledged first time: {w.AckCount}");
            if (w.AckCount > 0)
            {
                text.Append($", round trip {w.AckTotalMicros / 1000.0 / w.AckCount:0} ms on average, ");
                text.Append($"{w.AckMaxMicros / 1000.0:0} ms at most, {w.AckOver250Ms} over 250 ms");
            }
            text.Append($". After a resend: {w.AckedAfterResend}. ");
            text.Append($"Resent: {w.Resent.Sum()}{TypeList(w.Resent)}. ");
            text.Append($"Given up: {w.GivenUp.Sum()}{TypeList(w.GivenUp)}. ");
            text.Append($"Most waiting for an ack at once: {w.PendingMax}.");

            if (w.Duplicates > 0 || w.Corrupted > 0 || w.SendErrors > 0)
                text.Append($" Duplicates ignored: {w.Duplicates}, corrupted: {w.Corrupted}, send errors: {w.SendErrors}.");

            text.Append($"\n  Most sent: {TopList(w.SentCount, w.SentBytes)}");
            text.Append($"\n  Most received: {TopList(w.ReceivedCount, w.ReceivedBytes)}");

            SrLogger.LogMessage(text.ToString());
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Network stats report failed: {ex.Message}");
        }
    }

    private static string Kb(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / (1024.0 * 1024.0):0.0} MB"
        : $"{bytes / 1024.0:0} KB";

    private static string TypeName(int type) => Enum.IsDefined(typeof(PacketType), (byte)type)
        ? ((PacketType)type).ToString()
        : $"type {type}";

    private static string TopList(long[] counts, long[] bytes)
    {
        var top = Enumerable.Range(0, 256)
            .Where(i => counts[i] > 0)
            .OrderByDescending(i => counts[i])
            .Take(TopTypes)
            .Select(i => $"{TypeName(i)} {counts[i]} ({Kb(bytes[i])})");

        var list = string.Join(", ", top);
        return list.Length > 0 ? list : "nothing";
    }

    private static string TypeList(long[] counts)
    {
        var top = Enumerable.Range(0, 256)
            .Where(i => counts[i] > 0)
            .OrderByDescending(i => counts[i])
            .Take(TopTypes)
            .Select(i => $"{TypeName(i)} {counts[i]}")
            .ToList();

        return top.Count > 0 ? $" ({string.Join(", ", top)})" : string.Empty;
    }
}
