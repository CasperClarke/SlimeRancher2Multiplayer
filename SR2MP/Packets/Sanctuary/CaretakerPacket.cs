using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Sanctuary;

/// <summary>
/// Where a late-game character currently stands, and until when. The game picks a random spot
/// on each player's game, so whoever picks shares it. Also sent on join.
/// </summary>
internal sealed class CaretakerPacket : IPacket
{
    public string SpawnerId = string.Empty;
    public string PoseId = string.Empty;
    public double ExpireTime;
    public bool IsFirstSpawn;
    public bool IsSecondSpawn;

    public PacketType Type => PacketType.Caretaker;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(SpawnerId);
        writer.WriteString(PoseId);
        writer.WriteDouble(ExpireTime);
        writer.WriteBool(IsFirstSpawn);
        writer.WriteBool(IsSecondSpawn);
    }

    public void Deserialise(PacketReader reader)
    {
        SpawnerId = reader.ReadString() ?? string.Empty;
        PoseId = reader.ReadString() ?? string.Empty;
        ExpireTime = reader.ReadDouble();
        IsFirstSpawn = reader.ReadBool();
        IsSecondSpawn = reader.ReadBool();
    }
}
