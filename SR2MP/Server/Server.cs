using System.Net;
using JetBrains.Annotations;
using SR2MP.Api;
using SR2MP.Components.UI;
using SR2MP.Packets;
using SR2MP.Packets.Api;
using SR2MP.Packets.Player;
using SR2MP.Packets.Utils;
using SR2MP.Server.Managers;
using SR2MP.Server.Models;
using SR2MP.Shared.Managers;
using SR2MP.Shared.Utils;

namespace SR2MP.Server;

/// <summary>
/// Provides the host's interface.
/// </summary>
public sealed class SR2MPServer
{
    private readonly NetworkManager NetworkManager;
    internal readonly ClientManager ClientManager;
    internal readonly ReSyncManager ReSyncManager;

    private readonly ServerPacketManager packetManager;

    private Timer? timeoutTimer;
    private bool subscribedToQuitting;

    // Just here so that the port is viewable.

    /// <summary>
    /// Gets or sets a value that denotes the server's port.
    /// </summary>
    public int Port { get; private set; }

    /// <summary>
    /// Gets or sets a value that denotes the host player's player ID.
    /// </summary>
    public string PlayerId { get; private set; } = string.Empty;

    /// <summary>
    /// An event that is invoked when the server connects.
    /// </summary>
    public event Action? OnServerStarted;

    /// <summary>
    /// Gets the number of clients currently connected.
    /// </summary>
    public int GetClientCount => ClientManager.ClientCount;

    /// <summary>
    /// Gets a value indicating the running status of the server.
    /// </summary>
    public bool IsRunning => NetworkManager.IsRunning;

    internal SR2MPServer()
    {
        NetworkManager = new NetworkManager();
        ClientManager = new ClientManager();
        ReSyncManager = new ReSyncManager();
        packetManager = new ServerPacketManager(NetworkManager, ClientManager);

        NetworkManager.OnDataReceived += OnDataReceived;
        ClientManager.OnClientRemoved += OnClientRemoved;
        NetworkManager.PacketsGivenUp += OnPacketsGivenUp;
    }

