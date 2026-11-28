using SR2MP.Packets.Utils;

namespace SR2MP.Packets.World;

/// <summary>
/// One-time world objects (items and gadgets the world places once per save) that have already
/// been placed. The host's save decides; a game places one only if nobody has yet.
/// </summary>
internal sealed class InitialObjectsPacket : IPacket
{
    /// <summary>The host's whole list (on join): anything not in it has not been placed yet.</summary>
    public bool Full;
    public List<string> Placed = new();

    public PacketType Type => PacketType.InitialObjects;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteBool(Full);
        writer.WriteList(Placed, PacketWriterDels.String);
    }

    public void Deserialise(PacketReader reader)
    {
        Full = reader.ReadBool();
        Placed = (reader.ReadList(PacketReaderDels.String) ?? new List<string?>())
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s!)
            .ToList();
    }
}
