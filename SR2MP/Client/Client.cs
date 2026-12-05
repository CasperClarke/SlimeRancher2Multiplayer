using System.Buffers;
using System.Net;
using System.Net.Sockets;
using JetBrains.Annotations;
using SR2MP.Api;
using SR2MP.Client.Managers;
using SR2MP.Client.Models;
using SR2MP.Components.UI;
using SR2MP.Packets;
using SR2MP.Packets.Api;
using SR2MP.Packets.Internal;
using SR2MP.Packets.Player;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Managers;
using SR2MP.Shared.Utils;

namespace SR2MP.Client;

/// <summary>
/// Provides the main client interface.
/// </summary>
public sealed class SR2MPClient
{
    private UdpClient? udpClient;
    private IPEndPoint? serverEndPoint;
    private Thread? receiveThread;
    private ReliabilityManager? reliabilityManager;
    private DatagramBatcher? batcher;

    private volatile bool isConnected;
    private volatile bool isConnecting;
    private volatile bool connectionAcknowledged;
    private Timer? connectionTimeoutTimer;
    private const int ConnectionTimeoutSeconds = 10;

    // The host sends a heartbeat every few seconds from a background timer, so even a host busy
    // loading a zone is heard from. Nothing at all for this long means the host's game closed,
    // hung or lost its connection: this game then leaves the world instead of waiting forever.
    private Timer? hostSilenceTimer;
    private long lastHeardFromHost;
    private const int HostSilenceSeconds = 60;

    // The host's packets kept coming, but it stopped acknowledging this game's: everything done here
    // was lost on the way and the worlds drifted apart with nothing shown. Set (TickCount64, when
    // it started) once packets to the host are given up on; cleared when it answers again.
    private long hostStalledSince;
    private const int GiveUpSeconds = ReliabilityManager.GiveUpSeconds;
    private const int HostStalledLeaveSeconds = 90;
    private const int HostSilenceAlertSeconds = 10;
    private const string HostSilentAlert = "host_silent";
    private const string HostStalledAlert = "host_stalled";
    internal const string HostClosedAlert = "host_closed";
    internal const int LanConnectionTimeoutSeconds = 4;

    /// <summary>
    /// Where to connect next if the current attempt times out (the public address from a join code,
    /// after trying the host's LAN address first).
    /// </summary>
    internal IPEndPoint? FallbackEndPoint;

    /// <summary>
    /// True once the host's LAN address from a join code gave up and the public address was tried.
    /// Only used to explain a failed join.
    /// </summary>
    internal volatile bool LanAttemptFailed;

    // Anything at all came back from the address of the current attempt.
    private volatile bool heardFromHostThisAttempt;

    // Goes up every time a connection is started or torn down. A receive thread, timer or queued
    // action that belongs to an older connection compares it and does nothing.
    private int connectionGeneration;

    // Set when an error message already says why this connection ended, so leaving does not add
    // "You disconnected from the world!" after it. Cleared for every new connection.
    private bool shownConnectionError;

    // Windows reports a "port unreachable" reply to anything this game sent as a connection reset
    // (10054) on the next receive. Once in the world, one of those is not a lost connection.
    private long lastConnectionResetLog;
    private bool subscribedToQuitting;

    private readonly ClientPacketManager packetManager;

    /// <summary>
    /// Gets a value indicating the connection status of the client.
    /// </summary>
    public bool IsConnected => isConnected;
    
    /// <summary>
    /// Gets a value indicating the connection status of the client.
    /// </summary>
    public bool IsConnecting => isConnecting;

    /// <summary>
    /// Gets a value indicating whether the client is currently fully in a world
    /// </summary>
    internal bool IsJoined => isConnected && connectionAcknowledged;

    /// <summary>
    /// Gets a value indicating the client's identifier.
    /// </summary>
    public string PlayerId { get; private set; } = string.Empty;

    /// <summary>
    /// Occurs when the client successfully connects to the server.
    /// </summary>
    /// <remarks>The parameter typically provides the connection details or the assigned client ID.</remarks>
    public event Action<string>? OnConnected;