    internal void Start(int port, bool enableIPv6)
    {
        if (Main.Client.IsConnected)
        {
            SrLogger.LogWarning("You are already connected to a server, restart your game to host your own server");
            return;
        }

        if (NetworkManager.IsRunning)
        {
            SrLogger.LogMessage("Server is already running!");
            return;
        }

        try
        {
            PlayerId = DevMode ? "PLAYER_TEST_MODE" : PlayerIdGenerator.GeneratePersistentPlayerId();

            packetManager.RegisterHandlers(Main.Core);
            
            if (!subscribedToQuitting)
            {
                subscribedToQuitting = true;
                Application.quitting += new Action(Close);
            }

            NetworkManager.Start(port, enableIPv6);
            Port = port;
            timeoutTimer = new Timer(CheckClientTimeouts, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            SR2MP.Shared.Managers.NetworkGordoSlimeManager.Reset();
            SR2MP.Shared.Managers.NetworkActorManager.KnownOwners.Clear();
            SR2MP.Shared.Managers.NetworkActorManager.ClearDeferredWorldChanges();
            SR2MP.Shared.Managers.ReSyncManager.ClearPendingSyncs();
            SR2MP.Shared.Managers.NetworkDroneManager.CachedOwners.Clear();
            SR2MP.Shared.Managers.NetworkDroneManager.PendingOwners.Clear();
            SR2MP.Shared.Managers.NetworkDroneManager.ClearPrograms();
            SR2MP.Shared.Managers.NetworkTornadoManager.RegisterExisting();
            MainThreadDispatcher.KeepRunningInBackground();
            MultiplayerUI.ClearConnectionAlerts();
            InvokeServerStarted();
            MultiplayerUI.Instance.RegisterSystemMessage(
                "The world is now open to others!",
                $"SYSTEM_HOST_START_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
                MultiplayerUI.SystemMessageConnect
            );
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Failed to start server: {ex}");
        }
    }
    
    private void InvokeServerStarted()
    {
        var subscribers = OnServerStarted;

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
                SrLogger.LogError($"OnServerStarted subscriber {method.DeclaringType?.FullName}.{method.Name} failed: {ex}");
            }
        }
    }

    private void CheckClientTimeouts(object? state)
    {
        if (!NetworkManager.IsRunning)
            return;

        ClientManager.RemoveTimedOutClients();

        try
        {
            CheckStalledClients();
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not check players who stopped answering: {ex.Message}");
        }

        // Sent from this timer, not the main thread, so players still hear from the host while it
        // loads a zone. Not sent once this game has been stuck for a long time: its players then
        // stop hearing from it and leave the world (after 60 s) instead of waiting on a hung host.
        try
        {
            if (ClientManager.GetAllClients().Count > 0 && MainThreadDispatcher.SecondsSinceLastFrame < 45)
            {
                SendToAll(new EmptyPacket
                {
                    Type = PacketType.HeartbeatAck,
                    Reliability = PacketReliability.Unreliable,
                    Channel = NetworkChannel.Default
                });
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not send the heartbeat: {ex.Message}");
        }
    }

    // A player whose game kept sending but stopped acknowledging what the host sent stayed in the
    // world with nothing shown: the host gave up on those packets and their world quietly drifted
    // away from everyone else's. Such a player is now shown in a banner, sent the whole world again
    // once their game answers, and disconnected (with the reason) if it does not answer for long.
    private const int GiveUpSeconds = ReliabilityManager.GiveUpSeconds;
    private const int StalledDropSeconds = 90;

    private static string AlertKey(ClientInfo client) => "player_" + client.PlayerId;

    private static string NameOf(ClientInfo client)
        => PlayerManager.GetPlayer(client.PlayerId)?.Username is { Length: > 0 } name ? name : client.GetClientInfo();

    // On the resend thread.
    private void OnPacketsGivenUp(IPEndPoint endPoint, int count)
    {
        if (!ClientManager.TryGetClient(endPoint, out var client) || client == null)
            return;

        Interlocked.Add(ref client.LostPackets, count);

        // The packets were given up after GiveUpSeconds without an answer.
        var since = Environment.TickCount64 - GiveUpSeconds * 1000L;
        if (Interlocked.CompareExchange(ref client.StalledSinceTicks, since, 0) != 0)
            return;

        var name = NameOf(client);
        SrLogger.LogWarning($"{name} stopped acknowledging packets ({count} given up); their world is missing changes until they answer again",
            $"{name} ({client.PlayerId}, {endPoint}) stopped acknowledging packets ({count} given up)");

        MultiplayerUI.ShowConnectionAlert(AlertKey(client),
            $"{name}'s game has not answered for {{s}} s. Their world is missing changes: it is sent again when they answer, or they are disconnected.",
            true, 0, since);
    }

    // On the timeout timer.
    private void CheckStalledClients()
    {
        var now = Environment.TickCount64;

        foreach (var client in ClientManager.GetAllClients().ToList())
        {
            var since = Interlocked.Read(ref client.StalledSinceTicks);
            if (since == 0)
                continue;

            // An acknowledgement after the give-up: their game is answering again.
            if (NetworkManager.LastAckTicks(client.EndPoint) > since + GiveUpSeconds * 1000L)
            {
                RecoverStalledClient(client);
                continue;
            }

            if (now - since >= StalledDropSeconds * 1000L)
            {
                DropStalledClient(client, (now - since) / 1000);
                continue;
            }

            // Something reliable to acknowledge, so a game that is back answers even when the
            // host has nothing else to send it.
            SendToClient(new EmptyPacket
            {
                Type = PacketType.HeartbeatAck,
                Reliability = PacketReliability.Reliable,
                Channel = NetworkChannel.Default
            }, client.EndPoint);
        }
    }

    private void RecoverStalledClient(ClientInfo client)
    {
        Interlocked.Exchange(ref client.StalledSinceTicks, 0);
        var lost = Interlocked.Exchange(ref client.LostPackets, 0);

        var name = NameOf(client);
        SrLogger.LogMessage($"{name} is answering again after {lost} lost packets; sending them the world again",
            $"{name} ({client.PlayerId}) is answering again after {lost} lost packets; resyncing");

        MultiplayerUI.ShowConnectionAlert(AlertKey(client), $"{name}'s game is answering again; sending them the world.", true, 8);

        MainThreadDispatcher.Instance.Enqueue(() =>
        {
            if (!ClientManager.TryGetClient(client.EndPoint, out _))
                return;

            Interlocked.Exchange(ref client.AutoResyncedTicks, Environment.TickCount64);
            ReSyncManager.MarkResynced(client.EndPoint);
            ReSyncManager.SynchronizeClient(client.PlayerId, client.EndPoint);

            SendToClient(new ChatMessagePacket
            {
                Username = "SYSTEM",
                Message = "Your game stopped answering the host for a while and missed changes, so it was sent the world again.",
                MessageID = $"SYSTEM_STALL_RESYNC_{client.PlayerId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
                MessageType = MultiplayerUI.SystemMessageConnect
            }, client.EndPoint);

            MultiplayerUI.Instance.RegisterSystemMessage(
                $"{name} stopped answering for a while; they were sent the world again.",
                $"SYSTEM_STALL_RESYNC_HOST_{client.PlayerId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
                MultiplayerUI.SystemMessageConnect);
        });
    }

    private void DropStalledClient(ClientInfo client, long seconds)
    {
        client.RemovalReason ??= $"their game did not acknowledge anything for {seconds} seconds";

        SendToClient(new ChatMessagePacket
        {
            Username = "SYSTEM",
            Message = $"Your game did not answer the host for {seconds} seconds, so you were disconnected. Join again to get the world back.",
            MessageID = $"SYSTEM_STALL_DROP_{client.PlayerId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MessageType = MultiplayerUI.SystemMessageClose
        }, client.EndPoint);

        for (var i = 0; i < 3; i++)
            SendToClient(new ClosePacket(), client.EndPoint);

        ClientManager.RemoveClient(client.EndPoint);
    }

    private void OnDataReceived(byte[] data, int receivedBytes, IPEndPoint clientEp)
    {
        SrLogger.LogPacketSize($"Received {receivedBytes} bytes from Client!",
            $"Received {receivedBytes} bytes from {clientEp}.");

        ClientManager.UpdateHeartbeat(clientEp);

        try
        {
            packetManager.HandlePacket(data, receivedBytes, clientEp);
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Error handling packet from {clientEp}: {ex}");
        }
    }

    /// <summary>Packet counts and resends for this endpoint start again, for a player connecting anew.</summary>
    internal void ForgetSequences(IPEndPoint endPoint)
        => NetworkManager.ForgetEndpoint(endPoint);

    private void OnClientRemoved(ClientInfo client)
    {
        try
        {
            NetworkManager.ForgetEndpoint(client.EndPoint);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Could not forget the sequences of {client.PlayerId}: {ex.Message}");
        }

        MainThreadDispatcher.Instance.Enqueue(() => HandleClientRemoved(client));
    }

    private void HandleClientRemoved(ClientInfo client)
    {
        // Before the early return below: a player who left on purpose is already gone, but the tornados
        // their game ran still need the host to take them over or end them.
        try
        {
            SR2MP.Shared.Managers.NetworkTornadoManager.OnClientRemoved(client.EndPoint);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not hand over the tornados of a player who left: {ex.Message}");
        }

        var playerId = client.PlayerId;
        var reason = client.RemovalReason;

        var player = PlayerManager.GetPlayer(playerId);
        if (player == null)
        {
            // A player who left on purpose was already removed by the leave handler. Their slimes,
            // drones and gardens still need a new owner, which used to happen only after a timeout.
            ReassignOwnerlessActors();
            return;
        }

        PlayerManager.RemovePlayer(playerId);

        if (PlayerObjects.TryGetValue(playerId, out var playerObj))
        {
            if (playerObj)
                Object.Destroy(playerObj);
            
            PlayerObjects.Remove(playerId);
        }

        var leavePacket = new PlayerLeavePacket
        {
            Type = PacketType.BroadcastPlayerLeave,
            PlayerId = playerId
        };

        SendToAll(leavePacket);

        var leaveText = reason == null
            ? $"{player.Username} left the world!"
            : $"Lost the connection to {player.Username}: {reason}.";

        SrLogger.LogMessage(reason == null ? $"Player {playerId} left the server" : $"Player {playerId} was disconnected: {reason}");

        // The chat can be closed, so this is also shown in a banner (replacing any "not answering"
        // one), for longer when the connection was lost.
        MultiplayerUI.ShowConnectionAlert(AlertKey(client), leaveText, false, reason != null ? 15 : 8);

        var leaveChatPacket = new ChatMessagePacket
        {
            Username = "SYSTEM",
            Message = leaveText,
            MessageID = $"SYSTEM_LEAVE_{playerId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MessageType = MultiplayerUI.SystemMessageDisconnect
        };
        SendToAll(leaveChatPacket);

        MultiplayerUI.Instance.RegisterSystemMessage(
            leaveText,
            $"SYSTEM_LEAVE_HOST_{playerId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MultiplayerUI.SystemMessageDisconnect
        );
        
        ReassignOwnerlessActors();
    }

    private static void ReassignOwnerlessActors()
    {
        MainThreadDispatcher.Instance.Enqueue(() =>
        {
            try
            {
                ActorManager.AssignOwnershipOfUnowned();
                NetworkDroneManager.AssignOwnershipOfUnowned();
                NetworkGardenManager.AssignOwnershipOfUnowned();
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not reassign actors after a player left: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Disconnects a connected player, matched by username (case-insensitive) or player ID.
    /// </summary>
    /// <returns>The kicked player's username, or null if no connected player matched.</returns>
    internal string? KickPlayer(string usernameOrId)
    {
        if (!NetworkManager.IsRunning || string.IsNullOrWhiteSpace(usernameOrId))
            return null;

        var player = PlayerManager.GetAllPlayers().Find(p =>
            string.Equals(p.Username, usernameOrId, StringComparison.OrdinalIgnoreCase)
            || p.PlayerId == usernameOrId);

        if (player == null || player.PlayerId == PlayerId)
            return null;

        var client = ClientManager.GetAllClients().FirstOrDefault(c => c.PlayerId == player.PlayerId);
        if (client == null)
            return null;

        SendToClient(new ChatMessagePacket
        {
            Username = "SYSTEM",
            Message = "You were kicked by the host.",
            MessageID = $"SYSTEM_KICK_{player.PlayerId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MessageType = MultiplayerUI.SystemMessageClose
        }, client.EndPoint);

        // ClosePacket is unreliable, so send it a few times; the client's CloseHandler disconnects it.
        for (var i = 0; i < 3; i++)
            SendToClient(new ClosePacket(), client.EndPoint);

        // Removing the client runs the normal leave cleanup (HandleClientRemoved) and notifies everyone else.
        ClientManager.RemoveClient(client.EndPoint);

        SrLogger.LogMessage($"Kicked {player.Username}", $"Kicked {player.Username} ({player.PlayerId}) at {client.GetClientInfo()}");
        return player.Username;
    }

    internal void Close()
    {
        if (!NetworkManager.IsRunning)
            return;

        var closeChatMessage = new ChatMessagePacket
        {
            Username = "SYSTEM",
            Message = "Server closed!",
            MessageID = $"SYSTEM_CLOSE_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MessageType = MultiplayerUI.SystemMessageClose
        };
        SendToAll(closeChatMessage);

        MultiplayerUI.Instance.ClearChatMessages();
        MultiplayerUI.ClearConnectionAlerts();
        MultiplayerUI.Instance.RegisterSystemMessage("You closed the server!", $"SYSTEM_CLOSE_SERVER_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", MultiplayerUI.SystemMessageClose);

        try
        {
            timeoutTimer?.Dispose();
            timeoutTimer = null;

            var closePacket = new ClosePacket();

            try
            {
                SendToAll(closePacket);
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Failed to broadcast server close: {ex}");
            }

            foreach (var player in PlayerManager.GetAllPlayers())
            {
                var playerId = player.PlayerId;
                if (!PlayerObjects.TryGetValue(playerId, out var playerObject))
                    continue;

                if (playerObject != null)
                {
                    Object.Destroy(playerObject);
                    SrLogger.LogPacketSize($"Destroyed player object for {playerId}");
                }
                PlayerObjects.Remove(playerId);
            }

            PacketDeduplication.Clear();
            ClientManager.Clear();
            PlayerManager.Clear();
            SR2MP.Shared.Managers.PlayerCosmeticsManager.Clear();

            // Nobody runs the tornados the clients' games ran any more.
            try
            {
                SR2MP.Shared.Managers.NetworkTornadoManager.OnServerStopped();
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not end the relayed tornados: {ex.Message}");
            }
            NetworkManager.Stop();

            // Actors the other players were simulating are frozen here, and nobody will move them now.
            // Packets that arrived but were not handled yet are dropped first: an ownership claim
            // handled after this would freeze its actor again, for good.
            try
            {
                if (MainThreadDispatcher.Instance)
                    MainThreadDispatcher.Instance.DropServerPackets();

                SR2MP.Shared.Managers.ReSyncManager.ClearPendingSyncs();
                ActorManager.ReleaseAllToLocal();
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not take actors back after closing the server: {ex.Message}");
            }

            // Gardens another player was growing are switched off here; switch them back on.
            try
            {
                SR2MP.Shared.Managers.NetworkGardenManager.OnDisconnected();
            }
            catch (Exception ex)
            {
                SrLogger.LogWarning($"Could not reset gardens after closing the server: {ex.Message}");
            }
            NetworkStringPool.Clear();
            ApiHandlers.ClearNetIds();

            SrLogger.LogMessage("Server closed");
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Error during server shutdown: {ex}");
        }
    }

    internal void SendToClient<T>(T packet, IPEndPoint endPoint) where T : IPacket
        => PrepareAndSendToClient(packet, packet.Reliability, packet.Channel, endPoint, SerialiseInternalPacket<T>.Serialiser);

    /// <summary>
    /// Sends a custom packet to a specific client endpoint.
    /// </summary>
    /// <typeparam name="T">The type of the custom packet to send.</typeparam>
    /// <param name="data">The packet data to send.</param>
    /// <param name="endPoint">The endpoint of the client to receive the packet.</param>
    [PublicApi]
    public void SendDataToClient<T>(T data, IPEndPoint endPoint) where T : ICustomPacket
    {
        if (!ApiHandlers.CurrentNetIdMapping2.TryGetValue(data.GetType(), out var modId))
        {
            SrLogger.LogWarning($"Cannot send API packet: No ModId registered for custom packet type {data.GetType().FullName}.");
            return;
        }

        var apiHeader = new ApiPacket(data.Reliability, data.Channel, modId);
        PrepareAndSendToClient((apiHeader, data), apiHeader.Reliability, apiHeader.Channel, endPoint, SerialiseApiPacket<T>.Serialiser);
    }

    /// <summary>
    /// Sends a custom packet to a specific client.
    /// </summary>
    /// <typeparam name="T">The type of the custom packet to send.</typeparam>
    /// <param name="data">The packet data to send.</param>
    /// <param name="client">The client info of the recipient.</param>
    [PublicApi]
    public void SendDataToClient<T>(T data, ClientInfo client) where T : ICustomPacket
        => SendDataToClient(data, client.EndPoint);

    private void PrepareAndSendToClient<T>(T state, PacketReliability reliability, NetworkChannel channel,
        IPEndPoint endPoint, PacketWriterDelegate<T> writeAction)
    {
        using var writer = PacketWriter.Borrow();

        try
        {
            writeAction(writer, state);
            var data = writer.ToSpan();

            NetworkManager.Send(data, endPoint, reliability, channel);

            SrLogger.LogPacketSize($"Sent {data.Length} bytes to client at {endPoint}.");
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Failed to send packet to client {endPoint}: {ex}");
        }
    }

    internal void SendToAll<T>(T packet) where T : IPacket
        => PrepareAndSendToAll(packet, packet.Reliability, packet.Channel, SerialiseInternalPacket<T>.Serialiser);

    /// <summary>
    /// Broadcasts a custom packet to all connected clients.
    /// </summary>
    /// <typeparam name="T">The type of the custom packet to send.</typeparam>
    /// <param name="data">The packet data to send.</param>
    [PublicApi]
    public void SendDataToAll<T>(T data) where T : ICustomPacket
    {
        if (!ApiHandlers.CurrentNetIdMapping2.TryGetValue(data.GetType(), out var modId))
        {
            SrLogger.LogWarning($"Cannot send API packet: No ModId registered for custom packet type {data.GetType().FullName}.");
            return;
        }

        var apiHeader = new ApiPacket(data.Reliability, data.Channel, modId);
        PrepareAndSendToAll((apiHeader, data), apiHeader.Reliability, apiHeader.Channel, SerialiseApiPacket<T>.Serialiser);
    }

    private void PrepareAndSendToAll<T>(T state, PacketReliability reliability, NetworkChannel channel,
        PacketWriterDelegate<T> writeAction)
    {
        using var writer = PacketWriter.Borrow();

        try
        {
            writeAction(writer, state);
            var data = writer.ToSpan();

            NetworkManager.Broadcast(data, ClientManager.GetAllClients(), reliability, channel);

            SrLogger.LogPacketSize($"Broadcasted {data.Length} bytes to all clients.");
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Failed to broadcast packet to all: {ex}");
        }
    }

    /// <summary>
    /// Broadcasts a custom packet to all clients except the specified one.
    /// </summary>
    /// <typeparam name="T">The type of the custom packet to send.</typeparam>
    /// <param name="data">The packet data to send.</param>
    /// <param name="excludedClientInfo">The client info string to exclude from the broadcast.</param>
    [PublicApi]
    public void SendDataToAllExcept<T>(T data, IPEndPoint? excludedClientInfo) where T : ICustomPacket
    {
        if (!ApiHandlers.CurrentNetIdMapping2.TryGetValue(data.GetType(), out var modId))
        {
            SrLogger.LogWarning($"Cannot send API packet: No ModId registered for custom packet type {data.GetType().FullName}.");
            return;
        }

        var apiHeader = new ApiPacket(data.Reliability, data.Channel, modId);
        PrepareAndSendToAllExcept((apiHeader, data), apiHeader.Reliability, apiHeader.Channel, SerialiseApiPacket<T>.Serialiser, excludedClientInfo);
    }

    internal void SendToAllExcept<T>(T packet, IPEndPoint? excludedClientInfo) where T : IPacket
        => PrepareAndSendToAllExcept(packet, packet.Reliability, packet.Channel, SerialiseInternalPacket<T>.Serialiser, excludedClientInfo);

    private void PrepareAndSendToAllExcept<T>(T state, PacketReliability reliability, NetworkChannel channel,
        PacketWriterDelegate<T> writeAction, IPEndPoint? excludedClientInfo)
    {
        using var writer = PacketWriter.Borrow();

        try
        {
            writeAction(writer, state);
            var data = writer.ToSpan();

            var sentCount = 0;

            foreach (var client in ClientManager.GetAllClients())
            {
                if (client.EndPoint.Equals(excludedClientInfo))
                    continue;

                NetworkManager.Send(data, client.EndPoint, reliability, channel);
                sentCount++;
            }

            SrLogger.LogPacketSize($"Broadcasted {data.Length} bytes to {sentCount} client(s).");
        }
        catch (Exception ex)
        {
            SrLogger.LogError($"Failed to broadcast packet: {ex}");
        }
    }

    // internal int GetPendingReliablePackets() => NetworkManager.GetPendingReliablePackets();
}