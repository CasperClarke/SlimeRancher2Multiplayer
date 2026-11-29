using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Player;
using SR2MP.Packets.Utils;
using SR2MP.Shared.Managers;

namespace SR2MP.Handlers.Player;

[PacketHandler((byte)PacketType.PinnedRecipe)]
internal sealed class PinnedRecipeHandler : BasePacketHandler<PinnedRecipePacket>
{
    protected override bool Handle(PinnedRecipePacket packet, IPEndPoint? clientEp)
    {
        if (IsServerSide)
        {
            if (clientEp != null && Main.Server.ClientManager.TryGetClient(clientEp, out var client) && client != null)
                PinnedRecipeManager.Store(client.PlayerId, packet.RecipeId);
        }
        else if (packet.Initial)
        {
            PinnedRecipeManager.ApplyInitial(packet);
        }

        // Personal to each player: never passed on.
        return false;
    }
}
