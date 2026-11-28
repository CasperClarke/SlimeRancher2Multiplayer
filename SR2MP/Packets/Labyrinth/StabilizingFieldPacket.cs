using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Labyrinth;

internal sealed class StabilizingFieldState : INetObject
{
    public string SpawnerId = string.Empty;
    public bool HasSpawned;
    public double NextTriggerTime;
    public double DespawnAtWorldTime;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(SpawnerId);
        writer.WriteBool(HasSpawned);
        writer.WriteDouble(NextTriggerTime);
        writer.WriteDouble(DespawnAtWorldTime);
    }

    public void Deserialise(PacketReader reader)
    {
        SpawnerId = reader.ReadString() ?? string.Empty;
        HasSpawned = reader.ReadBool();
        NextTriggerTime = reader.ReadDouble();
        DespawnAtWorldTime = reader.ReadDouble();
    }
}

/// <summary>
/// State of the randomly appearing fields in a late-game area. One entry when a field
/// changes, every field when a player joins.
/// </summary>
internal sealed class StabilizingFieldPacket : IPacket
{
    public List<StabilizingFieldState> Fields = new();

    public PacketType Type => PacketType.StabilizingField;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
        => writer.WriteList(Fields, PacketWriterDels.NetObject<StabilizingFieldState>.Writer);

    public void Deserialise(PacketReader reader)
        => Fields = reader.ReadList(PacketReaderDels.NetObject<StabilizingFieldState>.Reader) ?? new List<StabilizingFieldState>();
}
