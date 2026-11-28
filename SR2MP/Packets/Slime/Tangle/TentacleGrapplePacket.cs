using Il2CppMonomiPark.SlimeRancher.DataModel;
using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Slime.Tangle;

internal sealed class TentacleGrapplePacket : IPacket
{
    internal enum GrappleTarget : byte
    {
        None,
        Actor,
        Player
    }

    public ActorId ActorId;
    public bool Active;
    public GrappleTarget TargetKind;
    public long TargetActorId;
    public string TargetPlayerId = string.Empty;

    public PacketType Type => PacketType.TentacleGrapple;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.ActorCritical;

    public void Serialise(PacketWriter writer)
    {
        writer.WritePackedLong(ActorId.Value);
        writer.WritePackedBool(Active);

        if (!Active)
            return;

        writer.WriteEnum(TargetKind);

        if (TargetKind == GrappleTarget.Actor)
            writer.WritePackedLong(TargetActorId);
        else if (TargetKind == GrappleTarget.Player)
            writer.WriteString(TargetPlayerId);
    }

    public void Deserialise(PacketReader reader)
    {
        ActorId = new ActorId(reader.ReadPackedLong());
        Active = reader.ReadPackedBool();
        TargetKind = GrappleTarget.None;
        TargetActorId = 0;
        TargetPlayerId = string.Empty;

        if (!Active)
            return;

        TargetKind = reader.ReadEnum<GrappleTarget>();

        if (TargetKind == GrappleTarget.Actor)
            TargetActorId = reader.ReadPackedLong();
        else if (TargetKind == GrappleTarget.Player)
            TargetPlayerId = reader.ReadString() ?? string.Empty;
    }
}
