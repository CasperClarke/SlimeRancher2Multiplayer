using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Sanctuary;

/// <summary>A room's decoration theme changed.</summary>
internal sealed class SanctuaryThemePacket : IPacket
{
    public string RoomId = string.Empty;

    // Empty means the room's default theme.
    public string ThemeId = string.Empty;

    public PacketType Type => PacketType.SanctuaryTheme;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(RoomId);
        writer.WriteString(ThemeId);
    }

    public void Deserialise(PacketReader reader)
    {
        RoomId = reader.ReadString() ?? string.Empty;
        ThemeId = reader.ReadString() ?? string.Empty;
    }
}
