using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Player;

/// <summary>
/// The crafting recipe a player pinned to their screen. Each player has their own: a client tells
/// the host whenever theirs changes, the host keeps it with its save, and sends it back on join.
/// </summary>
internal sealed class PinnedRecipePacket : IPacket
{
    // Host -> client on join. Always sent, so the client knows when it may start reporting.
    public bool Initial;

    // Initial only: the host has one kept for this player (possibly "nothing pinned").
    public bool HasStored;

    // Empty when nothing is pinned.
    public string RecipeId = string.Empty;

    public PacketType Type => PacketType.PinnedRecipe;
    public PacketReliability Reliability => PacketReliability.ReliableOrdered;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteBool(Initial);
        writer.WriteBool(HasStored);
        writer.WriteString(RecipeId);
    }

    public void Deserialise(PacketReader reader)
    {
        Initial = reader.ReadBool();
        HasStored = reader.ReadBool();
        RecipeId = reader.ReadString() ?? string.Empty;
    }
}
