using SR2MP.Packets.Utils;

namespace SR2MP.Packets.World;

/// <summary>
/// The waypoint a player places on the map. The game only keeps one, so it is shared:
/// placing or removing it does the same for everyone. Also sent to players when they join.
/// </summary>
internal sealed class NavigationMarkerPacket : IPacket
{
    public bool Active;
    public Vector3 Position;
    public string MapName = string.Empty;

    public PacketType Type => PacketType.NavigationMarker;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteBool(Active);
        writer.WriteVector3(Position);
        writer.WriteString(MapName);
    }

    public void Deserialise(PacketReader reader)
    {
        Active = reader.ReadBool();
        Position = reader.ReadVector3();
        MapName = reader.ReadString() ?? string.Empty;
    }
}
