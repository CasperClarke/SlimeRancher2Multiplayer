using System.Net;
using SR2MP.Components.UI;
using SR2MP.Handlers.Internal;
using SR2MP.Packets;
using SR2MP.Packets.Player;
using SR2MP.Packets.Utils;

namespace SR2MP.Handlers.Player;

internal abstract class BasePlayerLeaveHandler : BasePacketHandler<PlayerLeavePacket>
{
    protected static void RemovePlayerData(string playerId)
    {
        PlayerManager.RemovePlayer(playerId);
        SR2MP.Shared.Managers.PlayerCosmeticsManager.Remove(playerId);

        if (PlayerObjects.TryGetValue(playerId, out var playerObj))
        {
            if (playerObj)
            {
                Object.Destroy(playerObj);
                SrLogger.LogDebug($"Destroyed player object for {playerId}");
            }
            PlayerObjects.Remove(playerId);
        }
    }
}

[PacketHandler((byte)PacketType.BroadcastPlayerLeave, HandlerType.Client)]
internal sealed class ClientPlayerLeaveHandler : BasePlayerLeaveHandler
{
    protected override bool Handle(PlayerLeavePacket packet, IPEndPoint? _)
    {
        if (PlayerManager.GetPlayer(packet.PlayerId) == null)
        {
            SrLogger.LogMessage($"Player {packet.PlayerId} doesn't exist (already left?)");
            return false;
        }

        // The chat can be closed; someone leaving is also shown in a banner for a moment.
        var username = PlayerManager.GetPlayer(packet.PlayerId)?.Username;
        if (!string.IsNullOrEmpty(username))
            MultiplayerUI.ShowConnectionAlert("player_" + packet.PlayerId, $"{username} left the world.", false, 8);

        RemovePlayerData(packet.PlayerId);
        return true;
    }
}

[PacketHandler((byte)PacketType.PlayerLeave, HandlerType.Server)]
internal sealed class ServerPlayerLeaveHandler : BasePlayerLeaveHandler
{
    protected override bool Handle(PlayerLeavePacket packet, IPEndPoint? clientEp)
    {
        var playerId = packet.PlayerId;

        if (PlayerManager.GetPlayer(playerId) == null)
        {
            SrLogger.LogMessage($"Player {playerId} doesn't exist (already left?)");
            return false;
        }

        var clientInfo = $"{clientEp!.Address}:{clientEp.Port}";
        SrLogger.LogMessage($"Player leave request received (PlayerId: {playerId})",
            $"Player leave request from {clientInfo} (PlayerId: {playerId})");

        var leaveUsername = PlayerManager.GetPlayer(playerId)?.Username ?? "Unknown";

        if (Main.Server.ClientManager.RemoveClient(clientInfo))
        {
            RemovePlayerData(playerId);

            var leavePacket = new PlayerLeavePacket
            {
                Type = PacketType.BroadcastPlayerLeave,
                PlayerId = playerId
            };

            Main.Server.SendToAll(leavePacket);

            SrLogger.LogMessage($"Player {playerId} left the server",
                $"Player {playerId} left from {clientInfo}");

            var leaveChatPacket = new ChatMessagePacket
            {
                Username = "SYSTEM",
                Message = $"{leaveUsername} left the world!",
                MessageID = $"SYSTEM_LEAVE_{playerId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
                MessageType = MultiplayerUI.SystemMessageDisconnect
            };

            Main.Server.SendToAll(leaveChatPacket);

            // The chat can be closed; someone leaving is also shown in a banner for a moment.
            MultiplayerUI.ShowConnectionAlert("player_" + playerId, $"{leaveUsername} left the world.", false, 8);
            MultiplayerUI.Instance.RegisterSystemMessage($"{leaveUsername} left the world!", $"SYSTEM_LEAVE_HOST_{playerId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}", MultiplayerUI.SystemMessageDisconnect);
        }
        else
        {
            SrLogger.LogWarning($"Player leave request from unknown client (PlayerId: {playerId})",
                $"Player leave request from unknown client: {clientInfo} (PlayerId: {playerId})");
        }

        return false;
    }
}