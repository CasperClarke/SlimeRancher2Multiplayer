using System.Buffers;
using System.Net;
using System.Net.Sockets;
using SR2MP.Packets.Utils;
using SR2MP.Server.Models;
using SR2MP.Shared.Managers;
using SR2MP.Shared.Utils;

namespace SR2MP.Server.Managers;

internal sealed class NetworkManager
{
    private UdpClient? udpClient;
    private volatile bool isRunning;
    private Thread? receiveThread;
    private ReliabilityManager? reliabilityManager;
    private DatagramBatcher? batcher;

    // Players whose game has sent a batch, so it can unpack them. Until then they get plain
    // datagrams: a player on an older build then still gets the "different build" message
    // instead of a join that never finishes.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<IPEndPoint, byte> batchingPeers = new();

    public event Action<byte[], int, IPEndPoint>? OnDataReceived;

    /// <summary>Reliable packets to a player were given up on. Raised on the resend thread.</summary>
    public event Action<IPEndPoint, int>? PacketsGivenUp;

    public bool IsRunning => isRunning;

    public void Start(int port, bool enableIPv6 = true)
    {
        if (isRunning)
        {
            SrLogger.LogMessage("Server is already running!");
            return;
        }

        try
        {
            if (enableIPv6)
            {
                udpClient = new UdpClient(AddressFamily.InterNetworkV6);
                udpClient.Client.DualMode = true;
                udpClient.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                SrLogger.LogMessage($"Server started in dual mode (IPv6 + IPv4) on port: {port}");
            }
            else
            {
                udpClient = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                SrLogger.LogMessage($"Server started in IPv4 mode on port: {port}");
            }

            udpClient.Client.ReceiveBufferSize = 512 * 1024;
            udpClient.Client.SendBufferSize = 512 * 1024;
            udpClient.Client.ReceiveTimeout = 0;

            var socket = udpClient.Client;
            batcher = new DatagramBatcher(
                (data, offset, count, endPoint) => socket.SendTo(data, offset, count, SocketFlags.None, endPoint),
                "SR2MP host send batcher");

            reliabilityManager = new ReliabilityManager(SendRaw);
            reliabilityManager.PacketsGivenUp += (endPoint, count) => PacketsGivenUp?.Invoke(endPoint, count);
            reliabilityManager.Start();

            isRunning = true;

            receiveThread = new Thread(new Action(ReceiveLoop))
            {
                IsBackground = true
            };
            receiveThread.Start();
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Failed to start Server: {ex}");
            throw;
        }
    }

