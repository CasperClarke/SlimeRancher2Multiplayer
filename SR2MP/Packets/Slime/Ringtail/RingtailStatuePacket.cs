using Il2CppMonomiPark.SlimeRancher.DataModel;
using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Slime.Ringtail;

internal enum RingtailStatueChange : byte
{
    /// <summary>The slime turned to stone; the statue keeps the slime's data to bring it back later.</summary>
    Formed = 0,
    /// <summary>The statue turned back into the same slime.</summary>
    Revived = 1,
    /// <summary>The statue was broken, so the slime it kept is gone for good.</summary>
    Broken = 2,
}

/// <summary>
/// A Ringtail turning to stone or back, decided by the player who owns it. The statue itself is
/// spawned and destroyed through the usual actor packets; this carries the link between the statue
/// and the slime it keeps, which the game needs to turn the statue back (and saves with the statue).
/// </summary>
internal sealed class RingtailStatuePacket : IPacket
{
    public RingtailStatueChange Change;
    public string OwnerId = string.Empty;

    public ActorId StatueId;
    public ActorId SlimeId;

    // Enough to recreate the kept slime on a game that never had it (a player who joined later).
    public int SlimeType;
    public byte SceneGroup;
    public Vector3 Position;
    public Quaternion Rotation;
    public SlimeAppearance.AppearanceSaveSet FirstAppearance;
    public SlimeAppearance.AppearanceSaveSet SecondAppearance;

    public PacketType Type => PacketType.RingtailStatue;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.ActorCritical;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteByte((byte)Change);
        writer.WriteString(OwnerId);
        writer.WritePackedLong(StatueId.Value);
        writer.WritePackedLong(SlimeId.Value);
        writer.WritePackedInt(SlimeType);
        writer.WriteByte(SceneGroup);
        writer.WriteVector3(Position);
        writer.WriteQuaternion(Rotation);
        writer.WritePackedEnum(FirstAppearance);
        writer.WritePackedEnum(SecondAppearance);
    }

    public void Deserialise(PacketReader reader)
    {
        Change = (RingtailStatueChange)reader.ReadByte();
        OwnerId = reader.ReadString() ?? string.Empty;
        StatueId = new ActorId(reader.ReadPackedLong());
        SlimeId = new ActorId(reader.ReadPackedLong());
        SlimeType = reader.ReadPackedInt();
        SceneGroup = reader.ReadByte();
        Position = reader.ReadVector3();
        Rotation = reader.ReadQuaternion();
        FirstAppearance = reader.ReadPackedEnum<SlimeAppearance.AppearanceSaveSet>();
        SecondAppearance = reader.ReadPackedEnum<SlimeAppearance.AppearanceSaveSet>();
    }
}