    /// <summary>
    /// Occurs when the client is disconnected from the server.
    /// </summary>
    public event Action? OnDisconnected;

    /// <summary>
    /// Occurs when a new remote player joins the multiplayer session.
    /// </summary>
    /// <remarks>The parameter provides the unique identifier of the player who joined.</remarks>
    public event Action<string>? OnPlayerJoined;

    /// <summary>
    /// Occurs when a remote player leaves the multiplayer session.
    /// </summary>
    /// <remarks>The parameter provides the unique identifier of the player who left.</remarks>
    public event Action<string>? OnPlayerLeft;

    /// <summary>
    /// Occurs when a remote player's state (such as position, rotation, or animation) is updated.
    /// </summary>
    /// <remarks>The first parameter is the player's unique ID, and the second is their updated <see cref="RemotePlayer"/> data.</remarks>
    public event Action<string, RemotePlayer>? OnPlayerUpdate;

    internal SR2MPClient()
    {
        packetManager = new ClientPacketManager(this);

        PlayerManager.OnPlayerAdded += playerId => OnPlayerJoined?.Invoke(playerId);
        PlayerManager.OnPlayerRemoved += playerId => OnPlayerLeft?.Invoke(playerId);
        PlayerManager.OnPlayerUpdated += (playerId, player) => OnPlayerUpdate?.Invoke(playerId, player);
    }

