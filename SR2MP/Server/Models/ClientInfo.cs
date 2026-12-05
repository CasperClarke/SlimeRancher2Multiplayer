using System.Net;

namespace SR2MP.Server.Models;

public sealed class ClientInfo
{
    public readonly IPEndPoint EndPoint;
    public readonly string PlayerId;

    private DateTime lastHeartbeat;

    // Set (Environment.TickCount64) when reliable packets to this player were given up on: their
    // game still sends, but does not acknowledge what it is sent, so it is missing the world's
    // changes. Cleared when they answer again (and get the world again) or are disconnected.
    internal long StalledSinceTicks;
    internal int LostPackets;

    // When the host last sent them the world on its own after such a stall. Their game asks for it
    // too once the host answers again; that request is then not needed (and not refused).
    internal long AutoResyncedTicks;

    /// <summary>Why the host removed this player, shown instead of "left the world". Null if they left.</summary>
    internal volatile string? RemovalReason;

    internal ClientInfo(IPEndPoint endPoint, string playerId = "")
    {
        EndPoint = endPoint;
        lastHeartbeat = DateTime.UtcNow;
        PlayerId = playerId;
    }

    public void UpdateHeartbeat() => lastHeartbeat = DateTime.UtcNow;

    public bool IsTimedOut()
        => (DateTime.UtcNow - lastHeartbeat).TotalSeconds > TimeoutSeconds;

    // Long enough to ride out a Wi-Fi access point switch or re-key, which went silent for 20-40 s.
    public const int TimeoutSeconds = 60;

    public string GetClientInfo() => EndPoint.Address + ":" + EndPoint.Port;
}