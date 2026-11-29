using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Gadget;

/// <summary>
/// The seesaw toy's tilt, from the one game that runs its physics: the game whose player is on it,
/// otherwise the host. Sent often while it moves, so only the newest one matters.
/// </summary>
internal sealed class SeesawPacket : IPacket
{
    public long GadgetId;
    public Quaternion LocalRotation;

    // The sender's own player is on it, so the sender runs it.
    public bool Ridden;

    public PacketType Type => PacketType.Seesaw;
    public PacketReliability Reliability => PacketReliability.Ordered;
    public NetworkChannel Channel => NetworkChannel.ActorUpdate;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteLong(GadgetId);
        writer.WriteQuaternion(LocalRotation);
        writer.WriteBool(Ridden);
    }

    public void Deserialise(PacketReader reader)
    {
        GadgetId = reader.ReadLong();
        LocalRotation = reader.ReadQuaternion();
        Ridden = reader.ReadBool();
    }
}
