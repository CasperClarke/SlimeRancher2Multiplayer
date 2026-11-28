using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Sanctuary;

/// <summary>Every owned room theme, sent on join. The rooms themselves travel in InitialSanctuaryRooms.</summary>
internal sealed class InitialSanctuaryPacket : IPacket
{
    public List<string> OwnedThemes = new();

    public PacketType Type => PacketType.InitialSanctuary;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteList(OwnedThemes, (w, value) => w.WriteString(value));
    }

    public void Deserialise(PacketReader reader)
    {
        OwnedThemes = reader.ReadList(r => r.ReadString() ?? string.Empty) ?? new List<string>();
    }
}
