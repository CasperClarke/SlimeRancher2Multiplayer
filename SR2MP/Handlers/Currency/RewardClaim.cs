using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Economy;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Managers;

namespace SR2MP.Handlers.Currency;

[PacketHandler((byte)PacketType.RewardClaim)]
internal sealed class RewardClaimHandler : BasePacketHandler<RewardClaimPacket>
{
    protected override bool Handle(RewardClaimPacket packet, IPEndPoint? clientEp)
    {
        try
        {
            if (IsServerSide)
            {
                if (packet.Kind == RewardClaimKind.Claim
                    && clientEp != null
                    && Main.Server.ClientManager.TryGetClient(clientEp, out var client)
                    && client != null)
                    RewardClaimManager.HandleClaim(packet, client.PlayerId);
            }
            else if (packet.Kind == RewardClaimKind.Granted)
            {
                RewardClaimManager.HandleGranted(packet);
            }
            else if (packet.Kind == RewardClaimKind.Counts)
            {
                RewardClaimManager.ApplyInitial(packet);
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not handle a reward claim: {ex.Message}");
        }

        // The host answers everyone itself.
        return false;
    }
}