    internal void Connect(string serverIp, int port, int timeoutSeconds = ConnectionTimeoutSeconds)
    {
        if (Main.Server.IsRunning)
        {
            SrLogger.LogWarning("You can not join a world while hosting a server.");
            return;
        }

        if (isConnected)
        {
            SrLogger.LogWarning("You are already connected to a Server!");
            return;
        }
        
        if (isConnecting)
        {
            SrLogger.LogWarning("You are already trying to connect to a Server!");
            return;
        }

        isConnecting = true;

        try
        {
            var generation = Interlocked.Increment(ref connectionGeneration);
            var parsedIp = IPAddress.Parse(serverIp);
            heardFromHostThisAttempt = false;
            shownConnectionError = false;
            lastConnectionResetLog = 0;

            if (parsedIp.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (!Socket.OSSupportsIPv6)
                {
                    SrLogger.LogError("IPv6 is not supported on this machine! Please enable IPv6 or use an IPv4 address.");
                    throw new NotSupportedException("IPv6 is not available on this system");
                }

                udpClient = new UdpClient(AddressFamily.InterNetworkV6);
                SrLogger.LogMessage("Using IPv6 connection");
            }
            else
            {
                udpClient = new UdpClient(AddressFamily.InterNetwork);
                SrLogger.LogMessage("Using IPv4 connection");
            }

            PacketDeduplication.Clear();
            NetworkActorManager.InitialActorsLoaded = false;
            NetworkActorManager.KnownOwners.Clear();
            NetworkActorManager.ClearDeferredWorldChanges();
            // The world behind the actor ids is about to be replaced by the host's.
            NetworkActorManager.PendingRadiancy.Clear();
            NetworkDroneManager.CachedOwners.Clear();
            NetworkDroneManager.PendingOwners.Clear();
            NetworkDroneManager.ClearPrograms();
            NetworkGordoSlimeManager.Reset();
            NetworkTornadoManager.ResetClientState();

            serverEndPoint = new IPEndPoint(parsedIp, port);
            udpClient.Connect(serverEndPoint);

            udpClient.Client.ReceiveBufferSize = 512 * 1024;
            udpClient.Client.SendBufferSize = 512 * 1024;

            PlayerId = PlayerIdGenerator.GeneratePersistentPlayerId();

            var sendSocket = udpClient.Client;
            Interlocked.Exchange(ref batcher, new DatagramBatcher(
                (data, offset, count, endPoint) => sendSocket.SendTo(data, offset, count, SocketFlags.None, endPoint),
                "SR2MP client send batcher"))?.Dispose();

            reliabilityManager = new ReliabilityManager(SendRaw);
            reliabilityManager.PacketsGivenUp += (_, count) => OnHostGaveUp(generation, count);
            reliabilityManager.Start();
            Interlocked.Exchange(ref hostStalledSince, 0);
            MultiplayerUI.ClearConnectionAlerts();

            packetManager.RegisterHandlers(Main.Core);

            PlayerInventoryManager.ResetClient();
            ResearchDroneManager.ResetClient();
            NetworkRadiantManager.ResetClient();
            PinnedRecipeManager.ResetClient();
            RewardClaimManager.Reset();

            isConnected = true;
            MainThreadDispatcher.KeepRunningInBackground();
            connectionAcknowledged = false;

            // After every step that can fail, before any of the host's packets can be handled.
            NetworkGardenManager.ResetForNewConnection();

            var socket = udpClient;
            receiveThread = new Thread(new Action(() => ReceiveLoop(socket, generation)))
            {
                IsBackground = true
            };
            receiveThread.Start();

            connectionTimeoutTimer = new Timer(CheckConnectionTimeout, generation,
                TimeSpan.FromSeconds(timeoutSeconds), Timeout.InfiniteTimeSpan);

            Interlocked.Exchange(ref lastHeardFromHost, Environment.TickCount64);
            Interlocked.Exchange(ref hostSilenceTimer,
                new Timer(CheckHostSilence, generation, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)))?.Dispose();

            if (!subscribedToQuitting)
            {
                subscribedToQuitting = true;
                Application.quitting += new Action(Disconnect);
            }

            var connectPacket = new ConnectPacket
            {
                PlayerId = PlayerId,
                Username = Main.Username
            };

            SendPacket(connectPacket);

            SrLogger.LogMessage("Connecting to the Server...",
                $"Connecting to {serverIp}:{port} as {PlayerId}...");
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Error connecting to the Server: {ex}");
            FallbackEndPoint = null;
            TearDownConnection();

            // The gardens were maybe set up for the session already: back to the offline game.
            try
            {
                NetworkGardenManager.OnDisconnected();
            }
            catch (Exception resetEx)
            {
                SrLogger.LogDebug($"Could not reset the gardens: {resetEx.Message}");
            }

            throw;
        }
    }

    private bool IsCurrentConnection(int generation) => generation == Volatile.Read(ref connectionGeneration);

    private void CheckConnectionTimeout(object? state)
    {
        // The attempt this timer belongs to. A newer attempt (the fallback address) must never be
        // torn down by the timer of the one before it.
        var generation = state is int created ? created : Volatile.Read(ref connectionGeneration);

        if (!IsCurrentConnection(generation))
            return;

        if (connectionAcknowledged || !isConnected)
            return;

        // The host answered on its LAN address but has not let us in yet (a busy host can take a
        // few seconds). It is reachable here, so stay and give it the normal time instead of
        // switching to the public address, which many routers can't reach from inside.
        if (heardFromHostThisAttempt && Interlocked.Exchange(ref FallbackEndPoint, null) != null)
        {
            SrLogger.LogMessage("The host answered on the local network, waiting for it to let you in...");
            try
            {
                connectionTimeoutTimer?.Change(TimeSpan.FromSeconds(ConnectionTimeoutSeconds), Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // The attempt ended in the meantime.
            }

            return;
        }

        if (TryStartFallback(generation, "did not answer"))
            return;

        if (!IsCurrentConnection(generation))
            return;

        SrLogger.LogError("Connection timeout: Server did not respond in time");

        var message = LanAttemptFailed
            ? "Could not reach the host on your network or over the internet. If you are on the host's network, " +
              "use Manual join with the \"same network\" address shown on the host's screen."
            : "The host did not answer. Check the join code (or IP and port), and that the host's server is running.";

        isConnecting = false;
        DisconnectOnMainThread(generation, message);
    }

    private void CheckHostSilence(object? state)
    {
        var generation = state is int created ? created : Volatile.Read(ref connectionGeneration);

        if (!IsCurrentConnection(generation) || !isConnected || !connectionAcknowledged)
            return;

        var lastHeard = Interlocked.Read(ref lastHeardFromHost);
        var silentFor = (Environment.TickCount64 - lastHeard) / 1000;

        try
        {
            CheckHostStalled(generation);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not check whether the host still answers: {ex.Message}");
        }

        // Shown before leaving, so a host that hangs for a while is not a silent freeze of the world.
        if (silentFor >= HostSilenceAlertSeconds)
        {
            MultiplayerUI.ShowConnectionAlert(HostSilentAlert,
                $"Nothing heard from the host for {{s}} s. Leaving the world at {HostSilenceSeconds} s.", true, 0, lastHeard);
        }
        else
        {
            MultiplayerUI.ClearConnectionAlert(HostSilentAlert);
        }

        if (silentFor < HostSilenceSeconds)
            return;

        // Once per connection.
        Interlocked.Exchange(ref hostSilenceTimer, null)?.Dispose();

        SrLogger.LogWarning($"Nothing heard from the host for {silentFor} s: their game closed, hung or lost its connection. Leaving the world.");
        DisconnectOnMainThread(generation,
            $"Lost the connection to the host (no answer for {HostSilenceSeconds} seconds). You left the world.");
    }

    // On the resend thread.
    private void OnHostGaveUp(int generation, int count)
    {
        if (!IsCurrentConnection(generation) || !isConnected || !connectionAcknowledged)
            return;

        // The packets were given up after GiveUpSeconds without an answer.
        var since = Environment.TickCount64 - GiveUpSeconds * 1000L;
        if (Interlocked.CompareExchange(ref hostStalledSince, since, 0) != 0)
            return;

        SrLogger.LogWarning($"The host stopped acknowledging this game's packets ({count} given up); what you do is not reaching the world until it answers again");
        MultiplayerUI.ShowConnectionAlert(HostStalledAlert,
            $"The host has not taken your changes for {{s}} s. You get the world again when it answers, or leave at {HostStalledLeaveSeconds} s.",
            true, 0, since);
    }

    // On the host silence timer.
    private void CheckHostStalled(int generation)
    {
        var since = Interlocked.Read(ref hostStalledSince);
        if (since == 0)
            return;

        var manager = reliabilityManager;
        var host = serverEndPoint;
        if (manager == null || host == null)
            return;

        // An acknowledgement after the give-up: the host is answering again. What this game did in
        // the meantime is lost, so it takes the host's world again.
        if (manager.LastAckTicks(host) > since + GiveUpSeconds * 1000L)
        {
            Interlocked.Exchange(ref hostStalledSince, 0);
            SrLogger.LogMessage("The host is answering again; asking it for the world");
            MultiplayerUI.ShowConnectionAlert(HostStalledAlert, "The host is answering again; getting the world from it.", true, 8);
            SendPacket(new ResyncRequestPacket());
            return;
        }

        var stalledFor = (Environment.TickCount64 - since) / 1000;
        if (stalledFor >= HostStalledLeaveSeconds)
        {
            Interlocked.Exchange(ref hostSilenceTimer, null)?.Dispose();
            SrLogger.LogWarning($"The host did not acknowledge anything for {stalledFor} s. Leaving the world.");
            DisconnectOnMainThread(generation,
                $"Lost the connection to the host: it did not take anything from your game for {stalledFor} seconds. You left the world; join again to get it back.");
            return;
        }

        // Something reliable for the host to acknowledge, even when this game has nothing to send.
        SendPacket(new EmptyPacket
        {
            Type = PacketType.Heartbeat,
            Reliability = PacketReliability.Reliable,
            Channel = NetworkChannel.Default
        });
    }

    // Leaving a world touches game objects (other players' avatars, actors), which is only allowed
    // on the main thread. Timers and the receive thread come through here.
    private void DisconnectOnMainThread(int generation, string? message)
    {
        MainThreadDispatcher.Instance.Enqueue(() =>
        {
            if (!IsCurrentConnection(generation) || !isConnected)
                return;

            Disconnect();

            // After leaving: leaving clears the chat.
            if (message != null)
            {
                // The chat can be closed.
                MultiplayerUI.ShowConnectionAlert(HostClosedAlert, message, false, 20);

                MultiplayerUI.Instance.RegisterSystemMessage(message,
                    $"SYSTEM_HOST_LOST_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", MultiplayerUI.SystemMessageDisconnect);
            }
        });
    }

    /// <summary>
    /// The host's LAN address from a join code did not work out (no answer, or something else on this
    /// network refused the connection). Quietly drops that attempt and connects to the host's public
    /// address instead. Returns false if there is no other address to try.
    /// </summary>
    private bool TryStartFallback(int generation, string reason)
    {
        var fallback = Interlocked.Exchange(ref FallbackEndPoint, null);
        if (fallback == null)
            return false;

        connectionTimeoutTimer?.Dispose();
        LanAttemptFailed = true;

        SrLogger.LogWarning("Host did not answer on the local network, trying their public address...",
            $"LAN address {reason}, falling back to {fallback}");

        MainThreadDispatcher.Instance.Enqueue(() =>
        {
            // Something else happened in the meantime: the host answered after all, or the player gave up.
            if (!IsCurrentConnection(generation) || connectionAcknowledged || !isConnected)
                return;

            TearDownConnection();

            // Anything still queued came from the attempt we just dropped.
            MainThreadDispatcher.Instance.DropClientPackets();

            try
            {
                Connect(fallback.Address.ToString(), fallback.Port);
            }
            catch (Exception ex)
            {
                SrLogger.LogError($"Could not connect to the host's public address: {ex.Message}");
                MultiplayerUI.Instance.RegisterSystemMessage("Could not join the world, check the MelonLoader console for details",
                    $"SYSTEM_JOIN_FALLBACK_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", MultiplayerUI.SystemMessageClose);
            }
        });

        return true;
    }

    // Stops the current connection without telling anyone: no chat messages, no leave packet,
    // no disconnect event. Used when an attempt is replaced by another one.
    private void TearDownConnection()
    {
        Interlocked.Increment(ref connectionGeneration);

        isConnected = false;
        isConnecting = false;
        connectionAcknowledged = false;

        connectionTimeoutTimer?.Dispose();
        connectionTimeoutTimer = null;
        Interlocked.Exchange(ref hostSilenceTimer, null)?.Dispose();

        try
        {
            reliabilityManager?.Stop();
            StopBatcher();
            udpClient?.Close();
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Error closing the connection: {ex.Message}");
        }

        udpClient = null;
        receiveThread = null;
    }

    internal void UpdateConnectionStatus(bool state) => isConnected = state;

    private void ReceiveLoop(UdpClient socket, int generation)
    {
        SrLogger.LogMessage("Client ReceiveLoop started!");

        EndPoint remoteEp = socket.Client.AddressFamily switch
        {
            AddressFamily.InterNetwork => new IPEndPoint(IPAddress.Any, 0),
            AddressFamily.InterNetworkV6 => new IPEndPoint(IPAddress.IPv6Any, 0),
            _ => throw new NotSupportedException("Unsupported address family")
        };

        var receiveBuffer = ArrayPool<byte>.Shared.Rent(2048);
        var unpackBuffer = ArrayPool<byte>.Shared.Rent(2048);

        try
        {
            while (isConnected && IsCurrentConnection(generation))
            {
                try
                {
                    var receivedBytes = socket.Client.ReceiveFrom(receiveBuffer, ref remoteEp);

                    if (receivedBytes == 0)
                        continue;

                    // This connection was replaced while we were waiting.
                    if (!IsCurrentConnection(generation))
                        break;

                    heardFromHostThisAttempt = true;

                    DatagramBatcher.Unpack(receiveBuffer, receivedBytes, unpackBuffer, (this, (IPEndPoint)remoteEp),
                        static (state, data, length) => state.Item1.HandleFromHost(data, length, state.Item2));
                    SrLogger.LogPacketSize($"Received {receivedBytes} bytes",
                        $"Received {receivedBytes} bytes from {remoteEp}");
                }
                catch (SocketException ex)
                {
                    // The connection was closed on purpose (disconnect, or replaced by another attempt).
                    if (!IsCurrentConnection(generation))
                        break;

                    // Something on this network refused the host's LAN address: use the public one.
                    if (!connectionAcknowledged && TryStartFallback(generation, "refused the connection"))
                        break;

                    // In the world, a connection reset is one stray "port unreachable" reply (a router
                    // hiccup, or the host's game closing). It used to drop the player on the spot with
                    // nothing shown, and their game carried on alone. Staying is safe: if the host
                    // really is gone, the silence check leaves after 60 s and says why.
                    if (ex.ErrorCode == 10054 && connectionAcknowledged)
                    {
                        var now = Environment.TickCount64;
                        if (now - lastConnectionResetLog > 60_000)
                        {
                            lastConnectionResetLog = now;
                            SrLogger.LogWarning("The network reported the host as unreachable (10054); staying connected while the host still answers.");
                        }

                        continue;
                    }

                    // This prevents WSAEINTR from logging, this is correct
                    if (ex.ErrorCode is not 10004 and not 10054)
                    {
                        SrLogger.LogError($"ReceiveLoop error: Socket Exception:{ex.ErrorCode}\n{ex}");
                    }

                    string reason;
                    if (ex.ErrorCode == 10054)
                    {
                        SrLogger.LogError("The server is not running!\n" +
                                          "If the server is running, there is something wrong with PlayIt or your tunnel service.\n" +
                                          "If this is not the case, check your firewall settings");
                        reason = "Could not join the world: the host's game did not take the connection. Check that it is hosting, and its firewall or tunnel.";
                    }
                    else
                    {
                        reason = connectionAcknowledged
                            ? $"Lost the connection to the host (network error {ex.ErrorCode}). You left the world; join again to get it back."
                            : $"Could not join the world (network error {ex.ErrorCode}). Check the MelonLoader console for details.";
                    }

                    shownConnectionError = true;
                    DisconnectOnMainThread(generation, reason);
                    break;
                }
                catch (ObjectDisposedException)
                {
                    // The socket was closed under us.
                    break;
                }
                catch (Exception ex)
                {
                    SrLogger.LogError($"ReceiveLoop error: {ex}");
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(receiveBuffer);
            ArrayPool<byte>.Shared.Return(unpackBuffer);
        }

        SrLogger.LogMessage("Client ReceiveLoop ended!");
    }

    // One datagram from the host (a batch is unpacked first).
    private void HandleFromHost(byte[] data, int length, IPEndPoint remoteEp)
    {
        // Acknowledgements come from the host's network thread even when its game has
        // hung, so they don't count as hearing from the host.
        if (data[0] != (byte)PacketType.ReservedAcknowledge)
            Interlocked.Exchange(ref lastHeardFromHost, Environment.TickCount64);

        packetManager.HandlePacket(data, length, remoteEp);
    }

    internal void SendPacket<T>(T packet) where T : IPacket
        => PrepareAndSend(packet, packet.Reliability, (byte)packet.Type, packet.Channel, SerialiseInternalPacket<T>.Serialiser);

    /// <summary>
    /// Sends a packet over the network.
    /// </summary>
    /// <typeparam name="T">The type of the packet to send.</typeparam>
    /// <param name="data">The packet data to send.</param>
    [PublicApi]
    public void SendData<T>(T data) where T : ICustomPacket
    {
        if (!ApiHandlers.CurrentNetIdMapping2.TryGetValue(data.GetType(), out var modId))
        {
            SrLogger.LogWarning($"Cannot send API packet: No ModId registered for custom packet type {data.GetType().FullName}.");
            return;
        }

        var apiHeader = new ApiPacket(data.Reliability, data.Channel, modId);
        PrepareAndSend((apiHeader, data), apiHeader.Reliability, (byte)apiHeader.Type, apiHeader.Channel, SerialiseApiPacket<T>.Serialiser);
    }

    private void PrepareAndSend<T>(T state, PacketReliability reliability, byte packetType,
        NetworkChannel channel, PacketWriterDelegate<T> writeAction)
    {
        if (udpClient == null || serverEndPoint == null || !isConnected)
        {
            SrLogger.LogWarning("Cannot send packet: Not connected to a Server!");
            return;
        }

        using var writer = PacketWriter.Borrow();

        try
        {
            writeAction(writer, state);
            var data = writer.ToSpan();
            SrLogger.LogPacketSize($"Sending {data.Length} bytes to Server...");
            NetStats.PacketSent(packetType, data.Length);

            ushort sequenceNumber = 0;

            if (reliability.HasFlag(PacketReliability.Ordered))
                sequenceNumber = reliabilityManager?.GetNextSequenceNumber(channel, packetType, serverEndPoint, reliability) ?? 0;

            var splitResult = PacketChunkManager.SplitPacket(data, reliability, channel, sequenceNumber, serverEndPoint, out var packetId);

            // Reliable packets are tracked until acknowledged. The reliability manager sends large ones
            // itself (paced), and anything queued behind a large one, so they arrive in order.
            var sendNow = true;

            if (reliability.HasFlag(PacketReliability.Reliable) && reliabilityManager != null)
                sendNow = reliabilityManager.TrackPacket(splitResult, serverEndPoint, packetId, data[0], reliability);

            if (sendNow)
            {
                for (var i = 0; i < splitResult.Count; i++)
                    SendRaw(splitResult.Chunks[i], serverEndPoint);
            }

            if (!reliability.HasFlag(PacketReliability.Reliable))
                splitResult.Dispose();

            SrLogger.LogPacketSize($"Sent {data.Length} bytes to Server in {splitResult.Count} chunk(s) (ID={packetId}).");
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Failed to send packet: {ex}");
        }
    }

    // Sends raw data without reliability tracking (used for resends). Small datagrams are sent
    // together a moment later.
    private void SendRaw(ArraySegment<byte> data, IPEndPoint endPoint)
    {
        if (data.Array == null)
            return;

        var currentBatcher = batcher;
        if (currentBatcher != null)
        {
            currentBatcher.Send(data.Array, data.Offset, data.Count, endPoint);
        }
        else if (udpClient != null)
        {
            udpClient.Client.SendTo(data.Array, data.Offset, data.Count, SocketFlags.None, endPoint);
            NetStats.DatagramSent(data.Count, 1);
        }
    }

    // Sends what is still queued (e.g. the packet saying this player left) before the socket closes.
    private void StopBatcher()
    {
        Interlocked.Exchange(ref batcher, null)?.Dispose();
    }

    // Handle acknowledgement from server, used in client packet manager
    internal void HandleAck(IPEndPoint sender, ushort packetId, byte packetType, ushort chunkIndex)
        => reliabilityManager?.HandleAck(sender, packetId, packetType, chunkIndex);

    internal bool ShouldProcessOrderedPacket(IPEndPoint sender, ushort sequenceNumber, byte packetType, NetworkChannel channel, PacketReliability reliability,
        Action? processAction = null)
            => reliabilityManager?.ShouldProcessOrderedPacket(sender, sequenceNumber, packetType, channel, reliability, processAction) ?? true;

    internal void Disconnect()
    {
        if (!isConnected)
            return;

        try
        {
            MultiplayerUI.Instance.ClearChatMessages();

            if (!shownConnectionError)
            {
                MultiplayerUI.Instance.RegisterSystemMessage(
                    "You disconnected from the world!",
                    $"SYSTEM_DISCONNECT_LOCAL_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
                    MultiplayerUI.SystemMessageDisconnect);
            }
            try
            {
                var leavePacket = new PlayerLeavePacket
                {
                    Type = PacketType.PlayerLeave,
                    PlayerId = PlayerId
                };

                SendPacket(leavePacket);
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not send leave packet: {ex.Message}");
            }

            PacketDeduplication.Clear();
            NetworkActorManager.InitialActorsLoaded = false;
            FallbackEndPoint = null;

            // From here on the receive thread of this connection stops quietly instead of
            // reporting the closed socket as a failed join.
            Interlocked.Increment(ref connectionGeneration);

            isConnected = false;
            isConnecting = false;
            connectionAcknowledged = false;

            // Nobody else moves the actors in this world copy anymore. On the main thread: this can
            // be reached from a timer, and game objects may only be touched from the main thread.
            MainThreadDispatcher.Instance.Enqueue(() =>
            {
                try
                {
                    if (!isConnected && !isConnecting)
                    {
                        // Packets of the old session that were not handled yet would be applied
                        // after this and freeze their actors again.
                        if (MainThreadDispatcher.Instance)
                            MainThreadDispatcher.Instance.DropClientPackets();

                        ActorManager.ReleaseAllToLocal();

                        // The host's tornado copies would linger in the offline world.
                        NetworkTornadoManager.ResetClientState();
                    }
                }
                catch (Exception ex)
                {
                    SrLogger.LogWarning($"Could not take actors back after disconnecting: {ex.Message}");
                }
            });

            connectionTimeoutTimer?.Dispose();
            connectionTimeoutTimer = null;
            Interlocked.Exchange(ref hostSilenceTimer, null)?.Dispose();
            Interlocked.Exchange(ref hostStalledSince, 0);
            MultiplayerUI.ClearConnectionAlert(HostSilentAlert);
            MultiplayerUI.ClearConnectionAlert(HostStalledAlert);

            reliabilityManager?.Stop();
            StopBatcher();

            udpClient?.Close();
            udpClient = null;

            if (receiveThread is { IsAlive: true })
                SrLogger.LogWarning("Receive thread did not stop gracefully");

            receiveThread = null;

            foreach (var player in GetAllRemotePlayers())
            {
                var playerId = player.PlayerId;

                if (!PlayerObjects.TryGetValue(playerId, out var playerObject))
                    continue;

                if (playerObject)
                {
                    Object.Destroy(playerObject);
                    SrLogger.LogPacketSize($"Destroyed player object for {playerId}");
                }

                PlayerObjects.Remove(playerId);
            }

            PlayerManager.Clear();
            SR2MP.Shared.Managers.PlayerCosmeticsManager.Clear();
            NetworkStringPool.Clear();
            ApiHandlers.ClearNetIds();

            SrLogger.LogMessage("Disconnected from server");
            InvokeDisconnected();
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Error during disconnect: {ex}");
        }
    }

    internal void NotifyConnected()
    {
        FallbackEndPoint = null;
        isConnecting = false;
        isConnected = true;
        connectionAcknowledged = true;

        connectionTimeoutTimer?.Dispose();
        connectionTimeoutTimer = null;

        InvokeConnected();
    }
    
    private void InvokeConnected()
    {
        var subscribers = OnConnected;

        if (subscribers == null)
            return;

        foreach (var subscriber in subscribers.GetInvocationList())
        {
            try
            {
                ((Action<string>)subscriber).Invoke(PlayerId);
            }
            catch (Exception ex)
            {
                var method = subscriber.Method;
                SrLogger.LogError($"OnConnected subscriber {method.DeclaringType?.FullName}.{method.Name} failed: {ex}");
            }
        }
    }
    
    private void InvokeDisconnected()
    {
        var subscribers = OnDisconnected;

        if (subscribers == null)
            return;

        foreach (var subscriber in subscribers.GetInvocationList())
        {
            try
            {
                ((Action)subscriber).Invoke();
            }
            catch (Exception ex)
            {
                var method = subscriber.Method;
                SrLogger.LogError($"OnDisconnected subscriber {method.DeclaringType?.FullName}.{method.Name} failed: {ex}");
            }
        }
    }

    /// <summary>
    /// Retrieves a specific remote player by their unique identifier.
    /// </summary>
    /// <param name="playerId">The unique identifier of the player to retrieve.</param>
    /// <returns>The <see cref="RemotePlayer"/> instance if found; otherwise, <c>null</c>.</returns>
    public static RemotePlayer? GetRemotePlayer(string playerId) => PlayerManager.GetPlayer(playerId);

    /// <summary>
    /// Retrieves a list of all currently connected remote players.
    /// </summary>
    /// <returns>A <see cref="List{RemotePlayer}"/> containing all active remote players in the session.</returns>
    private static List<RemotePlayer> GetAllRemotePlayers() => PlayerManager.GetAllPlayers();
}