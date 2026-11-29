using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Gadget;

internal enum SlimeballGoalEvent : byte
{
    // A player started or stopped the minigame at the goal.
    Start = 0,
    End = 1,

    // A ball went through the hoop on the game that simulates the ball.
    Score = 2,

    // Host -> clients: where the hoop moves next.
    Target = 3
}

/// <summary>The slimeball goal toy: its minigame, score and moving hoop, the same on every game.</summary>
internal sealed class SlimeballGoalPacket : IPacket
{
    public long GadgetId;
    public SlimeballGoalEvent Event;

    // Score
    public int Points;
    public int Total;
    public Vector3 Contact;

    // Target
    public Vector3 TargetPosition;

    public PacketType Type => PacketType.SlimeballGoal;
    public PacketReliability Reliability => PacketReliability.ReliableOrdered;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteLong(GadgetId);
        writer.WriteByte((byte)Event);

        switch (Event)
        {
            case SlimeballGoalEvent.Score:
                writer.WritePackedInt(Points);
                writer.WritePackedInt(Total);
                writer.WriteVector3(Contact);
                break;
            case SlimeballGoalEvent.Target:
                writer.WriteVector3(TargetPosition);
                break;
        }
    }

    public void Deserialise(PacketReader reader)
    {
        GadgetId = reader.ReadLong();
        Event = (SlimeballGoalEvent)reader.ReadByte();

        switch (Event)
        {
            case SlimeballGoalEvent.Score:
                Points = reader.ReadPackedInt();
                Total = reader.ReadPackedInt();
                Contact = reader.ReadVector3();
                break;
            case SlimeballGoalEvent.Target:
                TargetPosition = reader.ReadVector3();
                break;
        }
    }
}