    private void ReceiveLoop()
    {
        if (udpClient == null)
        {
            SrLogger.LogError("Server is null in ReceiveLoop!");
            return;
        }

        SrLogger.LogMessage("Server ReceiveLoop started!");

        EndPoint remoteEp = new IPEndPoint(IPAddress.IPv6Any, 0);
        var receiveBuffer = ArrayPool<byte>.Shared.Rent(2048);
        var unpackBuffer = ArrayPool<byte>.Shared.Rent(2048);

        try
        {
            while (isRunning)
            {
                try
                {
                    var receivedBytes = udpClient.Client.ReceiveFrom(receiveBuffer, ref remoteEp);

                    if (receivedBytes > 0)
                    {
                        if (receiveBuffer[0] == DatagramBatcher.BatchMarker)
                            batchingPeers.TryAdd((IPEndPoint)remoteEp, 0);

                        DatagramBatcher.Unpack(receiveBuffer, receivedBytes, unpackBuffer, (this, (IPEndPoint)remoteEp),
                            static (state, data, length) => state.Item1.OnDataReceived?.Invoke(data, length, state.Item2));
                    }
                }
                catch (SocketException)
                {
                    // never happens, no timeout set
                }
                catch (Exception ex)
                {
                    if (isRunning)
                        SrLogger.LogError($"ReceiveLoop error: {ex}");
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(receiveBuffer);
            ArrayPool<byte>.Shared.Return(unpackBuffer);
            SrLogger.LogMessage("Server ReceiveLoop stopped");
        }
    }

    public void Send(ReadOnlySpan<byte> data, IPEndPoint endPoint, PacketReliability? reliability = null,
        NetworkChannel channel = NetworkChannel.Default)
    {
        if (udpClient == null || !isRunning)
        {
            SrLogger.LogWarning("Cannot send: Server not running!");
            return;
        }

        try
        {
            var packetReliability = reliability ?? PacketReliability.Unreliable;
            ushort sequenceNumber = 0;

            if (packetReliability.HasFlag(PacketReliability.Ordered))
                sequenceNumber = reliabilityManager?.GetNextSequenceNumber(channel, data[0], endPoint, packetReliability) ?? 0;

            NetStats.PacketSent(data[0], data.Length);

            var splitResult = PacketChunkManager.SplitPacket(data, packetReliability, channel, sequenceNumber, endPoint, out var packetId);

            // Reliable packets are tracked until acknowledged. The reliability manager sends large ones
            // itself (paced), and anything queued behind a large one, so they arrive in order.
            var sendNow = true;

            if (packetReliability.HasFlag(PacketReliability.Reliable) && reliabilityManager != null)
                sendNow = reliabilityManager.TrackPacket(splitResult, endPoint, packetId, data[0], packetReliability);

            if (sendNow)
            {
                for (var i = 0; i < splitResult.Count; i++)
                    SendRaw(splitResult.Chunks[i], endPoint);
            }

            if (!packetReliability.HasFlag(PacketReliability.Reliable))
                splitResult.Dispose();
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Send failed to {endPoint}: {ex}");
        }
    }

    public void Broadcast(ReadOnlySpan<byte> data, ICollection<ClientInfo> endPoints,
        PacketReliability? reliability = null, NetworkChannel channel = NetworkChannel.Important)
    {
        if (udpClient == null || !isRunning)
        {
            SrLogger.LogWarning("Cannot broadcast: Server not running!");
            return;
        }

        try
        {
            foreach (var endPoint in endPoints)
                Send(data, endPoint.EndPoint, reliability, channel);
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Broadcast failed: {ex}");
        }
    }

    // Sends raw data without reliability tracking (used for resends or internally). Small datagrams
    // to the same player are sent together a moment later.
    private void SendRaw(ArraySegment<byte> data, IPEndPoint endPoint)
    {
        if (data.Array == null)
            return;

        if (batcher != null && batchingPeers.ContainsKey(endPoint))
        {
            batcher.Send(data.Array, data.Offset, data.Count, endPoint);
        }
        else if (udpClient != null)
        {
            udpClient.Client.SendTo(data.Array, data.Offset, data.Count, SocketFlags.None, endPoint);
            NetStats.DatagramSent(data.Count, 1);
        }
    }

    public void ForgetEndpoint(IPEndPoint endPoint, bool outgoingOnly = false)
    {
        // A player connecting anew from this address may be on another build.
        batchingPeers.TryRemove(endPoint, out _);
        reliabilityManager?.ForgetEndpoint(endPoint, outgoingOnly);
    }

    public void HandleAck(IPEndPoint sender, ushort packetId, byte packetType, ushort chunkIndex)
        => reliabilityManager?.HandleAck(sender, packetId, packetType, chunkIndex);

    /// <summary>When this player last acknowledged anything (<see cref="Environment.TickCount64"/>), 0 if never.</summary>
    public long LastAckTicks(IPEndPoint endPoint) => reliabilityManager?.LastAckTicks(endPoint) ?? 0;

    public bool ShouldProcessOrderedPacket(IPEndPoint sender, ushort sequenceNumber, byte packetType,
        NetworkChannel channel, PacketReliability reliability, Action? processAction = null)
            => reliabilityManager?.ShouldProcessOrderedPacket(sender, sequenceNumber, packetType, channel, reliability, processAction) ?? true;

    public void Stop()
    {
        if (!isRunning)
            return;

        isRunning = false;

        try
        {
            reliabilityManager?.Stop();
            // Whatever is still queued, e.g. the packet telling players the world closed.
            batcher?.Dispose();
            batcher = null;
            udpClient?.Close();

            if (receiveThread is { IsAlive: true })
            {
                SrLogger.LogWarning("Receive thread did not stop gracefully");
            }

            SrLogger.LogMessage("Server stopped");
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Error stopping Server: {ex}");
        }
    }

    public int GetPendingReliablePackets() => reliabilityManager?.GetPendingPacketCount() ?? 0;
}