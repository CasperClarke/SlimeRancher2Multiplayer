using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Player;

internal sealed class PlayerUpdatePacket : IPacket
{
    public string PlayerId;
    public Vector3 Position;
    public float Rotation;
    public int AirborneState;
    public bool Moving;
    public float Yaw;
    public float HorizontalMovement;
    public float ForwardMovement;
    public float HorizontalSpeed;
    public float ForwardSpeed;
    public bool Sprinting;
    public float LookY;
    public int SceneGroup;
    public byte VacMode;

    // Whether the player has the ranch house open. A sleep through the night waits for everyone to be there.
    public bool InRanchHouse;

    public PacketType Type => PacketType.PlayerUpdate;
    public PacketReliability Reliability => PacketReliability.Ordered;
    public  NetworkChannel Channel => NetworkChannel.PlayerUpdate;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteStringWithoutSize(PlayerId);

        writer.WriteVector3(Position);
        writer.WriteFloat(Rotation);

        writer.WriteInt(AirborneState);
        writer.WriteFloat(Yaw);
        writer.WriteFloat(HorizontalMovement);
        writer.WriteFloat(ForwardMovement);
        writer.WriteFloat(HorizontalSpeed);
        writer.WriteFloat(ForwardSpeed);

        writer.WriteFloat(LookY);

        writer.WritePackedBool(Moving);
        writer.WritePackedBool(Sprinting);
        
        writer.WriteInt(SceneGroup);

        // Sent with every update, so the other players' vac stream never stays on after a lost packet.
        writer.WriteByte(VacMode);

        writer.WriteBool(InRanchHouse);
    }

    public void Deserialise(PacketReader reader)
    {
        PlayerId = reader.ReadPooledStringOfSize(16)!;

        Position = reader.ReadVector3();
        Rotation = reader.ReadFloat();

        AirborneState = reader.ReadInt();
        Yaw = reader.ReadFloat();
        HorizontalMovement = reader.ReadFloat();
        ForwardMovement = reader.ReadFloat();
        HorizontalSpeed = reader.ReadFloat();
        ForwardSpeed = reader.ReadFloat();

        LookY = reader.ReadFloat();

        Moving = reader.ReadPackedBool();
        Sprinting = reader.ReadPackedBool();

        SceneGroup = reader.ReadInt();

        VacMode = reader.ReadByte();

        InRanchHouse = reader.ReadBool();
    }
}